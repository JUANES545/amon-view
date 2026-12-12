namespace WindowScatter;

// Only an explicit menu command arms this. The physical Win+Tab goes to Windows untouched;
// Amon View never manufactures a keystroke or chooses a window/desktop in Task View.
internal sealed class TaskViewHandoff
{
    private long until;
    private int generation;

    internal void Arm(int closedGeneration, long now)
    {
        generation = closedGeneration;
        until = now + 10_000;
    }

    internal void Cancel() => until = 0;

    internal bool Take(OverviewHotkey physical, int currentGeneration, long now)
    {
        if (now >= until || currentGeneration != generation) { Cancel(); return false; }
        if (!physical.IsWinTab) return false;
        Cancel();
        return true;
    }
}
