#if AMON_PRODUCTION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private sealed class CarryGesture
    {
        internal readonly DesktopCarry Route;
        internal readonly MainWindow Owner;
        internal readonly nint Foreground;
        internal readonly bool Exact;
        internal readonly RECT Bounds;
        internal readonly CancellationTokenSource Lifetime = new();
        internal readonly Task<VerifiedDesktopActions.CarrySource?> Pin;
        internal bool Started, Running, RecoverCapture, Observing;

        internal CarryGesture(DesktopCarry route, MainWindow owner, nint foreground, RECT bounds)
        {
            Route = route;
            Owner = owner;
            Foreground = foreground;
            Bounds = bounds;
            Exact = owner.services.Desktops.Snapshot != null;
            Pin = owner.services.DesktopSwitch.PinAsync(route.Source, route.Window, Lifetime.Token);
        }
    }

    private CarryGesture? carry;
    private bool gridWithdrawn;
    private Border? carryOutline;
    private bool Carrying => carry is { Started: true };
    private bool AwaitingCarryFocus => carry?.Route.InHandoff == true && GetForegroundWindow() == 0;
    private static bool PrimaryHeld => GetAsyncKeyState(System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1) < 0;

    private void PrepareCarry(MainWindow owner)
    {
        nint foreground = GetForegroundWindow();
        if (dragDesktop is not { } before || !ReferenceEquals(before, services.Desktops.DisplaySnapshot) ||
            !owner.IsRailOrigin(foreground) || !CanChangeDesktop(DesktopCapabilities.Move) ||
            !CanObserveDesktops(scatterInteraction.Generation) || !CarryContext() ||
            !CurrentVirtualDesktop.IsEligibleCardSource(drag.Target) || !GetWindowRect(drag.Target.Handle, out var bounds)) return;
        carry = new(new(before, drag.Target, scatterInteraction.Generation), owner, foreground, bounds);
    }

    private bool CarryContext() => !isTransitioning && !isScatterActive && !movingWindow && !navigationPending &&
        !IsSearching && !savingAlias && editingRail == null && !desktopEnter.IsHeld && !previewKey.IsHeld &&
        !windowClose.HasPending && !moveOperation.IsPending && !iconGesture.IsPressed && iconCommand == null &&
        fileDrag == null && appExposeRequest == null && !services.Desktops.Pending && desktopCardNotifications &&
        !views.Any(v => v.composingSearchText || v.openMoveMenus.Count != 0 || v.virtualDesktopStrip?.ReorderBusy == true);

    private bool CarryCurrent(CarryGesture gesture) => carry == gesture && drag.IsPressed &&
        drag.Target == gesture.Route.Window && session.Model.Selection == gesture.Route.Window &&
        dragSource == gesture.Owner && views.Contains(gesture.Owner) && gesture.Owner.IsRailOrigin(gesture.Foreground) &&
        GetForegroundWindow() == gesture.Foreground && CanObserveDesktops(gesture.Route.Generation) && CarryContext() &&
        ReferenceEquals(services.Desktops.DisplaySnapshot, gesture.Route.Current) && overviewDesktop == gesture.Route.Current.Active;

    // Called inside the physical shortcut hook. Reserve the stroke before WPF can see a button-up.
    private bool QueueCarry(DesktopHopDirection direction)
    {
        if (!PrimaryHeld) return false;
        if (carry is not { } gesture || gesture.Route.Released || gesture.Lifetime.IsCancellationRequested ||
            !CarryCurrent(gesture) ||
            gesture.Pin is { IsCompletedSuccessfully: true, Result: null } ||
            !(dragCapture?.IsMouseCaptured == true || gesture.Owner.chromeWindow.IsMouseCaptured))
        {
            // Let Windows handle the shortcut, but never turn this press into a stale click or display move.
            var capture = dragCapture;
            if (capture != null)
                Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    if (dragCapture == capture) CancelDrag();
                }));
            return false;
        }
        if (!gesture.Route.Begin(direction, Environment.TickCount64)) return QueueCarryCancel();
        if (gesture.Running) return true;
        gesture.Started = gesture.Running = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _ = CarryHopAsync(gesture)));
        return true;
    }

    private bool QueueCarryCancel()
    {
        if (carry is not { Started: true } gesture || GetForegroundWindow() != gesture.Foreground && !AwaitingCarryFocus)
            return false;
        _ = gesture.Lifetime.CancelAsync();
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => { if (carry == gesture) CancelDrag(); }));
        return true;
    }

    private void CarryFocusLost(MainWindow view)
    {
        if (carry is not { Started: true } gesture || gesture.Owner != view) return;
        nint foreground = GetForegroundWindow();
        if (!gesture.Route.InHandoff || foreground != 0 && foreground != gesture.Foreground) CancelDrag();
    }

    private void CarryCaptureLost(MainWindow view)
    {
        if (carry is not { Started: true } gesture || gesture.Owner != view) return;
        if (gesture.Route.CanRecoverCapture(PrimaryHeld, Mouse.Captured != null, GetForegroundWindow(), gesture.Foreground))
            gesture.RecoverCapture = true;
        else CancelDrag();
    }

    private void CarryMouseMove(object sender, MouseEventArgs e)
    {
        if (coordinator.carry is not { Started: true } gesture || gesture.Owner != this) return;
        e.Handled = true;
        if (!gesture.Route.Released && coordinator.drag.IsDragging && !coordinator.AwaitingCarryFocus)
            coordinator.RenderCarryPointer();
    }

    private void RenderCarryPointer()
    {
        try { UpdateDragPreview(ReadPointer()); }
        catch (Exception e) { CancelDrag(); ReportMoveError(e); }
    }

    private void CarryMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || coordinator.carry is not { Started: true } gesture ||
            gesture.Owner != this) return;
        e.Handled = true;
        try
        {
            var cursor = ReadPointer();
            if (!coordinator.CarryCurrent(gesture) || gesture.RecoverCapture ||
                !(chromeWindow.IsMouseCaptured || coordinator.dragCapture?.IsMouseCaptured == true) ||
                !gesture.Route.Release(coordinator.CarryArea(cursor), Environment.TickCount64))
            {
                coordinator.CancelDrag();
                return;
            }
            coordinator.dragPointer = cursor;
            if (!gesture.Running) _ = coordinator.DropCarryAsync(gesture);
        }
        catch (Exception error) { coordinator.CancelDrag(); ReportMoveError(error); }
    }

    private bool CarryArea(POINT cursor)
    {
        if (dragSource is not { } view || DragDestination(cursor) != view ||
            cursor.Y - view.monitor.Top < view.OverviewToolbarHeight * view.currentDpiScale ||
            cursor.Y - view.monitor.Top >= view.OverviewContentHeight) return false;
        Point screen = new(cursor.X, cursor.Y);
        bool Covers(FrameworkElement? element) => element is { IsVisible: true, Opacity: > 0 } &&
            new Rect(element.RenderSize).Contains(element.PointFromScreen(screen));
        return !Covers(view.virtualDesktopStrip) && !Covers(view.SearchPanel) && !Covers(view.minimizedStrip) &&
            !Covers(view.DesktopButton) && !view.windowThumbs.Any(t => Covers(t.CloseButton));
    }

    private string CarryStatus(POINT cursor)
    {
        var route = carry!.Route;
        if (route.Pending != null) return "Switching desktops...";
        if (route.Released) return "Moving window...";
        if (route.AtEdge) return "No desktop in this direction. Release to cancel.";
        if (route.Current.Active == route.Source.Active) return "Back at the original desktop. Release to cancel.";
        if (dragSource?.enumeratedWindowCount >= 20) return "Display already shows 20 windows. Release to cancel.";
        return CarryArea(cursor) ? "Release to move here. Esc cancels." : "Release to cancel";
    }

    private void DrawCarryOutline(PhysicalWindowRect image)
    {
        if (carryOutline == null)
        {
            carryOutline = new Border { IsHitTestVisible = false, BorderThickness = new(3) };
            Panel.SetZIndex(carryOutline, 9);
            ChromeCanvas.Children.Add(carryOutline);
        }
        carryOutline.BorderBrush = SystemParameters.HighContrast ? SystemColors.HighlightBrush :
            DesktopRailButton.Theme(settings.SelectionBorderColor, SystemParameters.WindowGlassColor).Accent;
        Canvas.SetLeft(carryOutline, (image.Left - monitor.Left) / currentDpiScale - 3);
        Canvas.SetTop(carryOutline, (image.Top - monitor.Top) / currentDpiScale - 3);
        carryOutline.Width = (image.Right - image.Left) / currentDpiScale + 6;
        carryOutline.Height = (image.Bottom - image.Top) / currentDpiScale + 6;
    }

    private async Task<(DesktopChange Status, DesktopSnapshot? After)> DispatchCarryAsync(CarryGesture gesture)
    {
        var route = gesture.Route;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(gesture.Lifetime.Token);
        int remaining = route.Remaining(Environment.TickCount64);
        if (remaining == 0) return (DesktopChange.Rejected, null);
        budget.CancelAfter(remaining);
        var pin = await gesture.Pin.WaitAsync(budget.Token);
        if (pin == null || pin.Window != route.Window || pin.Desktop != route.Source.Active || !pin.Bounds.Equals(gesture.Bounds) ||
            MonitorHelper.FindWindowMonitor(pin.Bounds, monitors)?.Handle != gesture.Owner.monitor.Handle ||
            !CarryCurrent(gesture) || !EnsureTopology() || !gesture.Owner.chromeWindow.IsMouseCaptured)
            return (DesktopChange.Rejected, null);
        if (route.Pending != null) WithdrawCarryGrid();
        var surfaces = views.SelectMany(v => new[] { v.hostHandle, v.chromeHandle }).ToArray();
        var topology = monitors;
        bool Verify(Guid active)
        {
            var location = DesktopSurfaceLocation.Combine(surfaces.Select(h => CurrentVirtualDesktop.ReadId(h)));
            return location.Corroborates(active) && location.CurrentWithoutId != gesture.Exact &&
                MonitorHelper.SameTopology(topology, MonitorHelper.GetMonitors()) &&
                !Volatile.Read(ref sessionLocked) && !Volatile.Read(ref sessionDisconnected) &&
                Volatile.Read(ref desktopCardNotifications) && !gesture.Lifetime.IsCancellationRequested;
        }
        return await services.DesktopSwitch.CarryAsync(pin, route.Current, route.Pending,
            gesture.Foreground, Verify, shortcutInput, route.Switching, budget.Token);
    }

    private void WithdrawCarryGrid()
    {
        gridWithdrawn = true;
        scatterInteraction.ForgetPreviousWindow();
        dragThumb = null;
        InvalidateDesktopCards();
        InvalidateDesktopIcons();
        InvalidateDesktopWallpapers();
        foreach (var view in views)
        {
            view.animationManager.StopAllAnimations();
            view.thumbnailManager.CleanupAllThumbnails();
            view.CleanupMinimizedStrip();
            view.overviewSources.Clear();
            view.enumeratedWindowCount = 0;
            view.EmptyMessage.Visibility = Visibility.Hidden;
        }
    }

    private async Task CarryHopAsync(CarryGesture gesture)
    {
        if (carry != gesture) return;
        try
        {
            if (gesture.Lifetime.IsCancellationRequested || !CarryCurrent(gesture)) { CancelDrag(); return; }
            if (dragCapture != null)
            {
                // The originating border will be destroyed when we replace the grid.
                dragCapture = null;
                if (!gesture.Owner.chromeWindow.CaptureMouse()) { CancelDrag(); return; }
                bool started = drag.IsDragging;
                if (!drag.Carry()) { CancelDrag(); return; }
                if (!started) StartDragPreview();
                dragDesktop = null;
            }
            UpdateDragPreview(gesture.Route.Released ? dragPointer : ReadPointer());
            if (gesture.Route.Pending == null) { gesture.Running = false; return; }
            var before = gesture.Route.Current;
            var result = await DispatchCarryAsync(gesture);
            if (carry != gesture) return;
            if (!CarryCurrent(gesture) || result.Status != DesktopChange.Confirmed ||
                !gesture.Route.Confirm(result.After, Environment.TickCount64) ||
                !services.Desktops.FollowCarry(before, gesture.Route.Current))
            {
                CancelDrag();
                SetCloseStatus("Could not verify the desktop switch. Move canceled.");
                return;
            }
            overviewDesktop = gesture.Route.Current.Active;
            if (ReferenceEquals(loadedCatalogFor, before))
                catalogFor = loadedCatalogFor = gesture.Route.Current;
            if (gesture.RecoverCapture)
            {
                if (Mouse.Captured != null || !PrimaryHeld || !gesture.Owner.chromeWindow.CaptureMouse())
                { CancelDrag(); return; }
                gesture.RecoverCapture = false;
            }
            if (!EnsureTopology() || !gesture.Owner.chromeWindow.IsMouseCaptured) { CancelDrag(); return; }
            RebuildCarryGrid();
            if (carry != gesture) return;
            if (gesture.Route.BeginQueued(Environment.TickCount64))
            {
                if (!PrimaryHeld) { CancelDrag(); return; }
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _ = CarryHopAsync(gesture)));
                return;
            }
            gesture.Running = false;
            UpdateDragPreview(gesture.Route.Released ? dragPointer : ReadPointer());
            if (gesture.Route.Released) await DropCarryAsync(gesture);
        }
        catch (Exception error) { CarryFailure(gesture, error); }
    }

    private void RebuildCarryGrid()
    {
        var windows = EnumerateOverviewWindows();
        var order = WindowStacking.ForOverview(windows.Values, WindowStacking.Capture);
        foreach (var view in views)
        {
            view.RebuildThumbnails(order, windows[view.monitor.Handle], settled: true);
            view.RenderVirtualDesktopStrip();
            if (Carrying)
            {
                view.thumbnailManager.BeginTransition(() => { });
                if (view.windowThumbs.FirstOrDefault(t => t.Identity == drag.Target) is { } original)
                {
                    dragThumb = original;
                    if (!view.animationManager.UpdateThumbnailPosition(original, 72))
                        throw new InvalidOperationException("Could not mark the original window.");
                }
            }
        }
        gridWithdrawn = false;
    }

    private async Task DropCarryAsync(CarryGesture gesture)
    {
        if (!gesture.Route.TakeDrop()) { CancelDrag(); return; }
        gesture.Running = true;
        try
        {
            if (!CarryCurrent(gesture) || !CarryArea(dragPointer) || PrimaryHeld ||
                gesture.Owner.enumeratedWindowCount >= 20) { CancelDrag(); return; }
            UpdateDragPreview(dragPointer);
            var result = await DispatchCarryAsync(gesture);
            if (carry != gesture) return;
            bool confirmed = result.Status == DesktopChange.Confirmed && CarryCurrent(gesture) &&
                result.After != null && gesture.Route.Current.Matches(result.After);
            lastHoverPosition = dragPointer;
            CancelDrag();
            if (!scatterInteraction.IsOpen || !EnsureTopology()) return;
            RebuildCarryGrid();
            bool found = AllThumbs().Any(t => t.Identity == gesture.Route.Window && !t.IsFiltered);
            SelectWindow(confirmed && found ? gesture.Route.Window.Handle : AllThumbs().FirstOrDefault()?.WindowHandle ?? 0);
            SetCloseStatus(confirmed ? found ? "Window moved" : "Window moved; preview unavailable" :
                result.Status == DesktopChange.Unconfirmed ? "Windows did not confirm the move. Check Task View." :
                "Could not move this window.");
        }
        catch (Exception error)
        {
            if (carry == gesture) CarryFailure(gesture, error);
            else if (CanObserveDesktops(gesture.Route.Generation)) AbortOverview(error);
        }
    }

    private async Task ObserveCarryAsync()
    {
        if (carry is not { Running: false, Observing: false } gesture) return;
        gesture.Observing = true;
        var before = gesture.Route.Current;
        try
        {
            var pin = await gesture.Pin.WaitAsync(TimeSpan.FromMilliseconds(300));
            bool valid = pin != null && await Task.Run(() => pin.Unchanged() &&
                CurrentVirtualDesktop.AssignedTo(pin.Window, pin.Desktop, before.Active != pin.Desktop) &&
                ExplorerDesktopMetadata.Read().Snapshot is { } latest && before.Matches(latest))
                .WaitAsync(TimeSpan.FromMilliseconds(300));
            if (carry == gesture && !gesture.Running && ReferenceEquals(before, gesture.Route.Current) &&
                (!valid || !CarryCurrent(gesture) || !PrimaryHeld || !gesture.Owner.chromeWindow.IsMouseCaptured))
                CancelDrag();
        }
        catch (Exception error) { CarryFailure(gesture, error); }
        finally { gesture.Observing = false; }
    }

    private void CarryFailure(CarryGesture gesture, Exception error)
    {
        System.Diagnostics.Trace.TraceWarning($"Desktop drag stopped: {error.GetType().Name}.");
        if (carry != gesture) return;
        CancelDrag();
        SetCloseStatus("Could not verify the move. Check Task View.");
    }

    private void EndCarry()
    {
        if (carry is not { } gesture) return;
        carry = null;
        gesture.Lifetime.Cancel();
        gesture.Lifetime.Dispose();
        gesture.Route.Cancel();
        if (!gesture.Started) return;
        shortcutInput.EndCarry();
        foreach (var view in views)
        {
            if (view.carryOutline == null) continue;
            view.ChromeCanvas.Children.Remove(view.carryOutline);
            view.carryOutline = null;
        }
        if (gesture.Owner.chromeWindow.IsMouseCaptured) gesture.Owner.chromeWindow.ReleaseMouseCapture();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _ = ResumeAfterCarryAsync(gesture)));
    }

    private async Task ResumeAfterCarryAsync(CarryGesture gesture)
    {
        int generation = gesture.Route.Generation;
        bool Current() => CanObserveDesktops(generation) && !drag.IsPressed && !services.Desktops.Pending &&
            ReferenceEquals(gesture.Route.Current, services.Desktops.DisplaySnapshot);
        if (!Current()) return;
        try
        {
            if (gridWithdrawn)
            {
                var read = await ConfirmPrivateDesktopAsync(gesture.Route.Current, generation);
                if (!Current()) return;
                if (!EnsureTopology()) return;
                if (read.Snapshot != null) RebuildCarryGrid();
                else SetCloseStatus("Refreshing windows...");
            }
            if (!AllThumbs().Any(t => t.Identity == session.Model.Selection))
                SelectWindow(AllThumbs().FirstOrDefault()?.WindowHandle ?? 0);
            await ObserveOverviewWindowsAsync();
        }
        catch (Exception error) { if (Current()) AbortOverview(error); }
    }
}
#endif
