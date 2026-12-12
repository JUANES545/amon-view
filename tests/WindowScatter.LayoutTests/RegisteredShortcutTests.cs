using WindowScatter;
using Xunit;

public class RegisteredShortcutTests
{
    private static nint Pack(OverviewHotkey key) => (key.Key << 16) | (int)key.NativeModifiers;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OrdinaryOpeningBelongsToWindowsWithOrWithoutAMatchingHook(bool hook, bool firstMessage)
    {
        var ids = new Dictionary<OverviewHotkey, int>();
        var registrations = new ShortcutRegistrations(7, (_, id, chord) => ids.TryAdd(chord, id), _ => true);
        var bindings = new OverviewHotkeys(registrations.Register, registrations.Unregister, () => hook);
        Assert.True(bindings.TryApply("F13", null, false, !hook, out _));
        var key = bindings.Normal!.Value;
        var input = new OverviewShortcutInput(new(), () => throw new Exception("No press target needed"),
            () => throw new Exception("Do not sample a pointer on receipt"));
        void Physical(bool down)
        {
            var e = input.Process(key.Key, down, false, bindings, registeredOpening: () => true);
            Assert.False(e.Suppress);
            Assert.False(e.Activate);
        }
        for (int press = 0; press < 2; press++)
        {
            if (hook && !firstMessage) Physical(true);
            Assert.Equal(OverviewHotkeys.NormalId, registrations.Match(7, ids[key], Pack(key)));
            if (hook) { Physical(true); Physical(false); }
        }
        if (!hook) { Assert.Single(ids); Assert.Null(bindings.AppExpose); }
        Assert.Null(registrations.Match(8, ids[key], Pack(key)));
        Assert.Null(registrations.Match(7, ids[key], Pack(key) | 2));
        Assert.Null(registrations.Match(7, ids[key], Pack(key) | 0x4000)); // MOD_NOREPEAT is not a message modifier.
    }

    [Fact]
    public void RebindAndRollbackRetireOldIdsWithoutInterruptingTheOtherSlot()
    {
        var native = new Dictionary<int, OverviewHotkey>();
        var blocked = OverviewHotkey.Parse("Win+F3");
        var listener = new ShortcutRegistrations(3, (_, id, chord) => chord != blocked && native.TryAdd(id, chord), native.Remove);
        var bindings = new OverviewHotkeys(listener.Register, listener.Unregister);
        var first = OverviewHotkey.Parse("Ctrl+F1");
        int Id(OverviewHotkey chord) => native.Single(pair => pair.Value == chord).Key;
        Assert.True(bindings.TryInitialize("Ctrl+F1", "Alt+E", out _));
        int originalId = Id(first), secondaryId = Id(bindings.AppExpose!.Value);
        Assert.True(bindings.TryApply("F13", "Alt+E", out _));
        Assert.True(bindings.TryApply("Ctrl+F1", "Alt+E", out _));
        int beforeRollback = Id(first);
        Assert.False(bindings.TryApply("Win+F3", "Alt+E", out _));
        Assert.Null(listener.Match(3, originalId, Pack(first)));
        Assert.Null(listener.Match(3, beforeRollback, Pack(first)));
        Assert.Equal(OverviewHotkeys.NormalId, listener.Match(3, Id(first), Pack(first)));
        Assert.Equal(secondaryId, Id(bindings.AppExpose!.Value));
        Assert.Null(listener.Match(3, Id(first), Pack(bindings.AppExpose.Value)));
    }

    [Fact]
    public void ReservedSecondaryRequiresThePhysicalPointerAndOccupiedPrimaryKeepsItsFallback()
    {
        var native = new Dictionary<int, OverviewHotkey>();
        var listener = new ShortcutRegistrations(7, (slot, id, key) =>
            slot == OverviewHotkeys.AppExposeId && native.TryAdd(id, key), native.Remove);
        var bindings = new OverviewHotkeys(listener.Register, listener.Unregister, () => true);
        Assert.True(bindings.TryInitialize("F13", "Ctrl+E", out _));
        var target = new WindowActivationTarget(11, 12, 13);
        int captures = 0;
        var input = new OverviewShortcutInput(new(), () => new(1, 2, 3), () => { captures++; return target; });
        Assert.True(input.Process(0x7C, true, false, bindings, registeredOpening: () => true).Activate);
        Assert.True(input.Process(0x7C, false, false, bindings).Suppress);
        input.Process(0xa2, true, false, bindings);
        var observed = input.Process('E', true, false, bindings, registeredOpening: () => true);
        var slot = Assert.Single(native);
        Assert.Equal(OverviewHotkeys.AppExposeId, listener.Match(7, slot.Key, Pack(slot.Value)));
        Assert.True(observed.Suppress);
        Assert.Equal(target, observed.ApplicationWindow);
        target = new(99, 2, 1);
        Assert.NotEqual(target, observed.ApplicationWindow);
        Assert.Equal(1, captures);
        Assert.False(input.Process('E', false, false, bindings, injected: true).Activate);
    }

    [Fact]
    public void OpeningConfirmationRecorderAndRearmingCannotReplayTheOpeningStroke()
    {
        bool held = false;
        var native = new Dictionary<int, OverviewHotkey>();
        var listener = new ShortcutRegistrations(3, (_, id, chord) => native.TryAdd(id, chord), native.Remove, _ => held);
        var bindings = new OverviewHotkeys(listener.Register, listener.Unregister, () => true);
        Assert.True(bindings.TryInitialize("F13", "Alt+E", out _));
        var normal = bindings.Normal!.Value;
        int Id() => native.Single(p => p.Value == normal).Key;
        int open = Id();
        var session = new ScatterInteraction();
        var input = new OverviewShortcutInput(session, () => default, () => throw new Exception("No pointer recapture"));
        held = true;
        input.DrainHeldKey(normal.Key);
        session.BeginSession(default);
        Assert.True(bindings.TryApply("F13", "Alt+E", true, false, out _));
        Assert.Null(listener.Match(3, open, Pack(normal)));
        Assert.False(input.Process(normal.Key, true, false, bindings).Activate);
        input.Process(normal.Key, false, false, bindings);
        Assert.True(input.Process(normal.Key, true, false, bindings).Activate); // A new physical press.
        Assert.True(bindings.Pause());
        Assert.False(input.Process(normal.Key, true, true, bindings).Activate);
        Assert.True(bindings.TryApply("F13", "Alt+E", false, false, out _));
        int quarantine = Id();
        held = false;
        Assert.Null(listener.Match(3, quarantine, Pack(normal))); // Even a late delivery after release is obsolete.
        Assert.True(bindings.TryApply("F13", "Alt+E", true, false, out _));
        Assert.True(bindings.TryApply("F13", "Alt+E", false, false, out _));
        Assert.Null(listener.Match(3, quarantine, Pack(normal)));
        Assert.Equal(OverviewHotkeys.NormalId, listener.Match(3, Id(), Pack(normal)));
    }
}
