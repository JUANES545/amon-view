using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private readonly DesktopIconGesture iconGesture = new();
    private DesktopIconMap? iconMap;
    private MainWindow? iconCapture;
    private Image? iconGhost;
    private string? hoveredIcon;
    private IconPoint? selectedIconPoint;
    private bool iconBackdrop, swallowIconUp, iconEnter;
    private CancellationTokenSource? iconRead, iconCommand;
    private long nextIconRead;

    private bool CanShowDesktopIcons => iconBackdrop && settings.InteractiveDesktopIcons && desktopChromeReady &&
        scatterInteraction.IsOpen && !isClosing && !isTransitioning && !isScatterActive && !desktopCardsLocked &&
        appExposeRequest == null && fileDrag == null && !services.Desktops.Pending && desktopHandoff == null &&
        views.Any(v => v.chromeHandle == GetForegroundWindow() && v.chromeWindow.IsVisible);

    private bool CanUseDesktopIcons => iconMap is { Items.Length: > 0 } && CanShowDesktopIcons && iconCommand == null && !IsSearching &&
        !AnyAnimating && !navigationPending && !movingWindow && !drag.IsPressed && !windowClose.HasPending &&
        !previewKey.IsHeld && !desktopEnter.IsHeld && editingRail?.Editing == null &&
        !views.Any(v => v.composingSearchText || v.previewExpanded || v.animationManager.IsPreviewAnimating ||
            v.openMoveMenus.Count != 0);

    private void ConfigureDesktopIconInput()
    {
        if (IsCoordinator) scatterInteraction.SessionEnded += InvalidateDesktopIcons;
        ChromeCanvas.LayoutUpdated += (_, _) => RefreshIconOcclusion();
        chromeWindow.Deactivated += (_, _) =>
        {
            if (coordinator.iconCapture == this || coordinator.iconCommand != null)
                coordinator.InvalidateDesktopIcons();
        };
        SearchBox.TextChanged += (_, _) =>
        {
            if (coordinator.iconGesture.Selected == null) return;
            coordinator.iconCommand?.Cancel();
            coordinator.CancelIconPress(clear: true);
        };
        chromeWindow.DpiChanged += (_, _) => coordinator.InvalidateDesktopIcons();
        chromeWindow.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) coordinator.swallowIconUp = false;
            if (!coordinator.iconBackdrop) return;
            if (e.ChangedButton != MouseButton.Left || !ReferenceEquals(e.OriginalSource, ScatterCanvas))
            {
                coordinator.iconCommand?.Cancel();
                coordinator.CancelIconPress(clear: true);
            }
        };
        chromeWindow.PreviewMouseMove += DesktopIconMouseMove;
        chromeWindow.PreviewMouseUp += DesktopIconMouseUp;
        chromeWindow.MouseLeave += (_, _) => coordinator.HighlightIcons(null);
        ScatterCanvas.LostMouseCapture += (_, _) =>
        {
            if (coordinator.iconCapture == this) coordinator.CancelIconPress(clear: true);
        };
    }

    private void RefreshIconOcclusion()
    {
        if (DesktopIcons.Surface == DesktopIconSurface.Unavailable || !chromeWindow.IsVisible) return;
        DesktopIcons.Visibility = previewExpanded || animationManager.IsPreviewAnimating || animationManager.IsAnimating
            ? Visibility.Hidden : Visibility.Visible;
        if (!DesktopIcons.IsVisible) return;
        var covered = new List<Rect>();
        void Cover(FrameworkElement? element)
        {
            if (element is not { IsVisible: true, Opacity: > 0 } || !ChromeCanvas.IsAncestorOf(element)) return;
            covered.Add(element.TransformToAncestor(ChromeCanvas).TransformBounds(new Rect(element.RenderSize)));
        }
        Cover(virtualDesktopStrip);
        Cover(minimizedStrip);
        Cover(SearchPanel);
        Cover(DesktopButton);
        Cover(MoveStatus);
        Cover(EmptyMessage);
        foreach (var thumb in windowThumbs)
        {
            if (thumb.IsFiltered) continue;
            Cover(thumb.ClickBorder);
            Cover(thumb.TitleLabel);
            Cover(thumb.CloseButton);
        }
        DesktopIcons.Exclude(covered.ToArray());
    }

    private void RefreshDesktopIcons()
    {
        if (!iconBackdrop || iconCommand != null) return;
        if (!CanShowDesktopIcons || iconMap?.Source.IsVisible == false)
        {
            InvalidateDesktopIcons();
            return;
        }
        if (iconRead != null || Environment.TickCount64 < nextIconRead) return;
        _ = ReadDesktopIconsAsync();
    }

    private async Task ReadDesktopIconsAsync(DesktopIconRequest? request = null)
    {
        var before = iconMap;
        int generation = scatterInteraction.Generation;
        using var lifetime = new CancellationTokenSource();
        if (request == null) iconRead = lifetime;
        else
        {
            iconRead?.Cancel();
            iconCommand = lifetime;
        }
        try
        {
            DesktopIconMap? result;
            try
            {
                var budget = TimeSpan.FromSeconds(request == null ? 5 : 2);
                lifetime.CancelAfter(budget);
                var work = ExplorerDesktopIcons.RunAsync(hostHandle, before, request, lifetime.Token);
                try { result = await work.WaitAsync(budget); }
                catch (TimeoutException)
                {
                    lifetime.Cancel();
                    if (generation == scatterInteraction.Generation && scatterInteraction.IsOpen &&
                        ReferenceEquals(before, iconMap) && (request != null || iconCommand == null))
                    {
                        InvalidateDesktopIcons();
                        Trace.TraceWarning("Explorer did not confirm the desktop view in time.");
                        if (request != null)
                            foreach (var view in views) view.MoveStatus.Text = "Explorer has not confirmed the icon action.";
                    }
                    // Keep this lane reserved until COM returns. The UI no longer waits
                    // for it and a late completion can neither publish nor close Overview.
                    await work;
                    return;
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { result = null; }
            catch (Exception error) when (error is System.Runtime.InteropServices.ExternalException or
                ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or
                System.IO.IOException or System.Security.SecurityException)
            {
                Trace.TraceWarning($"Explorer desktop unavailable: {error.GetType().Name} (0x{error.HResult:X8}).");
                result = null;
            }
            if (generation != scatterInteraction.Generation || !scatterInteraction.IsOpen || isClosing ||
                !settings.InteractiveDesktopIcons) return;
            if (request is { Destination: null } && result != null)
            {
                CancelSessionImmediately(reactivatePrevious: false);
                return;
            }
            if (!ReferenceEquals(before, iconMap) || request == null && iconCommand != null) return;
            if (lifetime.IsCancellationRequested)
            {
                InvalidateDesktopIcons();
                return;
            }
            if (!CanShowDesktopIcons || result?.Source.IsVisible == false) result = null;
            if (request != null && result == null)
                foreach (var view in views) view.MoveStatus.Text = request.Destination == null
                    ? "Explorer could not open this item." : "Explorer did not confirm the new icon position.";
            if (ReferenceEquals(result, before) && (result == null || views.All(v =>
                v.DesktopIcons.Surface == v.desktopCaptureManager.IconSurface(result.Source)))) return;
            CancelIconPress(clear: true);
            iconMap = result;
            foreach (var view in views)
            {
                view.DesktopIcons.Render(result, view.monitor, view.currentDpiScale,
                    result == null ? DesktopIconSurface.Unavailable : view.desktopCaptureManager.IconSurface(result.Source));
                view.RefreshIconOcclusion();
            }
        }
        finally
        {
            if (ReferenceEquals(iconCommand, lifetime)) iconCommand = null;
            if (ReferenceEquals(iconRead, lifetime)) iconRead = null;
            if (generation == scatterInteraction.Generation) nextIconRead = Environment.TickCount64 + 500;
        }
    }

    private void InvalidateDesktopIcons()
    {
        iconRead?.Cancel();
        iconCommand?.Cancel();
        nextIconRead = 0;
        if (iconMap == null && !iconGesture.IsPressed) return;
        CancelIconPress(clear: true);
        iconMap = null;
        foreach (var view in views) view.DesktopIcons.Render(null, view.monitor, view.currentDpiScale);
    }

    private void HighlightIcons(string? id, bool force = false)
    {
        if (!force && hoveredIcon == id) return;
        hoveredIcon = id;
        foreach (var view in views) view.DesktopIcons.Highlight(id, iconGesture.Selected);
    }

    private void CancelIconPress(bool clear = false)
    {
        iconGesture.Cancel(clear);
        if (clear) selectedIconPoint = null;
        ReleaseIconCapture();
        HighlightIcons(null, force: true);
    }

    private void ReleaseIconCapture()
    {
        var capture = iconCapture;
        iconCapture = null;
        if (capture != null)
        {
            capture.ScatterCanvas.ClearValue(CursorProperty);
            if (capture.ScatterCanvas.IsMouseCaptured) capture.ScatterCanvas.ReleaseMouseCapture();
        }
        foreach (var view in views)
        {
            if (view.iconGhost == null) continue;
            view.iconGhost.Visibility = Visibility.Collapsed;
            view.iconGhost.Source = null;
        }
    }

    private static IconPoint ScreenPoint(MouseEventArgs e, Window window)
    {
        var p = window.PointToScreen(e.GetPosition(window));
        return new((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    private (MainWindow? View, DesktopIconItem? Item) IconHit(IconPoint p)
    {
        var surface = WindowFromPoint(new POINT { X = p.X, Y = p.Y });
        var view = views.FirstOrDefault(v => v.chromeHandle == surface && v.chromeWindow.IsVisible);
        if (view == null) return default;
        Point screen = new(p.X, p.Y);
        var point = view.chromeWindow.PointFromScreen(screen);
        bool Covers(FrameworkElement? element) => element is { IsVisible: true, Opacity: > 0 } &&
            new Rect(element.RenderSize).Contains(element.PointFromScreen(screen));
        if (!ReferenceEquals(view.chromeWindow.InputHitTest(point), view.ScatterCanvas) ||
            Covers(view.virtualDesktopStrip) || Covers(view.minimizedStrip) || Covers(view.SearchPanel) ||
            Covers(view.DesktopButton) || Covers(view.MoveStatus) || Covers(view.EmptyMessage) ||
            view.windowThumbs.Any(t => !t.IsFiltered && (Covers(t.ClickBorder) || Covers(t.TitleLabel) || Covers(t.CloseButton))))
            return default;
        if (iconMap != null && (view.DesktopIcons.Surface == DesktopIconSurface.Unavailable ||
            !iconMap.Source.IsVisible)) return default;
        return (view, view.DesktopIcons.Hit(view.DesktopIcons.PointFromScreen(screen)));
    }

    private bool BeginDesktopIconPress(MouseButtonEventArgs e)
    {
        var owner = coordinator;
        if (!owner.iconBackdrop) return false;
        if (!owner.desktopChromeReady) return true;
        owner.swallowIconUp = true;
        var cursor = ScreenPoint(e, chromeWindow);
        var (view, item) = owner.IconHit(cursor);
        if (view != this || owner.iconCommand is { IsCancellationRequested: false }) return true;
        if (owner.iconMap is { } map && DesktopIcons.Surface != desktopCaptureManager.IconSurface(map.Source))
        { owner.InvalidateDesktopIcons(); return true; }
        if (item != null && (!owner.CanUseDesktopIcons || Keyboard.Modifiers != ModifierKeys.None)) return true;
        if (item != null && !SearchBox.IsKeyboardFocused) FocusOverviewInput();
        uint dpi = GetDpiForWindow(chromeHandle);
        if (dpi == 0 || !ScatterCanvas.CaptureMouse()) return true;
        owner.iconCapture = this;
        owner.selectedIconPoint = item == null ? null : cursor;
        owner.iconGesture.Begin(item?.Id, cursor, e.Timestamp, new(Math.Max(1, GetSystemMetricsForDpi(68, dpi)),
            Math.Max(1, GetSystemMetricsForDpi(69, dpi))));
        owner.HighlightIcons(item?.Id, force: true);
        return true;
    }

    private void DesktopIconMouseMove(object sender, MouseEventArgs e)
    {
        var owner = coordinator;
        if (!owner.iconBackdrop || owner.iconMap == null && owner.iconCapture == null) return;
        var cursor = ScreenPoint(e, chromeWindow);
        if (owner.iconCapture == null)
        {
            owner.HighlightIcons(owner.CanUseDesktopIcons && e.LeftButton == MouseButtonState.Released ?
                owner.IconHit(cursor).Item?.Id : null);
            return;
        }
        e.Handled = true;
        if (owner.iconCapture != this || e.LeftButton != MouseButtonState.Pressed ||
            owner.iconGesture.PressedId != null && !owner.CanUseDesktopIcons)
        {
            owner.CancelIconPress(clear: true);
            return;
        }
        owner.iconGesture.Move(cursor);
        if (!owner.iconGesture.Dragging || owner.PressedIcon is not { } icon) return;
        var (target, hit) = owner.IconHit(cursor);
        var delta = owner.iconGesture.Offset(cursor);
        var destination = hit == null && target != null ? owner.IconDestination(icon, delta, target) : null;
        ScatterCanvas.Cursor = destination != null ? Cursors.SizeAll : Cursors.No;
        foreach (var v in views)
        {
            if (v.iconGhost != null) v.iconGhost.Visibility = Visibility.Collapsed;
            if (cursor.X < v.monitor.Left || cursor.X >= v.monitor.Right ||
                cursor.Y < v.monitor.Top || cursor.Y >= v.monitor.Bottom) continue;
            if (v.iconGhost == null)
            {
                v.iconGhost = new Image { IsHitTestVisible = false, Opacity = .6 };
                Panel.SetZIndex(v.iconGhost, 10);
                v.ChromeCanvas.Children.Add(v.iconGhost);
            }
            var source = owner.iconMap!.Source;
            var p = destination ?? icon.Position + delta;
            var ghost = v.iconGhost;
            ghost.Source = icon.Image;
            ghost.Width = ghost.Height = source.Size / v.currentDpiScale;
            Canvas.SetLeft(ghost, (p.X - v.monitor.Left + (source.Spacing.X - source.Size) / 2d) / v.currentDpiScale);
            Canvas.SetTop(ghost, (p.Y - v.monitor.Top) / v.currentDpiScale);
            ghost.Visibility = Visibility.Visible;
        }
    }

    private DesktopIconItem? PressedIcon => iconMap?.Items.FirstOrDefault(i => i.Id == iconGesture.PressedId);

    private IconPoint? IconDestination(DesktopIconItem icon, IconPoint delta, MainWindow target)
    {
        var map = iconMap!;
        var candidate = map.Destination(icon, delta, target.monitor.WorkArea);
        if (candidate is not { } p) return null;
        var center = IconHit(new(p.X + map.Source.Spacing.X / 2, p.Y + map.Source.Size / 2));
        return center.View == target && (center.Item == null || center.Item == icon) ? p : null;
    }

    private void DesktopIconMouseUp(object sender, MouseButtonEventArgs e)
    {
        var owner = coordinator;
        if (!owner.swallowIconUp || e.ChangedButton != MouseButton.Left) return;
        owner.swallowIconUp = false;
        e.Handled = true;
        if (owner.iconCapture != this || !ScatterCanvas.IsMouseCaptured) return;
        var icon = owner.PressedIcon;
        var cursor = ScreenPoint(e, chromeWindow);
        var delta = owner.iconGesture.Offset(cursor);
        var (target, hit) = owner.IconHit(cursor);
        uint dpi = GetDpiForWindow(chromeHandle);
        var action = owner.iconGesture.End(cursor, hit?.Id, target != null && dpi != 0,
            owner.iconMap?.Source.DoubleClick ?? true, TerraFX.Interop.Windows.Windows.GetDoubleClickTime(),
            new(GetSystemMetricsForDpi(36, dpi), GetSystemMetricsForDpi(37, dpi)));
        owner.ReleaseIconCapture();
        if (action == IconAction.Dismiss) { RequestDismissScatter(); return; }
        if (icon == null || !owner.CanUseDesktopIcons || Keyboard.Modifiers != ModifierKeys.None)
        {
            owner.CancelIconPress(clear: true);
            return;
        }
        owner.HighlightIcons(hit?.Id, force: true);
        if (action == IconAction.Open) owner.InvokeDesktopIcon(icon);
        else if (action == IconAction.Select) owner.selectedIconPoint = cursor;
        else if (action == IconAction.Position && target != null &&
            owner.IconDestination(icon, delta, target) is { } destination)
            owner.InvokeDesktopIcon(icon, destination);
    }

    private void InvokeDesktopIcon(DesktopIconItem icon, IconPoint? destination = null)
    {
        if (!CanUseDesktopIcons || iconMap == null || views.Any(v =>
            v.DesktopIcons.Surface != v.desktopCaptureManager.IconSurface(iconMap.Source))) return;
        nint foreground = GetForegroundWindow();
        if (!views.Any(v => v.chromeHandle == foreground)) return;
        try { if (!EnsureTopology()) return; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Trace.TraceWarning($"Could not confirm desktop icon display: {error.GetType().Name}.");
            InvalidateDesktopIcons();
            return;
        }
        _ = ReadDesktopIconsAsync(new(icon, destination, foreground));
    }

    private bool RouteDesktopIconKey(KeyEventArgs e, bool down)
    {
        var owner = coordinator;
        if (owner.iconEnter && (e.Key == Key.Return || e.SystemKey == Key.Return))
        {
            if (!down) owner.iconEnter = false;
            e.Handled = true;
            return true;
        }
        if (!down || !owner.iconBackdrop || owner.iconGesture.Selected == null && !owner.iconGesture.IsPressed &&
            owner.iconCommand is not { IsCancellationRequested: false })
            return false;
        if (DesktopActionHasFocus || desktopEnter.IsHeld || owner.editingRail?.Editing != null ||
            Keyboard.FocusedElement is MenuItem or OverviewCloseButton || composingSearchText || IsSearching ||
            e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return false;
        if (e.Key is Key.Escape or Key.Return)
        {
            e.Handled = true;
            if (e.IsRepeat) return true;
            if (e.Key == Key.Return) owner.iconEnter = true;
            if (e.Key == Key.Escape)
            {
                owner.iconCommand?.Cancel();
                owner.CancelIconPress(clear: !owner.iconGesture.IsPressed);
            }
            else if (Keyboard.Modifiers == ModifierKeys.None && !owner.iconGesture.IsPressed)
            {
                if (owner.selectedIconPoint is { } point && owner.IconHit(point).Item is { } selected &&
                    selected.Id == owner.iconGesture.Selected) owner.InvokeDesktopIcon(selected);
                else owner.CancelIconPress(clear: true);
            }
            return true;
        }
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl))
        {
            owner.iconCommand?.Cancel();
            owner.CancelIconPress(clear: true);
        }
        return false;
    }
}
