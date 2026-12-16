using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    public partial class MainWindow : Window
    {
        private WindowAnimationManager animationManager = null!;
        private ThumbnailManager thumbnailManager = null!;
        private WindowEnumerator windowEnumerator = null!;
        private WindowSwitcher? windowSwitcher;
        private WallpaperManager wallpaperManager = null!;
        private HotCornerManager hotCornerManager = null!;
        private DesktopCaptureManager desktopCaptureManager = null!;
        private readonly BackdropCache<DesktopCaptureManager.Source> desktopBackdrop = new(DesktopCaptureManager.FindDesktopSource);
        private readonly BackdropCache<System.Windows.Media.Imaging.BitmapSource?> wallpaperBackdrop =
            new(() => IsAdministratorSession ? null : WallpaperManager.LoadWallpaper());
#if AMON_PRODUCTION
        private static bool IsAdministratorSession => AdministratorSession.Elevated;
#else
        private static bool IsAdministratorSession => false;
#endif

        private List<WindowThumb> windowThumbs = new List<WindowThumb>();
        private readonly MainWindow coordinator;
        private readonly ApplicationServices services;
        private OverviewSession session => services.Overview;
        private readonly List<MainWindow> views;
        private readonly ScatterInteraction scatterInteraction;
        private readonly WindowActivation windowActivation;
        private readonly DesktopToggle desktopToggle;
        private MainWindow? activeView;
        private MonitorHelper.MonitorBounds monitor = null!;
        private List<MonitorHelper.MonitorBounds> monitors = new();
        private bool showMinimizedWindows = true;
        private WindowTransfer windowTransfer => services.Transfer;
        private WindowMoveOperation moveOperation => services.Move;
        private CancellationTokenSource? moveCancellation;
#if RUST_HYBRID_UI
        private readonly RustDragGesture drag = new();
#else
        private readonly WindowDragGesture drag = new();
#endif
        private Border? dragCapture;
        private MainWindow? dragSource;
        private WindowThumb? dragThumb;
        private double dragGrabX, dragGrabY;
        private DwmDragPreview? dragPreview;
#if RUST_OVERVIEW_ENGINE
        private RustDragGeometry? dragGeometry;
#else
        private DragPreviewGeometry? dragGeometry;
#endif
        private bool movingWindow;
        private bool reportingMoveError;
        private int topologyCancellationGeneration = -1;
        private bool previewExpanded;
        private readonly HeldPreviewState previewKey;
        private double monitorPixelWidth;
        private double monitorPixelHeight;
        private POINT lastHoverPosition;
        private IntPtr selectedWindowHandle => session.Selection;
        private bool isScatterActive { get => session.Opening; set => session.Opening = value; }
        private bool isTransitioning { get => session.Transitioning; set => session.Transitioning = value; }
        private object transitionLock => coordinator;
        private bool AnyAnimating => views.Any(v => v.animationManager != null && v.animationManager.IsAnimating);
        private bool IsCoordinator => ReferenceEquals(this, coordinator);

        private IntPtr hookID = IntPtr.Zero;
        private LowLevelKeyboardProc hookCallback = null!;
        private readonly OverviewShortcutInput shortcutInput;

        private HwndSource? hwndSource;
        private IntPtr hostHandle, chromeHandle;


        // While idle with no input, Windows power-throttles the process and a 250ms
        // animation finishes before the CPU ramps back up. Boost priority while the
        // overlay is open and restore the original class when it closes.
        private readonly System.Diagnostics.ProcessPriorityClass normalPriorityClass =
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass;

        private bool timerPeriodActive;

        // Working-set floor while the overlay is open (see ApplyWorkingSetFloor).
        private UIntPtr origWsMin;
        private UIntPtr origWsMax;
        private ulong wsFloorMinBytes;
        private bool wsFloorApplied;

        private AppSettings settings;

        // Effective DPI scale (dpi/96) of the monitor the overlay is currently on.
        // Layout/DWM coordinates are physical pixels; WPF children are DIPs (#10).
        private double currentDpiScale = 1.0;

#if RUST_HYBRID_UI
        private PersonalTrayIcon? trayIcon;
#else
        private System.Windows.Forms.NotifyIcon? trayIcon;
#endif
        private System.Drawing.Icon? trayImage;
        private OverviewChromeWindow chromeWindow = null!;
        private bool isClosing;
        private bool chromeClosed;

        public MainWindow() : this(null) { }

        private MainWindow(MainWindow? parent)
        {
            coordinator = parent ?? this;
            desktopEnter = parent?.desktopEnter ?? new();
            services = parent?.services ?? ((App)Application.Current).Services;
            views = parent?.views ?? new List<MainWindow> { this };
            scatterInteraction = session.Interaction;
            windowActivation = services.Activation;
            shortcutInput = services.Shortcut;
            desktopToggle = services.Desktop;
            previewKey = session.PreviewKey;
            InitializeComponent();
            ConfigureSearchInput();
            ConfigureVirtualDesktopStrip();
            DesktopButton.ActionGeneration = GetDesktopButtonGeneration;
            AccessKeyManager.Register("S", DesktopButton);
            RenderCanvas.Children.Remove(ChromeCanvas);
            chromeWindow = new OverviewChromeWindow(this, ChromeCanvas);
            chromeWindow.PreviewMouseDown += DesktopEditPointerDown;
            PreviewMouseDown += DesktopEditPointerDown;
            chromeWindow.PreviewMouseUp += DesktopEditPointerUp;
            PreviewMouseUp += DesktopEditPointerUp;
#if AMON_PRODUCTION
            chromeWindow.PreviewMouseMove += CarryMouseMove;
            chromeWindow.PreviewMouseUp += CarryMouseUp;
            chromeWindow.PreviewMouseDown += (_, e) =>
            {
                if (!coordinator.Carrying) return;
                e.Handled = true;
                coordinator.CancelCarry("move-new-press", "Move canceled. Another mouse button was pressed.");
            };
            chromeWindow.LostMouseCapture += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, chromeWindow)) coordinator.CarryCaptureLost(this);
            };
            chromeWindow.SourceInitialized += (_, _) =>
            {
                // WPF can report a null Mouse.Captured even when another HWND took Win32 capture.
                if (PresentationSource.FromVisual(chromeWindow) is HwndSource source)
                    source.AddHook((nint hwnd, int msg, nint wParam, nint lParam, ref bool handled) =>
                    {
                        const int CaptureChanged = 0x0215;
                        if (msg == CaptureChanged && lParam != 0 && lParam != hwnd &&
                            coordinator.carry is { Started: true } gesture && gesture.Owner == this)
                            coordinator.CancelCarry("move-native-capture-changed", "Move canceled. Another window took the pointer.");
                        return 0;
                    });
            };
