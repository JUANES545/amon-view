namespace WindowScatter;

internal sealed record DesktopReorder(Guid Source, int Index, Func<bool> VerifySurfaces)
{
    internal bool ValidFor(DesktopSnapshot before) => Source != Guid.Empty &&
        (uint)Index < (uint)before.Ordered.Length && before.Ordered[Index] != Source && before.Ordered.Contains(Source);

    internal bool ConfirmedBy(DesktopSnapshot before, DesktopSnapshot after) =>
        ValidFor(before) && before.Active == after.Active && before.Ordered.Length == after.Ordered.Length &&
        after.Ordered[Index] == Source &&
        before.Ordered.Where(id => id != Source).SequenceEqual(after.Ordered.Where(id => id != Source));
}

internal sealed record DesktopSnapshot(Guid[] Ordered, Guid Active, string Epoch)
{
    internal bool Matches(DesktopSnapshot other) =>
        Epoch == other.Epoch && Active == other.Active && Ordered.SequenceEqual(other.Ordered);

    internal Guid? CloseNeighbor(Guid target)
    {
        int index = Array.IndexOf(Ordered, target);
        return index < 0 || Ordered.Length < 2 ? null : Ordered[index == 0 ? 1 : index - 1];
    }

    internal bool ConfirmsClose(Guid target, DesktopSnapshot after) =>
        CloseNeighbor(target) is { } neighbor && after.Active == (Active == target ? neighbor : Active) &&
        after.Ordered.Length == Ordered.Length - 1 && Ordered.Where(id => id != target).SequenceEqual(after.Ordered);

    internal bool ConfirmsAction(DesktopCapabilities action, Guid? target, DesktopSnapshot after) => action switch
    {
        DesktopCapabilities.Close => target is { } closed && ConfirmsClose(closed, after),
        DesktopCapabilities.Switch or DesktopCapabilities.Move => after.Active == target && Ordered.SequenceEqual(after.Ordered),
        DesktopCapabilities.Create or DesktopCapabilities.Prepend => ConfirmsCreation(after, action == DesktopCapabilities.Prepend),
        _ => false
    };

    internal bool ConfirmsCreation(DesktopSnapshot after, bool prepend = false)
    {
        if (after.Ordered.Length != Ordered.Length + 1) return false;
        if (prepend)
            return after.Active != Guid.Empty && after.Ordered[0] == after.Active && !Ordered.Contains(after.Active) &&
                after.Ordered.AsSpan(1).SequenceEqual(Ordered);
        var added = after.Ordered.Where(id => !Ordered.Contains(id)).ToArray();
        return added.Length == 1 && added[0] != Guid.Empty &&
            (after.Active == Active || after.Active == added[0]) &&
            after.Ordered.Where(id => id != added[0]).SequenceEqual(Ordered);
    }
}
internal sealed record DesktopRead(DesktopSnapshot? Snapshot, string? Unavailable, bool Deferred = false)
{
    internal const int TimeoutMs = 250;
    internal static readonly DesktopRead ReaderBusy = new(null, null, Deferred: true);
}
internal enum DesktopChange { Confirmed, Rejected, Unconfirmed, StaleSelection }
internal enum DesktopMoveBlock
{
    None, Busy, Desktop, Window, Placement, PermissionUnknown, HigherIntegrity, Dialog, Assignment,
    ShellView, SharedView, ShellRefused, Focus, Input, Selection
}
internal readonly record struct DesktopSurfaceLocation(Guid? Assigned, bool CurrentWithoutId = false)
{
    internal bool Corroborates(Guid active) => active != Guid.Empty && (Assigned is { } id ? id == active : CurrentWithoutId);
    internal static DesktopSurfaceLocation Combine(IEnumerable<DesktopSurfaceLocation> surfaces)
    {
        Guid? assigned = null;
        bool membership = false;
        foreach (var surface in surfaces)
        {
            if (surface.Assigned is { } id)
            {
                if (id == Guid.Empty || assigned.HasValue && assigned != id) return default;
                assigned = id;
            }
            else if (!surface.CurrentWithoutId) return default;
            membership |= surface.CurrentWithoutId;
        }
        return new(assigned, membership);
    }

    internal static bool IsMissingAssignment(int status, Guid id) =>
        status == 0 && id == Guid.Empty || status is unchecked((int)0x8002802B) or unchecked((int)0x80070490);
}
[Flags]
internal enum DesktopCapabilities { List = 1, Switch = 2, Move = 4, Create = 8, Prepend = 16, Close = 32, Reorder = 64 }

