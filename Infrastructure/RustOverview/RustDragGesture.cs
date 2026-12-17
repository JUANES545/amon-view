#if RUST_HYBRID_UI
using System.Runtime.InteropServices;

namespace WindowScatter;

internal sealed class RustDragGesture
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Identity(long Handle, uint Thread, uint Process)
    {
        internal WindowActivationTarget Target => new(checked((nint)Handle), Thread, Process);
    }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Gesture(Identity Id, int X, int Y, int Dx, int Dy, int Dragging);
    private Gesture state;

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_press(ref Gesture state, Identity identity, int x, int y, int dx, int dy);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_drag(ref Gesture state, int x, int y);
#if AMON_PRODUCTION
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_carry(ref Gesture state);
    internal bool Carry() => amon_overview_carry(ref state) != 0;
#endif
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern Gesture amon_overview_release(ref Gesture state);

    internal bool IsPressed => state.Id.Handle != 0;
    internal bool IsDragging => state.Dragging != 0;
    internal WindowActivationTarget Target => state.Id.Target;
    internal void Press(WindowActivationTarget target, int x, int y, int dx, int dy)
    {
        if (amon_overview_press(ref state, new(target.Handle, target.ThreadId, target.ProcessId), x, y, dx, dy) != 0)
            throw new ArgumentException("A drag needs a live window identity and positive native thresholds.");
    }
    internal bool Move(int x, int y) => amon_overview_drag(ref state, x, y) != 0;
    internal (WindowActivationTarget Target, bool Dragged) Release()
    {
        var old = amon_overview_release(ref state);
        return (old.Id.Target, old.Dragging != 0);
    }
    internal void Cancel() => amon_overview_release(ref state);
}
#endif
