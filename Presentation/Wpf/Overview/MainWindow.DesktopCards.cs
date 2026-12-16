using System.Windows;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private const int SessionChange = 0x02B1;
    private const int MaxCardWindowsPerDisplay = 6, MaxCardWindows = 24;
    private readonly DesktopCardSurface desktopCardSurface = new();
    private readonly Dictionary<DesktopRailButton, DesktopCardSurface> otherCardSurfaces = [];
    private bool desktopCardNotifications, sessionLocked, sessionDisconnected;
    private bool desktopCardsLocked => sessionLocked || sessionDisconnected;
    private Task<HashSet<WindowActivationTarget>>? desktopCardVerification;
    private CancellationTokenSource? desktopCardBudget;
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
    private void ClearActiveCard()
    {
        desktopCardSurface.Dispose();
        MarkDesktopCard(false);
    }
    private void ClearDesktopCard()
    {
        var inactive = otherCardSurfaces.Values.ToArray();
        otherCardSurfaces.Clear();
        ClearActiveCard();
        foreach (var surface in inactive) surface.Dispose();
        virtualDesktopStrip?.ClearLayouts();
    }

    private PhysicalWindowRect? CardAperture(DesktopRailButton? face = null)
    {
        if (!reserveDesktopBand || virtualDesktopStrip is not { IsVisible: true } strip) return null;
        var r = strip.VisiblePreviewBounds(face);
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
        coordinator.desktopCardBudget?.Cancel();
        foreach (var view in views) view.ClearDesktopCard();
    }

    private void OnDesktopCardLayoutUpdated(object? sender, EventArgs e)
    {
        if (!desktopCardSurface.IsShowing && !verifiedCard && otherCardSurfaces.Count == 0) return;
        if (!settings.EnableVirtualDesktopStrip || SystemParameters.HighContrast || virtualDesktopStrip?.IsVisible != true ||
            !settings.ShowOtherDesktopPreviews && otherCardSurfaces.Count != 0)
        {
            ClearDesktopCard();
            return;
        }
        foreach (var (face, surface) in otherCardSurfaces)
        {
            if (!surface.IsShowing) continue;
            surface.DiscardIfMoved(CardAperture(face));
            if (!surface.IsShowing) face.SetLayout(null, false);
        }
        if (!settings.ShowLiveDesktopCardPreviews) { ClearActiveCard(); return; }
        var aperture = CardAperture();
        desktopCardSurface.DiscardIfMoved(aperture);
        if (aperture == null || (!desktopCardSurface.IsShowing && overviewSources.Count != 0)) MarkDesktopCard(false);
    }

    private bool CanPreviewDesktopCards(int generation) => CanObserveDesktops(generation) &&
        desktopCardNotifications && !desktopCardsLocked && (settings.ShowLiveDesktopCardPreviews || settings.ShowOtherDesktopPreviews) &&
        !SystemParameters.HighContrast && CanReconcileOverviewWindows &&
        scatterInteraction.IsOwnWindow(GetForegroundWindow());

    private async Task RefreshDesktopCardsAsync(int generation)
    {
        if (!CanPreviewDesktopCards(generation))
        {
            if (views.Any(v => v.verifiedCard || v.desktopCardSurface.IsShowing || v.otherCardSurfaces.Count > 0))
                InvalidateDesktopCards();
            return;
        }
        if (services.Desktops.DisplaySnapshot is not { } snapshot || overviewDesktop != snapshot.Active)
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
#if AMON_PRODUCTION
            var layouts = views.Where(v => settings.ShowOtherDesktopPreviews && v.reserveDesktopBand)
                .SelectMany(v => v.virtualDesktopStrip!.VisibleLayouts(snapshot)
                    .Select(card => (View: v, Version: v.cardViewportVersion, card.Desktop, card.Face))).ToArray();
            DesktopWindowLayouts? inventory = null;
#endif
            foreach (var view in views)
            {
                if (!settings.ShowLiveDesktopCardPreviews) break;
                var aperture = view.CardAperture();
                var sources = view.overviewSources;
                if (aperture is { } emptyBounds && sources.Count == 0 && windowEnumerator.LastScanComplete)
                {
                    view.desktopCardSurface.Dispose();
                    candidates.Add(new(view, sources, view.cardViewportVersion, emptyBounds, []));
                    continue;
                }
                if (remaining == 0) { view.ClearActiveCard(); continue; }
                var selected = DesktopCardGeometry.SelectSources(aperture, view.monitor.Width, view.monitor.Height,
                    sources, Math.Min(remaining, MaxCardWindowsPerDisplay), BackToFront);
                if (aperture is not { } bounds || selected.Length == 0) { view.ClearActiveCard(); continue; }
                view.desktopCardSurface.DiscardIfMoved(aperture);
                candidates.Add(new(view, sources, view.cardViewportVersion, bounds, selected));
                remaining -= selected.Length;
            }
#if AMON_PRODUCTION
            bool hasLayouts = layouts.Length != 0;
#else
            bool hasLayouts = false;
#endif
            if (candidates.Count == 0 && !hasLayouts) return;
            var ids = candidates.SelectMany(c => c.Selected.Select(s => s.Window)).Distinct().ToArray();
            desktopCardBudget = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var token = desktopCardBudget.Token;
            var verification = desktopCardVerification = Task.Run(() =>
            {
                var members = CurrentVirtualDesktop.VerifyCardSources(snapshot.Active, ids);
#if AMON_PRODUCTION
                if (hasLayouts)
                {
                    try
                    {
                        inventory = DesktopWindowLayouts.Read(snapshot, layouts.Select(l => l.Desktop).ToHashSet(),
                            WindowStacking.Capture(), token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { inventory = null; }
                }
#endif
                return members;
            });
            bool StillVisible(HashSet<WindowActivationTarget> verified)
            {
                if (generation != scatterInteraction.Generation || version != desktopCardVersion) return false;
                if (!CanPreviewDesktopCards(generation) || !ReferenceEquals(snapshot, services.Desktops.DisplaySnapshot) ||
                    overviewDesktop != snapshot.Active)
                {
                    InvalidateDesktopCards(); return false;
                }
                candidates.RemoveAll(batch =>
                {
                    if (batch.IsCurrent() && ((batch.Sources.Count == 0 && windowEnumerator.LastScanComplete) ||
                        batch.Selected.Any(s => verified.Contains(s.Window)))) return false;
                    batch.View.ClearActiveCard();
                    return true;
                });
                return candidates.Count != 0 || hasLayouts;
            }
            void Show(HashSet<WindowActivationTarget> verified)
            {
                foreach (var batch in candidates)
                {
                    var view = batch.View;
                    if (!batch.IsCurrent()) { view.ClearActiveCard(); continue; }
                    if (batch.Sources.Count == 0) { view.MarkDesktopCard(true); continue; }
                    view.desktopCardSurface.Show(view.chromeHandle, batch.Aperture, view.monitor.Width, view.monitor.Height,
                        batch.Selected.Where(w => verified.Contains(w.Window)).ToArray());
                    view.desktopCardSurface.SetBackdrop(view.virtualDesktopStrip?.ActiveBackdrop);
                    view.MarkDesktopCard(view.desktopCardSurface.IsShowing);
                }
#if AMON_PRODUCTION
                foreach (var card in layouts)
                {
                    var view = card.View;
                    if (version != desktopCardVersion || !CanPreviewDesktopCards(generation)) return;
                    if (inventory == null || !settings.ShowOtherDesktopPreviews || view.cardViewportVersion != card.Version ||
                        view.virtualDesktopStrip?.CanApplyWallpapers(snapshot) != true || card.Face.Aperture.IsEmpty)
                    {
                        if (view.otherCardSurfaces.Remove(card.Face, out var old)) old.Dispose();
                        card.Face.SetLayout(null, false);
                        continue;
                    }
                    if (!view.otherCardSurfaces.TryGetValue(card.Face, out var surface))
                        view.otherCardSurfaces.Add(card.Face, surface = new());
                    inventory.Show(card.Desktop, card.Face, view.monitor, MaxCardWindowsPerDisplay, surface,
                        view.chromeHandle, view.CardAperture(card.Face));
                }
#endif
            }
            await DesktopCardReadback.ConfirmAsync(verification.WaitAsync(TimeSpan.FromMilliseconds(350)), StillVisible,
                () => ConfirmPrivateDesktopAsync(snapshot, generation, cards: true), snapshot, InvalidateDesktopCards, Show);
        }
        catch (Exception error)
        {
            if (generation == scatterInteraction.Generation && version == desktopCardVersion) InvalidateDesktopCards();
            System.Diagnostics.Trace.TraceWarning($"Desktop card previews were unavailable: {error.GetType().Name}");
        }
        finally
        {
            desktopCardBudget?.Dispose();
            desktopCardBudget = null;
            if (desktopCardVerification?.IsCompleted == true) desktopCardVerification = null;
            desktopCardRefreshPending = false;
        }
    }
}
