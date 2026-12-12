#if RUST_HYBRID_UI
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal static class RustWindowActions
{
    private const string Library = RustOverviewLibrary.Name;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Cancel();

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    internal static extern WindowActivationTarget amon_window_identity(nint hwnd);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_window_restore(WindowActivationTarget target, int maximized, nint foreground);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_window_activate(WindowActivationTarget target, nint foreground);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_window_close(WindowActivationTarget target);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern CloseSurface amon_close_surface(nint hwnd);

    internal static bool Restore(WindowActivationTarget target, bool maximized, nint foreground) => amon_window_restore(target, maximized ? 1 : 0, foreground) != 0;
    internal static bool Activate(WindowActivationTarget target, nint foreground) => amon_window_activate(target, foreground) != 0;
    internal static (bool Queued, int Error) QueueClose(WindowActivationTarget target)
    {
        int error = amon_window_close(target);
        if (error == 1400) throw new InvalidOperationException("The preview no longer identifies the original window.");
        return (error == 0, error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CloseSurface(WindowActivationTarget Identity, nint Owner, int Visible, int Enabled, int VisibilityHresult);
    internal static CloseWindowSurface ReadCloseSurface(nint hwnd)
    {
        var s = amon_close_surface(hwnd);
        if (s.VisibilityHresult < 0) Trace.TraceWarning($"Could not verify close attention window visibility: 0x{s.VisibilityHresult:X8}.");
        return new(s.Identity, s.Owner, s.Visible != 0, s.Enabled != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MoveData(uint Thread, uint Process, RECT Outer, RECT Frame, WINDOWPLACEMENT Placement,
        uint Style, int Available)
    {
        internal MoveData(WindowMoveSnapshot s) : this(s.Identity.ThreadId, s.Identity.ProcessId, s.Outer, s.Frame,
            s.Placement, s.Style, s.Available ? 1 : 0) { }
    }

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_move_read(nint hwnd, out MoveData snapshot, out int frameHresult);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_move_position(WindowActivationTarget target, in MoveData expected, RECT desired, Cancel cancel);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_move_placement(WindowActivationTarget target, in MoveData expected, RECT normal, int maxX, int maxY, Cancel cancel);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_move_map(RECT window, RECT sourceWorkArea, RECT targetWorkArea, out RECT desired);

    private static void CheckMove(int status, string message)
    {
        if (status == 1400) throw new InvalidOperationException("The window changed or is no longer available for moving.");
        if (status < 0) throw new COMException(message, status);
        if (status != 0) throw new Win32Exception(status, message);
    }
    internal static WindowMoveSnapshot ReadMove(nint hwnd)
    {
        CheckMove(amon_move_read(hwnd, out var s, out int frameHr), "Could not read the window before/after moving.");
        if (frameHr < 0) Trace.TraceWarning($"DWM frame bounds unavailable during move: 0x{frameHr:X8}.");
        return new(new(hwnd, s.Thread, s.Process), s.Outer, s.Frame, s.Placement, s.Style, s.Available != 0);
    }
    internal static void Position(WindowMoveSnapshot before, RECT desired, CancellationToken token)
    {
        int status = amon_move_position(before.Identity, new MoveData(before), desired, () => token.IsCancellationRequested ? 1 : 0);
        if (status == 1223) token.ThrowIfCancellationRequested();
        CheckMove(status, "Windows rejected the window move.");
    }
    internal static void Place(WindowMoveSnapshot before, WINDOWPLACEMENT p, CancellationToken token)
    {
        int status = amon_move_placement(before.Identity, new MoveData(before), p.rcNormalPosition, p.ptMaxPosition.X, p.ptMaxPosition.Y,
            () => token.IsCancellationRequested ? 1 : 0);
        if (status == 1223) token.ThrowIfCancellationRequested();
        CheckMove(status, "Windows rejected the restored window placement.");
    }
    internal static RECT Map(RECT frame, RECT from, RECT to) => amon_move_map(frame, from, to, out var mapped) == 0
        ? mapped : throw new InvalidOperationException("The window or display has no usable bounds.");

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_hotkey(nint hwnd, int id, uint modifiers, uint key, int register);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_exact_system_tab(int modifiers, int key);
    internal static bool Register(nint hwnd, int id, OverviewHotkey hotkey) =>
        amon_hotkey(hwnd, id, hotkey.NativeModifiers, (uint)hotkey.Key, 1) == 0;
    internal static bool Unregister(nint hwnd, int id) => amon_hotkey(hwnd, id, 0, 0, 0) == 0;
    internal static bool ExactSystemTab(OverviewHotkey key) => amon_exact_system_tab(key.Modifiers, key.Key) != 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Dwell { internal long Entered, CooldownUntil; internal int Phase; }
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_corner_tick(ref Dwell state, RECT monitor, int x, int y, int corner, int delay, long milliseconds);
    internal static bool Tick(ref Dwell dwell, MonitorHelper.MonitorBounds monitor, int x, int y, AppSettings settings)
    {
        int corner = 0;
        while (corner < Corners.Length && !Corners[corner].Equals(settings.HotCornerPosition, StringComparison.OrdinalIgnoreCase)) corner++;
        int result = amon_corner_tick(ref dwell, new RECT { Left = monitor.Left, Top = monitor.Top, Right = monitor.Right,
            Bottom = monitor.Bottom }, x, y, corner, settings.HotCornerDelay, Environment.TickCount64);
        return result switch { 0 => false, 1 => true, _ => throw new InvalidOperationException("Invalid hot-corner geometry or preference.") };
    }
    private static readonly string[] Corners = ["TopLeft", "TopRight", "BottomLeft", "BottomRight"];

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct ChordResult(uint Sent, int Error, int CleanupError);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_desktop_read([Out] Guid[] ids, int capacity, out Guid active, out int count);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_desktop_chord(WindowActivationTarget foreground, int direction, Cancel cancel, out ChordResult result);

    internal static DesktopRead ReadDesktops()
    {
        var ids = new Guid[128];
        int status = amon_desktop_read(ids, ids.Length, out var active, out int count);
        if (status != 0)
        {
            if (status is not (2 or 13)) Trace.TraceWarning($"Could not read desktop metadata (Windows status {status}).");
            return new(null, ExplorerDesktopMetadata.Unavailable);
        }
        if (count < 1 || count > ids.Length) throw new InvalidOperationException("Invalid native desktop count.");
        var ordered = ids[..count];
        var hash = SHA256.HashData(MemoryMarshal.AsBytes(ordered.AsSpan()));
        return new(new DesktopSnapshot(ordered, active, $"{active:N}:{Convert.ToHexString(hash)}"), null);
    }
    internal static ChordResult DispatchDesktop(WindowActivationTarget foreground, int direction, CancellationToken token)
    {
        int status = amon_desktop_chord(foreground, direction, () => token.IsCancellationRequested ? 1 : 0, out var r);
        if (status == 1223) token.ThrowIfCancellationRequested();
        return status == 0 ? r : throw new InvalidOperationException("Invalid desktop action.");
    }

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_window_desktop_id(WindowActivationTarget target, out Guid desktop);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_window_on_desktop(WindowActivationTarget target, out int current);
    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_desktop_place_owned(WindowActivationTarget target, Guid expected, Guid destination, Cancel cancel);

    internal static Guid? DesktopId(WindowActivationTarget target) =>
        amon_window_desktop_id(target, out var id) == 0 ? id : null;
    internal static bool? OnCurrentDesktop(WindowActivationTarget target)
    {
        int hr = amon_window_on_desktop(target, out int current);
        if (hr != 0) Trace.TraceWarning($"Could not verify the current virtual desktop: 0x{hr:X8}.");
        return hr == 0 ? current != 0 : null;
    }
    internal static bool PlaceOwned(WindowActivationTarget target, Guid expected, Guid destination, CancellationToken token) =>
        amon_desktop_place_owned(target, expected, destination, () => token.IsCancellationRequested ? 1 : 0) == 0;

    [DllImport(Library, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_desktop_card_members(Guid desktop, [In] WindowActivationTarget[] ids,
        int count, [Out] byte[] matches);
    internal static HashSet<WindowActivationTarget> CardMembers(Guid desktop, WindowActivationTarget[] ids)
    {
        var matches = new byte[ids.Length];
        int hr = amon_desktop_card_members(desktop, ids, ids.Length, matches);
        if (hr != 0) throw new COMException("Could not verify desktop-card membership.", hr);
        return ids.Where((_, i) => matches[i] != 0).ToHashSet();
    }
}
#endif
