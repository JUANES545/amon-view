using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WindowScatter;

// DWM paints above its host. Only feedback belongs over a native desktop; a
// wallpaper-only source also needs the glyphs. Neither can cover window previews.
public sealed class DesktopIconLayer : Canvas
{
    private readonly Dictionary<string, Border> tiles = new();
    private readonly List<(DesktopIconItem Item, Rect Bounds, Rect Image, Rect Label)> native = [];
    private Rect[] occluded = [];
    private Size clippedSize;
    private string? hover, selection;
    internal DesktopIconSurface Surface { get; private set; }
    private static readonly Brush Hover = Tint(40);
    private static readonly Brush Selection = Tint(82);

    private static Brush Tint(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 210, 232, 255));
        brush.Freeze();
        return brush;
    }

    internal void Render(DesktopIconMap? map, MonitorHelper.MonitorBounds monitor, double scale,
        DesktopIconSurface surface = DesktopIconSurface.Draw)
    {
        Children.Clear();
        tiles.Clear();
        native.Clear();
        hover = selection = null;
        Surface = map == null ? DesktopIconSurface.Unavailable : surface;
        InvalidateVisual();
        if (map == null || surface == DesktopIconSurface.Unavailable) return;
        var cell = map.Source.Spacing;
        foreach (var icon in map.Items)
        {
            var p = icon.Position;
            if (p.X < monitor.Left || p.X >= monitor.Right || p.Y < monitor.Top || p.Y >= monitor.Bottom) continue;
            if (surface == DesktopIconSurface.Native)
            {
                if (icon.NativeBounds.IsEmpty) continue;
                Rect bounds = icon.NativeBounds;
                bounds.Offset(-monitor.Left, -monitor.Top);
                bounds.Scale(1 / scale, 1 / scale);
                double side = map.Source.Size / scale;
                var image = new Rect((p.X - monitor.Left) / scale, (p.Y - monitor.Top) / scale, side, side);
                var label = new Rect(bounds.X, image.Bottom, bounds.Width, Math.Max(0, bounds.Bottom - image.Bottom));
                image.Intersect(bounds);
                if (!image.IsEmpty) native.Add((icon, bounds, image, label));
                continue;
            }
            double width = cell.X / scale, height = cell.Y / scale;
            double size = Math.Min(map.Source.Size / scale, Math.Min(width - 2, height - 16));
            if (size < 8) continue;
            var name = new TextBlock
            {
                Text = icon.Name, MaxWidth = width - 2, MaxHeight = height - size - 2, Background = Brushes.Transparent,
                FontSize = Math.Min(12, (height - size - 2) * .75), TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White,
                Effect = SystemParameters.HighContrast ? null : new DropShadowEffect { BlurRadius = 3, ShadowDepth = 1 }
            };
            var tile = new Border
            {
                Width = width, Height = height, CornerRadius = new(4), BorderThickness = new(1),
                Tag = icon, ClipToBounds = true,
                Child = new StackPanel
                {
                    Children = { new Image { Source = icon.Image, Width = size, Height = size }, name }
                }
            };
            SetLeft(tile, (p.X - monitor.Left) / scale);
            SetTop(tile, (p.Y - monitor.Top) / scale);
            Children.Add(tile);
            tiles.Add(icon.Id, tile);
        }
    }

    internal DesktopIconItem? Hit(Point point)
    {
        if (!IsVisible || Surface == DesktopIconSurface.Unavailable || Clip?.FillContains(point) == false) return null;
        if (Surface == DesktopIconSurface.Native)
        {
            foreach (var tile in native)
                if (tile.Image.Contains(point) || tile.Label.Contains(point)) return tile.Item;
            return null;
        }
        var hit = VisualTreeHelper.HitTest(this, point)?.VisualHit;
        return hit is FrameworkElement { Parent: StackPanel { Parent: Border { Tag: DesktopIconItem icon, IsVisible: true } } }
            ? icon : null;
    }

    internal void Exclude(Rect[] covered)
    {
        if (RenderSize == clippedSize && covered.AsSpan().SequenceEqual(occluded)) return;
        occluded = covered;
        clippedSize = RenderSize;
        if (covered.Length == 0) { Clip = null; return; }
        var holes = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var rect in covered) holes.Children.Add(new RectangleGeometry(rect));
        var clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), holes);
        clip.Freeze();
        Clip = clip;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        foreach (var tile in native)
        {
            bool selected = tile.Item.Id == selection;
            if (!selected && tile.Item.Id != hover) continue;
            dc.DrawRoundedRectangle(selected ? Selection : Hover, selected || SystemParameters.HighContrast
                ? new Pen(SystemColors.HighlightTextBrush, 1) : null, tile.Bounds, 4, 4);
        }
    }

    internal void Highlight(string? hovered, string? selected)
    {
        if (hover == hovered && selection == selected) return;
        hover = hovered;
        selection = selected;
        InvalidateVisual();
        foreach (var (id, tile) in tiles)
        {
            bool active = id == selected || id == hovered;
            tile.Background = !active ? null : SystemParameters.HighContrast ? SystemColors.HighlightBrush :
                id == selected ? Selection : Hover;
            tile.BorderBrush = id == selected ? SystemColors.HighlightTextBrush : null;
            if (SystemParameters.HighContrast && tile.Child is StackPanel stack && stack.Children[1] is TextBlock name)
                name.Foreground = active ? SystemColors.HighlightTextBrush : SystemColors.WindowTextBrush;
        }
    }
}
