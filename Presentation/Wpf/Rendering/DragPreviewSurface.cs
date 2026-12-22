#if AMON_PRODUCTION
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

// A thumbnail registered on the main host sits behind both chrome and the desktop cards.
internal sealed class DragPreviewSurface : IDisposable
{
    private readonly HwndSource source;
    private readonly WindowActivationTarget window;
    private readonly List<DwmDragPreview> pieces = [];
    private bool visible, clipped;
    internal nint Handle => source.Handle;

    internal DragPreviewSurface(nint owner, WindowActivationTarget window)
    {
        this.window = window;
        source = new HwndSource(new HwndSourceParameters("Amon View drag")
        {
            ParentWindow = owner, WindowStyle = unchecked((int)WS_POPUP),
            ExtendedWindowStyle = WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT_CLICKTHROUGH,
            Width = 1, Height = 1
        });
        source.AddHook(DesktopCardSurface.PassThrough);
    }

    internal DragPreviewFragment? Place(DragPreviewFragment? fragment, PhysicalWindowRect monitor,
        VirtualDesktopStrip? strip)
    {
        if (fragment is not { } f)
        {
            if (visible) ShowWindow(Handle, SW_HIDE);
            visible = false;
            return null;
        }
        var r = f.Destination;
        int x = monitor.Left + r.Left, y = monitor.Top + r.Top, w = r.Right - r.Left, h = r.Bottom - r.Top;
        var area = new Rect(x, y, w, h);
        PhysicalWindowRect full = new() { Right = w, Bottom = h };
        IEnumerable<PhysicalWindowRect>? parts = null;
        nint region = 0;
        try
        {
            if (strip is { IsVisible: true } && area.IntersectsWith(new Rect(strip.PointToScreen(new()),
                strip.PointToScreen(new(strip.ActualWidth, strip.ActualHeight)))))
            {
                foreach (var close in strip.CloseBounds())
                {
                    if (!area.IntersectsWith(close)) continue;
                    if (region == 0) region = NativeRegion.Rectangle(0, 0, w, h);
                    var hole = new PhysicalWindowRect { Left = (int)Math.Floor(close.Left) - x, Top = (int)Math.Floor(close.Top) - y,
                        Right = (int)Math.Ceiling(close.Right) - x, Bottom = (int)Math.Ceiling(close.Bottom) - y };
                    NativeRegion.Combine(region, hole.Left, hole.Top, hole.Right, hole.Bottom, exclude: true);
                    parts = (parts ?? [full]).SelectMany(p => DesktopCardGeometry.Except(p, hole));
                }
            }
            if (region != 0 || clipped)
            {
                clipped = region != 0;
                NativeRegion.Apply(Handle, ref region);
            }
        }
        finally { NativeRegion.Release(region); }
        if (!SetWindowPos(Handle, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not position the dragged preview.");
        visible = true;
        if (parts == null && pieces.Count == 0) return new(full, f.Source);
        int used = 0;
        DragPreviewFragment? first = null;
        foreach (var part in parts ?? [full])
        {
            var crop = DesktopCardGeometry.Map(part, full, f.Source);
            if (crop.Right <= crop.Left || crop.Bottom <= crop.Top) continue;
            if (first == null) { first = new(part, crop); continue; }
            if (used == pieces.Count) pieces.Add(new(Handle, window));
            pieces[used++].ApplyFragment(new(part, crop));
        }
        while (used < pieces.Count) pieces[used++].ApplyFragment(null);
        return first;
    }

    public void Dispose()
    {
        foreach (var piece in pieces) piece.Dispose();
        pieces.Clear();
        source.Dispose();
    }
}
#endif
