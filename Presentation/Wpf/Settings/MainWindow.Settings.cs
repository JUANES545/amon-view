using System.Windows;
using System.Windows.Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private SettingsWindow? settingsWindow;
    private IntPtr settingsHandle;
    private System.Windows.Forms.ToolStripMenuItem? overviewTrayItem;
    internal bool IsRecordingShortcut => settingsWindow?.IsRecordingShortcut == true;
    partial void QueryShortcutRecording(ref bool recording) => recording = IsRecordingShortcut;
    partial void RecordOverviewShortcutKey(int virtualKey, int modifiers, bool isKeyDown)
    {
        var recorder = settingsWindow;
        if (recorder?.IsRecordingShortcut != true) return;
        int generation = recorder.RecordingGeneration;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(settingsWindow, recorder) && recorder.RecordingGeneration == generation)
                recorder.RecordVirtualKey(virtualKey, modifiers, isKeyDown);
        }));
    }

    internal void OpenSettings()
    {
        if (isClosing) return;
        desktopHandoff?.Cancel();
        if (scatterInteraction.IsOpen) CancelSessionImmediately();
        if (settingsWindow != null)
        {
            if (settingsWindow.WindowState == WindowState.Minimized)
                Win32Interop.ShowWindow(new WindowInteropHelper(settingsWindow).Handle, Win32Interop.SW_RESTORE);
            if (!settingsWindow.Activate())
                System.Diagnostics.Trace.TraceWarning("Windows did not foreground Amon View Settings.");
            return;
        }
#if AMON_PRODUCTION
        Action? transfer = null;
        try { transfer = StartupRegistration.OfferTransfer(settings); }
        catch (Exception error) when (AdministratorSession.IsFailure(error)) { ReportSettingsError(error); }
        settingsWindow = new SettingsWindow(settings, ApplyPreferences, CreateUpdateControls(),
            () => overviewHotkeys?.AppExpose != null, access: AdministratorSession.Access, restart: AdministratorSession.RestartAsync,
            transferStartup: transfer);
#else
        settingsWindow = new SettingsWindow(settings, ApplyPreferences, CreateUpdateControls(),
            () => overviewHotkeys?.AppExpose != null);
#endif
        settingsWindow.RecordingChanged += RefreshShortcutOwnership;
        var handle = new WindowInteropHelper(settingsWindow).EnsureHandle();
        settingsHandle = handle;
        scatterInteraction.RegisterSurface(handle);
        settingsWindow.Closed += (_, _) =>
        {
            settingsWindow.RecordingChanged -= RefreshShortcutOwnership;
            scatterInteraction.UnregisterSurface(handle);
            settingsHandle = IntPtr.Zero;
            settingsWindow = null;
            RefreshShortcutOwnership();
        };
        settingsWindow.Show();
    }

    private bool ApplyPreferences(AppSettings candidate)
    {
#if AMON_PRODUCTION
        if (AdministratorSession.Elevated) return false;
#endif
        var previous = settings.Copy();
        bool hotkeyChanged = candidate.Hotkey != previous.Hotkey || candidate.AppExposeHotkey != previous.AppExposeHotkey;
        bool startupChanged = candidate.RunOnStartup != settings.RunOnStartup;
#if RUST_PERSONAL_PREVIEW
        if (startupChanged)
        {
            ReportSettingsError(new InvalidOperationException("The personal preview cannot change Windows startup registration."));
            return false;
        }
#endif
#if AMON_PRODUCTION
        if (startupChanged && !UpdateInstaller.IsInstalled())
        {
            ReportSettingsError(new InvalidOperationException("Startup registration requires an installed copy of Amon View."));
            return false;
        }
#endif
        bool cornersChanged = candidate.EnableHotCorners != previous.EnableHotCorners
            || candidate.HotCornerPosition != previous.HotCornerPosition || candidate.HotCornerDelay != previous.HotCornerDelay;
        bool desktopsChanged = previous.EnableVirtualDesktopStrip != candidate.EnableVirtualDesktopStrip;
        bool disablingSwitch = desktopsChanged && !candidate.EnableVirtualDesktopStrip;
        bool cornersAttempted = false;
#if !RUST_PERSONAL_PREVIEW
        bool startupAttempted = false;
        Action restoreStartup;
        try { restoreStartup = startupChanged ? StartupRegistration.Capture() : () => { }; }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            ReportSettingsError(error);
            return false;
        }
