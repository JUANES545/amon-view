using WindowScatter;
using Xunit;

public class OverviewDesktopsTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(13, true)]
    [InlineData(32, true)]
    public async Task MoveWaitsForTheInitiatingReleaseButCancelsOnFocusLoss(int input, bool menu)
    {
        int reads = 0;
        short Releasing(int key) => key == input && ++reads <= 2 ? short.MinValue : (short)0;
        int primary = input == 2 ? 2 : 1;
        Assert.True(await ShortcutDesktopSwitch.WaitForMoveReleaseAsync(Releasing, primary, menu, () => true));
        Assert.True(reads >= 3);
        reads = 0;
        Assert.False(await ShortcutDesktopSwitch.WaitForMoveReleaseAsync(Releasing, primary, menu, () => false));
    }

    [Fact]
    public async Task AStuckMouseButtonCannotPassTheReleaseCheck()
    {
        Assert.False(await ShortcutDesktopSwitch.WaitForMoveReleaseAsync(_ => short.MinValue, 1, false, () => true));
    }

    [Fact]
    public async Task BusyReaderDoesNotDispatchOrLoseTheRetryTicket()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var ticket = state.DisplaySnapshot!;
        provider.Read = Task.FromResult(DesktopRead.ReaderBusy);
        Assert.Equal(DesktopChange.Rejected, await state.ChangeAsync(provider.Target, new(7, 8, 9), ticket, 1,
            () => Task.FromResult(true)));
        Assert.Same(ticket, state.DisplaySnapshot);
        Assert.NotNull(state.ActionNotice);
        Assert.False(state.Pending);
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public async Task MoveWaitsForAPreviewThatDrainsWithinTheMetadataBudget()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var ticket = state.DisplaySnapshot!;
        provider.BusyReads = 10;
        var window = new WindowActivationTarget(7, 8, 9);
        var move = state.ChangeAsync(provider.Target, window, ticket, 1, () =>
        {
            Assert.Equal(DesktopCapabilities.Move, state.PendingAction);
            return Task.FromResult(true);
        });
        Assert.True(state.Pending);
        await Task.WhenAny(move, provider.MoveStarted.Task).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, provider.Actions);
        Assert.Equal(window, provider.Window);
        provider.Read = Task.FromResult(new DesktopRead(ticket with { Active = provider.Target, Epoch = "next" }, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await move);
        Assert.Equal(provider.Target, state.ConfirmedArrival?.Active);
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ButtonUpKeepsItsOriginalProofAndNeverFallsBackToAnUnpinnedMove(bool cancel)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        var opening = state.PrepareOpening()!;
        var ticket = (await opening.Read).Snapshot!;
        var labels = new TaskCompletionSource();
        var publishing = state.PublishOpeningAsync(opening, Task.FromResult(new DesktopSurfaceLocation(null, true)),
            () => true, _ => labels.Task, () => labels.Task);
        Assert.Null(state.DisplaySnapshot);
        labels.SetResult();
        Assert.True(await publishing);
        Assert.Same(ticket, state.DisplaySnapshot);
        var proof = new TaskCompletionSource();
        int moves = 0;
        var drop = state.ChangeAsync(provider.Target, new(7, 8, 9), ticket, 1, () => Task.FromResult(true),
            async (snapshot, token) =>
            {
                await proof.Task.WaitAsync(token);
                Assert.True(ticket.Matches(snapshot));
                moves++;
                provider.Read = Task.FromResult(new DesktopRead(ticket with { Active = provider.Target, Epoch = "next" }, null));
                return DesktopChange.Confirmed;
            });
        Assert.True(state.Pending);
        Assert.Null(await state.ChangeAsync(provider.Target, new(8, 8, 9), ticket, 1, () => Task.FromResult(true)));
        if (cancel) state.Close();
        proof.SetResult();
        Assert.Equal(cancel ? null : DesktopChange.Confirmed, await drop);
        Assert.Equal(cancel ? 0 : 1, moves);
        Assert.Equal(0, provider.Actions);
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("reordered")]
    [InlineData("closed")]
    public async Task AQuickDropWaitsForItsOwnFreshReadAfterAPreview(string outcome)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var ticket = state.DisplaySnapshot!;
        provider.Read = Task.FromResult(DesktopRead.ReaderBusy);
        var move = state.ChangeAsync(provider.Target, new(7, 8, 9), ticket, 1, () => Task.FromResult(true));
        Assert.True(state.Pending);
        Assert.Equal(0, provider.Actions);
        if (outcome == "closed") state.Close();
        provider.Read = Task.FromResult(new DesktopRead(outcome == "reordered"
            ? ticket with { Ordered = [provider.Target, provider.Source] } : ticket, null));
        provider.Completion.SetResult(DesktopChange.Rejected);
        var result = await move;
        Assert.Equal(outcome == "ready" ? 1 : 0, provider.Actions);
        Assert.Equal(outcome switch
        {
            "closed" => (DesktopChange?)null,
            "reordered" => DesktopChange.StaleSelection,
            _ => DesktopChange.Rejected
        }, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CarryFollowsOnlyTheCurrentTicketWithoutUpgradingUnassignedHosts(bool membership)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!,
            Task.FromResult(membership ? new DesktopSurfaceLocation(null, true) : new DesktopSurfaceLocation(provider.Source)),
            () => true, _ => Task.CompletedTask, () => Task.CompletedTask));
        var first = state.DisplaySnapshot!;
        var next = first with { Active = provider.Target, Epoch = "next" };
        Assert.False(state.FollowCarry(first with { }, next));
        Assert.False(state.FollowCarry(first, next with { Ordered = [provider.Target, provider.Source] }));
        Assert.True(state.FollowCarry(first, next));
        Assert.Same(next, state.DisplaySnapshot);
        Assert.Equal(membership, state.Snapshot == null);
        state.Close();
        Assert.False(state.FollowCarry(next, first));
        Assert.Equal(0, provider.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrivateOpeningCannotPublishOnAnUnknownOrDifferentSurfaceOrAfterInvalidation(bool unknown)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        var opening = state.PrepareOpening()!;
        var current = (await opening.Read).Snapshot!;
        Assert.Null(state.Snapshot);
        Assert.False(state.TryPublishOpening(opening, unknown ? null : provider.Target));
        Assert.Null(state.Snapshot);
        state.SuspendObservation();
        Assert.False(state.TryPublishOpening(opening, current.Active));
        var fresh = state.PrepareOpening()!;
        await fresh.Read;
        Assert.True(state.TryPublishOpening(fresh, current.Active));
        Assert.False(state.TryPublishOpening(fresh, current.Active));
    }

    [Fact]
    public async Task ReopeningDuringTheCatalogBudgetPublishesOnlyTheLatestVerifiedList()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        var owner = Task.FromResult(new DesktopSurfaceLocation(provider.Source));
        var labels = new TaskCompletionSource();
        var deadline = new TaskCompletionSource();
        var old = state.PublishOpeningAsync(state.PrepareOpening()!, owner, () => true, _ => labels.Task, () => deadline.Task);
        Assert.False(old.IsCompleted);
        Assert.Null(state.Snapshot);
        state.Close();
        var newer = state.PrepareOpening()!;
        var latest = state.PublishOpeningAsync(newer, owner, () => true, _ => Task.CompletedTask,
            () => throw new InvalidOperationException("A ready catalog must not spend the budget."));
        Assert.True(await latest);
        deadline.SetResult(); labels.SetResult();
        Assert.False(await old);
        Assert.Same((await newer.Read).Snapshot, state.Snapshot);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CatalogOrBudgetCanReleaseTheFirstPublicationButNotBeforeLocation(bool catalogFirst)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        var owner = new TaskCompletionSource<DesktopSurfaceLocation>();
        var labels = new TaskCompletionSource();
        var deadline = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var gate = state.PublishOpeningAsync(state.PrepareOpening()!, owner.Task, () => true,
            _ => labels.Task, () => { started.SetResult(); return deadline.Task; });
        Assert.False(started.Task.IsCompleted);
        Assert.Null(state.Snapshot);
        owner.SetResult(new(provider.Source));
        await started.Task;
        Assert.False(gate.IsCompleted);
        (catalogFirst ? labels : deadline).SetResult();
        Assert.True(await gate);
        var published = state.Snapshot;
        (catalogFirst ? deadline : labels).SetResult();
        Assert.Same(published, state.Snapshot);
    }

    [Fact]
    public async Task CurrentUnassignedToolWindowNeedsAFreshGestureAndCannotSupplyWindowAuthority()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create | DesktopCapabilities.Switch | DesktopCapabilities.Move };
        var state = new OverviewDesktopState(provider);
        var withoutId = Task.FromResult(new DesktopSurfaceLocation(null, true));
        int paints = 0;
        Task<bool> Open(OverviewDesktopState.Opening o, Task<DesktopSurfaceLocation> owner) => state.PublishOpeningAsync(o, owner,
            () => true, _ => Task.CompletedTask, () => throw new InvalidOperationException(), _ => paints++);
        var opening = state.PrepareOpening()!;
        var original = (await opening.Read).Snapshot!;
        Assert.True(await Open(opening, withoutId));
        Assert.Same(original, state.DisplaySnapshot);
        Assert.Null(state.Snapshot);
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Move));
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Create | DesktopCapabilities.Switch));
        Assert.Equal((DesktopCapabilities)0, state.RailCapabilities(false));
        Assert.Null(await state.ChangeAsync(provider.Target, null, original, 1));
        Assert.Null(await state.CreateAsync(original, 1));
        Assert.Null(await state.ChangeAsync(provider.Target, new(1,2,3)));
        Assert.Equal(0, provider.Actions);
        Assert.True(await Open(state.PrepareOpening()!, withoutId));
        Assert.Equal(1, paints);
        Assert.True(await Open(state.PrepareOpening()!, Task.FromResult(new DesktopSurfaceLocation(original.Active))));
        Assert.Same(state.Snapshot, state.DisplaySnapshot);
        Assert.Equal(2, paints);
        state.Close();
        Assert.Null(state.DisplaySnapshot);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MembershipGestureSendsOneCheckedChordAndReusesOnlyVerifiedDestinationSurfaces(bool create, bool keepActive)
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        var added = Guid.NewGuid();
        var after = new DesktopSnapshot(create ? [before.Ordered[0], added, before.Ordered[1]] : before.Ordered,
            create ? keepActive ? before.Active : added : metadata.Target, "after");
        int sent = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => 7, _ => 0, (n, keys, _) =>
        {
            sent++;
            Assert.Equal(6u, n);
            Assert.Equal(create ? 0x44 : 0x27, keys[2].data.keyboard.virtualKey);
            metadata.Read = Task.FromResult(new DesktopRead(after, null));
            return n;
        }, locateForeground: hwnd => hwnd == 7 ? new(null, true) : default);
        provider.SetEnabled(true);
        var state = new OverviewDesktopState(provider);
        var location = Task.FromResult(new DesktopSurfaceLocation(null, true));
        async Task Publish() => Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!, location, () => true,
            _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        await Publish();
        var ticket = state.DisplaySnapshot!;
        var check = new TaskCompletionSource<bool>();
        var action = create ? state.CreateAsync(ticket, 7, () => check.Task) :
            state.ChangeAsync(metadata.Target, null, ticket, 7, () => check.Task);
        Assert.True(state.Pending);
        Assert.Null(await state.CreateAsync(ticket, 7, () => Task.FromResult(true)));
        Assert.Equal(0, sent);
        check.SetResult(true);
        Assert.Equal(DesktopChange.Confirmed, await action);
        Assert.Equal(1, sent);
        if (keepActive) Assert.True(after.Matches(state.DisplaySnapshot!));
        else { Assert.Null(state.DisplaySnapshot); Assert.True(after.Matches(state.ConfirmedArrival!)); }
        Assert.Null(state.Snapshot);
        Assert.Null(await state.ChangeAsync(metadata.Target, new(1, 2, 3)));
        if (!keepActive)
        {
            state.Close();
            var destination = await DesktopSurfacePlacement.ResumeCurrentAsync(after, () => Task.FromResult(true),
                state.ObserveAsync, () => true, default);
            Assert.True(after.Matches(destination!));
            await Publish();
            Assert.True(after.Matches(state.DisplaySnapshot!));
            Assert.Null(state.Snapshot);
        }
    }

    [Theory]
    [InlineData("foreground lost")]
    [InlineData("wrong desktop")]
    [InlineData("unknown")]
    [InlineData("cancelled")]
    public async Task MembershipCreateRejectsMissingGestureEvidenceAndCannotReplayAnOldTicket(string reason)
    {
        var metadata = new TestProvider();
        int sends = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => reason == "foreground lost" ? 9 : 7, _ => 0,
            (n,_,_) => { sends++; return n; }, locateForeground: _ => reason == "wrong desktop" ? new(metadata.Target) : default);
        provider.SetEnabled(true);
        var state = new OverviewDesktopState(provider);
        var open = state.PrepareOpening()!;
        Assert.True(await state.PublishOpeningAsync(open, Task.FromResult(new DesktopSurfaceLocation(null,true)), () => true,
            _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        var old = state.DisplaySnapshot!;
        var origin = new TaskCompletionSource<bool>();
        var request = state.CreateAsync(old, 7, () => origin.Task);
        if (reason == "cancelled") state.Close();
        origin.SetResult(true);
        var result = await request;
        Assert.Equal(reason switch { "cancelled" => (DesktopChange?)null, "foreground lost" => DesktopChange.Rejected, _ => DesktopChange.StaleSelection }, result);
        Assert.Equal(0, sends);
        Assert.Null(state.Snapshot);
        if (reason != "foreground lost") Assert.Null(state.DisplaySnapshot);
    }

    [Fact]
    public async Task DowngradeMakesTheExactTicketAndAllPrivateAuthoritiesStale()
    {
        var metadata = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create | DesktopCapabilities.Move };
        var state = new OverviewDesktopState(metadata);
        await state.OpenAsync();
        var exact = state.Snapshot!;
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Move));
        Assert.True(state.SuspendObservation());
        var weak = state.PrepareOpening()!;
        Assert.True(await state.PublishOpeningAsync(weak, Task.FromResult(new DesktopSurfaceLocation(null,true)), () => true,
            _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        Assert.Null(state.Snapshot);
        Assert.NotSame(exact, state.DisplaySnapshot);
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Move));
        Assert.Null(await state.CreateAsync(exact, 7, () => throw new InvalidOperationException("Stale peer reached preflight")));
        Assert.Null(await state.ChangeAsync(metadata.Target, new(1,2,3)));
        Assert.Equal(0, metadata.Actions);
    }

    [Fact]
    public void MixedSurfaceEvidenceNeverHidesAConflictingAssignmentOrGrantsExactAuthority()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var mixed = DesktopSurfaceLocation.Combine([new(a), new(null,true)]);
        Assert.True(mixed.Corroborates(a)); Assert.True(mixed.CurrentWithoutId);
        Assert.False(mixed.Corroborates(b));
        Assert.False(DesktopSurfaceLocation.Combine([new(a), new(b)]).Corroborates(a));
        Assert.False(DesktopSurfaceLocation.Combine([new(null,true), default]).Corroborates(a));
        Assert.False(DesktopSurfaceLocation.Combine([]).Corroborates(a));
    }

    [Theory]
    [InlineData("lost surface")]
    [InlineData("changed list")]
    [InlineData("cancelled")]
    public async Task MembershipHandoffNeverReopensWhenARequiredCheckFails(string reason)
    {
        var source = Guid.NewGuid(); var dest = Guid.NewGuid();
        var expected = new DesktopSnapshot([source, dest], dest, "after");
        bool live = true;
        int reads = 0;
        var result = await DesktopSurfacePlacement.ResumeCurrentAsync(expected, () => Task.FromResult(reason != "lost surface"),
            () =>
            {
                reads++;
                if (reason == "cancelled" && reads == 2) live = false;
                return Task.FromResult(new DesktopRead(reason == "changed list" && reads == 2 ? expected with { Active = source } : expected, null));
            }, () => live, default);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("other desktop")]
    [InlineData("changed list")]
    [InlineData("closed during recheck")]
    public async Task UnknownConflictingOrStaleEvidenceCannotPublishEvenAnInformationalList(string scenario)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        var opening = state.PrepareOpening()!;
        var original = (await opening.Read).Snapshot!;
        var reply = new TaskCompletionSource<DesktopRead>();
        provider.Read = reply.Task;
        var owner = scenario switch
        {
            "unknown" => default,
            "other desktop" => new DesktopSurfaceLocation(provider.Target, true),
            _ => new DesktopSurfaceLocation(null, true)
        };
        var gate = state.PublishOpeningAsync(opening, Task.FromResult(owner), () => true, _ => Task.CompletedTask,
            () => throw new InvalidOperationException());
        if (scenario == "closed during recheck") state.Close();
        reply.SetResult(new(scenario == "changed list" ? original with { Active = provider.Target } : original, null));
        Assert.False(await gate);
        Assert.Null(state.DisplaySnapshot);
        Assert.Null(state.Snapshot);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(unchecked((int)0x8002802B), true)]
    [InlineData(unchecked((int)0x80070490), true)]
    [InlineData(unchecked((int)0x80070005), false)]
    [InlineData(1400, false)]
    public void MissingAssignmentDoesNotIncludeDeniedOrRecycledHandles(int status, bool expected) =>
        Assert.Equal(expected, DesktopSurfaceLocation.IsMissingAssignment(status, Guid.Empty));

    [Fact]
    public void PartialCardRegistrationKeepsHealthyThumbnailsUntilEligibilityOrOrderChanges()
    {
        var bounds = new PhysicalWindowRect { Right = 100, Bottom = 80 };
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] eligible = [(new(1, 2, 3), bounds), (new(2, 2, 4), bounds)];
        Assert.Null(DesktopCardRequest.AfterRegistration(bounds, eligible, registered: 0));
        var partial = DesktopCardRequest.AfterRegistration(bounds, eligible, registered: 1)!;
        Assert.True(partial.Matches(bounds, [.. eligible]));
        Assert.False(partial.Matches(bounds, [eligible[1]])); // affinity revoked on the first source
        Assert.False(partial.Matches(bounds, [eligible[1], eligible[0]]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void VisibleRailConsumesTheDropIndependentlyOfDesktopCapability(double dpi)
    {
        Guid active = Guid.NewGuid(), other = Guid.NewGuid();
        var snapshot = new DesktopSnapshot([active, other], active, "epoch");
        const int left = -2000, top = -500;
        (bool OverStrip, Guid? Target) Hit(double physicalX, double physicalY, DesktopSnapshot? permission, Func<Guid?> getId) =>
            DesktopRailDrop.At((physicalX - left) / dpi, (physicalY - top) / dpi, 600, 80, () => permission, getId);
        Guid? MustNotHit() => throw new InvalidOperationException("Hit-tested an ineligible desktop.");

        Assert.Equal((true, (Guid?)null), Hit(left, top, null, MustNotHit)); // read-only or pending, even on another display
        foreach (Guid? id in new Guid?[] { null, active, Guid.NewGuid() }) // + / whitespace, current, stale
            Assert.Equal((true, (Guid?)null), Hit(left + 15 * dpi, top + 8 * dpi, snapshot, () => id));
        Assert.Equal((true, (Guid?)other), Hit(left, top, snapshot, () => other));
        Assert.False(Hit(left, top + 80 * dpi, snapshot, MustNotHit).OverStrip); // physical move still eligible below
        Assert.False(Hit(left + 600 * dpi, top, snapshot, MustNotHit).OverStrip);
    }

    [Fact]
    public void DesktopCardsShareOneStackingReadWithinARefreshOnly()
    {
        int captures = 0;
        List<IntPtr> Capture() => ++captures == 1 ? [2, 1] : [1, 2];
        var order = new WindowStacking.CardOrder(Capture);
        var a = new WindowInfo { Handle = 1, Identity = new(1, 4, 5), OriginalRect = new() { Right = 1000, Bottom = 500 } };
        var b = new WindowInfo { Handle = 2, Identity = new(2, 4, 5), OriginalRect = a.OriginalRect };
        var bounds = new PhysicalWindowRect { Right = 192, Bottom = 108 };
        Assert.Empty(DesktopCardGeometry.SelectSources(null, 1920, 1080, [a, b], 6, order.Sort));
        Assert.Single(DesktopCardGeometry.SelectSources(bounds, 1920, 1080, [a], 6, order.Sort));
        Assert.Equal(0, captures);
        Assert.Equal(b.Identity, Assert.Single(DesktopCardGeometry.SelectSources(bounds, 1920, 1080, [a, b], 1, order.Sort)).Window);
        Assert.Equal(new IntPtr[] { 2, 1 }, order.FrontToBack);
        Assert.Equal(1, captures);
        var next = new WindowStacking.CardOrder(Capture);
        Assert.Equal(new IntPtr[] { 1, 2 }, next.FrontToBack);
        Assert.Equal(a.Identity, Assert.Single(DesktopCardGeometry.SelectSources(bounds, 1920, 1080, [a, b], 1, next.Sort)).Window);
        Assert.Equal(2, captures);
    }

    [Fact]
    public void ClippedAndUnusableCardsRequireNoStackingReadAndDoNotSpendDisplayBudget()
    {
        var aperture = DesktopCardGeometry.PixelBounds(-99.8, 10.1, 100.9, 111.9);
        Assert.Equal(new PhysicalWindowRect { Left = -99, Top = 11, Right = 100, Bottom = 111 }, aperture);
        Assert.Null(DesktopCardGeometry.PixelBounds(0.1, 0, 0.9, 8));
        var one = new WindowInfo { Handle = 1, Identity = new(1, 4, 5), OriginalRect = new() { Right = 1000, Bottom = 500 } };
        var two = new WindowInfo { Handle = 2, Identity = new(2, 4, 5), OriginalRect = one.OriginalRect };
        int reads = 0;
        IEnumerable<WindowInfo> Stack(WindowInfo[] windows) { reads++; return windows.Reverse(); }
        Assert.Empty(DesktopCardGeometry.SelectSources(null, 1920, 1080, [one, two], 6, Stack));
        Assert.Empty(DesktopCardGeometry.SelectSources(aperture, 1920, 1080, [one, two], 0, Stack));
        two.WasMinimized = true;
        Assert.Empty(DesktopCardGeometry.SelectSources(aperture, 1920, 1080, [two], 6, Stack));
        Assert.Equal(one.Identity, Assert.Single(DesktopCardGeometry.SelectSources(aperture, 1920, 1080, [one, two], 6, Stack)).Window);
        Assert.Equal(0, reads);
        two.WasMinimized = false;
        Assert.Equal(one.Identity, Assert.Single(DesktopCardGeometry.SelectSources(aperture, 1920, 1080, [one, two], 1, Stack)).Window);
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(true, false, false, 0, 0, 0)]
    [InlineData(false, true, false, 1, 0, 0)]
    [InlineData(false, false, true, 1, 1, 0)]
    [InlineData(false, false, false, 1, 0, 1)]
    public async Task CardReadbackRechecksViewportAfterEachWait(bool scrollDuringVerification, bool scrollDuringRead,
        bool desktopChanged, int expectedReads, int expectedInvalidations, int expectedShows)
    {
        var id = Guid.NewGuid();
        var snap = new DesktopSnapshot([id], id, "original");
        var membership = new TaskCompletionSource<HashSet<WindowActivationTarget>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        int viewport = 0, reads = 0, invalidations = 0, shows = 0;
        var run = DesktopCardReadback.ConfirmAsync(membership.Task, _ => Volatile.Read(ref viewport) == 0,
            () => { reads++; reading.SetResult(); return observation.Task; }, snap, () => invalidations++, _ => shows++);
        if (scrollDuringVerification) Interlocked.Increment(ref viewport);
        membership.SetResult([new(1, 2, 3)]);
        if (!scrollDuringVerification)
        {
            await reading.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (scrollDuringRead) Interlocked.Increment(ref viewport);
        }
        observation.SetResult(new(desktopChanged ? snap with { Epoch = "changed" } : snap, null));
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal((expectedReads, expectedInvalidations, expectedShows), (reads, invalidations, shows));
    }

    [Fact]
    public void DesktopCardProjectionPreservesAspectAndRefusesUnclippedOrTinySources()
    {
        var source = new PhysicalWindowRect { Left = 960, Top = 0, Right = 1920, Bottom = 540 };
        Assert.Equal(new PhysicalWindowRect { Left = 72, Top = 0, Right = 144, Bottom = 40 },
            DesktopCardGeometry.Project(source, 1920, 1080, 144, 81));
        source.Right++;
        Assert.Null(DesktopCardGeometry.Project(source, 1920, 1080, 144, 81));
        Assert.Null(DesktopCardGeometry.Project(new() { Right = 1, Bottom = 1 }, 1920, 1080, 144, 81));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreatingADesktopSendsOneChordAndRequiresExactlyOneNewId(bool concurrentCreation)
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        Guid added = Guid.NewGuid();
        int calls = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (count, keys, _) =>
        {
            calls++;
            Assert.Equal(6u, count);
            Assert.Equal(0x44, keys[2].data.keyboard.virtualKey);
            Assert.Equal(Win32Interop.KEYEVENTF_KEYUP, keys[3].data.keyboard.flags);
            Guid[] order = concurrentCreation ? [.. before.Ordered, added, Guid.NewGuid()] : [.. before.Ordered, added];
            metadata.Read = Task.FromResult(new DesktopRead(new(order, added, "after"), null));
            return count;
        });
        provider.SetEnabled(true);
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        Assert.Equal(concurrentCreation ? DesktopChange.Unconfirmed : DesktopChange.Confirmed,
            await state.CreateAsync(state.Snapshot!, owned));
        Assert.Equal(1, calls);
        if (concurrentCreation) Assert.Null(state.Snapshot);
        else Assert.Equal(added, state.Snapshot!.Active);
    }

    [Fact]
    public void CreationReadbackRejectsReorderedOrReplacedExistingDesktops()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), added = Guid.NewGuid();
        var before = new DesktopSnapshot([a, b], a, "before");
        Assert.True(before.ConfirmsCreation(new([a, b, added], added, "after")));
        Assert.False(before.ConfirmsCreation(new([b, a, added], added, "after")));
        Assert.False(before.ConfirmsCreation(new([a, Guid.NewGuid(), added], added, "after")));
        Assert.False(before.ConfirmsCreation(new([a, b, added], b, "after")));
    }

    [Fact]
    public async Task ConfirmedSwitchCanFollowAnEmptyDesktopAfterATransientMissingRead()
    {
        var provider = new TestProvider();
        var desktops = new OverviewDesktopState(provider);
        await desktops.OpenAsync();
        var source = desktops.Snapshot!;
        var change = desktops.ChangeAsync(provider.Target, null, source, 1);
        var destination = source with { Active = provider.Target, Epoch = "desktop 2" };
        provider.Read = Task.FromResult(new DesktopRead(destination, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await change);
        int placements = 0, reads = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var followed = await DesktopSurfacePlacement.FollowAsync(destination.Active, (id, _) =>
        {
            placements++;
            Assert.Equal(destination.Active, id);
            return Task.FromResult(true);
        }, () => ++reads switch {
            1 => Task.FromResult(new DesktopRead(null, "transition")),
            2 => Task.FromResult(new DesktopRead(source, null)),
            _ => desktops.ObserveAsync()
        },
            () => true, deadline.Token);
        Assert.True(destination.Matches(Assert.IsType<DesktopSnapshot>(followed)));
        Assert.Equal((1, 3, 1), (placements, reads, provider.Actions));
        var resumed = new OverviewDesktopState(provider);
        Assert.True(resumed.UpdateObservation(followed!));
        Assert.True(resumed.CanSwitchTo(resumed.Snapshot!, source.Active));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task HandoffNeverReopensOnUnverifiedPlacementOrAnObsoleteTicket(bool cancel, bool superseded)
    {
        Guid target = Guid.NewGuid(), other = Guid.NewGuid();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int placements = 0;
        bool current = true;
        var read = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var follow = DesktopSurfacePlacement.FollowAsync(target, (_, _) =>
        {
            placements++;
            return Task.FromResult(cancel || superseded);
        }, () => read.Task, () => current, deadline.Token);
        if (cancel) deadline.Cancel();
        if (superseded) current = false;
        read.SetResult(new(new([target, other], superseded ? other : target, "late"), null));
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follow);
        else Assert.Null(await follow);
        Assert.Equal(1, placements);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandoffCanRetargetOwnedSurfacesOnlyOnce(bool stable)
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        List<Guid> placed = [];
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await DesktopSurfacePlacement.FollowAsync(a, (id, _) =>
        {
            placed.Add(id);
            return Task.FromResult(true);
        }, () => Task.FromResult(new DesktopRead(new([a, b], placed.Count == 1 || stable ? b : a, "observed"), null)),
            () => true, deadline.Token);
        Assert.Equal(new[] { a, b }, placed);
        Assert.Equal(stable ? b : (Guid?)null, result?.Active);
    }

    [Fact]
    public async Task ObsoleteHandoffCannotPlaceOrReadEvenOnAnEmptyDesktop()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Assert.Null(await DesktopSurfacePlacement.FollowAsync(Guid.NewGuid(),
            (_, _) => throw new InvalidOperationException("Unexpected placement"),
            () => throw new InvalidOperationException("Unexpected observation"), () => false, deadline.Token));
    }

    [Fact]
    public void EmptyAndShelfOnlyDisplaysDoNotDependOnAChangingGlobalStack()
    {
        int captures = 0;
        List<IntPtr> Capture() { captures++; return [9]; }
        List<WindowInfo> empty = [], shelf = [new() { WasMinimized = true }];
        Assert.Empty(WindowStacking.ForOverview([empty, empty], Capture));
        Assert.Empty(WindowStacking.ForOverview([empty, shelf], Capture));
        Assert.Equal(0, captures);
        Assert.Equal(new IntPtr(9), Assert.Single(WindowStacking.ForOverview([shelf, [new()]], Capture)));
        Assert.Equal(1, captures);
    }

    [Fact]
    public async Task CancelledPlacementWaitDoesNotPermitReuseUntilNativeWorkDrains()
    {
        var placement = new DesktopSurfacePlacement();
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = placement.PlaceAsync(() =>
        {
            entered.SetResult();
            return release.Wait(TimeSpan.FromSeconds(5));
        }, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
            Assert.True(placement.IsInFlight);
            Assert.False(await placement.PlaceAsync(() => throw new InvalidOperationException("Unexpected second dispatch."),
                CancellationToken.None));
        }
        finally
        {
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => !placement.IsInFlight, TimeSpan.FromSeconds(5)));
        }
        Assert.True(await placement.PlaceAsync(() => true, CancellationToken.None));
    }

    [Fact]
    public async Task ObservationOnlyReplacesChangedMetadataAndCannotOverridePendingSwitch()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var original = state.Snapshot!;
        Assert.False(state.UpdateObservation((await state.ObserveAsync()).Snapshot!));
        Assert.Same(original, state.Snapshot);

        var change = state.ChangeAsync(provider.Target, null, original);
        var external = original with { Active = provider.Target };
        Assert.True(state.Pending);
        Assert.Equal(provider.Target, state.PendingRailAction);
        Assert.False(state.UpdateObservation(external));
        Assert.Same(original, state.Snapshot);
        state.Close();
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Null(await change);
        Assert.Null(state.PendingRailAction);
        Assert.True(state.UpdateObservation(external));
        Assert.Equal(provider.Target, state.Snapshot!.Active);
    }

    [Fact]
    public async Task RejectionKeepsTheRetryTargetAndAccessibleFeedbackUntilAnotherActionOrChangedReadback()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var baseline = state.Snapshot!;
        var first = state.ChangeAsync(provider.Target, null, baseline);
        provider.Completion.SetResult(DesktopChange.Rejected);
        Assert.Equal(DesktopChange.Rejected, await first);
        Assert.Same(baseline, state.Snapshot);
        string notice = Assert.IsType<string>(state.ActionNotice);
        Assert.False(state.UpdateObservation(baseline with { Ordered = [.. baseline.Ordered] }));
        Assert.Equal(notice, state.ActionNotice);
        provider.Completion = new();
        var retry = state.ChangeAsync(provider.Target, null, baseline);
        Assert.True(state.Pending);
        Assert.Null(state.ActionNotice);
        provider.Completion.SetResult(DesktopChange.Rejected);
        await retry;
        Assert.True(state.UpdateObservation(baseline with { Active = provider.Target, Epoch = "changed" }));
        Assert.Null(state.ActionNotice);
        Assert.Equal(2, provider.Actions);
    }

    [Fact]
    public async Task MissingPollBlocksOldActionsAndResumesOnlyTheMatchingSnapshotCache()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var original = state.Snapshot!;
        Assert.True(state.SuspendObservation());
        Assert.Null(state.Snapshot);
        Assert.Null(await state.ChangeAsync(provider.Target, null, original));
        Assert.Equal(0, provider.Actions);
        Assert.True(state.UpdateObservation(original with { Ordered = [.. original.Ordered] }, out bool resumed));
        Assert.True(resumed);
        Assert.Same(original, state.Snapshot);
        Assert.True(state.SuspendObservation());
        var changed = original with { Active = provider.Target };
        Assert.True(state.UpdateObservation(changed, out resumed));
        Assert.False(resumed);
        Assert.Same(changed, state.Snapshot);
    }

    [Fact]
    public async Task LeftCreationFromMiddleRequiresOneNewActiveFirstIdAndExcludesOtherRequests()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create | DesktopCapabilities.Prepend };
        var state = new OverviewDesktopState(provider);
        var ordered = new[] { Guid.NewGuid(), provider.Source, provider.Target };
        provider.Read = Task.FromResult(new DesktopRead(new(ordered, provider.Source, "before"), null));
        await state.OpenAsync();
        var source = state.Snapshot!;
        var request = state.CreateAsync(source, 1, prepend: true);
        Assert.True(state.PendingPrepend);
        Assert.Null(await state.CreateAsync(source, 1));
        Assert.Null(await state.CreateAsync(source, 1, prepend: true));
        var added = Guid.NewGuid();
        var final = new DesktopSnapshot([added, .. ordered], added, "after");
        Assert.False(source.ConfirmsCreation(final with { Ordered = [added, .. ordered.Reverse()] }, true));
        Assert.False(source.ConfirmsCreation(final with { Active = provider.Source }, true));
        Assert.False(source.ConfirmsCreation(final with { Ordered = [added, added, .. ordered] }, true));
        provider.Read = Task.FromResult(new DesktopRead(final, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await request);
        Assert.True(final.Matches(state.ConfirmedArrival!));
        Assert.Equal(1, provider.Prepends);
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public async Task MembershipLeftCreationCannotSurviveClosingDuringOriginVerification()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create | DesktopCapabilities.Prepend };
        var state = new OverviewDesktopState(provider);
        Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!, Task.FromResult(new DesktopSurfaceLocation(null, true)),
            () => true, _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Prepend));
        var displayed = state.DisplaySnapshot!;
        Assert.Null(await state.CreateAsync(displayed, 1, prepend: true));
        var origin = new TaskCompletionSource<bool>();
        var action = state.CreateAsync(displayed, 1, () => origin.Task, prepend: true);
        Assert.True(state.PendingPrepend);
        state.Close();
        origin.SetResult(true);
        Assert.Null(await action);
        Assert.False(state.PendingPrepend);
        Assert.Equal(0, provider.Prepends);
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public async Task WrongEndDoesNotConfirmOrRearmLeftCreation()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create | DesktopCapabilities.Prepend };
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var source = state.Snapshot!;
        var request = state.CreateAsync(source, 1, prepend: true);
        var added = Guid.NewGuid();
        var wrong = new DesktopSnapshot([.. source.Ordered, added], added, "after");
        provider.Read = Task.FromResult(new DesktopRead(wrong, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await request);
        Assert.False(state.UpdateObservation(wrong));
        Assert.Null(state.ConfirmedArrival);
        Assert.Null(await state.CreateAsync(source, 1, prepend: true));
        Assert.Equal(1, provider.Prepends);
    }

    [Fact]
    public async Task UnconfirmedCreationDoesNotReenablePlusOnAnIdenticalPoll()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create };
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var baseline = state.Snapshot!;
        Assert.Null(await state.CreateAsync(baseline, 1, prepend: true));
        var create = state.CreateAsync(baseline, 1);
        provider.Completion.SetResult(DesktopChange.Unconfirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await create);
        Assert.False(state.UpdateObservation(baseline));
        Assert.Null(state.Snapshot);
        Assert.Contains("check the list", state.Unavailable);
        Assert.Null(await state.CreateAsync(baseline, 1));
        Guid added = Guid.NewGuid();
        Assert.True(state.UpdateObservation(baseline with { Ordered = [.. baseline.Ordered, added], Active = added }));
        Assert.Null(state.Unavailable);
        Assert.Equal(1, provider.Actions);
    }

    [Fact]
    public async Task ReadOnlyProviderShowsAListButDoesNotDispatchActions()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List };
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        Assert.Equal(provider.Source, state.Snapshot!.Active);
        Assert.Null(await state.ChangeAsync(provider.Target, null, state.Snapshot));
        Assert.Null(await state.ChangeAsync(provider.Target, new WindowActivationTarget(new IntPtr(7), 8, 9)));
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public void ExplorerMetadataPreservesOrderAndUsesTheReportedActiveDesktop()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        byte[] ids = [.. first.ToByteArray(), .. second.ToByteArray()];
        var read = ExplorerDesktopMetadata.ReadStable(() => ids, second.ToByteArray);
        Assert.Equal(new[] { first, second }, read.Snapshot!.Ordered);
        Assert.Equal(second, read.Snapshot.Active);
    }

    [Theory]
    [InlineData("missing-active")]
    [InlineData("unknown-active")]
    [InlineData("moving-active")]
    [InlineData("moving-list")]
    [InlineData("duplicate")]
    [InlineData("empty-id")]
    [InlineData("truncated")]
    [InlineData("oversized")]
    public void ExplorerMetadataRejectsInconsistentSnapshots(string scenario)
    {
        var first = Guid.NewGuid().ToByteArray();
        var second = Guid.NewGuid().ToByteArray();
        byte[]? active = scenario switch { "missing-active" => null, "unknown-active" => Guid.NewGuid().ToByteArray(), _ => first };
        byte[] ids = scenario switch
        {
            "duplicate" => [.. first, .. first],
            "empty-id" => [.. first, .. Guid.Empty.ToByteArray()],
            "truncated" => [.. first, 0],
            "oversized" => new byte[129 * 16],
            _ => [.. first, .. second]
        };
        int listReads = 0, activeReads = 0;
        var result = ExplorerDesktopMetadata.ReadStable(
            () => ++listReads == 2 && scenario == "moving-list" ? [.. second, .. first] : ids,
            () => ++activeReads == 2 && scenario == "moving-active" ? second : active);
        Assert.Null(result.Snapshot);
        Assert.Equal(ExplorerDesktopMetadata.Unavailable, result.Unavailable);
    }

    [Fact]
    public async Task EarlierOpeningReadCannotRearmCreationAfterANewerUnconfirmedRequest()
    {
        var earlier = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new TestProvider { Read = earlier.Task, Capabilities = DesktopCapabilities.List | DesktopCapabilities.Create };
        var state = new OverviewDesktopState(provider);
        var opening = state.OpenAsync();
        provider.Read = null;
        var observed = (await state.ObserveAsync()).Snapshot!;
        Assert.True(state.UpdateObservation(observed));
        var creation = state.CreateAsync(state.Snapshot!, 1);
        provider.Completion.SetResult(DesktopChange.Unconfirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await creation);

        earlier.SetResult(new(observed, null));
        await opening;
        Assert.Null(state.Snapshot);
        Assert.Contains("did not confirm creation", state.Unavailable);
        Assert.False(state.UpdateObservation(observed));
        Assert.Null(await state.CreateAsync(observed, 1));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpeningReadCannotUndoALaterDesktopPoll(bool available)
    {
        var earlier = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new TestProvider { Read = earlier.Task };
        var state = new OverviewDesktopState(provider);
        var opening = state.OpenAsync();
        provider.Read = available ? null : Task.FromResult(new DesktopRead(null, "Unavailable"));
        var poll = await state.ObserveAsync();
        if (poll.Snapshot is { } current) Assert.True(state.UpdateObservation(current));
        else Assert.False(state.SuspendObservation());

        earlier.SetResult(new(new DesktopSnapshot([provider.Target], provider.Target, "earlier"), null));
        await opening;
        Assert.Same(poll.Snapshot, state.Snapshot);
    }

    [Fact]
    public async Task LateReadCannotRepopulateAClosedOverview()
    {
        var read = new TaskCompletionSource<DesktopRead>();
        var provider = new TestProvider { Read = read.Task };
        var state = new OverviewDesktopState(provider);
        var opening = state.OpenAsync();
        state.Close();
        read.SetResult(new(new DesktopSnapshot([provider.Source], provider.Source, "late"), null));
        await opening;
        Assert.Null(state.Snapshot);
        Assert.Null(state.Unavailable);
    }

    [Fact]
    public async Task ShortcutReadinessAndDesktopReadCompletionAreIndependent()
    {
        var slowRead = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new TestProvider { Read = slowRead.Task };
        var state = new OverviewDesktopState(provider);
        var interaction = new ScatterInteraction();
        var input = new OverviewShortcutInput(interaction, () => default, () => default);
        var bindings = new OverviewHotkeys((_, _) => throw new InvalidOperationException("Unexpected native registration."),
            _ => true, () => true);
        Assert.True(bindings.TryInitialize("Win+Tab", out var error), error);
        bool overviewReady = false;
        OverviewShortcutEvent Key(int key, bool down = true) => input.Process(key, down, false, bindings,
            canUseSystemTab: (_, _) => overviewReady, maskWinTab: () => true);

        Key(ModifierKeyCodes.VK_LWIN);
        Assert.False(Key(OverviewHotkey.Tab).Suppress);
        Assert.False(Key(OverviewHotkey.Tab, false).Suppress);
        overviewReady = true;
        var opening = Key(OverviewHotkey.Tab);
        Assert.True(opening is { Activate: true, Suppress: true, WinTab: true });
        interaction.BeginSession(opening.Foreground);
        var firstOpening = state.OpenAsync();
        Assert.True(interaction.IsOpen);
        Assert.False(firstOpening.IsCompleted);

        state.Close();
        Assert.True(interaction.TryBeginClose(null, out _));
        interaction.BeginSession(default);
        provider.Read = null;
        await state.OpenAsync();
        var currentSnapshot = state.Snapshot;
        slowRead.SetResult(new(new DesktopSnapshot([provider.Target], provider.Target, "old"), null));
        await firstOpening;
        Assert.Same(currentSnapshot, state.Snapshot);
        Assert.Equal(provider.Source, state.Snapshot!.Active);
    }

    [Fact]
    public async Task MoveRequiresAnExplicitGestureAndConfirmedNonAdjacentArrival()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var window = new WindowActivationTarget(new IntPtr(7), 8, 9);
        var ticket = state.Snapshot! with { Ordered = [provider.Source, Guid.NewGuid(), provider.Target] };
        Assert.True(state.UpdateObservation(ticket));
        provider.Read = Task.FromResult(new DesktopRead(ticket, null));
        Assert.Null(await state.ChangeAsync(provider.Target, window, ticket, 7));
        Assert.Null(await state.ChangeAsync(provider.Target, window, ticket with { }, 7, () => Task.FromResult(true)));
        var move = state.ChangeAsync(provider.Target, window, ticket, 7, () => Task.FromResult(true));
        Assert.Equal(window, provider.Window);
        Assert.True(state.Pending);
        Assert.Null(state.PendingRailAction);
        Assert.Null(await state.ChangeAsync(provider.Target, null, state.Snapshot));
        provider.Read = Task.FromResult(new DesktopRead(ticket with { Active = provider.Target, Epoch = "destination" }, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await move);
        Assert.Equal(provider.Target, state.ConfirmedArrival!.Active);
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveCannotFollowOrReplayAnUnconfirmedArrival(bool withoutId)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!,
            Task.FromResult(withoutId ? new DesktopSurfaceLocation(null, true) : new(provider.Source)),
            () => true, _ => Task.CompletedTask, () => Task.CompletedTask));
        var displayed = state.DisplaySnapshot!;
        var change = state.ChangeAsync(provider.Target, new(1, 2, 3), displayed, 7, () => Task.FromResult(true));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await change);
        Assert.Null(state.ConfirmedArrival);
        Assert.Null(state.DisplaySnapshot);
        Assert.False(state.CanAcceptObservation(displayed with { Active = provider.Target }));
        Assert.Null(await state.ChangeAsync(provider.Target, new(1, 2, 3), displayed, 7, () => Task.FromResult(true)));
        Assert.Equal(1, provider.Actions);
    }

    [Fact]
    public async Task ClosingDuringAMoveCancelsTheNativeTicketAndCannotReopenOverview()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var move = state.ChangeAsync(provider.Target, new(1, 2, 3), state.DisplaySnapshot, 7, () => Task.FromResult(true));
        state.Close();
        Assert.True(provider.MoveToken.IsCancellationRequested);
        Assert.Null(state.PrepareOpening());
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Null(await move);
        Assert.Null(state.ConfirmedArrival);
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedOverviewDiscardsLateConfirmationAndPreventsDuplicateDispatch(bool create)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Switch | DesktopCapabilities.Create };
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var change = create ? state.CreateAsync(state.Snapshot!, 1) : state.ChangeAsync(provider.Target, null, state.Snapshot);
        state.Close();
        Assert.Null(state.PrepareOpening());
        Assert.Null(await state.ChangeAsync(provider.Target, null, state.Snapshot));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Null(await change);
        Assert.Null(state.Snapshot);
        await state.OpenAsync();
        Assert.Equal(provider.Source, state.Snapshot!.Active);
        Assert.False(state.Pending);
        Assert.Null(state.ActionNotice);
        Assert.Equal(1, provider.Actions);
    }

    [Fact]
    public async Task SelectingTheCurrentDesktopOrAnOldCardDoesNotDispatch()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var old = state.Snapshot;
        Assert.Null(await state.ChangeAsync(provider.Source, null, old));
        await state.OpenAsync();
        Assert.Null(await state.ChangeAsync(provider.Target, null, old));
        Assert.Equal(0, provider.Actions);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("reordered")]
    [InlineData("externally switched")]
    [InlineData("epoch changed")]
    public async Task ChangedWindowsStateRefreshesTheStripWithoutDispatching(string change)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var displayed = state.Snapshot!;
        var updated = change switch
        {
            "removed" => displayed with { Ordered = [provider.Source] },
            "reordered" => displayed with { Ordered = [provider.Target, provider.Source] },
            "externally switched" => displayed with { Active = provider.Target },
            _ => displayed with { Epoch = "new-shell" }
        };
        provider.Read = Task.FromResult(new DesktopRead(updated, null));
        Assert.Equal(DesktopChange.StaleSelection, await state.ChangeAsync(provider.Target, null, displayed));
        Assert.NotNull(state.ActionNotice);
        Assert.Equal(0, provider.Actions);
        Assert.Equal(updated.Ordered, state.Snapshot!.Ordered);
        Assert.Equal(updated.Active, state.Snapshot.Active);
        Assert.Equal(updated.Epoch, state.Snapshot.Epoch);
    }

    [Fact]
    public async Task ConfirmedSwitchWaitsForReadbackAndIgnoresDoubleClicks()
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var displayed = state.Snapshot!;
        var switchTask = state.ChangeAsync(provider.Target, null, displayed);
        var readback = new TaskCompletionSource<DesktopRead>();
        provider.Read = readback.Task;
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.True(state.Pending);
        Assert.False(switchTask.IsCompleted);
        Assert.Same(displayed, state.Snapshot);
        Assert.Null(await state.ChangeAsync(provider.Target, null, displayed));
        Assert.Equal(1, provider.Actions);
        Assert.Equal(provider.Target, provider.SwitchTarget);

        readback.SetResult(new(displayed with { Active = provider.Target, Epoch = "new-active" }, null));
        Assert.Equal(DesktopChange.Confirmed, await switchTask);
        Assert.Equal(provider.Target, state.Snapshot!.Active);
        Assert.Equal("new-active", state.Snapshot.Epoch);
        Assert.Null(await state.ChangeAsync(provider.Target, null, state.Snapshot));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong active")]
    [InlineData("read fault")]
    [InlineData("uncertain dispatch")]
    public async Task UncertainSwitchClearsTheSnapshotAndIsNeverReplayed(string result)
    {
        var provider = new TestProvider();
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var displayed = state.Snapshot!;
        var switchTask = state.ChangeAsync(provider.Target, null, displayed);
        provider.Read = result switch
        {
            "missing" => Task.FromResult(new DesktopRead(null, "Unavailable")),
            "read fault" => Task.FromException<DesktopRead>(new TimeoutException("Readback timed out")),
            "uncertain dispatch" => Task.FromResult(new DesktopRead(displayed with { Active = provider.Target }, null)),
            _ => Task.FromResult(new DesktopRead(displayed, null))
        };
        provider.Completion.SetResult(result == "uncertain dispatch" ? DesktopChange.Unconfirmed : DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await switchTask);
        Assert.Null(state.Snapshot);
        Assert.Contains("did not confirm", state.Unavailable);
        Assert.Null(await state.ChangeAsync(provider.Target, null, displayed));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AcceptedExitRevokesDesktopPreflightBeforeReturnSettles(bool create, bool selectWindow)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Switch | DesktopCapabilities.Create };
        var overview = new OverviewSession();
        overview.Interaction.BeginSession(default);
        var state = new OverviewDesktopState(provider);
        overview.Interaction.SessionEnded += state.Close;
        await state.OpenAsync();
        var displayed = state.Snapshot!;
        var pendingRead = new TaskCompletionSource<DesktopRead>();
        provider.Read = pendingRead.Task;
        var change = create ? state.CreateAsync(displayed, 1) : state.ChangeAsync(provider.Target, null, displayed);
        Assert.True(overview.TryBeginClose(selectWindow ? new WindowActivationTarget(13, 2, 1) : null, false, out _));
        Assert.True(overview.Transitioning);
        Assert.True(state.Pending);
        pendingRead.SetResult(new(displayed, null));
        Assert.Null(await change);
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public void AdjacentShortcutPlanRefusesStaleMissingOrNonAdjacentDestinations()
    {
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var displayed = new DesktopSnapshot(ids, ids[1], "shell");
        Assert.Equal(DesktopHopDirection.Left, AdjacentDesktopHop.Plan(displayed, displayed, ids[0]));
        Assert.Equal(DesktopHopDirection.Right, AdjacentDesktopHop.Plan(displayed, displayed, ids[2]));
        Assert.Null(AdjacentDesktopHop.Plan(displayed, displayed, ids[1]));
        Assert.Null(AdjacentDesktopHop.Plan(displayed, displayed, ids[3]));
        Assert.Null(AdjacentDesktopHop.Plan(displayed, displayed, Guid.NewGuid()));
        Assert.Null(AdjacentDesktopHop.Plan(displayed, displayed with { Ordered = [ids[1], ids[0], ids[2], ids[3]] }, ids[0]));
        Assert.Null(AdjacentDesktopHop.Plan(displayed, displayed with { Active = ids[0] }, ids[2]));
    }

    [Fact]
    public void AdjacentShortcutReadbackRequiresTheTargetAndUnchangedOrder()
    {
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var before = new DesktopSnapshot(ids, ids[0], "before");
        var after = before with { Active = ids[1], Epoch = "after" };
        Assert.Equal(DesktopChange.Confirmed, AdjacentDesktopHop.Confirm(before, ids[1], after));
        Assert.Equal(DesktopChange.Unconfirmed, AdjacentDesktopHop.Confirm(before, ids[1], null));
        Assert.Equal(DesktopChange.Unconfirmed, AdjacentDesktopHop.Confirm(before, ids[1], before));
        Assert.Equal(DesktopChange.Unconfirmed, AdjacentDesktopHop.Confirm(before, ids[2], after with { Active = ids[2] }));
        Assert.Equal(DesktopChange.Unconfirmed, AdjacentDesktopHop.Confirm(before, ids[1], after with { Ordered = [ids[1], ids[0], ids[2]] }));
        Assert.Equal(DesktopChange.Unconfirmed, AdjacentDesktopHop.Confirm(before, ids[1], before with { Ordered = [ids[0], ids[2]] }));
    }

    [Theory]
    [InlineData(false, 0x27)]
    [InlineData(true, 0x25)]
    public async Task ExperimentalProviderSendsOneAdjacentChordAndConfirmsByReadback(bool reverse, int arrow)
    {
        var metadata = new TestProvider();
        Guid[] ids = [metadata.Source, metadata.Target];
        var before = new DesktopSnapshot(ids, ids[reverse ? 1 : 0], "before");
        Guid target = ids[reverse ? 0 : 1];
        metadata.Read = Task.FromResult(new DesktopRead(before, null));
        IntPtr owned = new(7);
        int calls = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (count, chord, _) =>
        {
            calls++;
            Assert.Equal(6u, count);
            Assert.Equal(arrow, chord[2].data.keyboard.virtualKey);
            metadata.Read = Task.FromResult(new DesktopRead(before with { Active = target, Epoch = "after" }, null));
            return count;
        });
        provider.SetEnabled(true);
        Assert.Equal(DesktopChange.Confirmed, await provider.SwitchAsync(before, target, default, owned));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0u, 0)]
    [InlineData(1u, 1)]
    [InlineData(2u, 2)]
    [InlineData(3u, 3)]
    [InlineData(4u, 2)]
    [InlineData(5u, 1)]
    public async Task ExperimentalProviderDoesNotRepeatPartialInput(uint accepted, int expectedReleases)
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        var calls = new List<Win32Interop.INPUT[]>();
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (count, keys, _) =>
        {
            calls.Add(keys);
            return calls.Count == 1 ? accepted : count;
        });
        provider.SetEnabled(true);
        Assert.Equal(accepted == 0 ? DesktopChange.Rejected : DesktopChange.Unconfirmed,
            await provider.SwitchAsync(before, metadata.Target, default, owned));
        Assert.Equal(expectedReleases == 0 ? 1 : 2, calls.Count);
        if (expectedReleases > 0)
        {
            var releases = calls[1];
            Assert.Equal(expectedReleases, releases.Length);
            Assert.Equal(calls[0].Take(expectedReleases).Reverse().Select(key => key.data.keyboard.virtualKey),
                releases.Select(key => key.data.keyboard.virtualKey));
            Assert.All(releases, key => Assert.NotEqual(0u, key.data.keyboard.flags & Win32Interop.KEYEVENTF_KEYUP));
        }
    }

    [Theory]
    [InlineData("held key")]
    [InlineData("focus changed")]
    [InlineData("desktop changed")]
    public async Task ExperimentalProviderRefusesStaleContextBeforeInput(string scenario)
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        int focusReads = 0;
        if (scenario == "desktop changed")
            metadata.Read = Task.FromResult(new DesktopRead(before with { Active = metadata.Target }, null));
        var provider = new ShortcutDesktopSwitch(metadata,
            () => ++focusReads == 2 && scenario == "focus changed" ? new IntPtr(8) : owned,
            key => key == Win32Interop.VK_LCONTROL && scenario == "held key" ? short.MinValue : (short)0,
            (_, _, _) => throw new InvalidOperationException("Unexpected input dispatch."));
        provider.SetEnabled(true);
        Assert.Equal(scenario == "desktop changed" ? DesktopChange.StaleSelection : DesktopChange.Rejected,
            await provider.SwitchAsync(before, metadata.Target, default, owned));
    }

    [Fact]
    public async Task ExperimentalProviderDoesNotConfirmAfterConcurrentReorder()
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        int calls = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (count, _, _) =>
        {
            calls++;
            metadata.Read = Task.FromResult(new DesktopRead(before with
            {
                Active = metadata.Target, Ordered = [metadata.Target, metadata.Source]
            }, null));
            return count;
        });
        provider.SetEnabled(true);
        Assert.Equal(DesktopChange.Unconfirmed, await provider.SwitchAsync(before, metadata.Target, default, owned));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BusyReaderCannotHideTheCurrentRailOrSupplyACommandPreflight()
    {
        var metadata = new TestProvider();
        var clock = new ReaderClock();
        int sends = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => 1, _ => 0, (count, _, _) => { sends++; return count; }, clock);
        provider.SetEnabled(true);
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var displayed = state.Snapshot!;
        int version = state.ObservationVersion;
        var native = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        metadata.Read = native.Task;
        var verification = state.ObserveAsync();
        var poll = await state.ObserveAsync();
        Assert.True(poll.Deferred);
        Assert.False(state.SuspendObservation(poll));
        Assert.Equal(version, state.ObservationVersion);
        Assert.Equal(DesktopChange.Rejected, await state.CreateAsync(displayed, 1));
        Assert.Same(displayed, state.Snapshot);
        Assert.Equal(0, sends);
        Assert.Equal(2, metadata.ReadCalls); // Initial list and held verification, no extra native read.
        native.SetResult(new(displayed, null));
        Assert.True(displayed.Matches((await verification).Snapshot!));

        native = new(TaskCreationOptions.RunContinuationsAsynchronously);
        metadata.Read = native.Task;
        verification = state.ObserveAsync();
        clock.Milliseconds = 251;
        var expired = await state.ObserveAsync();
        Assert.False(expired.Deferred);
        Assert.NotNull(expired.Unavailable);
        Assert.True(state.SuspendObservation(expired));
        native.SetResult(new(displayed, null));
        await verification;
        Assert.Null(state.Snapshot);
    }

    private sealed class ReaderClock : TimeProvider
    {
        internal long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        // The native read is held until the fixture releases it, regardless of runner scheduling.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new Timer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public async Task ReopenBurstsCannotMultiplyOrReuseThePreviousNativeRead()
    {
        var outstanding = new TaskCompletionSource<DesktopRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadata = new TestProvider { Read = outstanding.Task };
        var provider = new ShortcutDesktopSwitch(metadata, () => 1, _ => 0, null);
        var first = provider.ReadAsync();
        try
        {
            for (int i = 0; i < 8; i++)
                Assert.Null((await provider.ReadAsync()).Snapshot);
            Assert.Equal(1, metadata.ReadCalls);
        }
        finally { outstanding.TrySetResult(new(null, "Old read")); }
        await first;
        metadata.Read = null;
        Assert.Equal(metadata.Source, (await provider.ReadAsync()).Snapshot!.Active);
        Assert.Equal(2, metadata.ReadCalls);
    }

    [Fact]
    public async Task FailedKeyCleanupDisablesFurtherExperimentalSwitches()
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        int calls = 0;
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (_, _, _) =>
            ++calls == 1 ? 2u : 0u);
        provider.SetEnabled(true);
        Assert.Equal(DesktopChange.Unconfirmed, await provider.SwitchAsync(before, metadata.Target, default, owned));
        Assert.False(provider.CanSwitchTo(before, metadata.Target));
        Assert.Equal(DesktopChange.Rejected, await provider.SwitchAsync(before, metadata.Target, default, owned));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task DisablingDuringPreflightPreventsDispatchAndKeepsDesktopMetadata()
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        int sends = 0;
        var providerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releasePreflight = new ManualResetEventSlim();
        var provider = new ShortcutDesktopSwitch(metadata, () => owned, _ =>
        {
            if (providerReady.TrySetResult() && !releasePreflight.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Test did not release preflight.");
            return 0;
        }, (_, _, _) => { sends++; return 0; });
        Assert.False(provider.CanSwitchTo(before, metadata.Target));
        provider.SetEnabled(true);
        var operation = provider.SwitchAsync(before, metadata.Target, default, owned);
        try
        {
            await providerReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            provider.SetEnabled(false);
        }
        finally { releasePreflight.Set(); }
        Assert.Equal(DesktopChange.Rejected, await operation);
        Assert.Equal(0, sends);
        Assert.Equal(DesktopCapabilities.List, provider.Capabilities);
        Assert.Equal(before.Active, (await provider.ReadAsync()).Snapshot!.Active);
    }

    [Fact]
    public async Task DisablingDoesNotCommitWhileTheNativeBatchOwnsDispatch()
    {
        var metadata = new TestProvider();
        var before = (await metadata.ReadAsync()).Snapshot!;
        IntPtr owned = new(7);
        ShortcutDesktopSwitch? provider = null;
        provider = new ShortcutDesktopSwitch(metadata, () => owned, _ => 0, (_, _, _) =>
        {
            Assert.Throws<InvalidOperationException>(() => provider!.SetEnabled(false));
            return 0;
        });
        provider.SetEnabled(true);
        Assert.Equal(DesktopChange.Rejected, await provider.SwitchAsync(before, metadata.Target, default, owned));
        provider.SetEnabled(false);
        Assert.False(provider.CanSwitchTo(before, metadata.Target));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(2, 2, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(0, 2, 1)]
    public async Task CloseUsesOneExplicitNeighborAndPreservesTheRest(int active, int remove, int neighbor)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Close | DesktopCapabilities.Create };
        Guid[] ids = [provider.Source, Guid.NewGuid(), provider.Target];
        provider.Read = Task.FromResult(new DesktopRead(new(ids, ids[active], "before"), null));
        var state = new OverviewDesktopState(provider);
        var owner = Task.FromResult(new DesktopSurfaceLocation(null, true));
        Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!, owner, () => true,
            _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        Assert.True(state.RailCapabilities(true).HasFlag(DesktopCapabilities.Close));
        Assert.False(state.RailCapabilities(false).HasFlag(DesktopCapabilities.Close));
        var ticket = state.DisplaySnapshot!;
        Assert.Equal(ids[neighbor], ticket.CloseNeighbor(ids[remove]));
        Task<bool> Origin() => Task.FromResult(true);
        var action = state.CloseDesktopAsync(ticket, ids[remove], 7, Origin, 5000);
        Assert.Equal(DesktopCapabilities.Close, state.PendingAction);
        Assert.Null(await state.CloseDesktopAsync(ticket, ids[neighbor], 8, Origin, 5000));
        Assert.Null(await state.CreateAsync(ticket, 8, Origin));
        var after = new DesktopSnapshot(ids.Where(id => id != ids[remove]).ToArray(),
            ids[active == remove ? neighbor : active], "after");
        provider.Read = Task.FromResult(new DesktopRead(after, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await action);
        Assert.Equal(ids[remove], provider.Closed);
        Assert.Equal(active == remove, state.ConfirmedArrival != null);
        Assert.True(after.Matches((state.ConfirmedArrival ?? state.DisplaySnapshot)!));
        await state.OpenAsync();
        Assert.Null(await state.CloseDesktopAsync(state.DisplaySnapshot!, after.Ordered[0], 7, Origin, 5000));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData("last")]
    [InlineData("missing")]
    [InlineData("disabled")]
    [InlineData("stale ticket")]
    [InlineData("changed order")]
    [InlineData("lost focus")]
    [InlineData("dismissed")]
    public async Task CloseRejectsUnsafeTargetsBeforeProviderDispatch(string reason)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List |
            (reason == "disabled" ? 0 : DesktopCapabilities.Close) };
        if (reason == "last") provider.Read = Task.FromResult(new DesktopRead(new([provider.Source], provider.Source, "one"), null));
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var ticket = state.Snapshot!;
        if (reason == "stale ticket") ticket = ticket with { };
        if (reason == "changed order") provider.Read = Task.FromResult(new DesktopRead(ticket with { Ordered = [provider.Target, provider.Source] }, null));
        var task = state.CloseDesktopAsync(ticket, reason == "missing" ? Guid.NewGuid() : provider.Source, 7, () =>
        {
            if (reason == "dismissed") state.Close();
            return Task.FromResult(reason != "lost focus");
        }, 500);
        Assert.True(task.IsCompleted);
        Assert.NotEqual(DesktopChange.Confirmed, await task);
        Assert.Equal(0, provider.Actions);
    }

    [Fact]
    public async Task WrongCloseReadbackCannotEnableAnotherRemovalOrFollowAnUnrelatedDesktop()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Close };
        var other = Guid.NewGuid();
        provider.Read = Task.FromResult(new DesktopRead(new([provider.Source, provider.Target, other], provider.Target, "before"), null));
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var before = state.Snapshot!;
        var request = state.CloseDesktopAsync(before, provider.Target, 7, () => Task.FromResult(true), 500);
        var after = new DesktopSnapshot([provider.Source, other], provider.Source, "after");
        provider.Read = Task.FromResult(new DesktopRead(after with { Active = other }, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Unconfirmed, await request);
        Assert.Null(state.DisplaySnapshot);
        Assert.Null(state.ConfirmedArrival);
        Assert.False(state.UpdateObservation(before));
        Assert.False(state.UpdateObservation(after with { Ordered = [other, provider.Source] }));
        Assert.False(state.UpdateObservation(after with { Ordered = [provider.Source, provider.Target] }));
        Assert.False(state.UpdateObservation(after with { Active = other }));
        Assert.True(state.UpdateObservation(after));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData(0, 3, true)]
    [InlineData(3, 0, false)]
    [InlineData(1, 2, true)]
    [InlineData(1, 0, false)]
    public async Task ReorderKeepsActiveIdentityAndSerializesBothRails(int from, int to, bool membership)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Reorder |
            DesktopCapabilities.Close | DesktopCapabilities.Create | DesktopCapabilities.Move };
        Guid[] ids = [provider.Source, Guid.NewGuid(), Guid.NewGuid(), provider.Target];
        provider.Read = Task.FromResult(new DesktopRead(new(ids, ids[1], "before"), null));
        var state = new OverviewDesktopState(provider);
        Assert.True(await state.PublishOpeningAsync(state.PrepareOpening()!,
            Task.FromResult(new DesktopSurfaceLocation(membership ? null : ids[1], membership)),
            () => true, _ => Task.CompletedTask, () => throw new InvalidOperationException()));
        var before = state.DisplaySnapshot!;
        Task<bool> Origin() => Task.FromResult(true);
        var request = new DesktopReorder(ids[from], to, () => true);
        var action = state.ReorderAsync(before, request, 7, Origin);
        Assert.Equal(DesktopCapabilities.Reorder, state.PendingAction);
        Assert.Same(before, state.DisplaySnapshot);
        Assert.Same(request, provider.Reorder);
        Assert.Null(await state.ReorderAsync(before, request, 8, Origin));
        Assert.Null(await state.CloseDesktopAsync(before, ids[0], 8, Origin, 0));
        Assert.Null(await state.CreateAsync(before, 8, Origin));
        Assert.Null(await state.ChangeAsync(ids[0], new(1, 2, 3), before, 8, Origin));
        var list = ids.ToList();
        list.RemoveAt(from); list.Insert(to, ids[from]);
        var after = new DesktopSnapshot(list.ToArray(), ids[1], "after");
        provider.Read = Task.FromResult(new DesktopRead(after, null));
        provider.Completion.SetResult(DesktopChange.Confirmed);
        Assert.Equal(DesktopChange.Confirmed, await action);
        Assert.True(after.Matches(state.DisplaySnapshot!));
        Assert.Equal(membership, state.Snapshot == null);
        Assert.Null(state.ConfirmedArrival);
        Assert.False(state.Pending);
        Assert.Null(await state.ReorderAsync(before, request, 7, Origin));
        Assert.Equal(1, provider.Actions);
    }

    [Theory]
    [InlineData("active")]
    [InlineData("other pair")]
    [InlineData("wrong index")]
    [InlineData("lost reply")]
    [InlineData("rejected")]
    public async Task WrongPermutationOrUncertainDispatchNeverConfirmsOrReplays(string failure)
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Reorder };
        Guid a = provider.Source, b = provider.Target, c = Guid.NewGuid(), d = Guid.NewGuid();
        provider.Read = Task.FromResult(new DesktopRead(new([a, b, c, d], b, "before"), null));
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var action = state.ReorderAsync(state.Snapshot!, new(a, 3, () => true), 7, () => Task.FromResult(true));
        Guid[] order = failure switch { "other pair" => [c, b, d, a], "wrong index" => [b, c, a, d], _ => [b, c, d, a] };
        var observed = new DesktopSnapshot(order, failure == "active" ? a : b, "after");
        provider.Read = Task.FromResult(new DesktopRead(observed, null));
        provider.Completion.SetResult(failure switch { "lost reply" => DesktopChange.Unconfirmed,
            "rejected" => DesktopChange.Rejected, _ => DesktopChange.Confirmed });
        Assert.NotEqual(DesktopChange.Confirmed, await action);
        Assert.Null(state.ConfirmedArrival);
        Assert.Null(state.DisplaySnapshot);
        Assert.NotNull(state.Unavailable);
        Assert.True(state.UpdateObservation(observed));
        Assert.Equal(1, provider.Actions);
    }

    [Fact]
    public async Task ReorderRefusesInvalidOrExpiredAuthorityBeforeDispatch()
    {
        var provider = new TestProvider { Capabilities = DesktopCapabilities.List | DesktopCapabilities.Reorder };
        var state = new OverviewDesktopState(provider);
        await state.OpenAsync();
        var ticket = state.Snapshot!;
        var move = new DesktopReorder(ticket.Active, 1, () => true);
        Task<bool> Origin() => Task.FromResult(true);
        foreach (var index in new[] { -1, 0, 2 })
            Assert.Null(await state.ReorderAsync(ticket, move with { Index = index }, 7, Origin));
        Assert.Null(await state.ReorderAsync(ticket, move with { Source = Guid.NewGuid() }, 7, Origin));
        Assert.Null(await state.ReorderAsync(ticket with { }, move, 7, Origin));
        Assert.Null(await state.ReorderAsync(ticket, move, 0, Origin));
        Assert.Equal(DesktopChange.StaleSelection, await state.ReorderAsync(ticket, move, 7, () => Task.FromResult(false)));
        await state.OpenAsync();
        provider.Read = Task.FromResult(new DesktopRead(ticket with { Ordered = [provider.Target, provider.Source] }, null));
        Assert.Equal(DesktopChange.StaleSelection, await state.ReorderAsync(state.Snapshot!, move, 7, Origin));
        await state.OpenAsync();
        provider.Capabilities = DesktopCapabilities.List;
        Assert.Null(await state.ReorderAsync(state.Snapshot!, new(provider.Source, 0, () => true), 7, Origin));
        Assert.Equal(0, provider.Actions);
    }

    private sealed class TestProvider : IOverviewDesktops
    {
        internal readonly Guid Source = Guid.NewGuid();
        internal readonly Guid Target = Guid.NewGuid();
        internal TaskCompletionSource<DesktopChange> Completion = new();
        internal WindowActivationTarget? Window;
        internal Guid? SwitchTarget;
        internal Guid? Closed;
        internal DesktopReorder? Reorder;
        internal int Actions;
        internal int Prepends;
        internal Task<DesktopRead>? Read;
        internal int ReadCalls;
        internal int BusyReads;
        public DesktopCapabilities Capabilities { get; set; } =
            DesktopCapabilities.List | DesktopCapabilities.Move | DesktopCapabilities.Switch;

        public Task<DesktopRead> ReadAsync()
        {
            Interlocked.Increment(ref ReadCalls);
            if (BusyReads > 0) { BusyReads--; return Task.FromResult(DesktopRead.ReaderBusy); }
            return Read ?? Task.FromResult(new DesktopRead(new DesktopSnapshot([Source, Target], Source, "test-epoch"), null));
        }
        public Task<DesktopChange> SwitchAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation,
            IntPtr expectedForeground = default)
        {
            SwitchTarget = target;
            Actions++;
            return Completion.Task;
        }
        internal CancellationToken MoveToken;
        internal TaskCompletionSource MoveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target,
            CancellationToken cancellation, IntPtr expectedForeground)
        {
            MoveToken = cancellation;
            Window = window;
            Actions++;
            MoveStarted.SetResult();
            return Completion.Task;
        }
        public Task<DesktopChange> PrependAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground)
        {
            Prepends++;
            return Completion.Task;
        }
        public Task<DesktopChange> CloseDesktopAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation, IntPtr expectedForeground)
        {
            Closed = target;
            Actions++;
            return Completion.Task;
        }
        public Task<DesktopChange> ReorderAsync(DesktopSnapshot snapshot, DesktopReorder move, CancellationToken cancellation, IntPtr expectedForeground)
        {
            Reorder = move;
            Actions++;
            return Completion.Task;
        }
        public Task<DesktopChange> CreateAsync(DesktopSnapshot snapshot, CancellationToken cancellation,
            IntPtr expectedForeground = default)
        {
            Actions++;
            return Completion.Task;
        }
    }

}

internal static class DesktopOpeningFixture
{
    internal static async Task OpenAsync(this OverviewDesktopState state)
    {
        state.Close();
        if (state.PrepareOpening() is not { } opening) return;
        // The synthetic host belongs to the desktop reported by the fixture.
        state.TryPublishOpening(opening, (await opening.Read).Snapshot?.Active);
    }
}
