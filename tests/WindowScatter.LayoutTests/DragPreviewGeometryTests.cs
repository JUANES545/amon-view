using WindowScatter;
using Xunit;

public class DragPreviewGeometryTests
{
    [Fact]
    public void CardHoverReversesFromTheCurrentFrameAndSettlesWithoutRepeatedMoves()
    {
        var scale = new DragPreviewScale();
        Assert.Equal(1, scale.At(1000, .15, true));
        var partial = scale.At(1040, .15, true);
        Assert.InRange(partial, .16, .99);
        Assert.Equal(partial, scale.At(1040, 1, true));
        Assert.True(scale.At(1080, 1, true) > partial);
        Assert.Equal(1, scale.At(1200, 1, true));
        Assert.False(scale.Running);
        scale.At(1300, .2, true);
        for (int t = 1301; t < 1450; t++) scale.At(t, .2, true);
        Assert.False(scale.Running);
        Assert.Equal(.2, scale.At(1450, .2, true));
        Assert.Equal(1, scale.At(1450, 1, false));
        Assert.False(scale.Running);
    }

    [Fact]
    public void NativePixelsLeaveTheCloseButtonAndAdjacentExclusionUncovered()
    {
        var area = Rect(0, 0, 160, 80);
        var button = Rect(-2, -3, 30, 31);
        var outline = Rect(60, 30, 50, 40);
        var pieces = DesktopCardGeometry.Except(area, button).SelectMany(p => DesktopCardGeometry.Except(p, outline)).ToArray();
        var source = Rect(240, 100, 1600, 800);
        Assert.Equal(160 * 80 - 28 * 28 - 50 * 40, pieces.Sum(p => (p.Right - p.Left) * (p.Bottom - p.Top)));
        foreach (var part in pieces)
        {
            Assert.Equal(new[] { part }, DesktopCardGeometry.Except(part, button));
            Assert.Equal(new[] { part }, DesktopCardGeometry.Except(part, outline));
            var mapped = DesktopCardGeometry.Map(part, area, source);
            Assert.Equal(240 + part.Left * 10, mapped.Left);
            Assert.Equal(100 + part.Bottom * 10, mapped.Bottom);
        }
        Assert.Empty(DesktopCardGeometry.Except(area, area));
    }

    [Fact]
    public void SpanningDesktopCardKeepsComplementarySourceCropsEvenUnderACloseButton()
    {
        var source = Rect(0, 0, 1200, 800);
        var upperFrame = Rect(100, 750, 600, 400);
        var lowerFrame = Rect(100, -250, 600, 400);
        var upper = DesktopCardGeometry.Map(DesktopCardGeometry.Clip(upperFrame, 1600, 1000), upperFrame, source);
        var lower = DesktopCardGeometry.Map(DesktopCardGeometry.Clip(lowerFrame, 1600, 1000), lowerFrame, source);
        Assert.Equal(Rect(0, 0, 1200, 500), upper);
        Assert.Equal(Rect(0, 500, 1200, 300), lower);
        var target = Rect(10, 0, 60, 15);
        var visible = Assert.Single(DesktopCardGeometry.Except(target, Rect(0, 0, 30, 30)));
        Assert.Equal(Rect(400, 500, 800, 300), DesktopCardGeometry.Map(visible, target, lower));
    }

    [Theory]
    [InlineData(950, 150, 50)]
    [InlineData(999, 101, 99)]
    [InlineData(1000, 100, 100)]
    [InlineData(1050, 50, 150)]
    public void OneImageCrossesBeforePointerAndHasComplementarySourceCrops(int pointer, int leftWidth, int rightWidth)
    {
        var image = new DragPreviewGeometry(200, 100, 1000, 800, .5, .5).At(pointer, 400);
        var left = DragPreviewGeometry.Clip(image, Rect(0, 0, 1000, 800), 800, 400)!.Value;
        var right = DragPreviewGeometry.Clip(image, Rect(1000, 0, 200, 800), 800, 400)!.Value;
        Assert.Equal(200, image.Right - image.Left);
        Assert.Equal(leftWidth, left.Destination.Right - left.Destination.Left);
        Assert.Equal(rightWidth, right.Destination.Right - right.Destination.Left);
        Assert.Equal(0, left.Source.Left);
        Assert.Equal(left.Source.Right, right.Source.Left);
        Assert.Equal(800, right.Source.Right);
        Assert.Equal(leftWidth * 4, left.Source.Right);
    }

