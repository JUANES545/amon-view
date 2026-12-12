using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WindowScatter;

public partial class MainWindow
{
    private DesktopAliasStore? aliasStore;
    private DesktopSnapshot? catalogFor;
    private DesktopSnapshot? loadedCatalogFor;
    private IReadOnlyDictionary<Guid, DesktopLabel>? desktopLabels;
    private VirtualDesktopStrip? editingRail;
    private bool savingAlias;
    private Key aliasCommandStroke;
    private (Point Point, long Time)? lastRailClick;
    private bool swallowAliasUp;

    private void LoadDesktopLabels(DesktopSnapshot snapshot)
    {
        if (ReferenceEquals(catalogFor, snapshot)) return;
        catalogFor = snapshot;
        _ = Load();
        async Task Load()
        {
            IReadOnlyDictionary<Guid, DesktopLabel>? labels = null;
            try
            {
                var store = aliasStore ??= DesktopAliasStore.ForCurrentUser();
                labels = await Task.Run(() => store.Read(snapshot));
            }
            catch (Exception ex) when (CatalogError(ex)) { TraceCatalogFailure(ex); }
            if (!ReferenceEquals(snapshot, catalogFor) || !ReferenceEquals(snapshot, services.Desktops.Snapshot) ||
                !scatterInteraction.IsOpen || !settings.EnableVirtualDesktopStrip) return;
            desktopLabels = labels;
            loadedCatalogFor = snapshot;
            foreach (var view in views) view.RenderVirtualDesktopStrip();
        }
    }

    private static bool CatalogError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or System.Security.SecurityException;
    private static void TraceCatalogFailure(Exception error) =>
        System.Diagnostics.Trace.TraceWarning($"Desktop names unavailable: {error.GetType().Name} (0x{error.HResult:X8}).");

    private bool BeginDesktopEdit(VirtualDesktopStrip rail)
    {
        if (savingAlias || !CanChangeDesktop(DesktopCapabilities.List) || !ReferenceEquals(loadedCatalogFor, services.Desktops.Snapshot) ||
            desktopLabels == null || !scatterInteraction.IsOwnWindow(Win32Interop.GetForegroundWindow())) return false;
        CancelDesktopEdit();
        editingRail = rail;
        return true;
    }

    private bool CancelDesktopEdit()
    {
        var editor = editingRail;
        editingRail = null;
        if (editor?.Editing == null) return false;
        editor.CancelEdit();
        return true;
    }

    private async Task<bool> SaveDesktopEditAsync(DesktopSnapshot? external = null, bool restoreFocus = false)
    {
        if (editingRail?.Editing is not { } draft) return true;
        if (savingAlias) return false;
        var strip = editingRail;
        int generation = scatterInteraction.Generation;
        bool StillEditing() => CanObserveDesktops(generation) && ReferenceEquals(editingRail, strip) &&
            ReferenceEquals(strip.Editing, draft) && ReferenceEquals(services.Desktops.Snapshot, draft.Snapshot);
        bool Refuse(string reason)
        {
            if (ReferenceEquals(strip.Editing, draft))
            {
                if (external != null) CancelDesktopEdit();
                else strip.EditError(reason, true);
            }
            return false;
        }
        if (strip.CommitBlocked) return Refuse("Finish composing the name first.");
        savingAlias = true;
        string text = draft.Input.Text;
        var token = draft.Lifetime.Token;
        draft.Input.IsReadOnly = true;
        try
        {
            var observed = external ?? (await services.Desktops.ObserveAsync()).Snapshot;
            if (!StillEditing()) return false;
            if (strip.CommitBlocked || draft.Input.Text != text) return Refuse("The draft changed. Confirm its current text.");
            if (observed == null || !DesktopLabel.MatchesEdit(draft.Id, draft.Snapshot, observed, external != null))
                return Refuse("The desktop list changed. Reopen the name to edit it.");
            if (external == null && !scatterInteraction.IsOwnWindow(Win32Interop.GetForegroundWindow())) return false;
            if (aliasStore == null) return Refuse("Desktop names are unavailable.");
            var store = aliasStore;
            var written = await Task.Run(() => store.Save(observed, draft.Id, draft.Original, text, token), token);
            if (!StillEditing() || token.IsCancellationRequested) return false;
            desktopLabels = written;
            editingRail = null; strip.CancelEdit(restoreFocus && external == null);
            foreach (var view in views) view.RenderVirtualDesktopStrip();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception ex) when (CatalogError(ex))
        {
            TraceCatalogFailure(ex);
            if (!StillEditing() || token.IsCancellationRequested) return false;
            if (ex is InvalidOperationException && services.Desktops.Snapshot is { } current)
            {
                catalogFor = loadedCatalogFor = null;
                LoadDesktopLabels(current); // Keep the draft bound to its old revision.
            }
            return Refuse(ex is ArgumentException or InvalidOperationException ? ex.Message : "The name could not be saved.");
        }
        finally
        {
            savingAlias = false;
            if (ReferenceEquals(strip.Editing, draft)) draft.Input.IsReadOnly = false;
        }
    }

