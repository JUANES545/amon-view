#if RUST_HYBRID_UI
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace WindowScatter;

internal sealed partial class SettingsWindow
{
    internal bool IsNativeSettingsPopupActive { get; private set; }
    private int personalDimmingDrag;

    private void InstallPersonalEditors()
    {
        var templates = new ResourceDictionary
        {
            Source = new Uri("/MissionView;component/Presentation/Wpf/Settings/PersonalEditors.xaml", UriKind.Relative)
        };
        foreach (var box in new[] { hotCorners, overviewMinimized, minimized, reduceAnimations,
            desktopStrip, liveDesktopCardPreviews, otherDesktopPreviews, assignedDesktopWallpapers, interactiveDesktopIcons,
            fileDragSwitching, startup })
            box.Template = (ControlTemplate)templates["PersonalCheck"];
        searchBox.Template = delay.Template = (ControlTemplate)templates["PersonalText"];
        dimming.Template = (ControlTemplate)templates["PersonalDimming"];
    }

    private RustSettingsModel.WindowAction PersonalWindowKey(Key key, ModifierKeys modifiers)
    {
        if (key is not (Key.K or Key.Escape)) return RustSettingsModel.WindowAction.Pass;
        var context = RustSettingsModel.KeyContext.None;
        if (IsRecordingShortcut) context |= RustSettingsModel.KeyContext.Recording;
        if (searchBox.Text.Length != 0 || searchArea.IsKeyboardFocusWithin) context |= RustSettingsModel.KeyContext.Search;
        if (filterScroll.Visibility == Visibility.Visible) context |= RustSettingsModel.KeyContext.Filtered;
        if (position.IsDropDownOpen || selectionBorder.IsDropDownOpen || overviewMonitors.IsDropDownOpen || thumbnailSize.IsDropDownOpen)
            context |= RustSettingsModel.KeyContext.Dropdown;
        if (contextualHelp.Any(help => help.Detail.Visibility == Visibility.Visible)) context |= RustSettingsModel.KeyContext.Help;
        return RustSettingsModel.WindowKey(KeyInterop.VirtualKeyFromKey(key), (int)modifiers, context);
    }

    private bool PersonalRecordKey(Key key, int vk, ModifierKeys modifiers, bool down)
    {
        if (!IsRecordingShortcut) return false;
        var action = RustSettingsModel.RecorderKey(vk, down, CanRecordChord(key, modifiers));
        switch (action)
        {
            case RustSettingsModel.RecorderAction.Traverse: StopRecording(); return false;
            case RustSettingsModel.RecorderAction.Cancel: StopRecording(); break;
            case RustSettingsModel.RecorderAction.RequireModifier: ReportRecordingError("Include Ctrl, Alt or Win in the shortcut."); break;
            case RustSettingsModel.RecorderAction.Record: SaveRecordedChord(key, modifiers); break;
        }
        return true;
    }

    private RustSettingsModel.EditAction PersonalEdit(RustSettingsModel.Gesture gesture, double committed, double proposed) =>
        RustSettingsModel.Edit(gesture, syncingControls, committed, proposed, ref personalDimmingDrag);

