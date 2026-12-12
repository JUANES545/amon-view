namespace WindowScatter;

internal sealed class DesktopSurfacePlacement
{
    private Task<bool>? worker;

    internal bool IsInFlight => worker is { IsCompleted: false };

    internal Task<bool> PlaceAsync(Func<bool> place, CancellationToken cancellation)
    {
        if (IsInFlight) return Task.FromResult(false);
        worker = Task.Run(place, cancellation);
        // Only the wait is cancellable once the shell has accepted the call.
        return worker.WaitAsync(cancellation);
    }

    internal static async Task<DesktopSnapshot?> FollowAsync(Guid target, Func<Guid, CancellationToken, Task<bool>> place,
        Func<Task<DesktopRead>> observe, Func<bool> isCurrent, CancellationToken cancellation)
    {
        // The owner supplies the handoff deadline. A missing read is not a new destination.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!isCurrent()) return null;
            bool placed = await place(target, cancellation);
            Guid? alternative = null;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!isCurrent()) return null;
                var read = await observe().WaitAsync(cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (!isCurrent()) return null;
                Guid? active = read.Snapshot?.Active;
                if (active == target) return placed ? read.Snapshot : null;
                if (active is { } other && alternative == other)
                {
                    target = other;
                    break;
                }
                // Don't redirect owned windows on a single contradictory sample during a switch.
                alternative = active;
                await Task.Delay(30, cancellation);
            }
        }
        return null;
    }
}
