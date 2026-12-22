using WindowScatter;
using Xunit;
using static WindowScatter.ModifierKeyCodes;
using static WindowScatter.DesktopHopDirection;

public sealed class DesktopCarryTests
{
    private readonly Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
    private DesktopSnapshot At(int i) => new(ids, ids[i], $"epoch-{i}");
    private DesktopCarry Start() => new(At(0), new(7, 8, 9), 4);

    [Theory]
    [InlineData(37, 1)]
    [InlineData(39, 2)]
    public void DispatchAcceptsOnlyThePhysicalArrowOwnedByThisPress(int arrow, int primary)
    {
        var input = new OverviewShortcutInput(new(), () => throw new Exception(), () => throw new Exception());
        var held = new HashSet<int> { VK_CONTROL, VK_LCONTROL, VK_RWIN, primary, arrow };
        bool Allowed(bool released) => ShortcutDesktopSwitch.CarryKeysClear(
            key => held.Contains(key) ? short.MinValue : (short)0, primary, released, input);
        input.Process(VK_LCONTROL, true, false, null);
        input.Process(VK_RWIN, true, false, null);
        Assert.False(Allowed(false));
        Assert.True(input.Process(arrow, true, false, null, carry: _ => true).Suppress);
        Assert.True(Allowed(false));
        Assert.False(Allowed(true));
        held.Remove(primary);
        Assert.True(Allowed(true));
        foreach (int other in new[] { arrow == 37 ? 39 : 37, VK_SHIFT, VK_MENU, 3 - primary, 0x41 })
        {
            held.Add(other);
            Assert.False(Allowed(true));
            held.Remove(other);
        }
        Assert.False(input.Process(arrow, false, false, null, injected: true).Suppress);
        Assert.True(Allowed(true));
        Assert.True(input.Process(arrow, false, false, null).Suppress);
        Assert.False(Allowed(true));
        held.Remove(arrow);
        Assert.True(Allowed(true));
        held.Clear();
        Assert.True(Allowed(true));
    }

    [Fact]
    public void CancelRevokesTheArrowExceptionButDrainsItsPhysicalRepeatAndUp()
    {
        var input = new OverviewShortcutInput(new(), () => throw new Exception(), () => throw new Exception());
        input.Process(VK_LCONTROL, true, false, null);
        input.Process(VK_LWIN, true, false, null);
        Assert.False(input.Process(39, true, false, null, injected: true, carry: _ => throw new Exception()).Suppress);
        Assert.Equal(0, input.CarryArrow);
        Assert.True(input.Process(39, true, false, null, carry: _ => true).Suppress);
        input.EndCarry();
        Assert.True(input.Process(39, true, false, null, carry: _ => throw new Exception()).Suppress);
        Assert.False(ShortcutDesktopSwitch.CarryKeysClear(k => k == 39 ? short.MinValue : (short)0, 1, false, input));
        Assert.True(input.Process(39, false, false, null).Suppress);
        Assert.False(input.Process(39, true, false, null).Suppress);
    }

    [Fact]
    public void PhysicalUpCanPrecedeTheAsyncBitButANewPressCannotUseTheOldGesture()
    {
        var input = new OverviewShortcutInput(new(), () => throw new Exception(), () => throw new Exception());
        input.Process(VK_LCONTROL, true, false, null);
        input.Process(VK_RWIN, true, false, null);
        Assert.True(input.Process(37, true, false, null, carry: _ => true).Suppress);
        Assert.True(input.Process(37, false, false, null).Suppress);
        Assert.Equal(0, input.CarryArrow);
        int samples = 0;
        short DelayedUp(int key) => key == 37 && ++samples < 3 ? short.MinValue : (short)0;
        Assert.True(ShortcutDesktopSwitch.CarryKeysClear(DelayedUp, 1, true, input));
        Assert.Equal(3, samples);
        Assert.False(input.Process(37, true, false, null).Suppress);
        samples = 0;
        Assert.False(ShortcutDesktopSwitch.CarryKeysClear(DelayedUp, 1, true, input));
        Assert.Equal(1, samples);
    }

