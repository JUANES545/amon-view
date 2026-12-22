using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace WindowScatter;

internal sealed class AdministratorConsent : Window
{
    private bool accepted;

    internal AdministratorConsent()
    {
        Title = "Amon View (Protected)";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = Math.Min(460, SystemParameters.WorkArea.Width);
        MaxHeight = SystemParameters.WorkArea.Height;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "Run Amon View as administrator?", TextWrapping = TextWrapping.Wrap,
            FontSize = 18, FontWeight = FontWeights.SemiBold });
        const string scope = "Amon View can control administrator windows until you quit. Settings will be read-only. " +
            "Virtual desktop actions, desktop icons and file drags will be off. This choice is not saved.";
        panel.Children.Add(new TextBlock { Text = scope, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16) });
        var cancel = new Button { Content = "Cancel", IsDefault = true, IsCancel = true, MinHeight = 36 };
        var allow = new Button { Content = "Run as administrator for this session", MinHeight = 36, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(cancel);
        panel.Children.Add(allow);
        AutomationProperties.SetHelpText(allow, scope + " Click or focus this button and press Space or Enter.");
        Loaded += (_, _) => cancel.Focus();
        cancel.Click += (_, _) => Close();

        // Inspect the original HWND message, before WPF routes or forwards input.
        // Never reuse a source classification for a later Click or automation event.
        bool pressed = false;
        nint handle = 0;
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(MouseMessage);
            ComponentDispatcher.ThreadFilterMessage += KeyMessage;
        };
        Closed += (_, _) => ComponentDispatcher.ThreadFilterMessage -= KeyMessage;
        Deactivated += (_, _) => pressed = false;
        allow.LostMouseCapture += (_, _) => pressed = false;

        nint MouseMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
        {
            const int down = 0x0201, up = 0x0202;
            if (message is not (down or up)) return 0;
            bool start = pressed;
            pressed = false;
            if (handled || !IsActive || !HardwareInput(Device.Mouse)) return 0;
            var pixels = new Point((short)lParam, (short)(lParam >> 16));
            var point = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformFromDevice.Transform(pixels);
            if (InputHitTest(point) is not DependencyObject hit || (hit != allow && !allow.IsAncestorOf(hit))) return 0;
            if (message == down) pressed = true;
            else if (start && allow.IsMouseCaptured && allow.IsPressed)
            {
                handled = true;
                Accept();
            }
            return 0;
        }

        void KeyMessage(ref MSG message, ref bool handled)
        {
            const int keyDown = 0x0100, space = 0x20, enter = 0x0D;
            if (handled || message.hwnd != handle || message.message != keyDown ||
                (int)message.wParam is not (space or enter) || (message.lParam & (1 << 30)) != 0 ||
                !allow.IsKeyboardFocused || !IsActive || Keyboard.Modifiers != ModifierKeys.None ||
                !HardwareInput(Device.Keyboard)) return;
            handled = true;
            Accept();
        }
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(hint, AutomationLiveSetting.Assertive);
        panel.Children.Add(hint);
        allow.Click += (_, _) => hint.Text = "Amon View could not verify your input. Use a mouse or keyboard, or cancel.";
    }

    private void Accept()
    {
        accepted = true;
        Close();
    }

    internal static bool Confirm(Application app)
    {
        // This is the first window. Closing it must not shut down a confirmed launch.
        var mode = app.ShutdownMode;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var prompt = new AdministratorConsent();
            prompt.ShowDialog();
            return prompt.accepted;
        }
        finally { app.ShutdownMode = mode; }
    }

    private enum Device { Keyboard = 1, Mouse = 2 }

    private static bool HardwareInput(Device device) =>
        GetCurrentInputMessageSource(out var source) && source.Device == device && source.Origin == 1; // IMO_HARDWARE

    [StructLayout(LayoutKind.Sequential)]
    private struct InputSource { public Device Device; public int Origin; }

    [DllImport("user32.dll")]
    private static extern bool GetCurrentInputMessageSource(out InputSource source);
}
