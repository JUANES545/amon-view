#if RUST_HYBRID_UI
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace WindowScatter;

internal sealed class RustSelectionFrame : Border
{
    protected override void OnRender(DrawingContext dc) =>
        RustOverviewPaint.Draw(dc, this, OverviewFace.Selection, accent: BorderBrush);
}

internal sealed class RustSearchFrame(OverviewFace face) : Decorator
{
    // Keep the original named TextBox and live region, including their input handlers and automation peers.
    internal static void Install(StackPanel panel, TextBox editor, TextBlock status)
    {
        ((Grid)editor.Parent).Children.Remove(editor);
        ((Border)status.Parent).Child = null;
        panel.Children.Clear();
        editor.Margin = new Thickness(30, 2, 42, 2);
        var field = new RustSearchFrame(OverviewFace.Search) { Child = editor, MinHeight = 48, ClipToBounds = true };
        field.IsKeyboardFocusWithinChanged += (_, _) => field.InvalidateVisual();
        var message = new RustSearchFrame(OverviewFace.SearchStatus) { Child = status, Margin = new Thickness(0, 5, 0, 0), IsHitTestVisible = false };
        message.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = status });
        panel.Children.Add(field);
        panel.Children.Add(message);
    }

    protected override void OnRender(DrawingContext dc) => RustOverviewPaint.Draw(dc, this, face,
        IsKeyboardFocusWithin ? PaintState.Focus : PaintState.None, label: "Esc");

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }
}
#endif
