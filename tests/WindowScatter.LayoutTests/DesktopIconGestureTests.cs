using WindowScatter;
using Xunit;

public class DesktopIconGestureTests
{
    private readonly DesktopIconGesture gesture = new();
    private IconAction Click(string? id, int time, int x, bool doubleClick = true)
    {
        var at = new IconPoint(x, -50);
        gesture.Begin(id, at, time, new(6, 4));
        return gesture.End(at, id, true, doubleClick, 400, new(6, 8));
    }

    [Fact]
    public void OpeningNeedsTheSameIconWithinBothSystemLimitsAndConsumesThePair()
    {
        Assert.Equal(IconAction.Select, Click("A", 0, -40));
        Assert.Equal(IconAction.Select, Click("B", 20, -40));
        Assert.Equal(IconAction.Select, Click("B", 421, -40));
        Assert.Equal(IconAction.Select, Click("B", 430, -44));
        Assert.Equal(IconAction.Open, Click("B", 830, -41));
        Assert.Equal(IconAction.None, gesture.End(default, "B", true, true, 400, new(6, 8)));
        Assert.Equal(IconAction.Select, Click("B", 840, -41));
        Assert.Equal(IconAction.Open, Click("A", 880, 2, doubleClick: false));
        Assert.Equal(IconAction.Dismiss, Click(null, 900, 10));
    }

    [Fact]
    public void CaptureLossOrAReleaseOnAnotherSurfaceCannotOpenOrDismiss()
    {
        gesture.Begin("A", new(-32, 7), 0, new(6, 4));
        gesture.Cancel(clearSelection: true);
        Assert.Equal(IconAction.None, gesture.End(new(-32, 7), "A", true, false, 400, new(6, 8)));
        Assert.Null(gesture.Selected);
        gesture.Begin("A", default, 0, new(6, 4));
        Assert.Equal(IconAction.None, gesture.End(default, null, true, false, 400, new(6, 8)));
        gesture.Begin("A", default, 0, new(6, 4));
        Assert.Equal(IconAction.None, gesture.End(new(100, 80), null, false, false, 400, new(6, 8)));
    }

    [Fact]
    public void DragStaysADragAfterReturningAndNeverOpensADropTarget()
    {
        gesture.Begin("A", default, 0, new(6, 4));
        gesture.Move(new(5, 3));
        Assert.False(gesture.Dragging);
        gesture.Move(new(5, -4));
        Assert.True(gesture.Dragging);
        Assert.Equal(IconAction.None, gesture.End(default, "A", true, false, 400, new(6, 8)));
        gesture.Begin("A", default, 0, new(6, 4));
        Assert.Equal(IconAction.None, gesture.End(new(90, 0), "Recycle Bin", true, false, 400, new(6, 8)));
        gesture.Begin("A", new(-90, 20), 0, new(6, 4));
        Assert.Equal(new IconPoint(200, -50), gesture.Offset(new(110, -30)));
        Assert.Equal(IconAction.Position, gesture.End(new(110, -30), null, true, false, 400, new(6, 8)));
    }
}
