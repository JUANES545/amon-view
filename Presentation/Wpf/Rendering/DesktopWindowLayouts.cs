#if AMON_PRODUCTION
using System.Windows;
using System.Windows.Media;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

// Keep titles out of this inventory. Icons and frames also serve as the fallback for unavailable DWM sources.
internal sealed class DesktopWindowLayouts
{
    private sealed record Entry(WindowActivationTarget Window, Guid Desktop, RECT Frame, ImageSource? Icon);
    private readonly List<Entry> entries = [];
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
            { result.complete = false; continue; }
            if ((long)frame.Right - frame.Left < 100 || (long)frame.Bottom - frame.Top < 100) continue;
            if (WindowEnumerator.EligibleTitle(hwnd, out var failed) == null)
            { if (failed) result.complete = false; continue; }
            var icon = MinimizedWindowStrip.ReadWindowIcon(hwnd);
            result.entries.Add(new(window, desktop, frame, icon));
        }
        result.entries.RemoveAll(entry =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (CurrentVirtualDesktop.AssignedTo(entry.Window, entry.Desktop, true)) return false;
            result.complete = false;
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
        if (frames.Length > 0 && bounds is { } aperture &&
            frames.All(e => (GetWindowLong(e.Window.Handle, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) == 0))
        {
            var sources = frames.Select(e => (e.Window, new PhysicalWindowRect
            {
                Left = e.Frame.Left - monitor.Left, Right = e.Frame.Right - monitor.Left,
                Top = e.Frame.Top - monitor.Top, Bottom = e.Frame.Bottom - monitor.Top
            })).ToArray();
            surface.Show(owner, aperture, monitor.Width, monitor.Height, sources, inactive: true);
            if (surface.IsShowing)
            {
                surface.SetBackdrop(face.Backdrop);
                face.SetLayout(null, false, live: true);
                return;
            }
        }
        surface.Dispose();
        var area = face.Aperture;
        var group = new DrawingGroup();
        int count = 0;
        using (var dc = group.Open())
        {
            foreach (var item in frames)
            {
                if (!CurrentVirtualDesktop.EligibleSource(item.Window, true)) continue;
                var frame = item.Frame;
                double scale = Math.Min(area.Width / monitor.Width, area.Height / monitor.Height);
                double x = area.Left + (area.Width - monitor.Width * scale) / 2;
                double y = area.Top + (area.Height - monitor.Height * scale) / 2;
                var box = new Rect(new Point(x + (Math.Max(frame.Left, monitor.Left) - monitor.Left) * scale,
                        y + (Math.Max(frame.Top, monitor.Top) - monitor.Top) * scale),
                    new Point(x + (Math.Min(frame.Right, monitor.Right) - monitor.Left) * scale,
                        y + (Math.Min(frame.Bottom, monitor.Bottom) - monitor.Top) * scale));
                dc.DrawRoundedRectangle(SharedBrushes.Raised, DesktopRailButton.Line(face.Colors.Lit, 1), box, 2, 2);
                if (item.Icon != null)
                {
                    double side = Math.Min(18, Math.Min(box.Width, box.Height));
                    dc.DrawImage(item.Icon, new Rect(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2, side, side));
                }
                count++;
            }
        }
        group.Freeze();
        face.SetLayout(count == 0 ? null : group, complete && frames.Length == 0);
    }
}
#endif