#endif
            SearchPanel.SizeChanged += (_, _) => LayoutVirtualDesktopStrip(chromeWindow.ActualWidth);
            chromeWindow.SizeChanged += (_, e) => LayoutSearchPanel(e.NewSize.Width, e.NewSize.Height);
            chromeWindow.Activated += (_, _) =>
            {
#if AMON_PRODUCTION
                if (coordinator.PublishingHeldDesktop && coordinator.dragSource == this)
                    coordinator.PrepareCarry(this);
#endif
                ReconcileRailEnter();
                coordinator.RefreshResumeOverviewInput();
                if (coordinator.continuedOverview && services.Desktops.DisplaySnapshot is { } snapshot)
                    _ = coordinator.RefreshCardContentAsync(scatterInteraction.Generation, snapshot);
                if (!CanUseSearch || coordinator.searchInputView == this) return;
                SetSearchInputView();
                SearchBox.Focus();
            };
            ConfigureFileDragInput();
            chromeWindow.PreviewKeyDown += Window_KeyDown;
            chromeWindow.PreviewKeyUp += Window_KeyUp;
            PreviewKeyUp += Window_KeyUp;
            Activated += (_, _) => ReconcileRailEnter();
            chromeWindow.Deactivated += (_, _) =>
            {
#if AMON_PRODUCTION
                coordinator.CarryFocusLost(this);
#endif
                railFocusRevision++;
                virtualDesktopStrip?.RevokeQueuedInput();
                desktopEnter.Disarm();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    coordinator.RefreshResumeOverviewInput();
                    if (!scatterInteraction.IsOwnWindow(GetForegroundWindow()))
                    {
                        coordinator.InvalidateDesktopIcons();
                        coordinator.InvalidateDesktopCards();
#if AMON_PRODUCTION
                        if (!coordinator.AwaitingCarryFocus)
#endif
                            coordinator.CancelDrag();
                        foreach (var view in views) view.ResetPreview();
                        if (!services.Desktops.Pending) coordinator.TryExposeCloseAttention();
                    }
                }));
            };
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            chromeWindow.Closed += (_, _) =>
            {
                chromeClosed = true;
                if (!isClosing) coordinator.Close();
            };
            LocationChanged += (_, _) => SyncChromeToHost();
            SizeChanged += (_, _) => SyncChromeToHost();
            IsVisibleChanged += (_, _) => { if (!IsVisible && !chromeClosed) chromeWindow.Hide(); };

            settings = services.Settings;
            ConfigureDesktopIconInput();

            // Covers the plain .exe release too: registry follows settings (#15).
            if (IsCoordinator)
            {
#if !RUST_HYBRID_UI || AMON_PRODUCTION
                try { if (!IsAdministratorSession) StartupRegistration.Apply(settings.RunOnStartup); }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
                    or System.Security.SecurityException or InvalidOperationException)
                {
                    ReportSettingsError(error);
                }
#endif
                SetupTrayIcon();
            }

            this.Topmost = true;
            this.ShowActivated = true;
            this.Focusable = true;
            this.ShowInTaskbar = false;
            this.WindowStyle = WindowStyle.None;
            this.ResizeMode = ResizeMode.NoResize;
            this.AllowsTransparency = false;

            this.Width = SystemParameters.PrimaryScreenWidth;
            this.Height = SystemParameters.PrimaryScreenHeight - 1;
            this.Left = 0;
            this.Top = 0;

            desktopCaptureManager = new DesktopCaptureManager(this);
            wallpaperManager = new WallpaperManager(BackgroundImage, this);

            this.Loaded += OnWindowLoaded;

            if (IsCoordinator)
            {
                hookCallback = HookCallback;
                hookID = SetHook(hookCallback);
                hotCornerManager = new HotCornerManager(settings, async () =>
                {
                    await Dispatcher.InvokeAsync(async () => await ToggleScatterAsync());
                });
                hotCornerManager.Start();
            }
        }

        #region Initialization

        private void OnWindowLoaded(object? sender, RoutedEventArgs e)
        {
            InitializeRendering();
            if (!scatterInteraction.IsOpen) this.Visibility = Visibility.Hidden;
            if (IsCoordinator) ApplyAutomaticUpdatesPreference();
        }

        private void InitializeRendering()
        {
            if (animationManager != null) return;
            var helper = new WindowInteropHelper(this);
            helper.EnsureHandle();

            animationManager = new WindowAnimationManager(windowThumbs);
            thumbnailManager = new ThumbnailManager(ScatterCanvas, windowThumbs, helper.Handle, OnWindowClicked,
                handle =>
                {
                    if (!BlocksThumbnailInput) OnWindowHovered(handle);
                },
                selectionBorderColor: () => settings.SelectionBorderColor, effectsEnabled: () => !settings.ReduceAnimations);
            RefreshOverviewPresentation(SystemParameters.HighContrast, SystemParameters.ClientAreaAnimation);
            thumbnailManager.ConfigureInput = ConfigureThumbnailInput;
            hostHandle = helper.Handle;
            chromeHandle = new WindowInteropHelper(chromeWindow).EnsureHandle();
            scatterInteraction.RegisterSurface(hostHandle);
            scatterInteraction.RegisterSurface(chromeHandle);
            windowEnumerator = new WindowEnumerator(scatterInteraction.IsOwnWindow);

            if (IsCoordinator)
            {
                desktopBackdrop.Warm();
                wallpaperBackdrop.Warm();
            }

        }

        #endregion

        #region Wallpaper Monitoring

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            hwndSource?.AddHook(WndProc);

            var hwnd = new WindowInteropHelper(this).Handle;

            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            exStyle |= WS_EX_TOOLWINDOW;
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
            InitializeOverviewHotkeys(hwnd);
            if (IsCoordinator)
                desktopCardNotifications = DesktopCardSurface.WTSRegisterSessionNotification(hwnd, 0);

        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (IsCoordinator && msg == 0x0312 && shortcutRegistrations?.Match(hwnd, wParam, lParam) is { } slot)
            {
                handled = true;
                TraceShortcut("wm-received-origin-unknown", slot == OverviewHotkeys.NormalId ? "overview" : "app");
                if (slot == OverviewHotkeys.NormalId && RegisteredOpenAllowed() && CanUseActivationContext(false))
                {
                    var origin = windowActivation.Capture(GetForegroundWindow());
                    QueueShortcut(new(false, true, false, 0, origin), registeredId: wParam, packed: lParam);
                }
                else TraceShortcut("wm-context-rejected", slot == OverviewHotkeys.NormalId ? "overview" : "app");
                return IntPtr.Zero;
            }
            if (IsCoordinator && msg == SessionChange && (wParam.ToInt64() is >= 1 and <= 8 or 11))
            {
                switch (wParam.ToInt64())
                {
                    case 1 or 3 or 5: sessionDisconnected = false; break;
                    case 2 or 4 or 6 or 11: sessionDisconnected = true; break;
                    case 7: sessionLocked = true; break;
                    case 8: sessionLocked = false; break;
                }
                desktopHandoff?.Cancel();
                if (scatterInteraction.IsOpen) CancelSessionImmediately(reactivatePrevious: false);
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
                RefreshShortcutOwnership();
            }
            if (msg is WM_DISPLAYCHANGE or WM_DPICHANGED)
            {
#if AMON_PRODUCTION
                if (coordinator.Carrying) coordinator.CancelDrag();
#endif
                coordinator.InvalidateDesktopIcons();
                coordinator.CancelDesktopEdit();
                OnDesktopCardViewportChanged();
            }
            if ((scatterInteraction.IsOpen || coordinator.IsVisible) && (msg == WM_DISPLAYCHANGE ||
                (msg == WM_DPICHANGED && !isScatterActive) ||
                (msg == WM_SETTINGCHANGE && wParam.ToInt64() == 0x002F)))
                coordinator.QueueTopologyCancellation();
            if (msg == WM_SETTINGCHANGE && IsCoordinator)
            {
                InvalidateDesktopIcons();
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
                wallpaperBackdrop.Invalidate();
                wallpaperBackdrop.Warm();
            }

            return IntPtr.Zero;
        }

        #endregion

        #region Keyboard Hook

        private IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using (var curProcess = System.Diagnostics.Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(curModule?.ModuleName), 0);
            }
        }

        private bool CanUseSystemTab(bool appExpose) => hookID != IntPtr.Zero && CanUseActivationContext(appExpose);

        private bool CanUseActivationContext(bool appExpose)
        {
            if (coordinator.editingRail?.Editing != null) return false;
            if (desktopCardsLocked || desktopHandoff != null || IsRecordingShortcut || isClosing || Dispatcher.HasShutdownStarted || animationManager == null ||
                isTransitioning || movingWindow || desktopToggle.InFlight)
                return false;
            if (appExpose && (drag.IsPressed || fileDrag != null || IsFileDragButtonDown()))
                return false;
            var foreground = GetForegroundWindow();
            if (scatterInteraction.IsOpen)
                return scatterInteraction.IsOwnWindow(foreground) ||
                    ((!IsVisible || fileDrag is { Cancelled: false }) &&
                    windowActivation.Capture(foreground) == scatterInteraction.PreviousWindow);
            if (settingsHandle != IntPtr.Zero && foreground != settingsHandle &&
                GetAncestor(foreground, GA_ROOTOWNER) == settingsHandle) return false;
            var enabledSettings = !appExpose && settingsHandle != IntPtr.Zero &&
                foreground == settingsHandle && IsWindowEnabled(foreground)
                ? settingsHandle : IntPtr.Zero;
            return CanActivateScatter() && scatterInteraction.CanOpenFromForeground(foreground, enabledSettings) &&
                windowActivation.Capture(foreground).ProcessId != 0;
        }