    private void BindPersonalEditors()
    {
        void Check(CheckBox box, Func<AppSettings, bool> get, Action<AppSettings, bool> set)
        {
            void Changed(object sender, RoutedEventArgs e)
            {
                bool value = box.IsChecked == true;
                var action = PersonalEdit(RustSettingsModel.Gesture.Toggle, get(source) ? 1 : 0, value ? 1 : 0);
                if (action == RustSettingsModel.EditAction.Apply) Change(p => set(p, value));
            }
            box.Checked += Changed;
            box.Unchecked += Changed;
        }
        Check(hotCorners, p => p.EnableHotCorners, (p, v) => p.EnableHotCorners = v);
        Check(overviewMinimized, p => p.ShowMinimizedWindowsInOverview, (p, v) => p.ShowMinimizedWindowsInOverview = v);
        Check(minimized, p => p.ShowMinimizedWindows, (p, v) => p.ShowMinimizedWindows = v);
        Check(reduceAnimations, p => p.ReduceAnimations, (p, v) => p.ReduceAnimations = v);
        Check(desktopStrip, p => p.EnableVirtualDesktopStrip, (p, v) => p.EnableVirtualDesktopStrip = v);
        Check(liveDesktopCardPreviews, p => p.ShowLiveDesktopCardPreviews, (p, v) => p.ShowLiveDesktopCardPreviews = v);
        Check(otherDesktopPreviews, p => p.ShowOtherDesktopPreviews, (p, v) => p.ShowOtherDesktopPreviews = v);
        Check(assignedDesktopWallpapers, p => p.ShowAssignedDesktopWallpapers, (p, v) => p.ShowAssignedDesktopWallpapers = v);
        Check(interactiveDesktopIcons, p => p.InteractiveDesktopIcons, (p, v) => p.InteractiveDesktopIcons = v);
        Check(fileDragSwitching, p => p.EnableFileDragSwitching, (p, v) => p.EnableFileDragSwitching = v);
#if AMON_PRODUCTION
        Check(startup, p => p.RunOnStartup, (p, v) => p.RunOnStartup = v);
#else
        void Locked(object sender, RoutedEventArgs e)
        {
            if (PersonalEdit(RustSettingsModel.Gesture.LockedToggle, source.RunOnStartup ? 1 : 0, startup.IsChecked == true ? 1 : 0)
                == RustSettingsModel.EditAction.Restore) RefreshStartupPreference();
        }
        startup.Checked += Locked;
        startup.Unchecked += Locked;
#endif
        void Dimming(RustSettingsModel.Gesture gesture)
        {
            double proposed = dimming.Value;
            switch (PersonalEdit(gesture, source.BackgroundDimming, proposed))
            {
                case RustSettingsModel.EditAction.Apply: Change(p => p.BackgroundDimming = proposed); break;
                case RustSettingsModel.EditAction.Restore: dimming.Value = source.BackgroundDimming; break;
            }
        }
        dimming.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => Dimming(RustSettingsModel.Gesture.DragBegin)));
        dimming.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
            Dimming(e.Canceled ? RustSettingsModel.Gesture.DragCancel : RustSettingsModel.Gesture.DragEnd)));
        dimming.ValueChanged += (_, _) => Dimming(RustSettingsModel.Gesture.Dimming);
    }

    private void WithNativeSettingsPopup(Action interact)
    {
        if (IsNativeSettingsPopupActive) return;
        IsNativeSettingsPopupActive = true;
        try
        {
            ComponentDispatcher.PushModal();
            try { interact(); }
            finally { ComponentDispatcher.PopModal(); }
        }
        finally { IsNativeSettingsPopupActive = false; }
    }

    // Keep the WPF selector for closed-field navigation, UIA Selection/ExpandCollapse,
    // search reparenting and rollback. Only explicit user drop-down gestures use HMENU.
    private void BindPersonalChoice(ComboBox choice)
    {
        choice.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (choice.IsDropDownOpen) return;
            e.Handled = true;
            WithNativeSettingsPopup(OpenChoice);
        };
        choice.PreviewKeyDown += (_, e) =>
        {
            if (choice.IsDropDownOpen) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!(Keyboard.Modifiers == ModifierKeys.None && key is Key.F4 or Key.Space) &&
                !(Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Down or Key.Up)) return;
            e.Handled = true;
            WithNativeSettingsPopup(OpenChoice);
        };

        void OpenChoice()
        {
            choice.Focus();
            var start = choice.PointToScreen(new Point());
            var end = choice.PointToScreen(new Point(choice.ActualWidth, choice.ActualHeight));
            var anchor = new ChoiceBounds((int)Math.Floor(start.X), (int)Math.Floor(start.Y),
                (int)Math.Ceiling(end.X), (int)Math.Ceiling(end.Y));
            var labels = choice.Items.Cast<ComboBoxItem>().Select(item => (string)item.Content).ToArray();
            int error = amon_settings_choose(new WindowInteropHelper(this).Handle, anchor,
                labels, labels.Length, choice.SelectedIndex, out int selected);
            if (error != 0) ReportNativeSettingsError("open the choices", error);
            else if (selected >= 0 && choice.IsEnabled && choice.IsVisible)
                choice.SelectedIndex = selected;
        }
    }

    private bool ConfirmPersonalReset()
    {
        bool confirmed = false;
        WithNativeSettingsPopup(() =>
        {
            int error = amon_settings_confirm_reset(new WindowInteropHelper(this).Handle,
                ResetPrompt, "Reset settings", out int answer);
            if (error != 0) ReportNativeSettingsError("open the reset confirmation", error);
            else confirmed = answer == 1;
        });
        return confirmed;
    }

    private void ReportNativeSettingsError(string action, int error)
    {
        string message = $"Could not {action}: {new Win32Exception(error).Message}";
        Trace.TraceError($"{message} (Win32 {error}).");
        ReportShortcutWarning(message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ChoiceBounds(int Left, int Top, int Right, int Bottom);

    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int amon_settings_choose(nint owner, ChoiceBounds anchor,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 3)] string[] labels,
        int count, int current, out int selected);

    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    private static extern int amon_settings_confirm_reset(nint owner, string body, string title, out int confirmed);
}
#endif
