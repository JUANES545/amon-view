namespace WindowScatter;

// Logical action slots survive edits. A native ID belongs to exactly one successful registration.
internal sealed class ShortcutRegistrations(nint owner, Func<int, int, OverviewHotkey, bool> register, Func<int, bool> unregister,
    Func<int, bool>? held = null)
{
    internal const int FirstId = 0x4D10, LastId = 0xBFFF;
    private int next = FirstId;
    private readonly Dictionary<int, (int Id, OverviewHotkey Chord, bool Quarantined)> active = new();
    internal bool Exhausted => next > LastId;
    internal bool PrimaryNeedsRenewal => active.TryGetValue(OverviewHotkeys.NormalId, out var item) && item.Quarantined;

    internal void InvalidateDeliveries()
    {
        foreach (var (slot, item) in active.ToArray()) active[slot] = (item.Id, item.Chord, true);
    }

    internal bool Register(int slot, OverviewHotkey chord)
    {
        if (Exhausted || active.ContainsKey(slot)) return false;
        int id = next++;
        bool down = slot == OverviewHotkeys.NormalId && held?.Invoke(chord.Key) == true;
        if (!register(slot, id, chord)) return false;
        active.Add(slot, (id, chord, down || slot == OverviewHotkeys.NormalId && held?.Invoke(chord.Key) == true));
        return true;
    }

    internal bool Unregister(int slot)
    {
        if (!active.TryGetValue(slot, out var item) || !unregister(item.Id)) return false;
        return active.Remove(slot);
    }

    internal int? Match(nint hwnd, nint id, nint packed)
    {
        if (hwnd != owner || id < FirstId || id > LastId) return null;
        foreach (var (slot, item) in active)
            if (!item.Quarantined && item.Id == id && packed == (nint)((item.Chord.Key << 16) | (int)item.Chord.NativeModifiers))
                return slot;
        return null;
    }
}
