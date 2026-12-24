using System.Windows;
using System.Windows.Controls;
using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    public partial class MainWindow
    {
        private MinimizedWindowStrip? minimizedStrip;
        private List<WindowInfo> overviewSources = [];
        private IEnumerable<WindowThumb> ViewThumbs => windowThumbs.Concat(minimizedStrip?.Thumbs ?? []);
        private double OverviewContentHeight => monitorPixelHeight - (minimizedStrip?.Geometry.ReservedHeight ?? 0) * currentDpiScale;
        private bool reserveDesktopBand { get; set; }
        private bool desktopBandEligible;
        private double attemptedDesktopBand = WindowLayoutCalculator.ToolbarHeight;
        private double appliedDesktopBand = WindowLayoutCalculator.ToolbarHeight;
        private double OverviewToolbarHeight => appliedDesktopBand;
        private bool IncludeMinimizedWindows => coordinator.showMinimizedWindows;

        private void ClearDesktopBand()
        {
            reserveDesktopBand = false;
            appliedDesktopBand = attemptedDesktopBand = WindowLayoutCalculator.ToolbarHeight;
            SearchPanel.MaxHeight = double.PositiveInfinity;
            virtualDesktopStrip?.Render(null, false);
        }

        private static bool IsOverviewShelfTargetAvailable(IntPtr handle) =>
            IsWindowVisible(handle) && IsWindowEnabled(handle) &&
            DwmGetWindowAttributeInt(handle, DWMWA_CLOAKED, out int cloaked, sizeof(int)) >= 0 &&
            cloaked == 0 && CurrentVirtualDesktop.Contains(handle);

        private void RebuildThumbnails(IReadOnlyList<IntPtr> sourceOrder, List<WindowInfo> windows, bool settled,
            bool retainExisting = false)
        {
            windows = windows.Where(w => IncludeMinimizedWindows || !w.WasMinimized).ToList();
            InvalidateNavigation();
            animationManager.StopAllAnimations();
            if (!retainExisting) thumbnailManager.CleanupAllThumbnails();
            enumeratedWindowCount = windows.Count;
            var minimized = windows.Where(w => w.WasMinimized).ToList();
            if (!retainExisting || (minimizedStrip == null ? minimized.Count != 0 : !minimizedStrip.CanKeepWindows(minimized)))
                RebuildMinimizedStrip(minimized, settled);
            if (!retainExisting) RefreshOverviewPresentation(SystemParameters.HighContrast, SystemParameters.ClientAreaAnimation);
            var calculator = LayoutCalculatorForDisplay();
            var normal = windows.Where(w => !w.WasMinimized).ToList();
            List<WindowLayout> layouts;
            reserveDesktopBand = desktopBandEligible && settings.EnableVirtualDesktopStrip;
            appliedDesktopBand = attemptedDesktopBand = PlannedDesktopBand();
            reserveDesktopBand &= appliedDesktopBand > WindowLayoutCalculator.ToolbarHeight;
            if (reserveDesktopBand)
            {
                layouts = calculator.CalculateLayoutsWithOptionalToolbar(normal, monitor.Width, OverviewContentHeight,
                    currentDpiScale, settings.ThumbnailSize, OverviewToolbarHeight, out bool usedBand);
                if (!usedBand)
                {
                    System.Diagnostics.Trace.TraceWarning("The desktop strip does not fit alongside the window previews on this display.");
                    reserveDesktopBand = false;
                    appliedDesktopBand = WindowLayoutCalculator.ToolbarHeight;
                    LayoutSearchPanel(Width, Height);
                }
            }
            else layouts = calculator.CalculateLayouts(normal, monitor.Width, OverviewContentHeight,
                currentDpiScale, settings.ThumbnailSize);
            thumbnailManager.SourceOrder = sourceOrder;
            string foldedQuery = OverviewTitleSearch.Fold(coordinator.searchQuery);
            thumbnailManager.RegisterThumbnails(layouts, animationManager, currentDpiScale, settled, foldedQuery,
                retainExisting);
            minimizedStrip?.ApplyTitleFilter(foldedQuery);
            LayoutCalculatorForDisplay().KeepRegisteredIdentities(windowThumbs.Select(t => t.Identity));
            windowSwitcher = new WindowSwitcher(thumbnailManager, animationManager, windowThumbs, layouts);
            if (!retainExisting && !coordinator.drag.IsPressed && coordinator.selectedWindowHandle != IntPtr.Zero &&
                coordinator.ViewFor(coordinator.selectedWindowHandle) == null)
                coordinator.SelectWindow(IntPtr.Zero);
            ChromeCanvas.Visibility = Visibility.Visible;
            overviewSources = windows;
            RefreshEmptyOverview(windows.Count);
            MoveStatus.Text = IdleMoveStatus;
            if (!settled) return;
            thumbnailManager.CompleteTransition(currentDpiScale, selectedWindowHandle);
            minimizedStrip?.SetSelectionOutlinesVisible(true);
            animationManager.StartKeepAlive();
        }

        private void RefreshEmptyOverview(int windowCount)
        {
            string destinationHint = views.Count > 1 ? "\nDrop a window here." : "";
            EmptyMessage.Text = windowCount == 0 ? coordinator.appExposeRequest != null
                ? "No windows from this application on this display." + destinationHint
                : "No windows on this display." + destinationHint :
                "Window previews unavailable." + destinationHint;
            EmptyMessage.Visibility = !ViewThumbs.Any() ? Visibility.Visible : Visibility.Hidden;
        }

        private void RebuildMinimizedStrip(List<WindowInfo> minimized, bool settled)
        {
            CleanupMinimizedStrip();
            if (minimized.Count == 0) return;
            minimizedStrip = new MinimizedWindowStrip(minimized, monitor.Width / currentDpiScale,
                monitor.Height / currentDpiScale, currentDpiScale, OnMinimizedClicked, OnWindowHovered,
                effectsEnabled: () => !settings.ReduceAnimations, selected: handle =>
                {
                    if (!scatterInteraction.IsOpen || AnyAnimating || isScatterActive || isTransitioning ||
                        coordinator.movingWindow || coordinator.navigationPending || coordinator.drag.IsPressed)
                        throw new InvalidOperationException("Window selection is unavailable during an overview transition.");
                    coordinator.SelectWindow(handle);
                }, selectionBorderColor: () => settings.SelectionBorderColor)
            { Visibility = settled ? Visibility.Visible : Visibility.Hidden };
            minimizedStrip.SetSelectionOutlinesVisible(settled);
            foreach (var thumb in minimizedStrip.Thumbs) ConfigureCloseInput(thumb);
            minimizedStrip.ApplyPalette(SystemParameters.HighContrast);
            Panel.SetZIndex(minimizedStrip, 2);
            ChromeCanvas.Children.Add(minimizedStrip);
        }

        private void OnMinimizedClicked(IntPtr handle)
        {
            if (!scatterInteraction.IsOpen || AnyAnimating || isScatterActive || isTransitioning || coordinator.movingWindow) return;
#if RUST_HYBRID_UI
            if (minimizedStrip?.Thumbs.FirstOrDefault(t => t.WindowHandle == handle && !t.IsFiltered) is not { } target ||
                windowActivation.Capture(handle) != target.Identity) return;
#endif
            coordinator.SelectWindow(handle);
            OnWindowClicked(handle);
        }

        private void CleanupMinimizedStrip()
        {
            if (minimizedStrip != null)
            {
                minimizedStrip.IsEnabled = false;
                minimizedStrip.SetSelected(IntPtr.Zero);
                ChromeCanvas.Children.Remove(minimizedStrip);
            }
            minimizedStrip = null;
            InvalidateNavigation();
        }
    }
}