internal interface IOverviewDesktops
{
    DesktopCapabilities Capabilities { get; }
    Task<DesktopRead> ReadAsync();
    bool CanSwitchTo(DesktopSnapshot snapshot, Guid target) =>
        (Capabilities & DesktopCapabilities.Switch) != 0 && target != snapshot.Active && snapshot.Ordered.Contains(target);
    // Revalidate epoch, active ID and ordered IDs before dispatching once by GUID.
    // Rejected means nothing was sent; a lost or uncertain reply is Unconfirmed.
    // Overview also reads back the active ID before treating Confirmed as success.
    Task<DesktopChange> SwitchAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation,
        IntPtr expectedForeground = default);
    Task<DesktopChange> CreateAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground) =>
        Task.FromResult(DesktopChange.Rejected);
    Task<DesktopChange> PrependAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground) =>
        Task.FromResult(DesktopChange.Rejected);
    Task<DesktopChange> CloseDesktopAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation, IntPtr expectedForeground) =>
        Task.FromResult(DesktopChange.Rejected);
    Task<DesktopChange> ReorderAsync(DesktopSnapshot snapshot, DesktopReorder move, CancellationToken cancellation, IntPtr expectedForeground) =>
        Task.FromResult(DesktopChange.Rejected);
    // Revalidate the snapshot epoch, window identity and source desktop before dispatch; confirm by readback.
    Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target,
        CancellationToken cancellation, IntPtr expectedForeground) => Task.FromResult(DesktopChange.Rejected);
}

// Shared by the overview surfaces. Provider implementations must bound native work off the dispatcher.
internal sealed class OverviewDesktopState(IOverviewDesktops provider)
{
    private int generation;
    private CancellationTokenSource? switchCancellation;
    internal DesktopSnapshot? Snapshot { get; private set; }
    // A current tool window is not evidence of another window's assignment.
    private DesktopSnapshot? membershipSnapshot;
    internal DesktopSnapshot? DisplaySnapshot => Snapshot ?? membershipSnapshot;
    internal DesktopSnapshot? ConfirmedArrival { get; private set; }
    internal DesktopCapabilities RailCapabilities(bool sessionVerified) =>
        !sessionVerified || DisplaySnapshot == null ? 0 : provider.Capabilities;
    internal bool WithdrawMembership()
    {
        if (membershipSnapshot is null) return false;
        membershipSnapshot = null;
        return true;
    }
    internal string? Unavailable { get; private set; }
    internal string? ActionNotice { get; private set; }
    private DesktopSnapshot? suspendedSnapshot;
    private DesktopSnapshot? unconfirmedSource;
    private Guid? unconfirmedTarget;
    private DesktopCapabilities unconfirmedAction;
    private long nextClose;
    internal int ObservationVersion { get; private set; }
    internal bool Pending { get; private set; }
    // Empty identifies the creation button; a window move does not arm a switch cue.
    internal Guid? PendingRailAction { get; private set; }
    internal DesktopCapabilities PendingAction { get; private set; }
    internal bool PendingPrepend => PendingAction == DesktopCapabilities.Prepend;
    internal bool Supports(DesktopCapabilities capability) => (provider.Capabilities & capability) == capability;
    internal bool CanSwitchTo(DesktopSnapshot snapshot, Guid target) => provider.CanSwitchTo(snapshot, target);
    internal Task<DesktopRead> ObserveAsync() => ReadSnapshotAsync();

