using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WindowScatter;
using Xunit;

public class PreviewAnimationTests
{
    [Fact]
    public void HiddenKeepAliveSleepsUntilTheUiPublishesVisibleTargetsAndStopsWhileParked() => RunSta(() =>
    {
        var thumb = Thumb();
        thumb.ClickBorder = new Border { Visibility = Visibility.Hidden };
        using var flushed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var manager = new WindowAnimationManager([thumb], () => { flushed.Set(); release.Wait(2000); return 0; });
        try
        {
            manager.StartKeepAlive();
            Assert.False(flushed.Wait(60));
            thumb.ClickBorder.Visibility = Visibility.Visible;
            manager.RefreshKeepAliveTargets();
            Assert.True(flushed.Wait(TimeSpan.FromSeconds(2)));
            thumb.ClickBorder.Visibility = Visibility.Hidden;
            manager.RefreshKeepAliveTargets();
            flushed.Reset();
            release.Set();
            Assert.False(flushed.Wait(60));
        }
        finally { release.Set(); manager.StopKeepAlive(); }
    });

    [Fact]
    public void BackdropOpeningNeverWaitsAndInvalidatedResultsDoNotGetApplied()
    {
        using var release = new ManualResetEventSlim();
        int calls = 0;
        var cache = new BackdropCache<int>(() =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1 && !release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return call;
        });
        cache.Warm();
        try
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1, TimeSpan.FromSeconds(5)));
            Assert.False(cache.TryGet(out _));
            cache.Invalidate();
            cache.Warm();
            Assert.False(cache.TryGet(out _));
        }
        finally { release.Set(); }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            cache.Warm();
            return cache.TryGet(out int value) && value == 2;
        }, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void FailedCompositorFlushStillPacesScatter()
        => RunSta(() =>
        {
            var ticks = new List<long>();
            var manager = new WindowAnimationManager([], () =>
            {
                ticks.Add(System.Diagnostics.Stopwatch.GetTimestamp());
                return unchecked((int)0x80004005);
            });
            manager.SetMotionEnabled(true);
            var frame = new DispatcherFrame();
            manager.OnScatterComplete = () => frame.Continue = false;
            try
            {
                manager.StartScatterAnimation();
                Pump(frame, manager);
                Assert.True(ticks.Count > 1);
                Assert.All(ticks.Zip(ticks.Skip(1)), pair =>
                    Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(pair.First, pair.Second).TotalMilliseconds >= 8));
            }
            finally { manager.StopAllAnimations(); }
        });

    [Fact]
    public void ReducedMotionStillWaitsForEachCompositorBeforeShowingSelectionOutlines()
        => RunSta(() =>
        {
            WindowThumb[] thumbs = [Thumb(), Thumb()];
            foreach (var thumb in thumbs)
            {
                thumb.ClickBorder = new OverviewThumbnail("Document");
                thumb.HighlightBorder = new Border();
            }
            var managers = thumbs.Select(thumb => new ThumbnailManager(new Canvas(), [thumb], IntPtr.Zero,
                _ => { }, _ => { })).ToArray();
            using var releaseSecond = new ManualResetEventSlim();
            var animations = new[]
            {
                new WindowAnimationManager([thumbs[0]], () => { Thread.Sleep(1); return 0; }),
                new WindowAnimationManager([thumbs[1]], () => { releaseSecond.Wait(TimeSpan.FromSeconds(5)); return 0; })
            };
            var frame = new DispatcherFrame();
            var group = new OverviewReturnGroup(2, () => true, () =>
            {
                for (int i = 0; i < thumbs.Length; i++)
                    managers[i].CompleteTransition(1, thumbs[i].WindowHandle);
                frame.Continue = false;
            });
            animations[0].OnScatterComplete = () =>
            {
                group.Returned(0);
                Assert.All(thumbs, thumb => Assert.NotEqual(Visibility.Visible, thumb.HighlightBorder!.Visibility));
                releaseSecond.Set();
            };
            animations[1].OnScatterComplete = () => group.Returned(1);
            try
            {
                for (int i = 0; i < animations.Length; i++)
                {
                    animations[i].SetMotionEnabled(false);
                    managers[i].BeginTransition(animations[i].StartScatterAnimation);
                    managers[i].SetSelectedWindow(thumbs[i].WindowHandle);
                }
                Pump(frame, animations[0]);
                Assert.All(thumbs, thumb => Assert.Equal(Visibility.Visible, thumb.HighlightBorder!.Visibility));
                foreach (var manager in managers) manager.BeginTransition(() => { });
                Assert.All(thumbs, thumb => Assert.NotEqual(Visibility.Visible, thumb.HighlightBorder!.Visibility));
            }
            finally
            {
                releaseSecond.Set();
                foreach (var animation in animations) animation.StopAllAnimations();
            }
        });

    [Fact]
    public void SlowRegistrationBatchDoesNotConsumeTheNewThumbnailFade()
        => RunSta(() =>
        {
            long registration = System.Diagnostics.Stopwatch.Frequency;
            long settled = registration * 2;
            var thumb = Thumb();
            var manager = new WindowAnimationManager([thumb]);
            manager.SetMotionEnabled(true);
            manager.BeginLiveEntry(thumb);
            byte start = manager.ResolveLiveEntryOpacity(thumb, 255, true, registration);
            Assert.InRange(start, 160, 175);
            Assert.Equal(start, manager.ResolveLiveEntryOpacity(thumb, 255, false, settled));
            Assert.InRange(manager.ResolveLiveEntryOpacity(thumb, 255, false, settled + registration * 6 / 100), 230, 245);
            Assert.Equal((byte)255, manager.ResolveLiveEntryOpacity(thumb, 255, false, settled + registration / 5));
            Assert.Equal((byte)72, manager.ResolveLiveEntryOpacity(thumb, 72, true, settled + registration));
        });

    [Fact]
    public void ReducedMotionDoesNotStartLiveEntry()
        => RunSta(() =>
        {
            var thumb = Thumb();
            var manager = new WindowAnimationManager([thumb]);
            manager.SetMotionEnabled(false);
            manager.BeginLiveEntry(thumb);
            Assert.Equal(0L, thumb.LiveEntryStartedAt);

            manager.SetMotionEnabled(true);
            manager.BeginLiveEntry(thumb);
            Assert.NotEqual(0L, thumb.LiveEntryStartedAt);
            manager.SetMotionEnabled(false);
            Assert.Equal((byte)255, manager.ResolveLiveEntryOpacity(thumb, 255, false, 1));
            Assert.Equal(0L, thumb.LiveEntryStartedAt);
        });

    [Fact]
    public void ScatterRemainsBusyUntilDispatcherSynchronizesControls()
        => RunSta(() =>
        {
            var thumb = Thumb();
            thumb.ClickBorder = new OverviewThumbnail("Document");
            thumb.HighlightBorder = new Border();
            thumb.TitleLabel = new TextBlock();
            OverviewCloseInput.Attach(thumb, "Document", () => true, () => { });
            List<WindowThumb> thumbs = [thumb];
            var thumbnails = new ThumbnailManager(new Canvas(), thumbs, IntPtr.Zero, _ => { }, _ => { });
            using var rendered = new ManualResetEventSlim();
            Thread? worker = null;
            var manager = new WindowAnimationManager(thumbs, () =>
            {
                if (worker == null)
                {
                    worker = Thread.CurrentThread;
                    rendered.Set();
                }
                else Thread.Sleep(1);
                return 0;
            });
            manager.SetMotionEnabled(false);
            var frame = new DispatcherFrame();
            bool settled = false;
            manager.OnScatterComplete = () =>
            {
                thumbnails.CompleteTransition(2, thumb.WindowHandle);
                settled = true;
                frame.Continue = false;
            };
            try
            {
                thumbnails.BeginTransition(manager.StartScatterAnimation);
                Assert.True(rendered.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(worker!.Join(TimeSpan.FromSeconds(5)));
                Assert.False(settled);
                Assert.True(manager.IsAnimating);
                Assert.False(thumb.ClickBorder.IsHitTestVisible);
                Assert.Equal(Visibility.Hidden, thumb.CloseButton!.Visibility);

                Pump(frame, manager);
                Assert.True(settled);
                Assert.False(manager.IsAnimating);
                Assert.True(thumb.ClickBorder.IsHitTestVisible);
                Assert.Equal((50d, 100d, 150d, 75d), (Canvas.GetLeft(thumb.ClickBorder),
                    Canvas.GetTop(thumb.ClickBorder), thumb.ClickBorder.Width, thumb.ClickBorder.Height));
                Assert.Equal(Visibility.Visible, thumb.CloseButton.Visibility);
                Assert.True(thumb.CloseButton.IsEnabled);
            }
            finally { manager.StopAllAnimations(); }
        });

    [Fact]
    public void ReleaseAnimationRestoresOriginalSlotWithoutMutatingLayoutAndReportsMissingDwmSource()
        => RunSta(() =>
        {
            var thumb = Thumb();
            var manager = new WindowAnimationManager([thumb]);
            var frame = new DispatcherFrame();
            bool? success = null;
            manager.StartPreviewAnimation(IntPtr.Zero, default, result =>
            {
                success = result;
                frame.Continue = false;
            });
            Pump(frame, manager);
            Assert.False(success);
            Assert.Equal((100d, 200d, 300d, 150d),
                (thumb.CurrentX, thumb.CurrentY, thumb.CurrentWidth, thumb.CurrentHeight));
            Assert.Equal((100d, 200d, 300d, 150d),
                (thumb.TargetX, thumb.TargetY, thumb.TargetWidth, thumb.TargetHeight));
            Assert.Equal((40d, 50d, 1200d, 600d),
                (thumb.StartX, thumb.StartY, thumb.StartWidth, thumb.StartHeight));
        });

    [Fact]
    public void ReleaseDuringExpansionReplacesTrajectoryAndDoesNotRunStaleCompletion()
        => RunSta(() =>
        {
            var thumb = Thumb();
            var manager = new WindowAnimationManager([thumb]);
            bool staleCompletion = false;
            manager.StartPreviewAnimation(thumb.WindowHandle, new(0, 0, 1600, 800), _ => staleCompletion = true);
            var frame = new DispatcherFrame();
            bool released = false;
            manager.StartPreviewAnimation(IntPtr.Zero, default, _ =>
            {
                released = true;
                frame.Continue = false;
            });
            Pump(frame, manager);
            Assert.True(released);
            Assert.False(staleCompletion);
            Assert.Equal(300, thumb.CurrentWidth);
            Assert.Equal(150, thumb.CurrentHeight);
        });

    [Fact]
    public void NavigationWhileHeldReturnsOldPreviewAndExpandsNewSelectionWithoutChangingSlots()
        => RunSta(() =>
        {
            var first = Thumb();
            var second = Thumb();
            second.WindowHandle = new IntPtr(20);
            second.TargetX = 600;
            var manager = new WindowAnimationManager([first, second]);
            bool staleCompletion = false;
            manager.StartPreviewAnimation(first.WindowHandle, new(0, 0, 1600, 800), _ => staleCompletion = true);
            Assert.True(manager.IsPreviewAnimating);
            Assert.False(manager.IsAnimating);
            var frame = new DispatcherFrame();
            manager.StartPreviewAnimation(second.WindowHandle, new(10, 30, 1400, 700), _ => frame.Continue = false);
            Pump(frame, manager);
            Assert.False(staleCompletion);
            Assert.Equal((100d, 200d, 300d, 150d),
                (first.CurrentX, first.CurrentY, first.CurrentWidth, first.CurrentHeight));
            Assert.Equal((10d, 30d, 1400d, 700d),
                (second.CurrentX, second.CurrentY, second.CurrentWidth, second.CurrentHeight));
            Assert.Equal((600d, 200d, 300d, 150d),
                (second.TargetX, second.TargetY, second.TargetWidth, second.TargetHeight));
        });

    [Fact]
    public void ClosingCancelsPreviewAndItsPendingCompletion()
        => RunSta(() =>
        {
            var manager = new WindowAnimationManager([Thumb()]);
            bool completed = false;
            manager.StartPreviewAnimation(new IntPtr(10), new(0, 0, 1600, 800), _ => completed = true);
            manager.StopAllAnimations();
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Pump(frame, manager);
            Assert.False(completed);
            Assert.False(manager.IsPreviewAnimating);
            Assert.False(manager.IsAnimating);
        });

    [Fact]
    public void NativeDesktopHandoffCancelsPreviewHidesIndicatorsAndRunsBeforeAnyDispatcherFrame()
        => RunSta(() =>
        {
            var thumb = Thumb();
            thumb.HighlightBorder = new System.Windows.Controls.Border();
            thumb.TitleLabel = new System.Windows.Controls.TextBlock();
            thumb.ClickBorder = new System.Windows.Controls.Border();
            var controls = new System.Windows.Controls.Canvas();
            var thumbnails = new ThumbnailManager(controls, [thumb], IntPtr.Zero, _ => { }, _ => { });
            thumbnails.SetSelectedWindow(thumb.WindowHandle);
            var manager = new WindowAnimationManager([thumb]);
            bool staleCompletion = false;
            manager.StartPreviewAnimation(thumb.WindowHandle, new(0, 0, 1600, 800), _ => staleCompletion = true);
            var stopped = default(PreviewBounds);
            var desktop = new DesktopToggle();
            bool toggled = false, cleanupQueued = false;
            Assert.True(desktop.CompleteOverviewExit(() =>
            {
                manager.StopAllAnimations();
                stopped = new(thumb.CurrentX, thumb.CurrentY, thumb.CurrentWidth, thumb.CurrentHeight);
                thumbnails.BeginTransition(() => thumbnails.SetPreviewAnimating(true));
            }, () => controls.Visibility = System.Windows.Visibility.Hidden, () =>
            {
                Assert.False(manager.IsAnimating);
                Assert.False(manager.IsPreviewAnimating);
                Assert.Equal(stopped, new PreviewBounds(thumb.CurrentX, thumb.CurrentY, thumb.CurrentWidth, thumb.CurrentHeight));
                Assert.Equal(0, thumb.HighlightBorder.Opacity);
                Assert.Equal(0, thumb.TitleLabel.Opacity);
                Assert.False(thumb.ClickBorder.IsHitTestVisible);
                Assert.Equal(System.Windows.Visibility.Hidden, controls.Visibility);
                Assert.False(cleanupQueued);
                toggled = true;
            }, () => cleanupQueued = true));
            Assert.True(toggled);
            Assert.True(cleanupQueued);
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Pump(frame, manager);
            Assert.False(staleCompletion);
            Assert.Equal(stopped, new PreviewBounds(thumb.CurrentX, thumb.CurrentY, thumb.CurrentWidth, thumb.CurrentHeight));
            Assert.Equal((100d, 200d, 300d, 150d), (thumb.TargetX, thumb.TargetY, thumb.TargetWidth, thumb.TargetHeight));
            Assert.Equal((40d, 50d, 1200d, 600d), (thumb.StartX, thumb.StartY, thumb.StartWidth, thumb.StartHeight));
        });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LiveReducedMotionStillCompletesPreviewAtRequestedBounds(bool reduceAnimations, bool systemAnimation)
        => RunSta(() =>
        {
            var thumb = Thumb();
            var manager = new WindowAnimationManager([thumb]);
            manager.SetMotionEnabled(true);
            var frame = new DispatcherFrame();
            manager.StartPreviewAnimation(thumb.WindowHandle, new(10, 30, 1400, 700), _ => frame.Continue = false);
            manager.SetMotionEnabled(new AppSettings { ReduceAnimations = reduceAnimations }.AllowsMotion(systemAnimation));
            Pump(frame, manager);
            Assert.Equal(new PreviewBounds(10, 30, 1400, 700),
                new PreviewBounds(thumb.CurrentX, thumb.CurrentY, thumb.CurrentWidth, thumb.CurrentHeight));
        });

    [Fact]
    public void BlockedPresentationCannotTrapCleanupOrCompleteIntoTheNextGeneration()
        => RunSta(() =>
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var exited = new ManualResetEventSlim();
            int flushes = 0;
            var manager = new WindowAnimationManager([], () =>
            {
                if (Interlocked.Increment(ref flushes) == 1)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                    exited.Set();
                }
                return 0;
            });
            manager.SetMotionEnabled(false);
            bool stale = false, current = false;
            try
            {
                manager.StartPreviewAnimation(IntPtr.Zero, default, _ => stale = true);
                Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
                manager.StopAllAnimations();
                Assert.False(release.IsSet);
                var frame = new DispatcherFrame();
                manager.StartPreviewAnimation(IntPtr.Zero, default, _ =>
                {
                    current = true;
                    frame.Continue = false;
                });
                release.Set();
                Pump(frame, manager);
                Assert.True(current);
                Assert.False(stale);
            }
            finally
            {
                release.Set();
                manager.StopAllAnimations();
                Assert.True(exited.Wait(TimeSpan.FromSeconds(2)));
            }
        });

    private static WindowThumb Thumb() => new()
    {
        WindowHandle = new IntPtr(10),
        StartX = 40, StartY = 50, StartWidth = 1200, StartHeight = 600,
        TargetX = 100, TargetY = 200, TargetWidth = 300, TargetHeight = 150,
        CurrentX = 0, CurrentY = 0, CurrentWidth = 1000, CurrentHeight = 500
    };

    private static void Pump(DispatcherFrame frame, WindowAnimationManager manager)
    {
        bool timedOut = false;
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => { timedOut = true; frame.Continue = false; };
        timeout.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); manager.StopAllAnimations(); }
        Assert.False(timedOut, "Preview completion did not reach the dispatcher.");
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
