#if RUST_HYBRID_UI
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WindowScatter;

public enum PersonalSettingsFace { Frame, Header, Check, Rail, Thumb }

// A decorator, never a focus target or a second automation provider.
public sealed class PersonalSettingsFrame : Border
{
    public static readonly DependencyProperty FaceProperty = DependencyProperty.Register(nameof(Face), typeof(PersonalSettingsFace),
        typeof(PersonalSettingsFrame), new FrameworkPropertyMetadata(PersonalSettingsFace.Frame, FrameworkPropertyMetadataOptions.AffectsRender));
    public PersonalSettingsFace Face { get => (PersonalSettingsFace)GetValue(FaceProperty); set => SetValue(FaceProperty, value); }
    public static readonly DependencyProperty MarkBrushProperty = DependencyProperty.Register(nameof(MarkBrush), typeof(Brush),
        typeof(PersonalSettingsFrame), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? MarkBrush { get => (Brush?)GetValue(MarkBrushProperty); set => SetValue(MarkBrushProperty, value); }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mark
    {
        internal int Kind, Ink;
        internal double X, Y, W, H, Radius, Weight;
    }

    [DllImport(RustOverviewLibrary.Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int amon_settings_face(PersonalSettingsFace face, double width, double height, double radius,
        double edge, int isChecked, Mark* marks, int capacity);

    protected override unsafe void OnRender(DrawingContext dc)
    {
        const int capacity = 4;
        Mark* marks = stackalloc Mark[capacity];
        int count = amon_settings_face(Face, RenderSize.Width, RenderSize.Height, CornerRadius.TopLeft,
            BorderThickness.Bottom, MarkBrush != null ? 1 : 0, marks, capacity);
        if ((uint)count > capacity) throw new InvalidOperationException("Invalid Settings drawing.");
        for (int i = 0; i < count; i++)
        {
            ref readonly var mark = ref marks[i];
            Brush? ink = mark.Ink switch { 0 => Background, 1 => BorderBrush, 2 => MarkBrush,
                _ => throw new InvalidOperationException("Unknown Settings brush.") };
            if (ink == null) continue;
            switch (mark.Kind)
            {
                case 0:
                    dc.DrawRoundedRectangle(ink, null, new(mark.X, mark.Y, mark.W, mark.H), mark.Radius, mark.Radius);
                    break;
                case 1:
                    dc.DrawRoundedRectangle(null, new Pen(ink, mark.Weight), new(mark.X, mark.Y, mark.W, mark.H), mark.Radius, mark.Radius);
                    break;
                case 2:
                    dc.DrawLine(new Pen(ink, mark.Weight), new(mark.X, mark.Y), new(mark.W, mark.H));
                    break;
                default: throw new InvalidOperationException("Unknown Settings drawing instruction.");
            }
        }
    }
}
#endif
