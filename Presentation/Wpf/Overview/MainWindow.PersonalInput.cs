#if RUST_HYBRID_UI
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Context = WindowScatter.RustOverviewModel.Context;
using Command = WindowScatter.RustOverviewModel.Command;

namespace WindowScatter;

public partial class MainWindow
{
    private void ConfirmPersonalSelection()
    {
        var id = session.Model.Selection;
        if (id.Handle != IntPtr.Zero && AllThumbs().Any(t => t.Identity == id && !t.IsFiltered) &&
            windowActivation.Capture(id.Handle) == id)
            OnWindowClicked(id.Handle);
    }

    private void RoutePersonalKey(KeyEventArgs e, bool down)
    {
        if (views.FirstOrDefault(v => v.virtualDesktopStrip?.HasPicturePress == true)?.virtualDesktopStrip is { } dragging)
        {
            if (down && (e.Key == Key.Escape || e.SystemKey == Key.Escape)) dragging.CancelReorder();
            e.Handled = true;
            return;
        }
        if (services.Desktops.PendingAction is DesktopCapabilities.Move or DesktopCapabilities.Reorder && e.Key != Key.Escape)
        {
            e.Handled = true;
            return;
        }
        if (!coordinator.drag.IsPressed && (RouteAliasKey(e, down) || RouteDesktopIconKey(e, down))) return;
        if (e.SystemKey == Key.Space && !previewKey.IsHeld) return;
        var key = e.Key == Key.System ? e.SystemKey switch
        {
            Key.Return when desktopEnter.IsHeld => Key.Return,
            Key.Escape or Key.M or Key.Apps or Key.F10 or Key.Space => e.SystemKey, _ => Key.None
        } : e.Key;
        var focus = Keyboard.FocusedElement;
        var mods = Keyboard.Modifiers;
#if AMON_PRODUCTION
        // A stroke owned by the physical hook cannot reach WPF. Never replay a passed stroke.
        if (down && coordinator.drag.IsPressed && key is Key.Left or Key.Right &&
            mods == (ModifierKeys.Windows | ModifierKeys.Control))
        {
            coordinator.CancelDrag();
            e.Handled = true;
            return;
        }
#endif
        if (down && !coordinator.drag.IsPressed && (key == Key.Apps || key == Key.F10 && mods == ModifierKeys.Shift) &&
            DesktopActionHasFocus && virtualDesktopStrip?.HasReorder == true)
        {
            if (!e.IsRepeat) virtualDesktopStrip.OpenReorderMenu();
            e.Handled = true;
            return;
        }
        var context = (focus is MenuItem ? Context.Menu : 0) | (DesktopActionHasFocus ? Context.Rail : 0) |
            (focus is OverviewCloseButton ? Context.Close : 0) | (SearchBox.IsKeyboardFocused ? Context.Editor : 0) |
            (coordinator.drag.IsPressed ? Context.Drag : 0) | (composingSearchText ? Context.Composing : 0) |
            (scatterInteraction.IsOpen ? Context.Open : 0) | (isTransitioning ? Context.Transition : 0) |
            (isScatterActive || AnyAnimating || coordinator.movingWindow ? Context.Busy : 0) |
            (e.IsRepeat ? Context.Repeat : 0) | (desktopEnter.IsHeld ? Context.RailEnterHeld : 0) |
            (previewKey.IsHeld ? Context.Held : 0) | (e.Key is Key.ImeProcessed or Key.DeadCharProcessed ? Context.Ime : 0);
        var rail = down && key == Key.F6 && CanChangeDesktop(DesktopCapabilities.List) ? FirstDesktopAction : null;
        if (rail != null) context |= Context.CanRail;
        if (down && key == Key.M && (views.Count > 1 || CanChangeDesktop(DesktopCapabilities.Move))) context |= Context.CanMove;
        var command = session.Model.Key(KeyInterop.VirtualKeyFromKey(key), (uint)mods, context, down);
        switch (command)
        {
            case Command.Pass: return;
            case Command.Consume: break;
            case Command.FocusRail: rail!.Focus(); break;
            case Command.ArmRail: desktopEnter.Arm(FocusedDesktopAction); break;
            case Command.ReleaseRail:
                if (desktopEnter.Take(e.Key == Key.Return ? FocusedDesktopAction : null) is { } button)
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
                break;
            case Command.LeftRail:
            case Command.RightRail: FocusAdjacentDesktopAction(command == Command.LeftRail); break;
            case Command.CancelDrag: coordinator.CancelDrag(); break;
            case Command.ClearSearch: coordinator.UpdateSearch(""); break;
            case Command.MoveMenu: coordinator.ShowMoveMenu(); break;
            case Command.PressPreview:
                if (previewKey.Press(e.IsRepeat) && !coordinator.navigationPending) coordinator.activeView?.ExpandPreview();
                break;
            case Command.ReleasePreview:
                ReleaseHeldPreview();
                break;
            case Command.Navigate: coordinator.Navigate(this, e.Key); break;
            case Command.Dismiss: RequestDismissScatter(); break;
            default: throw new InvalidOperationException($"Unknown overview input command {command}.");
        }
        e.Handled = true;
    }
}
#endif
