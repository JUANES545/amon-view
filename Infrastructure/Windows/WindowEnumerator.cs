using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal partial class WindowEnumerator
    {
        private const int MAX_WINDOWS = 20;

        private readonly Func<IntPtr, bool> isOwnWindow;
        internal bool LastScanComplete { get; private set; }

        public WindowEnumerator(IntPtr ownerWindowHandle, IntPtr chromeWindowHandle)
        {
            isOwnWindow = h => h == ownerWindowHandle || h == chromeWindowHandle;
        }

        public WindowEnumerator(Func<IntPtr, bool> isOwnWindow) => this.isOwnWindow = isOwnWindow;

        public List<WindowInfo> EnumerateVisibleWindows(MonitorHelper.MonitorBounds targetMonitor) =>
            EnumerateVisibleWindows(targetMonitor, MonitorHelper.GetMonitors());

        public List<WindowInfo> EnumerateVisibleWindows(MonitorHelper.MonitorBounds targetMonitor,
            IReadOnlyList<MonitorHelper.MonitorBounds> monitors) =>
            EnumerateByMonitor(monitors, showMinimizedWindows: false).GetValueOrDefault(targetMonitor.Handle) ?? new();

        public Dictionary<IntPtr, List<WindowInfo>> EnumerateByMonitor(IReadOnlyList<MonitorHelper.MonitorBounds> monitors,
            AppExposeRequest? request = null, bool showMinimizedWindows = true,
            IReadOnlyList<MonitorHelper.MonitorBounds>? visibleMonitors = null, bool showMinimizedInOverview = false,
            IReadOnlyDictionary<WindowActivationTarget, string?>? knownApplicationNames = null)
        {
            visibleMonitors ??= monitors;
            LastScanComplete = true;
            bool includeMinimized = request == null ? showMinimizedInOverview : showMinimizedWindows;
            var windows = new List<(IntPtr Monitor, WindowInfo Window)>();

#if ENUMERATION_DIAGNOSTICS
            var diagnostics = new WindowEnumerationDiagnostics();
#elif RUST_HYBRID_UI
            const WindowEnumerationDiagnostics? diagnostics = null;
#endif
#if RUST_HYBRID_UI
            ReadPersonalWindows(windows, monitors, request, includeMinimized, diagnostics);
#else
            bool enumerationSucceeded = EnumWindows((h, l) =>
            {
                try
                {
                    if (isOwnWindow(h) || !IsWindowVisible(h))
                        return true;
                    uint thread = GetWindowThreadProcessId(h, out uint process);
                    if (thread == 0 || process == 0) { LastScanComplete = false; return true; }
                    bool minimized = IsIconic(h);
                    if (minimized && !includeMinimized) return true;

                    int extendedStyle = GetWindowLong(h, GWL_EXSTYLE);
                    if (extendedStyle == 0 && Marshal.GetLastWin32Error() != 0)
                    {
                        System.Diagnostics.Trace.TraceWarning("Could not read a window's extended styles during enumeration.");
                        LastScanComplete = false;
                        request?.RecordUnavailableWindow();
                        return true;
                    }
                    if (!WindowSurfacePolicy.IsEligible(unchecked((uint)extendedStyle)))
                        return true;

                    // Suspended UWP apps and other ghost windows report visible
                    // but are cloaked by DWM - never actually on screen (#9).
                    if (IsCloaked(h))
                        return true;
                    string? title = ReadOverviewTitle(h, minimized, request);
                    if (title == null) return true;

                    var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                    if (!GetWindowPlacement(h, ref placement))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "GetWindowPlacement failed.");
                    IntPtr monitor = IntPtr.Zero;
                    RECT rect = placement.rcNormalPosition;
                    if (minimized)
                    {
                        monitor = MonitorFromWindow(h, 2); // Last normal placement, not the iconic (-32000) rectangle.
                    }
                    else
                    {
                        if (!GetWindowRect(h, out rect))
                            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "GetWindowRect failed.");
                        int frameResult = DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var dwmRect, Marshal.SizeOf<RECT>());
                        if (frameResult >= 0)
                            rect = dwmRect;
                        else
                            WarnFrameFallback(h, frameResult);
                    }
                    AddDiscoveredWindow(windows, monitors, new(h, thread, process), title, minimized, monitor, rect,
                        minimized ? (placement.flags & 2) != 0 : placement.showCmd == SW_SHOWMAXIMIZED,
                        unchecked((uint)extendedStyle));
                }
                catch (Exception ex)
                {
                    RecordWindowFailure(h, ex, request);
                }
#if ENUMERATION_DIAGNOSTICS
                finally { diagnostics.Capture(h); }
#endif

                return true;
            }, IntPtr.Zero);
            if (!enumerationSucceeded)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not enumerate windows.");
