using System.Windows.Threading;

namespace WindowScatter;

public partial class MainWindow
{
    private bool metadataRunning, metadataRequested;

    // One reader across all displays. A rebuild replaces pending work, never waits for a provider.
    private async void QueueOverviewMetadata()
    {
        metadataRequested = true;
        if (metadataRunning) return;
        metadataRunning = true;
        try
        {
            while (metadataRequested)
            {
                metadataRequested = false;
                await LoadOverviewMetadataAsync(ApplicationIdentityReader.ReadApplicationName);
            }
        }
        catch (InvalidOperationException error) { AbortOverview(error); }
        finally { metadataRunning = false; }
    }

    private async Task LoadOverviewMetadataAsync(Func<uint, string?> readName)
    {
        int generation = scatterInteraction.Generation;
        bool Current() => !metadataRequested && !isClosing && scatterInteraction.IsOpen &&
            generation == scatterInteraction.Generation && !isTransitioning && !movingWindow;

        await Dispatcher.Yield(DispatcherPriority.Background);
        if (!Current()) return;
        var items = views.SelectMany(view => view.overviewSources.Join(view.ViewThumbs,
            source => source.Identity, thumb => thumb.Identity, (source, thumb) => (view, source, thumb))).ToArray();

        bool StillPresent(MainWindow view, WindowInfo source, WindowThumb thumb) =>
            view.overviewSources.Contains(source) && view.ViewThumbs.Contains(thumb) &&
            thumb.Title == source.Title && windowActivation.Capture(source.Handle) == source.Identity;

        // Make app searches usable before any potentially slow WM_GETICON calls.
        foreach (var process in items.Where(i => !i.source.ApplicationNameResolved).GroupBy(i => i.source.Identity.ProcessId))
        {
            if (!Current()) return;
            uint pid = process.Key;
            string? name = await Task.Run(() => readName(pid));
            if (!Current()) return;
            bool reveal = false;
            string folded = OverviewTitleSearch.Fold(searchQuery);
            foreach (var (view, source, thumb) in process)
            {
                if (!StillPresent(view, source, thumb)) continue;
                source.ApplicationNameResolved = true;
                if (name == null) continue;
                source.ApplicationName = name;
                thumb.UpdateSourceLabels(source);
                reveal |= IsSearching && thumb.IsFiltered && thumb.MatchesTitle(folded);
            }
            if (reveal)
            {
                InvalidateNavigation();
                RefreshSearchResults(metadataOnly: true);
            }
        }

        foreach (var (view, source, thumb) in items)
        {
            if (!Current()) return;
            if (thumb.MinimizedButton is not { IconResolved: false } button || view.minimizedStrip == null ||
                !StillPresent(view, source, thumb)) continue;
            var readIcon = view.minimizedStrip.ReadIcon;
            var identity = source.Identity;
            var activation = windowActivation;
            var icon = await Task.Run(() => activation.Capture(identity.Handle) == identity ? readIcon(identity.Handle) : null);
            if (!Current()) return;
            if (StillPresent(view, source, thumb)) button.SetApplicationIcon(icon);
        }
    }
}
