using System.Diagnostics;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal static class CurrentVirtualDesktop
{
    internal static Guid? ReadId(IntPtr window)
    {
#if RUST_HYBRID_UI
        return RustWindowActions.DesktopId(RustWindowActions.amon_window_identity(window));
#else
        var manager = (IVirtualDesktopManager)new VirtualDesktopManager();
        return manager.GetWindowDesktopId(window, out Guid id) >= 0 && id != Guid.Empty ? id : null;
#endif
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

    internal static bool IsEligibleCardSource(WindowActivationTarget candidate)
    {
        var hwnd = candidate.Handle;
        if (hwnd == IntPtr.Zero || candidate.ProcessId == (uint)Environment.ProcessId || candidate.ThreadId == 0 ||
            GetWindowThreadProcessId(hwnd, out uint pid) != candidate.ThreadId || pid != candidate.ProcessId ||
            GetAncestor(hwnd, GA_ROOT) != hwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd) ||
            DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) < 0 || cloaked != 0)
            return false;
        // No guess when Windows cannot establish that the source permits capture.
        return GetWindowDisplayAffinity(hwnd, out uint affinity) && affinity == 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    internal static bool PlaceOwnedSurfaces(Guid desktop, IReadOnlyList<IntPtr> surfaces, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return false;
#if RUST_HYBRID_UI
        foreach (nint hwnd in surfaces)
        {
            if (cancellation.IsCancellationRequested) return false;
            var target = RustWindowActions.amon_window_identity(hwnd);
            if (target.ProcessId != (uint)Environment.ProcessId || IsWindowVisible(hwnd) ||
                RustWindowActions.DesktopId(target) is not { } current || cancellation.IsCancellationRequested ||
                !RustWindowActions.PlaceOwned(target, current, desktop, cancellation)) return false;
        }
#else
        var manager = (IVirtualDesktopManager)new VirtualDesktopManager();
        foreach (IntPtr hwnd in surfaces)
        {
            uint thread = GetWindowThreadProcessId(hwnd, out uint pid);
            if (cancellation.IsCancellationRequested || thread == 0 ||
                pid != (uint)Environment.ProcessId || IsWindowVisible(hwnd)) return false;
            if (manager.GetWindowDesktopId(hwnd, out Guid current) < 0) return false;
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
