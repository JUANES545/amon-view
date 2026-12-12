#if RUST_HYBRID_UI
using System.ComponentModel;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal static unsafe class RustDiscovery
{
    private enum ListKind { Windows, Monitors, Stacking }
    internal enum WindowState { Candidate, Excluded, StyleError, CloakError, PlacementError, RectError, Uncertain }

    [StructLayout(LayoutKind.Sequential)]
    private struct Batch { public void* Data; public int Count, Error; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Monitor
    {
        public nint Handle;
        public RECT Bounds, Work;
        public uint Flags, Dpi;

        public readonly MonitorHelper.MonitorBounds ToBounds() => new()
        {
            Handle = Handle, Left = Bounds.Left, Top = Bounds.Top,
            Width = Bounds.Right - Bounds.Left, Height = Bounds.Bottom - Bounds.Top,
            IsPrimary = (Flags & 1) != 0, WorkArea = Work, DpiScale = Dpi / 96.0
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Window
    {
        internal nint Handle, Monitor;
        internal uint Thread, Process, Style;
        internal int Minimized, Maximized;
        internal RECT Rect;
        internal WindowState State;
        internal int Error, FrameResult;
    }

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_discovery_list(ListKind kind, int minimized, int diagnostic, out Batch batch);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_discovery_geometry(Window* rows, int count);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_discovery_monitor(nint handle, out Monitor monitor, out int error);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint amon_discovery_dpi_at(int x, int y);

    private static T[] Read<T>(ListKind kind, bool minimized = false, bool diagnostic = false) where T : unmanaged
    {
        int status = amon_discovery_list(kind, minimized ? 1 : 0, diagnostic ? 1 : 0, out var batch);
        try
        {
            if (status != 0) throw status switch
            {
                1 => new Win32Exception(batch.Error, kind == ListKind.Windows ?
                    "Could not enumerate windows." : "Could not enumerate monitors."),
                2 => new Win32Exception(batch.Error, "Could not read monitor geometry."),
                3 => new InvalidOperationException("The native window stacking order changed during capture."),
                4 => new OutOfMemoryException("Could not allocate the discovery snapshot."),
                _ => new InvalidOperationException($"Invalid discovery request (status {status}).")
            };
            if (batch.Count < 0 || (batch.Data == null) != (batch.Count == 0))
                throw new InvalidOperationException("Invalid discovery snapshot.");
            return new ReadOnlySpan<T>(batch.Data, batch.Count).ToArray();
        }
        finally { Marshal.FreeCoTaskMem((nint)batch.Data); }
    }

    internal static Window[] Windows(bool minimized, bool diagnostic) => Read<Window>(ListKind.Windows, minimized, diagnostic);

    internal static void ReadGeometry(Span<Window> rows)
    {
        fixed (Window* p = rows)
            if (amon_discovery_geometry(p, rows.Length) != 0)
                throw new InvalidOperationException("Invalid discovery geometry batch.");
    }

    internal static List<nint> Stacking() => [.. Read<nint>(ListKind.Stacking)];
    internal static List<MonitorHelper.MonitorBounds> Monitors()
    {
        var rows = Read<Monitor>(ListKind.Monitors);
        if (rows.Length == 0) throw new InvalidOperationException("No display monitors were reported.");
        return rows.Select(m => m.ToBounds()).ToList();
    }

    internal static MonitorHelper.MonitorBounds Bounds(nint handle)
    {
        if (amon_discovery_monitor(handle, out var monitor, out int error) != 0)
            throw new Win32Exception(error, "Could not read monitor geometry.");
        return monitor.ToBounds();
    }

    internal static double DpiScaleAt(int x, int y) => amon_discovery_dpi_at(x, y) / 96.0;
}
#endif
