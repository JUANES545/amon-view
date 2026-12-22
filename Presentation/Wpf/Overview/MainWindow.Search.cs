using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace WindowScatter;

public partial class MainWindow
{
#if RUST_HYBRID_UI
    private string searchQuery => session.Model.Text;
    private MainWindow? searchInputView
    {
        get { nint owner = session.Model.EditorOwner; return owner == 0 ? null : views.FirstOrDefault(v => v.chromeHandle == owner); }
        set => session.Model.EditorOwner = value?.chromeHandle ?? 0;
    }
    private int searchComposition;
    private bool composingSearchText => searchComposition != 0;
#else
    private string searchQuery = "";
    private MainWindow? searchInputView;
    private bool composingSearchText;
    private bool searchPreedit;
#endif
    private bool IsSearching => coordinator.searchQuery.Length != 0;
    private bool CanUseSearch => scatterInteraction.IsOpen && !coordinator.isClosing &&
        !coordinator.isScatterActive && !coordinator.isTransitioning && !AnyAnimating && coordinator.fileDrag == null;

    private void ConfigureSearchInput()
    {
#if RUST_HYBRID_UI
        RustSearchFrame.Install(SearchPanel, SearchBox, SearchStatusText);
#endif
        void UpdateComposition(object sender, TextCompositionEventArgs e)
        {
#if RUST_HYBRID_UI
            searchComposition = RustOverviewModel.Composition(e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off,
                e.TextComposition.CompositionText.Length != 0);
#else
            composingSearchText = e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off;
            searchPreedit = composingSearchText && e.TextComposition.CompositionText.Length != 0;
#endif
            RefreshSearchPresentation();
        }
        void EndComposition()
        {
#if RUST_HYBRID_UI
            if (composingSearchText)
            {
                // PreviewTextInput precedes the editor's final TSF edit; don't filter on an intermediate candidate.
                int generation = scatterInteraction.Generation;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
                {
                    if (!coordinator.isClosing && CanUseSearch && generation == scatterInteraction.Generation &&
                        !composingSearchText && SearchBox.IsKeyboardFocused && searchInputView == this)
                        coordinator.UpdateSearch(SearchBox.Text);
                }));
            }
            searchComposition = RustOverviewModel.Composition(false, false);
#else
            composingSearchText = searchPreedit = false;
#endif
            RefreshSearchPresentation();
        }
        SearchBox.AddHandler(TextCompositionManager.PreviewTextInputStartEvent,
            new TextCompositionEventHandler(UpdateComposition), handledEventsToo: true);
        SearchBox.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent,
            new TextCompositionEventHandler(UpdateComposition), handledEventsToo: true);
        SearchBox.AddHandler(TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler((_, _) => EndComposition()), handledEventsToo: true);
        SearchBox.LostKeyboardFocus += (_, _) => EndComposition();
    }

    private void FocusOverviewInput()
    {
        if (CanUseSearch) SetSearchInputView();
        chromeWindow.Activate();
        if (!CanUseSearch) { chromeWindow.Focus(); return; }
        SearchBox.Focus();
    }

    private void SetSearchInputView()
    {
        var previous = coordinator.searchInputView;
        if (previous == this) return;
#if RUST_HYBRID_UI
        if (!composingSearchText && SearchBox.Text != searchQuery) SearchBox.Text = searchQuery;
#endif
        coordinator.searchInputView = this;
        previous?.RefreshSearchPresentation();
        RefreshSearchPresentation();
    }

    private void ShowSettledSearchInput()
    {
        if (CanUseSearch && searchInputView == null)
            (activeView ?? this).FocusOverviewInput();
    }

    private void HideSearchForTransition()
    {
        HideDesktopChrome();
        searchInputView = null;
        foreach (var view in views)
        {
            // Drop old peers and card widths before hiding search synchronously requests another layout.
            view.virtualDesktopStrip?.Render(null, false);
            view.thumbnailManager?.BeginTransition(() => { });
            view.minimizedStrip?.SetSelectionOutlinesVisible(false);
            view.RefreshSearchPresentation();
        }
    }

    private void RefreshSearchPresentation()
    {
#if RUST_HYBRID_UI
        int mode = session.Model.Editor(chromeHandle, CanUseSearch, searchComposition);
        bool show = mode == 2;
        bool ready = mode != 0;
#else
        bool ready = coordinator.searchInputView == this && CanUseSearch;
        bool show = ready && (IsSearching || searchPreedit);
#endif
        // A ready, empty editor keeps native keyboard/IME focus, without a mouse target.
        SearchPanel.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        SearchPanel.Opacity = show ? 1 : 0;
        SearchPanel.IsHitTestVisible = show;
        LayoutVirtualDesktopStrip(ChromeCanvas.ActualWidth);
    }

    private void LayoutSearchPanel(double width, double height)
    {
        SearchPanel.MaxHeight = reserveDesktopBand ? VirtualDesktopStrip.SearchMaxHeight : double.PositiveInfinity;
        SearchPanel.Width = Math.Min(520, Math.Max(0, width - 24));
        double left = (width - SearchPanel.Width) / 2;
        Canvas.SetLeft(SearchPanel, left);
        bool besideStatus = left >= 232;
        Canvas.SetTop(SearchPanel, besideStatus ? Math.Clamp(height * .05, 10, 36) : 64);
        MoveStatus.Width = Math.Max(0, besideStatus ? left - 84 : width - 88);
        LayoutVirtualDesktopStrip(width);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
#if RUST_HYBRID_UI
        if (composingSearchText || searchInputView != this) return;
#endif
        if (CanUseSearch) coordinator.UpdateSearch(SearchBox.Text);
    }

    private void UpdateSearch(string query)
    {
        try
        {
#if RUST_HYBRID_UI
            if (!session.Model.CommitText(query)) return;
#else
            if (query == searchQuery) return;
            searchQuery = query;
#endif
            InvalidateNavigation();
            previewKey.Release();
            foreach (var view in views)
            {
                if (!view.previewExpanded && !view.animationManager.IsPreviewAnimating) continue;
                view.ResetPreview(restoreSourceStacking: true);
            }
            RefreshSearchResults();
            RestorePendingCloseStatus();
        }
        catch (InvalidOperationException error)
        {
            AbortOverview(error);
        }
    }

    private void RefreshSearchResults(IntPtr preferredSelection = default, bool keyboardSelection = true,
        bool metadataOnly = false)
    {
        string folded = OverviewTitleSearch.Fold(searchQuery);
        foreach (var view in views)
        {
            if (view.thumbnailManager.ApplyTitleFilter(folded))
                view.animationManager.RefreshKeepAliveTargets();
            view.minimizedStrip?.ApplyTitleFilter(folded);
            if (!metadataOnly && view.SearchBox.Text != searchQuery) view.SearchBox.Text = searchQuery;
        }
        var matches = views.SelectMany(view => view.ViewThumbs)
            .Where(thumb => !thumb.IsFiltered).ToArray();
#if RUST_HYBRID_UI
        var preferred = preferredSelection == IntPtr.Zero ? default :
            matches.FirstOrDefault(t => t.WindowHandle == preferredSelection)?.Identity ?? default;
        var handle = session.Model.Match(matches, preferred);
#else
        var selected = matches.FirstOrDefault(thumb => thumb.WindowHandle ==
            (preferredSelection == IntPtr.Zero ? selectedWindowHandle : preferredSelection)) ?? matches.FirstOrDefault();
        var handle = selected?.WindowHandle ?? IntPtr.Zero;
#endif
        bool changed = handle != selectedWindowHandle;
        if (changed || !metadataOnly)
            SelectWindow(handle, keyboard: changed && keyboardSelection, revealMinimized: changed);

        string status = !IsSearching ? "" : matches.Length switch
        {
            0 => "No matching windows",
            1 => "1 matching window",
            _ => $"{matches.Length} matching windows"
        };
        foreach (var view in views)
        {
            view.RefreshSearchPresentation();
            view.SearchStatusText.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (view.SearchStatusText.Text == status) continue;
            view.SearchStatusText.Text = status;
            if (status.Length != 0 && view.SearchPanel.IsHitTestVisible && view.SearchBox.IsKeyboardFocused &&
                AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(view.SearchStatusText)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}

public sealed class OverviewSearchBox : TextBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new SearchPeer(this);

    private sealed class SearchPeer(OverviewSearchBox owner) : TextBoxAutomationPeer(owner)
    {
        protected override bool IsControlElementCore() => owner.IsHitTestVisible && base.IsControlElementCore();
        protected override bool IsContentElementCore() => owner.IsHitTestVisible && base.IsContentElementCore();
        protected override bool IsOffscreenCore() => !owner.IsHitTestVisible || base.IsOffscreenCore();
    }
}
