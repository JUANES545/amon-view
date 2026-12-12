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
    internal bool IsShowing => surface is not null;
    internal void SetBackdrop(Brush? brush)
    {
        if (surface?.RootVisual is System.Windows.Controls.Border background) background.Background = brush;
    }

    internal void DiscardIfMoved(PhysicalWindowRect? bounds)
    {
        if (IsShowing && !Nullable.Equals(lastRequest?.Bounds, bounds)) Dispose();
    }

    internal void Show(IntPtr owner, PhysicalWindowRect bounds, int monitorWidth, int monitorHeight,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] windows)
    {
        // The worker's membership check preceded the registry readback. Recheck capture
        // eligibility even for an otherwise identical, already displayed DWM surface.
        windows = windows.Where(w => CurrentVirtualDesktop.IsEligibleCardSource(w.Window)).ToArray();
        if (windows.Length == 0) { Dispose(); return; }
        if (lastRequest?.Matches(bounds, windows) == true) return;
        Dispose();
        int left = bounds.Left, top = bounds.Top;
        int width = bounds.Right - left, height = bounds.Bottom - top;
        if (width <= 0 || height <= 0) return;
        var eligible = windows.Select(entry => (Entry: entry,
                Bounds: DesktopCardGeometry.Project(entry.Rect, monitorWidth, monitorHeight, width, height)))
            .Where(entry => entry.Bounds.HasValue).ToArray();
        if (eligible.Length == 0) return;

        var parameters = new HwndSourceParameters("Amon View desktop card")
        {
            ParentWindow = owner, WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT_CLICKTHROUGH,
            PositionX = left, PositionY = top, Width = width, Height = height
        };
        try
        {
            surface = new HwndSource(parameters);
            surface.AddHook(PassThrough);
            surface.CompositionTarget!.BackgroundColor = Color.FromRgb(0x2A, 0x2E, 0x38);
            surface.RootVisual = new System.Windows.Controls.Border { Focusable = false, IsHitTestVisible = false };
            foreach (var (entry, projected) in eligible)
            {
                var window = entry.Window;
                if (projected is not { } target || !CurrentVirtualDesktop.IsEligibleCardSource(window) ||
                    DwmRegisterThumbnail(surface.Handle, window.Handle, out var thumbnail) < 0 ||
                    thumbnail == IntPtr.Zero) continue;
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY,
                    rcDestination = new RECT { Left = target.Left, Top = target.Top, Right = target.Right, Bottom = target.Bottom },
                    fVisible = true, opacity = 255
                };
                if (DwmUpdateThumbnailProperties(thumbnail, ref props) < 0) DwmUnregisterThumbnail(thumbnail);
                else thumbnails.Add(thumbnail);
            }
            var request = DesktopCardRequest.AfterRegistration(bounds, windows, thumbnails.Count);
            if (request is null ||
                !SetWindowPos(surface.Handle, HWND_TOPMOST, left, top, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW))
            {
                Dispose();
                return;
            }
            lastRequest = request;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private readonly List<IntPtr> thumbnails = [];

    private static IntPtr PassThrough(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0084) { handled = true; return new IntPtr(-1); } // WM_NCHITTEST / HTTRANSPARENT
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var thumbnail in thumbnails) DwmUnregisterThumbnail(thumbnail);
        thumbnails.Clear();
        surface?.Dispose();
        surface = null;
        lastRequest = null;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    internal static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    internal static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
}
