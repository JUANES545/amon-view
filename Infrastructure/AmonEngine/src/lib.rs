use std::{cmp::Ordering, slice};

#[cfg(feature = "production")]
#[unsafe(no_mangle)]
pub extern "C" fn amon_engine_contract() -> u32 {
    2
}

#[cfg(feature = "lifecycle")]
mod activation;
mod drag;
#[cfg(feature = "overview")]
mod discovery;
mod layout;
#[cfg(feature = "overview")]
mod overview_input;
#[cfg(feature = "overview")]
mod overview_paint;
#[cfg(feature = "lifecycle")]
mod preferences;
#[cfg(feature = "settings")]
mod settings;
mod shelf;
#[cfg(feature = "tray")]
mod spaces;
#[cfg(feature = "tray")]
mod tray;
#[cfg(any(feature = "overview", feature = "windows"))]
mod window_placement;
#[cfg(feature = "windows")]
mod windows_actions;

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Target {
    handle: i64,
    thread: u32,
    process: u32,
    x: f64,
    y: f64,
    w: f64,
    h: f64,
}

impl Target {
    fn valid(&self) -> bool {
        self.handle != 0
            && self.thread != 0
            && self.process != 0
            && self.w > 0.0
            && self.h > 0.0
            && (self.x + self.y + self.w + self.h).is_finite()
    }

    fn identity(&self) -> (i64, u32, u32) {
        (self.handle, self.process, self.thread)
    }
}

// Double.CompareTo treats both zeros as equal and NaN as less than any number.
fn cmp(a: f64, b: f64) -> Ordering {
    a.partial_cmp(&b)
        .unwrap_or_else(|| b.is_nan().cmp(&a.is_nan()))
}

fn select(targets: &[Target], selected: i64, dx: i32, dy: i32) -> i64 {
    let mut valid = targets.iter().filter(|t| t.valid());
    let Some(origin) = valid.clone().find(|t| t.handle == selected) else {
        return valid.next().map_or(0, |t| t.handle);
    };
    valid
        .filter(|t| t.identity() != origin.identity())
        .filter_map(|t| {
            let gap = if dx > 0 {
                t.x - origin.x - origin.w
            } else if dx < 0 {
                origin.x - t.x - t.w
            } else if dy > 0 {
                t.y - origin.y - origin.h
            } else {
                origin.y - t.y - t.h
            };
            if gap < 0.0 || gap.is_nan() {
                return None;
            }
            let (a, aw, b, bw) = if dx != 0 {
                (origin.y, origin.h, t.y, t.h)
            } else {
                (origin.x, origin.w, t.x, t.w)
            };
            let overlap = (a + aw).min(b + bw) - a.max(b);
            let off_beam = overlap <= 0.0;
            let distance = if off_beam {
                gap * gap + overlap * overlap
            } else {
                gap
            };
            Some((
                off_beam,
                distance,
                gap,
                (b + bw / 2.0 - a - aw / 2.0).abs(),
                t.identity(),
            ))
        })
        .min_by(|a, b| {
            a.0.cmp(&b.0)
                .then_with(|| cmp(a.1, b.1))
                .then_with(|| cmp(a.2, b.2))
                .then_with(|| cmp(a.3, b.3))
                .then_with(|| a.4.cmp(&b.4))
        })
        .map_or(selected, |candidate| candidate.4.0)
}

fn visual_order(targets: &[Target], indices: &mut [i32]) -> Result<i32, i32> {
    let mut count = 0;
    for (i, _) in targets.iter().enumerate().filter(|(_, t)| t.valid()) {
        indices[count] = i as i32;
        count += 1;
    }
    let at = |i: &i32| &targets[*i as usize];
    let indices = &mut indices[..count];
    indices.sort_by(|i, j| {
        let (a, b) = (at(i), at(j));
        cmp(a.y, b.y)
            .then_with(|| cmp(a.x, b.x))
            .then_with(|| a.identity().cmp(&b.identity()))
    });
    let mut start = 0;
    while start < count {
        let first = at(&indices[start]);
        let mut top = first.y;
        let mut bottom = top + first.h;
        let mut end = start;
        while end < count {
            let t = at(&indices[end]);
            if t.y >= bottom {
                break;
            }
            if t.y + t.h <= top {
                // This collapsed tile would become an empty row in the managed loop.
                return Err(-2);
            }
            top = top.max(t.y);
            bottom = bottom.min(t.y + t.h);
            end += 1;
        }
        if end == start {
            return Err(-2);
        }
        indices[start..end].sort_by(|i, j| {
            let (a, b) = (at(i), at(j));
            cmp(a.x, b.x)
                .then_with(|| cmp(a.y, b.y))
                .then_with(|| a.identity().cmp(&b.identity()))
        });
        start = end;
    }
    Ok(count as i32)
}

// Empty .NET arrays may marshal as null. Nonempty pointers must satisfy each export's contract.
unsafe fn input<'a, T>(p: *const T, n: i32) -> Option<&'a [T]> {
    match n {
        0 => Some(&[]),
        1.. if !p.is_null() => Some(unsafe { slice::from_raw_parts(p, n as usize) }),
        _ => None,
    }
}

/// # Safety
/// `targets` must address `count` initialized targets; `result` must be writable and disjoint.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_select(
    targets: *const Target,
    count: i32,
    selected: i64,
    dx: i32,
    dy: i32,
    result: *mut i64,
) -> i32 {
    let Some(targets) = (unsafe { input(targets, count) }) else {
        return -1;
    };
    if result.is_null() {
        return -1;
    }
    unsafe { result.write(select(targets, selected, dx, dy)) };
    0
}

/// # Safety
/// `targets` must address `count` initialized targets; `indices` must address `capacity`
/// writable, initialized i32s disjoint from `targets`. Returns a count or a negative error.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_visual_order(
    targets: *const Target,
    count: i32,
    indices: *mut i32,
    capacity: i32,
) -> i32 {
    let Some(targets) = (unsafe { input(targets, count) }) else {
        return -1;
    };
    if capacity < count || (count != 0 && indices.is_null()) {
        return -1;
    }
    if count == 0 {
        return 0;
    }
    visual_order(targets, unsafe {
        slice::from_raw_parts_mut(indices, count as usize)
    })
    .unwrap_or_else(|status| status)
}

/// # Safety
/// `handles` must address `count` initialized signed handles; `result` must be writable and disjoint.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_select_tab(
    handles: *const i64,
    count: i32,
    selected: i64,
    direction: i32,
    result: *mut i64,
) -> i32 {
    let Some(handles) = (unsafe { input(handles, count) }) else {
        return -1;
    };
    if result.is_null() {
        return -1;
    }
    let next = if handles.is_empty() {
        0
    } else if let Some(i) = handles.iter().position(|h| *h == selected) {
        let index = (i as i32).wrapping_add(direction).wrapping_add(count) % count;
        if index < 0 {
            return -3;
        }
        handles[index as usize]
    } else {
        handles[if direction > 0 { 0 } else { handles.len() - 1 }]
    };
    unsafe { result.write(next) };
    0
}
