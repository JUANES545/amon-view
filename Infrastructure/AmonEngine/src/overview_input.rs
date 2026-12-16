use crate::{Target, input, select, visual_order};
mod gesture;

#[derive(Clone, Copy, Default, PartialEq, Eq)]
#[repr(C)]
pub struct Identity {
    handle: i64,
    thread: u32,
    process: u32,
}

impl From<&Target> for Identity {
    fn from(t: &Target) -> Self {
        Self {
            handle: t.handle,
            thread: t.thread,
            process: t.process,
        }
    }
}

#[derive(Default)]
pub struct Model {
    selected: Identity,
    query: Vec<u16>,
    tabs: Option<Vec<Identity>>,
    editor: i64,
    ticket: u64,
    pending: bool,
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_create() -> *mut Model {
    Box::into_raw(Box::default())
}

/// # Safety
/// `p` is null or the live allocation transferred to the UI thread's SafeHandle. Release it once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_overview_drop(p: *mut Model) {
    if !p.is_null() {
        drop(unsafe { Box::from_raw(p) });
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_selected(model: &Model) -> Identity {
    model.selected
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_select(model: &mut Model, id: Identity) -> i32 {
    if id != Identity::default() && (id.handle == 0 || id.thread == 0 || id.process == 0) {
        return -1;
    }
    let changed = model.selected != id;
    model.selected = id;
    i32::from(changed)
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_invalidate(model: &mut Model) {
    model.tabs = None;
}

// A returning DWM animation may finish after another selection, monitor change or close.
// Ticket zero is reserved for "not pending"; never let that callback settle the next move.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_navigation_gate(model: &mut Model, op: i32, ticket: u64) -> u64 {
    match op {
        0 => {
            if model.pending {
                model.ticket
            } else {
                0
            }
        }
        1 if !model.pending => {
            model.ticket = model.ticket.wrapping_add(1).max(1);
            model.pending = true;
            model.ticket
        }
        2 if model.pending && ticket == model.ticket => {
            model.pending = false;
            1
        }
        3 => {
            model.pending = false;
            0
        }
        _ => 0,
    }
}

/// # Safety
/// `text` addresses `count` UTF-16 code units for the duration of this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_overview_query(
    model: &mut Model,
    text: *const u16,
    count: i32,
) -> i32 {
    let Some(text) = (unsafe { input(text, count) }) else {
        return -1;
    };
    if model.query == text {
        return 0;
    }
    model.query.clear();
    model.query.extend_from_slice(text);
    model.tabs = None;
    1
}

/// Return an identity-matched index, or -1 for no result.
/// # Safety
/// `matches` addresses `count` initialized identities for the duration of this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_overview_match(
    model: &Model,
    preferred: Identity,
    matches: *const Identity,
    count: i32,
) -> i32 {
    let Some(matches) = (unsafe { input(matches, count) }) else {
        return -2;
    };
    if matches.is_empty() {
        return -1;
    }
    let wanted = if preferred.handle != 0 {
        preferred
    } else {
        model.selected
    };
    matches.iter().position(|&id| id == wanted).unwrap_or(0) as i32
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Display {
    bounds: Target,
    normal: i32,
    content: i32,
    visible: i32,
}
#[derive(Default)]
#[repr(C)]
pub struct Choice {
    id: Identity,
    reveal: i32,
}

fn ordered(targets: &[Target]) -> Result<Vec<usize>, i32> {
    let mut order = vec![0; targets.len()];
    let n = visual_order(targets, &mut order)? as usize;
    Ok(order[..n].iter().map(|&i| i as usize).collect())
}

fn neighbour(targets: &[Target], origin: Identity, dx: i32, dy: i32) -> Identity {
    let start = targets
        .iter()
        .find(|t| Identity::from(*t) == origin)
        .map_or(0, |t| t.handle);
    let handle = select(targets, start, dx, dy);
    targets
        .iter()
        .find(|t| t.handle == handle && t.valid())
        .map_or(Identity::default(), Identity::from)
}

fn navigate(
    model: &mut Model,
    displays: &[Display],
    targets: &[Target],
    active: i64,
    dx: i32,
    dy: i32,
    tab: i32,
) -> Result<Choice, i32> {
    let mut rest = targets;
    let mut parts = Vec::with_capacity(displays.len());
    for d in displays {
        if !d.bounds.valid() {
            return Err(-3);
        }
        fn take<'a>(s: &mut &'a [Target], n: i32) -> Result<&'a [Target], i32> {
            s.split_off(..usize::try_from(n).map_err(|_| -3)?).ok_or(-3)
        }
        parts.push((
            take(&mut rest, d.normal)?,
            take(&mut rest, d.content)?,
            take(&mut rest, d.visible)?,
        ));
    }
    if !rest.is_empty() {
        return Err(-3);
    }
    let display_order = || ordered(&displays.iter().map(|d| d.bounds).collect::<Vec<_>>());
    let choice = |id, reveal| Ok(Choice { id, reveal });
    if tab != 0 {
        if !matches!(tab, -1 | 1) || dx != 0 || dy != 0 {
            return Err(-3);
        }
        if model.tabs.is_none() {
            let mut ids = vec![];
            for i in display_order()? {
                for set in [parts[i].0, parts[i].1] {
                    ids.extend(
                        ordered(set)?
                            .into_iter()
                            .map(|idx| Identity::from(&set[idx])),
                    );
                }
            }
            model.tabs = Some(ids);
        }
        return tab_choice(model, tab);
    }
    if !matches!((dx, dy), (-1 | 1, 0) | (0, -1 | 1)) {
        return Err(-3);
    }
    for (_, content, visible) in &parts {
        if content.iter().any(|t| Identity::from(t) == model.selected) {
            let next = neighbour(content, model.selected, dx, dy);
            if next != model.selected && next.handle != 0 {
                return choice(next, 1);
            }
            if !visible.iter().any(|t| Identity::from(t) == model.selected) {
                return choice(model.selected, 0);
            }
            break;
        }
    }
    let first = displays
        .iter()
        .position(|d| d.bounds.handle == active)
        .ok_or(-3)?;
    let mut visible = vec![];
    for i in std::iter::once(first).chain(display_order()?.into_iter().filter(|&i| i != first)) {
        let (normal, _, shelf) = parts[i];
        visible.extend(ordered(normal)?.into_iter().map(|j| normal[j]));
        visible.extend_from_slice(shelf);
    }
    choice(neighbour(&visible, model.selected, dx, dy), 0)
}

