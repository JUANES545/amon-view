namespace WindowScatter
{
    internal readonly record struct OverviewHotkey(int Modifiers, int Key)
    {
        public const int Shift = 4;
        public const int Win = 8;
        public const int Tab = 0x09;
        public bool IsAltTab => Modifiers == 2 && Key == Tab;
        public bool IsWinTab => Modifiers == Win && Key == Tab;
        public bool IsWinTabChord => Key == Tab && (Modifiers & ~Shift) == Win;
        public bool IsAltTabChord => Key == Tab && (Modifiers & ~Shift) == 2;
        public bool IsSystemTab => IsAltTabChord || IsWinTabChord;
        public bool HasShift => (Modifiers & Shift) != 0;
        public uint NativeModifiers => (uint)((Modifiers & 12) | ((Modifiers & 1) << 1) | ((Modifiers & 2) >> 1));
        public OverviewHotkey WithShift => this with { Modifiers = Modifiers | Shift };

        public static OverviewHotkey Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Choose a supported shortcut.");
            var parts = text.Split('+');
            if (parts.Any(p => string.IsNullOrWhiteSpace(p)))
                throw new ArgumentException("Choose a supported shortcut.");
            int keys = 0;
            foreach (string part in parts)
            {
                string token = part.Trim().ToLowerInvariant();
                if (token is not ("ctrl" or "control" or "alt" or "shift" or "win" or "windows"))
                {
                    if (HotkeyParser.Parse(token).VirtualKeyCode == 0)
                        throw new ArgumentException("Choose a supported shortcut.");
                    keys++;
                }
            }
            var parsed = HotkeyParser.Parse(text);
            if (keys != 1) throw new ArgumentException("The shortcut must contain exactly one non-modifier key.");
            if (((parsed.ModifierKeys & Win) != 0 && parsed.VirtualKeyCode == 'L') ||
                ((parsed.ModifierKeys & 3) == 3 && parsed.VirtualKeyCode == 0x2E))
                throw new ArgumentException("Windows reserves this shortcut for system security. Choose another shortcut.");
            return new(parsed.ModifierKeys, parsed.VirtualKeyCode);
        }
    }

    internal readonly record struct OverviewShortcutPair(OverviewHotkey Normal, OverviewHotkey? AppExpose)
    {
        public static OverviewShortcutPair Parse(string normalText, string? appExposeText)
        {
            var normal = OverviewHotkey.Parse(normalText);
            if (appExposeText == null)
                return new(normal, normal.HasShift ? null : normal.WithShift);
            var app = OverviewHotkey.Parse(appExposeText);
            if ((app.Modifiers & 0x0B) == 0)
                throw new ArgumentException("Include Ctrl, Alt or Win in the App Expose shortcut.");
            if (app == normal)
                throw new ArgumentException("Overview and App Expose must use different shortcuts.");
            return new(normal, app);
        }

        public static bool TryParse(string normalText, string? appExposeText, out OverviewShortcutPair pair, out string error)
        {
            try
            {
                pair = Parse(normalText, appExposeText);
                error = "";
                return true;
            }
            catch (ArgumentException ex)
            {
                pair = default;
                error = ex.Message;
                return false;
            }
        }

        public static bool TryGetPreviewWarning(string normalText, string? appExposeText,
            out string warning, out string error)
        {
            warning = "";
            if (!TryParse(normalText, appExposeText, out var pair, out error)) return false;
            var widgets = new OverviewHotkey(8, 'W');
            warning = pair.Normal switch
            {
                { IsAltTab: true } => "Replaces the Windows switcher (left Alt+Tab) while Amon View is running.",
                { IsWinTab: true } => "Replaces Task View while Amon View is running.",
                _ when pair.Normal == widgets => "Opens Amon View instead of Widgets while Amon View is running.",
                _ when pair.AppExpose == widgets => "Opens App Expose instead of Widgets while Amon View is running.",
                _ => "Uses this shortcut for Amon View while it is running."
            };
            return true;
        }
    }
}