#if RUST_HYBRID_UI
        private readonly TaskViewHandoff taskViewPass = new();
#endif
        private bool CanHandleExactSystemTab(OverviewHotkey chord, bool appExpose) =>
#if RUST_HYBRID_UI
            RustWindowActions.ExactSystemTab(chord) &&
            !taskViewPass.Take(chord, scatterInteraction.Generation, Environment.TickCount64) &&
#else
            OverviewShortcutInput.IsExactSystemTab(chord, key => GetAsyncKeyState(key) < 0) &&
#endif
            CanUseSystemTab(appExpose);

        private static bool TryMaskWinTab() => KeyboardMenuMask.CanMaskForeground() && KeyboardMenuMask.TrySend(SendInput);

        private DesktopShortcutRoute RoutePendingDesktop(bool secondary, WindowActivationTarget origin)
        {
            if (scatterInteraction.IsOpen || drag.IsPressed || fileDrag != null || IsFileDragButtonDown() ||
                !CanUseActivationContext(secondary) || origin.ThreadId == 0 || origin.ProcessId == 0 ||
                origin.ProcessId == (uint)Environment.ProcessId && origin.Handle != settingsHandle ||
                windowActivation.Capture(GetForegroundWindow()) != origin) return DesktopShortcutRoute.PassThrough;
            return desktopToggle.Route(secondary, DesktopToggle.ReadFocus(origin.Handle));
        }

        private bool OrdinaryOpeningContext() => !scatterInteraction.IsOpen && !IsVisible && !desktopToggle.RestorePending &&
            !desktopToggle.InFlight && !drag.IsPressed && fileDrag == null && !IsFileDragButtonDown();

        private bool RegisteredOpenAllowed() => !updatingShortcuts && !shortcutsSuspended && !contextualPrimary &&
            overviewHotkeys?.NormalRegistered == true && OrdinaryOpeningContext() && !IsRecordingShortcut && !ComponentDispatcher.IsThreadModal;

        private bool HookShortcutAllowed(OverviewHotkey chord, bool app) =>
            !ComponentDispatcher.IsThreadModal && CanUseActivationContext(app) &&
            !(contextualPrimary && !scatterInteraction.IsOpen && !desktopToggle.RestorePending) &&
            !views.Any(v => v.composingSearchText || v.openMoveMenus.Count != 0) &&
            ((chord.Modifiers & 0x0A) == 0 || KeyboardMenuMask.CanMaskForeground());

        private WindowActivationTarget SelectedShortcutTarget() =>
            AllThumbs().FirstOrDefault(t => t.WindowHandle == selectedWindowHandle && !t.IsFiltered)?.Identity ?? default;

        private void QueueShortcut(OverviewShortcutEvent input, bool hadDesktopRequest = false, int? desktopAtPress = null,
            bool primaryHeld = false, nint registeredId = 0, nint packed = 0)
        {
            int revision = overviewHotkeys?.Revision ?? -1, generation = scatterInteraction.Generation;
            int desktopRevision = desktopAtPress ?? desktopToggle.Revision;
            bool wasOpen = scatterInteraction.IsOpen;
            var selection = wasOpen ? SelectedShortcutTarget() : default;
            var fileDragAtPress = input.AppExpose ? null : fileDrag;
            var hover = fileDragAtPress?.Current;
            bool windowDragAtPress = drag.IsPressed;
            var foreground = windowActivation.Capture(GetForegroundWindow());
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (isClosing || updatingShortcuts || shortcutsSuspended || IsRecordingShortcut || desktopCardsLocked ||
                    overviewHotkeys?.Revision != revision || generation != scatterInteraction.Generation ||
                    desktopRevision != desktopToggle.Revision || foreground == default ||
                    foreground != windowActivation.Capture(GetForegroundWindow()) || !CanUseActivationContext(input.AppExpose))
                { TraceShortcut("dispatch-rejected", input.AppExpose ? "app" : "overview"); return; }
                if (registeredId != 0)
                {
                    if (shortcutRegistrations?.Match(shortcutHandle, registeredId, packed) != OverviewHotkeys.NormalId ||
                        !RegisteredOpenAllowed() || input.Foreground != foreground) { TraceShortcut("wm-retired", "overview"); return; }
                    // A posted message proves neither physical input nor a target. It can only open our own UI.
                    StartScatter(systemTabOrigin: foreground);
                    return;
                }
                if (hadDesktopRequest && input.Foreground != foreground) return;
                if (input.RestoreDesktop)
                {
                    RestoreFromShortcut(input.Foreground, generation, revision, desktopRevision);
                    return;
                }
                if (wasOpen && (editingRail?.Editing != null || views.Any(v => v.composingSearchText || v.openMoveMenus.Count != 0) ||
                    !ReferenceEquals(fileDrag, fileDragAtPress) || drag.IsPressed != windowDragAtPress)) return;
                if (wasOpen && fileDragAtPress == null && !windowDragAtPress &&
                    (AnyAnimating || isScatterActive || selection != SelectedShortcutTarget() ||
                        selection != default && windowActivation.Capture(selection.Handle) != selection)) return;
                WindowActivationTarget? origin = !wasOpen ? input.Foreground : null;
                if (origin != null && origin != foreground) return;
                if (input.AppExpose) await ToggleAppExposeAsync(input.Foreground, input.ApplicationWindow, input.CaptureError, origin);
                else if (windowDragAtPress) await ToggleScatterAsync();
                else if (fileDragAtPress != null) ConfirmFileDrag(fileDragAtPress, hover, primaryHeld);
                else if (primaryHeld)
                {
                    if (!IsAdministratorSession && !wasOpen && IsFileDragButtonDown() && !desktopToggle.RestorePending)
                        await ToggleScatterAsync(openingWithFileDrag: true, systemTabOrigin: origin);
                }
                else if (fileDrag == null) await ToggleScatterAsync(systemTabOrigin: origin);
            }));
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                bool down = wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN;
                bool up = wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP;
                if (down || up)
                {
                    int key = Marshal.ReadInt32(lParam);
                    bool injected = (Marshal.ReadInt32(lParam, 8) & 0x10) != 0;
                    if (ShortcutTraceEnabled && injected && down && overviewHotkeys is { } keys &&
                        (key == keys.Normal?.Key || key == keys.AppExpose?.Key))
                    {
                        int mods = (GetAsyncKeyState(0x11) < 0 ? 1 : 0) | (GetAsyncKeyState(0x12) < 0 ? 2 : 0) |
                            (GetAsyncKeyState(0x10) < 0 ? 4 : 0) | (GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0 ? 8 : 0);
                        if (keys.MatchesNormal(key, mods)) TraceShortcut("hook-injected-pass", "overview");
                        else if (keys.MatchesAppExpose(key, mods)) TraceShortcut("hook-injected-pass", "app");
                    }
                    bool recording = false;
                    QueryShortcutRecording(ref recording);
                    bool hadDesktopRequest = desktopToggle.RestorePending;
                    int desktopRevisionAtPress = desktopToggle.Revision;
                    var input = shortcutInput.Process(key, down, recording,
                        updatingShortcuts || shortcutsSuspended || desktopCardsLocked ? null : overviewHotkeys, injected,
                        key == VK_TAB ? CanHandleExactSystemTab : null, key == VK_TAB ? TryMaskWinTab : null,
                        hadDesktopRequest || desktopToggle.InFlight ? RoutePendingDesktop : null, OrdinaryOpeningContext,
                        ShortcutTraceEnabled ? app => TraceShortcut("hook-physical", app ? "app" : "overview") : null, HookShortcutAllowed
#if AMON_PRODUCTION
                        , carry: drag.IsPressed && !updatingShortcuts && !shortcutsSuspended ? QueueCarry : null,
                        cancelCarry: Carrying ? QueueCarryCancel : null
#endif
                        );
                    // A real, unhandled Win+D hands the desktop back to Windows. Do not mask or replay it.
                    if (hadDesktopRequest) desktopToggle.ObservePassedStroke(input, key, down, injected, recording);
                    if (hadDesktopRequest && !desktopToggle.RestorePending)
                        Dispatcher.BeginInvoke(new Action(RefreshShortcutOwnership), DispatcherPriority.Background);
                    if (recording && !injected)
                        RecordOverviewShortcutKey(key, input.Modifiers, down);
                    if (up && !injected && shortcutReleaseTimer?.IsEnabled == true &&
                        (key == overviewHotkeys?.Normal?.Key || key == overviewHotkeys?.AppExpose?.Key))
                        Dispatcher.BeginInvoke(new Action(RefreshShortcutOwnership), DispatcherPriority.Input);
                    if (!injected && !recording && down && key == VK_ESCAPE)
                    {
#if RUST_HYBRID_UI
                        taskViewPass.Cancel();
#endif
                        desktopHandoff?.Cancel();
                    }
                    if (!injected && !recording && down && key == VK_ESCAPE && fileDrag is { Cancelled: false } canceled)
                    {
                        canceled.Cancel();
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ReferenceEquals(fileDrag, canceled)) DismissFileDrag(null);
                        }));
                    }
                    if (input.Suppress)
                    {
                        bool primaryHeld = !input.AppExpose && input.Activate && !drag.IsPressed && IsFileDragButtonDown();
                        bool enteringFileDrag = !IsAdministratorSession && primaryHeld && !scatterInteraction.IsOpen && overviewHotkeys?.NormalRegistered == true;
                        if (enteringFileDrag)
                        {
                            // The physical gesture owns the drop target. Retire the normal opening's message ID first.
                            contextualPrimary = true;
                            if (!TryApplyOverviewHotkeys(settings.Hotkey, settings.AppExposeHotkey, out var error))
                            {
                                shortcutsSuspended = true;
                                Dispatcher.BeginInvoke(new Action(() => ReportShortcutError(error)));
                                return (IntPtr)1;
                            }
                        }
                        bool maskDrag = !input.AppExpose && fileDrag is { Cancelled: false } ||
                            fileDrag == null && !scatterInteraction.IsOpen && !desktopToggle.RestorePending;
                        if (input.MaskMenus && (!primaryHeld && fileDrag == null ||
                            primaryHeld && maskDrag && (input.AltTab ||
                                KeyboardMenuMask.IsDragShortcut(input, overviewHotkeys?.Normal))))
                            TryMaskWinTab();
                        if (input.Activate)
                            QueueShortcut(input, hadDesktopRequest, input.RestoreDesktop ? desktopRevisionAtPress : desktopToggle.Revision, primaryHeld);
                        if (enteringFileDrag)
                            Dispatcher.BeginInvoke(new Action(RefreshShortcutOwnership), DispatcherPriority.Background);
                        return (IntPtr)1;
                    }
                }
            }

            return CallNextHookEx(hookID, nCode, wParam, lParam);
        }

        #endregion

        #region Event Handlers

        private void ScatterCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Thumbnail borders handle their own clicks. Only bare canvas hits
            // dismiss the overview, never a click meant to select a window.
            if (!ReferenceEquals(e.OriginalSource, ScatterCanvas)) return;
            e.Handled = true;
            if (BeginDesktopIconPress(e)) return;
            RequestDismissScatter();
        }

        protected override void OnClosed(EventArgs e)
        {
            desktopHandoff?.Cancel();
            if (IsCoordinator) StopWindowObservation();
            AccessKeyManager.Unregister("S", DesktopButton);
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            if (IsCoordinator)
            {
                scatterInteraction.SessionEnded -= InvalidateDesktopIcons;
                InvalidateDesktopIcons();
                ClearLayoutCalculators();
                InvalidateDesktopWallpapers();
                if (desktopCardNotifications)
                    DesktopCardSurface.WTSUnRegisterSessionNotification(hostHandle);
                scatterInteraction.TryBeginClose(null, out _);
                CancelDrag();
                CloseMoveMenus();
                FullCleanup();
            }
            else CleanupView();
            scatterInteraction.UnregisterSurface(hostHandle);
            scatterInteraction.UnregisterSurface(chromeHandle);
            if (!chromeClosed) chromeWindow.Close();
            if (!IsCoordinator)
            {
                hwndSource?.RemoveHook(WndProc);
                base.OnClosed(e);
                return;
            }
            shortcutReleaseTimer?.Stop();
            settingsWindow?.Close();
#if !RUST_HYBRID_UI
            automaticUpdateTimer?.Stop();
            updateController?.Dispose();
#endif
            trayIcon?.ContextMenuStrip?.Dispose();
            try { trayIcon?.Dispose(); } catch { }
            trayIcon = null;
            trayImage?.Dispose();
            trayImage = null;
            RestoreWorkingSet();
            hwndSource?.RemoveHook(WndProc);
            if (timerPeriodActive)
            {
                timeEndPeriod(1);
                timerPeriodActive = false;
            }
            SetThreadExecutionState(ES_CONTINUOUS);
            hotCornerManager?.Stop();
            desktopCaptureManager?.Cleanup();

            if (hookID != IntPtr.Zero)
            {
                if (UnhookWindowsHookEx(hookID)) hookID = IntPtr.Zero;
                else System.Diagnostics.Trace.TraceError($"Windows could not release the overview keyboard handler: {Marshal.GetLastWin32Error()}.");
            }
            if (overviewHotkeys?.Release() == false)
                System.Diagnostics.Trace.TraceWarning("Windows could not release all overview shortcuts during shutdown.");

            try
            {
                System.Diagnostics.Process.GetCurrentProcess().PriorityClass = normalPriorityClass;
            }
            catch { }

            base.OnClosed(e);
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            isClosing = !e.Cancel;
        }

        private void SyncChromeToHost()
        {
            if (isClosing || chromeClosed || !chromeWindow.IsVisible) return;
            IntPtr host = new WindowInteropHelper(this).Handle;
            if (!GetWindowRect(host, out var bounds))
            {
                AbortOverview(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),
                    "Could not read the thumbnail host bounds."));
                return;
            }
            double scale = MonitorHelper.GetDpiScaleAtPoint(
                bounds.Left + (bounds.Right - bounds.Left) / 2,
                bounds.Top + (bounds.Bottom - bounds.Top) / 2);
            try
            {
                chromeWindow.ShowAt(bounds.Left, bounds.Top, bounds.Right - bounds.Left,
                    bounds.Bottom - bounds.Top, scale, activate: false);
                currentDpiScale = scale;
                thumbnailManager?.SyncClickBordersToThumbs(scale);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                AbortOverview(ex);
            }
        }

        private void AbortOverview(Exception error)
        {
            if (!IsCoordinator) { coordinator.AbortOverview(error); return; }
            System.Diagnostics.Trace.TraceError($"Overview closed after a composition error: {error}");
            ClearLayoutCalculators();
            scatterInteraction.TryBeginClose(null, out _);
            CancelDrag();
            HideAllViews();
            FullCleanup();
            isTransitioning = false;
            isScatterActive = false;
            RefreshShortcutOwnership();
            if (!isClosing)
                MessageBox.Show(this, "Windows could not display the overview controls.", "Amon View",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (IsCoordinator && e.PropertyName == nameof(SystemParameters.HighContrast))
            {
                InvalidateDesktopIcons();
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
            }
            if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
                RefreshOverviewPresentation(SystemParameters.HighContrast, SystemParameters.ClientAreaAnimation);
        }

        #endregion

        #region Core Scatter Logic

        private bool CanActivateScatter()
        {
#if RUST_HYBRID_UI
            // A tracked HWND menu leaves the foreground Settings owner enabled.
            if (settingsWindow?.IsNativeSettingsPopupActive == true) return false;
#endif
            lock (transitionLock)
            {
                // The overlay being visible means a scatter session is already
                // open: flags alone can't tell, since they reset once the opening
                // animation finishes. Without this, a hot-corner dwell or hotkey
                // re-press while open re-ran the whole scatter on top of itself.
                return !desktopCardsLocked && !desktopToggle.InFlight && !desktopPlacement.IsInFlight && !isScatterActive &&
                       !animationManager.IsAnimating &&
                       !isTransitioning &&
                       this.Visibility != Visibility.Visible;
            }
        }

        private async System.Threading.Tasks.Task ToggleScatterAsync(bool openingWithFileDrag = false,
            WindowActivationTarget? systemTabOrigin = null)
        {
            if (!IsCoordinator) { await coordinator.ToggleScatterAsync(openingWithFileDrag, systemTabOrigin); return; }
            if (editingRail?.Editing != null) return;
            if (desktopToggle.InFlight) return;
            if (desktopHandoff is { } handoff) { handoff.Cancel(); return; }
            if (animationManager == null || isTransitioning || movingWindow) return;
            if (iconCommand is { IsCancellationRequested: false })
            {
                CancelSessionImmediately(reactivatePrevious: false);
                return;
            }
            if (iconGesture.IsPressed) { CancelIconPress(); return; }
            if (drag.IsPressed) { CancelDrag(); return; }
            if (fileDrag != null) { DismissFileDrag(null); return; }
            // Hot corners use the same primary activation without a keyboard hook.
            if (desktopToggle.RestorePending && !scatterInteraction.IsOpen)
            {
                var origin = windowActivation.Capture(GetForegroundWindow());
                switch (RoutePendingDesktop(false, origin))
                {
                    case DesktopShortcutRoute.PassThrough: return;
                    case DesktopShortcutRoute.Restore:
                        RestoreFromShortcut(origin, scatterInteraction.Generation, overviewHotkeys?.Revision ?? -1, desktopToggle.Revision);
                        return;
                }
            }
            if (isScatterActive || this.Visibility == Visibility.Visible)
            {
                scatterInteraction.RequestConfirmation();
                TryDismissScatter();
            }
            else if (CanActivateScatter())
                StartScatter(openingWithFileDrag: openingWithFileDrag, systemTabOrigin: systemTabOrigin);
        }

        private void RequestDismissScatter()
        {
            if (coordinator.reportingMoveError) return;
            if (coordinator.windowClose.HasPending) { coordinator.ReturnToPendingClose(); return; }
            if (coordinator.movingWindow) { coordinator.CancelSessionImmediately(); return; }
            if (isTransitioning || (!isScatterActive && this.Visibility != Visibility.Visible)) return;
            scatterInteraction.RequestDismiss();
            TryDismissScatter();
        }

        private void TryDismissScatter()
        {
            bool busy = isScatterActive || AnyAnimating || isTransitioning || coordinator.movingWindow;
            switch (session.TakeCloseRequest(busy, Visibility == Visibility.Visible))
            {
#if RUST_HYBRID_UI
                case OverviewCloseRequest.ConfirmSelection: ConfirmPersonalSelection(); break;
#else
                case OverviewCloseRequest.ConfirmSelection: OnWindowClicked(selectedWindowHandle); break;
#endif
                case OverviewCloseRequest.Cancel: CleanupAndClose(); break;
            }
        }

        private void StartScatter(AppExposeRequest? request = null,
            bool openingWithFileDrag = false, WindowActivationTarget? systemTabOrigin = null, DesktopSnapshot? continuedDesktop = null,
            IReadOnlyDictionary<Guid, int>? continuedScenes = null, WindowActivationTarget? continuedSelection = null)
        {
            if (!CanActivateScatter()) return;
            isScatterActive = true;
            HideSearchForTransition();
            continuedOverview = continuedDesktop is not null;
            desktopScenes = continuedScenes;
            int generation = 0;
            try
            {
                appExposeRequest = request;
                var previous = continuedDesktop is not null ? default :
                    systemTabOrigin ?? request?.Foreground ?? windowActivation.Capture(GetForegroundWindow());
                IntPtr previousWindow = previous.Handle;
                scatterInteraction.BeginSession(previous);
                generation = scatterInteraction.Generation;
                RefreshShortcutOwnership();
                var pt = ReadPointer();
                var pointerMonitor = MonitorHelper.NearestHandle(pt.X, pt.Y);
                if (pointerMonitor == IntPtr.Zero)
                    throw new InvalidOperationException("The pointer display is no longer available. Open the overview again.");
                InitializeOverviewViews(MonitorHelper.GetMonitors(), pointerMonitor);
                bool desktopsEligible = !openingWithFileDrag && request is null;
                if (desktopsEligible && settings.EnableVirtualDesktopStrip && !desktopCardsLocked &&
                    views.Any(v => VirtualDesktopStrip.FitsDisplay(v.monitor.Width / v.monitor.DpiScale, v.monitor.Height / v.monitor.DpiScale)))
                {
                    TraceRail("opening", generation);
                    PrepareDesktopOpening(continuedDesktop);
                }
                if (openingWithFileDrag) BeginFileDrag(pt);
                lastHoverPosition = pt;
                previewKey.Release();
                try
                {
                    System.Diagnostics.Process.GetCurrentProcess().PriorityClass =
                        System.Diagnostics.ProcessPriorityClass.AboveNormal;
                }
                catch { }

                if (!timerPeriodActive)
                {
                    timeBeginPeriod(1);
                    timerPeriodActive = true;
                }
                SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);

                var windows = EnumerateOverviewWindows();
                var sourceOrder = WindowStacking.ForOverview(windows.Values, WindowStacking.Capture);
                var desktopSource = DesktopCaptureManager.CurrentDesktopSource().Handle;
                iconBackdrop = !IsAdministratorSession && desktopsEligible && settings.InteractiveDesktopIcons;
                swallowIconUp = false;
                if (desktopSource == 0 && desktopBackdrop.TryGet(out var backdrop))
                {
                    if (backdrop.IsAvailable) desktopSource = backdrop.Handle;
                    else desktopBackdrop.Invalidate();
                }
                wallpaperBackdrop.TryGet(out var wallpaper);
                foreach (var view in views)
                {
                    view.PrepareView(sourceOrder, desktopSource, wallpaper, windows[view.monitor.Handle], desktopsEligible);
                    if (isClosing || !scatterInteraction.IsOpen || generation != scatterInteraction.Generation) return;
                }
                if (!MonitorHelper.SameTopology(monitors, MonitorHelper.GetMonitors()))
                {
                    CancelForTopologyChange();
                    return;
                }
                if (systemTabOrigin is { } origin && windowActivation.Capture(GetForegroundWindow()) != origin)
                {
                    CancelSessionImmediately();
                    return;
                }
                if (desktopOpening is { } prepared && views.Any(v => v.reserveDesktopBand))
                    _ = WarmDesktopCatalogAsync(prepared, generation);
                foreach (var view in views)
                {
                    view.ShowView();
                    if (view == this) TraceShortcut("window-visible");
                    if (isClosing || !scatterInteraction.IsOpen || generation != scatterInteraction.Generation)
                    {
                        if (!scatterInteraction.IsOpen) HideAllViews();
                        return;
                    }
                }
                if (desktopOpening != null && views.Any(v => v.reserveDesktopBand)) openingLocation = ReadOverviewDesktopAsync();
                activeView = this;
                SelectWindow(fileDrag != null ? IntPtr.Zero : continuedSelection is { } moved &&
                    AllThumbs().Any(t => t.Identity == moved && !t.IsFiltered) ? moved.Handle :
                    OverviewPreview.InitialSelection(previousWindow, AllThumbs().Select(t => t.WindowHandle)));
                if (systemTabOrigin is { } selectedOrigin && windowActivation.Capture(GetForegroundWindow()) != selectedOrigin)
                {
                    CancelSessionImmediately();
                    return;
                }
                if (continuedDesktop is null || continuedSelection is { } followed && selectedWindowHandle == followed.Handle &&
                    windowActivation.Capture(GetForegroundWindow()) == followed)
                    activeView!.FocusOverviewInput();
                TraceShortcut(GetForegroundWindow() == activeView!.chromeHandle ? "focus-acquired" : "focus-not-acquired");
                desktopToggle.ForgetRestore();
                ApplyWorkingSetFloor();
                var settled = new OverviewReturnGroup(views.Count,
                    () => !isClosing && scatterInteraction.IsOpen && generation == scatterInteraction.Generation,
                    () => Dispatcher.BeginInvoke(new Action(() =>
                        CompleteOverviewOpening(generation, desktopsEligible))));
                for (int i = 0; i < views.Count; i++)
                {
                    int index = i;
                    var view = views[i];
                    if (continuedDesktop != null) settled.Returned(index);
                    else
                    {
                        view.animationManager.OnScatterComplete = () => settled.Returned(index);
                        view.thumbnailManager.BeginTransition(view.animationManager.StartScatterAnimation);
                    }
                }
                // Register live before window thumbnails, or keep wallpaper for this opening.
                desktopBackdrop.Warm();
                wallpaperBackdrop.Warm();
            }
            catch (Exception ex)
            {
                AbortOverview(ex);
            }
            finally
            {
                if (generation == scatterInteraction.Generation || !scatterInteraction.IsOpen)
                    isScatterActive = false;
                if (!isClosing && scatterInteraction.IsOpen && generation == scatterInteraction.Generation)
                    TryDismissScatter();
            }
        }

        private void CompleteOverviewOpening(int generation, bool desktopsEligible)
        {
            if (isClosing || !scatterInteraction.IsOpen || generation != scatterInteraction.Generation) return;
            // A close requested during scatter wins before any secondary chrome appears.
            TryDismissScatter();
            if (!scatterInteraction.IsOpen || generation != scatterInteraction.Generation || isTransitioning ||
                coordinator.drag.IsPressed) return;
            try
            {
                foreach (var view in views)
                {
                    view.thumbnailManager.CompleteTransition(view.currentDpiScale, selectedWindowHandle);
                    if (view.minimizedStrip == null) continue;
                    view.minimizedStrip.SetSelected(selectedWindowHandle);
                    view.minimizedStrip.SetSelectionOutlinesVisible(true);
                    view.minimizedStrip.Visibility = Visibility.Visible;
                }
                if (scatterInteraction.IsOwnWindow(GetForegroundWindow())) ShowSettledSearchInput();
                StartWindowObservation();
                if (desktopsEligible)
                {
                    desktopChromeReady = true;
                    RefreshDesktopIcons();
                    if (settings.EnableVirtualDesktopStrip) TraceRail("windows-ready", generation);
                    RefreshResumeOverviewInput();
                    if (settings.EnableVirtualDesktopStrip)
                        _ = RefreshVirtualDesktopStripAsync(generation);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                AbortOverview(error);
            }
        }

        #endregion

        #region Window Click Handling

        private void OnWindowClicked(IntPtr windowHandle)
        {
            if (BlocksThumbnailInput) return;
            var thumb = coordinator.AllThumbs().FirstOrDefault(t =>
                t.WindowHandle == windowHandle && !t.IsFiltered);
            if (thumb != null) coordinator.CloseAllViews(thumb.Identity);
        }

        private void OnSwitchComplete(WindowActivationTarget target, bool restore, bool wasMaximized, Func<bool>? stillValid = null)
        {
            if (isClosing) return;
            if (restore)
                windowActivation.CompleteSelectionReturn(target, wasMaximized, scatterInteraction.Surfaces, HideAllViews, stillValid);
            else
                windowActivation.CloseOverviewAndActivate(target, restore: false, wasMaximized, scatterInteraction.Surfaces, HideAllViews);

            QueueOverviewCleanup();
        }

        private void QueueOverviewCleanup()
        {
            int generation = scatterInteraction.Generation;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (isClosing || generation != scatterInteraction.Generation) return;
                try
                {
                    FullCleanup();
                }
                finally
                {
                    lock (transitionLock)
                    {
                        isTransitioning = false;
                        isScatterActive = false;
                    }
                    RefreshShortcutOwnership();
                }
            }), DispatcherPriority.Background);
        }

        #endregion

        #region Tray Icon & Empty-State Toast

        private void RestoreFromShortcut(WindowActivationTarget origin, int generation, int shortcutRevision, int desktopRevision)
        {
            if (RoutePendingDesktop(false, origin) != DesktopShortcutRoute.Restore) return;
            RequestDesktopToggle(restoring: true, () => !isClosing && !isTransitioning && !movingWindow && !IsRecordingShortcut &&
                generation == scatterInteraction.Generation && !scatterInteraction.IsOpen && shortcutRevision == (overviewHotkeys?.Revision ?? -1) &&
                !drag.IsPressed && fileDrag == null && !IsFileDragButtonDown() &&
                desktopToggle.CanCompleteRestore(desktopRevision, origin, windowActivation.Capture(GetForegroundWindow()), DesktopToggle.ReadFocus(origin.Handle)));
        }

        private void RequestDesktopToggle(bool restoring, Func<bool>? stillValid = null)
        {
            try
            {
                if (!desktopToggle.TryToggle(() => DesktopToggle.ToggleShell(stillValid), restoring))
                    MessageBox.Show(this, "Windows could not toggle the desktop.", "Amon View",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) when (stillValid != null)
            {
                System.Diagnostics.Trace.TraceInformation("Skipped a desktop restore because the shortcut context changed.");
            }
            finally { RefreshShortcutOwnership(); }
        }

        private void OpenOverviewFromTray()
        {
            if (isClosing || animationManager == null || desktopToggle.InFlight || movingWindow ||
                desktopHandoff != null || scatterInteraction.IsOpen || drag.IsPressed || fileDrag != null) return;
            if (CanActivateScatter()) StartScatter();
        }

        private void ReconcileRailEnter()
        {
            if (coordinator.iconEnter && GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(Key.Return)) >= 0)
                coordinator.iconEnter = false;
            if (coordinator.aliasCommandStroke != Key.None && GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(coordinator.aliasCommandStroke)) >= 0)
                coordinator.aliasCommandStroke = Key.None;
            if (desktopEnter.IsHeld) desktopEnter.Reconcile(GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(Key.Return)) < 0);
        }

        private int? GetDesktopButtonGeneration()
        {
            return session.DesktopButtonGeneration(GetForegroundWindow(), hostHandle, chromeHandle, IsVisible && !chromeClosed &&
                chromeWindow.IsVisible && chromeWindow.IsEnabled && views.Contains(this) && coordinator.editingRail?.Editing == null && coordinator.CanExitToDesktop());
        }

        private bool CanExitToDesktop() => session.CanExitToDesktop(isClosing || desktopToggle.InFlight || AnyAnimating || movingWindow,
            services.Desktops.Pending, drag.IsPressed, BlocksThumbnailInput);

        private void DesktopButton_Click(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, DesktopButton) && DesktopButton.AvailableGeneration.HasValue)
                coordinator.ExitOverviewToDesktop();
        }

        private void ExitOverviewToDesktop()
        {
            if (!CanExitToDesktop()) return;
            if (!scatterInteraction.TryBeginClose(null, out _)) return;
            isTransitioning = true;
            HideSearchForTransition();
            try
            {
                if (!desktopToggle.CompleteOverviewExit(
                    () =>
                    {
                        CancelDrag();
                        foreach (var view in views)
                        {
                            view.animationManager.StopAllAnimations();
                            previewKey.Release();
                            view.previewExpanded = false;
                            view.thumbnailManager.BeginTransition(() =>
                            {
                                view.thumbnailManager.SetPreviewAnimating(true);
                                view.ChromeCanvas.Visibility = Visibility.Hidden;
                            });
                        }
                    }, HideAllViews, DesktopToggle.ToggleShell, QueueOverviewCleanup))
                    MessageBox.Show(this, "Windows could not toggle the desktop.", "Amon View",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                AbortOverview(ex);
            }
        }

        private void SetupTrayIcon()
        {
            System.Windows.Forms.ContextMenuStrip? menu = null;
            try
            {
                using var iconStream = typeof(MainWindow).Assembly.GetManifestResourceStream("MissionView.TrayIcon.ico")
                    ?? throw new InvalidOperationException("The Amon View tray icon resource is missing.");
                using var sourceIcon = new System.Drawing.Icon(iconStream);
                trayImage = (System.Drawing.Icon)sourceIcon.Clone();
#if !RUST_HYBRID_UI
                trayIcon = new System.Windows.Forms.NotifyIcon
                {
                    Text = "Amon View",
                    Icon = trayImage,
                    Visible = true
                };
#endif

                menu = new System.Windows.Forms.ContextMenuStrip();
                var version = (typeof(MainWindow).Assembly.GetName().Version
                    ?? throw new InvalidOperationException("The Amon View application version is missing.")).ToString(3);
                menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem($"Amon View v{version}") { Enabled = false, Tag = "Version" });
                if (IsAdministratorSession)
                    menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Administrator session") { Enabled = false });
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

                var triggerItem = new System.Windows.Forms.ToolStripMenuItem(
                    "Open overview",
                    null,
                    (_, _) => Dispatcher.BeginInvoke(new Action(OpenOverviewFromTray)));

                overviewTrayItem = triggerItem;
                triggerItem.ShortcutKeyDisplayString = settings.Hotkey;
                var exitItem = new System.Windows.Forms.ToolStripMenuItem(
                    "Quit", null, (s, e) => { Close(); });

                menu.Items.Add(triggerItem);
                menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(
                    "Show / restore desktop", null, (s, e) =>
                    {
                        if (isTransitioning || isScatterActive || AnyAnimating) return;
                        if (this.Visibility == Visibility.Visible) ExitOverviewToDesktop();
                        else RequestDesktopToggle(desktopToggle.IsExplicitRestore(DesktopToggle.ReadFocus(GetForegroundWindow())));
                    }));
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Settings...", null, (_, _) => OpenSettings()));
#if AMON_PRODUCTION
                menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Updates: manual installation") { Enabled = false });
#elif RUST_HYBRID_UI
                menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Personal Rust preview (updates off)") { Enabled = false });
#else
                updatesTrayItem = new System.Windows.Forms.ToolStripMenuItem("Check for updates...", null, async (_, _) => await RunUpdateAction());
                menu.Items.Add(updatesTrayItem);
#endif
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add(exitItem);
#if RUST_HYBRID_UI
                trayIcon = new PersonalTrayIcon(trayImage, menu, OpenSettings);
#else
                menu.Renderer = new MissionViewMenuRenderer();
                menu.BackColor = System.Drawing.Color.FromArgb(32, 37, 34);
                menu.ForeColor = System.Drawing.Color.FromArgb(243, 245, 244);
                menu.ShowImageMargin = false;
                menu.Padding = new System.Windows.Forms.Padding(4);
                foreach (System.Windows.Forms.ToolStripItem item in menu.Items)
                    item.Padding = new System.Windows.Forms.Padding(8, 5, 8, 5);
                trayIcon.ContextMenuStrip = menu;

                BindTraySettings(trayIcon, OpenSettings);
#endif
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"Could not create the Amon View tray icon: {ex}");
                trayIcon?.Dispose();
                trayIcon = null;
                menu?.Dispose();
                trayImage?.Dispose();
                trayImage = null;
                MessageBox.Show("Amon View could not create its notification area icon. You can still use the configured shortcut.",
                    "Amon View", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Brief, non-interactive feedback when scatter is invoked with no
        /// scatterable windows, instead of an empty/confusing overlay (#14).
        /// </summary>
        private void ShowNoWindowsToast(MonitorHelper.MonitorBounds monitor)
        {
            try
            {
                double scale = MonitorHelper.GetDpiScaleForMonitor(monitor);
                if (scale <= 0) scale = 1.0;

                const double toastW = 280;
                const double toastH = 64;

                var label = new TextBlock
                {
                    Text = "No windows to show",
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var toast = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ShowActivated = false,
                    AllowsTransparency = true,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Width = toastW,
                    Height = toastH,
                    Content = new Border
                    {
                        Background = new System.Windows.Media.SolidColorBrush(
                            System.Windows.Media.Color.FromArgb(230, 30, 30, 30)),
                        CornerRadius = new CornerRadius(10),
                        Child = label
                    }
                };

                toast.Left = (monitor.Left + monitor.Width / 2.0) / scale - toastW / 2.0;
                toast.Top = (monitor.Top + monitor.Height / 2.0) / scale - toastH / 2.0;
                toast.Show();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    try { toast.Close(); } catch { }
                };
                timer.Start();
            }
            catch { }
        }

        #endregion

        #region Cleanup

        #region Working Set Floor

        // Between the scatter and return animations the overlay sits fully idle:
        // no CPU, no page faults. Windows' working-set manager therefore ages our
        // pages out and trims us (the "cliff" in the memory graph), and the first
        // input afterwards faults thousands of pages back at once — a stall right
        // at the start of the return animation, worse with more windows (more DWM
        // thumbnail surfaces mapped). Pin a floor under the working set while the
        // overlay is open and release it once hidden.
        private void ApplyWorkingSetFloor()
        {
            try
            {
                var proc = System.Diagnostics.Process.GetCurrentProcess();
                if (!wsFloorApplied)
                {
                    GetProcessWorkingSetSize(proc.Handle, out origWsMin, out origWsMax);
                    wsFloorApplied = true;
                }
                proc.Refresh();
                RaiseFloor(proc);
            }
            catch { }
        }

        // Runs on the 1s keepalive once the scatter animation has settled, so the
        // floor tracks the true DWM thumbnail working-set peak.
        private void RaiseWorkingSetFloorIfNeeded()
        {
            if (!wsFloorApplied || animationManager == null || animationManager.IsAnimating)
                return;
            try
            {
                var proc = System.Diagnostics.Process.GetCurrentProcess();
                proc.Refresh();
                RaiseFloor(proc);
            }
            catch { }
        }

        private void RaiseFloor(System.Diagnostics.Process proc)
        {
            const ulong MARGIN = 128UL * 1024 * 1024;
            const ulong HYST = 32UL * 1024 * 1024;
            const ulong CAP = 1024UL * 1024 * 1024;

            ulong desired = (ulong)proc.WorkingSet64 + MARGIN;
            if (desired > CAP) desired = CAP;
            if (desired <= wsFloorMinBytes + HYST) return;

            ulong max = origWsMax.ToUInt64();
            if (max < desired + MARGIN) max = desired + MARGIN;

            if (SetProcessWorkingSetSizeEx(proc.Handle, (UIntPtr)desired, (UIntPtr)max, QUOTA_LIMITS_HARDWS_MIN_ENABLE))
                wsFloorMinBytes = desired;
        }

        private void RestoreWorkingSet()
        {
            if (!wsFloorApplied) return;
            wsFloorApplied = false;
            wsFloorMinBytes = 0;
            try
            {
                var proc = System.Diagnostics.Process.GetCurrentProcess();
                SetProcessWorkingSetSizeEx(proc.Handle, origWsMin, origWsMax, 0);
            }
            catch { }
        }

        #endregion

        private void FullCleanup()
        {
            ResetFileDrag();
            appExposeRequest = null;
#if RUST_HYBRID_UI
            session.Model.CommitText("");
#else
            searchQuery = "";
#endif
            moveCancellation?.Cancel();
            CancelDrag();
            foreach (var view in views.ToArray()) view.CleanupView();
            foreach (var view in views.Where(v => !ReferenceEquals(v, this)).ToArray())
            {
                view.Close();
                views.Remove(view);
            }
            previewExpanded = false;
            previewKey.Release();
            scatterInteraction.ClearDismissRequest();
            RestoreWorkingSet();
            if (timerPeriodActive)
            {
                timeEndPeriod(1);
                timerPeriodActive = false;
            }
            SetThreadExecutionState(ES_CONTINUOUS);
            animationManager?.StopAllAnimations();
            thumbnailManager?.CleanupAllThumbnails();

            session.Select(default);
            activeView = null;

            desktopCaptureManager?.Cleanup();

            // Overlay is hidden by now, so reclaim scatter-time garbage off the
            // critical path with a non-blocking background collect.
            try { GC.Collect(2, GCCollectionMode.Optimized, blocking: false); } catch { }

            try
            {
                System.Diagnostics.Process.GetCurrentProcess().PriorityClass = normalPriorityClass;
            }
            catch { }
        }

        private void CleanupAndClose()
        {
            coordinator.CloseAllViews(null);
        }

        #endregion
    }
}