    private bool RouteAliasKey(KeyEventArgs e, bool down)
    {
        var owner = coordinator;
        if (owner.aliasCommandStroke != Key.None && (e.Key == owner.aliasCommandStroke || e.SystemKey == owner.aliasCommandStroke))
        {
            if (!down) owner.aliasCommandStroke = Key.None;
            e.Handled = true; return true;
        }
        if (owner.editingRail?.Editing is null ||
            (desktopEnter.IsHeld && e.Key == Key.Return) || (previewKey.IsHeld && e.Key == Key.Space)) return false;
        if (!owner.editingRail.RouteEditKey(e, down)) return false;
        if (down && e.Handled && e.Key is Key.Return or Key.Escape && !e.IsRepeat && owner.editingRail?.CommitBlocked != true)
            owner.aliasCommandStroke = e.Key;
        return true;
    }

    private void DesktopEditPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        bool doubleClick = e.ClickCount > 1;
        coordinator.swallowAliasUp = false;
        if (coordinator.lastRailClick is { } last && Environment.TickCount64 - last.Time <= System.Windows.Forms.SystemInformation.DoubleClickTime &&
            sender is UIElement surface && PresentationSource.FromVisual(surface) != null)
        {
            var point = surface.PointToScreen(e.GetPosition(surface));
            doubleClick |= (point - last.Point).Length <= 7 * currentDpiScale;
        }
        var draft = coordinator.editingRail?.Editing;
        if (!doubleClick && draft == null) return;
        for (DependencyObject? v = e.OriginalSource as DependencyObject; v is Visual; v = VisualTreeHelper.GetParent(v))
        {
            if (v == draft?.Input) return;
            if (v is DesktopRailButton button)
            {
                if (button.IsAdd && draft != null)
                { coordinator.CancelDesktopEdit(); e.Handled = coordinator.swallowAliasUp = true; return; }
                if (doubleClick || !button.Actionable || coordinator.savingAlias || coordinator.editingRail?.CommitBlocked == true)
                { e.Handled = coordinator.swallowAliasUp = true; return; }
                if (!button.IsAdd && button.Actionable) return;
                break;
            }
            if (draft != null && v is DesktopTile tile && tile.IsInertPicture(e.GetPosition(tile)))
            { e.Handled = coordinator.swallowAliasUp = true; return; }
            if (v is Button && v is not OverviewDesktopButton && virtualDesktopStrip?.IsAncestorOf(v) == true)
            { if (doubleClick) e.Handled = coordinator.swallowAliasUp = true; return; }
        }
        if (draft != null) { coordinator.CancelDesktopEdit(); e.Handled = coordinator.swallowAliasUp = true; }
    }
    private void DesktopEditPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && coordinator.swallowAliasUp)
        { e.Handled = true; coordinator.swallowAliasUp = false; }
    }
}
