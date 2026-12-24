using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
#if RUST_HYBRID_UI
using SettingsFrame = WindowScatter.PersonalSettingsFrame;
#else
using SettingsFrame = System.Windows.Controls.Border;
#endif

namespace WindowScatter;

internal sealed partial class SettingsWindow : Window
{
    private const string PreviewNotice = "Screen sharing can reveal private windows from other desktops.";
    private const string IconNotice = "Dragging an icon moves it on your Windows desktop.";
    private const string ResetPrompt = "Reset all editable settings to their defaults?\n\n" +
        "This enables all Desktop options, including file drag switching. " + PreviewNotice + " " + IconNotice;
    private readonly AppSettings source;
    private readonly Func<AppSettings, bool> apply;
    private readonly Func<bool> isAppExposeAvailable;
    private readonly Func<bool> confirmReset;
    private readonly Action<Uri> openProjectLink;
    private readonly Button shortcut = new();
    private readonly Button appExposeShortcut = new();
    private readonly TextBlock shortcutPreview = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        Margin = new Thickness(12, 0, 12, 12), Tag = "ShortcutPreview" };
    private readonly TextBlock appExposePreview = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        Margin = new Thickness(12, 0, 12, 12), Tag = "ShortcutPreview" };
    private Button? activeRecorder;
    private readonly CheckBox hotCorners = new() { Content = "Enable hot corners" };
    private readonly ComboBox position = new();
    private readonly ComboBox selectionBorder = new();
    private readonly ComboBox overviewMonitors = new();
    private readonly CheckBox desktopStrip = new() { Content = "Show virtual desktops in Overview" };
    private readonly CheckBox liveDesktopCardPreviews = new() { Content = "Show current desktop windows" };
    private readonly CheckBox otherDesktopPreviews = new() { Content = "Show windows from other desktops" };
    private readonly CheckBox assignedDesktopWallpapers = new() { Content = "Show desktop backgrounds" };
    private readonly CheckBox interactiveDesktopIcons = new() { Content = "Interactive desktop icons" };
    private readonly CheckBox fileDragSwitching = new() { Content = "Switch windows during a file drag" };
    private readonly ComboBox thumbnailSize = new();
    private readonly Slider dimming = new() { Minimum = 0, Maximum = 100, TickFrequency = 5,
        SmallChange = 1, LargeChange = 10, IsMoveToPointEnabled = true };
    private readonly CheckBox minimized = new() { Content = "Show minimized windows in App Exposé" };
    private readonly CheckBox overviewMinimized = new() { Content = "Show minimized windows in Overview" };
    private readonly CheckBox reduceAnimations = new() { Content = "Reduce animations" };
    private readonly TextBox delay = new();
    private readonly CheckBox startup = new() { Content = "Start with Windows" };
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock exposeHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
    private readonly StackPanel updatePanel = new();
    private readonly TabControl categories = new();
    private readonly StackPanel desktop;
    private ScrollViewer? PageScroll => (ScrollViewer?)categories.Template.FindName(nameof(PageScroll), categories);
    private readonly List<Grid> preferenceRows = [];
    private readonly List<(Button Button, TextBlock Detail)> contextualHelp = [];
    private string hotkey;
    private string? appExposeHotkey;
    private bool syncingControls;
    internal bool IsRecordingShortcut { get; private set; }
    internal event Action? RecordingChanged;
    internal int RecordingGeneration { get; private set; }

    internal SettingsWindow(AppSettings source, Func<AppSettings, bool> apply, UIElement updates, Func<bool> isAppExposeAvailable,
        Func<bool>? confirmReset = null, Action<Uri>? openProjectLink = null,
        SessionAccess? access = null, Func<nint, CancellationToken, Task>? restart = null,
        Action? transferStartup = null, Func<bool>? confirmTransfer = null)
    {
        this.source = source;
        this.apply = apply;
        this.isAppExposeAvailable = isAppExposeAvailable;
        this.openProjectLink = openProjectLink ?? (address =>
        {
            using var process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        });
#if RUST_HYBRID_UI
        this.confirmReset = confirmReset ?? ConfirmPersonalReset;
#else
        this.confirmReset = confirmReset ?? (() => MessageBox.Show(this,
            ResetPrompt, "Reset settings",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
#endif
        hotkey = source.Hotkey;
        appExposeHotkey = source.AppExposeHotkey;
        Title = "Amon View";
        AutomationProperties.SetName(this, "Amon View settings");
#if RUST_HYBRID_UI
        var area = SystemParameters.WorkArea;
        var window = RustSettingsModel.PlaceWindow(area.Width, area.Height, SystemParameters.WindowCaptionHeight, 0, 0, 0);
        Width = window.Width;
        Height = window.Height;
        MinWidth = window.MinWidth;
        MinHeight = window.MinHeight;
        MaxHeight = area.Height;
#else
        Width = Math.Min(720, SystemParameters.WorkArea.Width);
        Height = Math.Min(480, SystemParameters.WorkArea.Height);
        MaxHeight = SystemParameters.WorkArea.Height;
        MinWidth = Math.Min(376, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(384, MaxHeight);
#endif
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // Leave the native caption lane transparent so DWM can paint its buttons.
        Background = Brushes.Transparent;
        Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : SharedBrushes.Text;
        FontFamily = new FontFamily("Segoe UI Variable, Segoe UI");
        FontSize = 14;
        hotCorners.Foreground = startup.Foreground = minimized.Foreground = reduceAnimations.Foreground = Foreground;
        UseLayoutRounding = true;
        ApplyControlStyles();
#if RUST_HYBRID_UI
        InstallPersonalEditors();
#endif
        InitializeCategoryTemplate();
        var root = new DockPanel { LastChildFill = true };
        Content = root;
        var footer = new StackPanel();
        footer.SetResourceReference(Panel.BackgroundProperty, "SettingsSurface");
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Assertive);
        var feedbackStyle = new Style(typeof(TextBlock));
        feedbackStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("FieldForeground")));
        feedbackStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(12, 8, 12, 8)));
        feedbackStyle.Setters.Add(new Setter(TextBlock.BackgroundProperty, new DynamicResourceExtension("PreferenceSurface")));
        var errorFeedback = new Trigger { Property = TagProperty, Value = "Error" };
        errorFeedback.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("FieldError")));
        feedbackStyle.Triggers.Add(errorFeedback);
        var noFeedback = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        noFeedback.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        feedbackStyle.Triggers.Add(noFeedback);
        feedback.Style = feedbackStyle;
        footer.Children.Add(new ScrollViewer { Content = feedback, MaxHeight = 84, Margin = new Thickness(20, 0, 20, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        KeyboardNavigation.SetTabIndex(footer, 2);
        root.Children.Add(CreateTitleBar());
        categories.SetResourceReference(Control.BackgroundProperty, "SettingsSurface");
        categories.Foreground = Foreground;
        categories.BorderThickness = new Thickness(0);
        categories.Padding = new Thickness(0);
        categories.VerticalContentAlignment = VerticalAlignment.Top;
        categories.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        KeyboardNavigation.SetTabNavigation(categories, KeyboardNavigationMode.Local);
        root.Children.Add(CreateSearchBody());
        var general = AddCategory("General");
        if (access.HasValue) AddSessionAccess(general, access.Value, restart);
        var shortcuts = AddCategory("Shortcuts");
        var corners = AddCategory("Hot corners");
        var about = AddCategory("Updates & About");
        desktop = AddCategory("Desktop");
        RestoreDesktopPreferences();
        AddPreference(desktop, "virtual-desktop-strip", "Virtual desktops", desktopStrip,
            "Hide the strip to pause card previews, backgrounds and desktop actions without clearing your choices.", "virtual desktop strip switch spaces move");
        AddPreference(desktop, "desktop-card-previews", "Current desktop preview", liveDesktopCardPreviews,
            "Show eligible windows on the current desktop card.", "virtual desktop live thumbnail preview");
#if AMON_PRODUCTION
        AddPreference(desktop, "other-desktop-previews", "Other desktop previews", otherDesktopPreviews,
            PreviewNotice, "virtual desktop layout inactive preview live thumbnail privacy private screen sharing");
#endif
        AddPreference(desktop, "desktop-card-wallpapers", "Desktop card wallpapers", assignedDesktopWallpapers,
            "Shows the Windows background on each card when available. Window previews have separate controls.", "virtual desktop wallpaper background");
        AddPreference(desktop, "interactive-desktop-icons", "Interactive desktop icons", interactiveDesktopIcons,
            "Open items or drag icons to empty space in Overview. " + IconNotice, "Explorer shortcut folder move position");
        AddPreference(desktop, "file-drag-switching", "File drag switching", fileDragSwitching,
            "Use the Overview shortcut while dragging a file in Explorer. Drop the file in the destination app.", "desktop Explorer file drag drop switch");
        startup.IsChecked = source.RunOnStartup;
#if AMON_PRODUCTION
        startup.IsEnabled = UpdateInstaller.IsInstalled();
        if (!startup.IsEnabled) startup.ToolTip = "Install Amon View to enable sign-in startup.";
#elif RUST_HYBRID_UI
        startup.IsEnabled = false;
        startup.ToolTip = "The personal preview leaves the installed app's startup registration unchanged.";
#endif
        AddPreference(general, "startup", "Startup", startup, "Open Amon View when you sign in to Windows.", "start with Windows login");
        if (source.RunOnStartup && access is not (null or SessionAccess.Administrator or SessionAccess.UserInstall) && transferStartup != null)
            AddStartupTransfer(general, transferStartup, confirmTransfer);
        foreach (var color in new[] { "White", "Blue", "Mint" })
            selectionBorder.Items.Add(new ComboBoxItem { Content = color, Tag = color });
        RestoreSelectionBorder(source);
        AddPreference(general, "selection-border", "Selection border", selectionBorder,
            "Choose the outline color for selected window previews in Overview and App Exposé. High contrast uses the Windows highlight color.", "outline color");
        overviewMonitors.Items.Add(new ComboBoxItem { Content = "All displays", Tag = "All" });
        overviewMonitors.Items.Add(new ComboBoxItem { Content = "Current display", Tag = "Current" });
        SelectItem(overviewMonitors, source.OverviewMonitorScope);
        AddPreference(general, "overview-displays", "Overview displays", overviewMonitors,
            "Show only the display under the pointer when the overview opens. Moving windows between displays is unavailable in this mode.", "monitors screens");
        foreach (var size in new[] { "Compact", "Standard", "Large" })
            thumbnailSize.Items.Add(new ComboBoxItem { Content = size, Tag = size });
        SelectItem(thumbnailSize, source.ThumbnailSize);
        AddPreference(general, "thumbnail-size", "Thumbnail size", thumbnailSize,
            "Choose the size of window previews. Previews shrink when needed to fit the display.", "window preview size");
        dimming.Value = source.BackgroundDimming;
        dimming.SetResourceReference(Control.ForegroundProperty, "FieldFocus");
        AddPreference(general, "background-dimming", "Background dimming", dimming,
            "Dim the desktop behind window previews, from 0 to 100 percent. High contrast uses an opaque Windows background.", "opacity desktop");
        minimized.IsChecked = source.ShowMinimizedWindows;
        overviewMinimized.IsChecked = source.ShowMinimizedWindowsInOverview;
        AddPreference(general, "overview-minimized", "Minimized in Overview", overviewMinimized,
            "List minimized windows in a separate shelf. Select a window to restore it.");
        AddPreference(general, "app-expose-minimized", "Minimized windows", minimized,
            "Include minimized windows from the application under the pointer in the App Exposé shelf.", "app expose app exposé");
        reduceAnimations.IsChecked = source.ReduceAnimations;
        AddPreference(general, "animations", "Animations", reduceAnimations,
            "Open, close and enlarge previews without animated movement. Windows reduced-motion settings also apply.", "reduce motion");
        var reset = new Button { Content = "Reset settings" };
        reset.Click += (_, _) =>
        {
            if (!this.confirmReset()) return;
            var defaults = new AppSettings();
#if RUST_HYBRID_UI
            // These may have been seeded from the installed app; neither is editable here.
            defaults.RunOnStartup = source.RunOnStartup;
            defaults.InstallUpdatesAutomatically = source.InstallUpdatesAutomatically;
#endif
            ApplyCompletedChange(defaults, reset: true);
        };
        AddPreference(general, "reset", "Reset settings", reset, ResetPrompt, "restore defaults");
        const string overviewRecordingHelp = "Press Ctrl, Alt or Win with a key, or press F13 alone. Escape cancels recording.";
        AddPreference(shortcuts, "overview-shortcut", "Overview shortcut", shortcut,
            overviewRecordingHelp, "hotkey keyboard f13");
        void AddShortcutPreset(string chord, string id, string label, string help, string keywords)
        {
            var button = new Button { Content = $"Use {chord}" };
            AddPreference(shortcuts, id, label, button, help, keywords);
            AutomationProperties.SetName(button, $"Use {chord}");
            button.Click += (_, _) =>
            {
                StopRecording();
                ChangeOverviewShortcut(chord);
            };
        }
        AddShortcutPreset(AppSettings.DefaultOverviewHotkey, "default-shortcut", "Default shortcut",
            $"Use {AppSettings.DefaultOverviewHotkey} for Overview instead of Widgets while Amon View is running.", "win+w win w widgets default activation key");
        AddShortcutPreset("Alt+Tab", "windows-switcher", "Windows switcher",
            "Use left Alt+Tab for Overview instead of the Windows switcher while Amon View is running.", "alt+tab alt tab");
        AddShortcutPreset("Win+Tab", "task-view", "Task View",
            "Use Win+Tab for Overview instead of Task View while Amon View is running. Choose another Overview shortcut to restore Task View.", "win+tab win tab windows tab");
        AddPreference(shortcuts, "app-expose-shortcut", "App Exposé shortcut", appExposeShortcut,
            "Open windows from the app under the pointer. Add Shift to Overview, or record a custom shortcut. Changing Overview clears your custom shortcut.", "app expose hotkey keyboard");
        foreach (var recorder in new[] { shortcut, appExposeShortcut })
        {
            recorder.ContentTemplate = RecorderContentTemplate();
            recorder.Tag = "Record";
            recorder.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            recorder.Padding = new Thickness(10, 6, 10, 6);
            recorder.Click += (_, _) =>
            {
                if (ReferenceEquals(activeRecorder, recorder))
                {
                    StopRecording();
                    return;
                }
                StopRecording();
                activeRecorder = recorder;
                IsRecordingShortcut = true;
                RecordingChanged?.Invoke();
                recorder.Content = "Recording...";
                recorder.Tag = "Cancel";
                feedback.Tag = null;
                feedback.Text = recorder == shortcut ? overviewRecordingHelp :
                    "Use Ctrl, Alt or Win with a key. Escape cancels recording.";
                shortcutPreview.Visibility = appExposePreview.Visibility = Visibility.Collapsed;
                RefreshRecorderNames();
            };
            recorder.PreviewKeyDown += RecordShortcut;
            recorder.LostKeyboardFocus += (_, _) =>
            {
                if (ReferenceEquals(activeRecorder, recorder)) StopRecording();
            };
        }
        AutomationProperties.SetLiveSetting(exposeHint, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(exposeHint, "App Exposé availability");
        shortcuts.Children.Add(exposeHint);
        RefreshShortcutHint();
        hotCorners.IsChecked = source.EnableHotCorners;
        AddPreference(corners, "hot-corner-activation", "Activation", hotCorners,
            "Keep the pointer in the selected corner for the chosen delay to open the overview.", "enable hot corners");
        foreach (var corner in new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" })
            position.Items.Add(new ComboBoxItem { Content = CornerLabel(corner), Tag = corner });
        position.SelectedIndex = Array.FindIndex(new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight" },
            value => value.Equals(source.HotCornerPosition, StringComparison.OrdinalIgnoreCase));
        AddPreference(corners, "hot-corner-position", "Corner", position, keywords: "hot corner position");
        delay.Text = source.HotCornerDelay.ToString(CultureInfo.CurrentCulture);
        delay.TextChanged += (_, _) => delay.Tag = null;
        AddPreference(corners, "hot-corner-delay", "Delay (milliseconds)", delay,
            "Enter zero or more milliseconds, then press Enter to apply.", "hot corner timeout");
        void SetCornerEnabled()
        {
            position.IsEnabled = delay.IsEnabled = hotCorners.IsChecked == true;
        }
        hotCorners.Checked += (_, _) => SetCornerEnabled();
        hotCorners.Unchecked += (_, _) => SetCornerEnabled();
        SetCornerEnabled();
        var version = (typeof(SettingsWindow).Assembly.GetName().Version
            ?? throw new InvalidOperationException("The Amon View application version is missing.")).ToString(3);
        var versionLabel = new TextBlock { Text = $"Amon View v{version}", FontSize = 18, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        about.Children.Add(versionLabel);
        about.Children.Add(updatePanel);
        updatePanel.Children.Add(updates);
        if (updates is UpdatePanel panel)
        {
            RegisterSearchRow(panel, panel.ActionRow, "Check for updates", "download install upgrade restart");
            if (panel.AutomaticRow is { } automatic)
                RegisterSearchRow(panel, automatic, UpdatePanel.AutomaticUpdatesKey, "auto update background");
        }
        var license = new TextBlock { Text = "MIT license.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20, 0, 0) };
        about.Children.Add(license);
        if (access == SessionAccess.Administrator)
        {
            Title = "Amon View (Administrator)";
            foreach (var row in preferenceRows) row.IsEnabled = false;
        }
        else
        {
            var credits = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            AddProjectLink(credits, "original-project", "Original", "miguelo96/WindowScatter", "https://github.com/miguelo96/WindowScatter");
            AddProjectLink(credits, "upstream-project", "Based on", "RuoChen5251/WindowScatter", "https://github.com/RuoChen5251/WindowScatter");
            AddProjectLink(credits, "repository", "Repository", "JUANES545/amon-view", "https://github.com/JUANES545/amon-view");
            about.Children.Add(credits);
        }
        categories.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, categories)) return;
            if (IsRecordingShortcut) StopRecording();
            CollapseContextualHelp();
            if (filterScroll.Visibility != Visibility.Visible) PageScroll?.ScrollToTop();
        };
        categories.SizeChanged += (_, _) => ReflowPreferences();
#if RUST_HYBRID_UI
        foreach (var choice in new[] { selectionBorder, overviewMonitors, thumbnailSize, position })
            BindPersonalChoice(choice);
#endif
        BindCompletedChanges();
        SystemParameters.StaticPropertyChanged += RefreshSystemPalette;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= RefreshSystemPalette;
            CollapseContextualHelp();
        };
        PreviewKeyDown += (_, e) =>
        {
#if RUST_HYBRID_UI
            var action = PersonalWindowKey(e.Key, e.KeyboardDevice.Modifiers);
            if (ApplySearchKey(action)) e.Handled = true;
            else switch (action)
            {
                case RustSettingsModel.WindowAction.CancelRecorder: StopRecording(); e.Handled = true; break;
                case RustSettingsModel.WindowAction.CollapseHelp: CollapseContextualHelp(); e.Handled = true; break;
                case RustSettingsModel.WindowAction.Close: Close(); e.Handled = true; break;
            }
#else
            if (e.Key == Key.Escape && filterScroll.Visibility == Visibility.Visible &&
                (position.IsDropDownOpen || selectionBorder.IsDropDownOpen || overviewMonitors.IsDropDownOpen || thumbnailSize.IsDropDownOpen))
                return;
            if (HandleSearchKey(e.Key, e.KeyboardDevice.Modifiers))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (IsRecordingShortcut) StopRecording();
                else if (contextualHelp.Any(help => help.Detail.Visibility == Visibility.Visible))
                    CollapseContextualHelp();
                else Close();
                e.Handled = true;
            }
#endif
        };
        Loaded += (_, _) =>
        {
            if (categories.SelectedItem is TabItem selectedTab) selectedTab.Focus();
        };
    }

    internal void ShowUpdates()
    {
        searchBox.Clear();
        categories.SelectedIndex = 3;
    }

    private void AddStartupTransfer(Panel general, Action transfer, Func<bool>? confirm)
    {
        startup.IsEnabled = false;
        var button = new Button { Content = "Restore sign-in startup" };
        AddPreference(general, "restore-startup", "Missing or outdated sign-in entry", button,
            "Start this installation of Amon View in standard mode when you sign in.", "startup Windows");
        AutomationProperties.SetName(button, "Restore sign-in startup");
        confirm ??= () => MessageBox.Show(this,
            "Set Amon View in Program Files to start when you sign in? It will run without administrator access.",
            "Restore sign-in startup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        button.Click += (_, _) =>
        {
            if (!button.IsEnabled || !confirm()) return;
            try
            {
                transfer();
                button.IsEnabled = false;
                startup.IsEnabled = true;
                feedback.Tag = null;
                feedback.Text = "Amon View will start in standard mode when you sign in.";
            }
            catch (Exception error) when (AdministratorSession.IsFailure(error))
            {
                feedback.Tag = "Error";
                feedback.Text = $"Could not restore sign-in startup. {error.Message}";
            }
        };
    }

    private void AddSessionAccess(Panel general, SessionAccess access, Func<nint, CancellationToken, Task>? restart)
    {
        if (access == SessionAccess.UserInstall)
        {
            string version = typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3);
            var steps = new Button { Content = "Installation steps" };
            AddPreference(general, "administrator-session", "Run as administrator", steps,
                "Requires Amon View in Program Files. This copy cannot elevate.", "restart elevated UAC");
            AutomationProperties.SetName(steps, "Installation steps for Run as administrator");
            steps.Click += (_, _) =>
            {
                feedback.Tag = null;
                feedback.Text = $"Choose Quit from the tray. Run MissionView-{version}-Setup.exe to install Amon View in Program Files. " +
                    "Open Amon View from Start, then choose General > Restart as administrator.";
            };
            return;
        }
        string text = access switch
        {
            SessionAccess.Administrator => "Administrator session. Settings are read-only. Desktop icons, file drags, desktop cards, external links and updates are off. Quit from the tray and open Amon View from Start to return to standard mode.",
            SessionAccess.StandardAccount => "Sign in with a Windows administrator account that uses UAC. Amon View cannot switch accounts.",
            SessionAccess.ConfirmInApp => "Windows may skip its prompt. Amon View will ask you to confirm this session. Settings will be read-only.",
            SessionAccess.CanRestart => "Approve the Windows prompt and confirm this session in Amon View. Settings will be read-only.",
            _ => "Amon View could not verify Windows UAC policy. Administrator restart is unavailable."
        };
        if (access == SessionAccess.Administrator || !AdministratorSession.CanRequest(access))
        {
            var status = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 8, 12, 12) };
            general.Children.Add(status);
            RegisterSearchRow(general, status, "Restart as administrator", text);
            if (access == SessionAccess.Administrator) return;
        }
        bool enabled = AdministratorSession.CanRequest(access) && restart != null;
        var button = new Button { Content = "Restart as administrator…", IsEnabled = enabled };
        AddPreference(general, "administrator-session", "Run as administrator", button, text, "administrator run elevated UAC");
        AutomationProperties.SetName(button, "Restart as administrator");
        if (!enabled || restart == null) return;
        var stop = new CancellationTokenSource();
        Closed += (_, _) => { stop.Cancel(); stop.Dispose(); };
        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled) return;
            button.IsEnabled = false;
            feedback.Tag = null;
            feedback.Text = "Checking the installation. Confirm in Amon View to restart, or cancel to stay in standard mode.";
            try
            {
                await restart(new WindowInteropHelper(this).Handle, stop.Token);
                Application.Current.Shutdown();
            }
            catch (Exception error) when (AdministratorSession.IsFailure(error))
            {
                if (!IsVisible) return;
                feedback.Tag = "Error";
                feedback.Text = error switch
                {
                    System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "Restart canceled. Amon View is still running in standard mode.",
                    OperationCanceledException => "The administrator process did not respond. Amon View is still running in standard mode.",
                    _ => $"Amon View stayed in standard mode. {error.Message}"
                };
                button.IsEnabled = true;
            }
        };
    }

    private void AddProjectLink(Panel parent, string id, string label, string project, string url)
    {
        var address = new Uri(url);
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        line.Inlines.Add(new Run($"{label}: "));
        var link = new Hyperlink(new Run(project)) { NavigateUri = address };
        link.SetResourceReference(TextElement.ForegroundProperty, "LinkForeground");
        var focus = new Style(typeof(Control));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetResourceReference(Border.BorderBrushProperty, "FieldFocus");
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        focus.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = border }));
        link.FocusVisualStyle = focus;
        AutomationProperties.SetName(link, $"{label}: {project}");
        AutomationProperties.SetHelpText(link, address.AbsoluteUri);
        line.RequestBringIntoView += (_, e) =>
        {
            // Wrapped hyperlinks otherwise request only their first text rectangle.
            if (!ReferenceEquals(e.TargetObject, line) || e.TargetRect.IsEmpty) return;
            e.Handled = true;
            line.BringIntoView();
        };
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            try { openProjectLink(address); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Trace.TraceError($"Could not open project link '{address}': {error}");
                feedback.Tag = "Error";
                feedback.Text = $"Could not open this link. {error.Message}";
                UIElementAutomationPeer.FromElement(feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        };
        line.Inlines.Add(link);
        parent.Children.Add(line);
        AutomationProperties.SetAutomationId(line, id);
        RegisterSearchRow(parent, line, label, project);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyNativeCaption(SystemParameters.HighContrast);
    }

    internal bool ApplyNativeCaption(bool highContrast, Func<IntPtr, int, int, int>? setAttribute = null)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return false;
        setAttribute ??= SetCaptionAttribute;
        bool applied = true;
        Write(20, highContrast ? 0 : 1);
        Write(35, highContrast ? -1 : ColorRef(SharedBrushes.Graphite.Color));
        Write(36, highContrast ? -1 : ColorRef(SharedBrushes.Text.Color));
        return applied;

        void Write(int attribute, int value)
        {
            int result = setAttribute(handle, attribute, value);
            if (result < 0)
            {
                applied = false;
                Trace.TraceWarning($"Settings caption attribute {attribute} failed (HRESULT 0x{result:X8}); Windows keeps its native fallback.");
            }
        }
        static int ColorRef(Color color) => color.R | color.G << 8 | color.B << 16;
    }

    private static int SetCaptionAttribute(IntPtr handle, int attribute, int value)
        => DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void CollapseContextualHelp()
    {
        foreach (var help in contextualHelp)
        {
            help.Detail.Visibility = Visibility.Collapsed;
            AutomationProperties.SetItemStatus(help.Button, "Collapsed");
        }
    }

    private void RefreshSystemPalette(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
        Dispatcher.Invoke(() =>
        {
            Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : SharedBrushes.Text;
            hotCorners.Foreground = startup.Foreground = minimized.Foreground = reduceAnimations.Foreground = Foreground;
            overviewMinimized.Foreground = Foreground;
            categories.Foreground = Foreground;
            foreach (var row in preferenceRows)
                ((Label)row.Children[0]).Foreground = Foreground;
            ApplyControlStyles();
            ApplyNativeCaption(SystemParameters.HighContrast);
        });
    }

    private StackPanel AddCategory(string title)
    {
        var form = new StackPanel { Margin = new Thickness(20, 16, 20, 20) };
        var tab = new SettingsTabItem { Header = title, Content = form };
        categories.Items.Add(tab);
        return form;
    }

    private void AddPreference(Panel form, string id, string text, Control control, string? help = null, string keywords = "")
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var captionText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        captionText.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        TextBlock AddNotice(string message)
        {
            var notice = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            notice.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
            captionText.Children.Add(notice);
            return notice;
        }
        if (control == otherDesktopPreviews) AddNotice(PreviewNotice);
        if (control == interactiveDesktopIcons) AddNotice(IconNotice);
        if (control == liveDesktopCardPreviews || control == otherDesktopPreviews || control == assignedDesktopWallpapers)
        {
            const string requirement = "Requires Show virtual desktops in Overview.";
            help = $"{help} {requirement}";
            var hint = AddNotice(requirement);
            void UpdateAvailability()
            {
                bool available = desktopStrip.IsChecked == true;
                control.IsEnabled = available;
                hint.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetItemStatus(control, available ? "" : requirement);
            }
            desktopStrip.Checked += (_, _) => UpdateAvailability();
            desktopStrip.Unchecked += (_, _) => UpdateAvailability();
            UpdateAvailability();
        }
        if (control == dimming)
        {
            var summary = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0) };
            summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = dimming, StringFormat = "{0:0}% dimming" });
            summary.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryText");
            captionText.Children.Add(summary);
        }
        var label = new Label { Content = captionText,
            Target = control, Foreground = Foreground, Padding = new Thickness(0, 8, 8, 8), Margin = new Thickness(12, 0, 0, 0) };
        row.Children.Add(label);
        Grid.SetColumn(control, 1);
        control.MinHeight = 36;
        control.Margin = new Thickness(12, 8, 12, 8);
        control.VerticalAlignment = VerticalAlignment.Center;
        if (form == desktop && control is CheckBox { Content: string name } box)
        {
            AutomationProperties.SetName(box, name);
            AutomationProperties.SetAutomationId(box, $"{id}-toggle");
        }
        else if (control is not CheckBox)
        {
            AutomationProperties.SetName(control, text);
            AutomationProperties.SetAutomationId(control, text);
        }
        row.Children.Add(control);
        if (ReferenceEquals(control, shortcut) || ReferenceEquals(control, appExposeShortcut))
        {
            var preview = ReferenceEquals(control, shortcut) ? shortcutPreview : appExposePreview;
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(preview, 3);
            Grid.SetColumnSpan(preview, 2);
            preview.SetResourceReference(TextBlock.ForegroundProperty, "FieldForeground");
            AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
            AutomationProperties.SetHelpText(preview, "Applies when you save.");
            row.Children.Add(preview);
        }
        preferenceRows.Add(row);
        form.Children.Add(row);
        if (help != null)
        {
            AutomationProperties.SetHelpText(control, help);
            var detail = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 12, 12) };
            Grid.SetRow(detail, 2);
            Grid.SetColumnSpan(detail, 2);
            row.Children.Add(detail);
            var icon = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1), Child = new TextBlock { Text = "i", FontSize = 11,
                    FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            icon.SetBinding(Border.BorderBrushProperty, new Binding
                { Path = new PropertyPath("(0)", System.Windows.Documents.TextElement.ForegroundProperty),
                    RelativeSource = new RelativeSource(RelativeSourceMode.Self) });
            var info = new Button { Content = icon, MinWidth = 28, MinHeight = 28,
                Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
            AutomationProperties.SetName(info, $"{text} help");
            AutomationProperties.SetAutomationId(info, $"{text} help");
            AutomationProperties.SetHelpText(info, help);
            AutomationProperties.SetItemStatus(info, "Collapsed");
            info.Click += (_, _) =>
            {
                if (IsRecordingShortcut) StopRecording();
                detail.Visibility = detail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetItemStatus(info, detail.Visibility == Visibility.Visible ? "Expanded" : "Collapsed");
                if (detail.Visibility == Visibility.Visible) detail.BringIntoView();
            };
            var caption = new DockPanel();
            DockPanel.SetDock(info, Dock.Right);
            caption.Children.Add(info);
            var title = (UIElement)label.Content;
            label.Content = null;
            caption.Children.Add(title);
            label.Content = caption;
            contextualHelp.Add((info, detail));
        }
        var glyph = new DecorativeGlyph { Text = text switch
            {
                "Startup" => "\uE7E8", "Selection border" => "\uE790", "Overview shortcut" => "\uE8A7", "App Exposé shortcut" => "\uE737",
                "Overview displays" => "\uE7F4", "Thumbnail size" => "\uE8A7", "Background dimming" => "\uE706",
                "Minimized windows" or "Minimized in Overview" => "\uE921", "Animations" => "\uE768", "Reset settings" => "\uE777",
                "Activation" => "\uE7C9", "Corner" => "\uE745", _ => "\uE916"
            },
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
            Width = 28, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var labelContent = (UIElement)label.Content;
        if (help == null)
        {
            label.Content = null;
            var captionPanel = new DockPanel();
            captionPanel.Children.Add(glyph);
            captionPanel.Children.Add(labelContent);
            label.Content = captionPanel;
        }
        else
        {
            ((DockPanel)labelContent).Children.Insert(1, glyph);
        }
        var surface = new SettingsFrame { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), IsHitTestVisible = false };
        surface.SetResourceReference(Border.BackgroundProperty, "PreferenceSurface");
        surface.SetResourceReference(Border.BorderBrushProperty, "PreferenceEdge");
        Grid.SetColumnSpan(surface, 2);
        Grid.SetRowSpan(surface, row.RowDefinitions.Count);
        Panel.SetZIndex(surface, -1);
        row.Children.Add(surface);
        AutomationProperties.SetAutomationId(row, id);
        RegisterSearchRow(form, row, text, $"{keywords} {(control as ContentControl)?.Content}");
        ReflowPreferences();
    }

    private void ReflowPreferences()
    {
        double viewportWidth = filterScroll.Visibility == Visibility.Visible ? filterScroll.ViewportWidth : PageScroll?.ViewportWidth ?? 0;
        double viewport = viewportWidth > 0 ? viewportWidth : categories.ActualWidth > 0 ? categories.ActualWidth : Width;
#if RUST_HYBRID_UI
        var layout = RustSettingsModel.Layout(viewport, 0);
        int labelWidth = layout.LabelWidth, hintLeft = layout.HintLeft;
#else
        int labelWidth = viewport - 40 < 520 ? 0 : 240, hintLeft = labelWidth == 0 ? 12 : 252;
#endif
        bool narrow = labelWidth == 0;
        exposeHint.Margin = new Thickness(hintLeft, 0, 12, 12);
        foreach (var row in preferenceRows)
        {
            row.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(labelWidth);
            row.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(row.Children[1], narrow ? 1 : 0);
            Grid.SetColumn(row.Children[1], narrow ? 0 : 1);
        }
    }

    private void ApplyControlStyles()
    {
        SettingsControlStyles.Apply(Resources, SystemParameters.HighContrast);
        Resources["SettingsSurface"] = SystemParameters.HighContrast ? SystemColors.WindowBrush : SharedBrushes.Graphite;
        var button = new Style(typeof(Button));
        button.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 8, 12, 8)));
        button.Setters.Add(new Setter(Control.MinHeightProperty, 36.0));
        button.Setters.Add(new Setter(Control.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.ControlBrush : SharedBrushes.Raised));
        button.Setters.Add(new Setter(Control.ForegroundProperty, Foreground));
        var border = new FrameworkElementFactory(typeof(SettingsFrame), "Frame");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "ButtonText");
        presenter.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        foreach (var property in new[] { UIElement.IsMouseOverProperty, Button.IsPressedProperty })
        {
            var trigger = new Trigger { Property = property, Value = true };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush("#465B4C"), "Frame"));
            trigger.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty,
                SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Brushes.White, "ButtonText"));
            template.Triggers.Add(trigger);
        }
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White, "Frame"));
        template.Triggers.Add(focus);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty,
            SystemParameters.HighContrast ? SystemColors.GrayTextBrush : Brush("#BCC5BE"), "ButtonText"));
        disabled.Setters.Add(new Setter(Border.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.ControlBrush : Brush("#303B34"), "Frame"));
        template.Triggers.Add(disabled);
        button.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        button.Setters.Add(new Setter(Control.TemplateProperty, template));
        Resources[typeof(Button)] = button;
        var tab = new Style(typeof(SettingsTabItem));
        tab.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 10, 12, 10)));
        tab.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0)));
        tab.Setters.Add(new Setter(Control.ForegroundProperty, Foreground));
        var tabBorder = new FrameworkElementFactory(typeof(SettingsFrame), "TabFrame");