    [Fact]
    public void NegativeVerticalAndFourWayIntersectionsUseOneSourceWithoutGapsOrDuplicateFullImages()
    {
        var image = new DragPreviewGeometry(200, 100, 1000, 800, .5, .5).At(-20, -10);
        var monitors = new[] { Rect(-1000, -800, 1000, 800), Rect(0, -800, 1000, 800),
            Rect(-1000, 0, 1000, 800), Rect(0, 0, 1000, 800) };
        var fragments = monitors.Select(m => DragPreviewGeometry.Clip(image, m, 802, 402)!.Value).ToArray();
        Assert.Equal(20000, fragments.Sum(f =>
            (f.Destination.Right - f.Destination.Left) * (f.Destination.Bottom - f.Destination.Top)));
        Assert.Equal(fragments[0].Source.Right, fragments[1].Source.Left);
        Assert.Equal(fragments[2].Source.Right, fragments[3].Source.Left);
        Assert.Equal(fragments[0].Source.Bottom, fragments[2].Source.Top);
        Assert.Equal(fragments[1].Source.Bottom, fragments[3].Source.Top);
        Assert.Equal(802 * 402, fragments.Sum(f =>
            (f.Source.Right - f.Source.Left) * (f.Source.Bottom - f.Source.Top)));
    }

    [Fact]
    public void ReturningToOriginRestoresFullCropAndGapsHaveNoInventedSurface()
    {
        var geometry = new DragPreviewGeometry(201, 101, 1000, 800, .25, .75);
        var origin = Rect(-1000, 0, 1000, 800);
        var other = Rect(50, 100, 500, 500);
        var start = geometry.At(-500, 300);
        Assert.Equal(201, start.Right - start.Left);
        Assert.Equal(101, start.Bottom - start.Top);
        var crop = DragPreviewGeometry.Clip(start, origin, 1001, 501)!.Value.Source;
        Assert.Equal(Rect(0, 0, 1001, 501), crop);
        var middle = geometry.At(20, 200);
        var left = DragPreviewGeometry.Clip(middle, origin, 1001, 501)!.Value;
        var right = DragPreviewGeometry.Clip(middle, other, 1001, 501)!.Value;
        Assert.True(left.Source.Right < right.Source.Left); // The physical gap has no display.
        Assert.False(DragPreviewGeometry.Contains(origin, 20, 200));
        Assert.False(DragPreviewGeometry.Contains(other, 20, 200));
        Assert.Equal(start, geometry.At(-500, 300));
        Assert.Null(DragPreviewGeometry.Clip(start, other, 1001, 501));
        Assert.False(DragPreviewGeometry.Contains(origin, 0, 300));
        Assert.True(DragPreviewGeometry.Contains(other, 50, 300));
    }

    [Fact]
    public void SizeUsesOriginLimitOnceAndGrabPointDoesNotDriftWithIntegerRounding()
    {
        var geometry = new DragPreviewGeometry(2000, 1000, 1000, 800, .2, .8);
        var before = geometry.At(999, 300);
        var after = geometry.At(1000, 300);
        Assert.Equal(700, before.Right - before.Left);
        Assert.Equal(350, before.Bottom - before.Top);
        Assert.Equal(before.Left + 1, after.Left);
        Assert.Equal(before.Right + 1, after.Right);
        Assert.Equal(999, before.Left + 140);
        Assert.Equal(300, before.Top + 280);
    }

    [Fact]
    public void OddSizedGrabCrossingDesktopZeroMovesExactlyOnePhysicalPixel()
    {
        var geometry = new DragPreviewGeometry(201, 101, 1000, 800, .5, .5);
        var a = geometry.At(100, 50);
        var b = geometry.At(101, 51);
        Assert.Equal(a.Left + 1, b.Left);
        Assert.Equal(a.Top + 1, b.Top);
    }

    [Fact]
    public void InvalidOrUnrepresentableSourceIsAnExplicitError()
    {
        Assert.Throws<ArgumentException>(() => new DragPreviewGeometry(0, 100, 1000, 800, .5, .5));
        Assert.Throws<ArgumentException>(() => new DragPreviewGeometry(100, 100, 1000, 800, double.NaN, .5));
        Assert.Throws<ArgumentException>(() => DragPreviewGeometry.Clip(Rect(0, 0, 20, 20), Rect(0, 0, 10, 10), 0, 10));
        Assert.Throws<InvalidOperationException>(() =>
            DragPreviewGeometry.Clip(Rect(0, 0, 100, 100), Rect(0, 0, 1, 1), 1, 1));
    }

    private static PhysicalWindowRect Rect(int x, int y, int width, int height) =>
        new() { Left = x, Top = y, Right = x + width, Bottom = y + height };
}
