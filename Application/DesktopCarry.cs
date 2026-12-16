namespace WindowScatter;

internal enum CarryAction { Reject, Switch, Observe, Move }

// Each physical arrow names one neighbor. A release seals the route, not the last visible desktop.
internal sealed class DesktopCarry(DesktopSnapshot source, WindowActivationTarget window, int generation)
{
    internal DesktopSnapshot Source { get; } = source;
    internal WindowActivationTarget Window => window;
    internal int Generation => generation;
    internal DesktopSnapshot Current { get; private set; } = source;
    internal Guid? Pending { get; private set; }
    private DesktopHopDirection? queued;
    internal bool AtEdge { get; private set; }
    internal bool Released { get; private set; }
    private bool finished;
    private long deadline;
    private const int TimeoutMs = 1200;
    private volatile bool switching;

    internal int Remaining(long now) => Pending == null ? TimeoutMs : (int)Math.Clamp(deadline - now, 0, TimeoutMs);

    // The native worker opens this window only at SwitchDesktop or on observing the exact neighbor.
    internal void Switching() => switching = true;
    internal bool InHandoff => switching && !finished && Pending != null;
    internal bool CanRecoverCapture(bool held, bool competing, nint foreground, nint owner) =>
        InHandoff && held && !Released && !competing && (foreground == 0 || foreground == owner);

    internal static CarryAction Decide(Guid source, DesktopSnapshot before, Guid? neighbor, DesktopSnapshot current)
    {
        if (!before.Ordered.Contains(source)) return CarryAction.Reject;
        if (neighbor is not { } target)
            return before.Active != source && before.Matches(current) ? CarryAction.Move : CarryAction.Reject;
        if (AdjacentDesktopHop.Plan(before, before, target) == null) return CarryAction.Reject;
        if (before.Matches(current)) return CarryAction.Switch;
        return AdjacentDesktopHop.Confirm(before, target, current) == DesktopChange.Confirmed
            ? CarryAction.Observe : CarryAction.Reject;
    }

    internal bool Begin(DesktopHopDirection direction, long now)
    {
        if (finished || Released) return false;
        if (Pending != null)
        {
            if (queued != null) { Cancel(); return false; }
            queued = direction;
            return true;
        }
        int index = Array.IndexOf(Current.Ordered, Current.Active);
        if (index < 0) return false;
        int next = index + (direction == DesktopHopDirection.Left ? -1 : 1);
        AtEdge = (uint)next >= (uint)Current.Ordered.Length;
        if (!AtEdge)
        {
            Pending = Current.Ordered[next];
            deadline = now + TimeoutMs;
        }
        return true;
    }

    internal bool BeginQueued(long now)
    {
        if (Pending != null || queued is not { } direction) return false;
        queued = null;
        return Begin(direction, now);
    }

    internal bool Confirm(DesktopSnapshot? observed, long now)
    {
        if (finished || Pending is not { } id || Remaining(now) == 0 ||
            AdjacentDesktopHop.Confirm(Current, id, observed) != DesktopChange.Confirmed)
        {
            Cancel();
            return false;
        }
        Current = observed!;
        switching = false;
        Pending = null;
        return true;
    }

    internal bool Release(bool validArea, long now)
    {
        if (finished || Released) return false;
        Released = true;
        if (!validArea || queued != null || AtEdge || Pending == null && Current.Active == Source.Active ||
            Pending != null && Remaining(now) == 0) Cancel();
        return !finished;
    }

    internal bool TakeDrop()
    {
        if (finished || !Released || Pending != null || Current.Active == Source.Active) return false;
        finished = true;
        return true;
    }

    internal void Cancel() => finished = true;
}
