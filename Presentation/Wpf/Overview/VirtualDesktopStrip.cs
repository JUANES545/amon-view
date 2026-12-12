using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WindowScatter;

internal class VirtualDesktopStrip : Border
{
    internal const double SearchMaxHeight = 72;
    internal static bool FitsDisplay(double width, double height) => width >= 240 && height >= 320;
    internal StackPanel Cards { get; } = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer scroll;
    private readonly DockPanel rail = new();
    private DesktopTile[] tiles = [];
    private DesktopRailButton? add;
    private DesktopSnapshot? displayed;
    private byte[] allowed = [];
    private int active;
    private bool canMove;
    private (Guid Id, bool Name)? pendingFocus;
    private Func<DesktopSnapshot, Guid, Task>? change;
    private Func<DesktopSnapshot, Task>? create;
    private IReadOnlyDictionary<Guid, DesktopLabel>? catalog;
    internal Func<bool>? BeginEdit { get; set; }
    internal Func<Task>? CommitEdit { get; set; }
    internal Func<bool>? CancelOtherEdit { get; set; }
    internal Action<Point>? PointerInvoke { get; set; }
    internal sealed record Draft(DesktopSnapshot Snapshot, Guid Id, DesktopLabel Original, DesktopTile Tile, TextBox Input)
    {
        internal CancellationTokenSource Lifetime { get; } = new();
    }
    internal Draft? Editing { get; private set; }
    private bool composing;
    private Key imeStroke;
    internal bool CommitBlocked => composing || imeStroke != Key.None;
    internal double FontScale => Math.Max(13, (double)GetValue(TextBlock.FontSizeProperty));
    internal int DesktopCount => tiles.Length;
    internal bool HasCreate => add != null;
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
    internal event Action? BackdropChanged;
    internal Brush? ActiveBackdrop => (uint)active < (uint)tiles.Length ? tiles[active].Face.Backdrop : null;
    internal enum Gesture { Invoke, First, Left, Right }

