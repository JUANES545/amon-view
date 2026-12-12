namespace WindowScatter;

internal enum DesktopHopDirection { Left, Right }

internal static class AdjacentDesktopHop
{
    // The inputs are validated desktop snapshots. This plans at most one hop, never a sequence.
    internal static DesktopHopDirection? Plan(DesktopSnapshot displayed, DesktopSnapshot before, Guid target)
    {
        if (!displayed.Matches(before)) return null;

        int sourceIndex = Array.IndexOf(before.Ordered, before.Active);
        int targetIndex = Array.IndexOf(before.Ordered, target);
        if (sourceIndex < 0 || targetIndex < 0) return null;
        return (targetIndex - sourceIndex) switch
        {
            -1 => DesktopHopDirection.Left,
            1 => DesktopHopDirection.Right,
            _ => null
        };
    }

    internal static DesktopChange Confirm(DesktopSnapshot before, Guid target, DesktopSnapshot? after)
        => after is not null && Plan(before, before, target) is not null &&
            after.Active == target && before.Ordered.SequenceEqual(after.Ordered)
            ? DesktopChange.Confirmed
            : DesktopChange.Unconfirmed;
}
