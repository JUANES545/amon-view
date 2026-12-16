using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowScatter;

internal class RailActionButton : Button
{
    internal Func<bool>? Available { get; set; }
    internal Action<Point>? PointerInvoke { get; set; }
    private Point? releasePoint;
    private int revision;
    internal void RevokeInvoke() => revision++;
    internal RailActionButton()
    {
        IsVisibleChanged += (_, _) => revision++;
        IsEnabledChanged += (_, _) => revision++;
        Unloaded += (_, _) => revision++;
    }
    private bool CanInvoke => IsEnabled && IsVisible && (Available?.Invoke() ?? true);
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        // A captured button can contain the pointer in its own coordinates outside the scroller's clip.
        if (IsMouseCaptured && PresentationSource.FromVisual(this)?.RootVisual is UIElement root &&
            (root.InputHitTest(e.GetPosition(root)) is not Visual hit || hit != this && !IsAncestorOf(hit)))
            ReleaseMouseCapture();
        releasePoint = PointerInvoke != null && IsVisible && PresentationSource.FromVisual(this) != null
            ? PointToScreen(e.GetPosition(this)) : null;
        try { base.OnMouseLeftButtonUp(e); }
        finally { releasePoint = null; }
    }
    protected override void OnClick()
    {
        if (releasePoint is { } point) PointerInvoke?.Invoke(point);
        base.OnClick();
    }
    protected override AutomationPeer OnCreateAutomationPeer() => new ActionPeer(this);
    private sealed class ActionPeer(RailActionButton owner) : ButtonAutomationPeer(owner), IInvokeProvider
    {
        protected override bool IsEnabledCore() => owner.CanInvoke;
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);
        public void Invoke() => owner.Dispatcher.Invoke(() =>
        {
            if (!owner.CanInvoke) throw new ElementNotEnabledException();
            int ticket = owner.revision;
            owner.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                if (ticket == owner.revision && owner.CanInvoke) owner.OnClick();
            }));
        });
    }
}

internal sealed class DesktopRailButton : RailActionButton
{
    private static readonly Lazy<Brush[]> Landscapes = new(() =>
    {
        var resources = new ResourceDictionary { Source = new Uri(
            $"/{typeof(DesktopRailButton).Assembly.GetName().Name};component/Presentation/Wpf/Overview/DesktopLandscapes.xaml", UriKind.Relative) };
        return new[] { "alpine", "fjord", "dune", "glacier", "estuary", "moor" }.Select(key =>
        {
            var brush = (DrawingBrush)resources[key];
            brush.Freeze();
            return (Brush)brush;
        }).ToArray();
    });
    internal sealed record Palette(Brush Accent, Brush Edge, Brush Ink, Brush Lit);
    internal static readonly Palette Green = new(ColorBrush("#A2E8B6"), ColorBrush("#102018"), ColorBrush("#B6CEBD"), ColorBrush("#C8FFDA")),
        Blue = new(ColorBrush("#9ED7FF"), ColorBrush("#111E29"), ColorBrush("#B3CEDD"), ColorBrush("#D2EDFF")),
        Amber = new(ColorBrush("#F2CA88"), ColorBrush("#241A10"), ColorBrush("#D7C6A9"), ColorBrush("#FFEBC8"));
    internal static readonly Brush Hover = ColorBrush("#DCE7DF");
    internal static Palette Theme(string selection, Color systemAccent) => selection.ToUpperInvariant() switch
    {
        "MINT" => Green, "BLUE" => Blue,
        _ when systemAccent.R > systemAccent.B + 28 && systemAccent.R >= systemAccent.G => Amber,
        _ when systemAccent.B > systemAccent.R + 20 && systemAccent.B >= systemAccent.G => Blue,
        _ => Green
    };
    internal bool IsCurrent { get; }
    internal bool IsAdd { get; }
    internal bool Actionable { get; }
    internal bool IsWaiting { get; private set; }
    internal bool Verified { get; private set; }
    internal bool? PreviewEnabled { get; set; }
    private bool verifiedEmpty;
    private Drawing? layout;
    internal void SetLayout(Drawing? drawing, bool empty, bool live = false)
    {
        if (IsAdd || layout == drawing && verifiedEmpty == empty && Verified == (live || empty || drawing != null)) return;
        layout = drawing;
        SetVerified(live || drawing != null || empty, empty);
        DescribeSource();
        InvalidateVisual();
    }
    internal int Scene { get; set; } = -1;
    internal Palette Colors { get; set; } = Green;
    internal bool HighContrast { get; set; } = SystemParameters.HighContrast;
    internal Brush Accent => Colors.Accent;
    internal Rect Aperture { get; private set; } = Rect.Empty;
    internal event Action? ApertureChanged;
    private ImageBrush? wallpaper;
    internal Brush Backdrop => wallpaper ?? (Scene < 0 ? SharedBrushes.Surface : Landscapes.Value[Scene]);

