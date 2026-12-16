using System.Runtime.InteropServices;

namespace WindowScatter;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct DesktopRailPlacement(double Left, double Top, double Width, double Height, double CardWidth,
    double ImageWidth, double ImageHeight, double CaptionHeight, double Padding, double BottomGap)
{
    internal double CardHeight => ImageHeight + CaptionHeight + 12;
    internal double Bottom => Top + Height + BottomGap;

    internal double ReserveBand(double contentHeight, bool countKnown, double scrollbar)
    {
        double bottom = countKnown ? Bottom : Math.Max(68, Top) + 2 * Padding + CardHeight + scrollbar + BottomGap;
        return bottom + 180 > contentHeight ? WindowLayoutCalculator.ToolbarHeight : Math.Max(WindowLayoutCalculator.ToolbarHeight, bottom);
    }

    internal static DesktopRailPlacement Fit(double width, double height, double aspect, double font, double scrollbar,
        int count, bool create, double searchBottom, double rightInset, double minimumCaption, bool prepend = false)
    {
        double well = Math.Min(Math.Clamp(height * .12, 42, 78), Math.Clamp(width * .18, 101, 186) / aspect);
        double image = well * aspect, card = Math.Max(Math.Max(84, minimumCaption), image) + 10, caption = Math.Max(26, Math.Ceiling(font * 1.65));
        double pad = Math.Clamp(12 / aspect, 4, 7), top = Math.Clamp(24 / aspect, 5, 16);
        double accessory = prepend ? 96 : create ? 48 : 0;
        double desired = 2 * pad + (card + 4) * count + accessory, w = Math.Min(desired, Math.Max(0, width - 24));
        double left = Math.Max(0, Math.Min((width - w + (prepend ? 0 : accessory)) / 2, width - 12 - w));
        if (width - rightInset - 68 >= w) left = Math.Clamp(left, 68, width - rightInset - w);
        else if (left < 68 || left + w > width - rightInset) top = Math.Max(top, 68);
        if (searchBottom > 0) top = Math.Max(top, searchBottom + 8);
        return new(left, top, w, 2 * pad + well + caption + 12 + (desired > w ? scrollbar : 0),
            card, image, well, caption, pad, Math.Clamp(39 / aspect, 7, 24));
    }
}