fn tab_choice(model: &Model, tab: i32) -> Result<Choice, i32> {
    let ids = model.tabs.as_ref().ok_or(-3)?;
    if ids.is_empty() {
        return Ok(Choice {
            id: Identity::default(),
            reveal: 1,
        });
    }
    let next = match ids.iter().position(|id| *id == model.selected) {
        Some(i) => (i as i64 + i64::from(tab)).rem_euclid(ids.len() as i64) as usize,
        None if tab > 0 => 0,
        None => ids.len() - 1,
    };
    Ok(Choice {
        id: ids[next],
        reveal: 1,
    })
}

// 1 is a cache miss; only then should the view measure/build a fresh snapshot.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_cached_tab(model: &Model, step: i32, out: &mut Choice) -> i32 {
    if !matches!(step, -1 | 1) {
        return -3;
    }
    if model.tabs.is_none() {
        return 1;
    }
    match tab_choice(model, step) {
        Ok(c) => {
            *out = c;
            0
        }
        Err(e) => e,
    }
}

/// # Safety
/// The two input arrays cover the indicated counts and do not alias `model` or `out`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_overview_navigate(
    model: &mut Model,
    displays: *const Display,
    count: i32,
    targets: *const Target,
    length: i32,
    active: i64,
    dx: i32,
    dy: i32,
    tab: i32,
    out: &mut Choice,
) -> i32 {
    let (Some(displays), Some(targets)) = (unsafe { input(displays, count) }, unsafe {
        input(targets, length)
    }) else {
        return -1;
    };
    match navigate(model, displays, targets, active, dx, dy, tab) {
        Ok(c) => {
            *out = c;
            0
        }
        Err(code) => code,
    }
}

