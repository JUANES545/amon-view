using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WindowScatter;

internal partial class VirtualDesktopStrip
{
    private sealed class PicturePress(int index, Point start, Vector threshold, ScrollContentPresenter viewport, double grabOffset)
    {
        internal readonly int Index = index;
        internal readonly Point Start = start;
        internal readonly Vector Threshold = threshold;
        internal readonly ScrollContentPresenter Viewport = viewport;
        internal readonly double GrabOffset = grabOffset;
        internal readonly double OriginalOffset = viewport.HorizontalOffset;
        internal Point Pointer = start;
        internal bool Dragging;
        internal int Destination = index;
        internal double Velocity;
        internal TimeSpan? LastFrame;
    }

    private Func<DesktopSnapshot, Guid, int, Task>? reorder;
    private PicturePress? press;
    private ContextMenu? moveMenu;
    private Grid? reorderLayer;
    private Border? marker;
    private int inputRevision;
    internal Func<bool>? ReorderAvailable { get; set; }
    internal Func<bool>? EditingOnAnotherDisplay { get; set; }
    internal Func<bool>? MotionEnabled { get; set; }
    internal bool HasReorder => reorder != null;
    internal bool HasPicturePress => press != null;
    internal bool ReorderBusy => press != null || moveMenu != null;
    private bool CanReorder => HasReorder && IsEnabled && IsVisible && Editing == null &&
        OriginAvailable?.Invoke() != false && ReorderAvailable?.Invoke() != false;

    internal void AnnounceReordered(int index)
    {
        if (!IsVisible || (uint)index >= (uint)tiles.Length || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        var face = tiles[index].Face;
        UIElementAutomationPeer.CreatePeerForElement(face)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent, $"{AutomationProperties.GetName(face)}, position {index + 1} of {tiles.Length}.",
            "DesktopOrder");
    }

    private void ConfigureReorder(DesktopTile tile, int index, DesktopSnapshot snapshot)
    {
        var face = tile.Face;
        face.Reorderable = face.IsEnabled = face.Focusable = face.IsTabStop = true;
        face.Cursor = Cursors.Hand;
        face.RequestBringIntoView += (_, e) =>
        {
            if (press != null || Mouse.LeftButton == MouseButtonState.Pressed) e.Handled = true;
        };
        AutomationProperties.SetPositionInSet(face, index + 1);
        AutomationProperties.SetSizeOfSet(face, snapshot.Ordered.Length);
        var menu = face.ContextMenu = new ContextMenu { PlacementTarget = face };
        bool Current() => CanReorder && ReferenceEquals(displayed, snapshot) && tiles[index] == tile && VisiblePart(face);
        void Add(string title, int destination)
        {
            var item = new MenuItem { Header = title, StaysOpenOnClick = true, IsEnabled = (uint)destination < (uint)snapshot.Ordered.Length };
            item.Click += async (_, e) =>
            {
                e.Handled = true;
                if (!item.IsEnabled || moveMenu != menu || !Current()) return;
                int revision = inputRevision;
                moveMenu = null;
                menu.IsOpen = false;
                await Dispatcher.Yield(DispatcherPriority.Input);
                if (revision != inputRevision || ReorderBusy || !Current() || !face.Focus()) return;
                await reorder!(snapshot, snapshot.Ordered[index], destination);
            };
            menu.Items.Add(item);
        }
        Add("Move left", index - 1);
        Add("Move right", index + 1);
        face.ContextMenuOpening += (_, e) =>
        {
            e.Handled = ReorderBusy || !Current();
            menu.ClearValue(ContextMenu.PlacementProperty);
        };
        menu.Opened += (_, _) =>
        {
            if (ReorderBusy || !Current()) { menu.IsOpen = false; return; }
            moveMenu = menu;
            PreviewViewportChanged?.Invoke();
        };
        menu.Closed += (_, _) => { if (moveMenu == menu) moveMenu = null; };
    }

    internal void OpenReorderMenu()
    {
        if (!HasReorder || Editing != null || !IsKeyboardFocusWithin) return;
        var tile = Array.Find(tiles, t => t.IsKeyboardFocusWithin);
        if (tile?.Face.ContextMenu is { } menu && !ReorderBusy && CanReorder && VisiblePart(tile.Face) && tile.Face.Focus())
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (press != null) { CancelReorder(); e.Handled = true; return; }
        if (e.Handled || e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DesktopRailButton { Reorderable: true } face || Editing != null ||
            EditingOnAnotherDisplay?.Invoke() == true) return;
        e.Handled = true;
        if (e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None)
            BeginPicturePress(face, e.GetPosition(this));
    }

