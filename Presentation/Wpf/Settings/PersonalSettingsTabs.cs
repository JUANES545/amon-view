#if RUST_HYBRID_UI
using System.Windows;
using System.Windows.Controls;

namespace WindowScatter;

// Keep real TabItems, their ItemContainerGenerator and their keyboard/UIA peers.
// Both passes use native placement; WPF still measures localized glyphs and margins.
internal sealed class PersonalSettingsTabs : Panel
{
    private RustSettingsModel.Box[] slots = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement header in InternalChildren) header.Measure(availableSize);
        var extent = Place(availableSize.Width);
        return new Size(extent.Width, extent.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width);
        for (int i = 0; i < slots.Length; i++)
        {
            var box = slots[i];
            InternalChildren[i].Arrange(new Rect(box.X, box.Y, box.Width, box.Height));
        }
        return finalSize;
    }

    private RustSettingsModel.Box Place(double width)
    {
        if (slots.Length != InternalChildren.Count) slots = new RustSettingsModel.Box[InternalChildren.Count];
        for (int i = 0; i < slots.Length; i++)
        {
            Size measured = InternalChildren[i].DesiredSize;
            slots[i].Width = measured.Width;
            slots[i].Height = measured.Height;
        }
        return RustSettingsModel.PlaceTabs(width, slots);
    }
}
#endif
