using System.Runtime.InteropServices;
using System.Text;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal sealed class DesktopToggle
    {
        public bool RestorePending { get; private set; }
        internal int Revision { get; private set; }
        internal bool InFlight { get; private set; }
        internal enum Focus { Unknown, Desktop, Application }

        internal void ForgetRestore()
        {
            if (!RestorePending) return;
            RestorePending = false;
            Revision++;
        }

        internal bool IsExplicitRestore(Focus focus) => focus == Focus.Desktop || focus == Focus.Unknown && RestorePending;

        internal bool CanCompleteRestore(int revision, WindowActivationTarget origin, WindowActivationTarget current, Focus focus) =>
            RestorePending && Revision == revision && origin.Handle != IntPtr.Zero && origin.ThreadId != 0 &&
            origin.ProcessId != 0 && current == origin && focus == Focus.Desktop;

        internal void ObservePassedStroke(OverviewShortcutEvent input, int key, bool down, bool injected, bool recording)
        {
            if (!input.Suppress && !injected && !recording && down && key == 'D' && input.Modifiers == OverviewHotkey.Win)
                ForgetRestore();
        }

        internal DesktopShortcutRoute Route(bool secondary, Focus focus)
        {
            if (InFlight) return DesktopShortcutRoute.PassThrough;
            if (!RestorePending) return DesktopShortcutRoute.Overview;
            if (focus == Focus.Application)
            {
                ForgetRestore();
                return DesktopShortcutRoute.Overview;
            }
            return focus == Focus.Desktop && !secondary ? DesktopShortcutRoute.Restore : DesktopShortcutRoute.PassThrough;
        }

        // A taskbar, popup, unknown Shell surface or missing foreground is not proof of Show Desktop.
        internal static Focus ReadFocus(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero || GetForegroundWindow() != foreground) return Focus.Unknown;
            IntPtr shell = GetShellWindow(), root = GetAncestor(foreground, GA_ROOT);
            if (root == IntPtr.Zero || shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out uint shellPid) == 0 ||
                GetWindowThreadProcessId(root, out uint pid) == 0) return Focus.Unknown;
            Focus focus;
            if (root == shell) focus = Focus.Desktop;
            else
            {
                var name = new StringBuilder(64);
                if (GetClassName(root, name, name.Capacity) == 0) return Focus.Unknown;
                focus = name.ToString() switch
                {
                    "WorkerW" when pid == shellPid && FindWindowExW(root, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero => Focus.Desktop,
                    "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32768" or "tooltips_class32" => Focus.Unknown,
                    "CabinetWClass" or "ExploreWClass" when IsWindowVisible(root) && IsWindowEnabled(root) => Focus.Application,
                    _ when pid != shellPid && IsWindowVisible(root) && IsWindowEnabled(root) && IsApplicationStyle(root) => Focus.Application,
                    _ => Focus.Unknown
                };
            }
            return GetForegroundWindow() == foreground ? focus : Focus.Unknown;
        }

        private static bool IsApplicationStyle(IntPtr root)
        {
            int style = GetWindowLong(root, GWL_EXSTYLE);
            return (style != 0 || Marshal.GetLastWin32Error() == 0) && (style & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) == 0;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string? windowName);

        public bool CompleteOverviewExit(Action prepare, Action hide, Action toggle, Action queueCleanup)
        {
            try
            {
                prepare();
                hide();
                return TryToggle(toggle, restoring: false);
            }
            finally
            {
                queueCleanup();
            }
        }

        internal bool TryToggle(Action toggle, bool restoring)
        {
            if (InFlight) return false;
            InFlight = true;
            try
            {
                toggle();
                RestorePending = !restoring;
                Revision++;
                return true;
            }
            catch (COMException ex)
            {
                System.Diagnostics.Trace.TraceError($"Shell ToggleDesktop failed: {ex}");
                return false;
            }
            finally { InFlight = false; }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public static void ToggleShell() => ToggleShell(null);

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal static void ToggleShell(Func<bool>? stillValid)
        {
            Type shellType = Type.GetTypeFromCLSID(new Guid("13709620-C279-11CE-A49E-444553540000"), throwOnError: true)!;
            object shell = Activator.CreateInstance(shellType)
                ?? throw new COMException("Shell.Application could not be created.");
            try
            {
                // COM activation can pump messages. Never apply a queued restore to a new foreground.
                if (stillValid?.Invoke() == false) throw new OperationCanceledException("Desktop restore context changed.");
                ((dynamic)shell).ToggleDesktop();
            }
            finally
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }
}
