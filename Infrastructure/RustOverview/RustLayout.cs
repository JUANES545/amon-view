using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace WindowScatter;

internal sealed class RustLayout : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Identity(long Handle, uint Thread, uint Process)
    {
        internal Identity(WindowActivationTarget t) : this(t.Handle, t.ThreadId, t.ProcessId) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Source(long Handle, Identity Identity, int Left, int Top, int Right, int Bottom, int Maximized)
    {
        internal Source(WindowInfo w) : this(w.Handle, new(w.Identity), w.OriginalRect.Left, w.OriginalRect.Top,
            w.OriginalRect.Right, w.OriginalRect.Bottom, w.WasMaximized ? 1 : 0) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Slot(double X, double Y, double Width, double Height, double OrigWidth, double OrigHeight, int Index);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Context(double Width, double Height, double Dpi, double Toolbar, int Size);

    private sealed class State() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() { amon_layout_drop(handle); return true; }
    }

    private const string Library = RustOverviewLibrary.Name;
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern State amon_layout_create();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void amon_layout_drop(nint p);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_layout_keep(State p, [In] Identity[] ids, int count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_layout_calculate(State p, [In] Source[] windows, int count, Context context,
        int optional, [Out] Slot[] slots, out int usedToolbar);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_layout_grid([In] Source[] windows, int count, double scale, int columns,
        double left, double top, double width, double height, double dpiScale, [Out] Slot[] slots);

    private readonly State state = amon_layout_create();
    public void Dispose() => state.Dispose();

    private static void Check(int status)
    {
        if (status != 0)
            throw status switch
            {
                -10 => new ArgumentOutOfRangeException("screenW", "Screen dimensions and DPI must be finite and positive."),
                -11 => new ArgumentException("Unsupported thumbnail size.", "thumbnailSize"),
                -12 => new ArgumentException("Window dimensions must be positive.", "windows"),
                -13 => new InvalidOperationException("The monitor cannot fit the overview controls and window labels."),
                -14 => new ArgumentException("Duplicate window identity."),
                -15 => new ArgumentOutOfRangeException("columns"),
                _ => new InvalidOperationException($"Layout ABI rejected a buffer (status {status}).")
            };
    }

    private static List<WindowLayout> Materialize(List<WindowInfo> windows, Slot[] slots)
    {
        var result = new List<WindowLayout>(slots.Length);
        foreach (var s in slots)
            result.Add(new WindowLayout { Window = windows[s.Index], X = s.X, Y = s.Y, Width = s.Width,
                Height = s.Height, OrigWidth = s.OrigWidth, OrigHeight = s.OrigHeight });
        return result;
    }

    private static Source[] Pack(List<WindowInfo> windows)
    {
        var result = new Source[windows.Count];
        for (int i = 0; i < result.Length; i++) result[i] = new(windows[i]);
        return result;
    }

    internal List<WindowLayout> CalculateLayouts(List<WindowInfo> windows, double screenW, double screenH,
        double dpiScale = 1, string thumbnailSize = "Standard", double toolbarHeight = 64) =>
        Calculate(windows, screenW, screenH, dpiScale, thumbnailSize, toolbarHeight, false, out _);

    internal List<WindowLayout> CalculateLayoutsWithOptionalToolbar(List<WindowInfo> windows, double screenW,
        double screenH, double dpiScale, string thumbnailSize, double optionalToolbarHeight, out bool usedOptionalToolbar) =>
        Calculate(windows, screenW, screenH, dpiScale, thumbnailSize, optionalToolbarHeight, true, out usedOptionalToolbar);

    private List<WindowLayout> Calculate(List<WindowInfo> windows, double width, double height, double dpi,
        string size, double toolbar, bool optional, out bool usedToolbar)
    {
        var context = new Context(width, height, dpi, toolbar, size switch { "Compact" => 0, "Standard" => 1, "Large" => 2, _ => -1 });
        var sources = Pack(windows);
        var slots = new Slot[sources.Length];
        int used;
        lock (state)
            Check(amon_layout_calculate(state, sources, sources.Length, context, optional ? 1 : 0, slots, out used));
        usedToolbar = used != 0;
        return Materialize(windows, slots);
    }

    internal void KeepRegisteredIdentities(IEnumerable<WindowActivationTarget> ids)
    {
        var packed = ids.Select(t => new Identity(t)).ToArray();
        lock (state) Check(amon_layout_keep(state, packed, packed.Length));
    }

    internal static List<WindowLayout> PlaceGrid(List<WindowInfo> windows, double scale, int columns, double left,
        double top, double availableW, double availableH, double dpiScale = 1)
    {
        var sources = Pack(windows);
        var slots = new Slot[sources.Length];
        Check(amon_layout_grid(sources, sources.Length, scale, columns, left, top, availableW, availableH, dpiScale, slots));
        return Materialize(windows, slots);
    }
}
