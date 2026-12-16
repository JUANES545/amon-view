#if RUST_HYBRID_UI
namespace WindowScatter;

internal sealed class RustSpacesStrip : VirtualDesktopStrip
{
    internal override int Choose(byte[] permissions, int current, bool create, int index, Gesture gesture) =>
        RustSpaces.Action(permissions, current, HasPrepend ? 2 : create ? 1 : 0, index, gesture);
    internal override double Pan(double offset, double limit, double width, double steps) =>
        RustOverviewModel.Pan(offset, limit, width, steps);
    internal override DesktopRailPlacement Layout(double width, double height, double aspect, double font, int count,
        bool create, double searchBottom, double rightInset, bool prepend = false) =>
        RustSpaces.Place(width, height, aspect, font, count, prepend ? 2 : create ? 1 : 0, searchBottom, rightInset, MinimumCaption(font, count));
}
#endif
