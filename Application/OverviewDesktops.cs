namespace WindowScatter;

internal sealed record DesktopSnapshot(Guid[] Ordered, Guid Active, string Epoch)
{
    internal bool Matches(DesktopSnapshot other) =>
        Epoch == other.Epoch && Active == other.Active && Ordered.SequenceEqual(other.Ordered);

    internal bool ConfirmsCreation(DesktopSnapshot after)
    {
        if (after.Ordered.Length != Ordered.Length + 1) return false;
        var added = after.Ordered.Where(id => !Ordered.Contains(id)).ToArray();
        return added.Length == 1 && added[0] != Guid.Empty &&
            (after.Active == Active || after.Active == added[0]) &&
            after.Ordered.Where(id => id != added[0]).SequenceEqual(Ordered);
    }
}
internal sealed record DesktopRead(DesktopSnapshot? Snapshot, string? Unavailable);
internal enum DesktopChange { Confirmed, Rejected, Unconfirmed, StaleSelection }
[Flags]
internal enum DesktopCapabilities { List = 1, Switch = 2, Move = 4, Create = 8 }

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
    // Revalidate the snapshot epoch, window identity and source desktop before dispatch; confirm by readback.
    Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target);
}

// Shared by the overview surfaces. Provider implementations must bound native work off the dispatcher.
internal sealed class OverviewDesktopState(IOverviewDesktops provider)
{
    private int generation;
    private CancellationTokenSource? switchCancellation;
    internal DesktopSnapshot? Snapshot { get; private set; }
    internal string? Unavailable { get; private set; }
    internal string? ActionNotice { get; private set; }
    private DesktopSnapshot? suspendedSnapshot;
    private DesktopSnapshot? unconfirmedSource;
    private Guid? unconfirmedTarget;
    internal int ObservationVersion { get; private set; }
    internal bool Pending { get; private set; }
    // Empty identifies the creation button; a window move does not arm a switch cue.
    internal Guid? PendingRailAction { get; private set; }
    internal bool Supports(DesktopCapabilities capability) => (provider.Capabilities & capability) == capability;
    internal bool CanSwitchTo(DesktopSnapshot snapshot, Guid target) => provider.CanSwitchTo(snapshot, target);
    internal Task<DesktopRead> ObserveAsync() => ReadSnapshotAsync();

    internal bool SuspendObservation()
    {
        if (Pending) return false;
        ObservationVersion++;
        if (Snapshot is null) return false;
        suspendedSnapshot = Snapshot;
        Snapshot = null;
        return true;
    }

    internal bool UpdateObservation(DesktopSnapshot observed) => UpdateObservation(observed, out _);

    internal bool UpdateObservation(DesktopSnapshot observed, out bool resumed)
    {
        resumed = false;
        if (Pending || Snapshot?.Matches(observed) == true) return false;
        if (unconfirmedSource is { } source && !(unconfirmedTarget is { } target
            ? observed.Active == target && observed.Ordered.SequenceEqual(source.Ordered)
            : source.ConfirmsCreation(observed))) return false;
        ObservationVersion++;
        unconfirmedSource = null;
        ActionNotice = null;
        // Preserve the wallpaper read budget and cache only for the same verified snapshot.
        resumed = suspendedSnapshot?.Matches(observed) == true;
        Snapshot = resumed ? suspendedSnapshot : observed;
        suspendedSnapshot = null;
        Unavailable = null;
        return true;
    }

    internal void Close()
    {
        generation++;
        ObservationVersion++;
        switchCancellation?.Cancel();
        suspendedSnapshot = null;
        Snapshot = null;
        Unavailable = null;
        ActionNotice = null;
        unconfirmedSource = null;
    }

    internal async Task OpenAsync()
    {
        Close();
        if (!Supports(DesktopCapabilities.List)) return;
        // A poll or user action may supersede this read without closing Overview.
        int version = ObservationVersion;
        var result = await ReadSnapshotAsync();
        if (version != ObservationVersion) return;
        Snapshot = result.Snapshot;
        Unavailable = result.Unavailable;
    }

    private async Task<DesktopRead> ReadSnapshotAsync()
    {
        DesktopRead result;
        try { result = await provider.ReadAsync(); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Could not read the desktop list: {error}");
            return new(null, "Windows did not return the desktop list.");
        }
        var snapshot = result.Snapshot;
        if (snapshot is not null && snapshot.Active != Guid.Empty && snapshot.Ordered.Contains(snapshot.Active)
            && snapshot.Ordered.All(id => id != Guid.Empty) && snapshot.Ordered.Distinct().Count() == snapshot.Ordered.Length
            && !string.IsNullOrWhiteSpace(snapshot.Epoch))
            return new(snapshot with { Ordered = (Guid[])snapshot.Ordered.Clone() }, null);
        return new(null, result.Unavailable ?? "Windows did not return a valid desktop list.");
    }

