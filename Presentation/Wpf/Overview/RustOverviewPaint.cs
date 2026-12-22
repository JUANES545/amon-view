#if RUST_HYBRID_UI
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WindowScatter;

internal enum OverviewFace : uint { Shelf, ShelfItem, Selection, Close, Search, SearchStatus }
[Flags]
internal enum PaintState : uint
{
    None = 0, Selected = 1, Hover = 2, Pressed = 4, Focus = 8, Outline = 16, Icon = 32, Contrast = 64,
    Disabled = 128, OpaqueShelf = 256
}

// Replay into the same retained drawing as the editor and hit targets. No child HWND or pixel-sized backing store.
internal static class RustOverviewPaint
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Op
    {
        public uint Kind, Ink;
        public double X, Y, W, H, Radius, Weight, Opacity;
    }

    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int amon_overview_paint(OverviewFace face, double width, double height,
        PaintState state, Op* output, nuint capacity);

    private static readonly Typeface Font = new("Segoe UI");
    private static SolidColorBrush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
    private static readonly Brush Emphasis = ColorBrush(0x46, 0x5B, 0x4C), Search = ColorBrush(0x29, 0x2A, 0x2E),
        SearchEdge = ColorBrush(0x79, 0x7B, 0x85), SearchFocus = ColorBrush(0xE4, 0xE6, 0xED), Badge = ColorBrush(0x3A, 0x3B, 0x41);
    private static readonly DashStyle FocusDashes = new([1d, 2d], 0);

    static RustOverviewPaint() => FocusDashes.Freeze();

    internal static bool IsButtonState(DependencyProperty property) =>
        property == UIElement.IsMouseOverProperty || property == Button.IsPressedProperty ||
        property == UIElement.IsKeyboardFocusedProperty || property == UIElement.IsEnabledProperty;

    internal static PaintState ButtonState(Button button)
    {
        var state = PaintState.None;
        if (button.IsMouseOver) state |= PaintState.Hover;
        if (button.IsPressed) state |= PaintState.Pressed;
        if (button.IsKeyboardFocused) state |= PaintState.Focus;
        if (!button.IsEnabled) state |= PaintState.Disabled;
        return state;
    }

    private static Brush Ink(uint ink, Brush? accent) => ink switch
    {
        0 => Brushes.Transparent, 1 => Brushes.White, 2 => SharedBrushes.Graphite, 3 => SharedBrushes.Dock,
        4 => SharedBrushes.Raised, 5 => SharedBrushes.Text, 6 => SharedBrushes.Secondary, 7 => Emphasis,
        8 => accent ?? throw new InvalidOperationException("The selected overview frame has no accent brush."),
        9 => SystemColors.WindowBrush, 10 => SystemColors.WindowTextBrush, 11 => SystemColors.HighlightBrush,
        12 => SystemColors.HighlightTextBrush, 13 => Search, 14 => SearchEdge, 15 => SearchFocus, 16 => Badge,
        _ => throw new InvalidOperationException($"Unknown Rust overview ink {ink}.")
    };

    internal static unsafe void Draw(DrawingContext dc, FrameworkElement owner, OverviewFace face,
        PaintState state = PaintState.None, string? label = null, ImageSource? icon = null, Brush? accent = null)
    {
        if (owner.RenderSize.Width <= 0 || owner.RenderSize.Height <= 0) return;
        const int capacity = 12;
        Op* ops = stackalloc Op[capacity];
        if (SystemParameters.HighContrast) state |= PaintState.Contrast;
        int count = amon_overview_paint(face, owner.RenderSize.Width, owner.RenderSize.Height, state, ops, capacity);
        if ((uint)count > capacity) throw new InvalidOperationException($"Invalid Rust overview paint result: {count}.");
        for (int i = 0; i < count; i++)
        {
            ref readonly var op = ref ops[i];
            Brush brush = Ink(op.Ink, accent);
            if (op.Opacity != 1) dc.PushOpacity(op.Opacity);
            switch (op.Kind)
            {
                case 0:
                    dc.DrawRoundedRectangle(brush, null, new(op.X, op.Y, op.W, op.H), op.Radius, op.Radius);
                    break;
                case 1:
                case 2:
                    var pen = new Pen(brush, op.Weight);
                    if (op.Kind == 2 && owner is not DesktopCloseButton) pen.DashStyle = FocusDashes;
                    dc.DrawRoundedRectangle(null, pen, new(op.X, op.Y, op.W, op.H), op.Radius, op.Radius);
                    break;
                case 3:
                    dc.DrawLine(new Pen(brush, op.Weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                        new(op.X, op.Y), new(op.W, op.H));
                    break;
                case 4:
                    var text = new FormattedText(label ?? throw new InvalidOperationException("Missing overview label."),
                        owner.Language.GetEquivalentCulture(), owner.FlowDirection, Font, op.Weight, brush,
                        VisualTreeHelper.GetDpi(owner).PixelsPerDip)
                    {
                        MaxTextWidth = op.W, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(text, new(op.X, op.Y + (op.H - text.Height) / 2));
                    break;
                case 5:
                    dc.DrawImage(icon ?? throw new InvalidOperationException("Missing minimized application icon."),
                        new(op.X, op.Y, op.W, op.H));
                    break;
                default: throw new InvalidOperationException($"Unknown Rust overview paint operation {op.Kind}.");
            }
            if (op.Opacity != 1) dc.Pop();
        }
    }
}
#endif
