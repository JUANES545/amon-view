namespace WindowScatter;

// Dispatcher-owned. A missing result is retryable; a returned null is a terminal skip.
internal sealed class AssignedWallpaperRefresh<T>(Func<long> milliseconds, Func<CancellationTokenSource>? startDeadline = null) where T : class
{
    internal const int MaxCards = 16;
    private const int MaxAttempts = 3;
    private DesktopSnapshot? target;
    private readonly Dictionary<Guid, T?> completed = [];
    private IReadOnlyDictionary<Guid, T>? confirmed;
    private bool displayed, refreshing;
    private CancellationTokenSource? active;
    private Task? draining;
    private Task<Dictionary<Guid, T?>>? lateRead;
    private int readAttempts, confirmationAttempts, pollVersion;
    private long retryAt;

    internal void Invalidate()
    {
        target = null;
        lateRead = null;
        confirmed = null;
        displayed = false;
        completed.Clear();
        readAttempts = confirmationAttempts = 0;
        retryAt = 0;
        active?.Cancel();
    }

    internal void ObservationUnavailable()
    {
        pollVersion++;
        displayed = false;
    }

    internal async Task RefreshAsync(DesktopSnapshot snapshot, DesktopSnapshot polled, Func<bool> current,
        Func<Guid[], CancellationToken, Task<Dictionary<Guid, T?>>> read, Func<Task<DesktopRead>> observe,
        Action<IReadOnlyDictionary<Guid, T>> apply)
    {
        if (refreshing || draining is { IsCompleted: false } || (displayed && ReferenceEquals(target, snapshot)) ||
            !current() || !snapshot.Matches(polled)) return;
        draining = null;
        if (!ReferenceEquals(snapshot, target)) { Invalidate(); target = snapshot; }
        if (confirmed is null && (confirmationAttempts >= MaxAttempts || milliseconds() < retryAt)) return;

        int version = pollVersion, attempt = 0;
        bool StillCurrent() => ReferenceEquals(target, snapshot) && current();
        void Cache(Dictionary<Guid, T?> batch)
        {
            foreach (var (id, value) in batch) completed[id] = value;
        }
        void Publish(IReadOnlyDictionary<Guid, T> images)
        {
            // If applying throws, the next poll must use the remaining confirmation budget.
            confirmed = null;
            apply(images);
            if (version == pollVersion && StillCurrent()) { confirmed = images; displayed = true; }
        }
        if (lateRead is { IsCompletedSuccessfully: true } finished) Cache(finished.Result);
        lateRead = null;
        if (readAttempts >= MaxAttempts && completed.Count == 0) return;
        refreshing = true;
        try
        {
            if (confirmed is { } cached)
            {
                attempt = confirmationAttempts;
                Publish(cached);
                return;
            }
            var ids = snapshot.Ordered.Prepend(snapshot.Active).Distinct().Take(MaxCards).ToArray();
            var pending = ids.Where(id => !completed.ContainsKey(id)).ToArray();
            if (pending.Length != 0 && readAttempts < MaxAttempts)
            {
                attempt = ++readAttempts;
                var token = StartPhase();
                var reader = read(pending, token);
                var batch = await WaitAsync(reader, token);
                if (!StillCurrent()) return;
                if (batch is null) { lateRead = reader; return; }
                Cache(batch);
            }
            if (version != pollVersion || completed.Count == 0 ||
                (completed.Count < ids.Length && readAttempts < MaxAttempts)) return;

            attempt = ++confirmationAttempts;
            var confirmation = StartPhase();
            var latest = await WaitAsync(observe(), confirmation);
            if (confirmation.IsCancellationRequested || version != pollVersion || !StillCurrent() ||
                latest?.Snapshot is not { } observed || !snapshot.Matches(observed)) return;
            Publish(completed.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!));
        }
        finally
        {
            if (attempt != 0 && ReferenceEquals(target, snapshot) && confirmed is null)
                retryAt = milliseconds() + (attempt == 1 ? 1_000 : 4_000);
            var deadline = active;
            active = null;
            refreshing = false;
            if (draining is { } worker && deadline != null) _ = ReleaseWhenDrainedAsync(worker, deadline);
            else deadline?.Dispose();
        }
    }

    private CancellationToken StartPhase()
    {
        active?.Dispose();
        active = startDeadline?.Invoke() ?? new CancellationTokenSource(TimeSpan.FromSeconds(2));
        return active.Token;
    }

    private async Task<TResult?> WaitAsync<TResult>(Task<TResult> worker, CancellationToken token) where TResult : class
    {
        try { return await worker.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // End the wait, not ownership of a reader that may still hold file handles.
            draining = worker;
            return null;
        }
    }

    private async Task ReleaseWhenDrainedAsync(Task worker, CancellationTokenSource deadline)
    {
        try { await worker; }
        catch (OperationCanceledException) { }
        catch (Exception e) { System.Diagnostics.Trace.TraceWarning($"Late wallpaper work failed ({e.GetType().Name})."); }
        finally
        {
            deadline.Dispose();
            if (ReferenceEquals(draining, worker)) draining = null;
        }
    }
}
