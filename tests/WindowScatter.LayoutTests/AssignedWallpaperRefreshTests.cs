using WindowScatter;
using Xunit;

public sealed class AssignedWallpaperRefreshTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task LastReadCanExpireAndStillConfirmItsFullOrPartialBatch(bool recovered, bool outlivesWait)
    {
        long now = 0;
        CancellationTokenSource? deadline = null;
        var refresh = new AssignedWallpaperRefresh<string>(() => now, () => deadline = new());
        var first = Guid.NewGuid(); var last = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([first, last], first, "epoch");
        var release = new TaskCompletionSource<Dictionary<Guid, string?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new Dictionary<Guid, string?>();
        if (recovered) result[last] = "last";
        int reads = 0, checks = 0, applied = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (ids, _) =>
        {
            if (++reads == 1) return Task.FromResult(new Dictionary<Guid, string?> { [first] = "first" });
            Assert.Equal(new[] { last }, ids);
            if (reads == 2) return Task.FromResult(new Dictionary<Guid, string?>());
            if (outlivesWait) return release.Task;
            deadline!.Cancel();
            return Task.FromResult(result);
        }, () =>
        {
            Assert.False(deadline!.IsCancellationRequested);
            return Task.FromResult(new DesktopRead(++checks == 3 ? snapshot : null, null));
        }, images =>
        {
            applied++;
            Assert.Equal("first", images[first]);
            Assert.Equal(recovered, images.ContainsKey(last));
        });

        await Run(); now += 10_000; await Run(); now += 10_000;
        var waiting = Run();
        if (outlivesWait)
        {
            deadline!.Cancel();
            await waiting.WaitAsync(TimeSpan.FromSeconds(5)); // the reader still owns its handles
            now += 10_000; await Run();
            Assert.Equal((3, 0, 0), (reads, checks, applied));
            release.SetResult(result);
        }
        await waiting;
        for (int i = 0; i < 6; i++) { now += 10_000; await Run(); }
        Assert.Equal((3, 3, 1), (reads, checks, applied));
    }

    [Fact]
    public async Task UnavailablePollRevokesInFlightConfirmationWithoutResettingEitherBudget()
    {
        long now = 0;
        var refresh = new AssignedWallpaperRefresh<string>(() => now, () => new());
        var id = Guid.NewGuid(); var busy = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id, busy], id, "epoch");
        var reply = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, checks = 0, applied = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (ids, _) =>
        {
            if (++reads == 1) return Task.FromResult(new Dictionary<Guid, string?> { [id] = "cached" });
            Assert.Equal(new[] { busy }, ids);
            return Task.FromResult(new Dictionary<Guid, string?>());
        }, () => ++checks == 1 ? reply.Task : Task.FromResult(new DesktopRead(null, null)), _ => applied++);

        await Run(); refresh.ObservationUnavailable(); now += 10_000;
        await Run(); now += 10_000;
        var confirming = Run();
        refresh.ObservationUnavailable();
        await Run();
        reply.SetResult(new(snapshot, null));
        await confirming;
        Assert.Equal((3, 1, 0), (reads, checks, applied));
        for (int i = 0; i < 10; i++) { refresh.ObservationUnavailable(); now += 10_000; await Run(); }
        Assert.Equal((3, 3, 0), (reads, checks, applied));
    }

    [Fact]
    public async Task TimedOutConfirmationCannotPublishOrOverlapTheNextAttempt()
    {
        long now = 0;
        CancellationTokenSource? deadline = null;
        var refresh = new AssignedWallpaperRefresh<string>(() => now, () => deadline = new());
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "epoch");
        var reply = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, checks = 0, applied = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (_, _) =>
        {
            reads++;
            return Task.FromResult(new Dictionary<Guid, string?> { [id] = "cached" });
        }, () => ++checks == 1 ? reply.Task : Task.FromResult(new DesktopRead(snapshot, null)),
        images => { applied++; Assert.Equal("cached", images[id]); });

        var waiting = Run();
        deadline!.Cancel();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        now += 10_000; await Run();
        Assert.Equal((1, 1, 0), (reads, checks, applied));
        reply.SetResult(new(snapshot, null));
        await Run(); await Run();
        Assert.Equal((1, 2, 1), (reads, checks, applied));
    }

    [Fact]
    public async Task HiddenImagesNeedAMatchingPollAndRealInvalidationDiscardsThem()
    {
        var refresh = new AssignedWallpaperRefresh<string>(() => 0, () => new());
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "epoch");
        int reads = 0, checks = 0;
        bool enabled = true;
        var shown = new List<string>();
        Task Run(DesktopSnapshot poll) => refresh.RefreshAsync(snapshot, poll, () => enabled,
            (_, _) => Task.FromResult(new Dictionary<Guid, string?> { [id] = (++reads).ToString() }),
            () => { checks++; return Task.FromResult(new DesktopRead(snapshot, null)); },
            images => shown.Add(images[id]));

        await Run(snapshot);
        refresh.ObservationUnavailable();
        await Run(snapshot with { Epoch = "different" });
        Assert.Equal(new[] { "1" }, shown);
        await Run(snapshot); await Run(snapshot);
        Assert.Equal((1, 1), (reads, checks));
        enabled = false;
        refresh.Invalidate();
        await Run(snapshot);
        Assert.Equal(new[] { "1", "1" }, shown);
        Assert.Equal((1, 1), (reads, checks));
        enabled = true;
        await Run(snapshot);
        Assert.Equal(new[] { "1", "1", "2" }, shown);
        Assert.Equal((2, 2), (reads, checks));
    }

    [Fact]
    public async Task FailedRestoreBacksOffAndCannotApplyOnEveryPoll()
    {
        long now = 0;
        var refresh = new AssignedWallpaperRefresh<string>(() => now, () => new());
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "epoch");
        int reads = 0, checks = 0, applies = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (_, _) =>
        {
            reads++;
            return Task.FromResult(new Dictionary<Guid, string?> { [id] = "cached" });
        }, () => { checks++; return Task.FromResult(new DesktopRead(snapshot, null)); },
        _ => { if (++applies > 1) throw new InvalidOperationException(); });

        await Run();
        refresh.ObservationUnavailable();
        await Assert.ThrowsAsync<InvalidOperationException>(Run);
        await Run();
        Assert.Equal((1, 1, 2), (reads, checks, applies));
        now += 1_000; await Assert.ThrowsAsync<InvalidOperationException>(Run);
        now += 4_000; await Assert.ThrowsAsync<InvalidOperationException>(Run);
        for (int i = 0; i < 10; i++) { now += 10_000; refresh.ObservationUnavailable(); await Run(); }
        Assert.Equal((1, 3, 4), (reads, checks, applies));
    }

    [Fact]
    public async Task TimeoutAndUnconfirmedReadbackNeverCommitOrRereadTerminalFiles()
    {
        long now = 0;
        CancellationTokenSource? deadline = null;
        var refresh = new AssignedWallpaperRefresh<string>(() => now, () => deadline = new());
        var first = Guid.NewGuid(); var missing = Guid.NewGuid(); var locked = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([missing, first, locked], first, "epoch");
        int reads = 0, checks = 0, applied = 0;
        Task<Dictionary<Guid, string?>> Read(Guid[] ids, CancellationToken token)
        {
            if (++reads == 1)
            {
                Assert.Equal(new[] { first, missing, locked }, ids);
                deadline!.Cancel();
                return Task.FromResult(new Dictionary<Guid, string?> { [first] = "image", [missing] = null });
            }
            Assert.Equal(new[] { locked }, ids);
            return Task.FromResult(new Dictionary<Guid, string?> { [locked] = "recovered" });
        }
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, Read,
            () => Task.FromResult(new DesktopRead(++checks == 1 ? null : snapshot, null)),
            images => { applied++; Assert.Equal(2, images.Count); Assert.Equal("recovered", images[locked]); });

        await Run(); await Run();
        Assert.Equal((1, 0, 0), (reads, checks, applied));
        now = 1_000;
        await Run(); await Run();
        Assert.Equal((2, 1, 0), (reads, checks, applied));
        now = 5_000;
        await Run(); await Run();
        Assert.Equal((2, 2, 1), (reads, checks, applied));
    }

    [Fact]
    public async Task InvalidatedWorkerDrainsBeforeNewReadAndCannotApplyItsImages()
    {
        var refresh = new AssignedWallpaperRefresh<string>(() => 0);
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "epoch");
        var release = new TaskCompletionSource<Dictionary<Guid, string?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int workers = 0, checks = 0, applied = 0;
        CancellationToken previous = default;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (_, token) =>
        {
            if (++workers == 1) { previous = token; return release.Task; }
            return Task.FromResult(new Dictionary<Guid, string?> { [id] = "new" });
        }, () => { checks++; return Task.FromResult(new DesktopRead(snapshot, null)); },
        images => { applied++; Assert.Equal("new", images[id]); });

        var old = Run();
        refresh.Invalidate();
        Assert.True(previous.IsCancellationRequested);
        await Run();
        Assert.Equal(1, workers);
        release.SetResult(new() { [id] = "obsolete" });
        await old;
        Assert.Equal((0, 0), (checks, applied));
        await Run(); await Run();
        Assert.Equal((2, 1, 1), (workers, checks, applied));
    }

    [Fact]
    public async Task PersistentTransientFailureIsBoundedAndInvalidationReopensTheBudget()
    {
        long now = 0;
        var refresh = new AssignedWallpaperRefresh<string>(() => now);
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "epoch");
        int reads = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (_, _) =>
        {
            reads++;
            return Task.FromResult(new Dictionary<Guid, string?>()); // temporary sharing failure
        }, () => throw new InvalidOperationException("Nothing to confirm."), _ => throw new InvalidOperationException("No image applied."));
        for (int i = 0; i < 10; i++) { await Run(); now += 10_000; }
        Assert.Equal(3, reads);
        refresh.Invalidate(); await Run();
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task MismatchedEpochDoesNotApplyEvenAnEmptyResultUntilConfirmed()
    {
        long now = 0;
        var refresh = new AssignedWallpaperRefresh<string>(() => now);
        var id = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([id], id, "before");
        int reads = 0, checks = 0, applied = 0;
        Task Run() => refresh.RefreshAsync(snapshot, snapshot, () => true, (_, _) =>
        {
            reads++;
            return Task.FromResult(new Dictionary<Guid, string?> { [id] = null });
        }, () => Task.FromResult(new DesktopRead(++checks == 1 ? snapshot with { Epoch = "changed" } : snapshot, null)),
        images => { Assert.Empty(images); applied++; });
        await Run(); Assert.Equal(0, applied);
        now = 1_000; await Run(); await Run();
        Assert.Equal((1, 2, 1), (reads, checks, applied));
    }
}
