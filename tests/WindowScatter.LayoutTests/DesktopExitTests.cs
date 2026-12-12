using System.Runtime.InteropServices;
using WindowScatter;
using Xunit;

public class DesktopExitTests
{
    [Theory]
    [InlineData("Win+Tab", 0x5B, 9)]
    [InlineData("Alt+Tab", 0xA4, 9)]
    [InlineData("Ctrl+F12", 0xA2, 0x7B)]
    public void ShowDesktopThenPrimaryRestoresOnceAndNextStrokeOpensOverview(string text, int modifier, int key)
    {
        int shellCalls = 0;
        var desktop = new DesktopToggle();
        var session = new ScatterInteraction();
        session.BeginSession(default);
        Assert.True(session.TryBeginClose(null, out _));
        Assert.True(desktop.CompleteOverviewExit(() => { }, () => { }, () => shellCalls++, () => { }));
        var bindings = new OverviewHotkeys((_, _) => true, _ => true, () => true);
        Assert.True(bindings.TryInitialize(text, out var error), error);
        var input = new OverviewShortcutInput(session, () => new(4, 5, 6), () => default);
        OverviewShortcutEvent Stroke(bool down) => input.Process(key, down, false, bindings, canUseSystemTab: (_, _) => true,
            maskWinTab: () => true, desktopRoute: (secondary, _) => desktop.Route(secondary, DesktopToggle.Focus.Desktop));
        input.Process(modifier, true, false, bindings);
        Assert.True(Stroke(true) is { Suppress: true, Activate: true, RestoreDesktop: true });
        Assert.True(Stroke(true) is { Suppress: true, Activate: false }); // held key is not a second shell request
        Assert.True(desktop.TryToggle(() => shellCalls++, restoring: true));
        Assert.True(Stroke(false).Suppress);
        Assert.True(Stroke(true) is { Activate: true, RestoreDesktop: false });
        Assert.Equal(2, shellCalls);
    }

    [Fact]
    public void PendingDesktopDoesNotCaptureSecondaryUnknownOrFailedMask()
    {
        var desktop = new DesktopToggle();
        desktop.TryToggle(() => { }, restoring: false);
        var bindings = new OverviewHotkeys((_, _) => true, _ => true, () => true);
        Assert.True(bindings.TryInitialize("Win+Tab", out var error), error);
        var input = new OverviewShortcutInput(new(), () => new(1, 2, 3), () => throw new Exception("Unexpected pointer capture."));
        var focus = DesktopToggle.Focus.Desktop;
        int masks = 0;
        OverviewShortcutEvent Stroke(int key, bool down = true) => input.Process(key, down, false, bindings,
            canUseSystemTab: (_, _) => true, maskWinTab: () => { masks++; return false; },
            desktopRoute: (secondary, _) => desktop.Route(secondary, focus));
        Stroke(0x5B); Stroke(0xA0);
        Assert.False(Stroke(9).Suppress);
        Stroke(9, false); Stroke(0xA0, false);
        focus = DesktopToggle.Focus.Unknown;
        Assert.False(Stroke(9).Suppress);
        Stroke(9, false);
        Assert.Equal(0, masks);
        focus = DesktopToggle.Focus.Desktop;
        Assert.False(Stroke(9).Suppress);
        Assert.False(Stroke(9, false).Suppress);
        Assert.Equal(1, masks);
        Assert.True(desktop.RestorePending);
        Assert.Equal(DesktopShortcutRoute.Overview, desktop.Route(true, DesktopToggle.Focus.Application));
        Assert.False(desktop.RestorePending);
    }

    [Fact]
    public void ExplicitTrayTogglesPairEvenWhenItsMenuOwnsFocusAndCannotReenterTheShell()
    {
        var desktop = new DesktopToggle();
        bool Tray() => desktop.TryToggle(() =>
        {
            Assert.True(desktop.InFlight);
            Assert.Equal(DesktopShortcutRoute.PassThrough, desktop.Route(false, DesktopToggle.Focus.Desktop));
            Assert.False(desktop.TryToggle(() => throw new Exception("Reentered Shell."), false));
        }, desktop.IsExplicitRestore(DesktopToggle.Focus.Unknown));
        Assert.True(Tray()); Assert.True(desktop.RestorePending);
        Assert.False(desktop.IsExplicitRestore(DesktopToggle.Focus.Application));
        Assert.True(Tray()); Assert.False(desktop.RestorePending);
    }

