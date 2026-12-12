namespace WindowScatter;

internal static class DesktopCardReadback
{
    // Both waits can outlive the card that requested them. Keep these decisions on the caller's dispatcher.
    internal static async Task ConfirmAsync(Task<HashSet<WindowActivationTarget>> verification,
        Func<HashSet<WindowActivationTarget>, bool> stillVisible, Func<Task<DesktopRead>> observe,
        DesktopSnapshot expected, Action invalidate, Action<HashSet<WindowActivationTarget>> show)
    {
        var verified = await verification;
        if (!stillVisible(verified)) return;
        var observed = await observe();
        if (!stillVisible(verified)) return;
        if (observed.Snapshot is not { } current || !expected.Matches(current)) invalidate();
        else show(verified);
    }
}
