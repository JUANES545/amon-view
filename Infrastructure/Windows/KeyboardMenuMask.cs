using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal static class KeyboardMenuMask
    {
        // A registered open never masks input. Legacy Win/Alt overrides may mask only at our integrity or lower.
        internal static bool CanMaskForeground()
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0 || GetWindowThreadProcessId(hwnd, out uint pid) == 0) return false;
            if (pid == (uint)Environment.ProcessId) return true;
            return AtOrBelowOwnIntegrity(pid) && GetForegroundWindow() == hwnd &&
                GetWindowThreadProcessId(hwnd, out uint current) != 0 && current == pid;
        }

        internal static bool AtOrBelowOwnIntegrity(uint pid) => HigherIntegrity(pid) == false;

        internal static bool? HigherIntegrity(uint pid)
        {
            using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            return !process.IsInvalid && Integrity(process.DangerousGetHandle()) is { } target &&
                OwnIntegrity.Value is { } own ? target > own : null;
        }

        private static readonly Lazy<int?> OwnIntegrity = new(() => Integrity(-1));
        private static int? Integrity(nint process)
        {
            if (!OperatingSystem.IsWindows()) return null;
            if (!OpenProcessToken(process, 8, out var token)) return null; // TOKEN_QUERY
            using (token)
            {
                const int integrityLevel = 25;
                GetTokenInformation(token, integrityLevel, 0, 0, out int size);
                if (size <= IntPtr.Size || size > 1024) return null;
                nint buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, integrityLevel, buffer, size, out _)) return null;
                    nint sid = Marshal.ReadIntPtr(buffer);
                    return new System.Security.Principal.SecurityIdentifier(sid).Value.Split('-') is ["S", "1", "16", var rid] &&
                        int.TryParse(rid, out int value) ? value : null;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, nint buffer, int length, out int needed);
        internal delegate uint SendInputEvents(uint count, INPUT[] inputs, int size);
        internal static bool IsDragShortcut(OverviewShortcutEvent input, OverviewHotkey? normal) =>
            input.Suppress && input.Activate && !input.AppExpose && input.MaskMenus &&
            (input.Modifiers & OverviewHotkey.Win) != 0 && normal?.Modifiers == input.Modifiers;

        public static bool TrySend(SendInputEvents send)
        {
            // An unassigned key masks Win/Alt menus without releasing held modifiers.
            // https://www.autohotkey.com/docs/v2/lib/A_MenuMaskKey.htm
            const ushort maskKey = 0xE8;
            var inputs = new[]
            {
                new INPUT { type = 1, data = new INPUTUNION { keyboard = new KEYBDINPUT { virtualKey = maskKey } } },
                new INPUT { type = 1, data = new INPUTUNION { keyboard = new KEYBDINPUT { virtualKey = maskKey, flags = KEYEVENTF_KEYUP } } }
            };
            int size = Marshal.SizeOf<INPUT>();
            uint sent = send((uint)inputs.Length, inputs, size);
            if (sent == inputs.Length) return true;

            System.Diagnostics.Trace.TraceError($"Menu mask SendInput inserted {sent}/2 events; error {Marshal.GetLastWin32Error()}.");
            if (sent == 1 && send(1, new[] { inputs[1] }, size) != 1)
                System.Diagnostics.Trace.TraceError($"Menu mask key release failed: {Marshal.GetLastWin32Error()}.");
            return false;
        }
    }
}
