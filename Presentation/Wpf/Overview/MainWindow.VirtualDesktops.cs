using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using static WindowScatter.Win32Interop;
#if RUST_HYBRID_UI
using SpacesStrip = WindowScatter.RustSpacesStrip;
#else
using SpacesStrip = WindowScatter.VirtualDesktopStrip;
#endif

namespace WindowScatter;

public partial class MainWindow
{
    private SpacesStrip? virtualDesktopStrip;
    private Button? FirstDesktopAction => virtualDesktopStrip?.FirstAction;
    private bool DesktopActionHasFocus => virtualDesktopStrip?.IsKeyboardFocusWithin == true;
    private Button? FocusedDesktopAction => DesktopActionHasFocus ? System.Windows.Input.Keyboard.FocusedElement as Button : null;
    private void FocusAdjacentDesktopAction(bool left) => virtualDesktopStrip?.FocusAdjacent(left);
    private bool desktopChromeReady;
    private Button? resumeOverviewInput;
    private bool continuedOverview;
    private Guid? overviewDesktop;
    private bool desktopObservationPending;
    private CancellationTokenSource? desktopHandoff;
    private readonly DesktopSurfacePlacement desktopPlacement = new();
    private Task<Guid?>? desktopPlacementRead;
    private bool desktopBandRefreshQueued;

    private bool CanChangeDesktop(DesktopCapabilities capability) => services.Desktops.Supports(capability) &&
        scatterInteraction.IsOpen && coordinator.desktopChromeReady && !BlocksThumbnailInput &&
        !coordinator.isClosing && !isTransitioning && !isScatterActive && !AnyAnimating && !coordinator.movingWindow &&
        !services.Desktops.Pending && services.Desktops.Snapshot is not null;

    private void ConfigureVirtualDesktopStrip()
    {
        var strip = virtualDesktopStrip = new SpacesStrip();
        strip.BeginEdit = () => coordinator.BeginDesktopEdit(strip);
        strip.CommitEdit = () => coordinator.SaveDesktopEditAsync(restoreFocus: true);
        strip.CancelOtherEdit = coordinator.CancelDesktopEdit;
        strip.PointerInvoke = point => coordinator.lastRailClick = (point, Environment.TickCount64);
        Panel.SetZIndex(strip, 2);
        ChromeCanvas.Children.Add(strip);
        strip.LayoutUpdated += OnDesktopCardLayoutUpdated;
        strip.PreviewViewportChanged += OnDesktopCardViewportChanged;
        strip.BackdropChanged += () => { if (desktopCardSurface.IsShowing) desktopCardSurface.SetBackdrop(strip.ActiveBackdrop); };
        Canvas.SetTop(strip, 64);

        var resume = resumeOverviewInput = new Button
        {
            Content = "Focus Overview", Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, Padding = new(10, 6, 10, 6)
        };
        resume.Click += (_, _) =>
        {
            if (!coordinator.continuedOverview || !CanUseSearch) return;
            FocusOverviewInput();
            RefreshResumeOverviewInput();
        };
        Panel.SetZIndex(resume, 2);
        Canvas.SetTop(resume, 16);
        Canvas.SetRight(resume, 16);
        ChromeCanvas.Children.Add(resume);
    }