    internal DesktopRailButton(string label, bool add, bool current, bool actionable)
    {
        IsAdd = add; IsCurrent = current; Actionable = actionable;
        Focusable = IsTabStop = actionable;
        IsEnabled = actionable;
        OverridesDefaultStyle = true;
        FocusVisualStyle = null;
        if (actionable) AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        SetLabel(label);
    }

    internal void SetLabel(string label) => AutomationProperties.SetName(this, IsCurrent ? $"{label}, current desktop" : label);

    internal void SetWaiting(bool waiting)
    {
        if (waiting == IsWaiting) return;
        IsWaiting = waiting;
        AutomationProperties.SetItemStatus(this, waiting ? IsAdd ? "Creating desktop" : "Switching desktop" : "");
    }

    internal void Place(double width, double height)
    {
        if (Width == width && Height == height) return;
        Width = width; Height = height;
        UpdateAperture(Rect.Empty);
    }
    private void UpdateAperture(Rect area)
    {
        if (area == Aperture) return;
        Aperture = area;
        ApertureChanged?.Invoke();
    }
    internal void SetVerified(bool value, bool empty)
    {
        if (Verified == value && verifiedEmpty == empty) return;
        Verified = value;
        verifiedEmpty = empty;
        DescribeSource();
        InvalidateVisual();
    }
    internal void SetWallpaper(BitmapSource? image)
    {
        if (ReferenceEquals(wallpaper?.ImageSource, image)) return;
        wallpaper = image is null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        wallpaper?.Freeze();
        DescribeSource();
        InvalidateVisual();
    }
    internal void DescribeSource()
    {
        string source = HighContrast ? "Preview unavailable" : PreviewEnabled == false ?
            IsCurrent ? "Show current desktop previews in Settings > Experimental" :
            "Show windows from other desktops in Settings > Experimental" :
            layout != null ? "Window layout and app icons" :
            Verified ? verifiedEmpty ? "Verified empty desktop" : "Live preview" :
            PreviewEnabled == true ? "Window previews unavailable" :
            wallpaper != null ? "Assigned wallpaper" : "Preview unavailable";
        if (AutomationProperties.GetHelpText(this) != source) AutomationProperties.SetHelpText(this, source);
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateAperture(Rect.Empty);
        InvalidateVisual();
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsPressedProperty || e.Property == IsKeyboardFocusedProperty)
            InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc) => DrawFace(dc, IsMouseOver, IsPressed, IsKeyboardFocused);

    internal void DrawFace(DrawingContext dc, bool hover, bool down, bool focus)
    {
        if (ActualWidth < 4 || ActualHeight < 4) return;
        var bounds = new Rect(RenderSize);
        bool hc = HighContrast;
        var ink = hc ? SystemColors.WindowTextBrush : SharedBrushes.Text;
        if (IsAdd)
        {
            dc.DrawRoundedRectangle(hc ? SystemColors.WindowBrush : down ? SharedBrushes.Raised : SharedBrushes.Surface,
                null, bounds, 10, 10);
            var p = Line(ink, 1.8);
            double x = ActualWidth / 2, y = ActualHeight / 2;
            dc.DrawLine(p, new(x - 7, y), new(x + 7, y)); dc.DrawLine(p, new(x, y - 7), new(x, y + 7));
            if (hover || focus || hc) Outline(dc, bounds, ink, 1.5, focus);
            return;
        }
        var aperture = hc ? Rect.Empty : Rect.Inflate(bounds, -2, -2);
        UpdateAperture(aperture);
        dc.DrawRoundedRectangle(hc ? SystemColors.WindowBrush : Backdrop,
            hc ? Line(SystemColors.GrayTextBrush, 1) : null, bounds, 7, 7);
        if (!hc && layout != null) dc.DrawDrawing(layout);
        if (hc || !Verified && (wallpaper is null || PreviewEnabled.HasValue))
        {
            double scale = Math.Min(1, Math.Min(ActualWidth * .55 / 24, ActualHeight * .55 / 20));
            dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
            dc.PushTransform(new ScaleTransform(scale, scale));
            bool lit = hover || focus || (Parent is Panel host && (host.IsMouseOver || host.IsKeyboardFocusWithin));
            foreach (var pen in new[] { Line(hc ? SystemColors.WindowBrush : Colors.Edge, 3.3),
                Line(hc ? ink : lit ? Colors.Lit : Colors.Ink, 1.5) })
            {
                dc.DrawRoundedRectangle(null, pen, new(-9, -6.5, 18, 11), 2, 2);
                dc.DrawLine(pen, new(-4, 7.5), new(4, 7.5));
            }
            dc.Pop(); dc.Pop();
        }
        if (focus) Outline(dc, bounds, ink, 1.5, true);
    }
    internal static Pen Line(Brush ink, double width) => new(ink, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    internal static void Outline(DrawingContext dc, Rect bounds, Brush ink, double width, bool dashed)
    {
        var pen = Line(ink, width);
        if (dashed) pen.DashStyle = DashStyles.Dash;
        dc.DrawRoundedRectangle(null, pen, Rect.Inflate(bounds, -width / 2, -width / 2), 8, 8);
    }
    private static Brush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)); brush.Freeze(); return brush;
    }
    protected override AutomationPeer OnCreateAutomationPeer() => Actionable ? base.OnCreateAutomationPeer() : new ReadOnlyPeer(this);
    private sealed class ReadOnlyPeer(DesktopRailButton owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetClassNameCore() => "Text";
    }
}

