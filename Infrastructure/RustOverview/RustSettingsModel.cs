#if RUST_HYBRID_UI
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace WindowScatter;

internal static class RustSettingsModel
{
    internal enum WindowAction { Pass, Search, ClearSearch, CancelRecorder, CollapseHelp, Close }
    internal enum RecorderAction { Ignore, Traverse, Cancel, RequireModifier, Record }
    internal enum Gesture { Toggle, LockedToggle, DragBegin, Dimming, DragEnd, DragCancel, Delay }
    internal enum EditAction { Skip, Apply, Restore, RejectDelay, ClearError }
    [Flags] internal enum KeyContext { None = 0, Recording = 1, Search = 2, Filtered = 4, Dropdown = 8, Help = 16 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Box { internal double X, Y, Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct FieldLayout { internal int LabelWidth, HintLeft, SearchLeft, SearchRight, Icon, Hint; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Chrome { internal double Width, Height, MinWidth, MinHeight, Buttons, Band, SearchInset; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Contains(int row, int start, int length);

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int amon_settings_filter(char* query, int length, int rows, Contains contains,
        int* positions, out int active);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int amon_settings_tabs(double width, Box* slots, int count, out Box extent);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_settings_fields(double viewport, double field, out FieldLayout layout);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int amon_settings_chrome(double workWidth, double workHeight, double caption, double border,
        double buttons, double bottom, out Chrome chrome);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern WindowAction amon_settings_window_key(int vk, int modifiers, KeyContext flags);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern RecorderAction amon_settings_record_key(int vk, int down, int chordModifier);
    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern EditAction amon_settings_edit(Gesture gesture, int syncing, double committed, double value, ref int dragging);

    internal static unsafe int[] Filter(string query, string?[] visibleLabels, out bool active, out int matches)
    {
        int[] positions = new int[visibleLabels.Length];
        ExceptionDispatchInfo? failure = null;
        int ContainsTerm(int row, int start, int length)
        {
            try
            {
                return visibleLabels[row] is string label && CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                    label.AsSpan(), query.AsSpan(start, length), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0 ? 1 : 0;
            }
            catch (Exception ex)
            {
                // Never unwind a managed exception through the native callback frame.
                failure = ExceptionDispatchInfo.Capture(ex);
                return -1;
            }
        }
        fixed (char* text = query)
        fixed (int* result = positions)
        {
            matches = amon_settings_filter(text, query.Length, positions.Length, ContainsTerm, result, out int searching);
            failure?.Throw();
            if ((uint)matches > (uint)positions.Length) throw new InvalidOperationException("Invalid Settings filter result.");
            active = searching != 0;
        }
        return positions;
    }

    internal static unsafe Box PlaceTabs(double width, Box[] slots)
    {
        fixed (Box* items = slots)
        {
            if (amon_settings_tabs(width, items, slots.Length, out Box extent) != 0)
                throw new InvalidOperationException("Invalid Settings tab placement.");
            return extent;
        }
    }

    internal static FieldLayout Layout(double viewport, double field)
    {
        if (amon_settings_fields(viewport, field, out FieldLayout layout) != 0)
            throw new InvalidOperationException("Invalid Settings field layout.");
        return layout;
    }

    internal static Chrome PlaceWindow(double width, double height, double caption, double border, double buttons, double bottom)
    {
        if (amon_settings_chrome(width, height, caption, border, buttons, bottom, out Chrome chrome) != 0)
            throw new InvalidOperationException("Invalid Settings caption or work area.");
        return chrome;
    }

    internal static WindowAction WindowKey(int key, int modifiers, KeyContext context) => amon_settings_window_key(key, modifiers, context);
    internal static RecorderAction RecorderKey(int key, bool down, bool hasChordModifier) =>
        amon_settings_record_key(key, down ? 1 : 0, hasChordModifier ? 1 : 0);

    internal static EditAction Edit(Gesture gesture, bool syncing, double committed, double proposed, ref int dragging)
    {
        var action = amon_settings_edit(gesture, syncing ? 1 : 0, committed, proposed, ref dragging);
        if (action is < EditAction.Skip or > EditAction.ClearError)
            throw new InvalidOperationException($"Invalid Settings edit: {gesture}.");
        return action;
    }
}
#endif
