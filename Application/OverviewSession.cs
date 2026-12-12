namespace WindowScatter;

#if RUST_OVERVIEW_ENGINE
using Navigator = RustNavigation;
#else
using Navigator = OverviewNavigation;
#endif

// Immutable UI-thread snapshot. Geometry is desktop physical pixels except minimized content coordinates.
internal sealed record OverviewDisplaySnapshot(IntPtr Display, PreviewBounds Bounds,
    IReadOnlyList<NavigationTarget> Normal, IReadOnlyList<NavigationTarget> MinimizedContent,
    IReadOnlyList<NavigationTarget> MinimizedVisible)
{
    internal IEnumerable<NavigationTarget> Visible => Navigator.VisualOrder(Normal).Concat(MinimizedVisible);
}

internal readonly record struct OverviewSelection(IntPtr Handle, bool Keyboard, bool RevealMinimized)
{
#if RUST_HYBRID_UI
    internal WindowActivationTarget Identity { get; init; }
#endif
}
internal enum OverviewCloseRequest { None, Cancel, ConfirmSelection }

// One instance per overview, shared by every display. Its caller serializes access on the UI thread.
internal sealed class OverviewSession
{
    public ScatterInteraction Interaction { get; } = new();
    public HeldPreviewState PreviewKey { get; } = new();
#if RUST_HYBRID_UI
    internal RustOverviewModel Model { get; } = new();
    public IntPtr Selection => Model.Selection.Handle;
    public bool Select(WindowActivationTarget identity) => Model.Select(identity);
#else
    public IntPtr Selection { get; private set; }
#endif
    public bool Opening { get; set; }
    public bool Transitioning { get; set; }
    internal bool CanExitToDesktop(bool busy, bool desktopPending, bool windowDrag, bool fileDrag) =>
        Interaction.IsOpen && !Opening && !Transitioning && !NavigationPending && !busy && !desktopPending && !windowDrag && !fileDrag;

    internal int? DesktopButtonGeneration(IntPtr foreground, IntPtr host, IntPtr chrome, bool viewAvailable) =>
        Interaction.IsOpen && viewAvailable && Interaction.IsOwnWindow(foreground) && (foreground == host || foreground == chrome)
            ? Interaction.Generation : null;
#if RUST_HYBRID_UI
    public bool NavigationPending => Model.PendingNavigation != 0;
    public OverviewSelection SelectTab(IReadOnlyList<OverviewDisplaySnapshot> displays, int direction) =>
        Model.Navigate(displays, 0, 0, 0, direction);
    public OverviewSelection SelectDirection(IReadOnlyList<OverviewDisplaySnapshot> displays, IntPtr activeDisplay, int dx, int dy) =>
        Model.Navigate(displays, activeDisplay, dx, dy, 0);
#else
    public bool NavigationPending { get; private set; }
    private int navigationVersion;
    private IReadOnlyList<WindowActivationTarget>? tabOrder;
    public bool Select(IntPtr handle)
    {
        bool changed = Selection != handle;
        Selection = handle;
        return changed;
    }

    private static IEnumerable<OverviewDisplaySnapshot> Ordered(IReadOnlyList<OverviewDisplaySnapshot> displays) =>
        Navigator.VisualOrder(displays.Select(d => new NavigationTarget(new(d.Display, 1, 1), d.Bounds)))
            .Select(t => displays.Single(d => d.Display == t.Identity.Handle));

    public OverviewSelection SelectTab(IReadOnlyList<OverviewDisplaySnapshot> displays, int direction)
    {
        tabOrder ??= Ordered(displays).SelectMany(d => Navigator.VisualOrder(d.Normal).Concat(
            Navigator.VisualOrder(d.MinimizedContent))).Select(t => t.Identity).ToArray();
        return new(Navigator.SelectTab(tabOrder, Selection, direction), true, true);
    }

    public OverviewSelection SelectDirection(IReadOnlyList<OverviewDisplaySnapshot> displays, IntPtr activeDisplay, int dx, int dy)
    {
        var source = displays.FirstOrDefault(d => d.MinimizedContent.Any(t => t.Identity.Handle == Selection));
        if (source != null)
        {
            var next = Navigator.Select(source.MinimizedContent, Selection, dx, dy);
            if (next != Selection && next != IntPtr.Zero) return new(next, true, true);
            // A valid but manually scrolled-out selection is not a lost selection.
            if (!source.MinimizedVisible.Any(t => t.Identity.Handle == Selection)) return new(Selection, true, false);
        }
        var first = displays.First(d => d.Display == activeDisplay);
        var targets = first.Visible.Concat(Ordered(displays).Where(d => d != first).SelectMany(d => d.Visible)).ToArray();
        return new(Navigator.Select(targets, Selection, dx, dy), true, false);
    }
#endif

    public bool TryBeginClose(WindowActivationTarget? selection, bool busy, out WindowActivationTarget target)
    {
        target = default;
        if (busy || !Interaction.TryBeginClose(selection, out target)) return false;
        Transitioning = true;
        return true;
    }

    public OverviewCloseRequest TakeCloseRequest(bool busy, bool visible)
    {
        if (Interaction.TakeConfirmationRequest(busy) && visible)
            return Selection != IntPtr.Zero ? OverviewCloseRequest.ConfirmSelection : OverviewCloseRequest.Cancel;
        if (Interaction.TakeDismissRequest(busy) && visible) return OverviewCloseRequest.Cancel;
        return OverviewCloseRequest.None;
    }

    public void CancelNavigation()
    {
#if RUST_HYBRID_UI
        Model.CancelNavigation();
#else
        navigationVersion++;
        NavigationPending = false;
#endif
    }

    public void InvalidateNavigation()
    {
#if RUST_HYBRID_UI
        Model.Invalidate();
#else
        tabOrder = null;
#endif
        CancelNavigation();
    }

    // Effects only: return animations invoke their completion; this owns ordering and stale-session rejection.
    public void Navigate(IReadOnlyList<Action<Action>> returnPreviews, Func<bool> canContinue,
        Action selectNeighbour, Action completed)
    {
#if RUST_HYBRID_UI
        ulong ticket = Model.BeginNavigation();
        if (ticket == 0) return;
        int generation = Interaction.Generation;
        bool IsCurrent() => Model.PendingNavigation == ticket && generation == Interaction.Generation && Interaction.IsOpen && canContinue();
        void SelectNeighbour()
        {
            bool current;
            try { selectNeighbour(); }
            finally { current = Model.EndNavigation(ticket); }
            if (current && generation == Interaction.Generation) completed();
        }
#else
        if (NavigationPending) return;
        int generation = Interaction.Generation, version = ++navigationVersion;
        bool IsCurrent() => NavigationPending && version == navigationVersion &&
            generation == Interaction.Generation && Interaction.IsOpen && canContinue();
        void SelectNeighbour()
        {
            NavigationPending = true;
            try { selectNeighbour(); }
            finally { NavigationPending = false; }
            completed();
        }
#endif
        if (returnPreviews.Count == 0) SelectNeighbour();
        else
        {
#if !RUST_HYBRID_UI
            NavigationPending = true;
#endif
            var group = new OverviewReturnGroup(returnPreviews.Count, IsCurrent, SelectNeighbour);
            for (int i = 0; i < returnPreviews.Count; i++)
            {
                int index = i;
                returnPreviews[i](() => group.Returned(index));
            }
        }
    }
}
