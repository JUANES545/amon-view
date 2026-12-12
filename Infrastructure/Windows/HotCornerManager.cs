using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace WindowScatter
{
    internal class HotCornerManager
    {
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private readonly DispatcherTimer timer;
        private readonly Action onHotCornerTriggered;
        private readonly AppSettings settings;
        private bool monitorUnavailable;
        private (IntPtr Handle, int Left, int Top, int Width, int Height) lastMonitor;
#if RUST_HYBRID_UI
        private RustWindowActions.Dwell dwell;
#else
        private DateTime? cornerEnteredTime = null;
        private bool isInCorner = false;
        private const int CORNER_THRESHOLD = 5;
        private bool isOnCooldown = false;
#endif

        public HotCornerManager(AppSettings settings, Action onTriggered)
        {
            this.settings = settings;
            this.onHotCornerTriggered = onTriggered;

            timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(50);
            timer.Tick += Timer_Tick;
        }

        public void Start()
        {
            if (settings.EnableHotCorners)
            {
                timer.Start();
            }
        }

        public void Stop()
        {
            timer.Stop();
            ResetDwell();
        }

        private void ResetDwell()
        {
#if RUST_HYBRID_UI
            dwell.Phase = 0;
#else
            cornerEnteredTime = null;
            isInCorner = false;
#endif
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            if (!settings.EnableHotCorners)
                return;

            POINT cursorPos;
            if (!GetCursorPos(out cursorPos))
            {
                ResetDwell();
                return;
            }

            Sample(cursorPos.X, cursorPos.Y, MonitorHelper.GetMonitorFromPoint);
        }

        internal void Sample(int x, int y, Func<int, int, MonitorHelper.MonitorBounds> readMonitor)
        {
            // Per-monitor detection: with a secondary monitor on the left,
            // cursor X is negative there, so testing against the primary
            // screen size would fire along the whole top edge (#13).
            MonitorHelper.MonitorBounds monitor;
            try { monitor = readMonitor(x, y); }
            catch (System.ComponentModel.Win32Exception error)
            {
                // This sample has no trustworthy bounds (e.g. unplug between lookup and GetMonitorInfo).
                if (!monitorUnavailable)
                    System.Diagnostics.Trace.TraceWarning($"Skipped hot-corner monitor sample (Win32 {error.NativeErrorCode}).");
                monitorUnavailable = true;
                ResetDwell();
                return;
            }
            monitorUnavailable = false;

            // MonitorFromPoint can return the nearest monitor even when the point is in a gap.
            if (x < monitor.Left || x >= monitor.Right || y < monitor.Top || y >= monitor.Bottom)
            {
                ResetDwell();
                return;
            }

            var context = (monitor.Handle, monitor.Left, monitor.Top, monitor.Width, monitor.Height);
            if (lastMonitor != context)
            {
                ResetDwell();
                lastMonitor = context;
            }

#if RUST_HYBRID_UI
            if (RustWindowActions.Tick(ref dwell, monitor, x, y, settings)) onHotCornerTriggered();
#else
            bool inCornerNow = IsInHotCorner(new POINT { X = x, Y = y }, monitor);

            if (inCornerNow && !isInCorner)
            {
                isInCorner = true;
                cornerEnteredTime = DateTime.Now;
            }
            else if (inCornerNow && isInCorner)
            {
                if (cornerEnteredTime.HasValue)
                {
                    var elapsed = (DateTime.Now - cornerEnteredTime.Value).TotalMilliseconds;
                    if (elapsed >= settings.HotCornerDelay)
                    {
                        if (isOnCooldown)
                            return;

                        isOnCooldown = true;
                        cornerEnteredTime = null;
                        // One activation per entry. Staying in the corner must
                        // not toggle the overview off when cooldown expires.
                        onHotCornerTriggered?.Invoke();

                        var cooldownTimer = new DispatcherTimer();
                        cooldownTimer.Interval = TimeSpan.FromSeconds(2);
                        cooldownTimer.Tick += (s, args) =>
                        {
                            isOnCooldown = false;
                            cooldownTimer.Stop();
                        };
                        cooldownTimer.Start();
                    }
                }
            }
            else if (!inCornerNow && isInCorner)
            {
                isInCorner = false;
                cornerEnteredTime = null;
            }
#endif
        }

#if !RUST_HYBRID_UI
        private bool IsInHotCorner(POINT cursor, MonitorHelper.MonitorBounds monitor)
        {
            switch (settings.HotCornerPosition.ToLower())
            {
                case "topleft":
                    return cursor.X <= monitor.Left + CORNER_THRESHOLD && cursor.Y <= monitor.Top + CORNER_THRESHOLD;

                case "topright":
                    return cursor.X >= monitor.Right - CORNER_THRESHOLD && cursor.Y <= monitor.Top + CORNER_THRESHOLD;

                case "bottomleft":
                    return cursor.X <= monitor.Left + CORNER_THRESHOLD && cursor.Y >= monitor.Bottom - CORNER_THRESHOLD;

                case "bottomright":
                    return cursor.X >= monitor.Right - CORNER_THRESHOLD && cursor.Y >= monitor.Bottom - CORNER_THRESHOLD;

                default:
                    return false;
            }
        }
#endif
    }
}
