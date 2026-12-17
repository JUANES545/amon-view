using static WindowScatter.ModifierKeyCodes;

namespace WindowScatter
{
    internal readonly record struct OverviewShortcutEvent(bool Suppress, bool Activate, bool AppExpose,
        int Modifiers, WindowActivationTarget Foreground, WindowActivationTarget ApplicationWindow = default,
        string? CaptureError = null, bool MaskMenus = false, bool AltTab = false, bool WinTab = false,
        bool RestoreDesktop = false);

    internal sealed class OverviewShortcutInput
    {
        private readonly KeyboardModifierState modifiers = new(), recordingModifiers = new();
        private readonly ScatterInteraction interaction;
        private readonly Func<WindowActivationTarget> captureForeground;
        private readonly Func<WindowActivationTarget> capturePointerWindow;
        private bool wasRecording;
        private readonly HashSet<int> pressedKeys = new(), suppressedKeys = new();
        // Negative means the physical up has reached the hook, not necessarily GetAsyncKeyState yet.
        private int carryArrow;
        internal int CarryArrow => Math.Max(0, Volatile.Read(ref carryArrow));
        internal bool ReleasingCarryArrow(int key) => Volatile.Read(ref carryArrow) == -key;
        internal void EndCarry() => Volatile.Write(ref carryArrow, 0);

        public OverviewShortcutInput(ScatterInteraction interaction, Func<WindowActivationTarget> captureForeground,
            Func<WindowActivationTarget> capturePointerWindow)
        {
            this.interaction = interaction;
            this.captureForeground = captureForeground;
            this.capturePointerWindow = capturePointerWindow;
        }

        public void Reset()
        {
            interaction.ActivationKeyUp();
        }

        internal void DrainHeldKey(int key) => pressedKeys.Add(key);

        internal static bool IsExactSystemTab(OverviewHotkey chord, Func<int, bool> held) =>
            !held(VK_CONTROL) && held(VK_SHIFT) == chord.HasShift &&
            (chord.IsWinTabChord ? (held(VK_LWIN) || held(VK_RWIN)) && !held(VK_MENU) :
                chord.IsAltTabChord && held(VK_LMENU) && !held(VK_RMENU) && !held(VK_LWIN) && !held(VK_RWIN));

        public OverviewShortcutEvent Process(int key, bool down, bool recording, OverviewHotkeys? bindings,
            bool injected = false, Func<OverviewHotkey, bool, bool>? canUseSystemTab = null,
            Func<bool>? maskWinTab = null, Func<bool, WindowActivationTarget, DesktopShortcutRoute>? desktopRoute = null,
            Func<bool>? registeredOpening = null, Action<bool>? observed = null, Func<OverviewHotkey, bool, bool>? hookAllowed = null,
            Func<DesktopHopDirection, bool>? carry = null, Func<bool>? cancelCarry = null)
        {
            // Injected input passes through; it must not release or latch a physical shortcut.
            if (injected) return new(false, false, false, modifiers.Modifiers, default);
            if (key is 0x25 or 0x27)
            {
                if (down) Interlocked.CompareExchange(ref carryArrow, 0, -key);
                else Interlocked.CompareExchange(ref carryArrow, -key, key);
            }
            if (recording)
            {
                if (!wasRecording) recordingModifiers.Clear();
                modifiers.Clear();
                wasRecording = true;
                recordingModifiers.Update(key, down);
                bool suppress = down ? suppressedKeys.Contains(key) : suppressedKeys.Remove(key);
                if (down) pressedKeys.Add(key);
                else pressedKeys.Remove(key);
                Reset();
                return new(suppress, false, false, recordingModifiers.Modifiers, default);
            }
            if (wasRecording)
            {
                wasRecording = false;
                recordingModifiers.Clear();
                modifiers.Clear();
                Reset();
            }
            modifiers.Update(key, down);
            if (!down)
            {
                pressedKeys.Remove(key);
                return new(suppressedKeys.Remove(key), false, false, modifiers.Modifiers, default);
            }
            if (!pressedKeys.Add(key))
                return new(suppressedKeys.Contains(key), false, false, modifiers.Modifiers, default);
            var chord = new OverviewHotkey(modifiers.Modifiers, key);
            bool normal = bindings?.Normal == chord;
            bool app = bindings?.AppExpose == chord;
            if (!normal && !app && (key == 0x1B && cancelCarry?.Invoke() == true ||
                modifiers.Modifiers == 0x09 && key is 0x25 or 0x27 &&
                carry?.Invoke(key == 0x25 ? DesktopHopDirection.Left : DesktopHopDirection.Right) == true))
            {
                if (key is 0x25 or 0x27) Volatile.Write(ref carryArrow, key);
                suppressedKeys.Add(key);
                return new(true, false, false, modifiers.Modifiers, default);
            }
            if (normal || app) observed?.Invoke(app);
            if (normal && bindings!.NormalRegistered && registeredOpening?.Invoke() == true)
                return new(false, false, false, modifiers.Modifiers, default);
            if ((normal || app) && hookAllowed?.Invoke(chord, app) == false)
                return new(false, false, false, modifiers.Modifiers, default);
            bool systemTab = chord.IsSystemTab;
            if ((!normal && !app) || systemTab && canUseSystemTab?.Invoke(chord, app) != true)
                return new(false, false, false, modifiers.Modifiers, default);
            bool winTab = chord.IsWinTabChord;
            bool altTab = chord.IsAltTabChord;
            bool activate = true;
            // Capture in the hook, before its caller can schedule or activate an overlay.
            bool opening = activate && !interaction.IsOpen;
            var foreground = opening ? captureForeground() : default;
            var route = desktopRoute?.Invoke(app, foreground) ?? DesktopShortcutRoute.Overview;
            if (route == DesktopShortcutRoute.PassThrough || route == DesktopShortcutRoute.Restore &&
                (!opening || app || foreground.Handle == IntPtr.Zero || foreground.ThreadId == 0 || foreground.ProcessId == 0))
                return new(false, false, false, modifiers.Modifiers, default);
            WindowActivationTarget applicationWindow = default;
            string? captureError = null;
            if (opening && app)
            {
                try
                {
                    applicationWindow = capturePointerWindow();
                    if (applicationWindow == default) activate = false;
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException ||
                    ex is InvalidOperationException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    captureError = ex.Message;
                }
            }
            if (systemTab && opening && app && (!activate || captureError != null ||
                interaction.IsOwnWindow(applicationWindow.Handle) || applicationWindow.ProcessId == (uint)Environment.ProcessId))
            {
                if (captureError != null)
                    System.Diagnostics.Trace.TraceWarning($"App Expose could not capture the window under the pointer: {captureError}");
                return new(false, false, false, modifiers.Modifiers, default);
            }
            // If Windows rejects the mask, pass through the whole stroke.
            if (winTab && maskWinTab?.Invoke() != true)
                return new(false, false, false, modifiers.Modifiers, default);
            suppressedKeys.Add(key);
            return new(true, activate, app, modifiers.Modifiers, foreground, applicationWindow,
                captureError, !winTab && (altTab || activate && (modifiers.Modifiers & 0x0A) != 0), altTab, winTab,
                route == DesktopShortcutRoute.Restore);
        }
    }
}
