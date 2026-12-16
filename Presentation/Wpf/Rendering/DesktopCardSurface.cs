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
    private Rect? excluded;

    internal void DiscardIfMoved(PhysicalWindowRect? bounds, Rect? close)
    {
        if (IsShowing && (!Nullable.Equals(lastRequest?.Bounds, bounds) || close != excluded)) Dispose();
    }

    internal void Show(IntPtr owner, PhysicalWindowRect bounds, int monitorWidth, int monitorHeight,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] windows, Rect? close, bool inactive = false)
    {
        // The worker's membership check preceded the registry readback. Recheck capture
        // eligibility even for an otherwise identical, already displayed DWM surface.
        bool Eligible(WindowActivationTarget window) => CurrentVirtualDesktop.EligibleSource(window, inactive);
        windows = windows.Where(w => Eligible(w.Window)).ToArray();
        if (windows.Length == 0) { Dispose(); return; }
        if (lastRequest?.Matches(bounds, windows) == true && close == excluded) return;
        Dispose();
        int left = bounds.Left, top = bounds.Top;
        int width = bounds.Right - left, height = bounds.Bottom - top;
        if (width <= 0 || height <= 0) return;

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
            excluded = close;
            region = NativeRegion.Rectangle(0, 0, 0, 0);
            PhysicalWindowRect hole = default;
            if (close is { } button)
                hole = new() { Left = (int)Math.Floor(button.Left) - left - 1, Top = (int)Math.Floor(button.Top) - top - 1,
                    Right = (int)Math.Ceiling(button.Right) - left + 1, Bottom = (int)Math.Ceiling(button.Bottom) - top + 1 };
            // DirectComposition windows can supply DWM pixels even without a redirection bitmap.
            foreach (var (window, rect) in windows)
            {
                var clipped = DesktopCardGeometry.Clip(rect, monitorWidth, monitorHeight);
                if (DesktopCardGeometry.Project(clipped, monitorWidth, monitorHeight, width, height) is not { } target) continue;
                foreach (var part in DesktopCardGeometry.Except(target, hole))
                    if (Eligible(window) && RegisterPart(window.Handle, rect, clipped, target, part))
                        NativeRegion.Combine(region, part.Left, part.Top, part.Right, part.Bottom, false);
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

    private bool RegisterPart(nint hwnd, PhysicalWindowRect frame, PhysicalWindowRect clipped,
        PhysicalWindowRect target, PhysicalWindowRect part)
    {
        if (surface == null || DwmRegisterThumbnail(surface.Handle, hwnd, out var thumbnail) != 0 || thumbnail == 0) return false;
        try
        {
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                rcDestination = new RECT { Left = part.Left, Top = part.Top, Right = part.Right, Bottom = part.Bottom },
                fVisible = true, opacity = 255
            };
            if (!clipped.Equals(frame) || !part.Equals(target))
            {
                if (DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.cx <= 0 || size.cy <= 0) return false;
                var crop = DesktopCardGeometry.Map(clipped, frame, new() { Right = size.cx, Bottom = size.cy });
                var source = DesktopCardGeometry.Map(part, target, crop);
                if (source.Right <= source.Left || source.Bottom <= source.Top) return false;
                props.dwFlags |= DWM_TNP_RECTSOURCE;
                props.rcSource = new RECT { Left = source.Left, Top = source.Top, Right = source.Right, Bottom = source.Bottom };
            }
            if (DwmUpdateThumbnailProperties(thumbnail, ref props) != 0) return false;
            thumbnails.Add(thumbnail);
            thumbnail = 0;
            return true;
        }
        finally { if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail); }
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
