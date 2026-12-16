#if AMON_PRODUCTION
using System.Windows.Media;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

// Keep titles out of this inventory. Icons and frames also serve as the fallback for unavailable DWM sources.
internal sealed class DesktopWindowLayouts
{
    private sealed record Entry(WindowActivationTarget Window, Guid Desktop, RECT Frame, ImageSource? Icon);
    private readonly List<Entry> entries = [];
    private readonly HashSet<Guid> uncertain = [];
    private bool complete = true;

    internal static DesktopWindowLayouts Read(DesktopSnapshot snapshot, HashSet<Guid> requested,
        IReadOnlyList<nint> frontToBack, CancellationToken cancellation)
    {
        var result = new DesktopWindowLayouts();
        foreach (var hwnd in frontToBack)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, GW_OWNER) != 0 ||
                (GetWindowLong(hwnd, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) continue;
            if (DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out int cloak, sizeof(int)) != 0)
            { result.complete = false; continue; }
            if (cloak == 0) continue;
            if (cloak != 2) { if ((cloak & 2) != 0) result.complete = false; continue; }
            var window = RustWindowActions.amon_window_identity(hwnd);
            if (window.ProcessId == Environment.ProcessId) continue;
            if (RustWindowActions.DesktopId(window, out var desktop) != 0 || !snapshot.Ordered.Contains(desktop) ||
                desktop == snapshot.Active) { result.complete = false; continue; }
            if (!requested.Contains(desktop)) continue;
            if (!CurrentVirtualDesktop.AssignedTo(window, desktop, true) ||
                DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, 16) != 0 ||
                frame.Left >= frame.Right || frame.Top >= frame.Bottom)
            { result.uncertain.Add(desktop); continue; }
            if ((long)frame.Right - frame.Left < 100 || (long)frame.Bottom - frame.Top < 100) continue;
            if (WindowEnumerator.EligibleTitle(hwnd, out var failed) == null)
            { if (failed) result.uncertain.Add(desktop); continue; }
            var icon = MinimizedWindowStrip.ReadPreviewIcon(hwnd);
            result.entries.Add(new(window, desktop, frame, icon));
        }
        result.entries.RemoveAll(entry =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (CurrentVirtualDesktop.AssignedTo(entry.Window, entry.Desktop, true)) return false;
            result.uncertain.Add(entry.Desktop);
            return true;
        });
        return result;
    }

    internal void Show(Guid desktop, DesktopRailButton face, MonitorHelper.MonitorBounds monitor, int limit,
        DesktopCardSurface surface, nint owner, PhysicalWindowRect? bounds)
    {
        var frames = entries.Where(e => e.Desktop == desktop && e.Frame.Left < monitor.Right &&
            e.Frame.Top < monitor.Bottom && e.Frame.Right > monitor.Left && e.Frame.Bottom > monitor.Top)
            .Take(limit).Reverse().ToArray();
        var sources = frames.Select(e => (e.Window, new PhysicalWindowRect
        {
            Left = e.Frame.Left - monitor.Left, Right = e.Frame.Right - monitor.Left,
            Top = e.Frame.Top - monitor.Top, Bottom = e.Frame.Bottom - monitor.Top
        })).ToArray();
        if (bounds is { } aperture) surface.Show(owner, aperture, monitor.Width, monitor.Height, sources,
            (face.Parent as DesktopTile)?.CloseBounds(), inactive: true);
        else surface.Dispose();
        var drawing = surface.Fallback(face, bounds, monitor, sources, frames.ToDictionary(f => f.Window, f => f.Icon), true);
        face.SetLayout(drawing, complete && !uncertain.Contains(desktop) && frames.Length == 0, surface.HasWindows);
    }
}
#endif