internal sealed class DesktopCloseButton : RailActionButton
{
    internal DesktopCloseButton()
    {
        Width = Height = 28;
        Margin = new(3, 3, 0, 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Cursor = Cursors.Hand;
        OverridesDefaultStyle = true;
        FocusVisualStyle = null;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty || e.Property == IsPressedProperty || e.Property == IsKeyboardFocusedProperty ||
            e.Property == IsEnabledProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Parent is not DesktopTile tile) return;
        var accent = tile.Face.HighContrast ? SystemColors.HighlightBrush : tile.Face.Accent;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
#if RUST_HYBRID_UI
        RustOverviewPaint.Draw(dc, this, OverviewFace.Close, RustOverviewPaint.ButtonState(this), accent: accent);
#else
        var ink = tile.Face.HighContrast ? SystemColors.WindowTextBrush : SharedBrushes.Graphite;
        var paper = tile.Face.HighContrast ? SystemColors.WindowBrush : SharedBrushes.Text;
        var pen = DesktopRailButton.Line(ink, 1.75);
        dc.DrawEllipse(paper, DesktopRailButton.Line(IsMouseOver ? accent : ink, IsMouseOver ? 2.5 : 1.5), new(14, 14), 12, 12);
        dc.DrawLine(pen, new(9, 9), new(19, 19));
        dc.DrawLine(pen, new(9, 19), new(19, 9));
        if (IsKeyboardFocused) dc.DrawEllipse(null, new Pen(ink, 1) { DashStyle = DashStyles.Dash }, new(14, 14), 10, 10);
#endif
    }
}

