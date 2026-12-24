using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using WindowScatter;
using Xunit;

public class DesktopButtonTests
{
    [Fact]
    public unsafe void ShellDisplayNameReadsTheFullUnicodeBufferAndRequiresATerminator()
    {
        TerraFX.Interop.Windows.SHFILEINFOW info = default;
        var buffer = new Span<char>(Environment.Is64BitProcess
            ? (char*)((TerraFX.Interop.Windows.SHFILEINFO64W*)&info)->szDisplayName
            : (char*)((TerraFX.Interop.Windows.SHFILEINFO32W*)&info)->szDisplayName, 260);
        Assert.Null(ExplorerDesktopIcons.DisplayName(&info));
        const string name = "Résumé — 文档 📁";
        name.AsSpan().CopyTo(buffer);
        Assert.Equal(name, ExplorerDesktopIcons.DisplayName(&info));
        buffer.Fill('a');
        Assert.Null(ExplorerDesktopIcons.DisplayName(&info));
        buffer[^1] = '\0';
        Assert.Equal(259, ExplorerDesktopIcons.DisplayName(&info)!.Length);
    }

    [Fact]
    public void NativeDesktopUsesOnlyVerifiedUncoveredGeometryWithoutDrawingAnotherIcon() => RunSta(() =>
    {
        var layer = new DesktopIconLayer { IsHitTestVisible = false };
        var host = new Window { Content = layer, Width = 400, Height = 300, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var map = SyntheticDesktop();
            var monitor = new MonitorHelper.MonitorBounds { Left = -1600, Top = -200, Width = 1600, Height = 900 };
            var icon = map.Items[0] with { NativeBounds = new(-1460, -50, 80, 78) };
            Assert.Equal(0, ExplorerDesktopIcons.MatchBounds(map.Source, map.Items, icon.NativeBounds));
            Assert.Equal(-1, ExplorerDesktopIcons.MatchBounds(map.Source, [icon, icon], icon.NativeBounds));
            layer.Render(map, monitor, 1.5, DesktopIconSurface.Native);
            host.Show();
            host.UpdateLayout();
            Assert.Null(layer.Hit(new(116, 116)));
            map.Items[0] = icon;
            layer.Render(map, monitor, 1.5, DesktopIconSurface.Native);
            layer.Highlight(icon.Id, icon.Id);
            Assert.Empty(layer.Children);
            Assert.Same(icon, layer.Hit(new(116, 116)));
            Assert.Same(icon, layer.Hit(new(116, 140)));
            layer.Exclude([new(100, 100, 32, 32), new(110, 110, 20, 20)]);
            Assert.Null(layer.Hit(new(116, 116)));
            Assert.Same(icon, layer.Hit(new(116, 140)));
            layer.Render(map, monitor, 1.5, DesktopIconSurface.Unavailable);
            Assert.Null(layer.Hit(new(116, 140)));
        }
        finally { host.Close(); }
    });

    [Fact]
    public void DesktopIconLayerUsesTheDrawnImageAndNameOnANegativeScaledDisplay() => RunSta(() =>
    {
        var layer = new DesktopIconLayer { IsHitTestVisible = false };
        var host = new Window { Content = layer, Width = 400, Height = 300, Left = -30000, Top = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var map = SyntheticDesktop();
            layer.Render(map, new() { Left = -1600, Top = -200, Width = 1600, Height = 900 }, 1.5);
            host.Show();
            host.UpdateLayout();
            var item = Assert.Single(map.Items, i => i.Position.X < 0);
            Assert.Single(layer.Children.OfType<Border>());
            Assert.Same(item, layer.Hit(new(130, 116)));
            layer.Highlight(item.Id, item.Id);
            Assert.Same(item, layer.Hit(new(130, 138)));
            Assert.Null(layer.Hit(new(102, 102)));
            layer.Render(null, new(), 1);
            Assert.Null(layer.Hit(new(130, 116)));
        }
        finally { host.Close(); }
    });

    [Fact]
    public void IconMovesUsePhysicalGridAndRefuseStaleOrOccupiedTargets() => RunSta(() =>
    {
        var map = SyntheticDesktop();
        var icon = map.Items[0];
        Win32Interop.RECT work = new() { Left = 0, Top = 0, Right = 1600, Bottom = 860 };
        Assert.Equal(new IconPoint(180, 100), map.Destination(icon, new(1632, 154), work));
        Assert.Null(map.Destination(icon, new(1540, 150), work));
        Assert.Null(map.Destination(icon, new(1700, 900), work));
        var locked = map with { Source = map.Source with { AutoArrange = true } };
        Assert.Null(locked.Destination(icon, new(1632, 154), work));
        var positions = map.Layout.ToArray();
        Assert.True(map.Matches(map.Source, positions));
        Assert.False(map.Matches(map.Source with { Desktop = Guid.NewGuid() }, positions));
        Assert.False(map.Matches(map.Source with { Process = 50 }, positions));
        positions[0] = new("replacement", icon.Position);
        Assert.False(map.Matches(map.Source, positions));
        var missingImage = map with { Items = [icon] };
        Assert.Null(missingImage.Destination(icon, new(1540, 150), work));
        var unknown = missingImage with { Layout = [map.Layout[0], new("b", null)] };
        Assert.Null(unknown.Destination(icon, new(1632, 154), work));
        Assert.True(unknown.Matches(map.Source, [map.Layout[0], new("b", null)]));
    });

