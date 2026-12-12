namespace WindowScatter;

internal sealed record DesktopCardRequest(PhysicalWindowRect Bounds, (WindowActivationTarget Window, PhysicalWindowRect Rect)[] Sources)
{
    // Missing DWM registrations can retry after invalidation or a changed request. Don't
    // tear down healthy ones every tick, but never cache a surface that registered nothing.
    internal static DesktopCardRequest? AfterRegistration(PhysicalWindowRect bounds,
        (WindowActivationTarget Window, PhysicalWindowRect Rect)[] eligible, int registered) =>
        registered > 0 ? new(bounds, eligible) : null;

    internal bool Matches(PhysicalWindowRect bounds, (WindowActivationTarget Window, PhysicalWindowRect Rect)[] eligible) =>
        Bounds.Equals(bounds) && Sources.AsSpan().SequenceEqual(eligible);
}

internal static class DesktopCardGeometry
{
    internal static PhysicalWindowRect? PixelBounds(double left, double top, double right, double bottom)
    {
        left = Math.Ceiling(left); top = Math.Ceiling(top);
        right = Math.Floor(right); bottom = Math.Floor(bottom);
        if (!(left >= int.MinValue && top >= int.MinValue && right <= int.MaxValue && bottom <= int.MaxValue &&
            right > left && bottom > top && right - left <= int.MaxValue && bottom - top <= int.MaxValue)) return null;
        return new() { Left = (int)left, Top = (int)top, Right = (int)right, Bottom = (int)bottom };
    }

    internal static (WindowActivationTarget Window, PhysicalWindowRect Rect)[] SelectSources(PhysicalWindowRect? aperture,
        int monitorWidth, int monitorHeight, IReadOnlyList<WindowInfo> sources, int limit,
        Func<WindowInfo[], IEnumerable<WindowInfo>> backToFront)
    {
        if (aperture is not { } a || limit <= 0) return [];
        var candidates = sources.Where(w => !w.WasMinimized && w.Handle != 0 && w.Identity.Handle == w.Handle &&
            w.Identity.ThreadId != 0 && w.Identity.ProcessId != 0 &&
            Project(w.OriginalRect, monitorWidth, monitorHeight, a.Right - a.Left, a.Bottom - a.Top).HasValue).ToArray();
        return (candidates.Length > 1 ? backToFront(candidates) : candidates)
            .TakeLast(limit).Select(w => (w.Identity, w.OriginalRect)).ToArray();
    }

    internal static PhysicalWindowRect? Project(PhysicalWindowRect source, int monitorWidth, int monitorHeight,
        int previewWidth, int previewHeight)
    {
        if (monitorWidth <= 0 || monitorHeight <= 0 || previewWidth <= 0 || previewHeight <= 0 ||
            source.Left < 0 || source.Top < 0 || source.Right > monitorWidth || source.Bottom > monitorHeight ||
            source.Left >= source.Right || source.Top >= source.Bottom) return null;

        double scale = Math.Min((double)previewWidth / monitorWidth, (double)previewHeight / monitorHeight);
        double x = (previewWidth - monitorWidth * scale) / 2, y = (previewHeight - monitorHeight * scale) / 2;
        var result = new PhysicalWindowRect
        {
            Left = (int)Math.Ceiling(x + source.Left * scale),
            Top = (int)Math.Ceiling(y + source.Top * scale),
            Right = (int)Math.Floor(x + source.Right * scale),
            Bottom = (int)Math.Floor(y + source.Bottom * scale)
        };
        return result.Right > result.Left && result.Bottom > result.Top ? result : null;
    }
}
