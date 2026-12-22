using System.Runtime.InteropServices;
using System.Diagnostics.Tracing;
using System.Windows;
using System.Windows.Threading;

namespace WindowScatter
{
    [EventSource(Name = "AmonView-Shortcuts")]
    internal sealed class ShortcutEvents : EventSource
    {
        internal static readonly ShortcutEvents Source = new();
        [Event(1, Level = EventLevel.Informational)]
        public void Stage(string detail) => WriteEvent(1, detail);
    }

    public partial class MainWindow
    {
        private OverviewHotkeys? overviewHotkeys;
        private ShortcutRegistrations? shortcutRegistrations;
        private IntPtr shortcutHandle;
        private bool updatingShortcuts, shortcutsSuspended, contextualPrimary;
        private DispatcherTimer? shortcutReleaseTimer;
        private int shortcutTraceCount;
        private AppExposeRequest? appExposeRequest;
        partial void QueryShortcutRecording(ref bool recording);
        // Snapshot bits follow HotkeyParser: Ctrl=1, Alt=2, Shift=4, Win=8.
        partial void RecordOverviewShortcutKey(int virtualKey, int modifiers, bool isKeyDown);

        private void InitializeOverviewHotkeys(IntPtr handle)
        {
            if (!IsCoordinator) return;
            shortcutHandle = handle;
            shortcutRegistrations = new(handle, RegisterOverviewChord, UnregisterOverviewChord, key => Win32Interop.GetAsyncKeyState(key) < 0);
            overviewHotkeys = new(shortcutRegistrations.Register, shortcutRegistrations.Unregister,
                () => hookID != IntPtr.Zero && !isClosing && !shortcutRegistrations.Exhausted);
            if (!TryApplyOverviewHotkeys(settings.Hotkey, settings.AppExposeHotkey, out string error))
                Dispatcher.BeginInvoke(new Action(() => ReportShortcutError(error)), DispatcherPriority.Background);
            else if (error.Length != 0)
                Dispatcher.BeginInvoke(new Action(() => ReportShortcutLimitation(error)), DispatcherPriority.Background);
        }

        private bool RegisterOverviewChord(int slot, int id, OverviewHotkey key)
        {
#if RUST_HYBRID_UI
            int status = RustWindowActions.Register(shortcutHandle, id, key);
#else
            int status = RegisterHotKey(shortcutHandle, id, key.NativeModifiers | 0x4000, (uint)key.Key)
                ? 0 : Marshal.GetLastWin32Error();
#endif
            TraceShortcut("register", slot == OverviewHotkeys.NormalId ? "overview" : "app", status);
            return status == 0;
        }

        private bool UnregisterOverviewChord(int id) =>
#if RUST_HYBRID_UI
            RustWindowActions.Unregister(shortcutHandle, id);
#else
            UnregisterHotKey(shortcutHandle, id);
#endif

