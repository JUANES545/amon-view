using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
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
    private Task<DesktopSurfaceLocation>? desktopPlacementRead;
    private Task<DesktopSurfaceLocation>? desktopGestureRead;
    private (int Generation, int Observation) placementTicket;
    private bool desktopBandRefreshQueued;
    private int? desktopReservationCount;
    private bool desktopReservationCreate;
    private OverviewDesktopState.Opening? desktopOpening;
    private Task<DesktopSurfaceLocation>? openingLocation;
    private bool waitingForDesktopDrain;
    private bool desktopLayoutDeferred;
    private int railFocusRevision;
    private int tracedPublication = -1, tracedAction = -1;
    private static void TraceRail(string stage, int generation)
    {
        if (Environment.GetEnvironmentVariable("MISSIONVIEW_RAILTRACE") == "1")
            System.Diagnostics.Trace.TraceInformation($"Desktop rail stage={stage}; generation={generation}; ticks={System.Diagnostics.Stopwatch.GetTimestamp()}; frequency={System.Diagnostics.Stopwatch.Frequency}");
    }
    private bool DesktopGestureArmed => coordinator.drag.IsPressed || desktopEnter.IsHeld || previewKey.IsHeld ||
        System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;

    private bool CanChangeDesktop(DesktopCapabilities capability) => settings.EnableVirtualDesktopStrip &&
        (services.Desktops.RailCapabilities(coordinator.desktopCardNotifications) & capability) == capability &&
        scatterInteraction.IsOpen && coordinator.desktopChromeReady && !BlocksThumbnailInput &&
        !coordinator.isClosing && !isTransitioning && !isScatterActive && !AnyAnimating && !coordinator.movingWindow &&
        !services.Desktops.Pending && services.Desktops.DisplaySnapshot is { } snapshot && snapshot.Active == coordinator.overviewDesktop;

    private bool CanReorderDesktop(MainWindow origin) => CanChangeDesktop(DesktopCapabilities.Reorder) &&
        CanObserveDesktops(scatterInteraction.Generation) && !drag.IsPressed && !windowClose.HasPending &&
        !moveOperation.IsPending && !navigationPending && !iconGesture.IsPressed && iconCommand == null &&
        !previewKey.IsHeld && !desktopEnter.IsHeld && editingRail == null && !savingAlias &&
        !views.Any(v => v.openMoveMenus.Count != 0 || v.composingSearchText || v.animationManager.IsPreviewAnimating ||
            v != origin && v.virtualDesktopStrip?.ReorderBusy == true);

    private void ConfigureVirtualDesktopStrip()
    {
        var strip = virtualDesktopStrip = new SpacesStrip();
        strip.OriginAvailable = () => IsRailOrigin(GetForegroundWindow());
        strip.ReorderAvailable = () => coordinator.CanReorderDesktop(this);
        strip.EditingOnAnotherDisplay = () => coordinator.editingRail?.Editing != null;
        strip.MotionEnabled = () => settings.AllowsMotion(SystemParameters.ClientAreaAnimation);
        strip.ImeStroke = coordinator.aliasImeStroke;
        strip.BeginEdit = () => coordinator.BeginDesktopEdit(strip);
        strip.CommitEdit = () => coordinator.SaveDesktopEditAsync(restoreFocus: true);
        strip.CancelOtherEdit = coordinator.CancelDesktopEdit;
        strip.PointerInvoke = point => coordinator.lastRailClick = (point, Environment.TickCount64);
        Panel.SetZIndex(strip, 2);
        ChromeCanvas.Children.Add(strip);
        strip.LayoutUpdated += OnDesktopCardLayoutUpdated;
        strip.PreviewViewportChanged += OnDesktopCardViewportChanged;
        Canvas.SetTop(strip, 64);

        var resume = resumeOverviewInput = new Button
        {
            Content = "Focus Overview", ToolTip = "Focus Overview to resume private window previews.", Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, Padding = new(10, 6, 10, 6)
        };
        resume.Click += (_, _) =>
        {
            if (!coordinator.continuedOverview || !CanUseSearch) return;
            FocusOverviewInput();
            RefreshResumeOverviewInput();
            if (services.Desktops.DisplaySnapshot is { } snapshot)
                _ = coordinator.RefreshCardContentAsync(scatterInteraction.Generation, snapshot);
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
        if (!coordinator.desktopChromeReady || !scatterInteraction.IsOpen || !settings.EnableVirtualDesktopStrip ||
            width <= 0 || monitor == null || Math.Abs(width - monitor.Width / currentDpiScale) > 1)
        {
            strip.Visibility = Visibility.Collapsed;
            return;
        }
        if (desktopBandEligible &&
            Math.Abs(PlannedDesktopBand() - attemptedDesktopBand) > 1)
            coordinator.QueueDesktopBandRefresh();
        if (!reserveDesktopBand) strip.Visibility = Visibility.Collapsed;
        else
        {
            if (strip.DesktopCount == 0) return;
            var placement = PlanDesktopStrip(width, strip.DesktopCount, strip.HasCreate, strip.HasPrepend);
            bool fits = placement.Bottom + 180 <= OverviewContentHeight / currentDpiScale &&
                placement.Bottom <= appliedDesktopBand + 1;
            if (fits && (strip.Placement != placement || strip.Visibility != Visibility.Visible) && DesktopGestureArmed
#if AMON_PRODUCTION
                && !coordinator.Carrying && !(strip.Placement == null && coordinator.PublishingHeldDesktop)
#endif
                )
            {
                desktopLayoutDeferred = true;
                strip.Visibility = Visibility.Collapsed;
            }
            else if (fits)
            {
                desktopLayoutDeferred = false; strip.Position(placement);
                int generation = scatterInteraction.Generation;
                if (strip.IsVisible && tracedPublication != generation)
                {
                    tracedPublication = generation; TraceRail("first-visible", generation);
                }
                if (strip.IsVisible && tracedAction != generation && strip.FirstAction is { IsEnabled: true })
                {
                    tracedAction = generation; TraceRail("first-action", generation);
                }
            }
            else
            {
                strip.Visibility = Visibility.Collapsed;
                if (strip.Editing != null) coordinator.CancelDesktopEdit();
            }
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

    private DesktopRailPlacement PlanDesktopStrip(double width, int count, bool create, bool prepend)
    {
        var strip = virtualDesktopStrip!;
        double search = SearchPanel.IsVisible && SearchPanel.Opacity > 0 ? Canvas.GetTop(SearchPanel) + SearchPanel.ActualHeight : 0;
        double right = IsCoordinator && coordinator.continuedOverview ? Math.Max(124, (resumeOverviewInput?.ActualWidth ?? 0) + 24) : 12;
        return strip.Layout(width, monitor.Height / currentDpiScale, (double)monitor.Width / monitor.Height, strip.FontScale,
            count, create, search, right, prepend);
    }

    private double PlannedDesktopBand()
    {
        if (!desktopBandEligible || !settings.EnableVirtualDesktopStrip || virtualDesktopStrip == null || monitor == null)
            return WindowLayoutCalculator.ToolbarHeight;
        var p = PlanDesktopStrip(Width, desktopReservationCount ?? 1, desktopReservationCreate,
            desktopReservationCreate && services.Desktops.Supports(DesktopCapabilities.Prepend));
        return p.ReserveBand(OverviewContentHeight / currentDpiScale, desktopReservationCount.HasValue, SystemParameters.HorizontalScrollBarHeight);
    }

    private void HideDesktopChrome()
    {
        coordinator.desktopChromeReady = false;
        coordinator.continuedOverview = false;
        coordinator.ClearDesktopObservation();
        desktopEnter.Disarm();
        foreach (var view in views)
        {
            if (view.virtualDesktopStrip is { } strip) strip.Visibility = Visibility.Collapsed;
            if (view.resumeOverviewInput is { } resume) resume.Visibility = Visibility.Collapsed;
        }
    }

    private void ClearDesktopObservation()
    {
        desktopOpening = null;
        openingLocation = null;
        waitingForDesktopDrain = false;
        CancelCatalogRead();
        desktopScenes = null;
        overviewDesktop = null;
        CancelDesktopEdit();
        foreach (var view in views) view.desktopLayoutDeferred = false;
        InvalidateDesktopCards();
        InvalidateDesktopWallpapers();
    }

    private void ResetDesktopStrip()
    {
        desktopHandoff?.Cancel();
        bool ordinary = scatterInteraction.IsOpen && fileDrag == null && appExposeRequest == null;
        // A gesture bound to the old layout must not land on the reflowed grid.
        if (ordinary && (!desktopChromeReady || !CanReconcileOverviewWindows || DesktopGestureArmed ||
            editingRail != null || views.Any(v => v.virtualDesktopStrip?.ReorderBusy == true)))
            CancelSessionImmediately(reactivatePrevious: false);

        var focused = views.FirstOrDefault(view => view.DesktopActionHasFocus);
        services.Desktops.Close();
        ClearDesktopObservation();
        desktopEnter.Disarm();
        foreach (var view in views)
        {
            view.desktopReservationCount = null;
            view.desktopReservationCreate = services.Desktops.Supports(DesktopCapabilities.Create);
            view.ClearDesktopBand();
        }
        if (!ordinary || !scatterInteraction.IsOpen) return;
        RefreshOverviewWindows(desktopStripChanged: true);
        if (focused != null && focused.CanUseSearch && focused.IsRailOrigin(GetForegroundWindow()))
            focused.FocusOverviewInput();
        if (settings.EnableVirtualDesktopStrip && scatterInteraction.IsOpen)
            _ = RefreshVirtualDesktopStripAsync(scatterInteraction.Generation);
    }

    private void PrepareDesktopOpening(DesktopSnapshot? destination = null)
    {
        desktopOpening = services.Desktops.PrepareOpening(destination);
        waitingForDesktopDrain = services.Desktops.Pending;
    }

    private async Task WarmDesktopCatalogAsync(OverviewDesktopState.Opening opening, int generation)
    {
        var read = await opening.Read;
        if (ReferenceEquals(desktopOpening, opening) && opening.Version == services.Desktops.ObservationVersion &&
            scatterInteraction.IsOpen && generation == scatterInteraction.Generation && read.Snapshot is { } snapshot)
        {
            TraceRail("valid-list", generation);
            await LoadDesktopLabels(snapshot);
        }
    }

    private async Task RefreshVirtualDesktopStripAsync(int generation)
    {
        if (!CanObserveDesktops(generation) || !views.Any(v => v.reserveDesktopBand)) return;
        if (desktopOpening == null) PrepareDesktopOpening();
        if (desktopOpening is not { } opening) return;
        var budget = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var location = openingLocation ??= ReadOverviewDesktopAsync();
            bool Current() => ReferenceEquals(opening, desktopOpening) && CanObserveDesktops(generation) && IsVisible
#if AMON_PRODUCTION
                && (!drag.IsPressed || ReferenceEquals(pressedOpening, opening))
#endif
                ;
            Task Budget() => Task.Delay((int)Math.Max(0, 100 - budget.ElapsedMilliseconds));
            bool shown = await services.Desktops.PublishOpeningAsync(opening, location, Current, LoadDesktopLabels, Budget, published =>
            {
                overviewDesktop = published.Active;
                TraceRail(services.Desktops.Snapshot != null ? "assigned-host" : "current-host-rail", generation);
#if AMON_PRODUCTION
                BindDesktopPress(opening, published);
#endif
                foreach (var view in views) view.RenderVirtualDesktopStrip();
            });
            if (!shown && Current() && services.Desktops.WithdrawMembership())
            {
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
                CancelDesktopEdit();
                foreach (var view in views) view.RenderVirtualDesktopStrip();
            }
            if (shown && Current() && services.Desktops.DisplaySnapshot is { } ready)
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                if (Current()) _ = RefreshCardContentAsync(generation, ready);
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Could not refresh the virtual desktop strip: {error}");
        }
        finally
        {
            if (ReferenceEquals(opening, desktopOpening)) { desktopOpening = null; openingLocation = null; }
        }
    }

    private bool CanObserveDesktops(int generation) => desktopChromeReady && settings.EnableVirtualDesktopStrip &&
        !desktopCardsLocked && !isClosing && scatterInteraction.IsOpen && generation == scatterInteraction.Generation &&
        generation != topologyCancellationGeneration;

    private async Task<bool> ObserveDesktopAsync()
    {
        int generation = scatterInteraction.Generation;
        if (!CanObserveDesktops(generation) || !views.Any(v => v.reserveDesktopBand)) return true;
        foreach (var view in views)
            if (view.desktopLayoutDeferred && !view.DesktopGestureArmed) view.LayoutVirtualDesktopStrip(view.chromeWindow.ActualWidth);
        if (desktopObservationPending || services.Desktops.Pending) return false;
        desktopObservationPending = true;
        int observation = services.Desktops.ObservationVersion;
        try
        {
            var read = await services.Desktops.ObserveAsync();
            bool StillCurrent() => observation == services.Desktops.ObservationVersion && !services.Desktops.Pending &&
                CanObserveDesktops(generation) && CanReconcileOverviewWindows;
            if (!StillCurrent()) return false;
            if (read.Deferred) return true;
            if (read.Snapshot is not { } observed)
            {
                if (desktopOpening != null) CancelCatalogRead();
                CancelDesktopEdit();
                InvalidateDesktopCards();
                SuspendDesktopWallpapers();
                if (services.Desktops.SuspendObservation(read))
                    foreach (var view in views) view.RenderVirtualDesktopStrip();
                return true;
            }
            var placement = await ReadOverviewDesktopAsync();
            if (!StillCurrent()) return false;
            if (overviewDesktop is { } source && source != observed.Active)
            {
                InvalidateDesktopIcons();
                bool exact = services.Desktops.Snapshot != null && !placement.CurrentWithoutId &&
                    (placement.Assigned == source || placement.Assigned == observed.Active);
                if (!services.Desktops.CanAcceptObservation(observed) || !exact && !placement.Corroborates(observed.Active))
                {
                    CancelSessionImmediately(reactivatePrevious: false);
                    return false;
                }
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
                if (editingRail?.Editing != null && !savingAlias && desktopCardNotifications) await SaveDesktopEditAsync(observed);
                if (!StillCurrent()) return false;
                await ContinueOverviewOnDesktopAsync(observed, exact);
                return false;
            }
            if (!placement.Corroborates(observed.Active) || placement.CurrentWithoutId && services.Desktops.Snapshot != null)
            {
                CancelDesktopEdit();
                InvalidateDesktopCards();
                InvalidateDesktopWallpapers();
                services.Desktops.SuspendObservation();
                overviewDesktop = null;
                foreach (var view in views) view.RenderVirtualDesktopStrip();
                if (!placement.Corroborates(observed.Active)) return true;
            }
            if (services.Desktops.DisplaySnapshot?.Matches(observed) == true)
            {
                var capabilities = services.Desktops.RailCapabilities(desktopCardNotifications);
                foreach (var view in views)
                    if (view.virtualDesktopStrip is { DesktopCount: > 0 } strip && editingRail?.Editing == null &&
                        (strip.HasPrepend != capabilities.HasFlag(DesktopCapabilities.Prepend) ||
                        strip.HasClose != capabilities.HasFlag(DesktopCapabilities.Close) ||
                        strip.HasReorder != capabilities.HasFlag(DesktopCapabilities.Reorder)))
                        view.RenderVirtualDesktopStrip();
            }
            if (overviewDesktop is null || services.Desktops.Snapshot == null)
            {
                var previous = services.Desktops.DisplaySnapshot;
                bool same = previous?.Matches(observed) == true;
                if (!same && services.Desktops.WithdrawMembership())
                {
                    CancelDesktopEdit();
                    foreach (var view in views) view.RenderVirtualDesktopStrip();
                }
                // Changing authority replaces the view ticket even if Explorer's list is equivalent.
                PrepareDesktopOpening(same && placement.CurrentWithoutId ? previous : observed);
                openingLocation = Task.FromResult(placement);
                await RefreshVirtualDesktopStripAsync(generation);
                return CanObserveDesktops(generation);
            }
            if (editingRail?.Editing is { } draft && !draft.Snapshot.Matches(observed)) CancelDesktopEdit();
            if (services.Desktops.UpdateObservation(observed, out bool resumed))
            {
                InvalidateDesktopCards();
                if (!resumed) InvalidateDesktopWallpapers();
                foreach (var view in views) view.RenderVirtualDesktopStrip();
            }
            _ = RefreshCardContentAsync(generation, observed);
            return true;
        }
        finally { desktopObservationPending = false; }
    }

    private async Task<DesktopSurfaceLocation> ReadOverviewDesktopAsync(bool gesture = false)
    {
        var ticket = (scatterInteraction.Generation, services.Desktops.ObservationVersion);
        var read = gesture ? desktopGestureRead : desktopPlacementRead;
        if (read is { IsCompleted: false })
        {
            if (gesture || ticket != placementTicket) return default;
        }
        else
        {
            var handles = views.SelectMany(v => new[] { v.hostHandle, v.chromeHandle }).ToArray();
            read = Task.Run(() =>
            {
                try { return DesktopSurfaceLocation.Combine(handles.Select(h => CurrentVirtualDesktop.ReadId(h))); }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning($"Could not locate the Overview surface: {error.GetType().Name}.");
                    return default(DesktopSurfaceLocation);
                }
            });
            if (gesture) desktopGestureRead = read;
            else { desktopPlacementRead = read; placementTicket = ticket; }
        }
        try { return await read.WaitAsync(TimeSpan.FromMilliseconds(250)); }
        catch (TimeoutException error)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not read the overview desktop: {error.Message}");
            return default;
        }

    }

    private async Task<DesktopRead> ConfirmPrivateDesktopAsync(DesktopSnapshot snapshot, int generation)
    {
        bool Current() => CanObserveDesktops(generation) &&
            ReferenceEquals(snapshot, services.Desktops.DisplaySnapshot);
        var unavailable = new DesktopRead(null, "Windows could not verify the desktop for previews.");
        if (!Current()) return unavailable;
        var read = await services.Desktops.ObserveAsync();
        if (!Current() || read.Snapshot is not { } latest || !snapshot.Matches(latest)) return unavailable;
        var placement = await ReadOverviewDesktopAsync();
        if (!Current() || !placement.Corroborates(snapshot.Active)) return unavailable;
        if (!placement.CurrentWithoutId) return read;
        var fresh = await services.Desktops.ObserveAsync();
        return Current() && fresh.Snapshot is { } confirmed && snapshot.Matches(confirmed) ? fresh : unavailable;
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

    private bool IsRailOrigin(IntPtr foreground) => foreground != IntPtr.Zero && IsVisible && chromeWindow.IsVisible &&
        (foreground == chromeHandle || foreground == hostHandle) && !chromeClosed;

    private async Task<bool> VerifyRailGestureAsync(MainWindow origin, IntPtr foreground, DesktopSnapshot displayed, int generation)
    {
        int focus = origin.railFocusRevision;
        bool Current() => CanObserveDesktops(generation) && desktopCardNotifications && views.Contains(origin) &&
            ReferenceEquals(displayed, services.Desktops.DisplaySnapshot) && foreground == GetForegroundWindow() &&
            focus == origin.railFocusRevision && origin.IsRailOrigin(foreground) && origin.virtualDesktopStrip?.IsVisible == true;
        if (!Current()) return false;
        var location = await ReadOverviewDesktopAsync(gesture: true);
        return Current() && location.Corroborates(displayed.Active) &&
            (services.Desktops.Snapshot == null || !location.CurrentWithoutId);
    }

    private async Task ContinueOverviewOnDesktopAsync(DesktopSnapshot observed, bool exact, WindowActivationTarget? moved = null)
    {
        if (!settings.EnableVirtualDesktopStrip || desktopHandoff is not null || !scatterInteraction.IsOpen) return;
        if (session.TakeCloseRequest(busy: false, visible: true) != OverviewCloseRequest.None)
        {
            CancelSessionImmediately(reactivatePrevious: false);
            return;
        }
        if (!scatterInteraction.TryBeginClose(null, out _)) return;
        var scenes = desktopScenes;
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
            var destination = exact ? await DesktopSurfacePlacement.FollowAsync(observed.Active,
                (id, token) => PlaceOverviewAsync(id, surfaces, token), services.Desktops.ObserveAsync, Current, cancellation.Token) :
                await DesktopSurfacePlacement.ResumeCurrentAsync(observed,
                    () => desktopPlacement.PlaceAsync(() => surfaces.All(h => CurrentVirtualDesktop.ReadId(h, visible: false).Corroborates(observed.Active)),
                        cancellation.Token), services.Desktops.ObserveAsync, Current, cancellation.Token);
            if (cancellation.IsCancellationRequested || !Current()) return;
            if (destination is null || moved != null && !destination.Matches(observed))
            {
                System.Diagnostics.Trace.TraceWarning("Could not place the overview on the confirmed desktop.");
                if (moved != null) trayIcon?.ShowBalloonTip(3000, "Window moved",
                    "Could not reopen Overview on the destination.", System.Windows.Forms.ToolTipIcon.Warning);
                return;
            }
            if (moved is { } selection)
            {
                var verified = await Task.Run(() => CurrentVirtualDesktop.VerifyCardSources(destination.Active, [selection]))
                    .WaitAsync(cancellation.Token);
                if (!Current() || cancellation.IsCancellationRequested) return;
                if (!verified.Contains(selection)) moved = null;
            }
            desktopHandoff = null;
            isTransitioning = false;
            StartScatter(continuedDesktop: destination,
                continuedScenes: scenes?.Where(p => destination.Ordered.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value),
                continuedSelection: moved);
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
            RefreshShortcutOwnership();
        }
    }

    private void RenderVirtualDesktopStrip()
    {
        var state = services.Desktops;
        var display = reserveDesktopBand && coordinator.CanObserveDesktops(scatterInteraction.Generation) &&
            state.DisplaySnapshot?.Active == coordinator.overviewDesktop ? state.DisplaySnapshot : null;
        var capabilities = state.RailCapabilities(coordinator.desktopCardNotifications);
        if (display != null) _ = coordinator.LoadDesktopLabels(display);
        virtualDesktopStrip!.RenderForOverview(display, capabilities, state.Pending,
            (snapshot, id) => coordinator.ChangeVirtualDesktopAsync(id, displayed: snapshot, origin: this), state.CanSwitchTo,
            snapshot => coordinator.ChangeVirtualDesktopAsync(null, displayed: snapshot, origin: this),
            state.PendingRailAction,
            ReferenceEquals(coordinator.loadedCatalogFor, display) ? coordinator.desktopLabels : null,
            DesktopRailButton.Theme(settings.SelectionBorderColor, SystemParameters.WindowGlassColor), coordinator.desktopScenes,
            snapshot => coordinator.ChangeVirtualDesktopAsync(null, displayed: snapshot, origin: this, action: DesktopCapabilities.Prepend),
            state.PendingPrepend,
            (snapshot, id) => coordinator.ChangeVirtualDesktopAsync(id, displayed: snapshot, origin: this, action: DesktopCapabilities.Close),
            state.PendingAction == DesktopCapabilities.Close,
            (snapshot, id, index) => coordinator.ChangeVirtualDesktopAsync(id, displayed: snapshot, origin: this,
                action: DesktopCapabilities.Reorder, reorderIndex: index), state.PendingAction == DesktopCapabilities.Reorder);
        virtualDesktopStrip.SetCloseSuppressed(coordinator.editingRail?.Editing != null);
        virtualDesktopStrip.DescribePreviewOptions(settings.ShowLiveDesktopCardPreviews, settings.ShowOtherDesktopPreviews);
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
                () => CanChangeDesktop(DesktopCapabilities.Move) && ReferenceEquals(dragDesktop, services.Desktops.DisplaySnapshot) &&
                    drag.IsDragging && selectedWindowHandle == drag.Target.Handle && !windowClose.HasPending &&
                    !moveOperation.IsPending && !navigationPending && editingRail == null && !savingAlias &&
                    scatterInteraction.IsOwnWindow(GetForegroundWindow()) && CurrentVirtualDesktop.IsEligibleCardSource(drag.Target)
                    ? dragDesktop : null, () => strip.DropTarget(point, dragDesktop!));
            if (drop.OverStrip) return drop;
        }
        return default;
    }

    private static string MoveNotice(DesktopMoveBlock block) => block switch
    {
        DesktopMoveBlock.HigherIntegrity => "Use Win+Tab for this higher-privilege window.",
        DesktopMoveBlock.PermissionUnknown => "Can't verify permissions. Use Win+Tab.",
        DesktopMoveBlock.Dialog => "Check the app's main window and dialogs.",
        DesktopMoveBlock.Assignment => "Can't verify the source desktop. Use Win+Tab.",
        DesktopMoveBlock.ShellView => "Can't verify the window's view. Use Win+Tab.",
        DesktopMoveBlock.SharedView => "No single desktop for this window. Check Win+Tab.",
        DesktopMoveBlock.ShellRefused => "Windows blocked this move. Use Win+Tab.",
        DesktopMoveBlock.Placement => "Can't verify window position. Select it again.",
        DesktopMoveBlock.Selection => "Select the window again.",
        DesktopMoveBlock.Desktop => "Can't verify desktops. Reopen Overview.",
        DesktopMoveBlock.Focus => "Focus Overview and try again.",
        DesktopMoveBlock.Input => "Release all keys and buttons. Try again.",
        DesktopMoveBlock.Busy => "Desktop check busy. Try again.",
        _ => "Can't verify this window. Use Win+Tab."
    };

    private void AddVirtualDesktopMoveMenu(ContextMenu menu, WindowThumb thumb)
    {
        if (!CanChangeDesktop(DesktopCapabilities.Move) || thumb.WasMinimized || services.Desktops.DisplaySnapshot is not { } snapshot) return;
        int generation = scatterInteraction.Generation;
        var selection = thumb.Identity;
        var move = new MenuItem { Header = "Move to desktop and follow" };
#if AMON_PRODUCTION
        VerifiedDesktopActions.CarrySource? menuSource = null;
        move.IsEnabled = false;
        menu.Opened += async (_, _) =>
        {
            menuSource = null;
            move.IsEnabled = false;
            move.Header = "Checking desktop move...";
            VerifiedDesktopActions.MoveProof proof;
            try
            {
                proof = await services.DesktopSwitch.PinAsync(snapshot, selection, CancellationToken.None)
                    .WaitAsync(TimeSpan.FromMilliseconds(600));
            }
            catch (TimeoutException) { proof = new(null, DesktopMoveBlock.Busy); }
            if (!menu.IsOpen || generation != scatterInteraction.Generation) return;
            if (!ReferenceEquals(snapshot, services.Desktops.DisplaySnapshot) || !CanChangeDesktop(DesktopCapabilities.Move))
                proof = new(null, DesktopMoveBlock.Desktop);
            else if (session.Model.Selection != selection || thumb.Identity != selection)
                proof = new(null, DesktopMoveBlock.Selection);
            menuSource = proof.Source;
            move.IsEnabled = menuSource != null;
            move.Header = move.IsEnabled ? "Move to desktop and follow" : MoveNotice(proof.Block);
            if (!move.IsEnabled) coordinator.SetCloseStatus(MoveNotice(proof.Block));
        };
#endif
        for (int i = 0; i < snapshot.Ordered.Length; i++)
        {
            Guid target = snapshot.Ordered[i];
            if (target == snapshot.Active) continue;
            var item = new MenuItem { Header = coordinator.desktopLabels?.GetValueOrDefault(target)?.Name(i) ?? $"Desktop {i + 1}" };
            item.Click += async (_, _) =>
            {
                if (!move.IsEnabled || coordinator.menuMovePending) return;
                coordinator.menuMovePending = true;
                try
                {
                    menu.IsOpen = false;
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
                    if (generation == scatterInteraction.Generation && scatterInteraction.IsOpen)
                        await coordinator.ChangeVirtualDesktopAsync(target, selection, snapshot
#if AMON_PRODUCTION
                            , menuSource: menuSource
#endif
                            );
                }
                finally { coordinator.menuMovePending = false; }
            };
            move.Items.Add(item);
        }
        if (move.Items.Count != 0) menu.Items.Add(move);
    }

    private async Task ChangeVirtualDesktopAsync(Guid? target, WindowActivationTarget? window = null, DesktopSnapshot? displayed = null,
        MainWindow? origin = null, DesktopCapabilities action = 0, int reorderIndex = -1
#if AMON_PRODUCTION
        , CarryGesture? press = null, VerifiedDesktopActions.CarrySource? menuSource = null
#endif
        )
    {
        if (action == 0) action = target is null ? DesktopCapabilities.Create :
            window is null ? DesktopCapabilities.Switch : DesktopCapabilities.Move;
        bool closing = action == DesktopCapabilities.Close;
        bool prepend = action == DesktopCapabilities.Prepend;
        bool reordering = action == DesktopCapabilities.Reorder;
        var block = DesktopMoveBlock.None;
        void RefuseMove(string stage, string message)
        {
            if (window == null) return;
            TraceShortcut(stage);
            if (scatterInteraction.IsOpen && !isClosing) SetCloseStatus(message);
        }
        if (!CanChangeDesktop(action) || views.Any(v => v.virtualDesktopStrip?.ReorderBusy == true) ||
            closing && (target == null || editingRail?.Editing != null))
        {
            RefuseMove("move-unavailable", "Desktop actions are unavailable. Wait for the desktop list to refresh.");
            return;
        }
        var foreground = GetForegroundWindow();
        origin ??= views.FirstOrDefault(v => v.IsRailOrigin(foreground));
        if (origin == null || !origin.IsRailOrigin(foreground))
        {
            RefuseMove("move-focus-changed", MoveNotice(DesktopMoveBlock.Focus));
            return;
        }
        if (displayed == null || !ReferenceEquals(displayed, services.Desktops.DisplaySnapshot))
        {
            RefuseMove("move-origin-changed", MoveNotice(DesktopMoveBlock.Desktop));
            return;
        }
        if (reordering && (target == null || !CanReorderDesktop(origin))) return;
        bool SelectionValid() => window is not { } selection || (!drag.IsPressed && !windowClose.HasPending &&
            !navigationPending && !moveOperation.IsPending && !iconGesture.IsPressed && editingRail?.Editing == null &&
            iconCommand == null && fileDrag == null && !movingWindow &&
#if RUST_HYBRID_UI
            session.Model.Selection == selection &&
#endif
            selectedWindowHandle == selection.Handle && windowActivation.Capture(selection.Handle) == selection &&
            AllThumbs().Count(thumb => thumb.Identity == selection && !thumb.IsFiltered && !thumb.WasMinimized) == 1);
        if (!SelectionValid())
        {
            RefuseMove("move-selection-changed", "The selected window changed. Select it again.");
            return;
        }
        int generation = scatterInteraction.Generation;
        try
        {
            if (savingAlias) { RefuseMove("move-busy", MoveNotice(DesktopMoveBlock.Busy)); return; }
            if ((window != null || reordering) && !EnsureTopology()) return;
            if (editingRail?.Editing != null)
            {
                if (target == null || window != null) { CancelDesktopEdit(); return; }
                if (!await SaveDesktopEditAsync() || !CanObserveDesktops(generation) ||
                    !ReferenceEquals(displayed, services.Desktops.DisplaySnapshot) || foreground != GetForegroundWindow() ||
                    !CanChangeDesktop(DesktopCapabilities.Switch)) return;
            }
            InvalidateDesktopCards();
            if (!reordering) InvalidateDesktopWallpapers();
            InvalidateDesktopIcons();
            bool exact = services.Desktops.Snapshot != null;
            int focus = origin.railFocusRevision;
            var surfaces = reordering ? views.SelectMany(v => new[] { v.hostHandle, v.chromeHandle }).ToArray() : [];
            var topology = monitors;
            bool VerifySurfaces()
            {
                var location = DesktopSurfaceLocation.Combine(surfaces.Select(h => CurrentVirtualDesktop.ReadId(h)));
                return location.Corroborates(displayed.Active) && location.CurrentWithoutId != exact &&
                    MonitorHelper.SameTopology(topology, MonitorHelper.GetMonitors()) &&
                    Volatile.Read(ref origin.railFocusRevision) == focus && !Volatile.Read(ref sessionLocked) &&
                    !Volatile.Read(ref sessionDisconnected) && Volatile.Read(ref desktopCardNotifications);
            }
            async Task<bool> Verify()
            {
#if AMON_PRODUCTION
                if (window != null)
                {
                    bool Current() => CanObserveDesktops(generation) && foreground == GetForegroundWindow() &&
                        origin.railFocusRevision == focus;
                    if (!await ShortcutDesktopSwitch.WaitForMoveReleaseAsync(GetAsyncKeyState,
                        System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1, press == null, Current))
                    {
                        block = Current() ? DesktopMoveBlock.Input : DesktopMoveBlock.Focus;
                        return false;
                    }
                }
#endif
                if (reordering)
                {
                    // A menu item can fire on Enter-down. Never dispatch while a key is still held.
                    for (int i = 0; i < 25 && (GetAsyncKeyState(13) < 0 || GetAsyncKeyState(32) < 0); i++)
                    {
                        await Task.Delay(16);
                        if (foreground != GetForegroundWindow() || !CanObserveDesktops(generation)) return false;
                    }
                }
                if (!await VerifyRailGestureAsync(origin, foreground, displayed, generation) ||
                    (window != null || reordering) && focus != origin.railFocusRevision)
                {
                    if (foreground != GetForegroundWindow() || focus != origin.railFocusRevision) block = DesktopMoveBlock.Focus;
                    return false;
                }
                if (!SelectionValid()) { block = DesktopMoveBlock.Selection; return false; }
                return window == null && !reordering || EnsureTopology();
            }
            if (window != null) TraceShortcut("move-card-preflight");
            Func<DesktopSnapshot, CancellationToken, Task<DesktopChange>>? movePressed = null;
#if AMON_PRODUCTION
            if (window is { } pressed && target is { } destination)
            {
                // The hover check is only feedback. A quick release retains its own source proof
                // and the same GUID rather than waiting for a render or hit-testing a second time.
                movePressed = async (current, cancellation) =>
                {
                    DesktopChange Reject(DesktopMoveBlock reason)
                    {
                        block = reason;
                        return DesktopChange.Rejected;
                    }
                    var pin = menuSource;
                    if (press != null)
                    {
                        VerifiedDesktopActions.MoveProof proof;
                        try { proof = await press.Pin.WaitAsync(TimeSpan.FromMilliseconds(600), cancellation); }
                        catch (TimeoutException) { return Reject(DesktopMoveBlock.Busy); }
                        if (proof.Source == null) return Reject(proof.Block);
                        pin = proof.Source;
                        if (press.Route.Window != pressed || !ReferenceEquals(press.Route.Source, displayed) ||
                            press.Route.Generation != generation) return Reject(DesktopMoveBlock.Selection);
                        if (!pin.Bounds.Equals(press.Bounds)) return Reject(DesktopMoveBlock.Placement);
                        if (foreground != press.Foreground) return Reject(DesktopMoveBlock.Focus);
                    }
                    if (pin == null || pin.Window != pressed || !SelectionValid()) return Reject(DesktopMoveBlock.Selection);
                    if (!CanObserveDesktops(generation) || !EnsureTopology()) return Reject(DesktopMoveBlock.Desktop);
                    if (foreground != GetForegroundWindow() || origin.railFocusRevision != focus) return Reject(DesktopMoveBlock.Focus);
                    return await services.DesktopSwitch.MovePressedAsync(current, pin, destination, cancellation, foreground,
                        reason => block = reason);
                };
            }
#endif
            var task = target switch
            {
                Guid id when reordering => services.Desktops.ReorderAsync(displayed, new(id, reorderIndex, VerifySurfaces), foreground, Verify),
                Guid id when closing => services.Desktops.CloseDesktopAsync(displayed, id, foreground, Verify,
                    System.Windows.Forms.SystemInformation.DoubleClickTime),
                Guid id => services.Desktops.ChangeAsync(id, window, displayed, foreground, Verify, movePressed),
                null => services.Desktops.CreateAsync(displayed, foreground, Verify, prepend)
            };
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (services.Desktops.Pending && window is null) origin.virtualDesktopStrip?.AnnouncePending(target, prepend, closing);
            var result = await task;
            if (!scatterInteraction.IsOpen || generation != scatterInteraction.Generation) return;
            if (window != null) TraceShortcut($"move-card-{result?.ToString() ?? "expired"}");
            if (result == DesktopChange.Confirmed && services.Desktops.ConfirmedArrival is { } after)
            {
                await ContinueOverviewOnDesktopAsync(after, exact, window);
                return;
            }
            if (reordering && result == DesktopChange.Confirmed && services.Desktops.DisplaySnapshot is { } reordered &&
                ReferenceEquals(loadedCatalogFor, displayed))
                catalogFor = loadedCatalogFor = reordered;
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (reordering && result == DesktopChange.Confirmed && services.Desktops.DisplaySnapshot is { } ordered)
            {
                origin.virtualDesktopStrip?.AnnounceReordered(reorderIndex);
                _ = RefreshCardContentAsync(generation, ordered);
            }
            if (window is null)
            {
                if (result is DesktopChange.Unconfirmed or DesktopChange.Rejected or DesktopChange.StaleSelection)
                    origin?.AnnounceRailFailure();
                if (reordering && result != DesktopChange.Confirmed) await ObserveDesktopAsync();
            }
            else if (result == null)
                RefuseMove("move-ticket-expired", "Desktop selection expired. Select the window again.");
            else if (result == DesktopChange.Unconfirmed)
                RefuseMove("move-unconfirmed", "Move unconfirmed. Check Win+Tab before retrying.");
            else if (result == DesktopChange.Rejected)
                RefuseMove($"move-rejected-{block}", services.Desktops.ActionNotice ?? MoveNotice(block));
            else if (result == DesktopChange.StaleSelection)
                RefuseMove($"move-stale-{block}", MoveNotice(block == DesktopMoveBlock.None ? DesktopMoveBlock.Desktop : block));
        }
        catch (Exception error)
        {
            if (generation != scatterInteraction.Generation || !scatterInteraction.IsOpen)
            {
                System.Diagnostics.Trace.TraceError($"Desktop action failed after Overview closed: {error}");
                return;
            }
            services.Desktops.Close();
            services.Desktops.InvalidateRailAction(displayed, target, action);
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            if (window is not null) RefuseMove("move-error", "Move unconfirmed. Check Win+Tab before retrying.");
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
                waitingForDesktopDrain && desktopChromeReady && settings.EnableVirtualDesktopStrip && !services.Desktops.Pending)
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
