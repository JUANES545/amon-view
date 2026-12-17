using System.Runtime.InteropServices;

namespace WindowScatter;

internal sealed class RustDragGeometry
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Gesture(int Width, int Height, int GrabX, int GrabY);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Surface(PhysicalWindowRect Monitor, int SourceWidth, int SourceHeight);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Fragment(PhysicalWindowRect Destination, PhysicalWindowRect Source, int Visible);

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_drag_begin(double w, double h, int originW, int originH, double gx, double gy, out Gesture gesture);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int amon_drag_frame(Gesture gesture, int x, int y, Surface* surfaces, int count,
        Fragment* output, out PhysicalWindowRect image, out int destination);

    private readonly Gesture gesture;
    private readonly Surface[] surfaces;
    private readonly Fragment[] fragments;
    internal RustDragGeometry(double w, double h, int originW, int originH, double gx, double gy, int count)
    {
        Check(amon_drag_begin(w, h, originW, originH, gx, gy, out gesture));
        surfaces = new Surface[count];
        fragments = new Fragment[count];
    }
    internal int Count => surfaces.Length;
    internal double Fit(double width, double height) =>
        Math.Min(1, Math.Min(width / gesture.Width, height / gesture.Height));
    internal void SetSurface(int i, PhysicalWindowRect monitor, (int Width, int Height) source) =>
        surfaces[i] = new(monitor, source.Width, source.Height);

    internal unsafe int Frame(int x, int y, out PhysicalWindowRect image, double scale = 1)
    {
        var frame = gesture;
        if (scale != 1)
            Check(amon_drag_begin(gesture.Width * scale, gesture.Height * scale, int.MaxValue, int.MaxValue,
                (double)gesture.GrabX / gesture.Width, (double)gesture.GrabY / gesture.Height, out frame));
        fixed (Surface* s = surfaces)
        fixed (Fragment* f = fragments)
        {
            Check(amon_drag_frame(frame, x, y, s, surfaces.Length, f, out image, out int destination));
            return destination;
        }
    }
    internal DragPreviewFragment? FragmentAt(int i) => fragments[i] is { Visible: 1 } f ? new(f.Destination, f.Source) : null;

    private static void Check(int status)
    {
        if (status != 0) throw status switch
        {
            -30 => new ArgumentException("A drag preview needs positive geometry and a grab point inside the thumbnail."),
            -31 => new OverflowException(),
            -32 => new ArgumentException("Drag source and destination rectangles must be positive."),
            -33 => new InvalidOperationException("The drag source is too small to represent the visible fragment."),
            _ => new InvalidOperationException($"Drag geometry rejected a buffer (status {status}).")
        };
    }
}