// Raw key values are Win32 virtual keys, not WPF enum values. Other keys stay in the editor.
#[derive(PartialEq, Debug)]
#[repr(i32)]
pub enum Command {
    Pass,
    Consume,
    FocusRail,
    ArmRail,
    ReleaseRail,
    LeftRail,
    RightRail,
    CancelDrag,
    ClearSearch,
    MoveMenu,
    PressPreview,
    ReleasePreview,
    Navigate,
    Dismiss,
}
use Command::*;
const MENU: u32 = 1;
const RAIL: u32 = 2;
const CLOSE: u32 = 4;
const EDITOR: u32 = 8;
const DRAG: u32 = 16;
const COMPOSING: u32 = 32;
const OPEN: u32 = 64;
const TRANSITION: u32 = 128;
const BUSY: u32 = 256;
const CAN_RAIL: u32 = 512;
const CAN_MOVE: u32 = 1024;
const REPEAT: u32 = 2048;
const RAIL_ENTER_HELD: u32 = 4096;
const HELD: u32 = 8192;
const IME: u32 = 16384;

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_key(
    model: &Model,
    key: i32,
    mods: u32,
    flags: u32,
    down: i32,
) -> Command {
    let has = |f| flags & f != 0;
    let searching = !model.query.is_empty();
    if key == 13 && has(RAIL_ENTER_HELD) {
        return if down == 0 { ReleaseRail } else { Consume };
    }
    if down == 0 {
        return if key == 32 && has(HELD) {
            ReleasePreview
        } else {
            Pass
        };
    }
    if key == 32 {
        if has(HELD) {
            return Consume;
        }
        if mods & 1 != 0 {
            return Pass;
        }
    }
    if has(MENU) {
        return Pass;
    }
    if has(DRAG) {
        return if key == 27 && !has(REPEAT) {
            CancelDrag
        } else {
            Consume
        };
    }
    if has(EDITOR) && has(COMPOSING | IME) {
        return Pass;
    }
    if key == 0x75 && mods == 0 && !has(COMPOSING) && has(CAN_RAIL) {
        return FocusRail;
    }
    if has(RAIL) {
        match key {
            13 => return if has(REPEAT) { Consume } else { ArmRail },
            37 => return LeftRail,
            39 => return RightRail,
            9 | 32 => return Pass,
            _ => {}
        }
    }
    if has(CLOSE) && matches!(key, 13 | 32) {
        return Pass;
    }
    if key == 27 && searching && has(OPEN) && !has(TRANSITION) {
        return if has(REPEAT) { Consume } else { ClearSearch };
    }
    if has(OPEN) && !has(TRANSITION | BUSY) {
        match key {
            0x5d => return MoveMenu,
            0x79 if mods & 4 != 0 => return MoveMenu, // Shift+F10
            0x4d if mods == 1 => return if has(CAN_MOVE) { MoveMenu } else { Consume },
            32 if !searching => return PressPreview,
            37..=40 if searching && has(EDITOR) && mods & 6 != 0 => return Pass,
            13 | 9 | 37..=40 => return Navigate,
            _ => {}
        }
    } else if has(EDITOR) && (matches!(key, 13 | 9) || key == 32 && !searching) {
        return Consume;
    }
    if key == 27 && !has(REPEAT) {
        Dismiss
    } else {
        Pass
    }
}

// 0 = unavailable; 1 = ready, invisible but accepts IME; 2 = visible editing surface.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_editor(
    model: &Model,
    surface: i64,
    ready: i32,
    composition: i32,
) -> i32 {
    if ready == 0 || surface == 0 || surface != model.editor {
        0
    } else if !model.query.is_empty() || composition == 2 {
        2
    } else {
        1
    }
}

