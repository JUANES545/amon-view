using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal enum DesktopIconSurface { Unavailable, Draw, Native }

    internal class DesktopCaptureManager
    {
        private readonly Window owner;
        private IntPtr desktopThumbnail = IntPtr.Zero;
        private IntPtr desktopSource = IntPtr.Zero;

        private RECT currentMonitorBounds;

        public DesktopCaptureManager(Window owner) => this.owner = owner;

        public void SetMonitorBounds(int left, int top, int width, int height)
        {
            currentMonitorBounds = new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
        }

        public bool TryCaptureDesktop(IntPtr desktopHandle)
        {
            owner.Dispatcher.VerifyAccess();
            var helper = new WindowInteropHelper(owner);
            IntPtr ownerHwnd = helper.Handle;
            if (ownerHwnd == IntPtr.Zero || desktopHandle == IntPtr.Zero) return false;
            Cleanup();

            int result = DwmRegisterThumbnail(ownerHwnd, desktopHandle, out desktopThumbnail);
            if (result < 0 || desktopThumbnail == IntPtr.Zero)
            {
                System.Diagnostics.Trace.TraceWarning($"Could not register the desktop backdrop: 0x{result:X8}.");
                Cleanup();
                return false;
            }

            desktopSource = desktopHandle;
            int sizeResult = DwmQueryThumbnailSourceSize(desktopThumbnail, out SIZE sourceSize);
            if (sizeResult < 0 || sourceSize.cx <= 0 || sourceSize.cy <= 0 || !UpdateDesktopThumbnail())
            {
                System.Diagnostics.Trace.TraceWarning($"Could not prepare the desktop backdrop: 0x{sizeResult:X8}.");
                Cleanup();
                return false;
            }

            return true;
        }

        public bool UpdateDesktopThumbnail(byte opacity = 255)
        {
            if (desktopThumbnail == IntPtr.Zero || desktopSource == IntPtr.Zero) return false;

            if (!GetWindowRect(desktopSource, out RECT sourceBounds))
            {
                System.Diagnostics.Trace.TraceError($"GetWindowRect for desktop source failed: {Marshal.GetLastWin32Error()}");
                return false;
            }

            // Both rectangles are physical pixels; rcSource is local to WorkerW/Progman.
            return DesktopThumbnail.TryUpdate(desktopThumbnail, currentMonitorBounds, sourceBounds,
                opacity, DwmUpdateThumbnailProperties);
        }

        public void Cleanup()
        {
            if (desktopThumbnail != IntPtr.Zero)
            {
                DwmUnregisterThumbnail(desktopThumbnail);
                desktopThumbnail = IntPtr.Zero;
            }
            desktopSource = IntPtr.Zero;
        }

        internal (Source Source, RECT Crop)? CardBackground()
        {
            var source = CurrentDesktopSource();
            if (desktopThumbnail == 0 || source.Handle != desktopSource || !source.IsAvailable ||
                !CurrentVirtualDesktop.IsEligibleCardSource(new(source.Handle, source.Thread, source.Process)) ||
                !GetWindowRect(source.Handle, out var r) || currentMonitorBounds.Left < r.Left ||
                currentMonitorBounds.Top < r.Top || currentMonitorBounds.Right > r.Right || currentMonitorBounds.Bottom > r.Bottom ||
                DwmQueryThumbnailSourceSize(desktopThumbnail, out var size) != 0 ||
                size.cx != r.Right - r.Left || size.cy != r.Bottom - r.Top) return null;
            return (source, new RECT { Left = currentMonitorBounds.Left - r.Left, Top = currentMonitorBounds.Top - r.Top,
                Right = currentMonitorBounds.Right - r.Left, Bottom = currentMonitorBounds.Bottom - r.Top });
        }

        internal DesktopIconSurface IconSurface(DesktopIconSource source)
        {
            if (desktopThumbnail == 0) return DesktopIconSurface.Draw;
            if (!source.IsVisible || !IsWindowVisible(desktopSource) ||
                GetWindowThreadProcessId(desktopSource, out uint pid) == 0 || pid != source.Process ||
                !GetWindowRect(desktopSource, out var bounds) ||
                currentMonitorBounds.Left < bounds.Left || currentMonitorBounds.Top < bounds.Top ||
                currentMonitorBounds.Right > bounds.Right || currentMonitorBounds.Bottom > bounds.Bottom ||
                DwmQueryThumbnailSourceSize(desktopThumbnail, out var size) < 0 || size.cx <= 0 || size.cy <= 0)
                return DesktopIconSurface.Unavailable;

            if (GetAncestor(source.View, GA_ROOT) == desktopSource &&
                FindWindowEx(desktopSource, 0, "SHELLDLL_DefView", null) == source.View &&
                FindWindowEx(source.View, 0, "SysListView32", null) == source.List &&
                source.Origin == new IconPoint(bounds.Left, bounds.Top) &&
                source.Extent == new IconPoint(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top))
                return DesktopIconSurface.Native;

            // A separate Explorer WorkerW behind the view contains wallpaper only.
            var root = GetAncestor(source.View, GA_ROOT);
            return root != 0 && root != desktopSource &&
                FindWindowEx(0, root, "WorkerW", null) == desktopSource &&
                FindWindowEx(desktopSource, 0, "SHELLDLL_DefView", null) == 0
                ? DesktopIconSurface.Draw : DesktopIconSurface.Unavailable;
        }

        internal readonly record struct Source(IntPtr Handle, uint Process, uint Thread)
        {
            internal bool IsAvailable => Handle != IntPtr.Zero && Thread != 0 &&
                GetWindowThreadProcessId(Handle, out uint pid) == Thread && pid == Process;
        }

        internal static Source CurrentDesktopSource()
        {
            var shell = GetShellWindow();
            uint thread = GetWindowThreadProcessId(shell, out uint process);
            if (shell == 0 || thread == 0) return default;
            var view = FindWindowEx(shell, 0, "SHELLDLL_DefView", null);
            if (view != 0 && IsWindowVisible(shell))
                return new(shell, process, thread);
            return default;
        }

        public static Source FindDesktopSource()
        {
            // On Windows 11 the wallpaper WorkerW can be a child alongside DefView.
            // Only the top-level Shell window can be a DWM thumbnail source.
            var current = CurrentDesktopSource();
            if (current.IsAvailable) return current;
            IntPtr workerW = IntPtr.Zero;
            IntPtr progman = GetShellWindow();
            if (progman == IntPtr.Zero || GetWindowThreadProcessId(progman, out uint shellProcess) == 0) return default;
            EnumWindows((hwnd, lParam) =>
            {
                if (GetWindowThreadProcessId(hwnd, out uint owner) == 0 || owner != shellProcess) return true;
                IntPtr shellViewWin = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellViewWin != IntPtr.Zero)
                {
                    var candidate = FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                    if (candidate != 0 && GetWindowThreadProcessId(candidate, out uint pid) != 0 && pid == shellProcess &&
                        IsWindowVisible(candidate) && FindWindowEx(candidate, 0, "SHELLDLL_DefView", null) == 0)
                        workerW = candidate;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            IntPtr handle = workerW != IntPtr.Zero ? workerW : progman;
            uint thread = GetWindowThreadProcessId(handle, out uint pid);
            return new(handle, pid, thread);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
    }
}