internal sealed class DesktopTile : Grid
{
    internal bool IsDropTarget { get; private set; }
    internal void SetDropTarget(bool value)
    {
        if (value == IsDropTarget) return;
        IsDropTarget = value;
        AutomationProperties.SetItemStatus(Face, value ? "Release to move here" : "");
        InvalidateVisual();
    }
    internal DesktopRailButton Face { get; }
    internal RailActionButton NameButton { get; }
    internal DesktopCloseButton? CloseButton { get; }
    internal Rect? CloseBounds() => CloseButton is { IsVisible: true } close && PresentationSource.FromVisual(close) != null
        ? new Rect(close.PointToScreen(new()), close.PointToScreen(new(close.ActualWidth, close.ActualHeight))) : null;
    private readonly TextBlock caption;
    internal TextBox? Editor { get; private set; }
    internal DesktopTile(DesktopRailButton face, bool canClose = false)
    {
        Face = face;
        Background = Brushes.Transparent;
        Margin = new(2, 0, 2, 0);
        RowDefinitions.Add(new()); RowDefinitions.Add(new());
        Children.Add(face);
        caption = new() { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = SystemFonts.MessageFontFamily, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = face.IsCurrent ? FontWeights.SemiBold : FontWeights.Normal };
        NameButton = new RailActionButton { Content = caption, Padding = new(3, 0, 3, 0), Margin = new(5, 0, 5, 5),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = Cursors.IBeam, Background = Brushes.Transparent, BorderThickness = new(0), FocusVisualStyle = null,
            Template = NameTemplate.Value };
        SetRow(NameButton, 1); Children.Add(NameButton);
        if (canClose)
        {
            CloseButton = new();
            Children.Add(CloseButton);
            Refresh();
        }
        MouseEnter += (_, _) => Refresh(); MouseLeave += (_, _) => Refresh();
        IsKeyboardFocusWithinChanged += (_, _) => Refresh();
    }
    private static readonly Lazy<ControlTemplate> NameTemplate = new(() =>
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Grid Background="Transparent"><Border Padding="{TemplateBinding Padding}"><ContentPresenter VerticalAlignment="Center"/></Border>
            <Rectangle x:Name="FocusRing" RadiusX="3" RadiusY="3" Margin="1" Stroke="{TemplateBinding Foreground}"
                       StrokeThickness="1.5" StrokeDashArray="2 2" Visibility="Hidden" IsHitTestVisible="False"/>
          </Grid>
          <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True">
            <Setter TargetName="FocusRing" Property="Visibility" Value="Visible"/>
          </Trigger></ControlTemplate.Triggers>
        </ControlTemplate>
        """));
    internal void Refresh()
    {
        Face.InvalidateVisual(); InvalidateVisual();
        if (CloseButton is not { } close) return;
        bool show = Face.IsCurrent || IsMouseOver || IsKeyboardFocusWithin;
        if (!show && close.IsHitTestVisible) close.RevokeInvoke();
        close.IsHitTestVisible = show;
        close.Opacity = show ? 1 : 0;
        close.InvalidateVisual();
    }
    internal bool IsInertPicture(Point point) => !Face.Actionable && point.Y >= 0 && point.Y < RowDefinitions[0].ActualHeight;
    internal void SetName(string name)
    {
        caption.Text = name;
        Face.SetLabel(name);
        AutomationProperties.SetName(NameButton, $"Rename {name}");
        if (CloseButton != null) AutomationProperties.SetName(CloseButton, $"Close desktop: {name}");
    }
    internal void Place(DesktopRailPlacement p, double font)
    {
        Width = p.CardWidth; Height = p.CardHeight;
        RowDefinitions[0].Height = new(p.ImageHeight + 7);
        RowDefinitions[1].Height = new(p.CaptionHeight + 5);
        Face.Margin = new(0, 5, 0, 2);
        Face.Place(p.ImageWidth, p.ImageHeight);
        caption.FontSize = font;
        if (Editor != null) Editor.FontSize = font;
    }
    internal TextBox Edit(string name)
    {
        var editor = Editor = new TextBox { Text = name, TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = NameButton.Margin, FontSize = caption.FontSize,
            Foreground = caption.Foreground, Background = Face.HighContrast ? SystemColors.WindowBrush : SharedBrushes.Surface,
            BorderBrush = Face.HighContrast ? SystemColors.HighlightBrush : Face.Accent, BorderThickness = new(1),
            IsUndoEnabled = true, AcceptsReturn = false, AcceptsTab = false };
        AutomationProperties.SetName(editor, $"Local name for {name}");
        SetRow(editor, 1); NameButton.Visibility = Visibility.Collapsed; Children.Add(editor);
        editor.Focus(); editor.SelectAll(); return editor;
    }
    internal void EndEdit(bool focus)
    {
        if (Editor is null) return;
        Children.Remove(Editor); Editor = null; NameButton.Visibility = Visibility.Visible;
        if (focus && IsVisible) NameButton.Focus();
    }
    internal void SetPalette(bool contrast)
    {
        Face.HighContrast = contrast;
        Face.DescribeSource();
        caption.Foreground = contrast ? SystemColors.WindowTextBrush : SharedBrushes.Text;
        NameButton.Foreground = caption.Foreground;
        if (Editor != null)
        {
            Editor.Foreground = caption.Foreground;
            Editor.Background = contrast ? SystemColors.WindowBrush : SharedBrushes.Surface;
            SetValidation(AutomationProperties.GetHelpText(Editor));
        }
        Refresh();
    }
    internal void SetValidation(string? error)
    {
        if (Editor == null) return;
        bool invalid = !string.IsNullOrEmpty(error);
        Editor.BorderThickness = new(invalid ? 2 : 1);
        Editor.BorderBrush = Face.HighContrast ? invalid ? SystemColors.WindowTextBrush : SystemColors.HighlightBrush :
            invalid ? Brushes.LightSalmon : Face.Accent;
        AutomationProperties.SetHelpText(Editor, error ?? "");
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 4 || ActualHeight < 4) return;
        bool hc = Face.HighContrast;
        if (IsDropTarget)
        {
            var ink = hc ? SystemColors.HighlightBrush : Face.Colors.Lit;
            DesktopRailButton.Outline(dc, new Rect(RenderSize), ink, 4, true);
            dc.DrawRoundedRectangle(ink, null, new Rect(ActualWidth * .30, ActualHeight - 5, ActualWidth * .40, 5), 2, 2);
        }
        else if (Face.IsCurrent || IsMouseOver)
            DesktopRailButton.Outline(dc, new Rect(RenderSize), Face.IsCurrent ? hc ? SystemColors.HighlightBrush : Face.Accent :
                hc ? SystemColors.WindowTextBrush : DesktopRailButton.Hover, Face.IsCurrent ? 3 : 1.5, false);
    }
}
