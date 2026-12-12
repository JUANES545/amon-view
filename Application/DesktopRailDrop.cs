namespace WindowScatter;

internal static class DesktopRailDrop
{
    // Coordinates and extents are local DIPs from the same visible rail. Its entire footprint
    // consumes the drop, even when it exposes no movable desktop (including the status row).
    internal static (bool OverStrip, Guid? Target) At(double x, double y, double width, double height,
        Func<DesktopSnapshot?> canMove, Func<Guid?> hit)
    {
        if (!(x >= 0 && x < width && y >= 0 && y < height)) return default;
        if (canMove() is { } movable && hit() is { } id && id != Guid.Empty && id != movable.Active &&
            Array.IndexOf(movable.Ordered, id) >= 0) return (true, id);
        return (true, null);
    }
}
