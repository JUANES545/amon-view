using System.Runtime.InteropServices;
namespace WindowScatter;

internal static class RustNavigation
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Target(NavigationTarget t)
    {
        private readonly long handle = t.Identity.Handle.ToInt64();
        private readonly uint thread = t.Identity.ThreadId, process = t.Identity.ProcessId;
        private readonly double x = t.Bounds.X, y = t.Bounds.Y, width = t.Bounds.Width, height = t.Bounds.Height;
    }

    private const string Library = RustOverviewLibrary.Name;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_select([In] Target[] targets, int count, long selected, int dx, int dy, out long result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_visual_order([In] Target[] targets, int count, [Out] int[] indices, int capacity);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_select_tab([In] long[] handles, int count, long selected, int direction, out long result);

    private static void Check(int status)
    {
        if (status < 0)
            throw status switch
            {
                -2 => new ArgumentOutOfRangeException("targets", "The row has no representable height."),
                -3 => new ArgumentOutOfRangeException("direction", "Tab step produced a negative index."),
                _ => new InvalidOperationException($"Navigation ABI rejected a buffer (status {status}).")
            };
    }

    private static Target[] Pack(IReadOnlyList<NavigationTarget> targets)
    {
        var buffer = new Target[targets.Count];
        for (int i = 0; i < buffer.Length; i++) buffer[i] = new(targets[i]);
        return buffer;
    }

    internal static nint Select(IReadOnlyList<NavigationTarget> targets, nint selected, int dx, int dy)
    {
        var buffer = Pack(targets);
        Check(amon_select(buffer, buffer.Length, selected, dx, dy, out long next));
        return checked((nint)next);
    }

    internal static IReadOnlyList<NavigationTarget> VisualOrder(IEnumerable<NavigationTarget> source)
    {
        var targets = source as IReadOnlyList<NavigationTarget> ?? source.ToArray();
        var buffer = Pack(targets);
        var indices = new int[buffer.Length];
        int count = amon_visual_order(buffer, buffer.Length, indices, indices.Length);
        Check(count);
        if (count > indices.Length) throw new InvalidOperationException("Invalid order length.");
        var ordered = new NavigationTarget[count];
        for (int i = 0; i < count; i++) ordered[i] = targets[indices[i]];
        return ordered;
    }

    internal static nint SelectTab(IReadOnlyList<WindowActivationTarget> order, nint selected, int direction)
    {
        var handles = new long[order.Count];
        for (int i = 0; i < handles.Length; i++) handles[i] = order[i].Handle;
        Check(amon_select_tab(handles, handles.Length, selected, direction, out long next));
        return checked((nint)next);
    }
}
