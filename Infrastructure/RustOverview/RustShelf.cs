using System.Runtime.InteropServices;

namespace WindowScatter;

internal static class RustShelf
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Shelf(double Width, double Height, double Top, double ItemWidth, double Gutter,
        int Columns, int Rows, int Scrolls);

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_shelf(double width, double height, int count, double scrollbar, out Shelf result);

    internal static MinimizedShelfGeometry Calculate(double displayWidth, double displayHeight, int count, double scrollbarWidth)
    {
        int status = amon_shelf(displayWidth, displayHeight, count, scrollbarWidth, out var s);
        return status switch
        {
            0 => new(s.Width, s.Height, s.Top, s.ItemWidth, s.Columns, s.Rows, s.Scrolls != 0, s.Gutter),
            -20 => throw new ArgumentOutOfRangeException(nameof(displayWidth), "Shelf dimensions must be finite and positive."),
            -21 => throw new InvalidOperationException("This display is too short to fit the minimized shelf and overview. Increase its available height or reduce display scaling."),
            -22 => throw new InvalidOperationException("This display is too narrow to fit the minimized window controls. Increase its available width or reduce display scaling."),
            _ => throw new InvalidOperationException($"Shelf ABI rejected a buffer (status {status}).")
        };
    }
}
