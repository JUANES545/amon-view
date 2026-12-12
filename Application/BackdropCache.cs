namespace WindowScatter;

internal sealed class BackdropCache<T>(Func<T> load)
{
    private Task<T>? pending;
    private bool invalidated;

    // The UI only consumes completed work during preparation. No worker applies to a view.
    internal void Warm()
    {
        if (pending is { IsCompleted: false }) return;
        if (pending is not null && !invalidated) return;
        invalidated = false;
        pending = Task.Run(load);
    }

    internal bool TryGet(out T value)
    {
        if (!invalidated && pending is { IsCompletedSuccessfully: true })
        {
            value = pending.Result;
            return true;
        }
        if (!invalidated && pending?.Exception is { } error)
        {
            System.Diagnostics.Trace.TraceError($"Could not prepare the overview backdrop: {error}");
            invalidated = true;
        }
        value = default!;
        return false;
    }

    internal void Invalidate()
    {
        // Keep an obsolete in-flight task until it finishes to avoid concurrent shell lookups.
        invalidated = true;
    }
}