    private void RefreshResumeOverviewInput()
    {
        if (resumeOverviewInput is not { } resume) return;
        // Leave keyboard focus with Windows until the user clicks the resumed overview.
        resume.Visibility = IsCoordinator && continuedOverview && desktopChromeReady && CanUseSearch &&
            !scatterInteraction.IsOwnWindow(GetForegroundWindow()) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LayoutVirtualDesktopStrip(double width)
    {
        if (virtualDesktopStrip is not { } strip) return;
        if (width > 0 && monitor != null && coordinator.desktopChromeReady && desktopBandEligible &&
            Math.Abs(PlannedDesktopBand() - attemptedDesktopBand) > 1)
            coordinator.QueueDesktopBandRefresh();
        if (!reserveDesktopBand) strip.Visibility = Visibility.Collapsed;
        else
        {
            if (width <= 0 || monitor == null || strip.DesktopCount == 0) return;
            var placement = PlanDesktopStrip(width);
            bool fits = placement.Bottom + 180 <= OverviewContentHeight / currentDpiScale &&
                placement.Bottom <= appliedDesktopBand + 1;
            strip.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
            if (!fits && strip.Editing != null) coordinator.CancelDesktopEdit();
            if (fits) strip.Position(placement);
        }
    }

    private void QueueDesktopBandRefresh()
    {
        if (desktopBandRefreshQueued || !CanReconcileOverviewWindows) return;
        desktopBandRefreshQueued = true;
        int generation = scatterInteraction.Generation;
        Dispatcher.BeginInvoke(() =>
        {
            desktopBandRefreshQueued = false;
            if (CanObserveDesktops(generation) && CanReconcileOverviewWindows &&
                views.Any(v => Math.Abs(v.PlannedDesktopBand() - v.attemptedDesktopBand) > 1)) RefreshOverviewWindows();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private DesktopRailPlacement PlanDesktopStrip(double width)
    {
        var strip = virtualDesktopStrip!;
        double search = SearchPanel.IsVisible && SearchPanel.Opacity > 0 ? Canvas.GetTop(SearchPanel) + SearchPanel.ActualHeight : 0;
        double right = resumeOverviewInput?.IsVisible == true ? Math.Max(124, resumeOverviewInput.ActualWidth + 24) : 12;
        return strip.Layout(width, monitor.Height / currentDpiScale, (double)monitor.Width / monitor.Height, strip.FontScale,
            services.Desktops.Snapshot?.Ordered.Length ?? 3, services.Desktops.Supports(DesktopCapabilities.Create), search, right);
    }

    private double PlannedDesktopBand()
    {
        if (!desktopBandEligible || !settings.EnableVirtualDesktopStrip || virtualDesktopStrip == null || monitor == null ||
            (coordinator.desktopChromeReady && services.Desktops.Snapshot == null))
            return WindowLayoutCalculator.ToolbarHeight;
        var p = PlanDesktopStrip(Width);
        return p.Bottom + 180 > OverviewContentHeight / currentDpiScale ? WindowLayoutCalculator.ToolbarHeight :
            Math.Max(WindowLayoutCalculator.ToolbarHeight, Math.Ceiling(p.Bottom));
    }

    private void HideDesktopChrome()
    {
        coordinator.InvalidateDesktopCards();
        coordinator.InvalidateDesktopWallpapers();
        coordinator.desktopChromeReady = false;
        coordinator.continuedOverview = false;
        coordinator.overviewDesktop = null;
        coordinator.CancelDesktopEdit();
        coordinator.catalogFor = coordinator.loadedCatalogFor = null;
        coordinator.desktopLabels = null;
        desktopEnter.Disarm();
        foreach (var view in views)
        {
            if (view.virtualDesktopStrip is { } strip) strip.Visibility = Visibility.Collapsed;
            if (view.resumeOverviewInput is { } resume) resume.Visibility = Visibility.Collapsed;
        }
    }

    private async Task RefreshVirtualDesktopStripAsync(int generation)
    {
        if (!desktopChromeReady) return;
        try
        {
            await services.Desktops.OpenAsync();
            if (!CanObserveDesktops(generation)) return;
            foreach (var view in views) view.RenderVirtualDesktopStrip();

        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Could not refresh the virtual desktop strip: {error}");
        }
    }

    private bool CanObserveDesktops(int generation) => desktopChromeReady && settings.EnableVirtualDesktopStrip &&
        !isClosing && scatterInteraction.IsOpen && generation == scatterInteraction.Generation;

    private async Task<bool> ObserveDesktopAsync()
    {
        int generation = scatterInteraction.Generation;
        if (!CanObserveDesktops(generation)) return true;
        if (desktopObservationPending || services.Desktops.Pending) return false;
        desktopObservationPending = true;
        int observation = services.Desktops.ObservationVersion;
        try
        {
            var read = await services.Desktops.ObserveAsync();
            bool StillCurrent() => observation == services.Desktops.ObservationVersion && !services.Desktops.Pending &&
                CanObserveDesktops(generation) && CanReconcileOverviewWindows;
            if (!StillCurrent()) return false;
            if (read.Snapshot is not { } observed)
            {
                InvalidateDesktopCards();
                SuspendDesktopWallpapers();
                if (services.Desktops.SuspendObservation())
                    foreach (var view in views) view.RenderVirtualDesktopStrip();
                return true;
            }
            if (overviewDesktop is null)
            {
                var placement = await ReadOverviewDesktopAsync();
                if (!StillCurrent()) return false;
                overviewDesktop = placement;
            }
            if (editingRail?.Editing is { } draft && !draft.Snapshot.Matches(observed))
            {
                if (draft.Snapshot.Active != observed.Active && !savingAlias)
                    await SaveDesktopEditAsync(observed);
                if (ReferenceEquals(editingRail?.Editing, draft)) CancelDesktopEdit();
                if (!StillCurrent()) return false;
            }
            if (overviewDesktop is { } source && source != observed.Active)
            {
                await ContinueOverviewOnDesktopAsync(observed.Active);
                return false;
            }
            if (services.Desktops.UpdateObservation(observed, out bool resumed))
            {
                InvalidateDesktopCards();
                if (!resumed) InvalidateDesktopWallpapers();
                foreach (var view in views) view.RenderVirtualDesktopStrip();
            }
            _ = RefreshDesktopCardsAsync(generation);
            _ = RefreshDesktopWallpapersAsync(generation, observed);
            return true;
        }
        finally { desktopObservationPending = false; }
    }

    private async Task<Guid?> ReadOverviewDesktopAsync()
    {
        if (desktopPlacementRead is { IsCompleted: false }) return null;
        var read = desktopPlacementRead = Task.Run(() => CurrentVirtualDesktop.ReadId(hostHandle));
        try { return await read.WaitAsync(TimeSpan.FromMilliseconds(250)); }
        catch (Exception error) when (error is TimeoutException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not read the overview desktop: {error.Message}");
            return null;
        }
    }

    private Task<bool> PlaceOverviewAsync(Guid target, IntPtr[] surfaces, CancellationToken cancellation)
    {
        return desktopPlacement.PlaceAsync(() =>
        {
            try { return CurrentVirtualDesktop.PlaceOwnedSurfaces(target, surfaces, cancellation); }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning($"Could not relocate Overview surfaces: {error}");
                return false;
            }
        }, cancellation);
    }

    private async Task ContinueOverviewOnDesktopAsync(Guid target)
    {
        if (!settings.EnableVirtualDesktopStrip || desktopHandoff is not null || !scatterInteraction.IsOpen) return;
        if (session.TakeCloseRequest(busy: false, visible: true) != OverviewCloseRequest.None)
        {
            CancelSessionImmediately(reactivatePrevious: false);
            return;
        }
        if (!scatterInteraction.TryBeginClose(null, out _)) return;
        int generation = scatterInteraction.Generation;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        desktopHandoff = cancellation;
        isTransitioning = true;
        try
        {
            HideAllViews();
            FullCleanup();
            var surfaces = new[] { hostHandle, chromeHandle };
            bool Current() => ReferenceEquals(desktopHandoff, cancellation) && !isClosing &&
                generation == scatterInteraction.Generation && !scatterInteraction.IsOpen && settings.EnableVirtualDesktopStrip;
            var destination = await DesktopSurfacePlacement.FollowAsync(target,
                (id, token) => PlaceOverviewAsync(id, surfaces, token), services.Desktops.ObserveAsync, Current, cancellation.Token);
            if (cancellation.IsCancellationRequested || !Current()) return;
            if (destination is null)
            {
                System.Diagnostics.Trace.TraceWarning("Could not place the overview on the confirmed desktop.");
                return;
            }
            desktopHandoff = null;
            isTransitioning = false;
            StartScatter(continuedDesktop: destination);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            System.Diagnostics.Trace.TraceInformation("Overview desktop handoff cancelled or exceeded its deadline.");
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not continue Overview on the destination: {error}");
        }
        finally
        {
            if (ReferenceEquals(desktopHandoff, cancellation))
            {
                desktopHandoff = null;
                isTransitioning = false;
            }
        }
    }

    private void RenderVirtualDesktopStrip()
    {
        var state = services.Desktops;
        bool visible = reserveDesktopBand && coordinator.desktopChromeReady && scatterInteraction.IsOpen && settings.EnableVirtualDesktopStrip;
        if (visible && state.Snapshot is { } current) coordinator.LoadDesktopLabels(current);
        virtualDesktopStrip!.Render(visible ? state.Snapshot : null, state.Pending,
            state.Supports(DesktopCapabilities.Switch) ? (snapshot, id) => coordinator.ChangeVirtualDesktopAsync(id, displayed: snapshot, origin: this) : null,
            state.Supports(DesktopCapabilities.Move), state.CanSwitchTo,
            state.Supports(DesktopCapabilities.Create) ? snapshot => coordinator.ChangeVirtualDesktopAsync(null, displayed: snapshot, origin: this) : null,
            state.PendingRailAction, settings.AllowsMotion(SystemParameters.ClientAreaAnimation), coordinator.continuedOverview,
            coordinator.desktopLabels, DesktopRailButton.Theme(settings.SelectionBorderColor, SystemParameters.WindowGlassColor));
        LayoutSearchPanel(chromeWindow.ActualWidth, chromeWindow.ActualHeight);
    }

    private (bool OverStrip, Guid? Target) VirtualDesktopAt(POINT cursor)
    {
        foreach (var view in views)
        {
            if (view.virtualDesktopStrip is not { IsVisible: true } strip ||
                !DragPreviewGeometry.Contains(view.DragMonitorBounds, cursor.X, cursor.Y)) continue;
            var point = strip.PointFromScreen(new Point(cursor.X, cursor.Y));
            var drop = DesktopRailDrop.At(point.X, point.Y, strip.RenderSize.Width, strip.RenderSize.Height,
                () => strip.IsEnabled && CanChangeDesktop(DesktopCapabilities.Move) ? services.Desktops.Snapshot : null, () =>
            {
                for (DependencyObject? hit = strip.InputHitTest(point) as DependencyObject;
                    hit is Visual && hit != strip; hit = VisualTreeHelper.GetParent(hit))
                    if (hit is FrameworkElement { Tag: Guid id }) return id;
                return null;
            });
            if (drop.OverStrip) return drop;
        }
        return default;
    }

    private void AddVirtualDesktopMoveMenu(ContextMenu menu, WindowThumb thumb)
    {
        if (!CanChangeDesktop(DesktopCapabilities.Move) || thumb.WasMinimized || services.Desktops.Snapshot is not { } snapshot) return;
        var move = new MenuItem { Header = "Move to desktop" };
        for (int i = 0; i < snapshot.Ordered.Length; i++)
        {
            Guid target = snapshot.Ordered[i];
            if (target == snapshot.Active) continue;
            var item = new MenuItem { Header = $"Desktop {i + 1}" };
            item.Click += async (_, _) =>
            {
                menu.IsOpen = false;
                if (ReferenceEquals(snapshot, services.Desktops.Snapshot))
                    await coordinator.ChangeVirtualDesktopAsync(target, thumb.Identity);
            };
            move.Items.Add(item);
        }
        if (move.Items.Count != 0) menu.Items.Add(move);
    }

    private async Task ChangeVirtualDesktopAsync(Guid? target, WindowActivationTarget? window = null, DesktopSnapshot? displayed = null,
        MainWindow? origin = null)
    {
        if (!CanChangeDesktop(target is null ? DesktopCapabilities.Create :
            window is null ? DesktopCapabilities.Switch : DesktopCapabilities.Move)) return;
        if (target is null && displayed is null) return;
        var foreground = window is null ? GetForegroundWindow() : IntPtr.Zero;
        if (window is null && !scatterInteraction.IsOwnWindow(foreground)) return;
        if (window is { } selection && (windowActivation.Capture(selection.Handle) != selection ||
            !AllThumbs().Any(thumb => thumb.Identity == selection && !thumb.IsFiltered && !thumb.WasMinimized))) return;
        int generation = scatterInteraction.Generation;
        try
        {
            if (savingAlias) return;
            if (editingRail?.Editing != null)
            {
                if (target == null || window != null) { CancelDesktopEdit(); return; }
                if (!await SaveDesktopEditAsync() || !CanObserveDesktops(generation) ||
                    !ReferenceEquals(displayed, services.Desktops.Snapshot) || foreground != GetForegroundWindow() ||
                    !CanChangeDesktop(DesktopCapabilities.Switch)) return;
            }
            InvalidateDesktopCards();
            InvalidateDesktopWallpapers();
            var task = target is { } destination ? services.Desktops.ChangeAsync(destination, window, displayed, foreground) :
                services.Desktops.CreateAsync(displayed!, foreground);
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (services.Desktops.Pending && window is null) origin?.virtualDesktopStrip?.AnnouncePending(target);
            var result = await task;
            if (!scatterInteraction.IsOpen || generation != scatterInteraction.Generation) return;
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (window is null)
            {
                if (result == DesktopChange.Confirmed && services.Desktops.Snapshot is { } after && after.Active != displayed?.Active)
                    await ContinueOverviewOnDesktopAsync(after.Active);
                else if (result is DesktopChange.Unconfirmed or DesktopChange.Rejected or DesktopChange.StaleSelection)
                    origin?.AnnounceRailFailure();
            }
            else if (result == DesktopChange.Confirmed)
                CancelSessionImmediately();
            else if (result == DesktopChange.Unconfirmed)
                ReportMoveError(new InvalidOperationException(services.Desktops.Unavailable), desktopAction: true);
            else if (result == DesktopChange.Rejected)
                ReportMoveError(new InvalidOperationException(target is null
                    ? "A new desktop could not be requested. Release any held keys and keep Overview in focus."
                    : "Windows rejected the desktop action. Release any held keys and select the desktop again."), desktopAction: true);
            else if (result == DesktopChange.StaleSelection)
                ReportMoveError(new InvalidOperationException(services.Desktops.Unavailable ??
                    "The desktop list changed. Select a desktop again."), desktopAction: true);
        }
        catch (Exception error)
        {
            if (generation != scatterInteraction.Generation || !scatterInteraction.IsOpen)
            {
                System.Diagnostics.Trace.TraceError($"Desktop action failed after Overview closed: {error}");
                return;
            }
            services.Desktops.Close();
            if (window is null && displayed is not null) services.Desktops.InvalidateRailAction(displayed, target);
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (window is not null) ReportMoveError(error, desktopAction: true);
            else
            {
                System.Diagnostics.Trace.TraceError($"Desktop rail action failed: {error}");
                origin?.AnnounceRailFailure();
            }
        }
        finally
        {
            // Keep pending until the old dispatch drains, then refresh any newer strip.
            if (!isClosing && scatterInteraction.IsOpen && generation != scatterInteraction.Generation &&
                desktopChromeReady && settings.EnableVirtualDesktopStrip && !services.Desktops.Pending)
                _ = RefreshVirtualDesktopStripAsync(scatterInteraction.Generation);
        }
    }

    private void AnnounceRailFailure()
    {
        var state = services.Desktops;
        if ((state.Unavailable ?? state.ActionNotice) is not { } message) return;
        System.Diagnostics.Trace.TraceInformation($"Desktop action: {message}");
        if (chromeWindow.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(chromeWindow)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.MostRecent, message, "DesktopRailAction");
    }
}