    internal bool SuspendObservation(DesktopRead? read = null)
    {
        if (Pending || read?.Deferred == true) return false;
        ConfirmedArrival = null;
        ObservationVersion++;
        if (Snapshot is null) return WithdrawMembership();
        suspendedSnapshot = Snapshot;
        Snapshot = null;
        return true;
    }

    internal bool UpdateObservation(DesktopSnapshot observed) => UpdateObservation(observed, out _);

    internal bool FollowCarry(DesktopSnapshot before, DesktopSnapshot after)
    {
        if (Pending || !ReferenceEquals(DisplaySnapshot, before) || !CanAcceptObservation(after) ||
            AdjacentDesktopHop.Confirm(before, after.Active, after) != DesktopChange.Confirmed) return false;
        if (Snapshot != null) return UpdateObservation(after);
        // A tool window without a GUID still has membership-only authority after a hop.
        membershipSnapshot = after;
        ObservationVersion++;
        return true;
    }

    internal bool CanAcceptObservation(DesktopSnapshot observed) => unconfirmedSource is not { } source ||
        unconfirmedAction != DesktopCapabilities.Move && source.ConfirmsAction(unconfirmedAction, unconfirmedTarget, observed);

    internal bool UpdateObservation(DesktopSnapshot observed, out bool resumed)
    {
        resumed = false;
        if (Pending || Snapshot?.Matches(observed) == true) return false;
        if (!CanAcceptObservation(observed)) return false;
        ObservationVersion++;
        unconfirmedSource = null;
        ActionNotice = null;
        // Preserve the wallpaper read budget and cache only for the same verified snapshot.
        resumed = suspendedSnapshot?.Matches(observed) == true;
        Snapshot = resumed ? suspendedSnapshot : observed;
        membershipSnapshot = null;
        suspendedSnapshot = null;
        Unavailable = null;
        return true;
    }

    internal void Close()
    {
        generation++;
        ConfirmedArrival = null;
        ObservationVersion++;
        switchCancellation?.Cancel();
        suspendedSnapshot = null;
        Snapshot = null;
        membershipSnapshot = null;
        Unavailable = null;
        ActionNotice = null;
        unconfirmedSource = null;
    }

    internal sealed record Opening(int Version, Task<DesktopRead> Read);

    internal Opening? PrepareOpening(DesktopSnapshot? verifiedDestination = null) =>
        Pending || Snapshot != null || !Supports(DesktopCapabilities.List) ? null :
        new(ObservationVersion, verifiedDestination == null ? ReadSnapshotAsync() :
            Task.FromResult(new DesktopRead(verifiedDestination, null)));

    internal bool TryPublishOpening(Opening opening, Guid? surfaceDesktop)
    {
        if (opening.Version != ObservationVersion || Pending || !opening.Read.IsCompletedSuccessfully) return false;
        var result = opening.Read.Result;
        if (result.Snapshot is not { } snapshot) { Unavailable = result.Unavailable; return false; }
        return surfaceDesktop == snapshot.Active && UpdateObservation(snapshot);
    }

    internal async Task<bool> PublishOpeningAsync(Opening opening, Task<DesktopSurfaceLocation> location, Func<bool> eligible,
        Func<DesktopSnapshot, Task> catalog, Func<Task> remainingBudget, Action<DesktopSnapshot>? publish = null)
    {
        var read = await opening.Read;
        var owner = await location;
        bool Current() => opening.Version == ObservationVersion && eligible();
        if (!Current() || read.Snapshot is not { } snapshot) return false;
        if (!owner.Corroborates(snapshot.Active)) return false;
        var labels = catalog(snapshot);
        if (!labels.IsCompleted) await Task.WhenAny(labels, remainingBudget());
        if (!Current()) return false;
        if (owner.CurrentWithoutId)
        {
            var fresh = await ObserveAsync();
            if (!Current() || Pending || Snapshot != null) return false;
            if (fresh.Deferred) return membershipSnapshot?.Matches(snapshot) == true;
            if (fresh.Snapshot is not { } observed || !observed.Matches(snapshot) || !CanAcceptObservation(observed)) return false;
            if (membershipSnapshot?.Matches(snapshot) != true)
            {
                ObservationVersion++;
                suspendedSnapshot = null;
                unconfirmedSource = null;
                Unavailable = ActionNotice = null;
                membershipSnapshot = snapshot;
                publish?.Invoke(snapshot);
            }
            return true;
        }
        if (!TryPublishOpening(opening, owner.Assigned)) return false;
        publish?.Invoke(Snapshot!);
        return true;
    }

