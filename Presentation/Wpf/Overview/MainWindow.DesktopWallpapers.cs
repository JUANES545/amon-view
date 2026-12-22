using System.Windows;
using System.Windows.Media.Imaging;

namespace WindowScatter;

public partial class MainWindow
{
    private readonly AssignedWallpaperRefresh<BitmapSource> assignedWallpapers = new(() => Environment.TickCount64);

    private void InvalidateDesktopWallpapers()
    {
        assignedWallpapers.Invalidate();
        ClearDesktopWallpaperImages();
    }

    private void SuspendDesktopWallpapers()
    {
        assignedWallpapers.ObservationUnavailable();
        ClearDesktopWallpaperImages();
    }

    private void ClearDesktopWallpaperImages()
    {
        foreach (var view in views) view.virtualDesktopStrip?.SetAssignedWallpapers(null);
    }

    private bool CanReadDesktopWallpapers(int generation) => CanObserveDesktops(generation) &&
        desktopCardNotifications && !desktopCardsLocked && settings.ShowAssignedDesktopWallpapers &&
        !SystemParameters.HighContrast && !services.Desktops.Pending;

    private async Task RefreshDesktopWallpapersAsync(int generation, DesktopSnapshot observed)
    {
        if (!CanReadDesktopWallpapers(generation) || services.Desktops.DisplaySnapshot is not { } snapshot ||
            !observed.Matches(snapshot)) return;
        bool Current() => CanReadDesktopWallpapers(generation) && ReferenceEquals(snapshot, services.Desktops.DisplaySnapshot) &&
            views.Any(v => v.virtualDesktopStrip?.CanApplyWallpapers(snapshot) == true);
        try
        {
            await assignedWallpapers.RefreshAsync(snapshot, observed, Current,
                (ids, token) => Task.Run(() => DesktopWallpaperImages.Read(ids, token)), () => ConfirmPrivateDesktopAsync(snapshot, generation),
                images =>
                {
                    foreach (var view in views)
                        if (view.virtualDesktopStrip is { } strip && strip.CanApplyWallpapers(snapshot)) strip.SetAssignedWallpapers(images);
                });
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceWarning($"Desktop wallpapers were unavailable ({e.GetType().Name}).");
        }
    }
}
