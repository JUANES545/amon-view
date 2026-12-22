using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowScatter;

internal sealed class DesktopImeStroke
{
    private Key key;
    internal bool Held => key != Key.None;
    internal void Arm(Key physical)
    {
        if (physical is Key.Return or Key.Escape) key = physical;
    }
    internal bool OwnsRemainder(Key physical, bool down, bool repeat)
    {
        if (!Held || key != physical) return false;
        if (!down || !repeat) key = Key.None;
        return !down || repeat;
    }
}

internal partial class VirtualDesktopStrip : Border
{
    internal const double SearchMaxHeight = 72;
    internal static bool FitsDisplay(double width, double height) => width >= 240 && height >= 320;
    internal StackPanel Cards { get; } = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer scroll;
    private readonly DockPanel rail = new();
    private DesktopTile[] tiles = [];
    private DesktopRailButton? add, addLeft;
    private DesktopSnapshot? displayed;
    private byte[] allowed = [];
    private int active;
    private bool canMove;
    private enum FocusPart { Picture, Name, Close, AddLeft, AddRight }
    private (Guid Id, FocusPart Part)? pendingFocus;
    private Func<DesktopSnapshot, Guid, Task>? change, close;
    private Func<DesktopSnapshot, Task>? create, prepend;
    private IReadOnlyDictionary<Guid, DesktopLabel>? catalog;
    internal Func<bool>? BeginEdit { get; set; }
    internal Func<bool>? OriginAvailable { get; set; }
    internal void RevokeQueuedInput()
    {
        CancelReorder();
        add?.RevokeInvoke();
        addLeft?.RevokeInvoke();
        foreach (var tile in tiles) { tile.Face.RevokeInvoke(); tile.NameButton.RevokeInvoke(); tile.CloseButton?.RevokeInvoke(); }
    }
    internal Func<Task>? CommitEdit { get; set; }
    internal Func<bool>? CancelOtherEdit { get; set; }
    internal Action<Point>? PointerInvoke { get; set; }
    internal sealed record Draft(DesktopSnapshot Snapshot, Guid Id, DesktopLabel Original, DesktopTile Tile, TextBox Input)
    {
        internal CancellationTokenSource Lifetime { get; } = new();
    }
    internal Draft? Editing { get; private set; }
    private bool composing;
    internal DesktopImeStroke ImeStroke { get; set; } = new();
    internal bool CommitBlocked => composing || ImeStroke.Held;
    internal double FontScale => Math.Max(13, (double)GetValue(TextBlock.FontSizeProperty));
    internal int DesktopCount => tiles.Length;
    internal bool HasCreate => add != null;
    internal bool HasPrepend => prepend != null;
    internal bool HasClose => close != null;
    internal void SetCloseSuppressed(bool suppress)
    {
        suppress |= press?.Dragging == true;
        foreach (var tile in tiles)
            if (tile.CloseButton is { } button) button.Visibility = suppress ? Visibility.Collapsed : Visibility.Visible;
    }
    internal DesktopRailPlacement? Placement { get; private set; }
    private (int Count, double Font, double Dpi, double Width) captionMeasure;
    protected double MinimumCaption(double font, int count)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (captionMeasure.Count == count && captionMeasure.Font == font && captionMeasure.Dpi == dpi) return captionMeasure.Width;
        var typeface = new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double Measure(string text) => new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, font, Brushes.Black, dpi).WidthIncludingTrailingWhitespace;
        double widest = Enumerable.Range(1, Math.Max(1, count)).Max(i => Measure($"Desktop {i}"));
        captionMeasure = (count, font, dpi, Math.Ceiling(widest) + 8);
        return captionMeasure.Width;
    }
    internal event Action? PreviewViewportChanged;
    private DesktopTile? dropTile;
    internal DesktopRailButton? SetDropTarget(Guid? target)
    {
        var next = target is { } id ? Array.Find(tiles, t => t.Tag is Guid key && key == id) : null;
        if (next != dropTile)
        {
            dropTile?.SetDropTarget(false);
            dropTile = next;
            next?.SetDropTarget(true);
        }
        return next?.Face;
    }

    internal (double Width, double Height)? UpdateDropPreview((bool OverStrip, Guid? Target) hit, bool verified, double dpi)
    {
        SetDropTarget(hit.OverStrip && verified ? hit.Target : null);
        return hit.OverStrip && Placement is { } p
            ? (p.ImageWidth * dpi * .56, p.ImageHeight * dpi * .64) : null;
    }

    internal IEnumerable<Rect> CloseBounds()
    {
        if (!IsVisible) yield break;
        foreach (var tile in tiles)
            if (tile.CloseButton is { IsHitTestVisible: true } && tile.CloseBounds() is { } bounds)
                yield return bounds;
    }
    internal DesktopRailButton? ActiveFace => (uint)active < (uint)tiles.Length ? tiles[active].Face : null;

    internal void DescribePreviewOptions(bool current, bool others)
    {
        foreach (var tile in tiles)
        {
            var face = tile.Face;
            face.PreviewEnabled = face.IsCurrent ? current : others;
            face.DescribeSource();
            face.InvalidateVisual();
        }
    }
    internal enum Gesture { Invoke, First, Left, Right }

    internal VirtualDesktopStrip()
    {
        CornerRadius = new(15); SnapsToDevicePixels = true;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, "Virtual desktops");
        SetResourceReference(TextBlock.FontSizeProperty, SystemFonts.MessageFontSizeKey);
        scroll = new ScrollViewer { Content = Cards, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new(0), BorderThickness = new(0), CanContentScroll = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.HorizontalOnly };
        scroll.ScrollChanged += (_, _) =>
        {
            PreviewViewportChanged?.Invoke();
            if (press is { Dragging: true } drag) Track(drag, drag.Pointer);
            if (Visibility == Visibility.Hidden) RevealPreparedViewport(null, EventArgs.Empty);
        };
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (press != null) { e.Handled = true; return; }
            if (tiles.Length == 0 || !double.IsFinite(tiles[0].Width) || scroll.ScrollableWidth <= 0 || e.Delta == 0) return;
            PreviewViewportChanged?.Invoke();
            scroll.ScrollToHorizontalOffset(Pan(scroll.HorizontalOffset, scroll.ScrollableWidth, tiles[0].Width + 4,
                e.Delta / (double)Mouse.MouseWheelDeltaForOneLine));
            e.Handled = true;
        };
        Loaded += (_, _) => { SystemParameters.StaticPropertyChanged += OnSystemChanged; ApplyPalette(SystemParameters.HighContrast); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelReorder(); };
        Unloaded += (_, _) => { SystemParameters.StaticPropertyChanged -= OnSystemChanged; CancelReorder(); CancelEdit(); };
        ApplyPalette(SystemParameters.HighContrast);
    }

    private void OnSystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation)) CancelReorder();
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) { ApplyPalette(SystemParameters.HighContrast); PreviewViewportChanged?.Invoke(); }
    }

    internal void ApplyPalette(bool contrast)
    {
        if (scroll.Resources.Contains("SettingsScrollBarStyle")) SettingsControlStyles.ApplyScrollBar(scroll.Resources, contrast);
        Background = contrast ? SystemColors.WindowBrush : SharedBrushes.Graphite;
        foreach (var tile in tiles) tile.SetPalette(contrast);
        if (add != null) { add.HighContrast = contrast; add.InvalidateVisual(); }
        if (addLeft != null) { addLeft.HighContrast = contrast; addLeft.InvalidateVisual(); }
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new RailPeer(this);
    private sealed class RailPeer(VirtualDesktopStrip owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => "Group";
    }
    internal virtual int Choose(byte[] permissions, int current, bool allowCreate, int index, Gesture gesture)
    {
        int leading = permissions.Length + 1;
        bool Can(int i) => i == leading ? HasPrepend : i == permissions.Length ? allowCreate :
            (uint)i < (uint)permissions.Length && i != current && permissions[i] != 0;
        if (gesture == Gesture.Invoke) return Can(index) ? index : -1;
        if (gesture == Gesture.First && HasPrepend) return leading;
        if (index == leading && gesture == Gesture.Left) return -1;
        if (index == leading) index = -1;
        int step = gesture == Gesture.Left ? -1 : 1;
        for (int i = gesture == Gesture.First ? 0 : index + step; i >= 0 && i <= permissions.Length; i += step)
            if (Can(i)) return i;
        return gesture == Gesture.Left && HasPrepend ? leading : -1;
    }
    internal virtual double Pan(double offset, double limit, double width, double steps) => Math.Clamp(offset - width * steps, 0, limit);
    private int Resolve(int i, Gesture gesture) => displayed == null || !IsEnabled ? -1 : Choose(allowed, active, create != null, i, gesture);
    private Button? Target(int index) => index < 0 ? null : index == tiles.Length ? add :
        index == tiles.Length + 1 ? addLeft : tiles[index].Face;
    internal Button? FirstAction => IsVisible ? (HasReorder && !HasPrepend ? tiles[0].Face : Target(Resolve(-1, Gesture.First))) ??
        tiles.FirstOrDefault(t => t.NameButton.IsEnabled)?.NameButton : null;
    internal void FocusAdjacent(bool left)
    {
        int index = addLeft?.IsKeyboardFocused == true ? tiles.Length + 1 :
            add?.IsKeyboardFocused == true ? tiles.Length : Array.FindIndex(tiles, t => t.IsKeyboardFocusWithin);
        if (index < 0) return;
        if (!HasReorder) { Target(Resolve(index, left ? Gesture.Left : Gesture.Right))?.Focus(); return; }
        int next = (index == tiles.Length + 1 ? -1 : index) + (left ? -1 : 1);
        if (next >= -1 && next <= tiles.Length) (next == -1 ? addLeft : Target(next))?.Focus();
    }

    private bool VisiblePart(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        if (element == add || element == addLeft) return true;
        if (scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter { IsVisible: true } viewport ||
            !viewport.IsAncestorOf(element)) return false;
        var area = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        if (element is DesktopCloseButton) return new Rect(viewport.RenderSize).Contains(area);
        return Rect.Intersect(area, new Rect(viewport.RenderSize)) is { IsEmpty: false, Width: > 0, Height: > 0 };
    }

    internal void RenderForOverview(DesktopSnapshot? snapshot, DesktopCapabilities capabilities, bool pending,
        Func<DesktopSnapshot, Guid, Task> switchDesktop, Func<DesktopSnapshot, Guid, bool> canSwitchTo,
        Func<DesktopSnapshot, Task> createDesktop, Guid? pendingTarget, IReadOnlyDictionary<Guid, DesktopLabel>? labels,
        DesktopRailButton.Palette palette, IReadOnlyDictionary<Guid, int>? scenes,
        Func<DesktopSnapshot, Task>? prependDesktop = null, bool pendingPrepend = false,
        Func<DesktopSnapshot, Guid, Task>? closeDesktop = null, bool pendingClose = false,
        Func<DesktopSnapshot, Guid, int, Task>? reorderDesktop = null, bool pendingReorder = false)
    {
        Render(snapshot, pending, capabilities.HasFlag(DesktopCapabilities.Switch) ? switchDesktop : null,
            capabilities.HasFlag(DesktopCapabilities.Move), canSwitchTo, capabilities.HasFlag(DesktopCapabilities.Create) ? createDesktop : null,
            pendingTarget, labels, palette, scenes, capabilities.HasFlag(DesktopCapabilities.List),
            capabilities.HasFlag(DesktopCapabilities.Create | DesktopCapabilities.Prepend) ? prependDesktop : null, pendingPrepend,
            capabilities.HasFlag(DesktopCapabilities.List | DesktopCapabilities.Close) ? closeDesktop : null, pendingClose,
            capabilities.HasFlag(DesktopCapabilities.List | DesktopCapabilities.Reorder) ? reorderDesktop : null, pendingReorder);
    }

    internal void Render(DesktopSnapshot? snapshot, bool pending, Func<DesktopSnapshot, Guid, Task>? switchDesktop = null,
        bool canMove = false, Func<DesktopSnapshot, Guid, bool>? canSwitchTo = null, Func<DesktopSnapshot, Task>? createDesktop = null,
        Guid? pendingTarget = null, IReadOnlyDictionary<Guid, DesktopLabel>? labels = null,
        DesktopRailButton.Palette? palette = null, IReadOnlyDictionary<Guid, int>? scenes = null, bool canRename = true,
        Func<DesktopSnapshot, Task>? prependDesktop = null, bool pendingPrepend = false,
        Func<DesktopSnapshot, Guid, Task>? closeDesktop = null, bool pendingClose = false,
        Func<DesktopSnapshot, Guid, int, Task>? reorderDesktop = null, bool pendingReorder = false)
    {
        if (snapshot is not { Ordered.Length: > 1 }) { closeDesktop = null; reorderDesktop = null; }
        byte[] permissions = pending && ReferenceEquals(snapshot, displayed) ? allowed :
            snapshot?.Ordered.Select(id => (byte)(switchDesktop != null && (canSwitchTo?.Invoke(snapshot, id) ?? true) ? 1 : 0)).ToArray() ?? [];
        bool rebuild = !ReferenceEquals(snapshot, displayed) || (create == null) != (createDesktop == null) ||
            (prepend == null) != (prependDesktop == null) || (close == null) != (closeDesktop == null) ||
            HasReorder != (reorderDesktop != null) || this.canMove != canMove || !allowed.AsSpan().SequenceEqual(permissions);
        if (pending || rebuild) CancelReorder();
        bool arrived = snapshot != null && snapshot.Active != displayed?.Active;
        if ((pending || rebuild) && IsKeyboardFocusWithin && Editing == null && displayed != null)
        {
            int i = Array.FindIndex(tiles, t => t.IsKeyboardFocusWithin);
            if (i >= 0) pendingFocus = (displayed.Ordered[i], tiles[i].NameButton.IsKeyboardFocused ? FocusPart.Name :
                tiles[i].CloseButton?.IsKeyboardFocused == true ? FocusPart.Close : FocusPart.Picture);
            else if (add?.IsKeyboardFocused == true || addLeft?.IsKeyboardFocused == true)
                pendingFocus = (Guid.Empty, addLeft?.IsKeyboardFocused == true ? FocusPart.AddLeft : FocusPart.AddRight);
        }
        if (snapshot == null || arrived) pendingFocus = null;
        reorder = reorderDesktop;
        change = switchDesktop; create = createDesktop; prepend = prependDesktop; close = closeDesktop; catalog = labels; this.canMove = canMove;
        IsEnabled = !pending;
        if (rebuild)
        {
            SetDropTarget(null);
            LayoutUpdated -= RevealPreparedViewport;
            Placement = null;
            Visibility = Visibility.Collapsed;
            CancelEdit();
            PreviewViewportChanged?.Invoke();
            displayed = snapshot; allowed = permissions;
            Child = null;
            reorderLayer?.Children.Clear();
            reorderLayer = null;
            Cards.Children.Clear(); rail.Children.Clear(); tiles = []; add = addLeft = null;
            if (snapshot != null)
            {
                active = Array.IndexOf(snapshot.Ordered, snapshot.Active);
                tiles = new DesktopTile[permissions.Length];
                for (int i = 0; i < tiles.Length; i++)
                {
                    int index = i; Guid id = snapshot.Ordered[i];
                    var face = new DesktopRailButton("", false, i == active, Choose(allowed, active, create != null, i, Gesture.Invoke) >= 0);
                    face.PointerInvoke = PointerInvoke;
                    var tile = tiles[i] = new(face, HasClose) { Tag = canMove && i != active ? id : null };
                    if (HasReorder) ConfigureReorder(tile, index, snapshot);
                    if (tile.CloseButton is { } remove)
                    {
                        remove.PointerInvoke = PointerInvoke;
                        remove.Available = () => IsEnabled && Editing == null && OriginAvailable?.Invoke() != false &&
                            ReferenceEquals(snapshot, displayed) && index < tiles.Length && ReferenceEquals(tiles[index], tile) &&
                            remove.IsHitTestVisible && VisiblePart(remove);
                        remove.Click += async (_, e) =>
                        {
                            e.Handled = true;
                            if (remove.IsEnabled && remove.Available() && close != null) await close(snapshot, id);
                        };
                    }
                    face.Available = () => OriginAvailable?.Invoke() != false && ReferenceEquals(snapshot, displayed) && index < tiles.Length &&
                        ReferenceEquals(tiles[index], tile) && VisiblePart(face);
                    tile.NameButton.Available = () => OriginAvailable?.Invoke() != false && ReferenceEquals(snapshot, displayed) && index < tiles.Length &&
                        ReferenceEquals(tiles[index], tile) && VisiblePart(tile.NameButton);
                    Cards.Children.Add(tile);
                    if (i == active) face.ApertureChanged += () => PreviewViewportChanged?.Invoke();
                    face.Click += async (_, _) =>
                    {
                        if (press == null && ReferenceEquals(snapshot, displayed) && VisiblePart(face) && Resolve(index, Gesture.Invoke) == index &&
                            ReferenceEquals(tiles[index], tile) && change != null) await change(snapshot, id);
                    };
                    tile.NameButton.Click += (_, _) => { if (index < tiles.Length && ReferenceEquals(tile, tiles[index])) StartEdit(snapshot, id, index); };
                    tile.PreviewKeyDown += (_, e) =>
                    {
                        if (e.Key == Key.F2 && !e.IsRepeat && Editing == null)
                        { e.Handled = true; StartEdit(snapshot, id, index); }
                    };
                }
                void AddAction(bool left)
                {
                    int index = tiles.Length + (left ? 1 : 0);
                    var button = new DesktopRailButton(left ? "New desktop at the far left" : "New desktop", true, false, true)
                    {
                        Margin = left ? new(0, 0, 4, 0) : new(4, 0, 0, 0), PointerInvoke = PointerInvoke,
                        HighContrast = SystemParameters.HighContrast
                    };
                    if (left) addLeft = button; else add = button;
                    bool Current() => ReferenceEquals(snapshot, displayed) && ReferenceEquals(button, left ? addLeft : add) && VisiblePart(button);
                    button.Available = () => OriginAvailable?.Invoke() != false && Current();
                    button.Click += async (_, _) =>
                    {
                        if (Current() && Resolve(index, Gesture.Invoke) == index && CancelOtherEdit?.Invoke() != true &&
                            (left ? prepend : create) is { } action) await action(snapshot);
                    };
                    DockPanel.SetDock(button, left ? Dock.Left : Dock.Right);
                    KeyboardNavigation.SetTabIndex(button, left ? 0 : 2);
                    rail.Children.Add(button);
                }
                if (prepend != null) AddAction(true);
                if (create != null) AddAction(false);
                KeyboardNavigation.SetTabIndex(scroll, 1);
                rail.Children.Add(scroll);
                if (HasReorder) reorderLayer = new Grid { Children = { rail } };
                Child = (UIElement?)reorderLayer ?? rail;
            }
            else Child = null;
        }
        for (int i = 0; i < tiles.Length; i++)
        {
            Guid id = snapshot!.Ordered[i];
            var label = labels?.GetValueOrDefault(id);
            var tile = tiles[i];
            tile.Face.Scene = label?.Scene ?? scenes?.GetValueOrDefault(id, -1) ?? -1;
            tile.Face.Colors = palette ?? DesktopRailButton.Green;
            tile.SetName(label?.Name(i) ?? $"Desktop {i + 1}");
            tile.NameButton.IsEnabled = canRename && label != null && !pending;
            tile.SetPalette(SystemParameters.HighContrast);
            tile.Face.SetWaiting(pending && !pendingClose && pendingTarget == id, pendingReorder);
            if (tile.CloseButton is { } remove && snapshot.CloseNeighbor(id) is { } neighbor)
            {
                int index = Array.IndexOf(snapshot.Ordered, neighbor);
                string name = labels?.GetValueOrDefault(neighbor)?.Name(index) ?? $"Desktop {index + 1}";
                AutomationProperties.SetHelpText(remove, $"Open windows move to {name}. Applications stay open.");
                AutomationProperties.SetItemStatus(remove, pending && pendingClose && pendingTarget == id ? "Closing desktop" : "");
            }
        }
        add?.SetWaiting(pending && pendingTarget == Guid.Empty && !pendingPrepend);
        addLeft?.SetWaiting(pending && pendingTarget == Guid.Empty && pendingPrepend);
    }

    private void RestoreFocus(DesktopSnapshot snapshot)
    {
        if (IsEnabled && IsVisible && pendingFocus is { } restore)
        {
            pendingFocus = null;
            if (Window.GetWindow(this)?.IsActive == true &&
                (IsKeyboardFocusWithin || Keyboard.FocusedElement == null ||
                    HasReorder && restore.Part == FocusPart.Picture && Keyboard.FocusedElement == Window.GetWindow(this)))
            {
                int i = Array.IndexOf(snapshot.Ordered, restore.Id);
                Button? previous = restore.Part switch
                {
                    FocusPart.AddLeft => addLeft,
                    FocusPart.AddRight => add,
                    _ when i < 0 => tiles[active].NameButton,
                    FocusPart.Name => tiles[i].NameButton,
                    FocusPart.Close => tiles[i].CloseButton,
                    _ => tiles[i].Face
                };
                if (previous?.IsEnabled == true)
                {
                    previous.Focus();
                    if (HasReorder && restore.Part == FocusPart.Picture) previous.BringIntoView();
                }
            }
        }
    }

    private void StartEdit(DesktopSnapshot snapshot, Guid id, int index)
    {
        if (press != null || !ReferenceEquals(snapshot, displayed) || !IsVisible || !tiles[index].NameButton.IsEnabled || !VisiblePart(tiles[index].NameButton) || Editing?.Id == id ||
            catalog?.GetValueOrDefault(id) is not { } entry || BeginEdit?.Invoke() != true) return;
        var tile = tiles[index];
        var input = tile.Edit(entry.Name(index));
        var draft = Editing = new(snapshot, id, entry, tile, input);
        SetCloseSuppressed(true);
        void Compose(object sender, TextCompositionEventArgs e)
        {
            if (ReferenceEquals(Editing, draft)) composing = e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off;
        }
        input.AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler(Compose), true);
        input.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, new TextCompositionEventHandler(Compose), true);
        input.AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler((_, _) =>
        { if (ReferenceEquals(Editing, draft)) composing = false; }), true);
        input.TextChanged += (_, _) => tile.SetValidation(null);
    }

    internal void CancelEdit(bool focus = false)
    {
        var draft = Editing; Editing = null; composing = false;
        draft?.Lifetime.Cancel(); draft?.Lifetime.Dispose();
        draft?.Tile.EndEdit(focus);
        if (draft != null) SetCloseSuppressed(false);
    }
    internal void EditError(string error, bool focus)
    {
        if (Editing?.Input is not { } input) return;
        Editing.Tile.SetValidation(error);
        if (focus && Window.GetWindow(this)?.IsActive == true) input.Focus();
        if (AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(input)?.RaiseNotificationEvent(AutomationNotificationKind.ActionAborted,
                AutomationNotificationProcessing.MostRecent, error, "DesktopAlias");
    }

    internal void AnnouncePending(Guid? target, bool prepend = false, bool closing = false)
    {
        if (displayed == null || !IsVisible || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        int index = target is { } id ? Array.IndexOf(displayed.Ordered, id) : tiles.Length + (prepend ? 1 : 0);
        var button = closing && (uint)index < (uint)tiles.Length ? tiles[index].CloseButton : Target(index);
        if (button != null && !string.IsNullOrEmpty(AutomationProperties.GetItemStatus(button)))
            UIElementAutomationPeer.CreatePeerForElement(button)?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.MostRecent, AutomationProperties.GetItemStatus(button), "DesktopActionPending");
    }
    internal bool RouteEditKey(KeyEventArgs e, bool down)
    {
        if (Editing is not { } draft) return false;
        if (!draft.Input.IsKeyboardFocusWithin && e.Key != Key.Escape) return false;
        var physical = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key == Key.System ? e.SystemKey : e.Key;
        if (e.Key == Key.ImeProcessed || composing)
        {
            if (down) ImeStroke.Arm(physical);
            return true;
        }
        if (e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            if (down && !e.IsRepeat)
            {
                if (e.Key == Key.Escape) CancelEdit(true);
                else if (CommitEdit != null) _ = CommitEdit();
            }
        }
        return true;
    }

    internal virtual DesktopRailPlacement Layout(double width, double height, double aspect, double font, int count,
        bool allowCreate, double searchBottom, double rightInset, bool prepend = false) => DesktopRailPlacement.Fit(width, height, aspect, font,
            SystemParameters.HorizontalScrollBarHeight, count, allowCreate, searchBottom, rightInset, MinimumCaption(font, count), prepend);

    internal void Position(DesktopRailPlacement p)
    {
        if (displayed is not { } snapshot) return;
        bool entering = Visibility == Visibility.Collapsed;
        if (!entering && Placement == p) { RestoreFocus(snapshot); return; }
        CancelReorder();
        Placement = p;
        PreviewViewportChanged?.Invoke();
        if (entering) Visibility = Visibility.Hidden;
        bool overflow = p.Width < 2 * p.Padding + (p.CardWidth + 4) * tiles.Length + (HasPrepend ? 96 : HasCreate ? 48 : 0) - 1e-8;
        scroll.HorizontalScrollBarVisibility = overflow ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
        Width = p.Width; Height = p.Height; Padding = new(p.Padding);
        if (overflow && !scroll.Resources.Contains("SettingsScrollBarStyle"))
            SettingsControlStyles.ApplyScrollBar(scroll.Resources, SystemParameters.HighContrast);
        Canvas.SetLeft(this, p.Left); Canvas.SetTop(this, p.Top);
        foreach (var tile in tiles) tile.Place(p, FontScale);
        add?.Place(44, 44);
        addLeft?.Place(44, 44);
        if (!entering) { RestoreFocus(snapshot); return; }
        // Establish the real viewport and offset while neither input nor composition can see the rail.
        Measure(new(p.Width, p.Height));
        Arrange(new(p.Left, p.Top, p.Width, p.Height));
        LayoutUpdated -= RevealPreparedViewport;
        LayoutUpdated += RevealPreparedViewport;
        RevealPreparedViewport(null, EventArgs.Empty);
        UpdateLayout();
        RevealPreparedViewport(null, EventArgs.Empty);
    }

    private void RevealPreparedViewport(object? sender, EventArgs e)
    {
        if (Visibility != Visibility.Hidden || displayed is not { } snapshot || Placement is not { } p)
        {
            LayoutUpdated -= RevealPreparedViewport;
            return;
        }
        if (!IsArrangeValid || Math.Abs(ActualWidth - p.Width) > 1 || Math.Abs(ActualHeight - p.Height) > 1 ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport ||
            viewport.ActualWidth <= 0 || !viewport.IsArrangeValid) return;
        bool overflow = scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Visible;
        if (overflow != (scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible)) return;
        if (overflow)
        {
            if (viewport.ViewportWidth <= 0 || scroll.ScrollableWidth <= 0) return;
            int reveal = pendingFocus is { } focus ? Array.IndexOf(snapshot.Ordered, focus.Id) : -1;
            if (reveal < 0) reveal = active;
            double offset = Math.Clamp((reveal + 1) * (p.CardWidth + 4) - viewport.ViewportWidth, 0,
                Math.Max(0, viewport.ExtentWidth - viewport.ViewportWidth));
            if (Math.Abs(offset - viewport.HorizontalOffset) > .01)
            {
                viewport.SetHorizontalOffset(offset);
                return;
            }
            if (Math.Abs(viewport.HorizontalOffset - scroll.HorizontalOffset) > .01) return;
        }
        LayoutUpdated -= RevealPreparedViewport;
        Visibility = Visibility.Visible;
        RestoreFocus(snapshot);
    }
    internal Guid? DropTarget(Point point, DesktopSnapshot snapshot)
    {
        if (ReorderBusy || !ReferenceEquals(displayed, snapshot) || !IsEnabled || Editing != null || !canMove) return null;
        // A non-adjacent picture is disabled for clicks, but is still a valid drop target.
        var hit = VisualTreeHelper.HitTest(this, point)?.VisualHit;
        for (; hit is Visual && hit != this; hit = VisualTreeHelper.GetParent(hit))
        {
            if (hit is not DesktopRailButton { Parent: DesktopTile { Tag: Guid id } tile } face) continue;
            if (tile.CloseButton is { IsVisible: true } close &&
                new Rect(close.RenderSize).Contains(TranslatePoint(point, close))) return null;
            return VisiblePart(face) ? id : null;
        }
        return null;
    }

    internal void ClearLayouts()
    {
        foreach (var tile in tiles) if (!tile.Face.IsCurrent) tile.Face.SetVerified(false, false);
    }
    internal IEnumerable<(Guid Desktop, DesktopRailButton Face)> VisibleLayouts(DesktopSnapshot snapshot)
    {
        if (ReorderBusy || !IsVisible || !ReferenceEquals(displayed, snapshot)) yield break;
        for (int i = 0; i < tiles.Length; i++)
            if (i != active && !tiles[i].Face.Aperture.IsEmpty && VisiblePart(tiles[i].Face))
                yield return (snapshot.Ordered[i], tiles[i].Face);
    }
    internal bool CanApplyWallpapers(DesktopSnapshot snapshot) => IsVisible && ReferenceEquals(displayed, snapshot);
    internal void SetAssignedWallpapers(IReadOnlyDictionary<Guid, BitmapSource>? images)
    {
        if (displayed == null) return;
        for (int i = 0; i < tiles.Length; i++) tiles[i].Face.SetWallpaper(images?.GetValueOrDefault(displayed.Ordered[i]));
    }
    internal Rect VisiblePreviewBounds(DesktopRailButton? face = null)
    {
        int index = face == null ? active : Array.FindIndex(tiles, t => t.Face == face);
        if (ReorderBusy || !IsVisible || displayed == null || SystemParameters.HighContrast || (uint)index >= (uint)tiles.Length ||
            tiles[index].Face is not { IsVisible: true } card || card.Aperture.IsEmpty ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter { IsVisible: true } clip ||
            PresentationSource.FromVisual(card) == null || PresentationSource.FromVisual(clip) == null) return Rect.Empty;
        var bounds = new Rect(card.PointToScreen(card.Aperture.TopLeft), card.PointToScreen(card.Aperture.BottomRight));
        var viewport = new Rect(clip.PointToScreen(new()), clip.PointToScreen(new(clip.ActualWidth, clip.ActualHeight)));
        return viewport.Contains(bounds) ? bounds : Rect.Empty;
    }
}