#if RUST_HYBRID_UI
        tabBorder.SetValue(PersonalSettingsFrame.FaceProperty, PersonalSettingsFace.Header);
#endif
        tabBorder.SetResourceReference(Border.BackgroundProperty, "SettingsSurface");
        tabBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        tabBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6, 6, 0, 0));
        tabBorder.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 2));
        tabBorder.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        var header = new FrameworkElementFactory(typeof(ContentPresenter));
        header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        tabBorder.AppendChild(header);
        var tabTemplate = new ControlTemplate(typeof(TabItem)) { VisualTree = tabBorder };
        var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.WindowBrush : SharedBrushes.Surface, "TabFrame"));
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush("#7DDB9B"), "TabFrame"));
        tabTemplate.Triggers.Add(selected);
        var tabHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tabHover.Setters.Add(new Setter(Border.BackgroundProperty, SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush("#465B4C"), "TabFrame"));
        tabHover.Setters.Add(new Setter(Control.ForegroundProperty, SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Brushes.White));
        tabTemplate.Triggers.Add(tabHover);
        // WPF shows this adorner for keyboard navigation without latching the hover color on click.
        var tabFocus = new Style(typeof(Control));
        var focusFrame = new FrameworkElementFactory(typeof(Border));
        focusFrame.SetValue(UIElement.IsHitTestVisibleProperty, false);
        focusFrame.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 4));
        focusFrame.SetValue(Border.BorderBrushProperty, Foreground);
        focusFrame.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        if (SystemParameters.HighContrast)
        {
            var innerFocusFrame = new FrameworkElementFactory(typeof(Border));
            innerFocusFrame.SetResourceReference(Border.BorderBrushProperty, "SettingsSurface");
            innerFocusFrame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            focusFrame.AppendChild(innerFocusFrame);
        }
        tabFocus.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = focusFrame }));
        tab.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, tabFocus));
        tab.Setters.Add(new Setter(Control.TemplateProperty, tabTemplate));
        Resources[typeof(SettingsTabItem)] = tab;
    }

    private void InitializeCategoryTemplate()
    {
        var categoryTemplate = new ControlTemplate(typeof(TabControl));
        var categoryRoot = new FrameworkElementFactory(typeof(DockPanel));
        categoryRoot.SetValue(Panel.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
#if RUST_HYBRID_UI
        var headers = new FrameworkElementFactory(typeof(PersonalSettingsTabs));
#else
        var headers = new FrameworkElementFactory(typeof(WrapPanel));
#endif
        headers.SetValue(Panel.IsItemsHostProperty, true);
        headers.SetValue(DockPanel.DockProperty, Dock.Top);
        headers.SetValue(FrameworkElement.MarginProperty, new Thickness(20, 0, 20, 0));
        headers.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Once);
        categoryRoot.AppendChild(headers);
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer), nameof(PageScroll));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(UIElement.FocusableProperty, false);
        scroll.SetValue(Control.BorderThicknessProperty, new Thickness(0));
        scroll.SetValue(Control.VerticalContentAlignmentProperty, VerticalAlignment.Top);
        scroll.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) =>
        {
            if (ReferenceEquals(sender, e.OriginalSource) && e.ViewportWidthChange != 0) ReflowPreferences();
        }));
        var selectedContent = new FrameworkElementFactory(typeof(ContentPresenter), "PART_SelectedContentHost");
        selectedContent.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
        selectedContent.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        scroll.AppendChild(selectedContent);
        categoryRoot.AppendChild(scroll);
        categoryTemplate.VisualTree = categoryRoot;
        categories.Template = categoryTemplate;
    }

    private sealed class SettingsTabItem : TabItem
    {
        protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            // WPF's TabItem redirects activation to the first focusable control in the new page.
            if (e.NewFocus != this) base.OnPreviewGotKeyboardFocus(e);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (e.NewFocus == this && !IsSelected) SetCurrentValue(IsSelectedProperty, true);
        }
    }

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    private static DataTemplate RecorderContentTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        var action = new FrameworkElementFactory(typeof(TextBlock));
        action.SetValue(DockPanel.DockProperty, Dock.Right);
        action.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
        action.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        action.SetBinding(TextBlock.TextProperty, new Binding("Tag") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        panel.AppendChild(action);
        var chord = new FrameworkElementFactory(typeof(ItemsControl));
        chord.SetBinding(ItemsControl.ItemsSourceProperty, new Binding { Converter = new KeycapConverter() });
        var keys = new FrameworkElementFactory(typeof(WrapPanel));
        chord.SetValue(ItemsControl.ItemsPanelProperty, new ItemsPanelTemplate(keys));
        var key = new FrameworkElementFactory(typeof(Border));
        key.SetResourceReference(Border.BackgroundProperty, "KeycapSurface");
        key.SetResourceReference(Border.BorderBrushProperty, "FieldBorder");
        key.SetValue(Border.BorderThicknessProperty, new Thickness(1, 1, 1, 2));
        key.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        key.SetValue(Border.PaddingProperty, new Thickness(6, 2, 6, 2));
        key.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 4, 2));
        var keyText = new FrameworkElementFactory(typeof(TextBlock));
        keyText.SetBinding(TextBlock.TextProperty, new Binding());
        key.AppendChild(keyText);
        chord.SetValue(ItemsControl.ItemTemplateProperty, new DataTemplate { VisualTree = key });
        panel.AppendChild(chord);
        return new DataTemplate { VisualTree = panel };
    }
    private sealed class KeycapConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string text ? text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
    private sealed class DecorativeImage : Image
    {
        protected override AutomationPeer? OnCreateAutomationPeer() => null;
    }
    private sealed class DecorativeGlyph : TextBlock
    {
        protected override AutomationPeer? OnCreateAutomationPeer() => null;
    }
    private static string CornerLabel(string value) => value switch
    {
        "TopLeft" => "Top left", "TopRight" => "Top right", "BottomLeft" => "Bottom left", _ => "Bottom right"
    };

    private void StopRecording()
    {
        RecordingGeneration++;
        bool wasRecording = IsRecordingShortcut;
        IsRecordingShortcut = false;
        activeRecorder = null;
        shortcut.Tag = appExposeShortcut.Tag = "Record";
        shortcut.Content = hotkey;
        feedback.Text = "";
        RefreshShortcutHint();
        if (wasRecording) RecordingChanged?.Invoke();
    }

    private void RefreshShortcutHint()
    {
        shortcut.Content = hotkey;
        shortcutPreview.Text = appExposePreview.Text = "";
        shortcutPreview.Visibility = appExposePreview.Visibility = Visibility.Collapsed;
        if (!OverviewShortcutPair.TryGetPreviewWarning(hotkey, appExposeHotkey, out string warning, out string error) ||
            !OverviewShortcutPair.TryParse(hotkey, appExposeHotkey, out var pair, out error))
        {
            appExposeShortcut.Content = appExposeHotkey ?? "Record shortcut...";
            exposeHint.Text = error;
            exposeHint.Visibility = Visibility.Visible;
            RefreshRecorderNames();
            return;
        }
        string effective = pair.AppExpose is { } app ? ShortcutText(app) : "Record shortcut...";
        appExposeShortcut.Content = appExposeHotkey ?? effective;
        exposeHint.Text = pair.AppExpose == null
            ? "App Exposé is unavailable because Overview already uses Shift. Record a custom shortcut to use it."
            : isAppExposeAvailable()
                    ? appExposeHotkey == null ? "Follows Overview" : "Custom shortcut"
                    : "App Exposé is unavailable: Windows could not reserve both shortcuts. Choose another shortcut.";
        exposeHint.Visibility = exposeHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var preview = !pair.Normal.IsAltTab && !pair.Normal.IsWinTab && pair.AppExpose == new OverviewHotkey(8, 'W')
            ? appExposePreview : shortcutPreview;
        preview.Text = warning;
        preview.Visibility = Visibility.Visible;
        RefreshRecorderNames();
    }

    private void RefreshRecorderNames()
    {
        string appValue = appExposeHotkey ?? (OverviewShortcutPair.TryParse(hotkey, null, out var pair, out _) &&
            pair.AppExpose is { } app ? ShortcutText(app) : "not configured");
        SetName(shortcut, "Overview shortcut", hotkey);
        SetName(appExposeShortcut, "App Exposé shortcut", appValue);
        void SetName(Button recorder, string label, string value)
            => AutomationProperties.SetName(recorder, $"{label}: {value}" +
                (ReferenceEquals(activeRecorder, recorder) ? $". Recording. {feedback.Text}" : ""));
    }

    private void ReportRecordingError(string error)
    {
        feedback.Tag = "Error";
        feedback.Text = error;
        RefreshRecorderNames();
    }

    private void ChangeOverviewShortcut(string value)
    {
        if (OverviewHotkey.Parse(value) == OverviewHotkey.Parse(source.Hotkey)) return;
        Change(p =>
        {
            p.Hotkey = value;
            p.AppExposeHotkey = null;
        });
    }

    private static string ShortcutText(OverviewHotkey value)
    {
        var key = KeyInterop.KeyFromVirtualKey(value.Key);
        string name = key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(CultureInfo.InvariantCulture),
            Key.Return => "Enter", Key.Next => "PageDown", Key.Prior => "PageUp", _ => key.ToString()
        };
        return ((value.Modifiers & 8) != 0 ? "Win+" : "") +
            ((value.Modifiers & 1) != 0 ? "Ctrl+" : "") +
            ((value.Modifiers & 2) != 0 ? "Alt+" : "") +
            ((value.Modifiers & 4) != 0 ? "Shift+" : "") + name;
    }

    internal void ReportShortcutWarning(string warning)
    {
        feedback.Tag = "Error";
        feedback.Text = warning;
        UIElementAutomationPeer.FromElement(feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void RecordShortcut(object sender, KeyEventArgs e)
    {
        if (!IsRecordingShortcut) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
#if RUST_HYBRID_UI
        e.Handled = PersonalRecordKey(key, KeyInterop.VirtualKeyFromKey(key), Keyboard.Modifiers, true);
#else
        if (key == Key.Tab) { StopRecording(); return; }
        e.Handled = true;
        if (key == Key.Escape) { StopRecording(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;
        RecordShortcut(key, Keyboard.Modifiers);
#endif
    }

    internal void RecordShortcut(Key key, ModifierKeys modifiers)
    {
#if RUST_HYBRID_UI
        PersonalRecordKey(key, KeyInterop.VirtualKeyFromKey(key), modifiers, true);
#else
        if (!IsRecordingShortcut) return;
        if (!CanRecordChord(key, modifiers))
        {
            ReportRecordingError("Include Ctrl, Alt or Win in the shortcut.");
            return;
        }
        SaveRecordedChord(key, modifiers);
#endif
    }

    private bool CanRecordChord(Key key, ModifierKeys modifiers) =>
        (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0 ||
        activeRecorder == shortcut && key == Key.F13 && modifiers == ModifierKeys.None;

    private void SaveRecordedChord(Key key, ModifierKeys modifiers)
    {
        string keyName = key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(CultureInfo.InvariantCulture),
            Key.Return => "Enter", Key.Next => "PageDown", Key.Prior => "PageUp", _ => key.ToString()
        };
        string value = ((modifiers & ModifierKeys.Windows) != 0 ? "Win+" : "") +
            ((modifiers & ModifierKeys.Control) != 0 ? "Ctrl+" : "") +
            ((modifiers & ModifierKeys.Alt) != 0 ? "Alt+" : "") +
            ((modifiers & ModifierKeys.Shift) != 0 ? "Shift+" : "") + keyName;
        bool appRecording = ReferenceEquals(activeRecorder, appExposeShortcut);
        string proposedNormal = appRecording ? hotkey : value;
        string? proposedApp = appRecording ? value : null;
        if (!OverviewShortcutPair.TryParse(proposedNormal, proposedApp, out _, out string error))
        {
            ReportRecordingError(error);
            return;
        }
        StopRecording();
        if (appRecording && source.AppExposeHotkey != value) Change(p => p.AppExposeHotkey = value);
        else if (!appRecording) ChangeOverviewShortcut(value);
    }

    internal void RecordVirtualKey(int virtualKey, int modifiers, bool isKeyDown)
    {
#if !RUST_HYBRID_UI
        if (!IsRecordingShortcut || !isKeyDown) return;
        if (virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5) return;
        if (virtualKey is 0x1B or 0x09) { StopRecording(); return; }
#endif
        var keys = ModifierKeys.None;
        if ((modifiers & 1) != 0) keys |= ModifierKeys.Control;
        if ((modifiers & 2) != 0) keys |= ModifierKeys.Alt;
        if ((modifiers & 4) != 0) keys |= ModifierKeys.Shift;
        if ((modifiers & 8) != 0) keys |= ModifierKeys.Windows;
#if RUST_HYBRID_UI
        PersonalRecordKey(KeyInterop.KeyFromVirtualKey(virtualKey), virtualKey, keys, isKeyDown);
#else
        RecordShortcut(KeyInterop.KeyFromVirtualKey(virtualKey), keys);
#endif
    }

    internal void RefreshStartupPreference()
    {
        bool wasSyncing = syncingControls;
        syncingControls = true;
        try { startup.IsChecked = source.RunOnStartup; }
        finally { syncingControls = wasSyncing; }
    }

    private void BindCompletedChanges()
    {
#if !RUST_HYBRID_UI
        void Check(CheckBox control, Action<AppSettings, bool> set)
        {
            control.Checked += (_, _) => Change(p => set(p, true));
            control.Unchecked += (_, _) => Change(p => set(p, false));
        }
#endif
        void Choose(ComboBox control, Action<AppSettings, string> set)
        {
            control.SelectionChanged += (_, _) =>
            {
                if (control.SelectedItem is ComboBoxItem { Tag: string value }) Change(p => set(p, value));
            };
        }
#if RUST_HYBRID_UI
        BindPersonalEditors();
#else
        Check(hotCorners, (p, value) => p.EnableHotCorners = value);
        Check(minimized, (p, value) => p.ShowMinimizedWindows = value);
        Check(overviewMinimized, (p, value) => p.ShowMinimizedWindowsInOverview = value);
        Check(desktopStrip, (p, value) => p.EnableVirtualDesktopStrip = value);
        Check(liveDesktopCardPreviews, (p, value) => p.ShowLiveDesktopCardPreviews = value);
        Check(otherDesktopPreviews, (p, value) => p.ShowOtherDesktopPreviews = value);
        Check(assignedDesktopWallpapers, (p, value) => p.ShowAssignedDesktopWallpapers = value);
        Check(interactiveDesktopIcons, (p, value) => p.InteractiveDesktopIcons = value);
        Check(fileDragSwitching, (p, value) => p.EnableFileDragSwitching = value);
        Check(reduceAnimations, (p, value) => p.ReduceAnimations = value);
        Check(startup, (p, value) => p.RunOnStartup = value);
#endif
        Choose(position, (p, value) => p.HotCornerPosition = value);
        Choose(selectionBorder, (p, value) => p.SelectionBorderColor = value);
        Choose(overviewMonitors, (p, value) => p.OverviewMonitorScope = value);
        Choose(thumbnailSize, (p, value) => p.ThumbnailSize = value);
#if !RUST_HYBRID_UI
        bool dragging = false;
        void CommitDimming()
        {
            if (dimming.Value != source.BackgroundDimming) Change(p => p.BackgroundDimming = dimming.Value);
        }
        dimming.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
        dimming.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            dragging = false;
            if (!e.Canceled) CommitDimming();
            else
            {
                syncingControls = true;
                try { dimming.Value = source.BackgroundDimming; }
                finally { syncingControls = false; }
            }
        }));
        dimming.ValueChanged += (_, _) => { if (!dragging) CommitDimming(); };
#endif
        delay.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitDelay();
        };
    }

    internal void CommitDelay()
    {
#if RUST_HYBRID_UI
        bool parsed = int.TryParse(delay.Text, out int milliseconds);
        switch (PersonalEdit(RustSettingsModel.Gesture.Delay, source.HotCornerDelay, parsed ? milliseconds : -1))
        {
            case RustSettingsModel.EditAction.Apply: Change(p => p.HotCornerDelay = milliseconds); return;
            case RustSettingsModel.EditAction.ClearError: delay.Tag = null; feedback.Text = ""; return;
            case RustSettingsModel.EditAction.Skip: return;
        }
#else
        if (int.TryParse(delay.Text, out int milliseconds) && milliseconds >= 0)
        {
            if (milliseconds != source.HotCornerDelay) Change(p => p.HotCornerDelay = milliseconds);
            else { delay.Tag = null; feedback.Text = ""; }
        }
        else
#endif
        {
            if (filterScroll.Visibility != Visibility.Visible) categories.SelectedIndex = 2;
            delay.Tag = "Invalid";
            ReportShortcutWarning("Enter a delay of zero or more milliseconds.");
        }
    }

    private void Change(Action<AppSettings> edit)
    {
        if (syncingControls) return;
        var candidate = source.Copy();
        edit(candidate);
        ApplyCompletedChange(candidate);
    }

    private void ApplyCompletedChange(AppSettings candidate, bool reset = false)
    {
        syncingControls = true;
        try
        {
            feedback.Text = "";
            bool applied = apply(candidate);
            string message = feedback.Text;
            if (!applied || reset) RestorePreferences();
            else
            {
                hotkey = source.Hotkey;
                appExposeHotkey = source.AppExposeHotkey;
                RefreshShortcutHint();
            }
            if (!applied || message.Length != 0)
                ReportShortcutWarning(!applied ? "Settings were not applied. Previous preferences are shown." : message);
        }
        finally { syncingControls = false; }
    }

    private void RestorePreferences()
    {
        var preferences = source;
        updatePanel.Children.OfType<UpdatePanel>().FirstOrDefault()?.RefreshAutomaticPreference();
        hotkey = preferences.Hotkey;
        appExposeHotkey = preferences.AppExposeHotkey;
        StopRecording();
        hotCorners.IsChecked = preferences.EnableHotCorners;
        foreach (ComboBoxItem corner in position.Items)
            if (((string)corner.Tag).Equals(preferences.HotCornerPosition, StringComparison.OrdinalIgnoreCase))
                position.SelectedItem = corner;
        delay.Text = preferences.HotCornerDelay.ToString(CultureInfo.CurrentCulture);
        RestoreSelectionBorder(preferences);
        SelectItem(overviewMonitors, preferences.OverviewMonitorScope);
        SelectItem(thumbnailSize, preferences.ThumbnailSize);
        dimming.Value = preferences.BackgroundDimming;
        minimized.IsChecked = preferences.ShowMinimizedWindows;
        overviewMinimized.IsChecked = preferences.ShowMinimizedWindowsInOverview;
        RestoreDesktopPreferences();
        reduceAnimations.IsChecked = preferences.ReduceAnimations;
        startup.IsChecked = preferences.RunOnStartup;
    }

    private void RestoreDesktopPreferences()
    {
        desktopStrip.IsChecked = source.EnableVirtualDesktopStrip;
        liveDesktopCardPreviews.IsChecked = source.ShowLiveDesktopCardPreviews;
        otherDesktopPreviews.IsChecked = source.ShowOtherDesktopPreviews;
        assignedDesktopWallpapers.IsChecked = source.ShowAssignedDesktopWallpapers;
        interactiveDesktopIcons.IsChecked = source.InteractiveDesktopIcons;
        fileDragSwitching.IsChecked = source.EnableFileDragSwitching;
    }

    private void RestoreSelectionBorder(AppSettings preferences)
    {
        foreach (ComboBoxItem color in selectionBorder.Items)
            if (((string)color.Tag).Equals(preferences.SelectionBorderColor, StringComparison.OrdinalIgnoreCase))
                selectionBorder.SelectedItem = color;
    }

    private static void SelectItem(ComboBox control, string value)
    {
        foreach (ComboBoxItem item in control.Items)
            if (Equals(item.Tag, value)) control.SelectedItem = item;
    }
}