#endif
        bool applied = services.Preferences.TryApply(candidate, () =>
        {
#if !RUST_PERSONAL_PREVIEW
            if (startupChanged)
            {
                StartupRegistration.Apply(settings.RunOnStartup);
                startupAttempted = true;
            }
#endif
            if (cornersChanged)
            {
                cornersAttempted = true;
                RefreshHotCorners();
            }
            if (desktopsChanged && !disablingSwitch) services.DesktopSwitch.SetEnabled(true);
        }, () =>
        {
            var failures = new List<Exception>();
#if !RUST_PERSONAL_PREVIEW
            try { if (startupAttempted) restoreStartup(); }
            catch (Exception error) { failures.Add(error); }
#endif
            try { if (hotkeyChanged) ApplyConfiguredHotkey(previous); }
            catch (Exception error) { failures.Add(error); }
            try { if (cornersAttempted) RefreshHotCorners(); }
            catch (Exception error) { failures.Add(error); }
            if (disablingSwitch) services.DesktopSwitch.SetEnabled(true);
            if (failures.Count > 0) throw new AggregateException("Windows could not restore all previous preferences.", failures);
        }, ReportSettingsError, hotkeyChanged || disablingSwitch ? () =>
        {
            // Block new input before saving OFF; if dispatch already started, leave the preference unchanged.
            if (disablingSwitch) services.DesktopSwitch.SetEnabled(false);
            if (hotkeyChanged) ApplyConfiguredHotkey(candidate);
        } : null);
        if (applied && desktopsChanged)
        {
            if (disablingSwitch)
                desktopHandoff?.Cancel();
            services.Desktops.Close();
            CancelCatalogRead();
            desktopOpening = null;
            openingLocation = null;
            desktopScenes = null;
            overviewDesktop = null;
            foreach (var view in views)
            {
                view.desktopReservationCount = null;
                view.desktopReservationCreate = services.Desktops.Supports(DesktopCapabilities.Create);
                view.RenderVirtualDesktopStrip();
            }
            if (scatterInteraction.IsOpen && settings.EnableVirtualDesktopStrip && fileDrag is null && appExposeRequest is null)
                _ = RefreshVirtualDesktopStripAsync(scatterInteraction.Generation);
        }
        if (applied && (desktopsChanged || settings.ShowLiveDesktopCardPreviews != previous.ShowLiveDesktopCardPreviews ||
            settings.ShowOtherDesktopPreviews != previous.ShowOtherDesktopPreviews ||
            settings.ShowAssignedDesktopWallpapers != previous.ShowAssignedDesktopWallpapers))
        {
            InvalidateDesktopCards();
            foreach (var view in views)
                view.virtualDesktopStrip?.DescribePreviewOptions(settings.ShowLiveDesktopCardPreviews, settings.ShowOtherDesktopPreviews);
        }
        if (applied && settings.InteractiveDesktopIcons != previous.InteractiveDesktopIcons)
            InvalidateDesktopIcons();
        if (applied && (desktopsChanged || settings.ShowAssignedDesktopWallpapers != previous.ShowAssignedDesktopWallpapers))
            InvalidateDesktopWallpapers();
        if (applied && settings.InstallUpdatesAutomatically != previous.InstallUpdatesAutomatically)
            ApplyAutomaticUpdatesPreference();
        RefreshTrayPreferences();
        return applied;
    }

    private void ApplyConfiguredHotkey(AppSettings candidate)
    {
        if (!TryApplyOverviewHotkeys(candidate.Hotkey, candidate.AppExposeHotkey, out string error))
            throw new InvalidOperationException(error);
        if (!string.IsNullOrEmpty(error))
        {
            System.Diagnostics.Trace.TraceWarning(error);
            settingsWindow?.ReportShortcutWarning(error);
        }
    }

    private void RefreshHotCorners()
    {
        hotCornerManager.Stop();
        hotCornerManager.Start();
    }

    private void RefreshTrayPreferences()
    {
        if (overviewTrayItem != null) overviewTrayItem.ShortcutKeyDisplayString = settings.Hotkey;
        settingsWindow?.RefreshStartupPreference();
    }

    private static void ReportSettingsError(Exception error)
    {
        System.Diagnostics.Trace.TraceError($"Could not apply Amon View settings: {error}");
        MessageBox.Show($"Amon View could not apply your settings.\n\n{error.Message}",
            "Amon View Settings", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
