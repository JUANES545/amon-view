using System.Windows.Interop;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

public partial class MainWindow
{
    private DesktopSnapshot? dragDesktop;
#if AMON_PRODUCTION
    private DragPreviewSurface? dragSurface;
    private DragPreviewScale? dragScale;
    private POINT dragPointer;
    private bool checkingDrag;
    private bool verifiedDrag;
    private bool dragChecked;
    private DesktopMoveBlock dragBlock;
    private bool pointerKnown;
    private bool dragOverStrip;

    private async Task CheckDragAsync()
    {
        if (checkingDrag) return;
        checkingDrag = true;
        try
        {
            // A new drag can replace the old one while Explorer is busy. Only sample the latest gesture.
            while (!Carrying && drag.IsDragging && dragDesktop is { } snapshot && dragScale is { } gesture && carry is { } press)
            {
                var target = drag.Target;
                // The first highlight must use the same proof that button-up will consume.
                var check = dragChecked && press.Pin.IsCompletedSuccessfully && press.Pin.Result.Source != null
                    ? services.DesktopSwitch.PinAsync(snapshot, target, press.Lifetime.Token) : press.Pin;
                VerifiedDesktopActions.MoveProof proof;
                try { proof = await check.WaitAsync(TimeSpan.FromMilliseconds(600)); }
                catch (OperationCanceledException) when (press.Lifetime.IsCancellationRequested) { continue; }
                catch (TimeoutException) { proof = new(null, DesktopMoveBlock.Busy); }
                if (!ReferenceEquals(gesture, dragScale) || Carrying) continue;
                if (!drag.IsDragging || drag.Target != target || !ReferenceEquals(dragDesktop, snapshot)) return;
                dragBlock = proof.Block;
                if (proof.Source is { } current && (current != press.Pin.Result.Source || !current.Bounds.Equals(press.Bounds)))
                    dragBlock = DesktopMoveBlock.Placement;
                bool allowed = proof.Source != null && dragBlock == DesktopMoveBlock.None;
                if (!dragChecked || allowed != verifiedDrag) TraceShortcut(allowed ? "move-source-ready" : $"move-source-{dragBlock}");
                dragChecked = true;
                verifiedDrag = allowed;
                if (pointerKnown) RenderDragFrame(this, EventArgs.Empty);
                return;
            }
        }
        catch (Exception error)
        {
            verifiedDrag = false;
            dragBlock = DesktopMoveBlock.ShellView;
            if (pointerKnown && drag.IsDragging) RenderDragFrame(this, EventArgs.Empty);
            System.Diagnostics.Trace.TraceWarning($"Drag verification unavailable: {error.GetType().Name}.");
        }
        finally { checkingDrag = false; }
    }
    private System.Windows.Threading.DispatcherTimer? dragTimer;
    private void RenderDrag(bool enabled)
    {
        if (!enabled) { dragTimer?.Stop(); return; }
        if (dragTimer == null)
        {
            dragTimer = new(System.Windows.Threading.DispatcherPriority.Render, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(12) };
            dragTimer.Tick += RenderDragFrame;
        }
        if (!dragTimer.IsEnabled) dragTimer.Start();
    }

    private void RenderDragFrame(object? sender, EventArgs e)
    {
        if (AwaitingCarryFocus) return;
        if (!drag.IsDragging || !scatterInteraction.IsOpen || !scatterInteraction.IsOwnWindow(GetForegroundWindow()))
        { CancelDrag(); return; }
        try { UpdateDragPreview(dragPointer); }
        catch (Exception error) { CancelDrag(); ReportMoveError(error); }
    }
#endif
    private PhysicalWindowRect DragMonitorBounds => new()
    {
        Left = monitor.Left, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom
    };

    private MainWindow? DragDestination(POINT cursor) =>
        views.FirstOrDefault(v => DragPreviewGeometry.Contains(v.DragMonitorBounds, cursor.X, cursor.Y));

    private (WindowActivationTarget Target, bool Dragged, MainWindow Source, MainWindow? Destination) FinishDrag(POINT cursor)
    {
        try
        {
            var source = dragSource ?? throw new InvalidOperationException("The drag source is no longer available.");
            var destination = DragDestination(cursor);
            if (drag.IsDragging)
            {
                (source.dragPreview ?? throw new InvalidOperationException("The drag preview is no longer available.")).ValidateSource();
                if (destination == null)
                    throw new InvalidOperationException("Release over an available display to move the window.");
            }
            var result = drag.Release();
            return (result.Target, result.Dragged, source, destination);
        }
        finally { CancelDrag(); }
    }

