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
    private int desktopCardVersion;
    private int cardViewportVersion;

    private void OnDesktopCardViewportChanged()
    {
#if AMON_PRODUCTION
        if (coordinator.drag.IsDragging && !coordinator.Carrying && coordinator.pointerKnown &&
            coordinator.DragDestination(coordinator.dragPointer) == this &&
            (coordinator.dragOverStrip || coordinator.VirtualDesktopAt(coordinator.dragPointer).OverStrip))
            coordinator.CancelCarry("move-viewport-changed", "Move canceled. The desktop cards changed under the pointer.");
#endif
        cardViewportVersion++;
        ClearDesktopCard();
    }

    private bool verifiedCard;
    private void ClearActiveCard()
    {
        desktopCardSurface.Dispose();
        verifiedCard = false;
        virtualDesktopStrip?.ActiveFace?.SetVerified(false, false);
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
            surface.DiscardIfMoved(CardAperture(face), (face.Parent as DesktopTile)?.CloseBounds());
            if (!surface.IsShowing) face.SetVerified(false, false);
        }
        if (!settings.ShowLiveDesktopCardPreviews) { ClearActiveCard(); return; }
        var aperture = CardAperture();
        desktopCardSurface.DiscardIfMoved(aperture, (virtualDesktopStrip.ActiveFace?.Parent as DesktopTile)?.CloseBounds());
        if (aperture == null) ClearActiveCard();
    }

    private bool CanPreviewDesktopCards(int generation) => CanObserveDesktops(generation) &&
#if AMON_PRODUCTION
        !coordinator.Carrying &&
#endif
        desktopCardNotifications && !desktopCardsLocked && (settings.ShowLiveDesktopCardPreviews || settings.ShowOtherDesktopPreviews) &&
        !SystemParameters.HighContrast && (CanReconcileOverviewWindows || drag.IsDragging && !services.Desktops.Pending &&
            ReferenceEquals(dragDesktop, services.Desktops.DisplaySnapshot)) &&
        scatterInteraction.IsOwnWindow(GetForegroundWindow());

    private bool refreshingCardContent;
    private async Task RefreshCardContentAsync(int generation, DesktopSnapshot observed)
    {
        if (refreshingCardContent || !CanObserveDesktops(generation)) return;
        refreshingCardContent = true;
        try
        {
            // The provider has a single metadata reader. Serialize the two confirmations.
            await RefreshDesktopCardsAsync(generation);
            if (CanObserveDesktops(generation)) await RefreshDesktopWallpapersAsync(generation, observed);
        }
        finally { refreshingCardContent = false; }
    }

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
        if (desktopCardVerification is { IsCompleted: false }) return;
        int version = desktopCardVersion;
        try
        {
            var order = new WindowStacking.CardOrder();
            // Main Overview owns one tile per HWND. Each desktop card shows its intersecting portion instead.
            IEnumerable<WindowInfo> SourcesFor(MainWindow view)
            {
                foreach (var owner in views)
                foreach (var item in owner.overviewSources)
                {
                    if (owner == view) { yield return item; continue; }
                    if (item.WasMinimized) continue;
                    int dx = owner.monitor.Left - view.monitor.Left, dy = owner.monitor.Top - view.monitor.Top;
                    var r = item.OriginalRect;
                    r.Left += dx; r.Right += dx; r.Top += dy; r.Bottom += dy;
                    if (r.Right > 0 && r.Bottom > 0 && r.Left < view.monitor.Width && r.Top < view.monitor.Height)
                        yield return new() { Handle = item.Handle, Identity = item.Identity, OriginalRect = r };
                }
            }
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
                if (remaining == 0 || view.CardAperture() is not { } bounds)
                {
                    view.ClearActiveCard();
                    continue;
                }
                var sources = SourcesFor(view).ToArray();
                if (sources.Length == 0 && windowEnumerator.LastScanComplete)
                {
                    candidates.Add(new(view, view.overviewSources, view.cardViewportVersion, bounds, []));
                    continue;
                }
                var selected = DesktopCardGeometry.SelectSources(bounds, view.monitor.Width, view.monitor.Height,
                    sources, Math.Min(remaining, MaxCardWindowsPerDisplay), order.Sort);
                if (selected.Length == 0) { view.ClearActiveCard(); continue; }
                view.desktopCardSurface.DiscardIfMoved(bounds, (view.virtualDesktopStrip?.ActiveFace?.Parent as DesktopTile)?.CloseBounds());
                candidates.Add(new(view, view.overviewSources, view.cardViewportVersion, bounds, selected));
                remaining -= selected.Length;
            }
#if AMON_PRODUCTION
            bool hasLayouts = layouts.Length != 0;
#else
            bool hasLayouts = false;
#endif
            if (candidates.Count == 0 && !hasLayouts) return;
            var ids = candidates.SelectMany(c => c.Selected.Select(s => s.Window)).Distinct().ToArray();
            Task<HashSet<WindowActivationTarget>> VerifyAsync()
            {
                if (!hasLayouts && ids.Length == 0) return Task.FromResult<HashSet<WindowActivationTarget>>([]);
                desktopCardBudget = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                var token = desktopCardBudget.Token;
                return Task.Run(() =>
                {
                    HashSet<WindowActivationTarget> members = ids.Length == 0 ? [] :
                        CurrentVirtualDesktop.VerifyCardSources(snapshot.Active, ids);
#if AMON_PRODUCTION
                    if (hasLayouts && !token.IsCancellationRequested)
                    {
                        try
                        {
                            inventory = DesktopWindowLayouts.Read(snapshot, layouts.Select(l => l.Desktop).ToHashSet(),
                                order.FrontToBack, token);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { inventory = null; }
                    }
#endif
                    return members;
                });
            }
            var verification = desktopCardVerification = VerifyAsync();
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
                    if (batch.IsCurrent() && ((batch.Selected.Length == 0 && windowEnumerator.LastScanComplete) ||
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
                    if (version != desktopCardVersion || !CanPreviewDesktopCards(generation)) return;
                    if (!settings.ShowLiveDesktopCardPreviews || !batch.IsCurrent()) { view.ClearActiveCard(); continue; }
                    if (view.virtualDesktopStrip?.ActiveFace is not { } face) { view.ClearActiveCard(); continue; }
                    var sources = batch.Selected.Where(w => verified.Contains(w.Window)).ToArray();
                    view.desktopCardSurface.Show(view.chromeHandle, batch.Aperture, view.monitor.Width, view.monitor.Height,
                        sources, (face.Parent as DesktopTile)?.CloseBounds());
                    bool empty = batch.Selected.Length == 0 && windowEnumerator.LastScanComplete;
                    face.SetVerified(empty || view.desktopCardSurface.IsShowing, empty);
                    view.verifiedCard = face.Verified;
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
                        card.Face.SetVerified(false, false);
                        continue;
                    }
                    if (!view.otherCardSurfaces.TryGetValue(card.Face, out var surface))
                        view.otherCardSurfaces.Add(card.Face, surface = new());
                    inventory.Show(card.Desktop, card.Face, view.monitor, MaxCardWindowsPerDisplay, surface,
                        view.chromeHandle, view.CardAperture(card.Face));
                }
                if (drag.IsDragging && pointerKnown) RenderDragFrame(this, EventArgs.Empty);
#endif
            }
            await DesktopCardReadback.ConfirmAsync(verification.WaitAsync(TimeSpan.FromMilliseconds(350)), StillVisible,
                () => ConfirmPrivateDesktopAsync(snapshot, generation), snapshot, InvalidateDesktopCards, Show);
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
        }
    }
}
