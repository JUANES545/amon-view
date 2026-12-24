using System.IO;

namespace WindowScatter
{
    public class AppSettings
    {
        internal const string DefaultOverviewHotkey = "Win+W";
        public string Hotkey { get; set; } = DefaultOverviewHotkey;
        public string? AppExposeHotkey { get; set; }
        public bool EnableHotCorners { get; set; } = true;
        public string HotCornerPosition { get; set; } = "TopLeft";
        public int HotCornerDelay { get; set; } = 500;
        public double AnimationSpeed { get; set; } = 0.25;
        public string SelectionBorderColor { get; set; } = "White";
        public string OverviewMonitorScope { get; set; } = "All";
        public bool EnableVirtualDesktopStrip { get; set; } = true;
        public bool ShowLiveDesktopCardPreviews { get; set; } = true;
        public bool ShowOtherDesktopPreviews { get; set; } = true;
        public bool ShowAssignedDesktopWallpapers { get; set; } = true;
        public bool InteractiveDesktopIcons { get; set; } = true;
        public bool EnableFileDragSwitching { get; set; } = true;
        public bool ShowMinimizedWindows { get; set; } = true;
        public bool ShowMinimizedWindowsInOverview { get; set; } = true;
        public string ThumbnailSize { get; set; } = "Standard";
        public double BackgroundDimming { get; set; } = 160d / 255 * 100;
        public bool ReduceAnimations { get; set; }
        public bool InstallUpdatesAutomatically { get; set; }

        /// <summary>Launch automatically at logon (HKCU Run key). Applied on startup.</summary>
        public bool RunOnStartup { get; set; } = false;

        /// <summary>Persisted renderer preference; the active overview uses DWM for every value.</summary>
        public string Renderer { get; set; } = "auto";

        internal void Validate()
        {
            if (!OverviewShortcutPair.TryParse(Hotkey, AppExposeHotkey, out _, out var shortcutError))
                throw new InvalidDataException(shortcutError);
            if (HotCornerPosition == null || !new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" }
                .Contains(HotCornerPosition, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Settings contain an unsupported hot corner.");
            if (HotCornerDelay < 0 || !double.IsFinite(AnimationSpeed) || AnimationSpeed <= 0)
                throw new InvalidDataException("Settings contain an invalid delay or animation speed.");
            if (Renderer == null || !new[] { "auto", "dcomp", "legacy" }.Contains(Renderer, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Settings contain an unsupported renderer.");
            if (SelectionBorderColor == null || !new[] { "White", "Blue", "Mint" }.Contains(SelectionBorderColor, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Settings contain an unsupported selection border color.");
            if (OverviewMonitorScope is not ("All" or "Current"))
                throw new InvalidDataException("Settings contain an unsupported overview monitor scope.");
            if (ThumbnailSize is not ("Compact" or "Standard" or "Large"))
                throw new InvalidDataException("Settings contain an unsupported thumbnail size.");
            if (!double.IsFinite(BackgroundDimming) || BackgroundDimming < 0 || BackgroundDimming > 100)
                throw new InvalidDataException("Background dimming must be between 0 and 100 percent.");
        }

        internal AppSettings Copy() => (AppSettings)MemberwiseClone();

        internal AppSettings ForAdministratorSession()
        {
            var session = Copy();
            session.EnableVirtualDesktopStrip = false;
            session.ShowLiveDesktopCardPreviews = false;
            session.ShowOtherDesktopPreviews = false;
            session.ShowAssignedDesktopWallpapers = false;
            session.InteractiveDesktopIcons = false;
            session.EnableFileDragSwitching = false;
            session.InstallUpdatesAutomatically = false;
            session.RunOnStartup = false;
            return session;
        }

        internal void CopyFrom(AppSettings source)
        {
            Hotkey = source.Hotkey;
            AppExposeHotkey = source.AppExposeHotkey;
            EnableHotCorners = source.EnableHotCorners;
            HotCornerPosition = source.HotCornerPosition;
            HotCornerDelay = source.HotCornerDelay;
            AnimationSpeed = source.AnimationSpeed;
            SelectionBorderColor = source.SelectionBorderColor;
            OverviewMonitorScope = source.OverviewMonitorScope;
            EnableVirtualDesktopStrip = source.EnableVirtualDesktopStrip;
            ShowLiveDesktopCardPreviews = source.ShowLiveDesktopCardPreviews;
            ShowOtherDesktopPreviews = source.ShowOtherDesktopPreviews;
            ShowAssignedDesktopWallpapers = source.ShowAssignedDesktopWallpapers;
            InteractiveDesktopIcons = source.InteractiveDesktopIcons;
            EnableFileDragSwitching = source.EnableFileDragSwitching;
            ShowMinimizedWindows = source.ShowMinimizedWindows;
            ShowMinimizedWindowsInOverview = source.ShowMinimizedWindowsInOverview;
            ThumbnailSize = source.ThumbnailSize;
            BackgroundDimming = source.BackgroundDimming;
            ReduceAnimations = source.ReduceAnimations;
            InstallUpdatesAutomatically = source.InstallUpdatesAutomatically;
            RunOnStartup = source.RunOnStartup;
            Renderer = source.Renderer;
        }

        internal bool AllowsMotion(bool systemAnimation) => systemAnimation && !ReduceAnimations;

    }
}