    internal Task<DesktopChange?> CreateAsync(DesktopSnapshot displayed, IntPtr expectedForeground) =>
        RunActionAsync(null, null, displayed, expectedForeground);

    internal Task<DesktopChange?> ChangeAsync(Guid target, WindowActivationTarget? window, DesktopSnapshot? displayed = null,
        IntPtr expectedForeground = default) => RunActionAsync(target, window, displayed, expectedForeground);

    private async Task<DesktopChange?> RunActionAsync(Guid? target, WindowActivationTarget? window, DesktopSnapshot? displayed,
        IntPtr expectedForeground)
    {
        if (!Supports(target is null ? DesktopCapabilities.Create :
                window is null ? DesktopCapabilities.Switch : DesktopCapabilities.Move) ||
            Pending || Snapshot is not { } snapshot ||
            (target is { } id && (id == snapshot.Active || !snapshot.Ordered.Contains(id))) ||
            (window is null && (!ReferenceEquals(displayed, snapshot) ||
                (target is { } destination && !CanSwitchTo(snapshot, destination)))))
            return null;
        PendingRailAction = window is null ? target ?? Guid.Empty : null;
        ObservationVersion++;
        ActionNotice = null;
        Pending = true;
        int version = generation;
        try
        {
            var result = window is { } selection && target is { } moveTarget
                ? await provider.MoveAsync(snapshot, selection, moveTarget)
                : await ConfirmDesktopActionAsync(snapshot, target, version, expectedForeground);
            if (version != generation) return null;
            if (result == DesktopChange.Unconfirmed && window is null)
                InvalidateRailAction(snapshot, target);
            else if (result == DesktopChange.Unconfirmed)
            {
                Snapshot = null;
                Unavailable = "Windows did not confirm the desktop action. Reopen Overview to refresh.";
            }
            else if (window is null && Snapshot is not null)
                ActionNotice = result switch
                {
                    DesktopChange.Rejected when target is null => Supports(DesktopCapabilities.Create)
                        ? "Couldn't add a desktop. Try again." : "Use Task View to add a desktop.",
                    DesktopChange.Rejected => target is { } retryTarget && CanSwitchTo(Snapshot, retryTarget)
                        ? "Couldn't switch desktops. Try again." : "Use Task View to switch desktops.",
                    DesktopChange.StaleSelection => "The desktop list changed. Select again.",
                    _ => null
                };
            return result;
        }
        finally { Pending = false; PendingRailAction = null; }
    }

    internal void InvalidateRailAction(DesktopSnapshot source, Guid? target)
    {
        suspendedSnapshot = null;
        Snapshot = null;
        ActionNotice = null;
        unconfirmedSource = source;
        unconfirmedTarget = target;
        Unavailable = target is null
            ? "Windows did not confirm creation. Reopen Overview and check the list before adding another desktop."
            : "Windows did not confirm the switch. Reopen Overview to check the current desktop.";
    }

    private async Task<DesktopChange?> ConfirmDesktopActionAsync(DesktopSnapshot displayed, Guid? target, int version,
        IntPtr expectedForeground)
    {
        var before = await ReadSnapshotAsync();
        if (version != generation) return null;
        if (before.Snapshot is not { } current || !current.Matches(displayed))
        {
            Snapshot = before.Snapshot;
            Unavailable = before.Unavailable;
            return DesktopChange.StaleSelection;
        }

        DesktopChange result;
        using var cancellation = new CancellationTokenSource();
        switchCancellation = cancellation;
        try
        {
            result = target is { } id
                ? await provider.SwitchAsync(current, id, cancellation.Token, expectedForeground)
                : await provider.CreateAsync(current, cancellation.Token, expectedForeground);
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
        if (result == DesktopChange.Confirmed && (after.Snapshot is not { } confirmed ||
            (target is { } destination
                ? confirmed.Active != destination || !current.Ordered.SequenceEqual(confirmed.Ordered)
                : !current.ConfirmsCreation(confirmed))))
            return DesktopChange.Unconfirmed;
        Snapshot = after.Snapshot?.Matches(displayed) == true ? displayed : after.Snapshot;
        Unavailable = after.Unavailable;
        return result;
    }
}