    private void BeginPicturePress(DesktopRailButton face, Point point)
    {
        if (ReorderBusy || !CanReorder || Mouse.Captured != null || InputHitTest(point) != face ||
            face.Parent is not DesktopTile tile ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport) return;
        int index = Array.IndexOf(tiles, tile);
        if (index < 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var threshold = new Vector(Win32Interop.GetSystemMetricsForDpi(68, (uint)dpi.PixelsPerInchX) / dpi.DpiScaleX,
            Win32Interop.GetSystemMetricsForDpi(69, (uint)dpi.PixelsPerInchY) / dpi.DpiScaleY);
        if (threshold.X <= 0 || threshold.Y <= 0 || !face.Focus() || !CaptureMouse()) return;
        press = new(index, point, threshold, viewport, index * (tile.Width + 4) - viewport.HorizontalOffset);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (press == null) return;
        e.Handled = true;
        if (e.LeftButton != MouseButtonState.Pressed) CancelReorder();
        else MovePicture(e.GetPosition(this));
    }

    private void MovePicture(Point point)
    {
        if (press is not { } drag) return;
        if (!IsMouseCaptured || !CanReorder || !tiles[drag.Index].Face.IsKeyboardFocused) { CancelReorder(); return; }
        PreviewPicture(drag, point);
    }

    private void PreviewPicture(PicturePress drag, Point point)
    {
        if (!drag.Dragging)
        {
            var delta = point - drag.Start;
            if (Math.Abs(delta.X) < drag.Threshold.X && Math.Abs(delta.Y) < drag.Threshold.Y) return;
            drag.Dragging = true;
            // DWM card HWNDs are above WPF and cannot follow a clipped render transform.
            PreviewViewportChanged?.Invoke();
            var source = tiles[drag.Index];
            Panel.SetZIndex(source, 1);
            source.InHand = true;
            source.Background = Background;
            source.Opacity = source.Face.HighContrast ? 1 : .88;
            SetCloseSuppressed(true);
            Cursor = Cursors.SizeWE;
            marker = new Border
            {
                Width = 6, Height = source.ActualHeight, CornerRadius = new(3), BorderThickness = new(1),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                BorderBrush = source.Face.HighContrast ? SystemColors.WindowBrush : source.Face.Colors.Edge,
                Background = source.Face.HighContrast ? SystemColors.WindowTextBrush : source.Face.Colors.Lit,
                IsHitTestVisible = false, RenderTransform = new TranslateTransform()
            };
            reorderLayer!.Children.Add(marker);
        }
        Track(drag, point);
    }

    private void Track(PicturePress drag, Point point)
    {
        drag.Pointer = point;
        var viewport = drag.Viewport;
        var local = TranslatePoint(point, viewport);
        double width = viewport.ActualWidth;
        var source = tiles[drag.Index];
        double pitch = source.Width + 4;
        double offset = viewport.HorizontalOffset;
        bool inside = local.X >= 0 && local.X < width && local.Y >= 0 && local.Y < source.Height;
        double origin = drag.Index * pitch - offset;
        double x = Math.Clamp(point.X - drag.Start.X + drag.GrabOffset, 0, Math.Max(0, width - pitch));
        if (source.RenderTransform is not TranslateTransform hand)
            source.RenderTransform = hand = new TranslateTransform();
        hand.X = x - origin;
        int destination = inside ? InsertionIndex(local.X + offset, pitch, tiles.Length, drag.Index, drag.Destination) : -1;
        if (destination != drag.Destination)
        {
            drag.Destination = destination;
            ShiftNeighbors(drag, pitch);
        }
        marker!.Visibility = destination >= 0 && destination != drag.Index ? Visibility.Visible : Visibility.Hidden;
        double edge = (destination > drag.Index ? destination + 1 : destination) * pitch - offset;
        var corner = viewport.TranslatePoint(new Point(), reorderLayer);
        ((TranslateTransform)marker.RenderTransform).X = corner.X + Math.Clamp(edge - 3, 0, Math.Max(0, width - 6));
        ((TranslateTransform)marker.RenderTransform).Y = corner.Y;
        double zone = Math.Min(42, width / 4);
        double speed = !inside || zone <= 0 ? 0 : local.X < zone ? local.X / zone - 1 :
            local.X > width - zone ? (local.X - width) / zone + 1 : 0;
        if (speed < 0 && offset <= .01 || speed > 0 && offset >= scroll.ScrollableWidth - .01) speed = 0;
        if (speed == 0) StopScroll(drag);
        else
        {
            if (drag.Velocity == 0) CompositionTarget.Rendering += ScrollFrame;
            drag.Velocity = speed * pitch * 4;
        }
    }

    // Use untransformed slots, not the animated neighbors, with a small deadband at the midpoint.
    internal static int InsertionIndex(double x, double pitch, int count, int source, int previous)
    {
        int gap = Math.Clamp((int)Math.Floor(x / pitch + .5), 0, count);
        int next = gap > source ? gap - 1 : gap;
        if (previous >= 0 && Math.Abs(next - previous) == 1)
        {
            double boundary = (Math.Max(previous, next) + (Math.Max(previous, next) > source ? .5 : -.5)) * pitch;
            if (Math.Abs(x - boundary) < 3) return previous;
        }
        return next;
    }

    private void ShiftNeighbors(PicturePress drag, double pitch)
    {
        bool animate = !tiles[drag.Index].Face.HighContrast && SystemParameters.ClientAreaAnimation && MotionEnabled?.Invoke() != false;
        int to = drag.Destination < 0 ? drag.Index : drag.Destination;
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i == drag.Index) continue;
            double x = i > drag.Index && i <= to ? -pitch : i < drag.Index && i >= to ? pitch : 0;
            var tile = tiles[i];
            if (tile.RenderTransform is not TranslateTransform shift)
            {
                if (x == 0) continue;
                tile.RenderTransform = shift = new TranslateTransform();
            }
            if ((double)shift.GetAnimationBaseValue(TranslateTransform.XProperty) == x) continue;
            double from = shift.X;
            shift.X = x;
            double left = i * pitch - drag.Viewport.HorizontalOffset;
            bool visible = left > -2 * pitch && left < drag.Viewport.ActualWidth + pitch;
            shift.BeginAnimation(TranslateTransform.XProperty, animate && visible ? new DoubleAnimation(from, x, TimeSpan.FromMilliseconds(125))
            { DecelerationRatio = 1, FillBehavior = FillBehavior.Stop } : null);
        }
    }

    private void ScrollFrame(object? sender, EventArgs e)
    {
        if (press is not { Dragging: true } drag) return;
        if (!CanReorder || !IsMouseCaptured) { CancelReorder(); return; }
        var time = ((RenderingEventArgs)e).RenderingTime;
        var elapsed = time - (drag.LastFrame ?? time);
        drag.LastFrame = time;
        if (elapsed <= TimeSpan.Zero) return;
        ScrollByTime(drag, elapsed);
    }

    private void ScrollByTime(PicturePress drag, TimeSpan elapsed)
    {
        var viewport = drag.Viewport;
        viewport.SetHorizontalOffset(Math.Clamp(viewport.HorizontalOffset + drag.Velocity * Math.Min(.04, elapsed.TotalSeconds),
            0, scroll.ScrollableWidth));
    }

    private void StopScroll(PicturePress drag)
    {
        if (drag.Velocity == 0) return;
        CompositionTarget.Rendering -= ScrollFrame;
        drag.Velocity = 0;
        drag.LastFrame = null;
    }

    protected override async void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (press == null || e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        await ReleasePictureAsync(e.GetPosition(this));
    }

    private async Task ReleasePictureAsync(Point point)
    {
        MovePicture(point);
        if (press is not { } drag || displayed is not { } snapshot) return;
        var face = tiles[drag.Index].Face;
        bool click = !drag.Dragging && face.Actionable && InputHitTest(point) == face;
        PointerInvoke?.Invoke(PointToScreen(point));
        bool moving = drag.Dragging && drag.Destination >= 0 && drag.Destination != drag.Index;
        CancelReorder(restoreScroll: !moving);
        if (!CanReorder || !ReferenceEquals(displayed, snapshot)) return;
        if (click) face.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, face));
        else if (moving)
            await reorder!(snapshot, snapshot.Ordered[drag.Index], drag.Destination);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (press != null && !IsMouseCaptured) CancelReorder();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (press != null) CancelReorder();
    }

    internal void CancelReorder(bool restoreScroll = true)
    {
        inputRevision++;
        if (moveMenu != null) moveMenu.IsOpen = false;
        moveMenu = null;
        if (press is not { } drag) return;
        press = null;
        StopScroll(drag);
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!drag.Dragging) return;
        reorderLayer!.Children.Remove(marker!);
        marker = null;
        Cursor = null;
        foreach (var tile in tiles) tile.ClearValue(RenderTransformProperty);
        var source = tiles[drag.Index];
        Panel.SetZIndex(source, 0);
        source.InHand = false;
        source.Background = Brushes.Transparent;
        source.Opacity = 1;
        SetCloseSuppressed(false);
        if (restoreScroll && IsVisible) drag.Viewport.SetHorizontalOffset(drag.OriginalOffset);
        PreviewViewportChanged?.Invoke();
    }
}