    private void StartDragPreview()
    {
        previewKey.Release();
#if AMON_PRODUCTION
        dragScale = new();
#endif
        dragGeometry = new(dragThumb!.TargetWidth, dragThumb.TargetHeight,
#if RUST_OVERVIEW_ENGINE
            dragSource!.monitor.Width, dragSource.monitor.Height, dragGrabX, dragGrabY, views.Count);
#else
            dragSource!.monitor.Width, dragSource.monitor.Height, dragGrabX, dragGrabY);
#endif
        foreach (var view in views)
        {
            view.ResetPreview();
            view.animationManager.StopAllAnimations();
#if AMON_PRODUCTION
            view.dragSurface = new(view.chromeHandle, drag.Target);
            view.dragPreview = new(view.dragSurface.Handle, drag.Target);
#else
            view.dragPreview = new(new WindowInteropHelper(view).Handle, drag.Target);
#endif
            view.thumbnailManager.BeginTransition(() => { });
        }
        if (!dragSource.animationManager.UpdateThumbnailPosition(dragThumb, 72))
            throw new InvalidOperationException("DWM could not mark the dragged thumbnail.");
#if AMON_PRODUCTION
        if (dragDesktop != null && CanChangeDesktop(DesktopCapabilities.Move)) _ = CheckDragAsync();
#endif
    }

    private void UpdateDragPreview(POINT cursor)
    {
        var desktop = VirtualDesktopAt(cursor);
#if RUST_OVERVIEW_ENGINE
        var geometry = dragGeometry!;
        if (views.Count != geometry.Count) throw new InvalidOperationException("The drag display set changed. Try again.");
        double scale = 1;
#if AMON_PRODUCTION
        dragPointer = cursor;
        pointerKnown = true;
        dragOverStrip = desktop.OverStrip;
        var pointed = DragDestination(cursor);
        foreach (var view in views)
        {
            var fit = view.virtualDesktopStrip?.UpdateDropPreview(view == pointed ? desktop : default, verifiedDrag, view.currentDpiScale);
            if (fit.HasValue) scale = Math.Min(.8, geometry.Fit(fit.Value.Width, fit.Value.Height));
        }
        scale = dragScale!.At(System.Diagnostics.Stopwatch.GetElapsedTime(0).TotalMilliseconds, scale, !System.Windows.SystemParameters.HighContrast &&
            settings.AllowsMotion(System.Windows.SystemParameters.ClientAreaAnimation));
        RenderDrag(dragScale.Running);
#endif
        for (int i = 0; i < views.Count; i++)
        {
            var view = views[i];
            geometry.SetSurface(i, view.DragMonitorBounds, view.dragPreview!.ValidatedSourceSize());
        }
        int hit = geometry.Frame(cursor.X, cursor.Y, out var frame, scale);
        var destination = hit < 0 ? null : views[hit];
#else
        var image = dragGeometry!.At(cursor.X, cursor.Y);
        var destination = DragDestination(cursor);
#endif
        for (int i = 0; i < views.Count; i++)
        {
            var view = views[i];
            bool inside = ReferenceEquals(view, destination);
            bool valid = inside && !ReferenceEquals(view, dragSource) && view.enumeratedWindowCount < 20;
            view.MoveStatus.Text = inside && desktop.OverStrip ? desktop.Target.HasValue
                ? "Release to move and follow this window" : "Release to cancel"
                : inside ? ReferenceEquals(view, dragSource)
                ? views.Count > 1 ? "Move to another display; Esc cancels" : "Only this display is shown; Esc cancels" :
                valid ? "Release to move here" : "Display already shows 20 windows" : view.IdleMoveStatus;
#if AMON_PRODUCTION
            if (inside && desktop.Target.HasValue && !verifiedDrag)
                view.MoveStatus.Text = dragBlock != DesktopMoveBlock.None ? MoveNotice(dragBlock) :
                    carry == null ? MoveNotice(DesktopMoveBlock.Selection) : "Checking window...";
            if (Carrying)
            {
                view.DrawCarryOutline(frame);
                if (inside) view.MoveStatus.Text = CarryStatus(cursor);
            }
            view.dragPreview!.ApplyFragment(view.dragSurface!.Place(geometry.FragmentAt(i), view.DragMonitorBounds, view.virtualDesktopStrip));
#elif RUST_OVERVIEW_ENGINE
            view.dragPreview!.ApplyFragment(geometry.FragmentAt(i));
#else
            view.dragPreview!.Update(image, view.DragMonitorBounds);
#endif
        }
    }

    private void CancelDrag()
    {
        bool wasPressed = drag.IsPressed;
#if AMON_PRODUCTION
        EndCarry();
        RenderDrag(false);
        dragScale = null;
        verifiedDrag = false;
        dragChecked = false;
        dragBlock = DesktopMoveBlock.None;
        pointerKnown = false;
        dragOverStrip = false;
#endif
        drag.Cancel();
        dragDesktop = null;
        dragGeometry = null;
        var capture = dragCapture;
        dragCapture = null;
        if (capture?.IsMouseCaptured == true) capture.ReleaseMouseCapture();
        foreach (var view in views.ToArray())
        {
            bool hadGhost = view.dragPreview != null;
            view.dragPreview?.Dispose();
            view.dragPreview = null;
#if AMON_PRODUCTION
            view.dragSurface?.Dispose();
            view.dragSurface = null;
            view.virtualDesktopStrip?.SetDropTarget(null);
#endif
            if ((wasPressed || hadGhost) && view.monitor != null) view.MoveStatus.Text = view.IdleMoveStatus;
            if (hadGhost && scatterInteraction.IsOpen && !isTransitioning && !isClosing && !movingWindow)
            {
                if (dragThumb != null && ReferenceEquals(view, dragSource) && !view.animationManager.UpdateThumbnailPosition(dragThumb))
                    System.Diagnostics.Trace.TraceError("DWM could not restore the source thumbnail after dragging.");
                view.thumbnailManager.SetPreviewAnimating(false);
                view.thumbnailManager.SetSelectedWindow(selectedWindowHandle);
                view.animationManager.StartKeepAlive();
            }
        }
        dragSource = null;
        dragThumb = null;
    }
}