    private async Task<DesktopRead> ReadSnapshotAsync()
    {
        DesktopRead result;
        try { result = await provider.ReadAsync().ConfigureAwait(false); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Could not read the desktop list: {error}");
            return new(null, "Windows did not return the desktop list.");
        }
        if (result.Deferred) return DesktopRead.ReaderBusy;
        var snapshot = result.Snapshot;
        if (snapshot is not null && snapshot.Active != Guid.Empty && snapshot.Ordered.Contains(snapshot.Active)
            && snapshot.Ordered.All(id => id != Guid.Empty) && snapshot.Ordered.Distinct().Count() == snapshot.Ordered.Length
            && !string.IsNullOrWhiteSpace(snapshot.Epoch))
            return new(snapshot with { Ordered = (Guid[])snapshot.Ordered.Clone() }, null);
        return new(null, result.Unavailable ?? "Windows did not return a valid desktop list.");
    }

    internal Task<DesktopChange?> CreateAsync(DesktopSnapshot displayed, IntPtr expectedForeground, Func<Task<bool>>? verifyOrigin = null,
        bool prepend = false) => RunActionAsync(null, null, displayed, expectedForeground, verifyOrigin,
            prepend ? DesktopCapabilities.Prepend : DesktopCapabilities.Create);

    internal Task<DesktopChange?> ChangeAsync(Guid target, WindowActivationTarget? window, DesktopSnapshot? displayed = null,
        IntPtr expectedForeground = default, Func<Task<bool>>? verifyOrigin = null,
        Func<DesktopSnapshot, CancellationToken, Task<DesktopChange>>? movePressed = null) => RunActionAsync(target, window, displayed,
            expectedForeground, verifyOrigin, window == null ? DesktopCapabilities.Switch : DesktopCapabilities.Move,
            movePressed: movePressed);

    internal Task<DesktopChange?> ReorderAsync(DesktopSnapshot displayed, DesktopReorder move, IntPtr expectedForeground,
        Func<Task<bool>> verifyOrigin) => expectedForeground == 0 || !move.ValidFor(displayed)
            ? Task.FromResult<DesktopChange?>(null)
            : RunActionAsync(move.Source, null, displayed, expectedForeground, verifyOrigin, DesktopCapabilities.Reorder, move);

    internal Task<DesktopChange?> CloseDesktopAsync(DesktopSnapshot displayed, Guid target, IntPtr expectedForeground,
        Func<Task<bool>> verifyOrigin, int doubleClickTime)
    {
        // The same physical click can land on a different card after a reflow or handoff.
        long now = Environment.TickCount64;
        if (now < nextClose || Pending || expectedForeground == 0 || !ReferenceEquals(displayed, DisplaySnapshot) ||
            !Supports(DesktopCapabilities.Close) || displayed.CloseNeighbor(target) == null)
            return Task.FromResult<DesktopChange?>(null);
        nextClose = now + doubleClickTime + 1;
        return RunActionAsync(target, null, displayed, expectedForeground, verifyOrigin, DesktopCapabilities.Close);
    }