// UTF-16 preedit belongs to the native text service; only its phase enters the session.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_composition(active: i32, has_preedit: i32) -> i32 {
    if active == 0 {
        0
    } else if has_preedit != 0 {
        2
    } else {
        1
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_preview(held: &mut i32, down: i32, repeat: i32) -> i32 {
    let before = *held;
    if down == 0 {
        *held = 0;
    } else if repeat == 0 {
        *held = 1;
    }
    i32::from(before != *held)
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_focus(model: &mut Model, surface: i64, set: i32) -> i64 {
    if set != 0 {
        model.editor = surface;
    }
    model.editor
}

// Keep a fractional wheel notch proportional to the card width. Scrolling must not change focus.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_pan(offset: f64, maximum: f64, step: f64, notches: f64) -> f64 {
    if ![offset, maximum, step, notches]
        .iter()
        .all(|v| v.is_finite())
        || maximum < 0.0
        || step <= 0.0
    {
        return f64::NAN;
    }
    (offset - step * notches).clamp(0.0, maximum)
}

// Reconcile the selected shelf row with the measured viewport; never steal a manual scroll on hover.
#[unsafe(no_mangle)]
pub extern "C" fn amon_overview_scroll(
    offset: f64,
    viewport: f64,
    extent: f64,
    start: f64,
    end: f64,
) -> f64 {
    if ![offset, viewport, extent, start, end]
        .iter()
        .all(|v| v.is_finite())
        || offset < 0.0
        || viewport < 0.0
        || extent < 0.0
        || end < start
    {
        return f64::NAN;
    }
    let next = if start < offset {
        start
    } else if end - offset > viewport {
        end - viewport
    } else {
        offset
    };
    next.clamp(0.0, (extent - viewport).max(0.0))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rect(handle: i64, x: f64) -> Target {
        Target {
            handle,
            thread: 1,
            process: 2,
            x,
            y: 0.0,
            w: 40.0,
            h: 30.0,
        }
    }

    #[test]
    fn tab_visits_offscreen_items_arrows_keep_scroll_and_reused_handles_arent_selected() {
        let mut model = Model::default();
        let d = Display {
            bounds: rect(99, 0.0),
            normal: 1,
            content: 2,
            visible: 1,
        };
        let a = rect(1, 0.0);
        let b = rect(2, 0.0);
        let c = rect(3, 50.0);
        let items = [a, b, c, b];
        amon_overview_select(&mut model, Identity::from(&b));
        let tab = navigate(&mut model, &[d], &items, 99, 0, 0, 1).unwrap();
        assert_eq!((tab.id.handle, tab.reveal), (3, 1));
        amon_overview_select(&mut model, tab.id);
        let edge = navigate(&mut model, &[d], &items, 99, 1, 0, 0).unwrap();
        assert_eq!((edge.id.handle, edge.reveal), (3, 0));
        amon_overview_select(
            &mut model,
            Identity {
                thread: 4,
                ..tab.id
            },
        );
        assert_eq!(tab_choice(&model, 1).unwrap().id.handle, 1);
        amon_overview_invalidate(&mut model);
        assert!(model.tabs.is_none());
    }

    #[test]
    fn composing_text_keeps_arrows_and_escape_and_drag_never_confirms() {
        let mut model = Model::default();
        let editor = OPEN | EDITOR | COMPOSING;
        assert_eq!(amon_overview_key(&model, 27, 0, editor, 1), Pass);
        assert_eq!(amon_overview_key(&model, 39, 0, editor, 1), Pass);
        assert_eq!(amon_overview_key(&model, 13, 0, OPEN | DRAG, 1), Consume);
        for key in [37, 39] {
            // A desktop stroke that reaches the local router cannot navigate or switch twice.
            assert_eq!(
                amon_overview_key(&model, key, 2 | 8, OPEN | DRAG | RAIL, 1),
                Consume
            );
        }
        assert_eq!(amon_overview_key(&model, 27, 0, OPEN | DRAG, 1), CancelDrag);
        model.query.push(65);
        assert_eq!(
            amon_overview_key(&model, 27, 0, OPEN | EDITOR, 1),
            ClearSearch
        );
        assert_eq!(amon_overview_key(&model, 37, 4, OPEN | EDITOR, 1), Pass);
        assert_eq!(amon_overview_key(&model, 37, 0, OPEN | EDITOR, 1), Navigate);
        assert_eq!(
            amon_overview_key(&model, 13, 0, RAIL | RAIL_ENTER_HELD, 0),
            ReleaseRail
        );
    }

    #[test]
    fn interrupted_rail_enter_cannot_rearm_or_navigate_before_release() {
        let model = Model::default();
        assert_eq!(amon_overview_key(&model, 13, 0, OPEN | RAIL, 1), ArmRail);
        let held = OPEN | RAIL_ENTER_HELD;
        assert_eq!(amon_overview_key(&model, 39, 0, held | RAIL, 1), RightRail);
        assert_eq!(amon_overview_key(&model, 39, 0, held | RAIL, 0), Pass);
        for focus in [0, RAIL, MENU, CLOSE, EDITOR] {
            assert_eq!(amon_overview_key(&model, 13, 0, held | focus, 1), Consume);
        }
        assert_eq!(amon_overview_key(&model, 13, 0, held, 0), ReleaseRail);
        assert_eq!(amon_overview_key(&model, 13, 0, OPEN | RAIL, 1), ArmRail);
        assert_eq!(amon_overview_key(&model, 13, 0, OPEN, 1), Navigate);
    }

    #[test]
    fn focus_belongs_to_one_surface_and_scrolling_clamps_to_content() {
        let mut model = Model::default();
        amon_overview_focus(&mut model, 42, 1);
        assert_eq!(amon_overview_editor(&model, 42, 1, 0), 1);
        assert_eq!(amon_overview_editor(&model, 42, 1, 2), 2);
        assert_eq!(amon_overview_editor(&model, 17, 1, 2), 0);
        assert_eq!(amon_overview_scroll(8.0, 100.0, 250.0, 195.0, 255.0), 150.0);
        assert_eq!(amon_overview_pan(2.0, 124.0, 32.0, -0.5), 18.0);
    }

    #[test]
    fn preview_owns_its_whole_space_stroke_across_focus_changes() {
        let model = Model::default();
        assert_eq!(amon_overview_key(&model, 32, 0, OPEN, 1), PressPreview);
        assert_eq!(
            amon_overview_key(&model, 0x75, 0, OPEN | HELD | CAN_RAIL, 1),
            FocusRail
        );
        assert_eq!(
            amon_overview_key(&model, 0x75, 0, OPEN | HELD | RAIL, 0),
            Pass
        );
        for focus in [RAIL, CLOSE] {
            for repeat in [0, REPEAT] {
                assert_eq!(
                    amon_overview_key(&model, 32, 0, OPEN | HELD | repeat | focus, 1),
                    Consume
                );
            }
            for mods in [0, 1] {
                assert_eq!(
                    amon_overview_key(&model, 32, mods, OPEN | HELD | focus, 0),
                    ReleasePreview
                );
            }
            assert_eq!(amon_overview_key(&model, 32, 0, OPEN | focus, 1), Pass);
            assert_eq!(amon_overview_key(&model, 32, 0, OPEN | focus, 0), Pass);
        }
        assert_eq!(amon_overview_key(&model, 32, 1, OPEN, 1), Pass);
        assert_eq!(amon_overview_key(&model, 32, 1, OPEN, 0), Pass);
        assert_eq!(
            amon_overview_key(&model, 32, 0, OPEN | EDITOR | COMPOSING, 1),
            Pass
        );
        assert_eq!(
            amon_overview_key(&model, 32, 0, OPEN | EDITOR | COMPOSING, 0),
            Pass
        );
    }

    #[test]
    fn late_preview_completion_cannot_claim_a_new_navigation() {
        let mut model = Model::default();
        let first = amon_overview_navigation_gate(&mut model, 1, 0);
        assert_eq!(amon_overview_navigation_gate(&mut model, 1, 0), 0);
        amon_overview_navigation_gate(&mut model, 3, 0);
        let next = amon_overview_navigation_gate(&mut model, 1, 0);
        assert_ne!(first, next);
        assert_eq!(amon_overview_navigation_gate(&mut model, 2, first), 0);
        assert_eq!(amon_overview_navigation_gate(&mut model, 0, 0), next);
        assert_eq!(amon_overview_navigation_gate(&mut model, 2, next), 1);
    }
}