    private static DesktopIconMap SyntheticDesktop()
    {
        var image = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 0, 255 }, 4);
        image.Freeze();
        DesktopIconItem[] items = [new("a", new(-1450, -50), "Item", image), new("b", new(90, 100), "Item", image)];
        return new(new(1, 2, 3, 4, Guid.NewGuid(), new(-1600, -200), new(3200, 1100), new(90, 100), 48,
            true, false, true), items.Select(i => new DesktopIconSlot(i.Id, i.Position)).ToArray(), items);
    }

    private static DesktopRailPlacement Position(VirtualDesktopStrip strip, double width, double bottom, double height = 700, double aspect = 16d / 9)
    {
        var p = strip.Layout(width, height, aspect, strip.FontScale, strip.DesktopCount, strip.HasCreate, bottom, 12, strip.HasPrepend);
        strip.Position(p); strip.Measure(new(width, height));
        return p;
    }
    [Fact]
    public void LostMonitorResetsDwellButNotCooldownAndDoesNotCatchActionErrors() => RunSta(() =>
    {
        int triggers = 0;
        var settings = new AppSettings { HotCornerPosition = "TopLeft", HotCornerDelay = 0 };
        var manager = new HotCornerManager(settings, () => triggers++);
        var bounds = new MonitorHelper.MonitorBounds { Left = -1600, Width = 1600, Height = 900 };
        void Sample() => manager.Sample(-1600, 0, (_, _) => bounds);
        void Unplug() => manager.Sample(-1600, 0, (_, _) => throw new System.ComponentModel.Win32Exception(1461));
        Sample(); Unplug(); Sample();
        Assert.Equal(0, triggers);
        Sample();
        Assert.Equal(1, triggers);
        Unplug(); Sample(); Sample();
        Assert.Equal(1, triggers);
        Assert.Throws<InvalidOperationException>(() => manager.Sample(-1600, 0, (_, _) => throw new InvalidOperationException()));
        var faultyAction = new HotCornerManager(settings, () => throw new System.ComponentModel.Win32Exception(5));
        faultyAction.Sample(-1600, 0, (_, _) => bounds);
        Assert.Throws<System.ComponentModel.Win32Exception>(() => faultyAction.Sample(-1600, 0, (_, _) => bounds));
    });

    [Theory]
    [InlineData("TopLeft", -1600, -100, -1601, -100)]
    [InlineData("TopLeft", -1600, -100, -1600, -101)]
    [InlineData("TopRight", -1, -100, 0, -100)]
    [InlineData("BottomLeft", -1600, 799, -1600, 800)]
    public void PointOutsideNearestMonitorBreaksCornerEntry(string corner, int x, int y, int outsideX, int outsideY) => RunSta(() =>
    {
        int triggers = 0;
        var manager = new HotCornerManager(new AppSettings { HotCornerPosition = corner, HotCornerDelay = 0 }, () => triggers++);
        var bounds = new MonitorHelper.MonitorBounds { Left = -1600, Top = -100, Width = 1600, Height = 900 };
        void Sample(int px, int py) => manager.Sample(px, py, (_, _) => bounds);

        Sample(x, y);
        Sample(outsideX, outsideY);
        Sample(outsideX, outsideY);
        Sample(x, y);
        Assert.Equal(0, triggers);
        Sample(x, y);
        Assert.Equal(1, triggers);
    });

    [Theory]
    [InlineData(2, 0, 1600)]      // Adjacent monitor.
    [InlineData(2, -1600, 1600)]  // Replacement at the same bounds.
    [InlineData(1, -1600, 1440)]  // Same monitor after a resize.
    public void ChangedMonitorContextStartsNewEntryWithoutClearingCooldown(int handle, int left, int width) => RunSta(() =>
    {
        int triggers = 0;
        var manager = new HotCornerManager(new AppSettings { HotCornerPosition = "TopLeft", HotCornerDelay = 0 }, () => triggers++);
        void Sample(int id, int origin, int w) => manager.Sample(origin, 0, (_, _) => new MonitorHelper.MonitorBounds
        {
            Handle = (IntPtr)id, Left = origin, Width = w, Height = 900
        });

        Sample(1, -1600, 1600);
        Sample(handle, left, width);
        Assert.Equal(0, triggers);
        Sample(handle, left, width);
        Assert.Equal(1, triggers);
        Sample(1, -1600, 1600);
        Sample(1, -1600, 1600);
        Assert.Equal(1, triggers);
    });

    [Fact]
    public void WallpaperSharingViolationsAreRetryableButMissingAndDeniedFilesAreTerminal()
    {
        Assert.True(DesktopWallpaperImages.IsTransient(new System.IO.IOException(null, unchecked((int)0x80070020))));
        Assert.False(DesktopWallpaperImages.IsTransient(new System.IO.FileNotFoundException()));
        Assert.False(DesktopWallpaperImages.IsTransient(new System.IO.IOException(null, unchecked((int)0x80070005))));
    }

    [Theory]
    [InlineData(@"C:\Pictures\Desktop.jpg", true)]
    [InlineData(@"D:\Pictures\Desktop.PNG", true)]
    [InlineData(@"\\server\share\Desktop.jpg", false)]
    [InlineData(@"\\?\C:\Pictures\Desktop.jpg", false)]
    [InlineData(@"C:\Pictures\..\Desktop.jpg", false)]
    [InlineData(@"C:\Pictures\Desktop.jpg:payload", false)]
    [InlineData(@"C:\Pictures\Desktop.gif", false)]
    public void DesktopWallpaperRejectsPathsBeforeOpeningFiles(string path, bool candidate)
        => Assert.Equal(candidate, DesktopWallpaperImages.IsCandidatePath(path));

    [Fact]
    public void InertPictureIncludesItsDisabledImageSlotButNotItsEditableCaption() => RunSta(() =>
    {
        var face = new DesktopRailButton("Desktop 1", false, true, false);
        var tile = new DesktopTile(face);
        var p = DesktopRailPlacement.Fit(540, 960, 9d / 16, 13, 17, 3, true, 0, 12, 72);
        tile.Place(p, 13); tile.Measure(new(p.CardWidth,p.CardHeight));
        tile.Arrange(new Rect(0,0,p.CardWidth,p.CardHeight));
        Assert.True(tile.IsInertPicture(new(1, p.ImageHeight / 2)));
        Assert.False(tile.IsInertPicture(new(1, p.CardHeight - 8)));
        var editor = tile.Edit("Original");
        editor.Text = "Unsaved";
        tile.SetPalette(true); tile.SetValidation("Duplicate");
        Assert.Equal(2, editor.BorderThickness.Left);
        Assert.Same(SystemColors.WindowTextBrush, editor.BorderBrush);
        Assert.Equal("Unsaved", editor.Text);
        tile.SetValidation(null);
        Assert.Equal(1, editor.BorderThickness.Left);
        Assert.Same(SystemColors.HighlightBrush, editor.BorderBrush);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReopenedRailNeverPublishesOldDimensionsOrATransientScrollbar(bool canCreate) => RunSta(() =>
    {
        var host = new Canvas();
        using var source = new System.Windows.Interop.HwndSource(new("Synthetic rail lifecycle") { WindowStyle = 0 });
        source.RootVisual = host;
        var strip = new VirtualDesktopStrip();
        host.Children.Add(strip);
        const double width = 1280, height = 480;
        DesktopRailPlacement expected = default;
        int publications = 0, invocations = 0;
        Task Invoke() { invocations++; return Task.CompletedTask; }
        Func<DesktopSnapshot, Task>? create = canCreate ? _ => Invoke() : null;
        var session = new OverviewSession();
        void Check()
        {
            if (!strip.IsVisible) return;
            var scroll = Assert.Single(((DockPanel)strip.Child).Children.OfType<ScrollViewer>());
            Assert.Equal(expected.Width, strip.ActualWidth, 4);
            Assert.Equal(expected.Height, strip.ActualHeight, 4);
            bool overflow = (expected.CardWidth + 4) * strip.DesktopCount > width - 24 - 2 * expected.Padding - (canCreate ? 48 : 0);
            Assert.Equal(overflow, scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible);
            Assert.Equal(overflow, scroll.ScrollableWidth > 0.01);
        }
        strip.IsVisibleChanged += (_, _) => { if (strip.IsVisible) { publications++; Check(); } };
        void Layout()
        {
            host.Measure(new(width, height)); host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout(); Check();
        }
        int openings = 0;
        foreach (int count in new[] { 4, 12, 1, 3, 12, 1 })
        {
            session.Interaction.BeginSession(default);
            Guid[] ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
            var snapshot = new DesktopSnapshot(ids, ids[^1], "fixture");
            expected = strip.Layout(width, height, width / height, 13, count, canCreate, 0, 12);
            strip.Render(snapshot, false, (_, _) => Invoke(), createDesktop: create);
            Layout(); // The model exists, but its final viewport has not been committed.
            Assert.False(strip.IsVisible);
            strip.Position(expected); Layout();
            Assert.Equal(++openings, publications);
            var tile = (DesktopTile)strip.Cards.Children[count - 1];
            var scroll = Assert.Single(((DockPanel)strip.Child).Children.OfType<ScrollViewer>());
            Assert.InRange(tile.TranslatePoint(new(), scroll).X, -0.01, scroll.ViewportWidth - tile.ActualWidth + .01);
            if (count == 12)
            {
                var first = ((DesktopTile)strip.Cards.Children[0]).Face;
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(UIElementAutomationPeer.CreatePeerForElement(first)!.GetPattern(PatternInterface.Invoke));
                Assert.Throws<ElementNotEnabledException>(invoke.Invoke);
                var plus = ((DockPanel)strip.Child).Children.OfType<Button>().SingleOrDefault();
                double? fixedX = plus?.TranslatePoint(new(), host).X;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120 * count) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                scroll.RaiseEvent(wheel);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(wheel.Handled);
                Assert.Equal(0d, scroll.HorizontalOffset);
                Assert.Equal(fixedX, plus?.TranslatePoint(new(), host).X);
                scroll.ScrollToRightEnd();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            strip.Render(snapshot, false, (_, _) => Invoke(), createDesktop: create);
            strip.Position(expected); Layout();
            Assert.Same(tile, strip.Cards.Children[count - 1]);
            var action = canCreate ? ((DockPanel)strip.Child).Children.OfType<Button>().Single() :
                count > 1 ? ((DesktopTile)strip.Cards.Children[count - 2]).Face : null;
            if (action != null)
                Assert.IsAssignableFrom<IInvokeProvider>(UIElementAutomationPeer.CreatePeerForElement(action)!.GetPattern(PatternInterface.Invoke)).Invoke();
            Assert.True(session.TryBeginClose(null, false, out _));
            strip.Render(null, false);
            var obsolete = strip.Layout(width, height, width / height, 13, 3, canCreate, 0, 12);
            strip.Position(obsolete); Layout(); // The synchronous search-size pass used to resurrect the previous tiles.
            Assert.False(strip.IsVisible);
            Assert.Equal(openings, publications);
        }
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.False(strip.IsVisible);
        Assert.Equal(0, invocations);
    });

    [Theory]
    [InlineData(5120, 1440, 1.25, 0, 1)]
    [InlineData(5120, 1440, 1.25, 0, 3)]
    [InlineData(1920, 720, 1.5, -1920, 3)]
    public void PaintedCardsCenterOnTheirMonitorIndependentlyOfCreation(int pixels, int screenHeight, double dpi,
        int origin, int count) => RunSta(() =>
    {
        var host = new Canvas();
        var strip = new VirtualDesktopStrip();
        host.Children.Add(strip);
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        strip.Render(new(ids, ids[^1], "fixture"), false, createDesktop: _ => Task.CompletedTask);
        double width = pixels / dpi, height = screenHeight / dpi;
        Position(strip, width, 0, height, width / height);
        host.Measure(new(width, height)); host.Arrange(new(0, 0, width, height)); host.UpdateLayout();
        var first = (DesktopTile)strip.Cards.Children[0];
        var last = (DesktopTile)strip.Cards.Children[count - 1];
        double left = first.TranslatePoint(new(), host).X;
        double right = last.TranslatePoint(new(last.ActualWidth, 0), host).X;
        Assert.InRange(Math.Abs(origin + (left + right) * dpi / 2 - (origin + pixels / 2d)), 0, dpi);
        var add = Assert.Single(((DockPanel)strip.Child).Children.OfType<Button>());
        Assert.True(add.TranslatePoint(new(), host).X > right);
    });

    [Fact]
    public void UnknownListReservesOneBandIncludingOverflowWithoutConsumingTheLast180Dip()
    {
        const double width = 1280, height = 480, scrollbar = 17;
        DesktopRailPlacement Fit(int count) => DesktopRailPlacement.Fit(width, height, width / height,
            13, scrollbar, count, true, 0, 12, 84);
        double band = Fit(1).ReserveBand(height, false, scrollbar);
        foreach (int count in new[] { 1, 3, 12 })
        {
            var actual = Fit(count);
            Assert.True(actual.Bottom <= band);
            Assert.Equal(band, actual.ReserveBand(height, false, scrollbar));
        }
        Assert.Equal(WindowLayoutCalculator.ToolbarHeight, Fit(1).ReserveBand(band + 179, false, scrollbar));
        Assert.Equal(band, Fit(1).ReserveBand(band + 180, false, scrollbar));
        Assert.Equal(band, Fit(1).ReserveBand(band + 181, false, scrollbar));
    }

    [Fact]
    public void TwoInformationalDesktopsRevealWithoutScrollableMetricsOrActions() => RunSta(() =>
    {
        var host = new Canvas();
        using var source = new System.Windows.Interop.HwndSource(new("Unassigned Overview fixture") { WindowStyle = 0 });
        source.RootVisual = host;
        var strip = new VirtualDesktopStrip { BeginEdit = () => throw new InvalidOperationException("Read-only editor invoked") };
        host.Children.Add(strip);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        var list = new DesktopSnapshot(ids, ids[1], "verified");
        strip.Render(list, false, labels: ids.ToDictionary(id => id, _ => new DesktopLabel(null, 1, 0)), canRename: false);
        var scroll = Assert.Single(((DockPanel)strip.Child).Children.OfType<ScrollViewer>());
        // A logical scroll client leaves the physical presenter's IScrollInfo empty despite its valid arranged bounds.
        scroll.CanContentScroll = true;
        var placement = strip.Layout(1280, 480, 8d / 3, 13, 2, false, 0, 12);
        Assert.False(strip.IsVisible);
        strip.Position(placement);
        host.Measure(new(1280, 480)); host.Arrange(new Rect(0, 0, 1280, 480)); host.UpdateLayout();
        var viewport = Assert.IsType<ScrollContentPresenter>(scroll.Template.FindName("PART_ScrollContentPresenter", scroll));
        Assert.True(viewport.ActualWidth > 0);
        Assert.Equal(0d, viewport.ViewportWidth);
        Assert.True(strip.IsVisible);
        Assert.Equal(Visibility.Collapsed, scroll.ComputedHorizontalScrollBarVisibility);
        Assert.False(strip.HasCreate);
        Assert.Null(strip.FirstAction);
        var active = (DesktopTile)strip.Cards.Children[1];
        Assert.True(active.Face.IsCurrent);
        Assert.False(active.Face.Actionable);
        Assert.False(active.NameButton.IsEnabled);
        active.NameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(strip.Editing);
        strip.Render(null, false);
        strip.Position(placement);
        Assert.False(strip.IsVisible);
    });

    [Fact]
    public void MembershipRailPaintsOnePlusAndEditsAndInvokesOnlyTheRenderedTargets() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Membership rail fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip { BeginEdit = () => true };
        host.Children.Add(strip);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        var list = new DesktopSnapshot(ids, ids[0], "fixture");
        Guid? changed = null;
        int creates = 0;
        const DesktopCapabilities access = DesktopCapabilities.List | DesktopCapabilities.Switch | DesktopCapabilities.Create;
        void Paint(DesktopCapabilities permissions)
        {
            strip.RenderForOverview(list, permissions, false, (s,id) => { Assert.Same(list,s); changed = id; return Task.CompletedTask; },
                (s,id) => AdjacentDesktopHop.Plan(s,s,id) != null,
                s => { Assert.Same(list,s); creates++; return Task.CompletedTask; }, null,
                ids.ToDictionary(id => id, _ => new DesktopLabel("Name", 1, 0)), DesktopRailButton.Green, null);
            Position(strip, 1280, 0);
            host.Measure(new(1280, 480)); host.Arrange(new Rect(0,0,1280,480)); host.UpdateLayout();
        }
        Paint(access);
        var add = Assert.Single(((DockPanel)strip.Child).Children.OfType<DesktopRailButton>());
        Assert.True(add.IsVisible && add.IsAdd && add.ActualWidth > 0);
        var ink = new DrawingGroup();
        using (var context = ink.Open()) add.DrawFace(context, false, false, false);
        var strokes = ink.Children.OfType<GeometryDrawing>().Select(d => d.Geometry).OfType<LineGeometry>().ToArray();
        Assert.Contains(strokes, l => l.StartPoint.Y == l.EndPoint.Y && l.StartPoint.X < l.EndPoint.X);
        Assert.Contains(strokes, l => l.StartPoint.X == l.EndPoint.X && l.StartPoint.Y < l.EndPoint.Y);
        var tiles = strip.Cards.Children.Cast<DesktopTile>().ToArray();
        Assert.Equal(new[] { false, true }, tiles.Select(t => t.Face.Actionable));
        Assert.All(tiles, t => Assert.Null(t.Tag));
        tiles[0].NameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(ids[0], strip.Editing!.Id);
        strip.CancelEdit();
        tiles[1].Face.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.Equal(ids[1], changed);
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.Equal(1, creates);
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(UIElementAutomationPeer.CreatePeerForElement(add)!.GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        strip.RevokeQueuedInput(); // Deactivation, then return to the same button.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, creates);
        invoke.Invoke();
        Paint(0);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, creates);
        Assert.False(strip.HasCreate);
        Assert.Null(strip.FirstAction);
    });

    [Fact]
    public void FixedLeftAndRightActionsSurroundOnlyTheScrollingCardsAndRejectStaleInvokes() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Rail fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip();
        host.Children.Add(strip);
        var ids = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var snapshot = new DesktopSnapshot(ids, ids[4], "fixture");
        int left = 0, right = 0;
        void Paint(bool enable, bool pending = false)
        {
            var actions = DesktopCapabilities.List | DesktopCapabilities.Create;
            if (enable) actions |= DesktopCapabilities.Prepend;
            strip.RenderForOverview(snapshot, actions, pending, (_, _) => Task.CompletedTask, (_, _) => false,
                _ => { right++; return Task.CompletedTask; }, Guid.Empty, null, DesktopRailButton.Green, null,
                _ => { left++; return Task.CompletedTask; }, pending);
            Position(strip, 320, 0);
            host.Measure(new(320, 700)); host.Arrange(new Rect(0, 0, 320, 700)); host.UpdateLayout();
        }
        Paint(true);
        var rail = (DockPanel)strip.Child;
        var first = Assert.IsType<DesktopRailButton>(strip.FirstAction);
        var last = rail.Children.OfType<DesktopRailButton>().Single(b => DockPanel.GetDock(b) == Dock.Right);
        var scroll = rail.Children.OfType<ScrollViewer>().Single();
        var peer = UIElementAutomationPeer.CreatePeerForElement(first)!;
        Assert.Equal("New desktop at the far left", peer.GetName());
        Assert.True(scroll.ScrollableWidth > 0);
        Assert.True(first.TranslatePoint(new(first.ActualWidth, 0), rail).X <= scroll.TranslatePoint(new(), rail).X);
        Assert.True(scroll.TranslatePoint(new(scroll.ActualWidth, 0), rail).X <= last.TranslatePoint(new(), rail).X);
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        Paint(true, true);
        Assert.True(first.IsWaiting);
        Assert.False(last.IsWaiting);
        Paint(false);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Single(rail.Children.OfType<DesktopRailButton>());
        Assert.Equal((1, 1), (left, right));
    });

    [Fact]
    public void DesktopPictureFocusUsesASolidCueWithoutReplacingTheWallpaper() => RunSta(() =>
    {
        var face = new DesktopRailButton("Desktop 1", false, false, true) { HighContrast = false, PreviewEnabled = true };
        var wallpaper = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
            null, new byte[] { 40, 50, 60, 255 }, 4);
        face.Place(184, 52);
        face.SetWallpaper(wallpaper);
        face.Measure(new(184, 52)); face.Arrange(new(0, 0, 184, 52));
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) face.DrawFace(dc, false, false, true);
        var shapes = drawing.Children.OfType<GeometryDrawing>().ToArray();
        Assert.Contains(shapes, s => s.Brush is ImageBrush image && image.ImageSource == wallpaper);
        Assert.Contains(shapes, s => s.Brush is SolidColorBrush && s.Bounds.Height >= 2 && s.Bounds.Width > 20);
        Assert.DoesNotContain(shapes, s => s.Pen?.DashStyle.Dashes.Count > 0);
        Assert.Contains("unavailable", AutomationProperties.GetHelpText(face));

        face.HighContrast = true;
        face.SetVerified(true, false);
        using (var dc = drawing.Open()) face.DrawFace(dc, false, false, true);
        Assert.True(face.Aperture.IsEmpty);
        Assert.DoesNotContain(drawing.Children.OfType<GeometryDrawing>(), s => s.Brush is ImageBrush);
        Assert.Equal("Preview unavailable", AutomationProperties.GetHelpText(face));
    });

    [Fact]
    public void InsertionUsesOriginalSlotsEvenAsNeighborsSlideAndViewportScrolls()
    {
        for (int source = 0; source < 8; source++)
        for (int i = 0; i < 8; i++)
        {
            double left = 120 * i;
            Assert.Equal(i > source ? i - 1 : i, VirtualDesktopStrip.InsertionIndex(left + 15, 120, 8, source, source));
            Assert.Equal(i < source ? i + 1 : i, VirtualDesktopStrip.InsertionIndex(left + 105, 120, 8, source, source));
        }
        Assert.Equal(0, VirtualDesktopStrip.InsertionIndex(181, 120, 8, 0, 0));
        Assert.Equal(1, VirtualDesktopStrip.InsertionIndex(179, 120, 8, 0, 1));
        Assert.Equal(7, VirtualDesktopStrip.InsertionIndex(720 + 239, 120, 8, 0, 3));
    }

    [Fact]
    public void DragKeepsTheGrabPointThroughScrollingAndCleansUpWithoutSendingAnAction() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Scroll fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip { MotionEnabled = () => false };
        host.Children.Add(strip);
        var ids = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToArray();
        var snapshot = new DesktopSnapshot(ids, ids[0], "long");
        strip.Render(snapshot, false, (_, _) => throw new Exception("Unexpected switch"),
            createDesktop: _ => throw new Exception("Unexpected add"),
            prependDesktop: _ => throw new Exception("Unexpected prepend"),
            closeDesktop: (_, _) => throw new Exception("Unexpected close"),
            reorderDesktop: (_, _, _) => throw new Exception("Unexpected reorder"));
        Position(strip, 600, 0);
        host.Measure(new(600, 700)); host.Arrange(new Rect(0, 0, 600, 700)); host.UpdateLayout();
        var grid = Assert.IsType<Grid>(strip.Child);
        var rail = Assert.IsType<DockPanel>(grid.Children[0]);
        var viewer = Assert.Single(rail.Children.OfType<ScrollViewer>());
        var first = (DesktopTile)strip.Cards.Children[0];
        var edge = viewer.TranslatePoint(new(viewer.ViewportWidth - 3, 30), strip);
        var start = first.Face.TranslatePoint(new(60, 30), strip);
        foreach (bool contrast in new[] { false, true })
        {
            strip.ApplyPalette(contrast);
            strip.PreviewFixture(start, start + new Vector(1, 1));
            Assert.False(first.InHand);
            strip.PreviewFixture(start, edge);
            host.UpdateLayout();
            Assert.True(first.InHand);
            Assert.True(strip.VisiblePreviewBounds().IsEmpty);
            Assert.False(first.CloseButton!.IsVisible);
            Assert.False(((DesktopTile)strip.Cards.Children[1]).RenderTransform.HasAnimatedProperties);
            var line = Assert.IsType<Border>(grid.Children[1]);
            Assert.True(line.IsVisible && line.Width >= 3 && !line.IsHitTestVisible);
            if (contrast) Assert.Same(SystemColors.WindowTextBrush, line.Background);
            double x = first.TranslatePoint(new Point(), strip).X;
            Assert.InRange(Math.Abs(x + first.ActualWidth - edge.X), 0, 3);
            for (int i = 0; i < 60; i++)
            {
                strip.AdvanceFixture();
                host.UpdateLayout();
                Assert.InRange(Math.Abs(first.TranslatePoint(new Point(), strip).X - x), 0, 1.1);
            }
            Assert.True(viewer.HorizontalOffset > 300);
            strip.PreviewFixture(start, new(-2, -2));
            Assert.False(line.IsVisible);
            strip.CancelReorder();
            host.UpdateLayout();
            Assert.Equal(0, viewer.HorizontalOffset);
            Assert.False(first.InHand || strip.ReorderBusy);
            Assert.True(first.CloseButton.IsVisible);
            Assert.Single(grid.Children);
            Assert.All(strip.Cards.Children.Cast<DesktopTile>(), t => Assert.True(t.RenderTransform.Value.IsIdentity));
        }
    });

    [Fact]
    public void ReorderExposesEveryPictureWithoutMakingCurrentOrDistantDesktopsSwitchable() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Reorder fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip { BeginEdit = () => true };
        host.Children.Add(strip);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var snapshot = new DesktopSnapshot(ids, ids[1], "before");
        var labels = ids.ToDictionary(id => id, id => new DesktopLabel(id == ids[1] ? "Work" : null, 1, 0));
        var switched = new List<Guid>();
        int closes = 0;
        void Paint(DesktopSnapshot list, bool pending = false)
        {
            strip.Render(list, pending, (_, id) => { switched.Add(id); return Task.CompletedTask; }, true,
                (_, id) => id == ids[0] || id == ids[2], _ => Task.CompletedTask, pending ? ids[1] : null, labels,
                closeDesktop: (_, _) => { closes++; return Task.CompletedTask; },
                reorderDesktop: (_, _, _) => throw new Exception("Unexpected reorder"), pendingReorder: pending);
            Position(strip, 1280, 0);
            host.Measure(new(1280, 700)); host.Arrange(new Rect(0, 0, 1280, 700)); host.UpdateLayout();
        }
        Paint(snapshot);
        var cards = strip.Cards.Children.Cast<DesktopTile>().ToArray();
        for (int i = 0; i < cards.Length; i++)
        {
            var face = cards[i].Face;
            Assert.True(face.IsEnabled && face.Focusable && face.IsTabStop);
            Assert.Equal(i + 1, AutomationProperties.GetPositionInSet(face));
            Assert.Contains("Shift+F10", AutomationProperties.GetHelpText(face));
            var items = face.ContextMenu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(new[] { "Move left", "Move right" }, items.Select(item => item.Header));
            Assert.Equal(i > 0, items[0].IsEnabled);
            Assert.Equal(i < 3, items[1].IsEnabled);
            if (!face.Actionable) Assert.Null(UIElementAutomationPeer.CreatePeerForElement(face)!.GetPattern(PatternInterface.Invoke));
            face.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Assert.Equal(new[] { ids[0], ids[2] }, switched);
        Assert.Equal(ids[3], strip.DropTarget(cards[3].Face.TranslatePoint(new(60, 30), strip), snapshot));
        cards[1].CloseButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, closes);
        cards[1].NameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Work", strip.Editing!.Input.Text);
        strip.CancelEdit();
        Paint(snapshot, true);
        Assert.Equal("Moving desktop", AutomationProperties.GetItemStatus(cards[1].Face));
        Assert.False(strip.IsEnabled);
        Paint(new([ids[0], ids[2], ids[3], ids[1]], ids[1], "after"));
        Assert.Equal("Work, current desktop", AutomationProperties.GetName(strip.ActiveFace!));
        Assert.Equal("Desktop 2", AutomationProperties.GetName(((DesktopTile)strip.Cards.Children[1]).Face));
        Paint(new([ids[1]], ids[1], "only"));
        Assert.False(strip.HasReorder);
        Assert.Null(strip.ActiveFace!.ContextMenu);
    });

    [Fact]
    public void OnlyAnotherDesktopPictureAcceptsADropEvenWhenItCannotSwitchByClick() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Drop fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip();
        host.Children.Add(strip);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var snapshot = new DesktopSnapshot(ids, ids[0], "fixture");
        strip.Render(snapshot, false, (_, _) => Task.CompletedTask, true, (_, id) => id == ids[1],
            _ => Task.CompletedTask, closeDesktop: (_, _) => Task.CompletedTask);
        Position(strip, 1280, 0);
        host.Measure(new(1280, 700)); host.Arrange(new Rect(0, 0, 1280, 700)); host.UpdateLayout();
        var tiles = strip.Cards.Children.Cast<DesktopTile>().ToArray();
        Point Center(FrameworkElement node) => node.TranslatePoint(new(node.ActualWidth / 2, node.ActualHeight / 2), strip);
        Assert.False(tiles[2].Face.Actionable);
        Assert.Equal(ids[2], strip.DropTarget(Center(tiles[2].Face), snapshot));
        var position = Center(tiles[2].Face);
        strip.SetDropTarget(ids[1]);
        strip.SetDropTarget(ids[2]);
        Assert.Same(tiles[2], Assert.Single(tiles, t => t.IsDropTarget));
        Assert.Equal(position, Center(tiles[2].Face));
        strip.SetDropTarget(null);
        Assert.DoesNotContain(tiles, t => t.IsDropTarget);
        strip.DescribePreviewOptions(true, false);
        Assert.Contains("Settings > Desktop", AutomationProperties.GetHelpText(tiles[2].Face));
        Assert.Null(tiles[2].Face.ToolTip);
        strip.DescribePreviewOptions(true, true);
        Assert.Contains("unavailable", AutomationProperties.GetHelpText(tiles[2].Face));
        tiles[2].Face.SetVerified(true, true);
        Assert.Contains("empty", AutomationProperties.GetHelpText(tiles[2].Face));
        strip.ClearLayouts();
        Assert.False(tiles[2].Face.Verified);
        Assert.Null(strip.DropTarget(Center(tiles[2].NameButton), snapshot));
        Assert.Null(strip.DropTarget(Center(tiles[2].CloseButton!), snapshot));
        Assert.Null(strip.DropTarget(Center(tiles[0].Face), snapshot));
        Assert.Null(strip.DropTarget(Center(tiles[1].Face), snapshot with { }));
        Assert.Null(strip.DropTarget(Center(((DockPanel)strip.Child).Children.OfType<DesktopRailButton>().Single()), snapshot));
    });

    [Theory]
    [InlineData(5120, 1440, 1)]
    [InlineData(1920, 720, 1)]
    [InlineData(1920, 720, 1.5)]
    public void WholeStripHasOnePreviewSizeButOnlyAnotherVerifiedPictureLightsUp(int width, int height, double dpi)
        => RunSta(() =>
        {
            using var source = new System.Windows.Interop.HwndSource(new("Strip geometry") { WindowStyle = 0 });
            var host = new Canvas();
            source.RootVisual = host;
            var strip = new VirtualDesktopStrip();
            host.Children.Add(strip);
            Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
            var snapshot = new DesktopSnapshot(ids, ids[0], "test");
            strip.Render(snapshot, false, (_, _) => throw new Exception(), true, (_, _) => true,
                _ => throw new Exception(), prependDesktop: _ => throw new Exception(),
                closeDesktop: (_, _) => throw new Exception(), reorderDesktop: (_, _, _) => throw new Exception());
            var p = strip.Layout(width / dpi, height / dpi, (double)width / height, strip.FontScale, 2, true, 0, 12, true);
            strip.Position(p);
            host.Measure(new(width / dpi, height / dpi));
            host.Arrange(new Rect(0, 0, width / dpi, height / dpi));
            host.UpdateLayout();
            var tiles = strip.Cards.Children.Cast<DesktopTile>().ToArray();
            Point Center(FrameworkElement e) => e.TranslatePoint(new(e.ActualWidth / 2, e.ActualHeight / 2), strip);
            (bool OverStrip, Guid? Target) Hit(Point point) => DesktopRailDrop.At(point.X, point.Y,
                strip.ActualWidth, strip.ActualHeight, () => snapshot, () => strip.DropTarget(point, snapshot));
            var target = Hit(Center(tiles[1].Face));
            Assert.Equal(ids[1], target.Target);
            var size = strip.UpdateDropPreview(target, false, dpi);
            Assert.True(size.HasValue && size.Value.Width > 0 && size.Value.Height > 0);
            Assert.False(tiles[1].IsDropTarget);
            Assert.Equal(size, strip.UpdateDropPreview(target, true, dpi));
            Assert.True(tiles[1].IsDropTarget);
            var controls = ((DockPanel)((Grid)strip.Child).Children[0]).Children.OfType<DesktopRailButton>().ToArray();
            Assert.Equal(2, controls.Length);
            foreach (var point in new[] { new Point(1, 1), Center(tiles[0].Face), Center(tiles[1].NameButton),
                Center(tiles[1].CloseButton!), Center(controls[0]), Center(controls[1]),
                tiles[0].TranslatePoint(new(tiles[0].ActualWidth + 1, 12), strip) })
            {
                var hit = Hit(point);
                Assert.True(hit.OverStrip);
                Assert.Null(hit.Target);
                Assert.Equal(size, strip.UpdateDropPreview(hit, true, dpi));
                Assert.DoesNotContain(tiles, t => t.IsDropTarget);
            }
            Assert.Null(strip.UpdateDropPreview(Hit(new(2, strip.ActualHeight + 1)), true, dpi));
        });

    [Fact]
    public void CloseIsIndependentOfThePictureAndCannotOutliveItsCardOrAliasEdit() => RunSta(() =>
    {
        using var source = new System.Windows.Interop.HwndSource(new("Close rail fixture") { WindowStyle = 0 });
        var host = new Canvas(); source.RootVisual = host;
        var strip = new VirtualDesktopStrip { BeginEdit = () => true };
        host.Children.Add(strip);
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var snapshot = new DesktopSnapshot(ids, ids[1], "fixture");
        int count = 0;
        const DesktopCapabilities access = DesktopCapabilities.List | DesktopCapabilities.Close | DesktopCapabilities.Switch |
            DesktopCapabilities.Create | DesktopCapabilities.Prepend;
        void Paint(DesktopSnapshot list, DesktopCapabilities caps = access, bool pending = false)
        {
            strip.RenderForOverview(list, caps, pending, (_, _) => throw new Exception("Switched instead of closing"),
                (_, _) => true, _ => throw new Exception("Created instead of closing"), pending ? ids[1] : null,
                ids.ToDictionary(id => id, id => new DesktopLabel(id == ids[1] ? "Work" : "Other", 1, 0)),
                DesktopRailButton.Green, null, _ => throw new Exception("Prepended instead of closing"), false,
                (s, id) => { Assert.Same(snapshot, s); Assert.Equal(ids[1], id); count++; return Task.CompletedTask; }, pending);
            Position(strip, 1280, 0);
            host.Measure(new(1280, 700)); host.Arrange(new Rect(0, 0, 1280, 700)); host.UpdateLayout();
        }
        Paint(snapshot);
        var tiles = strip.Cards.Children.Cast<DesktopTile>().ToArray();
        var close = tiles[1].CloseButton!;
        Assert.True(close.IsTabStop && close.IsHitTestVisible && close.ActualWidth == 28);
        Assert.False(tiles[0].CloseButton!.IsHitTestVisible);
        Assert.Equal(0, tiles[0].CloseButton!.Opacity);
        Assert.Same(close, host.InputHitTest(close.TranslatePoint(new(14, 14), host)));
        Assert.True(close.TranslatePoint(new(28, 28), tiles[1]).Y <= tiles[1].NameButton.TranslatePoint(new(), tiles[1]).Y);
        var peer = UIElementAutomationPeer.CreatePeerForElement(close)!;
        Assert.Equal("Close desktop: Work", peer.GetName());
        Assert.Contains("Other", peer.GetHelpText());
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, count);
        invoke.Invoke();
        tiles[0].NameButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        strip.Editing!.Input.Text = "Unsaved";
        Assert.All(tiles, t => Assert.False(t.CloseButton!.IsVisible));
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Unsaved", strip.Editing.Input.Text);
        strip.CancelEdit();
        host.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, count);
        invoke.Invoke();
        Paint(snapshot, pending: true);
        Assert.False(close.IsEnabled);
        Assert.False(tiles[1].Face.IsWaiting);
        Assert.Equal("Closing desktop", AutomationProperties.GetItemStatus(close));
        Paint(snapshot, access & ~DesktopCapabilities.Close);
        Assert.All(strip.Cards.Children.Cast<DesktopTile>(), t => Assert.Null(t.CloseButton));
        Assert.True(strip.HasCreate && strip.HasPrepend);
        Paint(new([ids[1]], ids[1], "last"));
        Assert.Null(((DesktopTile)strip.Cards.Children[0]).CloseButton);
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, count);
    });

    [Fact]
    public void FullInventorySearchAndUltrawideAlterTheActualRequiredBand() => RunSta(() =>
    {
        var strip = new VirtualDesktopStrip();
        DesktopRailPlacement Space(double w, double h, int count, double search = 0, double right = 12) =>
            strip.Layout(w, h, w / h, 13, count, true, search, right);
        var initial = Space(1280, 720, 3);
        var full = Space(1280, 720, 12);
        Assert.True(full.Bottom > initial.Bottom);
        Assert.True(full.Top >= 68);
        var searching = Space(1280, 720, 12, 118, 144);
        Assert.True(searching.Top >= 126);
        Assert.True(searching.Bottom > full.Bottom);
        Assert.Equal(initial, Space(1280, 720, 3));
        var wide = Space(2560, 720, 3);
        Assert.True(wide.Bottom < initial.Bottom && wide.ImageHeight < initial.ImageHeight);
        Assert.Equal(32d / 9, wide.ImageWidth / wide.ImageHeight, 5);
    });

    [Fact]
    public void DesktopStripYieldsToVisibleSearchWithoutMovingTheSearchPanel()
        => RunSta(() =>
        {
            Guid id = Guid.NewGuid();
            var strip = new VirtualDesktopStrip();
            Canvas.SetTop(strip, 64);
            strip.Render(new DesktopSnapshot([id], id, "test"), pending: false);

            double searchBottom = WindowLayoutCalculator.ToolbarHeight + VirtualDesktopStrip.SearchMaxHeight;
            var withSearch = Position(strip, 320, searchBottom);
            Assert.Equal(searchBottom + 8, Canvas.GetTop(strip));
            Assert.True(Canvas.GetTop(strip) + strip.DesiredSize.Height < withSearch.Bottom);
            Position(strip, 320, 0);
            Assert.InRange(Canvas.GetTop(strip), 5, 16);
        });

    [Fact]
    public void VirtualDesktopStripsCenterPerDisplayAndShowOneNonActionableActiveDesktop()
        => RunSta(() =>
        {
            Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            var snapshot = new DesktopSnapshot(ids, ids[1], "test");
            var strips = new[] { new VirtualDesktopStrip(), new VirtualDesktopStrip() };
            foreach (var (strip, width) in strips.Zip(new[] { 1440d, 320d }))
            {
                var host = new Canvas();
                host.Children.Add(strip);
                Canvas.SetTop(strip, 64);
                strip.Render(snapshot, pending: false);
                var placed = Position(strip, width, 36);
                host.Measure(new Size(width, 300));
                host.Arrange(new Rect(0, 0, width, 300));
                host.UpdateLayout();
                double left = Canvas.GetLeft(strip);
                Assert.Equal(width, 2 * left + strip.ActualWidth, precision: 0);
                Assert.True(left >= 12);
                Assert.Equal(placed.Top, Canvas.GetTop(strip));
                Assert.Equal(SystemParameters.HighContrast ? SystemColors.WindowColor : SharedBrushes.Graphite.Color,
                    Assert.IsType<SolidColorBrush>(strip.Background).Color);

                var scroll = Assert.Single(Assert.IsType<DockPanel>(strip.Child).Children.OfType<ScrollViewer>());
                Assert.Equal(width < 400 ? Visibility.Visible : Visibility.Collapsed,
                    scroll.ComputedHorizontalScrollBarVisibility);
                Assert.Equal(width < 400, scroll.ScrollableWidth > 0);
                var cards = Assert.IsType<StackPanel>(scroll.Content);
                Assert.Equal(3, cards.Children.Count);
                for (int i = 0; i < cards.Children.Count; i++)
                {
                    var card = Assert.IsType<DesktopTile>(cards.Children[i]);
                    Assert.False(card.Focusable);
                    Assert.Null(card.Tag);
                    var face = card.Face;
                    var peer = UIElementAutomationPeer.CreatePeerForElement(face)!;
                    Assert.Equal(i == 1 ? "Desktop 2, current desktop" : $"Desktop {i + 1}", peer.GetName());
                    Assert.Null(peer.GetPattern(PatternInterface.Invoke));
                    Assert.Equal(i == 1, face.IsCurrent);
                    Assert.False(face.IsEnabled);
                }
            }
        });

    [Fact]
    public void ReservedBandClearsScrolledCardsAndMaximizedWindowAtHighDpi()
        => RunSta(() =>
        {
            const double dpi = 2.25, width = 1920, height = 1200, shelf = 72;
            Assert.True(VirtualDesktopStrip.FitsDisplay(width / dpi, height / dpi));
            Assert.False(VirtualDesktopStrip.FitsDisplay(width / dpi, 300));
            var strip = new VirtualDesktopStrip();
            var ids = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
            strip.Render(new DesktopSnapshot(ids, ids[0], "test"), pending: false);
            double band = Position(strip, width / dpi, WindowLayoutCalculator.ToolbarHeight + VirtualDesktopStrip.SearchMaxHeight, height / dpi, width / height).Bottom;
            strip.Arrange(new Rect(strip.DesiredSize));
            double stripBottom = (Canvas.GetTop(strip) + strip.ActualHeight) * dpi;
            var source = new WindowInfo
            {
                WasMaximized = true, OriginalRect = new() { Right = (int)width, Bottom = (int)height }
            };
            double contentBottom = height - shelf * dpi;
            var calculator = new WindowLayoutCalculator();
            var normal = Assert.Single(calculator.CalculateLayouts([source], width, contentBottom, dpi, "Large"));
            var reserved = Assert.Single(calculator.CalculateLayouts([source], width, contentBottom, dpi, "Large",
                band));
            Assert.True(normal.Y < stripBottom);
            Assert.True(reserved.Y - 5 * dpi > stripBottom);
            Assert.True(reserved.Y + reserved.Height < contentBottom);
            Assert.Equal(0, reserved.Window.OriginalRect.Top);
            Assert.Equal(height, reserved.Window.OriginalRect.Bottom);
            Assert.True(OverviewPreview.Fit(width, height, width, contentBottom,
                band * dpi, dpi).Y > stripBottom);
        });

    [Fact]
    public void MissingSnapshotRemovesAllCardsAndCreationWithoutReservingNoticeSpace()
        => RunSta(() =>
        {
            Guid id = Guid.NewGuid();
            var strip = new VirtualDesktopStrip();
            Canvas.SetTop(strip, 64);
            strip.Render(new DesktopSnapshot([id], id, "test"), pending: false, createDesktop: _ => Task.CompletedTask);
            var formerCards = strip.Cards;
            strip.Render(null, pending: false, createDesktop: _ => Task.CompletedTask);
            Position(strip, 240, 36);
            strip.Measure(new Size(240, 300));
            Assert.Equal(new Size(), strip.DesiredSize);
            Assert.Null(strip.Child);
            Assert.Null(strip.FirstAction);
            Assert.Empty(formerCards.Children);

            Assert.Equal(Visibility.Collapsed, strip.Visibility);
            Position(strip, 240, 110);
            Assert.Equal(64d, Canvas.GetTop(strip));
        });

    [Fact]
    public void VirtualDesktopStripPassesTheDisplayedSnapshotAndDesktopIdOnlyForActionableCards()
        => RunSta(() =>
        {
            Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            var snapshot = new DesktopSnapshot(ids, ids[0], "test");
            var strip = new VirtualDesktopStrip();
            DesktopSnapshot? selected = null;
            Guid target = Guid.Empty;
            strip.Render(snapshot, pending: false, switchDesktop: (displayed, id) =>
            {
                selected = displayed;
                target = id;
                return Task.CompletedTask;
            }, canSwitchTo: (displayed, id) => AdjacentDesktopHop.Plan(displayed, displayed, id) is not null);
            using var source = new System.Windows.Interop.HwndSource(new("Synthetic desktop rail") { WindowStyle = 0 });
            source.RootVisual = strip;
            Position(strip, 1200, 0); strip.Arrange(new Rect(strip.DesiredSize)); strip.UpdateLayout();
            Assert.False(((DesktopTile)strip.Cards.Children[0]).Face.Actionable);
            Assert.False(((DesktopTile)strip.Cards.Children[2]).Face.Actionable);
            var button = ((DesktopTile)strip.Cards.Children[1]).Face;
            var peer = UIElementAutomationPeer.CreatePeerForElement(button)!;
            Assert.Equal("Desktop 2", peer.GetName());
            Assert.NotNull(peer.GetPattern(PatternInterface.Invoke));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Assert.Same(snapshot, selected);
            Assert.Equal(ids[1], target);
            int calls = 0;
            strip.Render(snapshot, pending: true, switchDesktop: (_, _) => { calls++; return Task.CompletedTask; },
                canSwitchTo: (displayed, id) => AdjacentDesktopHop.Plan(displayed, displayed, id) is not null,
                pendingTarget: ids[1]);
            Assert.True(button.IsWaiting);
            Assert.Equal("Desktop 2", AutomationProperties.GetName(button));
            Assert.Equal("Switching desktop", AutomationProperties.GetItemStatus(button));
            Assert.True(((DesktopTile)strip.Cards.Children[0]).Face.IsCurrent);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Assert.Equal(0, calls);
            strip.Render(snapshot with { Active = ids[1] }, pending: false);
            Assert.False(((DesktopTile)strip.Cards.Children[0]).Face.IsCurrent);
            Assert.True(((DesktopTile)strip.Cards.Children[1]).Face.IsCurrent);
        });

    [Fact]
    public void VirtualDesktopCreationIsOneNamedButtonOutsideTheScrollingCards()
        => RunSta(() =>
        {
            Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            var snapshot = new DesktopSnapshot(ids, ids[0], "test");
            var strip = new VirtualDesktopStrip();
            DesktopSnapshot? requested = null;
            Task Create(DesktopSnapshot displayed) { requested = displayed; return Task.CompletedTask; }
            strip.Render(snapshot, pending: false, createDesktop: Create);
            Position(strip, 320, 0);
            strip.Arrange(new Rect(strip.DesiredSize));
            strip.UpdateLayout();
            var rail = Assert.IsType<DockPanel>(strip.Child);
            var add = Assert.Single(rail.Children.OfType<Button>());
            var scroll = Assert.Single(rail.Children.OfType<ScrollViewer>());
            Assert.Equal(Dock.Right, DockPanel.GetDock(add));
            Assert.True(scroll.ScrollableWidth > 0);
            Assert.True(add.ActualWidth >= 44);
            Assert.Equal("New desktop", new ButtonAutomationPeer(add).GetName());
            Assert.Equal(ids.Length, strip.Cards.Children.Count);
            using var source = new System.Windows.Interop.HwndSource(new("Synthetic desktop creation") { WindowStyle = 0 });
            source.RootVisual = strip;
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, add));
            Assert.Same(snapshot, requested);
            strip.Render(snapshot, pending: true, createDesktop: Create, pendingTarget: Guid.Empty);
            Assert.False(add.IsEnabled);
            Assert.Equal("Creating desktop", AutomationProperties.GetItemStatus(add));
            Assert.Equal(ids.Length, strip.Cards.Children.Count);
        });

    [Theory]
    [InlineData(156, true, false, false)]
    [InlineData(120, true, false, false)]
    [InlineData(120, false, true, false)]
    [InlineData(120, false, true, true)]
    [InlineData(120, false, false, false)]
    public void DesktopCaptionGlyphsStayCenteredOnTheFrame(double width, bool current, bool actionable, bool waiting)
        => RunSta(() =>
        {
            var button = new DesktopRailButton("Desktop 12", false, current, actionable);
            var tile = new DesktopTile(button);
            tile.SetName("Desktop 12");
            var p = new DesktopRailPlacement(0, 0, width, 105, width, width - 10, 64, 26, 4, 8);
            tile.Place(p, 13);
            tile.Measure(new(width, 105)); tile.Arrange(new(0, 0, width, p.CardHeight)); tile.UpdateLayout();
            button.SetWaiting(waiting);
            static IEnumerable<GlyphRun> Runs(Drawing d) => d switch {
                GlyphRunDrawing glyph => [glyph.GlyphRun],
                DrawingGroup group => group.Children.SelectMany(Runs),
                _ => []
            };
            var caption = (TextBlock)tile.NameButton.Content;
            var runs = Runs(VisualTreeHelper.GetDrawing(caption)!).ToArray();
            var origin = caption.TranslatePoint(new(), tile);
            double left = origin.X + runs.Min(r => r.BaselineOrigin.X), right = origin.X + runs.Max(r => r.BaselineOrigin.X + r.AdvanceWidths.Sum());
            double center = button.TranslatePoint(new(button.ActualWidth / 2, 0), tile).X;
            Assert.InRange(Math.Abs((left + right) / 2 - center), 0, 1);
            Assert.Null(button.ToolTip);
            Assert.Equal("Rename Desktop 12", AutomationProperties.GetName(tile.NameButton));
        });

    [Fact]
    public void DetachedChromeRetainsItsReadableForegroundAndFontWithoutTheOverviewHost()
        => RunSta(() =>
        {
            var host = LoadWindow();
            try
            {
                var chrome = (Canvas)host.FindName("ChromeCanvas");
                ((Canvas)host.Content).Children.Remove(chrome);
                var separateSurface = new Border { Child = chrome };
                separateSurface.Measure(new Size(720, 480));
                separateSurface.Arrange(new Rect(0, 0, 720, 480));
                separateSurface.UpdateLayout();
                var status = (TextBlock)host.FindName("MoveStatus");
                var button = (Button)host.FindName("DesktopButton");
                Assert.Equal(SystemParameters.HighContrast ? SystemColors.WindowTextColor : SharedBrushes.Text.Color,
                    ((SolidColorBrush)status.Foreground).Color);
                Assert.Equal(((SolidColorBrush)status.Foreground).Color, ((SolidColorBrush)button.Foreground).Color);
                Assert.Equal("Segoe UI Variable, Segoe UI", status.FontFamily.Source);
                Assert.Equal(((SolidColorBrush)button.Foreground).Color,
                    ((SolidColorBrush)((System.Windows.Shapes.Path)button.Content).Stroke).Color);
            }
            finally { host.Close(); }
        });

    [Fact]
    public void ActualXamlUsesDecorativeVectorInsideNamedMouseAndAutomationButton()
        => RunSta(() =>
        {
            var host = LoadWindow();
            try
            {
                var button = (Button)host.FindName("DesktopButton");
                var icon = Assert.IsType<System.Windows.Shapes.Path>(button.Content);
                Assert.Equal((44d, 44d), (button.Width, button.Height));
                Assert.Equal((24d, 24d), (icon.Width, icon.Height));
                Assert.False(icon.Focusable);
                Assert.False(icon.IsHitTestVisible);
                Assert.Null(UIElementAutomationPeer.CreatePeerForElement(icon));
                Assert.False(button.Focusable);
                Assert.False(button.IsTabStop);
                Assert.Equal((16d, 16d), (Canvas.GetLeft(button), Canvas.GetTop(button)));
                Assert.Equal("Show desktop; press the activation shortcut again to restore windows.", button.ToolTip);
                var peer = new ButtonAutomationPeer(button);
                Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
                Assert.Equal("Show desktop", peer.GetName());
                Assert.Empty(peer.GetChildren() ?? []);
                button.ApplyTemplate();
                var frame = Assert.IsType<Border>(button.Template.FindName("Frame", button));
                Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(frame.BorderBrush).Color);
            }
            finally { host.Close(); }
        });

    [Fact]
    public void DesktopButtonKeepsNeutralBorderAcrossHoverPressAndLegacyFocusStates()
        => RunSta(() =>
        {
            var host = LoadWindow(controllableButtonStates: true);
            try
            {
                var button = (Button)host.FindName("DesktopButton");
                button.ApplyTemplate();
                var frame = Assert.IsType<Border>(button.Template.FindName("Frame", button));
                foreach (string state in new[] { "Normal", "Hover", "Focus", "Pressed" })
                {
                    button.Tag = state;
                    button.UpdateLayout();
                    Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(frame.BorderBrush).Color);
                    Assert.Equal(new Thickness(2), frame.BorderThickness);
                    Assert.Equal(state == "Hover" ? Color.FromRgb(64, 64, 64) : Color.FromRgb(32, 32, 32),
                        Assert.IsType<SolidColorBrush>(frame.Background).Color);
                }
                Assert.Null(button.FocusVisualStyle);
            }
            finally { host.Close(); }
        });

    [Fact]
    public void DestroyingTheEditorDoesNotTransferItsImeReleaseToAnotherSurface() => RunSta(() =>
    {
        var from = new VirtualDesktopStrip();
        var to = new VirtualDesktopStrip { ImeStroke = from.ImeStroke };
        foreach (var key in new[] { Key.Escape, Key.Return })
        {
            from.ImeStroke.Arm(key);
            from.CancelEdit();
            Assert.True(to.ImeStroke.OwnsRemainder(key, down: true, repeat: true));
            Assert.True(to.ImeStroke.OwnsRemainder(key, down: false, repeat: false));
            Assert.False(to.ImeStroke.OwnsRemainder(key, down: true, repeat: false));
        }
    });

    [Fact]
    public void RailEnterNeedsANewPressAfterFocusLossDisableRemovalOrDeactivation() => RunSta(() =>
    {
        var a = new Button();
        var b = new Button();
        var stroke = new RailEnterStroke();
        foreach (Action interrupt in new Action[] {
            () => a.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, a, b)
                { RoutedEvent = Keyboard.LostKeyboardFocusEvent }),
            () => { a.IsEnabled = false; a.IsEnabled = true; },
            () => a.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, a)),
            stroke.Disarm
        })
        {
            stroke.Arm(a);
            interrupt();
            Assert.True(stroke.IsHeld);
            stroke.Arm(a); // A second nonrepeat down is not a new press.
            Assert.Null(stroke.Take(a));
            stroke.Arm(a);
            Assert.Same(a, stroke.Take(a));
            Assert.Null(stroke.Take(a));
        }
    });

    [Fact]
    public void DesktopActionCannotTakeTabFocusOrSpaceButRetainsAutomationInvoke()
        => RunSta(() =>
        {
            var host = LoadWindow();
            var content = (Canvas)host.FindName("ChromeCanvas");
            var thumbnails = Assert.IsType<OverviewThumbnailCanvas>(host.FindName("ScatterCanvas"));
            Assert.NotNull(UIElementAutomationPeer.CreatePeerForElement(thumbnails).GetPattern(PatternInterface.Selection));
            var button = (OverviewDesktopButton)host.FindName("DesktopButton");
            var session = new OverviewSession();
            session.Interaction.BeginSession(default);
            session.Interaction.RegisterSurface(1);
            session.Interaction.RegisterSurface(3);
            IntPtr foreground = 1;
            bool pending = false, windowDrag = false, fileDrag = false;
            button.ActionGeneration = () => session.DesktopButtonGeneration(foreground, 1, 2,
                session.CanExitToDesktop(false, pending, windowDrag, fileDrag));
            ((Canvas)host.Content).Children.Remove(content);
            var chrome = new OverviewChromeWindow(host, content)
            {
                Topmost = false, ShowActivated = false,
                Left = -32000, Top = -32000, Width = 320, Height = 200
            };
            try
            {
                new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
                chrome.Show();
                chrome.UpdateLayout();
                var peer = UIElementAutomationPeer.CreatePeerForElement(button)!;
                Assert.False(peer.IsKeyboardFocusable());
                Assert.False(button.Focus());
                Assert.False(button.IsKeyboardFocusWithin);
                var toggle = new DesktopToggle();
                int shellCalls = 0;
                button.Click += (_, _) =>
                {
                    if (session.Interaction.TryBeginClose(null, out _))
                        toggle.CompleteOverviewExit(() => { }, () => { }, () => shellCalls++, () => { });
                };
                var source = PresentationSource.FromVisual(button)!;
                void PressSpace()
                {
                    foreach (var routedEvent in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                    {
                        var input = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = routedEvent };
                        button.RaiseEvent(input);
                        Assert.True(input.Handled);
                        Assert.False(button.IsPressed);
                    }
                }
                PressSpace();
                Assert.Equal(0, shellCalls);
                Assert.Equal("Show desktop", peer.GetName());
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
                invoke.Invoke();
                session.Interaction.TryBeginClose(null, out _);
                session.Interaction.BeginSession(default);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(0, shellCalls);
                void Blocked()
                {
                    Assert.False(peer.IsEnabled());
                    Assert.Throws<ElementNotEnabledException>(invoke.Invoke);
                    Assert.Equal(0, shellCalls);
                    Assert.False(toggle.RestorePending);
                    Assert.True(session.Interaction.IsOpen);
                }
                foreground = 3; Blocked(); // Another registered surface is not the origin.
                foreground = 4; Blocked(); foreground = 1;
                invoke.Invoke();
                pending = true;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Blocked(); pending = false;
                windowDrag = true; Blocked(); windowDrag = false;
                fileDrag = true; Blocked(); fileDrag = false;
                invoke.Invoke();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(1, shellCalls);
                Assert.True(toggle.RestorePending);
                PressSpace();
                Assert.Equal(1, shellCalls);
                Assert.NotEqual(new System.Windows.Interop.WindowInteropHelper(chrome).Handle, Win32Interop.GetForegroundWindow());
                Assert.NotEqual(new System.Windows.Interop.WindowInteropHelper(host).Handle, Win32Interop.GetForegroundWindow());
            }
            finally { chrome.Close(); host.Close(); }
        });

    [Fact]
    public void MoveFeedbackRetainsStatusWithoutADisplaySizedOutlineLayer()
        => RunSta(() =>
        {
            var host = LoadWindow();
            try
            {
                var content = (Canvas)host.FindName("ChromeCanvas");
                var status = (TextBlock)host.FindName("MoveStatus");
                content.Width = 800;
                content.Height = 600;
                foreach (var frame in content.Children.OfType<Border>())
                {
                    frame.Width = 784;
                    frame.Height = 520;
                    frame.Visibility = Visibility.Visible;
                }
                foreach (string message in new[] { "Release to move here", "Display already shows 20 windows", "Move to another display; Esc cancels" })
                {
                    status.Text = message;
                    content.Measure(new Size(800, 600));
                    content.Arrange(new Rect(0, 0, 800, 600));
                    content.UpdateLayout();
                    Assert.Equal(Visibility.Visible, status.Visibility);
                    Assert.DoesNotContain(content.Children.OfType<Border>(), frame =>
                        frame.Visibility == Visibility.Visible && frame.BorderBrush != null &&
                        frame.BorderThickness != new Thickness(0) && frame.ActualWidth > 700 && frame.ActualHeight > 500);
                }
            }
            finally { host.Close(); }
        });

    [Fact]
    public void RegisteredAccessKeyReachesButtonInOwnedSurfaceAndCanBeUnregistered()
        => RunSta(() =>
        {
            var host = LoadWindow();
            var content = (Canvas)host.FindName("ChromeCanvas");
            var button = (OverviewDesktopButton)host.FindName("DesktopButton");
            int? generation = null;
            button.ActionGeneration = () => generation;
            ((Canvas)host.Content).Children.Remove(content);
            var chrome = new OverviewChromeWindow(host, content)
            {
                Topmost = false, ShowActivated = false,
                Left = -32000, Top = -32000, Width = 320, Height = 200
            };
            AccessKeyManager.Register("S", button);
            try
            {
                new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
                chrome.Show();
                chrome.UpdateLayout();
                var source = PresentationSource.FromVisual(button);
                Assert.NotNull(source);
                Assert.True(AccessKeyManager.IsKeyRegistered(source, "S"));
                int clicked = 0;
                button.Click += (_, _) => clicked++;
                AccessKeyManager.ProcessKey(source, "S", false);
                Assert.Equal(0, clicked);
                generation = 1;
                AccessKeyManager.ProcessKey(source, "S", false);
                Assert.Equal(1, clicked);
                var hit = chrome.InputHitTest(new Point(38, 38)) as DependencyObject;
                while (hit != null && hit != button) hit = VisualTreeHelper.GetParent(hit);
                Assert.Same(button, hit);
                AccessKeyManager.Unregister("S", button);
                Assert.False(AccessKeyManager.IsKeyRegistered(source, "S"));
            }
            finally
            {
                AccessKeyManager.Unregister("S", button);
                chrome.Close();
                host.Close();
            }
        });

    [Fact]
    public void IdleSearchDoesNotExposeAHitTargetOrAnAutomationControl()
        => RunSta(() =>
        {
            var host = LoadWindow();
            try
            {
                var field = (TextBox)host.FindName("SearchBox");
                var panel = (StackPanel)host.FindName("SearchPanel");
                var peer = UIElementAutomationPeer.CreatePeerForElement(field);
                Assert.Equal(Visibility.Collapsed, panel.Visibility);
                Assert.Equal(0, panel.Opacity);
                Assert.False(field.IsHitTestVisible);
                Assert.False(peer.IsControlElement());
                Assert.True(peer.IsOffscreen());
                panel.Visibility = Visibility.Visible;
                panel.Opacity = 1;
                panel.IsHitTestVisible = true;
                Assert.True(field.IsHitTestVisible);
                Assert.Equal("Search windows by title or application", peer.GetName());
                var status = (TextBlock)host.FindName("SearchStatusText");
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                Assert.False(status.IsHitTestVisible);
            }
            finally { host.Close(); }
        });

    [Fact]
    public void IdleChromeHasOnlyDesktopActionAndShowsMoveFeedbackOnlyWhenNeeded()
        => RunSta(() =>
        {
            var host = LoadWindow();
            try
            {
                var content = (Canvas)host.FindName("ChromeCanvas");
                Assert.Null(host.FindName("MoveButton"));
                Assert.Same(host.FindName("DesktopButton"), Assert.Single(content.Children.OfType<Button>()));
                var status = (TextBlock)host.FindName("MoveStatus");
                Assert.Empty(status.Text);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                Assert.False(status.Focusable);
                Assert.False(status.IsHitTestVisible);
                Assert.Equal(72, Canvas.GetLeft(status));
                foreach (string feedback in new[] { "Release to move here", "Moving window...", "Window moved", "Some previews unavailable" })
                {
                    status.Text = feedback;
                    Assert.Equal(Visibility.Visible, status.Visibility);
                    status.Text = "";
                    Assert.Equal(Visibility.Collapsed, status.Visibility);
                }
            }
            finally { host.Close(); }
        });

    [Theory]
    [InlineData(Key.Apps, Key.None, ModifierKeys.None, true)]
    [InlineData(Key.F10, Key.None, ModifierKeys.Shift, true)]
    [InlineData(Key.System, Key.M, ModifierKeys.Alt, true)]
    [InlineData(Key.M, Key.None, ModifierKeys.Alt, true)]
    [InlineData(Key.M, Key.None, ModifierKeys.None, false)]
    [InlineData(Key.M, Key.None, ModifierKeys.Control, false)]
    [InlineData(Key.System, Key.M, ModifierKeys.Alt | ModifierKeys.Control, false)]
    [InlineData(Key.F10, Key.None, ModifierKeys.None, false)]
    [InlineData(Key.Tab, Key.None, ModifierKeys.None, false)]
    [InlineData(Key.Space, Key.None, ModifierKeys.None, false)]
    public void KeyboardMoveAlternativesWorkWithoutAVisibleOrHiddenButton(Key key, Key systemKey, ModifierKeys modifiers, bool expected)
        => Assert.Equal(expected, OverviewMoveShortcut.Matches(key, systemKey, modifiers));

    private static Window LoadWindow(bool controllableButtonStates = false)
    {
        using var stream = typeof(DesktopButtonTests).Assembly.GetManifestResourceStream("MainWindow.xaml")!;
        var document = XDocument.Load(stream);
        document.Root!.Attribute(XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml"))!.Remove();
        string controlsNamespace = $"clr-namespace:WindowScatter;assembly={typeof(OverviewChromeWindow).Assembly.GetName().Name}";
        foreach (var element in document.Descendants().Where(e => e.Name.NamespaceName == "clr-namespace:WindowScatter"))
            element.Name = XName.Get(element.Name.LocalName, controlsNamespace);
        document.Root.SetAttributeValue(XNamespace.Xmlns + "local", controlsNamespace);
        if (controllableButtonStates)
        {
            // Drive the real template setters without moving the mouse or giving a fixture keyboard focus.
            foreach (var trigger in document.Descendants().Where(e => e.Name.LocalName == "Trigger"))
            {
                string? state = trigger.Attribute("Property")?.Value switch
                {
                    "IsMouseOver" => "Hover", "IsKeyboardFocused" => "Focus", "IsPressed" => "Pressed", _ => null
                };
                if (state == null) continue;
                trigger.SetAttributeValue("Property", "Tag");
                trigger.SetAttributeValue("Value", state);
            }
        }
        foreach (var attribute in document.Descendants().Attributes().Where(a =>
            a.Name.LocalName is "PreviewKeyDown" or "Click" or "MouseLeftButtonDown" or "TextChanged").ToArray())
            attribute.Remove();
        return (Window)XamlReader.Parse(document.ToString());
    }

    private static void RunSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}

namespace WindowScatter
{
    internal partial class VirtualDesktopStrip
    {
        // Exercise WPF geometry without capturing the user's mouse or taking foreground focus.
        internal void PreviewFixture(Point start, Point point)
        {
            var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            press ??= new PicturePress(0, start, new(4, 4), viewport, 0);
            PreviewPicture(press, point);
        }

        internal void AdvanceFixture() => ScrollByTime(press!, TimeSpan.FromSeconds(1d / 60));
    }
}
