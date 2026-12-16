namespace WindowScatter;

internal readonly record struct IconPoint(int X, int Y)
{
    public static IconPoint operator +(IconPoint a, IconPoint b) => new(a.X + b.X, a.Y + b.Y);
    public static IconPoint operator -(IconPoint a, IconPoint b) => new(a.X - b.X, a.Y - b.Y);

    internal IconPoint Snap(IconPoint anchor, IconPoint spacing) => anchor + new IconPoint(
        (int)Math.Round((X - anchor.X) / (double)spacing.X) * spacing.X,
        (int)Math.Round((Y - anchor.Y) / (double)spacing.Y) * spacing.Y);
}

internal enum IconAction { None, Dismiss, Select, Open, Position }

internal sealed class DesktopIconGesture
{
    private sealed record Press(string? Id, IconPoint At, uint Time, IconPoint Threshold);
    private Press? pressed, previous;
    internal bool IsPressed => pressed != null;
    internal bool Dragging { get; private set; }
    internal string? Selected { get; private set; }
    internal string? PressedId => pressed?.Id;
    internal IconPoint Offset(IconPoint cursor) => cursor - pressed!.At;

    internal void Begin(string? id, IconPoint cursor, int timestamp, IconPoint threshold)
    {
        pressed = new(id, cursor, unchecked((uint)timestamp), threshold);
        Dragging = false;
        if (previous?.Id != id) previous = null;
        if (id != null) Selected = id;
    }

    internal void Move(IconPoint cursor)
    {
        if (pressed == null) return;
        var delta = Offset(cursor);
        if (Math.Abs(delta.X) >= pressed.Threshold.X || Math.Abs(delta.Y) >= pressed.Threshold.Y)
            Dragging = true;
    }

    internal IconAction End(IconPoint cursor, string? hit, bool background, bool doubleClick,
        uint milliseconds, IconPoint doubleClickSize)
    {
        if (pressed is not { } press) return IconAction.None;
        Move(cursor);
        var last = previous;
        bool drag = Dragging;
        Cancel();
        if (!background) return IconAction.None;
        if (drag) return press.Id != null && hit == null ? IconAction.Position : IconAction.None;
        if (press.Id != hit) return IconAction.None;
        if (hit == null) return IconAction.Dismiss;
        if (!doubleClick || last != null && last.Id == hit && unchecked(press.Time - last.Time) <= milliseconds &&
            Math.Abs(press.At.X - last.At.X) * 2 <= doubleClickSize.X &&
            Math.Abs(press.At.Y - last.At.Y) * 2 <= doubleClickSize.Y)
            return IconAction.Open;
        previous = press;
        return IconAction.Select;
    }

    internal void Cancel(bool clearSelection = false)
    {
        pressed = previous = null;
        Dragging = false;
        if (clearSelection) Selected = null;
    }
}