    [Fact]
    public void QueuedRestoreMustStillBelongToTheSameRequestAndShellForeground()
    {
        var desktop = new DesktopToggle();
        desktop.TryToggle(() => { }, false);
        var origin = new WindowActivationTarget(11, 12, 13);
        int revision = desktop.Revision;
        Assert.True(desktop.CanCompleteRestore(revision, origin, origin, DesktopToggle.Focus.Desktop));
        Assert.False(desktop.CanCompleteRestore(revision, origin, origin with { ThreadId = 99 }, DesktopToggle.Focus.Desktop));
        Assert.False(desktop.CanCompleteRestore(revision, origin, origin, DesktopToggle.Focus.Application));
        Assert.False(desktop.CanCompleteRestore(revision, origin, origin, DesktopToggle.Focus.Unknown));
        desktop.ForgetRestore();
        desktop.TryToggle(() => { }, false);
        Assert.False(desktop.CanCompleteRestore(revision, origin, origin, DesktopToggle.Focus.Desktop));
    }

    [Fact]
    public void OnlyAnUnhandledPhysicalWinDRelinquishesThePendingRestore()
    {
        var desktop = new DesktopToggle();
        desktop.TryToggle(() => { }, false);
        var input = new OverviewShortcutEvent(false, false, false, OverviewHotkey.Win, default);
        desktop.ObservePassedStroke(input with { Suppress = true }, 'D', true, false, false);
        desktop.ObservePassedStroke(input, 'D', true, true, false);
        desktop.ObservePassedStroke(input, 'D', true, false, true);
        desktop.ObservePassedStroke(input, 'D', false, false, false);
        Assert.True(desktop.RestorePending);
        int pendingRevision = desktop.Revision;
        desktop.ObservePassedStroke(input, 'D', true, false, false);
        Assert.NotEqual(pendingRevision, desktop.Revision);
        Assert.Equal(DesktopShortcutRoute.Overview, desktop.Route(false, DesktopToggle.Focus.Desktop));
    }

    [Fact]
    public void ExitHidesThenRequestsNativeDesktopBeforeDeferredCleanupAndCoalescesCloseRequests()
    {
        var interaction = new ScatterInteraction();
        interaction.BeginSession(default);
        var desktop = new DesktopToggle();
        var order = new List<string>();
        Action? cleanup = null;
        for (int request = 0; request < 2; request++)
            if (interaction.TryBeginClose(null, out _))
                Assert.True(desktop.CompleteOverviewExit(() => order.Add("prepare"),
                    () => order.Add("hide"), () => order.Add("toggle"),
                    () => { order.Add("queue"); cleanup = () => order.Add("cleanup"); }));
        Assert.Equal(["prepare", "hide", "toggle", "queue"], order);
        Assert.True(desktop.RestorePending);
        Assert.NotNull(cleanup);
        cleanup();
        Assert.Equal(["prepare", "hide", "toggle", "queue", "cleanup"], order);
    }

    [Fact]
    public void ComFailureDoesNotAdvancePendingAndStillQueuesCleanup()
    {
        var desktop = new DesktopToggle();
        var order = new List<string>();
        Assert.False(desktop.CompleteOverviewExit(() => order.Add("prepare"), () => order.Add("hide"),
            () => { order.Add("toggle"); throw new COMException("Synthetic failure"); },
            () => order.Add("queue")));
        Assert.False(desktop.RestorePending);
        Assert.Equal(["prepare", "hide", "toggle", "queue"], order);
    }

    [Fact]
    public void HideFailureDoesNotToggleAndStillQueuesCleanup()
    {
        var desktop = new DesktopToggle();
        bool toggled = false, queued = false;
        Assert.Throws<InvalidOperationException>(() => desktop.CompleteOverviewExit(
            () => { }, () => throw new InvalidOperationException("Synthetic failure"),
            () => toggled = true, () => queued = true));
        Assert.False(toggled);
        Assert.True(queued);
        Assert.False(desktop.RestorePending);
    }

    [Fact]
    public void PreparationFailureNeverRequestsNativeDesktopAndStillQueuesCleanup()
    {
        var desktop = new DesktopToggle();
        bool hidden = false, toggled = false, queued = false;
        Assert.Throws<InvalidOperationException>(() => desktop.CompleteOverviewExit(
            () => throw new InvalidOperationException("Synthetic failure"),
            () => hidden = true, () => toggled = true, () => queued = true));
        Assert.False(hidden);
        Assert.False(toggled);
        Assert.True(queued);
        Assert.False(desktop.RestorePending);
    }

    [Fact]
    public void UnexpectedShellFailurePropagatesWithoutAdvancingPendingAndStillQueuesCleanup()
    {
        var desktop = new DesktopToggle();
        bool queued = false;
        Assert.Throws<InvalidOperationException>(() => desktop.CompleteOverviewExit(
            () => { }, () => { }, () => throw new InvalidOperationException("Synthetic failure"), () => queued = true));
        Assert.True(queued);
        Assert.False(desktop.RestorePending);
    }
}
