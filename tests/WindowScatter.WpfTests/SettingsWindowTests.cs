using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WindowScatter;
using Xunit;
using Microsoft.Win32;
using Repair = WindowScatter.StartupRegistration.Repair;

// WindowChrome attaches handlers through shared WPF property descriptors.
[Collection("Settings window")]
public sealed class SettingsWindowTests
{
    [Fact]
    public void SignInRepairDistinguishesMissingRemovedAndRegisteredCopies()
    {
        const string local = @"C:\Users\Test\AppData\Local";
        const string folder = local + @"\Programs\MissionView";
        const string exe = folder + @"\MissionView.exe";
        const string command = "\"" + exe + "\"";
        Repair Classify(object? value, bool registered = true, bool present = true, RegistryValueKind kind = RegistryValueKind.String,
            string? path = folder, string? location = folder + "\\", string? icon = exe) =>
            StartupRegistration.ClassifyRepair(local, value, kind, registered, present, path, location, icon);
        Assert.Equal(Repair.RegisteredCopy, Classify(command));
        Assert.Equal(Repair.Missing, StartupRegistration.ClassifyRepair(local, null, null));
        Assert.Equal(Repair.None, Classify(null, false, false, RegistryValueKind.None));
        Assert.Equal(Repair.RemovedCopy, Classify(command, false, false, path: null, location: null, icon: null));
        Assert.Equal(Repair.None, Classify(command, true, false));
        Assert.Equal(Repair.None, Classify(command, false, true));
        Assert.Equal(Repair.None, Classify(command, false, false, RegistryValueKind.ExpandString));
        Assert.Equal(Repair.None, Classify(null, false, false, RegistryValueKind.Unknown));
        Assert.Equal(Repair.None, Classify(1, false, false, RegistryValueKind.DWord));
        foreach (string other in new[] { exe, command + " --settings", command + " ", "\"%LOCALAPPDATA%\\Programs\\MissionView\\MissionView.exe\"",
            "\"C:\\Program Files\\Amon View Protected\\MissionView.exe\"", "\"C:\\Temp\\MissionView.exe\"" })
        {
            Assert.Equal(Repair.None, Classify(other));
            Assert.Equal(Repair.None, Classify(other, false, false));
        }
        Assert.Equal(Repair.None, Classify(command, icon: exe + ".old"));
        Assert.Equal(Repair.None, Classify(command, path: folder + ".old"));
        Assert.Equal(Repair.None, Classify(command, location: null));
        Assert.Equal(Repair.None, Classify(null));
        Assert.Equal(Repair.None, Classify("\"C:\\Temp\\MissionView.exe\"", path: @"C:\Temp",
            location: @"C:\Temp\", icon: @"C:\Temp\MissionView.exe"));
    }

    [Theory]
    [InlineData((int)SessionAccess.ConfirmInApp, true, true)]
    [InlineData((int)SessionAccess.CanRestart, false, false)]
    [InlineData((int)SessionAccess.UserInstall, true, false)]
    [InlineData((int)SessionAccess.Administrator, true, false)]
    public void SignInTransferIsExplicitAndNeverWritesTheProfile(int access, bool enabled, bool offered) => RunSta(() =>
    {
        var source = new AppSettings { RunOnStartup = enabled };
        int changes = 0;
        bool confirmed = false;
        var window = new SettingsWindow(source, _ => throw new InvalidOperationException("Unexpected save"),
            new TextBlock(), () => true, access: (SessionAccess)access, transferStartup: () => changes++, confirmTransfer: () => confirmed);
        try
        {
            var actions = Descendants(window).OfType<Button>().Where(b => Equals(b.Content, "Restore sign-in startup")).ToList();
            Assert.Equal(offered ? 1 : 0, actions.Count);
            Assert.Equal(0, changes);
            if (!offered) return;
            var action = actions.Single();
            Assert.False(Check(window, "Start with Windows").IsEnabled);
            action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(0, changes);
            confirmed = true;
            action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(1, changes);
            Assert.False(action.IsEnabled);
            Assert.True(Check(window, "Start with Windows").IsEnabled);
            Assert.True(source.RunOnStartup);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ChangedSignInEntryDoesNotReportSuccessOrSavePreferences() => RunSta(() =>
    {
        var source = new AppSettings { RunOnStartup = true };
        var window = new SettingsWindow(source, _ => throw new InvalidOperationException("Unexpected save"),
            new TextBlock(), () => true, access: SessionAccess.CanRestart, confirmTransfer: () => true,
            transferStartup: () => throw new System.IO.IOException("The sign-in entry changed."));
        try
        {
            Button(window, "Restore sign-in startup").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("The sign-in entry changed."));
            Assert.False(Check(window, "Start with Windows").IsEnabled);
            Assert.True(source.RunOnStartup);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AdministratorConfirmationDefaultsToCancelAndIgnoresProgrammaticClicks() => RunSta(() =>
    {
        var dialog = new AdministratorConsent { ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000 };
        try
        {
            dialog.Show();
            Assert.Equal("Amon View", dialog.Title);
            var cancel = Button(dialog, "Cancel");
            Assert.True(cancel.IsDefault && cancel.IsCancel);
            var allow = Button(dialog, "Run as administrator for this session");
            Assert.False(allow.IsDefault);
            allow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(dialog.IsVisible);
            Assert.Contains(Descendants(dialog).OfType<TextBlock>(), t => t.Text.Contains("could not verify your input"));
            cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.False(dialog.IsVisible);
        }
        finally { dialog.Close(); }
    });

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public void AdministratorActionReflectsProtectedPolicy(int policy, bool enabled) => RunSta(() =>
    {
        var access = AdministratorSession.Classify(3, 1, policy);
        var window = new SettingsWindow(new(), _ => throw new InvalidOperationException("Unexpected save"),
            new TextBlock(), () => true, access: access, restart: (_, _) => throw new InvalidOperationException("Unexpected launch"));
        try
        {
            var button = Button(window, "Restart as administrator…");
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.Equal(enabled, button.IsEnabled);
            Assert.Equal("Restart as administrator", AutomationProperties.GetName(button));
            if (policy == 0) Assert.Contains("confirm", AutomationProperties.GetHelpText(button));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void UserEditionShowsAdministratorSetupWithoutRequestingElevation() => RunSta(() =>
    {
        int launches = 0;
        var window = new SettingsWindow(new(), _ => false, new TextBlock(), () => true,
            access: SessionAccess.UserInstall, restart: (_, _) => { launches++; return Task.CompletedTask; });
        try
        {
            var action = Button(window, "Installation steps");
            Assert.True(action.IsEnabled);
            action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(0, launches);
            Assert.Contains(Descendants(window).OfType<TextBlock>(), t => t.Visibility == Visibility.Visible &&
                t.Text.Contains("-Setup.exe") && t.Text.Contains("Program Files") &&
                t.Text.Contains("Restart as administrator") && !t.Text.Contains("Protected"));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void CancelingAdministratorConsentKeepsTheStandardSettingsWindowAndShortcut(int policy) => RunSta(() =>
    {
        var source = new AppSettings { Hotkey = "Ctrl+F12", InteractiveDesktopIcons = true };
        int requests = 0;
        var window = new SettingsWindow(source, _ => throw new InvalidOperationException("Unexpected save"),
            new TextBlock(), () => true, access: AdministratorSession.Classify(3, 1, policy), restart: (_, _) =>
            {
                requests++;
                throw new System.ComponentModel.Win32Exception(1223);
            })
        { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000 };
        try
        {
            window.Show();
            Assert.Equal(0, requests);
            var action = Button(window, "Restart as administrator…");
            action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(window.IsVisible);
            Assert.True(action.IsEnabled);
            Assert.Equal(1, requests);
            Assert.Equal("Ctrl+F12", source.Hotkey);
            Assert.True(source.InteractiveDesktopIcons);
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("Restart canceled."));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void AdministratorSettingsAreReadOnlyAndHaveNoLaunchLinks() => RunSta(() =>
    {
        var window = new SettingsWindow(new AppSettings().ForAdministratorSession(), _ => throw new InvalidOperationException("Unexpected save"),
            new TextBlock(), () => true, access: SessionAccess.Administrator);
        try
        {
            Assert.False(Check(window, "Interactive desktop icons").IsEnabled);
            Assert.False(Check(window, "Switch windows during a file drag").IsEnabled);
            Assert.False(Check(window, "Switch windows during a file drag").IsChecked);
            Assert.False(Check(window, "Show virtual desktops in Overview").IsEnabled);
            Assert.False(Check(window, "Show current desktop windows").IsEnabled);
            Assert.False(Button(window, "Reset settings").IsEnabled);
            Assert.Empty(Descendants(window).OfType<System.Windows.Documents.Hyperlink>());
            Assert.DoesNotContain(Descendants(window).OfType<Button>(), b => Equals(b.Content, "Restart as administrator…"));
            Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("Settings are read-only"));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void DesktopOptionsRevertOnFailedSaveAndRemainIndependentOfTheStrip() => RunSta(() =>
    {
        var source = new AppSettings();
        int attempts = 0;
        var window = new SettingsWindow(source, candidate =>
        {
            if (++attempts == 1) return false;
            source.CopyFrom(candidate);
            return true;
        }, new TextBlock(), () => true);
        try
        {
            var box = Check(window, "Interactive desktop icons");
            Assert.True(box.IsChecked);
            box.IsChecked = false;
            Assert.True(box.IsChecked);
            Assert.True(source.InteractiveDesktopIcons);
            box.IsChecked = false;
            Assert.False(source.InteractiveDesktopIcons);
            var strip = Check(window, "Show virtual desktops in Overview");
            var current = Check(window, "Show current desktop windows");
            var backgrounds = Check(window, "Show desktop backgrounds");
            var files = Check(window, "Switch windows during a file drag");
            current.IsChecked = false;
            strip.IsChecked = false;
            Assert.False(source.EnableVirtualDesktopStrip);
            Assert.False(current.IsEnabled);
            Assert.False(backgrounds.IsEnabled);
            Assert.True(backgrounds.IsChecked);
            Assert.Contains("Requires Show virtual desktops", AutomationProperties.GetItemStatus(backgrounds));
            Assert.True(box.IsEnabled && files.IsEnabled);
            files.IsChecked = false;
            Assert.False(source.EnableFileDragSwitching);
            strip.IsChecked = true;
            Assert.True(current.IsEnabled && backgrounds.IsEnabled);
            Assert.False(current.IsChecked);
            Assert.True(backgrounds.IsChecked);
            Assert.Empty(AutomationProperties.GetItemStatus(backgrounds));
            Assert.False(files.IsChecked);
            Assert.Equal(6, attempts);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompletingRecordingAppliesOnceAndRestoresThePreviousBindingOnFailure(bool appExpose)
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = "Win+F12" };
            AppSettings? attempted = null;
            var window = new SettingsWindow(source, candidate => { attempted = candidate; return false; }, new TextBlock(), () => true);
            try
            {
                var recorder = Descendants(window).OfType<Button>().Single(b =>
                    AutomationProperties.GetAutomationId(b) == (appExpose ? "App Exposé shortcut" : "Overview shortcut"));
                var generic = Descendants(window).OfType<TextBlock>().Where(t => Equals(t.Tag, "ShortcutPreview") && t.Visibility == Visibility.Visible);
                Assert.Equal("Uses this shortcut for Amon View while it is running.", Assert.Single(generic).Text);
                recorder.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), t => Equals(t.Tag, "ShortcutPreview") && t.Visibility == Visibility.Visible);
                window.RecordVirtualKey(0x5B, 8, true);
                Assert.Null(attempted);
                window.RecordVirtualKey('W', 8, true);
                Assert.NotNull(attempted);
                Assert.Equal("Win+W", appExpose ? attempted.AppExposeHotkey : attempted.Hotkey);
                Assert.Equal("Win+F12", source.Hotkey);
                Assert.Null(source.AppExposeHotkey);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), t => t.Text.StartsWith("Settings were not applied."));
                Assert.Equal("Uses this shortcut for Amon View while it is running.",
                    Assert.Single(Descendants(window).OfType<TextBlock>(), t => Equals(t.Tag, "ShortcutPreview") && t.Visibility == Visibility.Visible).Text);
                Assert.Equal("Win+F12", source.Hotkey);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SettingsExposeOnlyWorkingPreferencesWithNamesAndPreserveUnexposedRenderer()
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = "Win+F12", EnableHotCorners = false, Renderer = "legacy", AnimationSpeed = 0.63 };
            AppSettings? saved = null;
            var window = new SettingsWindow(source, value => { saved = value; return true; }, new TextBlock { Text = "Updates unavailable" }, () => true);
            try
            {
                Assert.False(window.IsVisible);
                Assert.Null(UIElementAutomationPeer.CreatePeerForElement(Descendants(window).OfType<Image>().Single()));
                var controls = Descendants(window).OfType<Control>().ToArray();
                Assert.Equal(4, controls.OfType<ComboBox>().Count());
                Assert.Equal(new[] { "Search settings", "Selection border", "Overview displays", "Thumbnail size", "Background dimming", "Reset settings",
                    "Overview shortcut: Win+F12", "Use Win+W", "Use Alt+Tab", "Use Win+Tab", "App Exposé shortcut: Win+Shift+F12", "Corner", "Delay (milliseconds)", "Matching settings" },
                    controls.Where(c => c is not CheckBox && !string.IsNullOrEmpty(AutomationProperties.GetName(c)) &&
                        !AutomationProperties.GetAutomationId(c).EndsWith(" help")).Select(AutomationProperties.GetName));
                var desktop = Descendants(window).OfType<TabItem>().Single(tab => Equals(tab.Header, "Desktop"));
                Assert.All(Descendants(desktop).OfType<CheckBox>(), box =>
                {
                    Assert.Equal(box.Content, AutomationProperties.GetName(box));
                    Assert.NotEmpty(AutomationProperties.GetAutomationId(box));
                });
                Assert.Equal("Win+F12", Button(window, "Win+F12").Content);
                Assert.False(controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Corner").IsEnabled);
                TextBox(window, "Delay (milliseconds)").Text = "250";
                window.CommitDelay();
                Assert.NotNull(saved);
                Assert.Equal(0.63, saved.AnimationSpeed);
                Assert.Equal(250, saved.HotCornerDelay);
                Assert.Equal("legacy", saved.Renderer);
                Assert.Equal("Win+F12", saved.Hotkey);
                Assert.False(saved.EnableHotCorners);
                Assert.Equal(0.63, source.AnimationSpeed);
                Assert.Equal("White", saved.SelectionBorderColor);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("Alt+Tab", "Win+W", "Alt+Shift+Tab", "Replaces the Windows switcher (left Alt+Tab) while Amon View is running.")]
    [InlineData("Win+Tab", "Alt+Tab", "Win+Shift+Tab", "Replaces Task View while Amon View is running.")]
    [InlineData("Win+W", "Win+Tab", "Win+Shift+W", "Opens Amon View instead of Widgets while Amon View is running.")]
    public void ChangingSystemShortcutClearsTheCustomAppShortcutInTheSameSave(
        string choice, string other, string derived, string warning)
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = other, AppExposeHotkey = "Ctrl+F24", EnableVirtualDesktopStrip = true };
            var saves = new List<AppSettings>();
            var window = new SettingsWindow(source, value => { saves.Add(value); source.CopyFrom(value); return true; }, new TextBlock(), () => true);
            try
            {
                Assert.Equal("Ctrl+F24", Button(window, "Ctrl+F24").Content);
                Button(window, $"Use {other}").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Empty(saves);
                Button(window, $"Use {choice}").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(choice, Button(window, choice).Content);
                Assert.Equal(derived, Button(window, derived).Content);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text =>
                    text.Visibility == Visibility.Visible && text.Text == warning);
                Assert.Equal(choice, source.Hotkey);
                var saved = Assert.Single(saves);
                Assert.Equal(choice, saved.Hotkey);
                Assert.True(saved.EnableVirtualDesktopStrip);
                Assert.Null(saved.AppExposeHotkey);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void PresentationPreferencesApplyAndReopenWithoutGlobalSaveOrCancel()
        => RunSta(() =>
        {
            var source = new AppSettings();
            AppSettings? saved = null;
            var window = new SettingsWindow(source, candidate =>
            {
                saved = candidate;
                source.CopyFrom(candidate);
                return true;
            }, new TextBlock(), () => true);
            try
            {
                var colors = Combo(window, "Selection border");
                Assert.Equal(new[] { "White", "Blue", "Mint" }, colors.Items.Cast<ComboBoxItem>().Select(i => i.Content));
                var peer = UIElementAutomationPeer.CreatePeerForElement(colors)!;
                Assert.Equal("Selection border", peer.GetName());
                Assert.Contains("High contrast", peer.GetHelpText());
                Assert.NotNull(peer.GetPattern(PatternInterface.Selection));
                Assert.NotNull(peer.GetPattern(PatternInterface.ExpandCollapse));
                var slider = Descendants(window).OfType<Slider>().Single();
                var sliderPeer = UIElementAutomationPeer.CreatePeerForElement(slider)!;
                Assert.Equal("Background dimming", sliderPeer.GetName());
                Assert.Contains("percent", sliderPeer.GetHelpText());
                var range = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IRangeValueProvider>(
                    sliderPeer.GetPattern(PatternInterface.RangeValue));
                Assert.Equal(0, range.Minimum);
                Assert.Equal(100, range.Maximum);
                range.SetValue(80);
                Assert.Equal(80, slider.Value);
                colors.SelectedIndex = 1;
                Combo(window, "Overview displays").SelectedIndex = 1;
                Combo(window, "Thumbnail size").SelectedIndex = 2;
                Check(window, "Show minimized windows in App Exposé").IsChecked = false;
                Assert.True(Check(window, "Show minimized windows in Overview").IsChecked);
                Assert.Equal("Win+W", Button(window, "Win+W").Content);
                Assert.Equal("Win+Shift+W", Button(window, "Win+Shift+W").Content);
                Check(window, "Show minimized windows in Overview").IsChecked = false;
                Check(window, "Reduce animations").IsChecked = true;
                Assert.DoesNotContain(Descendants(window).OfType<Button>(), b => b.Content is "Save" or "Cancel");
                Assert.Equal("Blue", saved!.SelectionBorderColor);
                Assert.Equal("Current", saved.OverviewMonitorScope);
                Assert.Equal("Large", saved.ThumbnailSize);
                Assert.Equal(80, saved.BackgroundDimming);
                Assert.False(saved.ShowMinimizedWindows);
                Assert.False(saved.ShowMinimizedWindowsInOverview);
                Assert.True(saved.ReduceAnimations);
            }
            finally { window.Close(); }
            var reopened = new SettingsWindow(source, _ => throw new Exception("Cancel applied preferences"), new TextBlock(), () => true);
            try
            {
                Assert.Equal("Blue", ((ComboBoxItem)Combo(reopened, "Selection border").SelectedItem).Tag);
                Assert.Equal("Current", ((ComboBoxItem)Combo(reopened, "Overview displays").SelectedItem).Tag);
                Assert.Equal("Large", ((ComboBoxItem)Combo(reopened, "Thumbnail size").SelectedItem).Tag);
                Assert.Equal(80, Descendants(reopened).OfType<Slider>().Single().Value);
                Assert.Equal("Blue", source.SelectionBorderColor);
            }
            finally { reopened.Close(); }
        });

    [Fact]
    public void ResetAppliesDefaultsOnlyAfterConfirmation()
        => RunSta(() =>
        {
            var source = new AppSettings { SelectionBorderColor = "Mint", OverviewMonitorScope = "Current",
                ThumbnailSize = "Large", BackgroundDimming = 80, ReduceAnimations = true, ShowMinimizedWindows = false,
                ShowMinimizedWindowsInOverview = false, EnableVirtualDesktopStrip = false,
                ShowOtherDesktopPreviews = false, ShowLiveDesktopCardPreviews = false,
                ShowAssignedDesktopWallpapers = false, InteractiveDesktopIcons = false, EnableFileDragSwitching = false,
                RunOnStartup = true, Hotkey = "Ctrl+F12", AppExposeHotkey = "Alt+F9", Renderer = "legacy", AnimationSpeed = .63 };
            string before = System.Text.Json.JsonSerializer.Serialize(source);
            bool confirm = false;
            int calls = 0;
            var window = new SettingsWindow(source, candidate => { calls++; source.CopyFrom(candidate); return true; },
                new TextBlock(), () => true, () => confirm);
            var recordingStates = new List<bool>();
            window.RecordingChanged += () => recordingStates.Add(window.IsRecordingShortcut);
            try
            {
                var reset = Button(window, "Reset settings");
                Assert.Contains("Screen sharing", AutomationProperties.GetHelpText(reset));
                Assert.Contains("Windows desktop", AutomationProperties.GetHelpText(reset));
                reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("Mint", ((ComboBoxItem)Combo(window, "Selection border").SelectedItem).Tag);
                Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(source));
                confirm = true;
                Button(window, "Ctrl+F12").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.IsRecordingShortcut);
                reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(window.IsRecordingShortcut);
                Assert.Equal(new[] { true, false }, recordingStates);
                Assert.Equal("White", ((ComboBoxItem)Combo(window, "Selection border").SelectedItem).Tag);
                Assert.Equal("Win+W", source.Hotkey);
                Assert.Null(source.AppExposeHotkey);
                Assert.Equal("Win+Shift+W", Button(window, "Win+Shift+W").Content);
                Assert.True(Check(window, "Show current desktop windows").IsEnabled);
                Assert.True(Check(window, "Interactive desktop icons").IsChecked);
                Assert.True(Check(window, "Switch windows during a file drag").IsChecked);
                Assert.Equal("All", ((ComboBoxItem)Combo(window, "Overview displays").SelectedItem).Tag);
                Assert.Equal("Standard", ((ComboBoxItem)Combo(window, "Thumbnail size").SelectedItem).Tag);
                Assert.False(Check(window, "Start with Windows").IsChecked);
                Assert.False(Check(window, "Reduce animations").IsChecked);
                Assert.True(Check(window, "Show minimized windows in App Exposé").IsChecked);
                Assert.True(Check(window, "Show minimized windows in Overview").IsChecked);
                Assert.Equal(1, calls);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(new AppSettings()),
                    System.Text.Json.JsonSerializer.Serialize(source));
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("-1")]
    [InlineData("bad")]
    [InlineData("2147483648")]
    public void InvalidInputNeverAppliesAndKeepsWindowOpen(string delay)
        => RunSta(() =>
        {
            int calls = 0;
            var window = new SettingsWindow(new AppSettings(), _ => { calls++; return true; }, new TextBlock(), () => true);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                TextBox(window, "Delay (milliseconds)").Text = delay;
                window.CommitDelay();
                Assert.Equal(0, calls);
                Assert.False(closed);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("Enter "));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void FailedApplyStaysOpenAndCancelDoesNotApply()
        => RunSta(() =>
        {
            int calls = 0;
            var source = new AppSettings { Hotkey = "Win+Shift+F12" };
            var window = new SettingsWindow(source, _ => { calls++; return false; }, new TextBlock(), () => false);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                TextBox(window, "Delay (milliseconds)").Text = "750";
                Combo(window, "Selection border").SelectedIndex = 1;
                Combo(window, "Thumbnail size").SelectedIndex = 2;
                Descendants(window).OfType<Slider>().Single().Value = 90;
                Assert.Equal(3, calls);
                Assert.False(closed);
                Assert.Equal("Win+Shift+F12", source.Hotkey);
                Assert.Equal(source.HotCornerDelay.ToString(), TextBox(window, "Delay (milliseconds)").Text);
                Assert.Equal("White", ((ComboBoxItem)Combo(window, "Selection border").SelectedItem).Tag);
                Assert.Equal("Standard", ((ComboBoxItem)Combo(window, "Thumbnail size").SelectedItem).Tag);
                Assert.Equal(source.BackgroundDimming, Descendants(window).OfType<Slider>().Single().Value);
                window.Close();
                Assert.True(closed);
                Assert.Equal(3, calls);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RecorderRejectsUnsupportedKeysAndSavesShiftWithoutDerivingASecondaryShortcut()
        => RunSta(() =>
        {
            AppSettings? saved = null;
            var source = new AppSettings { Hotkey = "Win+F12" };
            var window = new SettingsWindow(source,
                value => { saved = value; source.CopyFrom(value); return true; }, new TextBlock(), () => true);
            try
            {
                var button = Button(window, "Win+F12");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.IsRecordingShortcut);
                window.RecordShortcut(Key.F9, ModifierKeys.None);
                Assert.True(window.IsRecordingShortcut);
                window.RecordShortcut(Key.OemPlus, ModifierKeys.Control);
                Assert.True(window.IsRecordingShortcut);
                window.RecordShortcut(Key.F9, ModifierKeys.Windows | ModifierKeys.Shift);
                Assert.False(window.IsRecordingShortcut);
                Assert.Equal("Win+Shift+F9", saved?.Hotkey);
                Assert.Null(saved?.AppExposeHotkey);
                var hint = Descendants(window).OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "App Exposé availability");
                Assert.Contains("already uses Shift", hint.Text);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordShortcut(Key.F9, ModifierKeys.Control | ModifierKeys.Alt);
                Assert.False(window.IsRecordingShortcut);
                Assert.Equal("Ctrl+Alt+F9", button.Content);
                Assert.Equal("Follows Overview", hint.Text);
                Assert.Equal("Ctrl+Alt+Shift+F9", Descendants(window).OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "App Exposé shortcut").Content);
                Assert.Equal("Ctrl+Alt+F9", saved?.Hotkey);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordVirtualKey(0x7C, 0, true);
                Assert.False(window.IsRecordingShortcut);
                Assert.Equal("F13", saved?.Hotkey);
                Assert.Equal("Shift+F13", Button(window, "Shift+F13").Content);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RecorderCanRetainLegacyShiftShortcutWithoutReinterpretingIt()
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = "Win+Shift+F12" };
            var window = new SettingsWindow(source, value => { source.CopyFrom(value); return true; }, new TextBlock(),
                () => source.Hotkey != "Win+Shift+F12");
            try
            {
                var button = Button(window, "Win+Shift+F12");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordShortcut(Key.F12, ModifierKeys.Windows | ModifierKeys.Shift);
                Assert.False(window.IsRecordingShortcut);
                Assert.Equal("Win+Shift+F12", button.Content);
                var hint = Descendants(window).OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "App Exposé availability");
                Assert.Contains("unavailable", hint.Text);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordShortcut(Key.F9, ModifierKeys.Control);
                Assert.Equal("Ctrl+Shift+F9", Descendants(window).OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "App Exposé shortcut").Content);
                Assert.DoesNotContain("unavailable", hint.Text);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(0x7B, "Win+F12", "Win+Shift+F12")]
    [InlineData(0x87, "Win+F24", "Win+Shift+F24")]
    public void ReservedShortcutRawBridgeUsesHeritageModifierBitsAndIgnoresDuplicateDelivery(
        int virtualKey, string chord, string derivedChord)
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = "Win+F12" };
            var window = new SettingsWindow(source, value => { source.CopyFrom(value); return true; }, new TextBlock(), () => true);
            try
            {
                var button = Button(window, "Win+F12");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                int generation = window.RecordingGeneration;
                window.RecordVirtualKey(0x5B, 8, true);
                window.RecordVirtualKey(virtualKey, 8, false);
                Assert.True(window.IsRecordingShortcut);
                window.RecordVirtualKey(virtualKey, 8, true);
                Assert.False(window.IsRecordingShortcut);
                Assert.True(window.RecordingGeneration > generation);
                Assert.Equal(chord, button.Content);
                Assert.Equal(derivedChord, Descendants(window).OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "App Exposé shortcut").Content);
                window.RecordShortcut(Key.F9, ModifierKeys.Control);
                Assert.Equal(chord, button.Content);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                generation = window.RecordingGeneration;
                window.RecordVirtualKey(0x1B, 0, true);
                Assert.False(window.IsRecordingShortcut);
                Assert.True(window.RecordingGeneration > generation);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordVirtualKey(0x78, 3, true);
                Assert.Equal("Ctrl+Alt+F9", button.Content);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TrayStartupPreferenceRefreshDoesNotDiscardOtherPendingFields()
        => RunSta(() =>
        {
            var source = new AppSettings { RunOnStartup = false };
            var window = new SettingsWindow(source, _ => throw new InvalidOperationException("Refresh must not write settings."),
                new TextBlock(), () => true);
            try
            {
                TextBox(window, "Delay (milliseconds)").Text = "725";
                source.RunOnStartup = true;
                window.RefreshStartupPreference();
                Assert.True(Descendants(window).OfType<CheckBox>().Single(c => Equals(c.Content, "Start with Windows")).IsChecked);
                Assert.Equal("725", TextBox(window, "Delay (milliseconds)").Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void HintUsesActualReservationAfterRecording()
        => RunSta(() =>
        {
            bool allowReservation = false;
            var hotkeys = new OverviewHotkeys((_, _) => allowReservation, _ => true);
            Assert.False(hotkeys.TryInitialize("Win+W", out string warning));
            Assert.NotEmpty(warning);
            var source = new AppSettings { Hotkey = "Win+W" };
            var window = new SettingsWindow(source, candidate =>
            {
                Assert.True(hotkeys.TryApply(candidate.Hotkey, out string error), error);
                source.CopyFrom(candidate);
                return true;
            }, new TextBlock(), () => hotkeys.AppExpose != null);
            try
            {
                var hint = Descendants(window).OfType<TextBlock>().Single(text => AutomationProperties.GetAutomationId(text) == "App Exposé availability");
                Assert.Contains("unavailable", hint.Text);
                Assert.Contains("reserve", hint.Text);
                allowReservation = true;
                Button(window, "Win+W").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.RecordShortcut(Key.F9, ModifierKeys.Control | ModifierKeys.Alt);
                Assert.Contains("Follows Overview", hint.Text);
                Assert.DoesNotContain("hold Shift", hint.Text);
                Assert.NotNull(hotkeys.AppExpose);
                Assert.Equal("Follows Overview", hint.Text);
                Assert.Equal("Ctrl+Alt+Shift+F9", Descendants(window).OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "App Exposé shortcut").Content);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SuccessfulApplyWarningStaysAccessibleWithoutFailingOrClosingSettings()
        => RunSta(() =>
        {
            var source = new AppSettings { Hotkey = "Win+W" };
            int calls = 0;
            SettingsWindow? window = null;
            window = new SettingsWindow(source, candidate =>
            {
                calls++;
                source.CopyFrom(candidate);
                window!.ReportShortcutWarning("The general overview shortcut is preserved; App Exposé is unavailable.");
                return true;
            }, new TextBlock(), () => false);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                TextBox(window, "Delay (milliseconds)").Text = "725";
                window.CommitDelay();
                Assert.Equal(1, calls);
                Assert.Equal(725, source.HotCornerDelay);
                Assert.False(closed);
                var warning = Descendants(window).OfType<TextBlock>().Single(text => text.Text.StartsWith("The general"));
                Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(warning));
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("not applied"));
            }
            finally { window.Close(); }
        });

    private static Button Button(Window window, string content) => Descendants(window).OfType<Button>().Single(b => Equals(b.Content, content));
    private static ComboBox Combo(Window window, string name) => Descendants(window).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == name);
    private static CheckBox Check(Window window, string content) => Descendants(window).OfType<CheckBox>().Single(c => Equals(c.Content, content));
    private static TextBox TextBox(Window window, string name) => Descendants(window).OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == name);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}
