#if RUST_HYBRID_UI
using System.Runtime.InteropServices;
using System.Windows;

namespace WindowScatter;

internal static class RustSpaces
{
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_spaces_action([In] byte[] allowed, int count, int active,
        int create, int index, VirtualDesktopStrip.Gesture gesture);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_spaces_strip_layout(double width, double height, double aspect, double font, double scrollbar,
        int count, int create, double searchBottom, double rightInset, double minimumCaption, out DesktopRailPlacement placement);

    internal static int Action(byte[] allowed, int active, bool create, int index, VirtualDesktopStrip.Gesture gesture)
    {
        int target = amon_spaces_action(allowed, allowed.Length, active, create ? 1 : 0, index, gesture);
        if (target < -1 || target > allowed.Length) throw new InvalidOperationException("Invalid Spaces action.");
        return target;
    }

    internal static DesktopRailPlacement Place(double width, double height, double aspect, double font, int count, bool create,
        double searchBottom, double rightInset, double minimumCaption)
    {
        if (amon_spaces_strip_layout(width, height, aspect, font, SystemParameters.HorizontalScrollBarHeight,
            count, create ? 1 : 0, searchBottom, rightInset, minimumCaption, out var p) != 0)
            throw new InvalidOperationException("Invalid Spaces rail placement.");
        return p;
    }
}
#endif