    internal VirtualDesktopStrip()
    {
        CornerRadius = new(15); SnapsToDevicePixels = true;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, "Virtual desktops");
        SetResourceReference(TextBlock.FontSizeProperty, SystemFonts.MessageFontSizeKey);
        scroll = new ScrollViewer { Content = Cards, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.HorizontalOnly };
        scroll.ScrollChanged += (_, _) => PreviewViewportChanged?.Invoke();
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (tiles.Length == 0 || !double.IsFinite(tiles[0].Width) || scroll.ScrollableWidth <= 0 || e.Delta == 0) return;
            scroll.ScrollToHorizontalOffset(Pan(scroll.HorizontalOffset, scroll.ScrollableWidth, tiles[0].Width + 4,
                e.Delta / (double)Mouse.MouseWheelDeltaForOneLine));
            e.Handled = true;
        };
        Loaded += (_, _) => { SystemParameters.StaticPropertyChanged += OnSystemChanged; ApplyPalette(SystemParameters.HighContrast); };
        Unloaded += (_, _) => { SystemParameters.StaticPropertyChanged -= OnSystemChanged; CancelEdit(); };
        ApplyPalette(SystemParameters.HighContrast);
    }

    private void OnSystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) { ApplyPalette(SystemParameters.HighContrast); PreviewViewportChanged?.Invoke(); }
        if (SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation)
            foreach (var tile in tiles) tile.Face.StopCue();
    }

    internal void ApplyPalette(bool contrast)
    {
        if (scroll.Resources.Contains("SettingsScrollBarStyle")) SettingsControlStyles.ApplyScrollBar(scroll.Resources, contrast);
        Background = contrast ? SystemColors.WindowBrush : SharedBrushes.Graphite;
        foreach (var tile in tiles) tile.SetPalette(contrast);
        if (add != null) { add.HighContrast = contrast; add.InvalidateVisual(); }
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new RailPeer(this);
    private sealed class RailPeer(VirtualDesktopStrip owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => "Group";
    }
    internal virtual int Choose(byte[] permissions, int current, bool allowCreate, int index, Gesture gesture)
    {
        bool Can(int i) => i == permissions.Length ? allowCreate :
            (uint)i < (uint)permissions.Length && i != current && permissions[i] != 0;
        if (gesture == Gesture.Invoke) return Can(index) ? index : -1;
        int step = gesture == Gesture.Left ? -1 : 1;
        for (int i = gesture == Gesture.First ? 0 : index + step; i >= 0 && i <= permissions.Length; i += step)
            if (Can(i)) return i;
        return -1;
    }
    internal virtual double Pan(double offset, double limit, double width, double steps) => Math.Clamp(offset - width * steps, 0, limit);
    private int Resolve(int i, Gesture gesture) => displayed == null || !IsEnabled ? -1 : Choose(allowed, active, create != null, i, gesture);
    private Button? Target(int index) => index < 0 ? null : index == tiles.Length ? add : tiles[index].Face;
    internal Button? FirstAction => IsVisible ? Target(Resolve(-1, Gesture.First)) ?? tiles.FirstOrDefault(t => t.NameButton.IsEnabled)?.NameButton : null;
    internal void FocusAdjacent(bool left)
    {
        int index = add?.IsKeyboardFocused == true ? tiles.Length : Array.FindIndex(tiles, t => t.IsKeyboardFocusWithin);
        if (index >= 0) Target(Resolve(index, left ? Gesture.Left : Gesture.Right))?.Focus();
    }

    private bool VisiblePart(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        if (element == add) return true;
        if (scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter { IsVisible: true } viewport ||
            !viewport.IsAncestorOf(element)) return false;
        var area = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        return Rect.Intersect(area, new Rect(viewport.RenderSize)) is { IsEmpty: false, Width: > 0, Height: > 0 };
    }

    internal void Render(DesktopSnapshot? snapshot, bool pending, Func<DesktopSnapshot, Guid, Task>? switchDesktop = null,
        bool canMove = false, Func<DesktopSnapshot, Guid, bool>? canSwitchTo = null, Func<DesktopSnapshot, Task>? createDesktop = null,
        Guid? pendingTarget = null, bool motion = false, bool continued = false, IReadOnlyDictionary<Guid, DesktopLabel>? labels = null,
        DesktopRailButton.Palette? palette = null)
    {
        byte[] permissions = snapshot?.Ordered.Select(id => (byte)(switchDesktop != null && (canSwitchTo?.Invoke(snapshot, id) ?? true) ? 1 : 0)).ToArray() ?? [];
        bool rebuild = !ReferenceEquals(snapshot, displayed) || (create == null) != (createDesktop == null) ||
            this.canMove != canMove || !allowed.AsSpan().SequenceEqual(permissions);
        bool arrived = snapshot != null && snapshot.Active != displayed?.Active && (displayed != null || continued);
        if ((pending || rebuild) && IsKeyboardFocusWithin && Editing == null && displayed != null)
        {
            int i = Array.FindIndex(tiles, t => t.IsKeyboardFocusWithin);
            if (i >= 0) pendingFocus = (displayed.Ordered[i], tiles[i].NameButton.IsKeyboardFocused);
            else if (add?.IsKeyboardFocused == true) pendingFocus = (Guid.Empty, false);
        }
        if (snapshot == null) pendingFocus = null;
        change = switchDesktop; create = createDesktop; catalog = labels; this.canMove = canMove;
        IsEnabled = !pending;
        if (rebuild)
        {
            CancelEdit();
            PreviewViewportChanged?.Invoke();
            displayed = snapshot; allowed = permissions;
            Cards.Children.Clear(); rail.Children.Clear(); tiles = []; add = null;
            if (snapshot != null)
            {
                active = Array.IndexOf(snapshot.Ordered, snapshot.Active);
                tiles = new DesktopTile[permissions.Length];
                for (int i = 0; i < tiles.Length; i++)
                {
                    int index = i; Guid id = snapshot.Ordered[i];
                    var face = new DesktopRailButton("", false, i == active, Choose(allowed, active, create != null, i, Gesture.Invoke) >= 0);
                    face.PointerInvoke = PointerInvoke;
                    var tile = tiles[i] = new(face) { Tag = canMove && i != active ? id : null };
                    face.Available = () => ReferenceEquals(snapshot, displayed) && index < tiles.Length &&
                        ReferenceEquals(tiles[index], tile) && VisiblePart(face);
                    tile.NameButton.Available = () => ReferenceEquals(snapshot, displayed) && index < tiles.Length &&
                        ReferenceEquals(tiles[index], tile) && VisiblePart(tile.NameButton);
                    Cards.Children.Add(tile);
                    if (i == active) face.ApertureChanged += () => PreviewViewportChanged?.Invoke();
                    face.Click += async (_, _) =>
                    {
                        if (ReferenceEquals(snapshot, displayed) && VisiblePart(face) && Resolve(index, Gesture.Invoke) == index &&
                            ReferenceEquals(tiles[index], tile) && change != null) await change(snapshot, id);
                    };
                    tile.NameButton.Click += (_, _) => { if (index < tiles.Length && ReferenceEquals(tile, tiles[index])) StartEdit(snapshot, id, index); };
                    tile.PreviewKeyDown += (_, e) =>
                    {
                        if (e.Key == Key.F2 && !e.IsRepeat && Editing == null)
                        { e.Handled = true; StartEdit(snapshot, id, index); }
                    };
                }
                if (create != null)
                {
                    var button = add = new("New desktop", true, false, true) { Margin = new(4, 0, 0, 0), PointerInvoke = PointerInvoke };
                    button.Available = () => ReferenceEquals(snapshot, displayed) && ReferenceEquals(button, add) && VisiblePart(button);
                    button.Click += async (_, _) =>
                    {
                        if (ReferenceEquals(snapshot, displayed) && VisiblePart(button) && ReferenceEquals(button, add) &&
                            Resolve(tiles.Length, Gesture.Invoke) == tiles.Length && CancelOtherEdit?.Invoke() != true && create != null)
                            await create(snapshot);
                    };
                    DockPanel.SetDock(button, Dock.Right); KeyboardNavigation.SetTabIndex(button, 1);
                    rail.Children.Add(button);
                }
                rail.Children.Add(scroll); Child = rail;
            }
            else Child = null;
            Visibility = Child == null ? Visibility.Collapsed : Visibility.Visible;
        }
        bool animate = motion && !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation;
        for (int i = 0; i < tiles.Length; i++)
        {
            Guid id = snapshot!.Ordered[i];
            var label = labels?.GetValueOrDefault(id);
            var tile = tiles[i];
            tile.Face.Scene = label?.Scene ?? -1; tile.Face.Colors = palette ?? DesktopRailButton.Green;
            tile.SetName(label?.Name(i) ?? $"Desktop {i + 1}");
            tile.NameButton.IsEnabled = label != null && !pending;
            tile.SetPalette(SystemParameters.HighContrast); tile.Face.SetWaiting(pending && pendingTarget == id, animate);
        }
        add?.SetWaiting(pending && pendingTarget == Guid.Empty, animate);
        if (arrived && animate && tiles.Length != 0) tiles[active].Face.RevealCue();
        if (!pending && pendingFocus is { } restore)
        {
            pendingFocus = null;
            if (!arrived && snapshot != null && Window.GetWindow(this)?.IsActive == true &&
                (IsKeyboardFocusWithin || Keyboard.FocusedElement == null))
            {
                int i = Array.IndexOf(snapshot.Ordered, restore.Id);
                var previous = restore.Id == Guid.Empty ? add : i < 0 ? null : restore.Name ? tiles[i].NameButton : tiles[i].Face;
                if (previous?.IsEnabled == true) previous.Focus();
            }
        }
        if (rebuild && tiles.Length != 0 && !IsKeyboardFocusWithin)
        {
            var selected = tiles[active];
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && !IsKeyboardFocusWithin && ReferenceEquals(snapshot, displayed) && selected.IsVisible) selected.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private void StartEdit(DesktopSnapshot snapshot, Guid id, int index)
    {
        if (!ReferenceEquals(snapshot, displayed) || !IsVisible || !IsEnabled || !VisiblePart(tiles[index].NameButton) || Editing?.Id == id ||
            catalog?.GetValueOrDefault(id) is not { } entry || BeginEdit?.Invoke() != true) return;
        var tile = tiles[index];
        var input = tile.Edit(entry.Name(index));
        var draft = Editing = new(snapshot, id, entry, tile, input);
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
        var draft = Editing; Editing = null; composing = false; imeStroke = Key.None;
        draft?.Lifetime.Cancel(); draft?.Lifetime.Dispose();
        draft?.Tile.EndEdit(focus);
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

    internal void AnnouncePending(Guid? target)
    {
        if (displayed == null || !IsVisible || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        int index = target is { } id ? Array.IndexOf(displayed.Ordered, id) : tiles.Length;
        if (Target(index) is DesktopRailButton { IsWaiting: true } button)
            UIElementAutomationPeer.CreatePeerForElement(button)?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.MostRecent, AutomationProperties.GetItemStatus(button), "DesktopActionPending");
    }
    internal bool RouteEditKey(KeyEventArgs e, bool down)
    {
        if (Editing is not { } draft) return false;
        if (!draft.Input.IsKeyboardFocusWithin && e.Key != Key.Escape) return false;
        var physical = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key == Key.System ? e.SystemKey : e.Key;
        if (imeStroke != Key.None && physical == imeStroke)
        {
            if (!down) imeStroke = Key.None;
            if (e.Key != Key.ImeProcessed && !composing) e.Handled = true;
            return true;
        }
        if (e.Key == Key.ImeProcessed || composing)
        {
            if (down && physical is Key.Return or Key.Escape) imeStroke = physical;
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
        bool allowCreate, double searchBottom, double rightInset) => DesktopRailPlacement.Fit(width, height, aspect, font,
            SystemParameters.HorizontalScrollBarHeight, count, allowCreate, searchBottom, rightInset, MinimumCaption(font, count));

    internal void Position(DesktopRailPlacement p)
    {
        if (displayed == null) return;
        Width = p.Width; Height = p.Height; Padding = new(p.Padding);
        if (p.Height > p.CardHeight + 2 * p.Padding + .5 && !scroll.Resources.Contains("SettingsScrollBarStyle"))
            SettingsControlStyles.ApplyScrollBar(scroll.Resources, SystemParameters.HighContrast);
        Canvas.SetLeft(this, p.Left); Canvas.SetTop(this, p.Top);
        foreach (var tile in tiles) tile.Place(p, FontScale);
        add?.Place(44, 44);
    }
    internal void SetVerifiedPreview(bool verified)
    {
        if ((uint)active < (uint)tiles.Length) tiles[active].Face.SetVerified(verified);
    }
    internal bool CanApplyWallpapers(DesktopSnapshot snapshot) => IsVisible && ReferenceEquals(displayed, snapshot);
    internal void SetAssignedWallpapers(IReadOnlyDictionary<Guid, BitmapSource>? images)
    {
        if (displayed == null) return;
        for (int i = 0; i < tiles.Length; i++) tiles[i].Face.SetWallpaper(images?.GetValueOrDefault(displayed.Ordered[i]));
        BackdropChanged?.Invoke();
    }
    internal Rect VisiblePreviewBounds()
    {
        if (!IsVisible || displayed == null || SystemParameters.HighContrast || (uint)active >= (uint)tiles.Length ||
            tiles[active].Face is not { IsVisible: true } card || card.Aperture.IsEmpty ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter { IsVisible: true } clip ||
            PresentationSource.FromVisual(card) == null || PresentationSource.FromVisual(clip) == null) return Rect.Empty;
        var bounds = new Rect(card.PointToScreen(card.Aperture.TopLeft), card.PointToScreen(card.Aperture.BottomRight));
        var viewport = new Rect(clip.PointToScreen(new()), clip.PointToScreen(new(clip.ActualWidth, clip.ActualHeight)));
        return viewport.Contains(bounds) ? bounds : Rect.Empty;
    }
}
