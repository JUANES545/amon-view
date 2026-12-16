#if AMON_PRODUCTION
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

// Private shell contract, Windows 11 x64 26200.9711 only. See docs/desktop-selector-v4.md.
internal sealed class VerifiedDesktopActions
{
    internal sealed record Shell(nint Window, uint Pid, long Started);
    private Task<Shell?>? probe;
    private string? probedEpoch;
    private long nextProbe;
    private readonly object gate = new();
    private Shell? Verified => Volatile.Read(ref probe) is { IsCompletedSuccessfully: true } result ? result.Result : null;
    internal bool AvailableFor(DesktopSnapshot snapshot)
    {
        lock (gate) return probedEpoch == snapshot.Epoch && Verified != null;
    }

    internal async Task CheckAsync(DesktopSnapshot snapshot)
    {
        Task<Shell?> check;
        lock (gate)
        {
            if (probe is { IsCompleted: false }) return;
            if (probe != null && probedEpoch == snapshot.Epoch)
            {
                if (Verified is { } previous)
                {
                    if (GetShellWindow() == previous.Window && GetWindowThreadProcessId(previous.Window, out var pid) != 0 &&
                        pid == previous.Pid) return;
                }
                else if (Environment.TickCount64 < nextProbe) return;
            }
            probedEpoch = snapshot.Epoch;
            nextProbe = Environment.TickCount64 + 1000;
            check = probe = Task.Run<Shell?>(() =>
            {
                try
                {
                    if (!Supported() || CurrentShell() is not { } shell) return null;
                    return Read(Connect()) is { } observed && snapshot.Matches(observed) && shell == CurrentShell() ? shell : null;
                }
                catch (Exception e) when (NativeFailure(e))
                {
                    Trace.TraceWarning($"Desktop actions unavailable: 0x{e.HResult:X8}.");
                    return null;
                }
            });
        }
        if (await Task.WhenAny(check, Task.Delay(250)).ConfigureAwait(false) != check)
        {
            lock (gate)
            {
                // Keep the worker slot until the RPC drains, but never authorize its late result.
                if (probe == check) probedEpoch = null;
            }
            Trace.TraceWarning("Desktop action probe timed out.");
        }
    }

    private static bool Supported()
    {
        if (AdministratorSession.Elevated || !Environment.UserInteractive ||
            RuntimeInformation.OSArchitecture != Architecture.X64 || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            Environment.OSVersion.Version is not { Major: 10, Minor: 0, Build: 26200 }) return false;
        using var os = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return os?.GetValue("CurrentBuildNumber") is "26200" && os.GetValue("UBR") is 9711;
    }

