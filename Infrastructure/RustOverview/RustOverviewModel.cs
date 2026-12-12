#if RUST_HYBRID_UI
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Target = WindowScatter.RustNavigation.Target;

namespace WindowScatter;

internal sealed class RustOverviewModel : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Identity(long Handle, uint Thread, uint Process)
    {
        internal Identity(WindowActivationTarget t) : this(t.Handle, t.ThreadId, t.ProcessId) { }
        internal WindowActivationTarget Target => new(checked((nint)Handle), Thread, Process);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Display(Target Bounds, int Normal, int Content, int Visible);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Choice(Identity Id, int Reveal);
    private sealed class State() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() { amon_overview_drop(handle); return true; }
    }
    internal enum Command { Pass, Consume, FocusRail, ArmRail, ReleaseRail, LeftRail, RightRail, CancelDrag, ClearSearch,
        MoveMenu, PressPreview, ReleasePreview, Navigate, Dismiss }
    [Flags]
    internal enum Context : uint { Menu = 1, Rail = 2, Close = 4, Editor = 8, Drag = 16, Composing = 32, Open = 64,
        Transition = 128, Busy = 256, CanRail = 512, CanMove = 1024, Repeat = 2048, RailEnterHeld = 4096, Held = 8192, Ime = 16384 }

    private const string Lib = RustOverviewLibrary.Name;
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern State amon_overview_create();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void amon_overview_drop(nint p);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern Identity amon_overview_selected(State model);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_select(State model, Identity id);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void amon_overview_invalidate(State model);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern ulong amon_overview_navigation_gate(State model, int operation, ulong ticket);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int amon_overview_query(State model, char* text, int count);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_match(State model, Identity preferred, [In] Identity[] matches, int count);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_navigate(State model, [In] Display[] displays, int count, [In] Target[] targets,
        int length, nint active, int dx, int dy, int tab, out Choice choice);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_cached_tab(State model, int step, out Choice choice);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern Command amon_overview_key(State model, int vk, uint modifiers, Context context, int down);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_editor(State model, nint surface, int ready, int composition);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_composition(int active, int preedit);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_overview_preview(ref int held, int down, int repeat);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern nint amon_overview_focus(State model, nint surface, int set);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double amon_overview_pan(double offset, double maximum, double step, double notches);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double amon_overview_scroll(double offset, double viewport, double extent, double start, double end);

    private readonly State state = amon_overview_create();
    public void Dispose() => state.Dispose();
    internal WindowActivationTarget Selection => amon_overview_selected(state).Target;
    internal bool Select(WindowActivationTarget id) => Changed(amon_overview_select(state, new(id)));
    internal void Invalidate() => amon_overview_invalidate(state);
    internal ulong PendingNavigation => amon_overview_navigation_gate(state, 0, 0);
    internal ulong BeginNavigation() => amon_overview_navigation_gate(state, 1, 0);
    internal bool EndNavigation(ulong ticket) => amon_overview_navigation_gate(state, 2, ticket) != 0;
    internal void CancelNavigation() => amon_overview_navigation_gate(state, 3, 0);
    internal Command Key(int vk, uint modifiers, Context context, bool down) => amon_overview_key(state, vk, modifiers, context, down ? 1 : 0);
    internal int Editor(nint surface, bool ready, int composition) => amon_overview_editor(state, surface, ready ? 1 : 0, composition);
    internal nint EditorOwner { get => amon_overview_focus(state, 0, 0); set => amon_overview_focus(state, value, 1); }
    internal static int Composition(bool active, bool preedit) => amon_overview_composition(active ? 1 : 0, preedit ? 1 : 0);
    internal static bool Preview(ref int held, bool down, bool repeat) => Changed(amon_overview_preview(ref held, down ? 1 : 0, repeat ? 1 : 0));
    private static bool Changed(int status) => status switch
    {
        0 => false, 1 => true, _ => throw new InvalidOperationException($"Invalid overview state transition ({status}).")
    };

    internal string Text { get; private set; } = "";
    internal unsafe bool CommitText(string text)
    {
        fixed (char* ptr = text)
            if (!Changed(amon_overview_query(state, ptr, text.Length))) return false;
        Text = text; // The same UTF-16 projection drives WPF editors and Unicode matching on every monitor.
        return true;
    }

    internal nint Match(WindowThumb[] matches, WindowActivationTarget preferred)
    {
        var ids = Array.ConvertAll(matches, t => new Identity(t.Identity));
        int index = amon_overview_match(state, new(preferred), ids, ids.Length);
        if (index == -1 && matches.Length == 0) return 0;
        if ((uint)index >= (uint)matches.Length) throw new InvalidOperationException("Invalid overview search result.");
        return matches[index].WindowHandle;
    }

    internal OverviewSelection Navigate(IReadOnlyList<OverviewDisplaySnapshot> snapshot, nint active, int dx, int dy, int tab)
    {
        var displays = new Display[snapshot.Count];
        var targets = new Target[snapshot.Sum(d => checked(d.Normal.Count + d.MinimizedContent.Count + d.MinimizedVisible.Count))];
        int k = 0;
        for (int i = 0; i < displays.Length; i++)
        {
            var d = snapshot[i];
            displays[i] = new(new Target(new(new(d.Display, 1, 1), d.Bounds)), d.Normal.Count, d.MinimizedContent.Count, d.MinimizedVisible.Count);
            foreach (var t in d.Normal) targets[k++] = new(t);
            foreach (var t in d.MinimizedContent) targets[k++] = new(t);
            foreach (var t in d.MinimizedVisible) targets[k++] = new(t);
        }
        int status = amon_overview_navigate(state, displays, displays.Length, targets, targets.Length, active, dx, dy, tab, out var choice);
        if (status != 0) throw new InvalidOperationException($"Rust rejected the overview navigation snapshot ({status}).");
        return Materialize(choice);
    }

    internal OverviewSelection? CachedTab(int step) => amon_overview_cached_tab(state, step, out var choice) switch
    {
        0 => Materialize(choice), 1 => null, _ => throw new InvalidOperationException("Invalid overview Tab step.")
    };
    private static OverviewSelection Materialize(Choice choice) =>
        new(choice.Id.Target.Handle, true, choice.Reveal != 0) { Identity = choice.Id.Target };

    internal static double Reveal(double offset, double viewport, double extent, double start, double end)
    {
        double result = amon_overview_scroll(offset, viewport, extent, start, end);
        return double.IsFinite(result) ? result : throw new InvalidOperationException("Invalid overview scroll viewport.");
    }

    internal static double Pan(double offset, double maximum, double step, double notches)
    {
        double result = amon_overview_pan(offset, maximum, step, notches);
        return double.IsFinite(result) ? result : throw new InvalidOperationException("Invalid Spaces scroll viewport.");
    }
}
#endif
