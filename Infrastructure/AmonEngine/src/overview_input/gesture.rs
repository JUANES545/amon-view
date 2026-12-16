use super::Identity;

#[derive(Default, Clone, Copy)]
#[repr(C)]
pub struct Drag {
    target: Identity,
    x: i32,
    y: i32,
    dx: i32,
    dy: i32,
    dragging: i32,
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_press(
    state: &mut Drag,
    target: Identity,
    x: i32,
    y: i32,
    dx: i32,
    dy: i32,
) -> i32 {
    *state = Drag::default();
    if target.handle == 0 || target.thread == 0 || target.process == 0 || dx <= 0 || dy <= 0 {
        return -1;
    }
    *state = Drag {
        target,
        x,
        y,
        dx,
        dy,
        dragging: 0,
    };
    0
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_drag(state: &mut Drag, x: i32, y: i32) -> i32 {
    if state.target.handle != 0
        && (state.x.abs_diff(x) > state.dx as u32 || state.y.abs_diff(y) > state.dy as u32)
    {
        state.dragging = 1;
    }
    state.dragging
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_carry(state: &mut Drag) -> i32 {
    if state.target.handle == 0 {
        return 0;
    }
    state.dragging = 1;
    1
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_release(state: &mut Drag) -> Drag {
    std::mem::take(state)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn carry_promotes_only_a_real_press_without_moving_the_pointer() {
        let mut drag = Drag::default();
        assert_eq!(amon_overview_carry(&mut drag), 0);
        let id = Identity {
            handle: 1,
            thread: 2,
            process: 3,
        };
        assert_eq!(amon_overview_press(&mut drag, id, 10, 20, 4, 4), 0);
        assert_eq!(amon_overview_carry(&mut drag), 1);
        assert_eq!(amon_overview_drag(&mut drag, 10, 20), 1);
        let released = amon_overview_release(&mut drag);
        assert!(released.target == id && released.dragging == 1);
        assert_eq!(amon_overview_carry(&mut drag), 0);
    }

    #[test]
    fn drag_threshold_and_release_keep_identity_then_disarm() {
        let id = Identity {
            handle: 7,
            thread: 8,
            process: 9,
        };
        let mut drag = Drag::default();
        assert_eq!(amon_overview_press(&mut drag, id, i32::MIN, 0, 4, 4), 0);
        assert_eq!(amon_overview_drag(&mut drag, i32::MIN + 4, 0), 0);
        assert_eq!(amon_overview_drag(&mut drag, i32::MAX, 0), 1);
        assert_eq!(amon_overview_drag(&mut drag, i32::MIN, 0), 1);
        assert!(amon_overview_release(&mut drag).target == id);
        assert_eq!(amon_overview_drag(&mut drag, 9, 9), 0);
        assert_eq!(amon_overview_release(&mut drag).target.handle, 0);
    }
}