    private async Task<DesktopChange?> RunActionAsync(Guid? target, WindowActivationTarget? window, DesktopSnapshot? displayed,
        IntPtr expectedForeground, Func<Task<bool>>? verifyOrigin, DesktopCapabilities action, DesktopReorder? reorder = null,
        Func<DesktopSnapshot, CancellationToken, Task<DesktopChange>>? movePressed = null)
    {
        if (!Supports(action) ||
            Pending || DisplaySnapshot is not { } snapshot ||
            ((Snapshot == null || window != null || reorder != null) && (verifyOrigin == null || expectedForeground == 0)) ||
            (target is { } id && action != DesktopCapabilities.Close && reorder == null && (id == snapshot.Active || !snapshot.Ordered.Contains(id))) ||
            !ReferenceEquals(displayed, snapshot) ||
            (action == DesktopCapabilities.Switch && target is { } destination && !CanSwitchTo(snapshot, destination)))
            return null;
        PendingRailAction = window is null ? target ?? Guid.Empty : null;
        PendingAction = action;
        ConfirmedArrival = null;
        ObservationVersion++;
        ActionNotice = null;
        Pending = true;
        int version = generation;
        try
        {
            if (verifyOrigin != null)
            {
                bool verified = await verifyOrigin();
                if (version != generation) return null;
                if (!verified || !ReferenceEquals(DisplaySnapshot, displayed))
                {
                    Snapshot = membershipSnapshot = suspendedSnapshot = null;
                    Unavailable = "Windows could not verify the desktop action's origin.";
                    return DesktopChange.StaleSelection;
                }
            }
            var result = await ConfirmDesktopActionAsync(snapshot, target, version, expectedForeground, action, window, reorder, movePressed);
            if (version != generation) return null;
            if (result == DesktopChange.Unconfirmed)
                InvalidateRailAction(snapshot, target, action);
            else if (window is null && DisplaySnapshot is { } available)
                ActionNotice = result switch
                {
                    DesktopChange.Rejected when reorder != null => "Couldn't reorder desktops. Check the order in Task View.",
                    DesktopChange.Rejected when action == DesktopCapabilities.Close =>
                        "Couldn't close the desktop. Check the desktop list in Task View.",
                    DesktopChange.Rejected when target is null => Supports(DesktopCapabilities.Create)
                        ? "Couldn't add a desktop. Try again." : "Use Task View to add a desktop.",
                    DesktopChange.Rejected => target is { } retryTarget && CanSwitchTo(available, retryTarget)
                        ? "Couldn't switch desktops. Try again." : "Use Task View to switch desktops.",
                    DesktopChange.StaleSelection => "The desktop list changed. Select again.",
                    _ => null
                };
            return result;
        }
        finally { Pending = false; PendingAction = 0; PendingRailAction = null; }
    }

    internal void InvalidateRailAction(DesktopSnapshot source, Guid? target, DesktopCapabilities action)
    {
        suspendedSnapshot = null;
        Snapshot = membershipSnapshot = null;
        ActionNotice = null;
        // A fresh observation can repopulate a reordered rail, but never confirms a previous request.
        unconfirmedSource = action == DesktopCapabilities.Reorder ? null : source;
        unconfirmedTarget = target;
        unconfirmedAction = action;
        Unavailable = action == DesktopCapabilities.Reorder
            ? "Windows did not confirm the new desktop order. Check Task View before trying again."
            : action == DesktopCapabilities.Move
            ? "Windows did not confirm the move and switch. Check Task View before trying again."
            : action == DesktopCapabilities.Close
            ? "Windows did not confirm desktop closure. Check Task View before closing another desktop."
            : target is null
            ? "Windows did not confirm creation. Reopen Overview and check the list before adding another desktop."
            : "Windows did not confirm the switch. Reopen Overview to check the current desktop.";
    }

