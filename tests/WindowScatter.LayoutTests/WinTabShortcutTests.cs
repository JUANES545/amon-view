using WindowScatter;
using Xunit;
using static WindowScatter.ModifierKeyCodes;

public sealed class WinTabShortcutTests
{
    [Fact]
    public void WinTabOpensFromEnabledSettingsButLeavesOtherOwnSurfacesToWindows()
    {
        var interaction = new ScatterInteraction();
        var settings = new IntPtr(7);
        var chrome = new IntPtr(8);
        interaction.RegisterSurface(settings);
        interaction.RegisterSurface(chrome);
        var bindings = BindWinTab();

        OverviewShortcutEvent Press(IntPtr foreground, IntPtr enabledSettings)
        {
            var input = new OverviewShortcutInput(interaction, () => new(foreground, 1, 2), () => default);
            input.Process(VK_LWIN, true, false, bindings);
            return input.Process(Tab, true, false, bindings,
                canUseSystemTab: (_, _) => interaction.CanOpenFromForeground(foreground, enabledSettings),
                maskWinTab: () => true);
        }

        Assert.True(Press(settings, settings) is { Activate: true, Suppress: true, WinTab: true });
        Assert.False(Press(settings, IntPtr.Zero).Suppress);
        Assert.False(Press(chrome, settings).Suppress);
        Assert.True(Press(new IntPtr(9), settings).Activate);
    }

    private const int Tab = OverviewHotkey.Tab;

