using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WindowScatter;

internal static class NativeRegion
{
    internal static nint Rectangle(int l, int t, int r, int b)
    {
        var handle = CreateRectRgn(l, t, r, b);
        return handle != 0 ? handle : throw new Win32Exception("Could not create a preview region.");
    }

    internal static void Combine(nint region, int l, int t, int r, int b, bool exclude)
    {
        var rect = Rectangle(l, t, r, b);
        try
        {
            if (CombineRgn(region, region, rect, exclude ? 4 : 2) == 0) // RGN_DIFF / RGN_OR
                throw new Win32Exception("Could not clip a preview region.");
        }
        finally { Release(rect); }
    }

    internal static void Apply(nint hwnd, ref nint region)
    {
        if (SetWindowRgn(hwnd, region, true) == 0) throw new Win32Exception("Could not apply a preview region.");
        region = 0; // Ownership passed to Windows.
    }

    internal static void Release(nint region)
    {
        if (region != 0 && !DeleteObject(region)) System.Diagnostics.Trace.TraceWarning("Could not release a preview region.");
    }

    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint destination, nint first, nint second, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
}