#endif

            var grouped = GroupByMonitor(windows, visibleMonitors, request, showMinimizedWindows, showMinimizedInOverview);
            var applicationNames = new Dictionary<uint, string?>();
            foreach (var window in grouped.Values.SelectMany(group => group))
            {
                uint process = window.Identity.ProcessId;
                if (GetWindowThreadProcessId(window.Handle, out uint liveProcess) != window.Identity.ThreadId ||
                    liveProcess != process) continue;
                if (knownApplicationNames != null && knownApplicationNames.TryGetValue(window.Identity, out var knownName))
                {
                    window.ApplicationName = knownName;
                    continue;
                }
                if (!applicationNames.TryGetValue(process, out string? name))
                    applicationNames[process] = name = ApplicationIdentityReader.ReadApplicationName(process);
                window.ApplicationName = name;
            }

#if ENUMERATION_DIAGNOSTICS
            diagnostics.Write(System.IO.Path.Combine(AppContext.BaseDirectory, WindowEnumerationDiagnostics.FileName),
                grouped.Values.SelectMany(w => w).Select(w => w.Handle).ToList(), true);
#endif
            return grouped;
        }

        private string? ReadOverviewTitle(IntPtr h, bool minimized, AppExposeRequest? request)
        {
            if (minimized && request == null)
            {
                bool? current = CurrentVirtualDesktop.ReadMembership(h);
                if (current == null) LastScanComplete = false;
                if (current != true) return null;
            }
            var title = EligibleTitle(h, out bool failed);
            if (failed) LastScanComplete = false;
            return title;
        }

        internal static string? EligibleTitle(IntPtr h, out bool failed)
        {
            int len = GetWindowTextLength(h);
            failed = len == 0 && Marshal.GetLastWin32Error() != 0;
            if (len == 0) return null;
            var sb = new StringBuilder(len + 1);
            failed = GetWindowText(h, sb, sb.Capacity) == 0 && Marshal.GetLastWin32Error() != 0;
            string title = sb.ToString();
            return string.IsNullOrWhiteSpace(title) || IsExcludedWindow(title) ? null : title;
        }

        private void AddDiscoveredWindow(List<(IntPtr Monitor, WindowInfo Window)> windows,
            IReadOnlyList<MonitorHelper.MonitorBounds> monitors, WindowActivationTarget identity, string title,
            bool minimized, IntPtr lastMonitor, RECT rect, bool maximized, uint style)
        {
            var source = minimized ? monitors.FirstOrDefault(m => m.Handle == lastMonitor)
                : MonitorHelper.FindWindowMonitor(rect, monitors);
            if (source == null)
            {
                if (minimized) LastScanComplete = false;
                return;
            }
            var window = minimized
                ? CreateMinimizedWindowInfo(identity.Handle, title, rect, maximized, style, source)
                : CreateWindowInfo(identity.Handle, title, false, rect, maximized, style, source, monitors);
            if (window != null && GetWindowThreadProcessId(identity.Handle, out uint pid) == identity.ThreadId &&
                pid == identity.ProcessId)
            {
                window.Identity = identity;
                windows.Add((source.Handle, window));
            }
            else if (window != null) LastScanComplete = false;
        }

        private static void WarnFrameFallback(IntPtr h, int error) => System.Diagnostics.Trace.TraceWarning(
            $"Frame bounds unavailable for HWND 0x{h.ToInt64():X}: 0x{error:X8}; using GetWindowRect.");

        private void RecordWindowFailure(IntPtr h, Exception ex, AppExposeRequest? request)
        {
            LastScanComplete = false;
            int error = ex is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : ex.HResult;
            System.Diagnostics.Trace.TraceWarning($"Window metadata failed for HWND 0x{h.ToInt64():X}: {ex.GetType().Name}, code 0x{error:X8}, {ex.Message}");
            request?.RecordUnavailableWindow();
        }

        internal static Dictionary<IntPtr, List<WindowInfo>> GroupByMonitor(
            IEnumerable<(IntPtr Monitor, WindowInfo Window)> windows,
            IReadOnlyList<MonitorHelper.MonitorBounds> monitors, AppExposeRequest? request = null,
            bool showMinimizedWindows = true, bool showMinimizedInOverview = false)
        {
            bool includeMinimized = request == null ? showMinimizedInOverview : showMinimizedWindows;
            var grouped = monitors.ToDictionary(m => m.Handle, _ => new List<WindowInfo>());
            foreach (var item in windows)
            {
                if (grouped.TryGetValue(item.Monitor, out var group))
                {
                    if (item.Window.WasMinimized && !includeMinimized) continue;
                    if (request != null && !request.Includes(item.Window.Identity)) continue;
                    if (group.Count < MAX_WINDOWS) group.Add(item.Window);
                    else request?.RecordWindowOverLimit();
                }
            }
            return grouped;
        }

        internal static WindowInfo? CreateWindowInfo(IntPtr handle, string title, bool minimized,
            RECT rect, bool maximized, uint style, MonitorHelper.MonitorBounds target,
            IReadOnlyList<MonitorHelper.MonitorBounds> monitors)
        {
            if (minimized || !WindowSurfacePolicy.IsEligible(style)) return null;
            var source = MonitorHelper.FindWindowMonitor(rect, monitors);
            if (source == null || source.Handle != target.Handle) return null;
            if ((long)rect.Right - rect.Left < 100 || (long)rect.Bottom - rect.Top < 100) return null;
            return new WindowInfo
            {
                Handle = handle, Title = title, WasMaximized = maximized,
                OriginalRect = new PhysicalWindowRect
                {
                    Left = rect.Left - target.Left, Right = rect.Right - target.Left,
                    Top = rect.Top - target.Top, Bottom = rect.Bottom - target.Top
                }
            };
        }

        internal static WindowInfo? CreateMinimizedWindowInfo(IntPtr handle, string title,
            WINDOWPLACEMENT placement, uint style, MonitorHelper.MonitorBounds monitor) =>
            CreateMinimizedWindowInfo(handle, title, placement.rcNormalPosition, (placement.flags & 2) != 0, style, monitor);

        private static WindowInfo? CreateMinimizedWindowInfo(IntPtr handle, string title,
            RECT normal, bool maximized, uint style, MonitorHelper.MonitorBounds monitor)
        {
            if (!WindowSurfacePolicy.IsEligible(style)) return null;
            var rect = WindowTransfer.FromWorkspace(normal, monitor, style);
            return new WindowInfo
            {
                Handle = handle, Title = title, WasMinimized = true,
                WasMaximized = maximized,
                OriginalRect = new PhysicalWindowRect
                {
                    Left = rect.Left - monitor.Left, Right = rect.Right - monitor.Left,
                    Top = rect.Top - monitor.Top, Bottom = rect.Bottom - monitor.Top
                }
            };
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        public List<WindowInfo> EnumerateVisibleWindows()
        {
            return EnumerateVisibleWindows(MonitorHelper.GetPrimaryMonitor());
        }

        private static bool IsExcludedWindow(string title)
        {
            var lower = title.ToLower();
            return lower.Contains("window scatter") ||
                    lower.Contains("program manager") ||
                    lower.Contains("microsoft text input") ||
                    lower.Contains("windows input") ||
                    lower.Contains("nvidia geforce") ||
                    title == "Default IME" ||
                    title == "MSCTFIME UI" ||
                    title == "GDI+ Window";
        }

        private static bool IsCloaked(IntPtr h)
        {
            int result = DwmGetWindowAttributeInt(h, DWMWA_CLOAKED, out int cloaked, sizeof(int));
            if (result < 0) throw new COMException("Could not read window cloaking state.", result);
            return cloaked != 0;
        }
    }
}