    [Fact]
    public void OnlyTheNativeHandoffCanRecoverAnUnclaimedCaptureWhileTheButtonStaysDown()
    {
        var drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.False(drag.CanRecoverCapture(true, false, 0, 7));
        drag.Switching();
        Assert.True(drag.CanRecoverCapture(true, false, 0, 7));
        Assert.True(drag.CanRecoverCapture(true, false, 7, 7));
        Assert.False(drag.CanRecoverCapture(true, true, 7, 7));
        Assert.False(drag.CanRecoverCapture(true, false, 8, 7));
        Assert.False(drag.CanRecoverCapture(false, false, 7, 7));
        Assert.True(drag.Confirm(At(1), 25));
        Assert.False(drag.CanRecoverCapture(true, false, 7, 7));
        Assert.True(drag.Begin(Left, 40));
        Assert.False(drag.InHandoff);
        drag.Switching();
        drag.Cancel();
        Assert.False(drag.CanRecoverCapture(true, false, 0, 7));
    }

    [Theory]
    [InlineData(VK_LWIN, VK_RCONTROL)]
    [InlineData(VK_RWIN, VK_LCONTROL)]
    public void OnlyExactPhysicalStrokesAreOwnedAndEachArrowNeedsItsOwnRelease(int win, int ctrl)
    {
        var input = new OverviewShortcutInput(new(), () => throw new Exception(), () => throw new Exception());
        var hops = new List<DesktopHopDirection>();
        bool held = false;
        bool Press(int key, bool down = true, bool injected = false) =>
            input.Process(key, down, false, null, injected, carry: direction =>
            {
                if (!held) return false;
                hops.Add(direction);
                return true;
            }).Suppress;
        Assert.False(Press(win));
        Assert.False(Press(ctrl));
        Assert.False(Press(39));
        held = true;
        Assert.False(Press(39)); // A repeat cannot adopt a press that Windows owns.
        Assert.False(Press(39, false));
        Assert.False(Press(39, injected: true));
        Assert.True(Press(39));
        Assert.True(Press(39));
        Assert.False(Press(39, false, injected: true));
        Assert.True(Press(39, false));
        Assert.True(Press(39));
        Assert.True(Press(39, false));
        Assert.False(Press(VK_SHIFT));
        Assert.False(Press(37));
        Assert.False(Press(37, false));
        Assert.False(Press(VK_SHIFT, false));
        Assert.True(Press(37));
        held = false;
        Assert.False(Press(ctrl, false));
        Assert.False(Press(win, false));
        Assert.True(Press(37));
        Assert.True(Press(37, false));
        Assert.False(Press(37));
        Assert.Equal([Right, Right, Left], hops);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldWindowCanReverseAcrossSeveralHopsAndDropExactlyOnce(bool early)
    {
        var drag = Start();
        foreach (int i in new[] { 1, 2, 3 })
        {
            Assert.True(drag.Begin(Right, 0));
            Assert.False(drag.TakeDrop());
            Assert.True(drag.Confirm(At(i), 20));
        }
        Assert.True(drag.Begin(Left, 100));
        if (early) Assert.True(drag.Release(true, 110));
        Assert.False(drag.TakeDrop());
        Assert.True(drag.Confirm(At(2), 150));
        if (!early) Assert.True(drag.Release(true, 160));
        Assert.Equal(ids[0], drag.Source.Active);
        Assert.Equal(ids[2], drag.Current.Active);
        Assert.True(drag.TakeDrop());
        Assert.False(drag.TakeDrop());
        Assert.False(drag.Begin(Left, 180));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FastIndependentArrowsCannotDropOnTheIntermediateDesktop(bool releaseBeforeFirstReadback)
    {
        var drag = Start();
        Assert.True(drag.Begin(Right, 10));
        Assert.True(drag.Begin(Right, 15));
        Assert.False(drag.BeginQueued(16));
        Assert.Equal(ids[1], drag.Pending);
        if (releaseBeforeFirstReadback)
        {
            Assert.False(drag.Release(true, 18));
            Assert.False(drag.Confirm(At(1), 25));
            Assert.False(drag.BeginQueued(26));
            Assert.False(drag.TakeDrop());
            return;
        }
        Assert.True(drag.Confirm(At(1), 25));
        Assert.True(drag.BeginQueued(26));
        Assert.Equal(ids[2], drag.Pending);
        Assert.True(drag.Release(true, 28));
        Assert.False(drag.TakeDrop());
        Assert.True(drag.Confirm(At(2), 32));
        Assert.True(drag.TakeDrop());
        Assert.False(drag.TakeDrop());
    }

    [Fact]
    public void QueuedReversalAndOverlappingThirdArrowNeverAuthorizeADrop()
    {
        var drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.True(drag.Begin(Left, 5));
        Assert.True(drag.Confirm(At(1), 10));
        Assert.True(drag.BeginQueued(11));
        Assert.True(drag.Confirm(At(0), 15));
        Assert.False(drag.Release(true, 16));
        Assert.False(drag.TakeDrop());
        drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.True(drag.Begin(Right, 5));
        Assert.False(drag.Begin(Right, 6));
        Assert.False(drag.Confirm(At(1), 10));
        Assert.False(drag.TakeDrop());
    }

    [Fact]
    public void EscapeCancelsOnceEvenWhenModifiersOrMouseAreReleasedFirst()
    {
        var input = new OverviewShortcutInput(new(), () => throw new Exception(), () => throw new Exception());
        var drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.True(drag.Release(true, 2));
        input.Process(VK_LWIN, true, false, null);
        input.Process(VK_LCONTROL, true, false, null);
        Assert.True(input.Process(27, true, false, null, cancelCarry: () => { drag.Cancel(); return true; }).Suppress);
        Assert.False(input.Process(VK_LWIN, false, false, null).Suppress);
        Assert.True(input.Process(27, true, false, null).Suppress);
        Assert.True(input.Process(27, false, false, null).Suppress);
        Assert.False(drag.Confirm(At(1), 15));
        Assert.False(drag.TakeDrop());
        Assert.False(input.Process(27, true, false, null).Suppress);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("previous")]
    [InlineData("unexpected")]
    [InlineData("reordered")]
    [InlineData("escape")]
    [InlineData("outside")]
    [InlineData("unavailable")]
    public void ReleaseDuringASecondHopCannotFallBackToThePreviousDestination(string reason)
    {
        var drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.True(drag.Confirm(At(1), 10));
        Assert.True(drag.Begin(Right, 20));
        drag.Release(reason != "outside", 25);
        if (reason == "escape") drag.Cancel();
        Assert.False(drag.Confirm(reason switch
        {
            "previous" => At(1),
            "unexpected" => At(3),
            "reordered" => At(2) with { Ordered = [ids[1], ids[0], ids[2], ids[3]] },
            "unavailable" => null,
            _ => At(2)
        }, reason == "timeout" ? 1300 : 50));
        Assert.False(drag.TakeDrop());
        Assert.False(drag.Confirm(At(2), 60));
    }

    [Fact]
    public void ReturningHomeOrHittingEitherEndNeverMoves()
    {
        var drag = Start();
        Assert.True(drag.Begin(Left, 0));
        Assert.Null(drag.Pending);
        Assert.False(drag.Release(true, 2));
        Assert.False(drag.TakeDrop());
        drag = Start();
        Assert.True(drag.Begin(Right, 0));
        Assert.True(drag.Confirm(At(1), 10));
        Assert.True(drag.Begin(Left, 20));
        Assert.True(drag.Release(true, 25));
        Assert.True(drag.Confirm(At(0), 40));
        Assert.False(drag.TakeDrop());
        drag = Start();
        foreach (int i in new[] { 1, 2, 3 })
        {
            Assert.True(drag.Begin(Right, 0));
            Assert.True(drag.Confirm(At(i), 10));
        }
        Assert.True(drag.Begin(Right, 20));
        Assert.False(drag.Release(true, 30));
        Assert.False(drag.TakeDrop());
    }

    [Fact]
    public void WaitingForTheSourceProofSpendsTheSameHopBudgetAsDispatch()
    {
        var drag = Start();
        Assert.True(drag.Begin(Right, 100));
        Assert.Equal(50, drag.Remaining(1250));
        Assert.Equal(0, drag.Remaining(1300));
        Assert.False(drag.Release(true, 1300));
        Assert.False(drag.Confirm(At(1), 1301));
        Assert.False(drag.TakeDrop());
    }

    [Fact]
    public void ShellFirstIsObservationOnlyAndADropNeverRequestsASwitch()
    {
        CarryAction Plan(Guid? neighbor, DesktopSnapshot now) => DesktopCarry.Decide(ids[0], At(1), neighbor, now);
        Assert.Equal(CarryAction.Switch, Plan(ids[2], At(1)));
        Assert.Equal(CarryAction.Observe, Plan(ids[2], At(2)));
        Assert.Equal(CarryAction.Reject, Plan(ids[3], At(3)));
        Assert.Equal(CarryAction.Reject, Plan(ids[2], At(3)));
        Assert.Equal(CarryAction.Reject, Plan(ids[2], At(1) with { Epoch = "stale" }));
        Assert.Equal(CarryAction.Reject, Plan(null, At(0)));
        Assert.Equal(CarryAction.Reject, Plan(null, At(2)));
        Assert.Equal(CarryAction.Reject, DesktopCarry.Decide(ids[0], At(0), null, At(0)));
        Assert.Equal(CarryAction.Move, Plan(null, At(1)));
    }
}
