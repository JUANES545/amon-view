use crate::input;
use std::slice;

const INVALID: i32 = -1;

// Keep .NET's exact invariant, accent-insensitive substring comparison. Rust owns
// tokenization and stable row projection, not a second approximation of collation.
type Contains = extern "C" fn(row: i32, offset: i32, length: i32) -> i32;

/// # Safety
/// `query` contains `length` UTF-16 units. `positions` addresses `rows` writable ints;
/// `active` is writable and disjoint. The synchronous callback retains no pointers.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_filter(
    query: *const u16,
    length: i32,
    rows: i32,
    contains: Option<Contains>,
    positions: *mut i32,
    active: *mut i32,
) -> i32 {
    let Some(query) = (unsafe { input(query, length) }) else {
        return INVALID;
    };
    let Some(contains) = contains else {
        return INVALID;
    };
    if active.is_null() || rows < 0 || (rows > 0 && positions.is_null()) {
        return INVALID;
    }
    let whitespace = |unit: u16| char::from_u32(u32::from(unit)).is_some_and(char::is_whitespace);
    let mut terms = Vec::new();
    let mut i = 0;
    while i < query.len() {
        if whitespace(query[i]) {
            i += 1;
            continue;
        }
        let start = i;
        while i < query.len() && !whitespace(query[i]) {
            i += 1;
        }
        terms.push((start as i32, (i - start) as i32));
    }
    unsafe { active.write(i32::from(!terms.is_empty())) };
    let mut count = 0;
    for row in 0..rows {
        let mut matched = !terms.is_empty();
        for &(offset, len) in &terms {
            match contains(row, offset, len) {
                1 => (),
                0 => {
                    matched = false;
                    break;
                }
                _ => return INVALID,
            }
        }
        unsafe {
            positions
                .add(row as usize)
                .write(if matched { count } else { -1 })
        };
        count += i32::from(matched);
    }
    count
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Box2 {
    x: f64,
    y: f64,
    width: f64,
    height: f64,
}

/// # Safety
/// `items` points to `count` writable, measured header slots. `extent` is writable
/// and disjoint. All sizes are DIPs; infinite width means unconstrained measure.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_tabs(
    width: f64,
    items: *mut Box2,
    count: i32,
    extent: *mut Box2,
) -> i32 {
    if count < 0
        || extent.is_null()
        || (count > 0 && items.is_null())
        || width.is_nan()
        || width < 0.
    {
        return INVALID;
    }
    let items = if count == 0 {
        &mut []
    } else {
        unsafe { slice::from_raw_parts_mut(items, count as usize) }
    };
    if !items
        .iter()
        .all(|i| i.width.is_finite() && i.width >= 0. && i.height.is_finite() && i.height >= 0.)
    {
        return INVALID;
    }
    let (mut x, mut y, mut height, mut max_width) = (0_f64, 0_f64, 0_f64, 0_f64);
    let mut start = 0;
    for i in 0..items.len() {
        let next = x + items[i].width;
        // WPF's layout comparison treats rounding noise at a line boundary as equality.
        if i > start
            && next > width
            && next - width >= (next.abs() + width.abs() + 10.) * f64::EPSILON
        {
            for slot in &mut items[start..i] {
                slot.height = height;
            }
            y += height;
            x = 0.;
            height = 0.;
            start = i;
        }
        let slot = &mut items[i];
        slot.x = x;
        slot.y = y;
        x += slot.width;
        height = height.max(slot.height);
        max_width = max_width.max(x);
    }
    for slot in &mut items[start..] {
        slot.height = height;
    }
    unsafe {
        extent.write(Box2 {
            width: max_width,
            height: y + height,
            ..Box2::default()
        })
    };
    0
}

#[repr(C)]
pub struct FieldLayout {
    label_width: i32, // zero = stacked row
    hint_left: i32,
    search_left: i32,
    search_right: i32,
    search_icon: i32,
    search_hint: i32,
}

#[repr(C)]
pub struct Chrome {
    width: f64,
    height: f64,
    min_width: f64,
    min_height: f64,
    buttons: f64,
    band: f64,
    search_inset: f64,
}