        private static readonly bool ShortcutTraceEnabled = Environment.GetEnvironmentVariable("MISSIONVIEW_SHORTCUT_TRACE") == "1";
        private static readonly string ShortcutTraceBuild = typeof(MainWindow).Assembly.GetCustomAttributes(
            typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "unknown";
        private void TraceShortcut(string stage, string slot = "-", int status = 0)
        {
            if (!ShortcutTraceEnabled || shortcutTraceCount >= 256) return;
            try
            {
                string detail = $"AmonShortcut seq={++shortcutTraceCount} ticks={System.Diagnostics.Stopwatch.GetTimestamp()} " +
                    $"build={ShortcutTraceBuild} mode=standard stage={stage} slot={slot} " +
                    $"rev={overviewHotkeys?.Revision ?? 0} generation={scatterInteraction.Generation} " +
                    $"ownForeground={scatterInteraction.IsOwnWindow(Win32Interop.GetForegroundWindow())} status={status}";
                ShortcutEvents.Source.Stage(detail);
                System.Diagnostics.Trace.WriteLine(detail);
            }
            catch (Exception ex) when (ex is EventSourceException or System.IO.IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                shortcutTraceCount = 256; // Disable a failed diagnostic sink without changing the input route.
            }
        }

        internal bool TryApplyOverviewHotkey(string hotkey, out string error)
            => TryApplyOverviewHotkeys(hotkey, settings.AppExposeHotkey, out error);

        internal bool TryApplyOverviewHotkeys(string hotkey, string? appExposeHotkey, out string error)
        {
            Dispatcher.VerifyAccess();
            if (!IsCoordinator) return coordinator.TryApplyOverviewHotkeys(hotkey, appExposeHotkey, out error);
            if (overviewHotkeys == null || updatingShortcuts || isClosing)
            {
                error = "The overview keyboard handler is unavailable. The previous shortcuts are unchanged.";
                System.Diagnostics.Trace.TraceError(error);
                return false;
            }
            updatingShortcuts = true;
            try
            {
                bool ok = overviewHotkeys.TryApply(hotkey, appExposeHotkey, contextualPrimary, hookID == IntPtr.Zero, out error);
                if (shortcutRegistrations?.Exhausted == true && !ok)
                    error = "Shortcut registration IDs are exhausted. Restart Amon View.";
                if (!ok) { System.Diagnostics.Trace.TraceError(error); return false; }
                if (hookID == IntPtr.Zero)
                    error = "Only registered Overview opening is available. App Exposé and shortcuts that need a physical target require the keyboard handler.";
                else if (!contextualPrimary && overviewHotkeys.Normal is { IsSystemTab: false } && !overviewHotkeys.NormalRegistered)
                    error = "Windows did not reserve the Overview shortcut. It can only work where the keyboard handler receives it.";
                shortcutInput.Reset();
                TraceShortcut(overviewHotkeys.NormalRegistered ? "bound-registered" : contextualPrimary ? "bound-contextual" : "bound-hook", "overview");
                if (overviewHotkeys.AppExpose != null) TraceShortcut("bound-press-target", "app");
                if (shortcutRegistrations?.PrimaryNeedsRenewal == true)
                    Dispatcher.BeginInvoke(new Action(RefreshShortcutOwnership), DispatcherPriority.Background);
                else if (shortcutsSuspended && !IsRecordingShortcut && !desktopCardsLocked)
                    Dispatcher.BeginInvoke(new Action(RefreshShortcutOwnership), DispatcherPriority.Background);
                return true;
            }
            finally { updatingShortcuts = false; }
        }

        private void RefreshShortcutOwnership()
        {
            if (!IsCoordinator || isClosing || overviewHotkeys == null || updatingShortcuts) return;
            bool suspend = IsRecordingShortcut || desktopCardsLocked;
            if (suspend)
            {
                shortcutReleaseTimer?.Stop();
                if (!shortcutsSuspended)
                {
                    shortcutsSuspended = true;
                    shortcutRegistrations?.InvalidateDeliveries();
                    if (!overviewHotkeys.Pause()) ReportShortcutError("Windows could not release a shortcut. Activation is paused.");
                }
                return;
            }
            bool park = scatterInteraction.IsOpen || isTransitioning || desktopHandoff != null || desktopToggle.RestorePending;
            bool renew = shortcutRegistrations?.PrimaryNeedsRenewal == true;
            if (!shortcutsSuspended && contextualPrimary == park && !renew) { shortcutReleaseTimer?.Stop(); return; }
            if (!OverviewShortcutPair.TryParse(settings.Hotkey, settings.AppExposeHotkey, out var pair, out _)) return;
            bool held = Win32Interop.GetAsyncKeyState(pair.Normal.Key) < 0;
            if (held) shortcutInput.DrainHeldKey(pair.Normal.Key);
            bool secondaryHeld = pair.AppExpose is { } app && Win32Interop.GetAsyncKeyState(app.Key) < 0;
            if ((!park && held) || shortcutsSuspended && (held || secondaryHeld))
            {
                // Wait for physical release, not elapsed time. No gesture is saved or replayed.
                if (shortcutReleaseTimer == null)
                {
                    shortcutReleaseTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
                    shortcutReleaseTimer.Tick += (_, _) => RefreshShortcutOwnership();
                }
                shortcutReleaseTimer.Start();
                return;
            }
            shortcutReleaseTimer?.Stop();
            shortcutsSuspended = false;
            if (!park && renew)
            {
                contextualPrimary = true;
                if (!TryApplyOverviewHotkeys(settings.Hotkey, settings.AppExposeHotkey, out var failure))
                {
                    shortcutsSuspended = true; ReportShortcutError(failure); return;
                }
            }
            contextualPrimary = park;
            if (!TryApplyOverviewHotkeys(settings.Hotkey, settings.AppExposeHotkey, out var error))
            {
                shortcutsSuspended = true;
                ReportShortcutError(error);
            }
        }

        private void ReportShortcutError(string error)
        {
            if (isClosing) return;
            System.Diagnostics.Trace.TraceWarning(error);
            MessageBox.Show(this, error, "Amon View", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void ReportShortcutLimitation(string message)
        {
            if (isClosing) return;
            System.Diagnostics.Trace.TraceWarning(message);
            trayIcon?.ShowBalloonTip(4000, "Amon View shortcuts", message, System.Windows.Forms.ToolTipIcon.Info);
        }

        private async System.Threading.Tasks.Task ToggleAppExposeAsync(WindowActivationTarget foreground,
            WindowActivationTarget applicationWindow, string? captureError, WindowActivationTarget? systemTabOrigin)
        {
            if (animationManager == null || isTransitioning || movingWindow) return;
            if (scatterInteraction.IsOpen || isScatterActive || IsVisible)
            {
                await ToggleScatterAsync();
                return;
            }
            if (!CanActivateScatter()) return;
            if (captureError != null)
            {
                ReportShortcutError($"App Expose could not identify the window under the pointer.\n{captureError}");
                return;
            }
            try
            {
                if (!ApplicationIdentityReader.IsEligiblePointedWindow(applicationWindow)) return;
                var request = AppExposeRequest.Capture(() => applicationWindow,
                    target => scatterInteraction.IsOwnWindow(target.Handle) || target.ProcessId == (uint)Environment.ProcessId,
                    ApplicationIdentityReader.Read, foreground);
                StartScatter(request, systemTabOrigin: systemTabOrigin);
            }
            catch (Exception ex) when (ex is ExternalException || ex is InvalidOperationException ||
                ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                System.Diagnostics.Trace.TraceWarning($"App Expose could not identify the window under the pointer: {ex}");
                MessageBox.Show(this, $"App Expose could not identify the window under the pointer.\n{ex.Message}",
                    "Amon View", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private Dictionary<IntPtr, List<WindowInfo>> EnumerateOverviewWindows()
        {
            appExposeRequest?.BeginEnumeration();
            var windows = windowEnumerator.EnumerateByMonitor(monitors, appExposeRequest, showMinimizedWindows,
                views.Select(v => v.monitor).ToArray(), showMinimizedInOverview: showMinimizedWindows);
            if (isScatterActive) return windows;

            // The executable name survives title changes, but never crosses an opening.
            var previous = views.SelectMany(v => v.overviewSources).ToDictionary(w => w.Identity);
            foreach (var window in windows.Values.SelectMany(group => group))
            {
                if (!previous.TryGetValue(window.Identity, out var old)) continue;
                window.ApplicationName = old.ApplicationName;
                window.ApplicationNameResolved = old.ApplicationNameResolved;
            }
            return windows;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
