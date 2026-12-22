using System.Diagnostics;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal static class CurrentVirtualDesktop
{
    internal static DesktopSurfaceLocation ReadId(IntPtr window, bool visible = true)
    {
        uint thread = GetWindowThreadProcessId(window, out uint pid);
        bool StillOwned() => thread != 0 && pid == (uint)Environment.ProcessId && IsWindowVisible(window) == visible &&
            (!visible || DwmGetWindowAttributeInt(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked == 0) &&
            GetWindowThreadProcessId(window, out uint current) == thread && current == pid;
        if (!StillOwned()) return default;
#if RUST_HYBRID_UI
        var target = new WindowActivationTarget(window, thread, pid);
        int status = RustWindowActions.DesktopId(target, out var id);
        bool OnCurrent() => RustWindowActions.OnCurrentDesktop(target) == true;
#else
        var manager = (IVirtualDesktopManager)new VirtualDesktopManager();
        int status = manager.GetWindowDesktopId(window, out var id);
        bool OnCurrent() { manager.IsWindowOnCurrentVirtualDesktop(window, out bool active); return active; }
#endif
        if (status == 0 && id != Guid.Empty) return StillOwned() ? new(id) : default;
        return DesktopSurfaceLocation.IsMissingAssignment(status, id) && OnCurrent() && StillOwned() ? new(null, true) : default;
    }

    internal static HashSet<WindowActivationTarget> VerifyCardSources(Guid desktop, WindowActivationTarget[] candidates)
    {
        var verified = new HashSet<WindowActivationTarget>();
        try
        {
#if RUST_HYBRID_UI
            verified = RustWindowActions.CardMembers(desktop, candidates.Where(IsEligibleCardSource).ToArray());
            verified.RemoveWhere(id => !IsEligibleCardSource(id));
#else
            var manager = (IVirtualDesktopManager)new VirtualDesktopManager();
            foreach (var candidate in candidates)
            {
                if (!IsEligibleCardSource(candidate)) continue;
                if (manager.GetWindowDesktopId(candidate.Handle, out var id) >= 0 && id == desktop)
                {
                    manager.IsWindowOnCurrentVirtualDesktop(candidate.Handle, out bool active);
                    if (active && IsEligibleCardSource(candidate)) verified.Add(candidate);
                }
            }
#endif
        }
        catch (COMException error)
        {
            Trace.TraceWarning($"Could not verify a desktop-card window: 0x{error.HResult:X8}.");
        }
        return verified;
    }

    internal static bool IsEligibleCardSource(WindowActivationTarget candidate) => EligibleSource(candidate, false);

    internal static bool EligibleSource(WindowActivationTarget candidate, bool inactive)
    {
        var hwnd = candidate.Handle;
        if (hwnd == IntPtr.Zero || candidate.ProcessId == (uint)Environment.ProcessId || candidate.ThreadId == 0 ||
            GetWindowThreadProcessId(hwnd, out uint pid) != candidate.ThreadId || pid != candidate.ProcessId ||
            GetAncestor(hwnd, GA_ROOT) != hwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
            DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 ||
            cloaked != (inactive ? 2 : 0)) // Only the shell may cloak a background desktop window.
            return false;
        // No guess when Windows cannot establish that the source permits capture.
        return GetWindowDisplayAffinity(hwnd, out uint affinity) && affinity == 0;
    }

#if AMON_PRODUCTION
    internal static DesktopMoveBlock CheckAssignment(WindowActivationTarget window, Guid desktop, bool inactive)
    {
        var hwnd = window.Handle;
        if (RustWindowActions.amon_window_identity(hwnd) != window || !ProcessIdToSessionId(window.ProcessId, out uint session) ||
            session != WTSGetActiveConsoleSessionId() || !ProcessIdToSessionId((uint)Environment.ProcessId, out uint own) ||
            session != own) return DesktopMoveBlock.Window;
        var higher = KeyboardMenuMask.HigherIntegrity(window.ProcessId);
        if (higher == null) return DesktopMoveBlock.PermissionUnknown;
        if (higher.Value) return DesktopMoveBlock.HigherIntegrity;
        if (desktop == Guid.Empty || RustWindowActions.DesktopId(window, out var id) != 0 || id != desktop ||
            RustWindowActions.OnCurrentDesktop(window) != !inactive) return DesktopMoveBlock.Assignment;
        if (!EligibleSource(window, inactive)) return DesktopMoveBlock.Window;
        if (!IsWindowEnabled(hwnd) || GetWindow(hwnd, GW_OWNER) != 0 || GetLastActivePopup(hwnd) != hwnd)
            return DesktopMoveBlock.Dialog;
        int style = GetWindowLong(hwnd, GWL_EXSTYLE);
        return (style != 0 || Marshal.GetLastWin32Error() == 0) &&
            (style & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) == 0 && RustWindowActions.amon_window_identity(hwnd) == window
            ? DesktopMoveBlock.None : DesktopMoveBlock.Window;
    }

    internal static bool AssignedTo(WindowActivationTarget window, Guid desktop, bool inactive) =>
        CheckAssignment(window, desktop, inactive) == DesktopMoveBlock.None;

    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
#endif

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    internal static bool PlaceOwnedSurfaces(Guid desktop, IReadOnlyList<IntPtr> surfaces, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || desktop == Guid.Empty || surfaces.Count == 0) return false;
        // Even a previously assigned host may lose its GUID while hidden. Never start a partial move in that case.
        var origins = surfaces.Select(hwnd => ReadId(hwnd, visible: false).Assigned).ToArray();
        if (origins.Any(id => !id.HasValue)) return false;
#if RUST_HYBRID_UI
        for (int i = 0; i < surfaces.Count; i++)
        {
            if (cancellation.IsCancellationRequested) return false;
            nint hwnd = surfaces[i];
            var target = RustWindowActions.amon_window_identity(hwnd);
            if (target.ProcessId != (uint)Environment.ProcessId || IsWindowVisible(hwnd) ||
                !RustWindowActions.PlaceOwned(target, origins[i]!.Value, desktop, cancellation)) return false;
        }
#else
        var manager = (IVirtualDesktopManager)new VirtualDesktopManager();
        for (int i = 0; i < surfaces.Count; i++)
        {
            nint hwnd = surfaces[i];
            uint thread = GetWindowThreadProcessId(hwnd, out uint pid);
            if (cancellation.IsCancellationRequested || thread == 0 ||
                pid != (uint)Environment.ProcessId || IsWindowVisible(hwnd)) return false;
            if (manager.GetWindowDesktopId(hwnd, out Guid current) != 0 || current != origins[i]) return false;
            if (cancellation.IsCancellationRequested) return false;
            if (current != desktop && manager.MoveWindowToDesktop(hwnd, in desktop) < 0) return false;
            bool Hidden() => !IsWindowVisible(hwnd) && GetWindowThreadProcessId(hwnd, out uint owner) == thread && owner == pid;
            for (int attempt = 0; ; attempt++)
            {
                if (cancellation.IsCancellationRequested || !Hidden() || manager.GetWindowDesktopId(hwnd, out Guid placed) < 0) return false;
                if (placed == desktop)
                {
                    manager.IsWindowOnCurrentVirtualDesktop(hwnd, out bool active);
                    if (active && Hidden()) break;
                }
                if (attempt == 5 || cancellation.WaitHandle.WaitOne(30)) return false;
            }
        }
#endif
        return !cancellation.IsCancellationRequested;
    }

    public static bool Contains(IntPtr window) => ReadMembership(window) == true;

    internal static bool? ReadMembership(IntPtr window)
    {
#if RUST_HYBRID_UI
        return RustWindowActions.OnCurrentDesktop(RustWindowActions.amon_window_identity(window));
#else
        try
        {
            ((IVirtualDesktopManager)new VirtualDesktopManager()).IsWindowOnCurrentVirtualDesktop(window, out bool current);
            return current;
        }
        catch (COMException error)
        {
            Trace.TraceWarning($"Could not verify the current virtual desktop: 0x{error.HResult:X8}.");
            return null;
        }
#endif
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManager { }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        void IsWindowOnCurrentVirtualDesktop(IntPtr window, [MarshalAs(UnmanagedType.Bool)] out bool current);
        [PreserveSig]
        int GetWindowDesktopId(IntPtr window, out Guid desktopId);
        [PreserveSig]
        int MoveWindowToDesktop(IntPtr window, in Guid desktopId);
    }
}
