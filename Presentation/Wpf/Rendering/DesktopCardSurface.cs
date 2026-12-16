using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal sealed class DesktopCardSurface : IDisposable
{
    private HwndSource? surface;
    private DesktopCardRequest? lastRequest;
    internal bool IsShowing => lastRequest is not null && surface is not null;
    private (DesktopCaptureManager.Source Source, RECT Crop)? background;
    private readonly HashSet<WindowActivationTarget> live = [];
    private WindowActivationTarget[] special = [];
    private Rect? excluded;
    internal bool HasWindows => live.Count != 0;

    internal Drawing? Fallback(DesktopRailButton face, PhysicalWindowRect? bounds, MonitorHelper.MonitorBounds monitor,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] windows, IReadOnlyDictionary<WindowActivationTarget, ImageSource?> icons,
        bool inactive)
    {
        if (live.Count == windows.Length) return null;
        var area = bounds is { } b ? new Rect(face.PointFromScreen(new(b.Left, b.Top)),
            face.PointFromScreen(new(b.Right, b.Bottom))) : face.Aperture;
        if (area.IsEmpty) return null;
        double scale = Math.Min(area.Width / monitor.Width, area.Height / monitor.Height);
        var x = area.Left + (area.Width - monitor.Width * scale) / 2;
        var y = area.Top + (area.Height - monitor.Height * scale) / 2;
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            foreach (var (window, frame) in windows)
            {
                if (live.Contains(window) || !CurrentVirtualDesktop.EligibleSource(window, inactive)) continue;
                var box = Rect.Intersect(area, new Rect(new Point(x + frame.Left * scale, y + frame.Top * scale),
                    new Point(x + frame.Right * scale, y + frame.Bottom * scale)));
                if (box.IsEmpty || box.Width < 1 || box.Height < 1) continue;
                dc.DrawRoundedRectangle(SharedBrushes.Raised, DesktopRailButton.Line(face.Colors.Lit, 1), box, 2, 2);
                if (icons.GetValueOrDefault(window) is not { } icon) continue;
                double side = Math.Min(18, Math.Min(box.Width, box.Height));
                dc.DrawImage(icon, new Rect(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2, side, side));
            }
        }
        if (group.Children.Count == 0) return null;
        group.Freeze();
        return group;
    }

    internal void DiscardIfMoved(PhysicalWindowRect? bounds, Rect? close)
    {
        if (IsShowing && (!Nullable.Equals(lastRequest?.Bounds, bounds) || close != excluded)) Dispose();
    }

    internal void Show(IntPtr owner, PhysicalWindowRect bounds, int monitorWidth, int monitorHeight,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] windows, Rect? close, bool inactive = false,
        (DesktopCaptureManager.Source Source, RECT Crop)? backdrop = null)
    {
        // The worker's membership check preceded the registry readback. Recheck capture
        // eligibility even for an otherwise identical, already displayed DWM surface.
        bool Eligible(WindowActivationTarget window) => CurrentVirtualDesktop.EligibleSource(window, inactive);
        windows = windows.Where(w => Eligible(w.Window)).ToArray();
        if (inactive) backdrop = null;
        var outlines = windows.Where(w => (GetWindowLong(w.Window.Handle, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0)
            .Select(w => w.Window).ToArray();
        if (windows.Length == 0 && backdrop == null) { Dispose(); return; }
        if (lastRequest?.Matches(bounds, windows) == true && close == excluded && Nullable.Equals(background, backdrop) &&
            special.AsSpan().SequenceEqual(outlines)) return;
        Dispose();
        int left = bounds.Left, top = bounds.Top;
        int width = bounds.Right - left, height = bounds.Bottom - top;
        if (width <= 0 || height <= 0) return;
        if (windows.Length == outlines.Length && backdrop == null) return;

        var parameters = new HwndSourceParameters("Amon View desktop card")
        {
            ParentWindow = owner, WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT_CLICKTHROUGH,
            PositionX = left, PositionY = top, Width = width, Height = height
        };
        nint region = 0;
        try
        {
            var pending = surface = new HwndSource(parameters);
            surface.AddHook(PassThrough);
            surface.CompositionTarget!.BackgroundColor = Color.FromRgb(0x2A, 0x2E, 0x38);
            surface.RootVisual = new System.Windows.Controls.Border { Focusable = false, IsHitTestVisible = false };
            // RootVisual runs WPF layout synchronously. Do not publish a partial request to LayoutUpdated.
            if (surface != pending) return;
            background = backdrop;
            excluded = close;
            special = outlines;
            region = NativeRegion.Rectangle(0, 0, 0, 0);
            var holes = new List<PhysicalWindowRect>();
            if (close is { } button)
                holes.Add(new() { Left = (int)Math.Floor(button.Left) - left - 1, Top = (int)Math.Floor(button.Top) - top - 1,
                    Right = (int)Math.Ceiling(button.Right) - left + 1, Bottom = (int)Math.Ceiling(button.Bottom) - top + 1 });
            var layers = new List<(WindowActivationTarget Window, PhysicalWindowRect Target, bool Live)>();
            foreach (var (window, rect) in windows)
            {
                var clipped = DesktopCardGeometry.Clip(rect, monitorWidth, monitorHeight);
                if (DesktopCardGeometry.Project(clipped, monitorWidth, monitorHeight, width, height) is not { } target) continue;
                bool native = rect.Equals(clipped) && !outlines.Contains(window);
                layers.Add((window, target, native));
                if (!native) holes.Add(target);
            }
            if (backdrop is { } paper && paper.Source.IsAvailable && paper.Source == DesktopCaptureManager.CurrentDesktopSource() &&
                CurrentVirtualDesktop.IsEligibleCardSource(new(paper.Source.Handle, paper.Source.Thread, paper.Source.Process)) &&
                Register(paper.Source.Handle, new() { Right = width, Bottom = height }, paper.Crop, holes))
                NativeRegion.Combine(region, 0, 0, width, height, false);
            foreach (var (window, target, native) in layers)
            {
                if (!native) holes.RemoveAt(close.HasValue ? 1 : 0);
                bool registered = native && Eligible(window) && Register(window.Handle, target, null, holes);
                if (registered) live.Add(window);
                // Only live rectangles cover WPF. Later fallback windows punch through lower thumbnails.
                NativeRegion.Combine(region, target.Left, target.Top, target.Right, target.Bottom, !registered);
            }
            if (close.HasValue)
            {
                var hole = holes[0];
                NativeRegion.Combine(region, hole.Left, hole.Top, hole.Right, hole.Bottom, true);
            }
            lastRequest = DesktopCardRequest.AfterRegistration(bounds, windows, thumbnails.Count);
            if (lastRequest is null) { Dispose(); return; }
            NativeRegion.Apply(pending.Handle, ref region);
            if (surface == pending && !SetWindowPos(pending.Handle, HWND_TOPMOST, left, top, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW))
            {
                Dispose();
                return;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { NativeRegion.Release(region); }
    }

    private bool Register(nint hwnd, PhysicalWindowRect target, RECT? crop, List<PhysicalWindowRect> holes)
    {
        IEnumerable<PhysicalWindowRect> parts = [target];
        foreach (var hole in holes) parts = parts.SelectMany(p => DesktopCardGeometry.Except(p, hole));
        var first = thumbnails.Count;
        foreach (var part in parts)
        {
            if (RegisterPart(hwnd, target, part, crop)) continue;
            for (int i = first; i < thumbnails.Count; i++) DwmUnregisterThumbnail(thumbnails[i]);
            thumbnails.RemoveRange(first, thumbnails.Count - first);
            return false;
        }
        return true;
    }

    private bool RegisterPart(nint hwnd, PhysicalWindowRect target, PhysicalWindowRect part, RECT? crop)
    {
        if (surface == null || DwmRegisterThumbnail(surface.Handle, hwnd, out var thumbnail) != 0 || thumbnail == 0) return false;
        thumbnails.Add(thumbnail);
        if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.cx <= 0 || size.cy <= 0) return false;
        var source = DesktopCardGeometry.Map(part, target, crop is { } c
            ? new() { Left = c.Left, Top = c.Top, Right = c.Right, Bottom = c.Bottom }
            : new() { Right = size.cx, Bottom = size.cy });
        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_RECTSOURCE,
            rcDestination = new RECT { Left = part.Left, Top = part.Top, Right = part.Right, Bottom = part.Bottom },
            rcSource = new RECT { Left = source.Left, Top = source.Top, Right = source.Right, Bottom = source.Bottom },
            fVisible = true, opacity = 255
        };
        return DwmUpdateThumbnailProperties(thumbnail, ref props) == 0;
    }

    private readonly List<IntPtr> thumbnails = [];

    internal static IntPtr PassThrough(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0084) { handled = true; return new IntPtr(-1); } // WM_NCHITTEST / HTTRANSPARENT
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var thumbnail in thumbnails) DwmUnregisterThumbnail(thumbnail);
        thumbnails.Clear();
        live.Clear();
        background = null;
        special = [];
        excluded = null;
        var previous = surface;
        surface = null;
        lastRequest = null;
        previous?.Dispose();
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    internal static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    internal static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
}
