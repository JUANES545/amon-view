using System.Globalization;
using System.Text;

namespace WindowScatter;

internal sealed record DesktopLabel(string? Alias, int Scene, long Revision)
{
    internal string Name(int index) => Alias ?? $"Desktop {index + 1}";

    internal static string? Validate(string draft, Guid origin, DesktopSnapshot snapshot,
        IReadOnlyDictionary<Guid, DesktopLabel> labels, out string name)
    {
        var invalid = Normalize(draft, out name);
        if (invalid != null) return invalid;
        for (int i = 0; i < snapshot.Ordered.Length; i++)
        {
            Guid id = snapshot.Ordered[i];
            if (id != origin && string.Equals(name, labels[id].Name(i), StringComparison.OrdinalIgnoreCase))
                return "Another desktop already uses this name.";
        }
        return null;
    }

    internal static bool MatchesEdit(Guid id, DesktopSnapshot displayed, DesktopSnapshot? observed, bool external) =>
        observed != null && observed.Ordered.Contains(id) && (external
            ? observed.Ordered.SequenceEqual(displayed.Ordered) : displayed.Matches(observed));

    internal static bool ConfirmsExternalRead(DesktopSnapshot source, DesktopSnapshot external, DesktopSnapshot? reread,
        DesktopSurfaceLocation location) => reread != null && external.Matches(reread) &&
        (location.Corroborates(external.Active) || !location.CurrentWithoutId && location.Assigned == source.Active);

    internal static string? Normalize(string draft, out string name)
    {
        name = "";
        if (draft.Any(c => char.IsControl(c) || c is '\u007f' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            return "Use a single line without direction overrides.";
        try { name = draft.Trim().Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return "The name contains invalid text."; }
        int length = new StringInfo(name).LengthInTextElements;
        if (length is < 1 or > 40) return "Use a name between 1 and 40 characters.";
        return null;
    }

    internal static int SceneSeed(Guid id)
    {
        uint hash = 2166136261;
        foreach (byte value in id.ToByteArray()) hash = unchecked((hash ^ value) * 16777619);
        return (int)(hash % 6);
    }
}
