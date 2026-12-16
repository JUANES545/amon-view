using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WindowScatter;

// On the host, not the transparent controls window: DWM must occlude these pixels.
public sealed class DesktopIconLayer : Canvas
{
    private readonly Dictionary<string, Border> tiles = new();
    private static readonly Brush Hover = Tint(40);
    private static readonly Brush Selection = Tint(82);

    private static Brush Tint(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 210, 232, 255));
        brush.Freeze();
        return brush;
    }

    internal void Render(DesktopIconMap? map, MonitorHelper.MonitorBounds monitor, double scale)
    {
        Children.Clear();
        tiles.Clear();
        if (map == null) return;
        var cell = map.Source.Spacing;
        foreach (var icon in map.Items)
        {
            var p = icon.Position;
            if (p.X < monitor.Left || p.X >= monitor.Right || p.Y < monitor.Top || p.Y >= monitor.Bottom) continue;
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
        var hit = VisualTreeHelper.HitTest(this, point)?.VisualHit;
        return hit is FrameworkElement { Parent: StackPanel { Parent: Border { Tag: DesktopIconItem icon, IsVisible: true } } }
            ? icon : null;
    }

    internal void Highlight(string? hovered, string? selected)
    {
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