    private static Shell? CurrentShell()
    {
        var hwnd = GetShellWindow();
        if (hwnd == 0 || GetWindowThreadProcessId(hwnd, out var pid) == 0) return null;
        using var explorer = Process.GetProcessById((int)pid);
        using var self = Process.GetCurrentProcess();
        if (self.SessionId <= 0 || self.SessionId != explorer.SessionId || (uint)self.SessionId != WTSGetActiveConsoleSessionId() ||
            !explorer.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return null;
        return new(hwnd, pid, explorer.StartTime.Ticks);
    }

    private sealed record MoveSource(IViews Views, IView View, IDesktop[] Desktops)
    {
        // Pinned and shared views must never qualify, even when Windows reports a source GUID.
        internal DesktopMoveBlock Check(DesktopSnapshot snapshot, WindowActivationTarget selection, Guid id)
        {
            if (View.GetThumbnailWindow() != selection.Handle || !ReferenceEquals(Views.GetViewForHwnd(selection.Handle), View))
                return DesktopMoveBlock.ShellView;
            if (!Desktops.Select(d => d.GetId()).SequenceEqual(snapshot.Ordered)) return DesktopMoveBlock.Desktop;
            return Desktops.All(d => d.IsViewVisible(View) == (d.GetId() == id))
                ? DesktopMoveBlock.None : DesktopMoveBlock.SharedView;
        }

        internal bool Unique(DesktopSnapshot snapshot, WindowActivationTarget selection, Guid id) =>
            Check(snapshot, selection, id) == DesktopMoveBlock.None;
    }

    private static MoveSource? ResolveMove(IManager manager, DesktopSnapshot current, WindowActivationTarget selection,
        CarrySource? pinned, out DesktopMoveBlock block)
    {
        Guid origin = pinned?.Desktop ?? current.Active;
        DesktopMoveBlock Assignment() => CurrentVirtualDesktop.CheckAssignment(selection, origin, origin != current.Active);
        block = Assignment();
        if (block != DesktopMoveBlock.None) return null;
        var service = typeof(IViews).GUID;
        var views = (IViews)((IServices)new ImmersiveShell()).QueryService(in service, in service);
        var view = views.GetViewForHwnd(selection.Handle);
        block = DesktopMoveBlock.ShellView;
        if (view == null || pinned != null && !ReferenceEquals(view, pinned.View)) return null;
        block = DesktopMoveBlock.ShellRefused;
        if (!manager.CanViewMoveDesktops(view)) return null;
        var list = manager.GetDesktops();
        var iid = typeof(IDesktop).GUID;
        var desktops = Enumerable.Range(0, current.Ordered.Length).Select(i => (IDesktop)list.GetAt(i, in iid)).ToArray();
        var source = new MoveSource(views, view, desktops);
        block = source.Check(current, selection, origin);
        if (block == DesktopMoveBlock.None) block = Assignment();
        return block == DesktopMoveBlock.None ? source : null;
    }

    internal sealed record CarrySource(Shell Explorer, Guid Desktop, WindowActivationTarget Window, IView View,
        RECT Bounds, RECT Normal, int Show)
    {
        internal bool Unchanged()
        {
            var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            return GetWindowRect(Window.Handle, out var rect) && rect.Equals(Bounds) &&
                GetWindowPlacement(Window.Handle, ref p) && p.showCmd == Show && p.rcNormalPosition.Equals(Normal) &&
                RustWindowActions.amon_window_identity(Window.Handle) == Window;
        }
    }

    // Keep the original COM identity alive across the MTA workers, not just a reusable HWND.
    internal readonly record struct MoveProof(CarrySource? Source, DesktopMoveBlock Block);

    internal MoveProof Pin(DesktopSnapshot before, WindowActivationTarget selection)
    {
        try
        {
            if (!AvailableFor(before) || Verified is not { } shell || !Supported() || shell != CurrentShell())
                return new(null, DesktopMoveBlock.Desktop);
            var manager = Connect();
            var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (Read(manager) is not { } current || !before.Matches(current)) return new(null, DesktopMoveBlock.Desktop);
            if (!GetWindowRect(selection.Handle, out var bounds) || !GetWindowPlacement(selection.Handle, ref placement))
                return new(null, DesktopMoveBlock.Placement);
            if (ResolveMove(manager, current, selection, null, out var block) is not { } source) return new(null, block);
            var pin = new CarrySource(shell, before.Active, selection, source.View, bounds, placement.rcNormalPosition, placement.showCmd);
            if (!pin.Unchanged()) return new(null, DesktopMoveBlock.Placement);
            return shell == CurrentShell() && Read(manager) is { } last && before.Matches(last)
                ? new(pin, DesktopMoveBlock.None) : new(null, DesktopMoveBlock.Desktop);
        }
        catch (Exception e) when (NativeFailure(e))
        {
            Trace.TraceWarning($"Could not pin the drag source: 0x{e.HResult:X8}.");
            return new(null, DesktopMoveBlock.ShellView);
        }
    }

    internal static (DesktopChange Status, DesktopSnapshot? After) Carry(CarrySource pin, DesktopSnapshot before,
        Guid? neighbor, Func<Guid, bool> origin, Action switching, CancellationToken cancellation)
    {
        bool sent = false;
        try
        {
            var rejected = (DesktopChange.Rejected, (DesktopSnapshot?)null);
            if (cancellation.IsCancellationRequested || !Supported() || pin.Explorer != CurrentShell()) return rejected;
            var manager = Connect();
            bool Ready(DesktopSnapshot state) => !cancellation.IsCancellationRequested &&
                Read(manager) is { } latest && state.Matches(latest) && pin.Explorer == CurrentShell() &&
                pin.Unchanged() && origin(state.Active) && ExplorerDesktopMetadata.Read().Snapshot is { } final &&
                state.Matches(final) && !cancellation.IsCancellationRequested;
            bool AtNeighbor(DesktopSnapshot state) => neighbor is { } target &&
                AdjacentDesktopHop.Confirm(before, target, state) == DesktopChange.Confirmed;
            var current = Read(manager);
            // COM and Explorer can disagree for a frame if Windows switched first.
            // After that ambiguity only accept the requested arrival, never issue a switch.
            if (current == null && neighbor.HasValue)
            {
                for (int attempt = 0; attempt < 10 && current == null && !cancellation.IsCancellationRequested; attempt++)
                {
                    Thread.Sleep(15);
                    current = Read(manager);
                }
                if (current == null || !AtNeighbor(current)) return rejected;
            }
            if (current == null) return rejected;
            var action = DesktopCarry.Decide(pin.Desktop, before, neighbor, current);
            if (action == CarryAction.Reject) return rejected;
            MoveSource? source = null;
            if (action == CarryAction.Observe) switching();
            else
            {
                source = ResolveMove(manager, current, pin.Window, pin, out _);
                if (source == null) return rejected;
                var to = source.Desktops[Array.IndexOf(current.Ordered, neighbor ?? current.Active)];
                if (to.GetId() != (neighbor ?? current.Active) || !Ready(current) ||
                    !source.Unique(current, pin.Window, pin.Desktop) ||
                    !CurrentVirtualDesktop.AssignedTo(pin.Window, pin.Desktop, pin.Desktop != current.Active) ||
                    !Ready(current)) return rejected;
                sent = true;
                if (action == CarryAction.Switch)
                {
                    switching();
                    if (cancellation.IsCancellationRequested) return rejected;
                    manager.SwitchDesktop(to);
                }
                else manager.MoveViewToDesktop(source.View, to);
            }

            // A shell-first switch and an explicit switch share the same read-only confirmation.
            var elapsed = Stopwatch.StartNew();
            while (!cancellation.IsCancellationRequested && elapsed.ElapsedMilliseconds < 750)
            {
                if (Read(manager) is { } after)
                {
                    if (!before.Matches(after) && !AtNeighbor(after)) break;
                    Guid assigned = neighbor.HasValue ? pin.Desktop : before.Active;
                    if ((!neighbor.HasValue || AtNeighbor(after)) &&
                        CurrentVirtualDesktop.AssignedTo(pin.Window, assigned, assigned != after.Active) &&
                        (source ??= ResolveMove(manager, after, pin.Window, pin, out _)) is { } verified &&
                        verified.Unique(after, pin.Window, assigned) && Ready(after))
                        return (DesktopChange.Confirmed, after);
                }
                Thread.Sleep(15);
            }
        }
        catch (Exception e) when (NativeFailure(e))
        {
            Trace.TraceWarning($"Desktop drag failed: 0x{e.HResult:X8}.");
        }
        return (sent ? DesktopChange.Unconfirmed : DesktopChange.StaleSelection, null);
    }

    internal DesktopChange Dispatch(DesktopSnapshot before, Guid? targetId, Func<bool> origin, CancellationToken cancellation,
        WindowActivationTarget? window = null, DesktopReorder? reorder = null, CarrySource? pin = null,
        Action<DesktopMoveBlock>? blocked = null)
    {
        bool sent = false;
        DesktopChange Reject(DesktopMoveBlock block)
        {
            blocked?.Invoke(block);
            return DesktopChange.Rejected;
        }
        try
        {
            if (!AvailableFor(before) || Verified is not { } shell || targetId == null && before.Ordered.Length >= 128 ||
                !Supported() || shell != CurrentShell())
                return Reject(DesktopMoveBlock.Desktop);
            var manager = Connect();
            bool Ready() => !cancellation.IsCancellationRequested && shell == CurrentShell() && origin() && !cancellation.IsCancellationRequested;
            if (Read(manager) is not { } current || !before.Matches(current)) return DesktopChange.StaleSelection;
            if (reorder != null)
            {
                if (window != null || targetId != reorder.Source || !reorder.ValidFor(current)) return DesktopChange.Rejected;
                var iid = typeof(IDesktop).GUID;
                var desktop = (IDesktop)manager.GetDesktops().GetAt(Array.IndexOf(current.Ordered, reorder.Source), in iid);
                if (desktop.GetId() != reorder.Source || !reorder.VerifySurfaces() ||
                    Read(manager) is not { } latest || !current.Matches(latest) || !Ready()) return DesktopChange.StaleSelection;
                sent = true;
                manager.MoveDesktop(desktop, reorder.Index);
                return ReadAfter(manager, current, cancellation) is { } reordered && reorder.ConfirmedBy(current, reordered) &&
                    shell == CurrentShell() ? DesktopChange.Confirmed : DesktopChange.Unconfirmed;
            }
            if (window is { } selection)
            {
                if (targetId is not { } destination || destination == current.Active || !current.Ordered.Contains(destination))
                    return Reject(DesktopMoveBlock.Desktop);
                if (pin != null && (pin.Explorer != shell || pin.Window != selection || pin.Desktop != current.Active || !pin.Unchanged()))
                    return Reject(DesktopMoveBlock.Placement);
                if (ResolveMove(manager, current, selection, pin, out var block) is not { } source) return Reject(block);
                var to = source.Desktops[Array.IndexOf(current.Ordered, destination)];
                bool StillHere() => Read(manager) is { } latest && current.Matches(latest) && Ready();
                if (Read(manager) is not { } latest || !current.Matches(latest)) return Reject(DesktopMoveBlock.Desktop);
                if (!Ready()) return DesktopChange.Rejected;
                if (pin != null && !pin.Unchanged()) return Reject(DesktopMoveBlock.Placement);
                if (cancellation.IsCancellationRequested) return Reject(DesktopMoveBlock.Busy);
                sent = true;
                manager.MoveViewToDesktop(source.View, to);
                bool Arrived(bool inactive)
                {
                    var wait = Stopwatch.StartNew();
                    while (!cancellation.IsCancellationRequested && wait.ElapsedMilliseconds < 450)
                    {
                        if (RustWindowActions.amon_window_identity(selection.Handle) != selection) return false;
                        if (CurrentVirtualDesktop.AssignedTo(selection, destination, inactive))
                            return source.Unique(current, selection, destination);
                        Thread.Sleep(15);
                    }
                    return false;
                }
                if (!Arrived(true) || !StillHere() || !CurrentVirtualDesktop.AssignedTo(selection, destination, true) ||
                    !Ready()) return DesktopChange.Unconfirmed;
                manager.SwitchDesktop(to);
                return ReadAfter(manager, current, cancellation) is { } next && next.Active == destination &&
                    current.Ordered.SequenceEqual(next.Ordered) && Arrived(false) && shell == CurrentShell() &&
                    Read(manager) is { } final && next.Matches(final) ? DesktopChange.Confirmed : DesktopChange.Unconfirmed;
            }
            if (targetId is { } target)
            {
                if (current.CloseNeighbor(target) is not { } fallback) return DesktopChange.Rejected;
                var desktops = manager.GetDesktops();
                var iid = typeof(IDesktop).GUID;
                IDesktop Get(Guid id) => (IDesktop)desktops.GetAt(Array.IndexOf(current.Ordered, id), in iid);
                var remove = Get(target);
                var keep = Get(fallback);
                if (remove.GetId() != target || keep.GetId() != fallback || Read(manager) is not { } latest ||
                    !current.Matches(latest) || !Ready()) return DesktopChange.StaleSelection;
                sent = true;
                manager.RemoveDesktop(remove, keep);
                return ReadAfter(manager, current, cancellation) is { } remaining && shell == CurrentShell() &&
                    current.ConfirmsClose(target, remaining) ? DesktopChange.Confirmed : DesktopChange.Unconfirmed;
            }

            if (!Ready()) return DesktopChange.StaleSelection;
            sent = true;
            var created = manager.CreateDesktop();
            var id = created.GetId();
            if (id == Guid.Empty || before.Ordered.Contains(id) ||
                ReadAfter(manager, before, cancellation) is not { } added || added.Active != before.Active ||
                !added.Ordered.Contains(id) || !before.ConfirmsCreation(added))
                return DesktopChange.Unconfirmed;
            if (added.Ordered[0] != id)
            {
                if (!Ready()) return DesktopChange.Unconfirmed;
                manager.MoveDesktop(created, 0);
                if (ReadAfter(manager, added, cancellation) is not { } moved || moved.Active != before.Active ||
                    moved.Ordered[0] != id || !before.ConfirmsCreation(moved)) return DesktopChange.Unconfirmed;
                added = moved;
            }
            if (!Ready()) return DesktopChange.Unconfirmed;
            manager.SwitchDesktop(created);
            return ReadAfter(manager, added, cancellation) is { } after && shell == CurrentShell() &&
                after.Active == id && before.ConfirmsCreation(after, prepend: true) ? DesktopChange.Confirmed : DesktopChange.Unconfirmed;
        }
        catch (Exception e) when (NativeFailure(e))
        {
            Trace.TraceWarning($"Desktop action failed: 0x{e.HResult:X8}.");
            return sent ? DesktopChange.Unconfirmed : Reject(DesktopMoveBlock.ShellView);
        }
    }

    private static bool NativeFailure(Exception e) => e is COMException or InvalidCastException or Win32Exception
        or InvalidOperationException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException;

    // Explorer can publish its metadata after the COM call returns. Never replay the call.
    private static DesktopSnapshot? ReadAfter(IManager manager, DesktopSnapshot previous, CancellationToken cancellation)
    {
        var elapsed = Stopwatch.StartNew();
        while (!cancellation.IsCancellationRequested)
        {
            if (Read(manager) is { } next && !previous.Matches(next)) return next;
            if (elapsed.ElapsedMilliseconds >= 500) break;
            Thread.Sleep(15);
        }
        return null;
    }

    private static DesktopSnapshot? Read(IManager manager)
    {
        var expected = ExplorerDesktopMetadata.Read().Snapshot;
        if (expected == null || manager.GetCount() != expected.Ordered.Length || manager.GetCurrentDesktop().GetId() != expected.Active) return null;
        var desktops = manager.GetDesktops();
        if (desktops.GetCount() != expected.Ordered.Length) return null;
        var iid = typeof(IDesktop).GUID;
        for (int i = 0; i < expected.Ordered.Length; i++)
            if (((IDesktop)desktops.GetAt(i, in iid)).GetId() != expected.Ordered[i]) return null;
        return ExplorerDesktopMetadata.Read().Snapshot is { } observed && observed.Matches(expected) ? observed : null;
    }

    private static IManager Connect()
    {
        var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        var iid = typeof(IManager).GUID;
        return (IManager)((IServices)new ImmersiveShell()).QueryService(in service, in iid);
    }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [ComImport, Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")]
    private class ImmersiveShell { }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServices
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(in Guid service, in Guid iid);
    }
    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjects
    {
        int GetCount();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetAt(int index, in Guid iid);
    }
    [ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktop
    {
        bool IsViewVisible(IView view);
        Guid GetId();
    }
    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        int GetCount();
        void MoveViewToDesktop(IView view, IDesktop desktop);
        bool CanViewMoveDesktops(IView view);
        IDesktop GetCurrentDesktop();
        IObjects GetDesktops();
        IDesktop GetAdjacentDesktop(IDesktop desktop, int direction);
        void SwitchDesktop(IDesktop desktop);
        void SwitchDesktopAndMoveForegroundView(IDesktop desktop);
        IDesktop CreateDesktop();
        void MoveDesktop(IDesktop desktop, int index);
        void RemoveDesktop(IDesktop desktop, IDesktop fallback);
    }
    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IViews
    {
        IObjects GetViews();
        IObjects GetViewsByZOrder();
        IObjects GetViewsByAppUserModelId(nint appId);
        IView GetViewForHwnd(nint hwnd);
    }
    [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IView
    {
        void GetIids(out uint count, out nint iids);
        nint GetRuntimeClassName();
        int GetTrustLevel();
        void SetFocus();
        void SwitchTo();
        void TryInvokeBack(nint callback);
        nint GetThumbnailWindow();
    }
}
#endif
