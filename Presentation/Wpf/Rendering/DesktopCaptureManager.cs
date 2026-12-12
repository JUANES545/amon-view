using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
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

        internal readonly record struct Source(IntPtr Handle, uint Process, uint Thread)
        {
            internal bool IsAvailable => Handle != IntPtr.Zero && Thread != 0 &&
                GetWindowThreadProcessId(Handle, out uint pid) == Thread && pid == Process;
        }

        public static Source FindDesktopSource()
        {
            IntPtr workerW = IntPtr.Zero;
            IntPtr progman = FindWindow("Progman", null);

            if (progman == IntPtr.Zero) return default;

            if (SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 1000, out _) == IntPtr.Zero)
                System.Diagnostics.Trace.TraceWarning("Explorer did not answer the desktop backdrop request.");

            EnumWindows((hwnd, lParam) =>
            {
                IntPtr shellViewWin = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellViewWin != IntPtr.Zero)
                {
                    workerW = FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                }
                return true;
            }, IntPtr.Zero);

            IntPtr handle = workerW != IntPtr.Zero ? workerW : progman;
            uint thread = GetWindowThreadProcessId(handle, out uint pid);
            return new(handle, pid, thread);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
    }
}
