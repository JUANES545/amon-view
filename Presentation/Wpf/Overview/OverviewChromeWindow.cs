using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    public sealed class OverviewDesktopButton : Button
    {
        internal Func<int?>? ActionGeneration { get; set; }
        internal int? AvailableGeneration => IsVisible && IsEnabled ? ActionGeneration?.Invoke() : null;
        private int? pointerGeneration;
        private bool staleRelease;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            pointerGeneration = AvailableGeneration;
            if (pointerGeneration is null) { e.Handled = true; return; }
            base.OnMouseLeftButtonDown(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            staleRelease = pointerGeneration is not { } generation || AvailableGeneration != generation;
            pointerGeneration = null;
            try { base.OnMouseLeftButtonUp(e); }
            finally { staleRelease = false; }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            pointerGeneration = null;
            base.OnLostMouseCapture(e);
        }

        protected override void OnClick()
        {
            if (!staleRelease && AvailableGeneration.HasValue) base.OnClick();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new DesktopActionPeer(this);

        private sealed class DesktopActionPeer(OverviewDesktopButton owner) : ButtonAutomationPeer(owner), IInvokeProvider
        {
            protected override bool IsEnabledCore() => owner.AvailableGeneration.HasValue;
            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

            public void Invoke() => owner.Dispatcher.Invoke(() =>
            {
                if (owner.AvailableGeneration is not { } generation) throw new ElementNotEnabledException();
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (owner.AvailableGeneration == generation) owner.OnClick();
                }));
            });
        }

        // Space belongs to overview preview, including stale key routes to this control.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Space) { e.Handled = true; return; }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.Space) { e.Handled = true; return; }
            base.OnKeyUp(e);
        }
    }

    // DWM thumbnails cover their destination HWND's WPF content. Chrome therefore
    // has its own owned surface above that HWND, never a thumbnail relationship.
    internal sealed class OverviewChromeWindow : Window
    {
        private readonly Window overviewHost;

        public OverviewChromeWindow(Window owner, UIElement content)
        {
            overviewHost = owner;
            Title = "Amon View controls";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            // Layered-window pixels with alpha 0 pass native mouse input through.
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ShowInTaskbar = false;
            Topmost = true;
            Content = content;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            // MainWindow initializes its HWND before creating this surface's HWND.
            Owner = overviewHost;
            base.OnSourceInitialized(e);
            IntPtr handle = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(handle, GWL_EXSTYLE);
            SetWindowLong(handle, GWL_EXSTYLE, style | WS_EX_TOOLWINDOW);
        }

        public void ShowAt(int left, int top, int width, int height, double dpiScale, bool activate = true)
        {
            bool opening = !IsVisible;
            Left = left / dpiScale;
            Top = top / dpiScale;
            Width = width / dpiScale;
            Height = height / dpiScale;
            if (opening) { ShowActivated = activate; Show(); }
            if (!SetWindowPos(new WindowInteropHelper(this).Handle, HWND_TOPMOST,
                left, top, width, height, SWP_SHOWWINDOW | (opening && activate ? 0 : SWP_NOACTIVATE)))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),
                    "Could not position the overview controls above the thumbnails.");
            if (opening && activate)
            {
                Activate();
                Focus();
            }
        }
    }
}