    private async Task<DesktopChange?> ConfirmDesktopActionAsync(DesktopSnapshot displayed, Guid? target, int version,
        IntPtr expectedForeground, DesktopCapabilities action, WindowActivationTarget? window, DesktopReorder? reorder,
        Func<DesktopSnapshot, CancellationToken, Task<DesktopChange>>? movePressed)
    {
        var before = await ReadSnapshotAsync();
        // A card preview may own the reader at button-up. Wait for a fresh sample, never
        // use the preview's result as authority or repeat an already dispatched move.
        const int interval = 15;
        for (int waited = 0; action == DesktopCapabilities.Move && before.Deferred && waited < DesktopRead.TimeoutMs; waited += interval)
        {
            await Task.Delay(interval);
            if (version != generation || !ReferenceEquals(displayed, DisplaySnapshot)) return null;
            before = await ReadSnapshotAsync();
        }
        if (version != generation) return null;
        if (before.Deferred)
        {
            if (window != null) ActionNotice = "Desktop list busy. Try again.";
            return DesktopChange.Rejected;
        }
        if (before.Snapshot is not { } current || !current.Matches(displayed))
        {
            if (reorder != null) Snapshot = membershipSnapshot = suspendedSnapshot = null;
            else if (membershipSnapshot != null) membershipSnapshot = null;
            else Snapshot = before.Snapshot;
            Unavailable = before.Unavailable ?? (reorder != null ? "The desktop list changed. Select again." : null);
            return DesktopChange.StaleSelection;
        }

        if (!Supports(action))
        {
            if (window != null) ActionNotice = "Desktop moves unavailable. Use Win+Tab.";
            return DesktopChange.Rejected;
        }
        DesktopChange result;
        using var cancellation = new CancellationTokenSource();
        switchCancellation = cancellation;
        try
        {
            result = action switch
            {
                DesktopCapabilities.Reorder when reorder != null =>
                    await provider.ReorderAsync(current, reorder, cancellation.Token, expectedForeground),
                DesktopCapabilities.Move when target is { } id && window is { } selection =>
                    movePressed != null ? await movePressed(current, cancellation.Token) :
                        await provider.MoveAsync(current, selection, id, cancellation.Token, expectedForeground),
                DesktopCapabilities.Close when target is { } id =>
                    await provider.CloseDesktopAsync(current, id, cancellation.Token, expectedForeground),
                DesktopCapabilities.Switch when target is { } id =>
                    await provider.SwitchAsync(current, id, cancellation.Token, expectedForeground),
                DesktopCapabilities.Prepend => await provider.PrependAsync(current, cancellation.Token, expectedForeground),
                DesktopCapabilities.Create => await provider.CreateAsync(current, cancellation.Token, expectedForeground),
                _ => DesktopChange.Rejected
            };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Could not confirm the virtual desktop action: {error}");
            return DesktopChange.Unconfirmed;
        }
        finally { switchCancellation = null; }
        if (version != generation) return null;
        if (result == DesktopChange.Unconfirmed) return result;

        var after = await ReadSnapshotAsync();
        if (version != generation) return null;
        if (after.Deferred && result == DesktopChange.Rejected) return result;
        if (result == DesktopChange.Confirmed && (after.Snapshot is not { } confirmed ||
            !(reorder?.ConfirmedBy(current, confirmed) ?? current.ConfirmsAction(action, target, confirmed))))
            return DesktopChange.Unconfirmed;
        var next = after.Snapshot?.Matches(displayed) == true ? displayed : after.Snapshot;
        // A command readback confirms an action, not an assignment for the tool window.
        if (result == DesktopChange.StaleSelection || reorder != null && result == DesktopChange.Rejected && !ReferenceEquals(next, displayed))
        {
            Snapshot = membershipSnapshot = suspendedSnapshot = null;
            Unavailable = "Windows could not verify the desktop action's origin or list.";
            return result;
        }
        if (result == DesktopChange.Confirmed && next != null && next.Active != displayed.Active) ConfirmedArrival = next;
        if (membershipSnapshot != null)
            membershipSnapshot = ConfirmedArrival == null && (result == DesktopChange.Confirmed || ReferenceEquals(next, displayed)) ? next : null;
        else Snapshot = next;
        Unavailable = after.Unavailable;
        return result;
    }
}