    [Fact]
    public void ExplicitTaskViewHandoffPassesOneWholePhysicalWinTabWithoutMaskingOrChangingBindings()
    {
        var pass = new TaskViewHandoff();
        var bindings = BindWinTab();
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => default, () => default);
        int masks = 0;
        pass.Arm(7, 100);
        OverviewShortcutEvent Key(int key, bool down = true, bool injected = false) =>
            input.Process(key, down, false, bindings, injected, (c, _) => !pass.Take(c, 7, 120), () => { masks++; return true; });
        Key(VK_LWIN);
        Assert.False(Key(Tab, injected: true).Suppress);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(Tab).Suppress); // repeat
        Assert.False(Key(Tab, false).Suppress);
        Assert.Equal(0, masks);
        Assert.True(Key(Tab) is { Suppress: true, Activate: true, WinTab: true });
        Assert.Equal(1, masks);
        pass.Arm(7, 100);
        Assert.False(pass.Take(OverviewHotkey.Parse("Win+Shift+Tab"), 7, 150));
        Assert.False(pass.Take(OverviewHotkey.Parse("Win+Tab"), 7, 10_100));
        pass.Arm(7, 100);
        Assert.False(pass.Take(OverviewHotkey.Parse("Win+Tab"), 8, 150));
    }

    [Theory]
    [InlineData(VK_LWIN)]
    [InlineData(VK_RWIN)]
    public void AcceptedPhysicalPressOwnsTheWholeTabStroke(int win)
    {
        var origin = new WindowActivationTarget(new IntPtr(7), 11, 12);
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => origin, () => default);
        var bindings = BindWinTab();
        bool eligible = true;
        OverviewShortcutEvent Key(int key, bool down = true, bool injected = false) =>
            input.Process(key, down, false, bindings, injected, (_, _) => eligible, () => true);

        Assert.False(Key(win).Suppress);
        Assert.False(Key(Tab, injected: true).Suppress);
        var first = Key(Tab);
        Assert.True(first is { Suppress: true, Activate: true, WinTab: true, AppExpose: false });
        Assert.Equal(origin, first.Foreground);
        eligible = false;
        Assert.False(Key(win, false).Suppress);
        Assert.False(Key(Tab, false, injected: true).Suppress);
        Assert.True(Key(Tab) is { Suppress: true, Activate: false });
        Assert.True(Key(Tab, false) is { Suppress: true, Activate: false });
        Assert.False(Key(Tab).Suppress);
    }

    [Theory]
    [InlineData(VK_CONTROL)]
    [InlineData(VK_MENU)]
    public void ExtraModifiersPassThroughEvenIfReleasedBeforeTabRepeat(int extra)
    {
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => default, () => default);
        var bindings = BindWinTab();
        OverviewShortcutEvent Key(int key, bool down = true) =>
            input.Process(key, down, false, bindings, canUseSystemTab: (_, _) => true, maskWinTab: () => true);

        Assert.False(Key(VK_LWIN).Suppress);
        Assert.False(Key(extra).Suppress);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(extra, false).Suppress);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(Tab, false).Suppress);
        Assert.True(Key(Tab).WinTab);
    }

    [Theory]
    [InlineData("Alt+Tab")]
    [InlineData("Ctrl+F12")]
    [InlineData("Win+W")]
    [InlineData(null)]
    public void SwitchingOrReleasingReturnsTheNextStrokeToWindows(string? next)
    {
        var bindings = BindWinTab("Ctrl+F24");
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => default, () => default);
        OverviewShortcutEvent Key(int key, bool down = true) =>
            input.Process(key, down, false, bindings, canUseSystemTab: (_, _) => true, maskWinTab: () => true);

        Assert.False(Key(VK_LWIN).Suppress);
        Assert.True(Key(Tab).WinTab);
        if (next == null)
            Assert.True(bindings.Release());
        else
        {
            string? independent = next == "Win+W" ? null : "Ctrl+F24";
            Assert.True(bindings.TryApply(next, independent, out var error), error);
            Assert.Equal(OverviewHotkey.Parse(independent ?? "Win+Shift+W"), bindings.AppExpose);
        }
        Assert.True(Key(Tab) is { Suppress: true, Activate: false });
        Assert.True(Key(Tab, false).Suppress);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(Tab, false).Suppress);
    }

    [Fact]
    public void WinTabRequiresAPhysicalWindowsKeyAndAnEligibleHook()
    {
        var bindings = BindWinTab();
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => default, () => default);
        input.Process(VK_LWIN, true, false, bindings, injected: true);
        Assert.False(input.Process(Tab, true, false, bindings, canUseSystemTab: (_, _) => true, maskWinTab: () => true).Suppress);
        input.Process(Tab, false, false, bindings);
        input.Process(VK_LWIN, true, false, bindings);
        Assert.False(input.Process(Tab, true, false, bindings, canUseSystemTab: (_, _) => false, maskWinTab: () => true).Suppress);
        Assert.False(input.Process(Tab, false, false, bindings).Suppress);
        Assert.False(input.Process(Tab, true, true, bindings, canUseSystemTab: (_, _) => true, maskWinTab: () => true).Suppress);
    }

    [Fact]
    public void HookFailureKeepsThePreviousBindingAndBothTabChordsSkipRegistration()
    {
        bool hookAvailable = false;
        var registered = new Dictionary<int, OverviewHotkey>();
        var bindings = new OverviewHotkeys((id, key) =>
        {
            Assert.NotEqual(Tab, key.Key);
            return registered.TryAdd(id, key);
        }, registered.Remove, () => hookAvailable);
        Assert.True(bindings.TryInitialize("Win+W", out var error), error);
        Assert.False(bindings.TryApply("Win+Tab", out error));
        Assert.Contains("keyboard handler is unavailable", error);
        Assert.True(bindings.MatchesNormal('W', OverviewHotkey.Win));
        Assert.Equal(2, registered.Count);

        hookAvailable = true;
        Assert.True(bindings.TryApply("Win+Tab", out error), error);
        Assert.Empty(registered);
        Assert.Equal(OverviewHotkey.Parse("Win+Shift+Tab"), bindings.AppExpose);
    }

    [Theory]
    [InlineData("Win+Tab", VK_LWIN, true)]
    [InlineData("Win+Tab", VK_RWIN, true)]
    [InlineData("Alt+Tab", VK_LMENU, true)]
    [InlineData("Alt+Tab", VK_RMENU, false)]
    public void ShiftedStrokeRoutesOnlyToAppExposeAndPassesThroughWithoutAPointedWindow(
        string shortcut, int modifier, bool expected)
    {
        var bindings = BindWinTab(shortcut: shortcut);
        var pointer = new WindowActivationTarget(new IntPtr(7), 11, 12);
        var input = new OverviewShortcutInput(new ScatterInteraction(), () => default, () => pointer);
        bool maskSucceeds = true;
        var held = new HashSet<int>();
        OverviewShortcutEvent Key(int key, bool down = true)
        {
            if (down) held.Add(key);
            else held.Remove(key);
            return input.Process(key, down, false, bindings, canUseSystemTab: (chord, _) =>
                OverviewShortcutInput.IsExactSystemTab(chord, k => held.Contains(k) ||
                    k == VK_MENU && (held.Contains(VK_LMENU) || held.Contains(VK_RMENU))),
                maskWinTab: () => maskSucceeds);
        }

        Assert.False(Key(modifier).Suppress);
        Assert.False(Key(VK_SHIFT).Suppress);
        Key(VK_CONTROL);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(Tab, false).Suppress);
        Key(VK_CONTROL, false);
        var stroke = Key(Tab);
        Assert.Equal(expected, stroke is { Activate: true, AppExpose: true, Suppress: true });
        Assert.Equal(expected ? pointer : default, stroke.ApplicationWindow);
        Assert.False(Key(VK_SHIFT, false).Suppress);
        Assert.False(Key(Tab).Activate);
        Assert.Equal(expected, Key(Tab, false).Suppress);
        if (modifier is VK_LWIN or VK_RWIN)
        {
            maskSucceeds = false;
            Assert.False(Key(Tab).Suppress);
            Assert.False(Key(Tab, false).Suppress);
            maskSucceeds = true;
        }
        pointer = default;
        Key(VK_SHIFT);
        Assert.False(Key(Tab).Suppress);
        Assert.False(Key(Tab, false).Suppress);
    }

    private static OverviewHotkeys BindWinTab(string? appExpose = null, string shortcut = "Win+Tab")
    {
        var bindings = new OverviewHotkeys((_, key) =>
        {
            Assert.NotEqual(Tab, key.Key);
            return true;
        }, _ => true, () => true);
        Assert.True(bindings.TryInitialize(shortcut, appExpose, out var error), error);
        return bindings;
    }
}