/// # Safety
/// `out` is writable. Windows measurements are DIPs; a zero button measurement
/// means that the DWM caption lane has not been measured yet.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_chrome(
    work_w: f64,
    work_h: f64,
    caption: f64,
    border: f64,
    buttons: f64,
    bottom: f64,
    out: *mut Chrome,
) -> i32 {
    if out.is_null()
        || ![work_w, work_h, caption, border, buttons]
            .iter()
            .all(|n| n.is_finite() && *n >= 0.)
        || !bottom.is_finite()
    {
        return INVALID;
    }
    let buttons = 144_f64.max(buttons.ceil() + 8.);
    unsafe {
        out.write(Chrome {
            width: work_w.min(720.),
            height: work_h.min(480.),
            min_width: work_w.min(376_f64.max(2. * buttons + 80.)),
            min_height: work_h.min(384.),
            buttons,
            band: 44_f64.max(caption + border).max(bottom.ceil()),
            search_inset: 5_f64.max(border.ceil() + 1.),
        })
    };
    0
}

/// # Safety
/// `out` is a writable layout. The viewport includes the 20-DIP margin on each side.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_fields(
    viewport: f64,
    field: f64,
    out: *mut FieldLayout,
) -> i32 {
    if out.is_null() || !viewport.is_finite() || !field.is_finite() || viewport < 0. || field < 0. {
        return INVALID;
    }
    let narrow = viewport - 40. < 520.;
    let inset = if field >= 72. { 10 } else { 4 };
    unsafe {
        out.write(FieldLayout {
            label_width: if narrow { 0 } else { 240 },
            hint_left: if narrow { 12 } else { 252 },
            search_left: if field >= 148. { 28 } else { inset },
            search_right: if field >= 208. { 54 } else { inset },
            search_icon: i32::from(field >= 148.),
            search_hint: i32::from(field >= 208.),
        })
    };
    0
}

// Flags: recording, search text/focus, showing filtered rows, open selector, expanded help.
// The host leaves IME-processed keys alone. An expanded search result or recorder gets Escape first.
#[unsafe(no_mangle)]
pub extern "C" fn amon_settings_window_key(vk: i32, modifiers: i32, flags: i32) -> i32 {
    let recording = flags & 1 != 0;
    match vk {
        0x4b if !recording && modifiers == 2 => 1, // WPF ModifierKeys.Control
        0x1b if flags & 12 == 12 => 0,
        0x1b if recording => 3,
        0x1b if flags & 2 != 0 => 2,
        0x1b if flags & 16 != 0 => 4,
        0x1b => 5,
        _ => 0,
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_settings_record_key(vk: i32, down: i32, chord_modifier: i32) -> i32 {
    if down == 0 {
        return 0;
    }
    match vk {
        0x10..=0x12 | 0x5b..=0x5c | 0xa0..=0xa5 => 0,
        0x09 => 1, // cancel, allow Tab traversal
        0x1b => 2, // cancel, consume Escape
        _ if chord_modifier == 0 => 3,
        _ => 4,
    }
}

/// # Safety
/// `dragging` is a writable per-window UI gesture flag, never a stored preference.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_edit(
    gesture: i32,
    syncing: i32,
    committed: f64,
    value: f64,
    dragging: *mut i32,
) -> i32 {
    if dragging.is_null() || !committed.is_finite() || !value.is_finite() {
        return INVALID;
    }
    let dragging = unsafe { &mut *dragging };
    const SKIP: i32 = 0;
    const APPLY: i32 = 1;
    const RESTORE: i32 = 2;
    const INVALID_DELAY: i32 = 3;
    const CLEAR_ERROR: i32 = 4;
    if syncing != 0 {
        return SKIP;
    }
    match gesture {
        0 => {
            if value == 0. || value == 1. {
                i32::from(committed != value)
            } else {
                INVALID
            }
        } // checkbox
        1 => RESTORE, // locked startup checkbox; never persist it
        2 => {
            *dragging = 1;
            SKIP
        }
        3 if *dragging != 0 => SKIP, // intermediate thumb position
        3 | 4 => {
            *dragging = 0;
            if !(0. ..=100.).contains(&value) {
                INVALID
            } else {
                i32::from(committed != value)
            }
        }
        5 => {
            *dragging = 0;
            RESTORE
        }
        6 if value < 0. || value > f64::from(i32::MAX) || value.fract() != 0. => INVALID_DELAY,
        6 if value == committed => CLEAR_ERROR,
        6 => APPLY,
        _ => INVALID,
    }
}
