using System.Windows.Threading;

namespace WindowScatter;

// Process-scoped composition. HWND-bound renderers remain owned by their WPF surface.
internal sealed class ApplicationServices
{
    public AppSettings Settings { get; }
    public PreferencesService Preferences { get; }
    public OverviewSession Overview { get; } = new();
    public OverviewDesktopState Desktops { get; }
    internal ShortcutDesktopSwitch DesktopSwitch { get; }
    public WindowActivation Activation { get; } = new();
    public DesktopToggle Desktop { get; } = new();
    public WindowTransfer Transfer { get; } = new();
    public WindowMoveOperation Move { get; } = new();
    public OverviewShortcutInput Shortcut { get; }

    internal ApplicationServices(JsonSettingsStore store)
    {
        Settings = store.Load();
#if AMON_PRODUCTION
        if (AdministratorSession.Elevated)
        {
            // Never persist this session-only projection or open the alias database.
            Settings.InteractiveDesktopIcons = false;
            Settings.EnableVirtualDesktopStrip = false;
            Settings.ShowLiveDesktopCardPreviews = false;
            Settings.ShowOtherDesktopPreviews = false;
            Settings.ShowAssignedDesktopWallpapers = false;
            Settings.InstallUpdatesAutomatically = false;
            Settings.RunOnStartup = false;
        }
#endif
        DesktopSwitch = new ShortcutDesktopSwitch(new ExplorerDesktopMetadata());
        DesktopSwitch.SetEnabled(Settings.EnableVirtualDesktopStrip);
        Desktops = new(DesktopSwitch);
        Overview.Interaction.SessionEnded += Desktops.Close;
        Preferences = new(Settings, store.Save);
        Shortcut = new(Overview.Interaction,
            () => Activation.Capture(Win32Interop.GetForegroundWindow()), Activation.CaptureUnderPointer);
    }

#if !RUST_HYBRID_UI
    internal UpdateController CreateUpdates(Action shutdown, Dispatcher dispatcher)
    {
        var version = typeof(ApplicationServices).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The Amon View application version is missing.");
        if (!UpdateVersion.TryParse($"{version.Major}.{version.Minor}.{version.Build}", out var current))
            throw new InvalidOperationException("The Amon View application version is invalid.");
        return new(new UpdateService(isInstalled: UpdateInstaller.IsInstalled), current, shutdown, UpdateInstaller.Start,
            new DispatcherSynchronizationContext(dispatcher), UpdateInstaller.IsSupported, UpdateInstaller.StartAndRestart);
    }
#endif
}
