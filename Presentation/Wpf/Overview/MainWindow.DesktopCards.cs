using System.Windows;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private const int SessionChange = 0x02B1;
    private const int MaxCardWindowsPerDisplay = 6, MaxCardWindows = 24;
    private readonly DesktopCardSurface desktopCardSurface = new();
    private bool desktopCardNotifications, sessionLocked, sessionDisconnected;
    private bool desktopCardsLocked => sessionLocked || sessionDisconnected;
    private Task<HashSet<WindowActivationTarget>>? desktopCardVerification;
    private bool desktopCardRefreshPending;
    private int desktopCardVersion;
    private int cardViewportVersion;

    private void OnDesktopCardViewportChanged()
    {
        cardViewportVersion++;
        ClearDesktopCard();
    }

    private bool verifiedCard;
    private void MarkDesktopCard(bool verified)
    {
        verifiedCard = verified;
        virtualDesktopStrip?.SetVerifiedPreview(verified, verified && overviewSources.Count == 0);
    }
    private void ClearDesktopCard() { desktopCardSurface.Dispose(); MarkDesktopCard(false); }

    private PhysicalWindowRect? CardAperture()
    {
        if (!reserveDesktopBand || virtualDesktopStrip is not { IsVisible: true } strip) return null;
        var r = strip.VisiblePreviewBounds();
        return r.IsEmpty ? null : DesktopCardGeometry.PixelBounds(r.Left, r.Top, r.Right, r.Bottom);
    }

    private sealed record CardBatch(MainWindow View, List<WindowInfo> Sources, int ViewportVersion, PhysicalWindowRect Aperture,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] Selected)
    {
        internal bool IsCurrent() => ReferenceEquals(Sources, View.overviewSources) &&
            ViewportVersion == View.cardViewportVersion && View.CardAperture() is { } current && current.Equals(Aperture);
    }

    private void InvalidateDesktopCards()
    {
        coordinator.desktopCardVersion++;
        foreach (var view in views) view.ClearDesktopCard();
    }

    private void OnDesktopCardLayoutUpdated(object? sender, EventArgs e)
    {
        if (!desktopCardSurface.IsShowing && !verifiedCard) return;
        if (!settings.EnableVirtualDesktopStrip || !settings.ShowLiveDesktopCardPreviews || SystemParameters.HighContrast)
        {
            ClearDesktopCard();
            return;
        }
        var aperture = CardAperture();
        desktopCardSurface.DiscardIfMoved(aperture);
        if (aperture == null || (!desktopCardSurface.IsShowing && overviewSources.Count != 0)) MarkDesktopCard(false);
    }

    private bool CanPreviewDesktopCards(int generation) => CanObserveDesktops(generation) &&
        desktopCardNotifications && !desktopCardsLocked && settings.ShowLiveDesktopCardPreviews &&
        !SystemParameters.HighContrast && CanReconcileOverviewWindows &&
        scatterInteraction.IsOwnWindow(GetForegroundWindow());

    private async Task RefreshDesktopCardsAsync(int generation)
    {
        if (!CanPreviewDesktopCards(generation))
        {
            if (views.Any(v => v.verifiedCard || v.desktopCardSurface.IsShowing)) InvalidateDesktopCards();
            return;
        }
        if (services.Desktops.Snapshot is not { } snapshot || overviewDesktop != snapshot.Active)
        {
            InvalidateDesktopCards();
            return;
        }
        if (desktopCardRefreshPending || desktopCardVerification is { IsCompleted: false }) return;
        desktopCardRefreshPending = true;
        int version = desktopCardVersion;
        try
        {
            Dictionary<IntPtr, int>? rank = null;
            IEnumerable<WindowInfo> BackToFront(WindowInfo[] windows) =>
                WindowStacking.BackToFront(windows, w => w.Handle, rank ??= WindowStacking.Rank(WindowStacking.Capture()));
            int remaining = MaxCardWindows;
            var candidates = new List<CardBatch>();
            foreach (var view in views)
            {
                var aperture = view.CardAperture();
                var sources = view.overviewSources;
                if (aperture is { } emptyBounds && sources.Count == 0 && windowEnumerator.LastScanComplete)
                {
                    view.desktopCardSurface.Dispose();
                    candidates.Add(new(view, sources, view.cardViewportVersion, emptyBounds, []));
                    continue;
                }
                if (remaining == 0) { view.ClearDesktopCard(); continue; }
                var selected = DesktopCardGeometry.SelectSources(aperture, view.monitor.Width, view.monitor.Height,
                    sources, Math.Min(remaining, MaxCardWindowsPerDisplay), BackToFront);
                if (aperture is not { } bounds || selected.Length == 0) { view.ClearDesktopCard(); continue; }
                view.desktopCardSurface.DiscardIfMoved(aperture);
                candidates.Add(new(view, sources, view.cardViewportVersion, bounds, selected));
                remaining -= selected.Length;
            }
            if (candidates.Count == 0) return;
            var ids = candidates.SelectMany(c => c.Selected.Select(s => s.Window)).Distinct().ToArray();
            var verification = desktopCardVerification = ids.Length == 0 ? Task.FromResult(new HashSet<WindowActivationTarget>()) :
                Task.Run(() => CurrentVirtualDesktop.VerifyCardSources(snapshot.Active, ids));
            bool StillVisible(HashSet<WindowActivationTarget> verified)
            {
                if (generation != scatterInteraction.Generation || version != desktopCardVersion) return false;
                if (!CanPreviewDesktopCards(generation) || !ReferenceEquals(snapshot, services.Desktops.Snapshot) ||
                    overviewDesktop != snapshot.Active)
                {
                    InvalidateDesktopCards(); return false;
                }
                candidates.RemoveAll(batch =>
                {
                    if (batch.IsCurrent() && ((batch.Sources.Count == 0 && windowEnumerator.LastScanComplete) ||
                        batch.Selected.Any(s => verified.Contains(s.Window)))) return false;
                    batch.View.ClearDesktopCard();
                    return true;
                });
                return candidates.Count != 0;
            }
            void Show(HashSet<WindowActivationTarget> verified)
            {
                foreach (var batch in candidates)
                {
                    var view = batch.View;
                    if (!batch.IsCurrent()) { view.ClearDesktopCard(); continue; }
                    if (batch.Sources.Count == 0) { view.MarkDesktopCard(true); continue; }
                    view.desktopCardSurface.Show(view.chromeHandle, batch.Aperture, view.monitor.Width, view.monitor.Height,
                        batch.Selected.Where(w => verified.Contains(w.Window)).ToArray());
                    view.desktopCardSurface.SetBackdrop(view.virtualDesktopStrip?.ActiveBackdrop);
                    view.MarkDesktopCard(view.desktopCardSurface.IsShowing);
                }
            }
            await DesktopCardReadback.ConfirmAsync(verification.WaitAsync(TimeSpan.FromMilliseconds(350)), StillVisible,
                () => ConfirmPrivateDesktopAsync(snapshot, generation), snapshot, InvalidateDesktopCards, Show);
        }
        catch (Exception error)
        {
            if (generation == scatterInteraction.Generation && version == desktopCardVersion) InvalidateDesktopCards();
            System.Diagnostics.Trace.TraceWarning($"Live desktop card previews were unavailable: {error.Message}");
        }
        finally { desktopCardRefreshPending = false; }
    }
}
