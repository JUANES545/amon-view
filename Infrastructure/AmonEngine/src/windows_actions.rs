use crate::window_placement::{GetWindowPlacement, GetWindowRect, Placement, Point, Rect};
use std::mem::size_of;

mod desktops;
mod public_desktop;

const STALE: i32 = 1400; // ERROR_INVALID_WINDOW_HANDLE
const INVALID: i32 = 87;
const MAXIMIZED: i32 = 3;
const CANCELLED: i32 = 1223;
type Cancel = extern "C" fn() -> i32;

#[derive(Clone, Copy, PartialEq, Eq)]
#[repr(C)]
pub struct Identity {
    hwnd: isize,
    thread: u32,
    process: u32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct MoveSnapshot {
    thread: u32,
    process: u32,
    outer: Rect,
    frame: Rect,
    placement: Placement,
    style: u32,
    available: i32,
}
const _: () = assert!(
    size_of::<Placement>() == 44 && size_of::<MoveSnapshot>() == 92 && size_of::<Identity>() == 16
);

#[link(name = "user32")]
unsafe extern "system" {
    fn IsWindow(hwnd: isize) -> i32;
    fn GetWindowThreadProcessId(hwnd: isize, pid: *mut u32) -> u32;
    fn IsIconic(hwnd: isize) -> i32;
    fn IsWindowVisible(hwnd: isize) -> i32;
    fn IsWindowEnabled(hwnd: isize) -> i32;
    fn GetWindow(hwnd: isize, cmd: u32) -> isize;
    fn GetForegroundWindow() -> isize;
    fn SetForegroundWindow(hwnd: isize) -> i32;
    fn ShowWindow(hwnd: isize, cmd: i32) -> i32;
    fn PostMessageW(hwnd: isize, msg: u32, w: usize, l: isize) -> i32;
    fn GetWindowLongW(hwnd: isize, index: i32) -> i32;
    fn SetWindowPlacement(hwnd: isize, p: *const Placement) -> i32;
    fn SetWindowPos(hwnd: isize, after: isize, x: i32, y: i32, w: i32, h: i32, flags: u32) -> i32;
    fn RegisterHotKey(hwnd: isize, id: i32, modifiers: u32, key: u32) -> i32;
    fn UnregisterHotKey(hwnd: isize, id: i32) -> i32;
    fn GetAsyncKeyState(key: i32) -> i16;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLastError() -> u32;
    fn SetLastError(error: u32);
    fn GetCurrentThreadId() -> u32;
    fn GetCurrentProcessId() -> u32;
    fn LoadLibraryExW(name: *const u16, file: isize, flags: u32) -> isize;
    fn GetProcAddress(module: isize, name: *const std::ffi::c_char) -> *mut std::ffi::c_void;
    fn FreeLibrary(module: isize) -> i32;
}
// The standalone GNU toolchain has no DWM import library. Keep exactly one System32 module
// reference for the process lifetime, like a static import, and fail closed if unavailable.
type Attribute = unsafe extern "system" fn(isize, u32, *mut std::ffi::c_void, u32) -> i32;
fn attribute<T>(hwnd: isize, attr: u32, data: &mut T) -> i32 {
    static DWM: std::sync::OnceLock<Result<Attribute, i32>> = std::sync::OnceLock::new();
    let get = DWM.get_or_init(|| {
        let name: Vec<_> = "dwmapi.dll\0".encode_utf16().collect();
        let module = unsafe { LoadLibraryExW(name.as_ptr(), 0, 0x800) };
        if module == 0 {
            return Err(0x80070000u32 as i32 | error());
        }
        let p = unsafe { GetProcAddress(module, c"DwmGetWindowAttribute".as_ptr()) };
        if p.is_null() {
            let e = error();
            unsafe { FreeLibrary(module) };
            return Err(0x80070000u32 as i32 | e);
        }
        Ok(unsafe { std::mem::transmute::<*mut std::ffi::c_void, Attribute>(p) })
    });
    match *get {
        Ok(f) => unsafe { f(hwnd, attr, (data as *mut T).cast(), size_of::<T>() as u32) },
        Err(e) => e,
    }
}

fn error() -> i32 {
    unsafe { GetLastError() }.max(1) as i32
}
fn identify(hwnd: isize) -> Identity {
    let mut process = 0;
    let thread = if hwnd == 0 || unsafe { IsWindow(hwnd) } == 0 {
        0
    } else {
        unsafe { GetWindowThreadProcessId(hwnd, &mut process) }
    };
    Identity {
        hwnd,
        thread,
        process,
    }
}
fn live(id: Identity) -> bool {
    id.thread != 0 && id.process != 0 && identify(id.hwnd) == id
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_window_identity(hwnd: isize) -> Identity {
    identify(hwnd)
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_window_restore(
    id: Identity,
    maximized: i32,
    expected_foreground: isize,
) -> i32 {
    let foreground = unsafe { GetForegroundWindow() };
    if (foreground != id.hwnd && foreground != expected_foreground) || !live(id) {
        return 0;
    }
    if unsafe { IsIconic(id.hwnd) } != 0 {
        if !live(id) {
            return 0;
        }
        unsafe { ShowWindow(id.hwnd, if maximized != 0 { MAXIMIZED } else { 9 }) }; // SW_RESTORE
    }
    i32::from(live(id))
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_window_activate(id: Identity, expected_foreground: isize) -> i32 {
    if !live(id) {
        return 0;
    }
    let foreground = unsafe { GetForegroundWindow() };
    if foreground == id.hwnd {
        return 1;
    }
    if foreground != expected_foreground {
        return 0;
    }
    unsafe { SetForegroundWindow(id.hwnd) };
    i32::from(unsafe { GetForegroundWindow() } == id.hwnd && live(id))
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_window_close(id: Identity) -> i32 {
    if !live(id) {
        return STALE;
    }
    if unsafe { PostMessageW(id.hwnd, 0x0010, 0, 0) } == 0 {
        error()
    } else {
        0
    } // WM_CLOSE, never synchronous or forced
}

#[repr(C)]
pub struct CloseSurface {
    id: Identity,
    owner: isize,
    visible: i32,
    enabled: i32,
    visibility_hr: i32,
}
#[unsafe(no_mangle)]
pub extern "C" fn amon_close_surface(hwnd: isize) -> CloseSurface {
    let id = identify(hwnd);
    let mut visible = unsafe { IsWindowVisible(hwnd) } != 0;
    let mut hr = 0;
    if visible {
        let mut cloak = 0u32;
        hr = attribute(hwnd, 14, &mut cloak);
        visible = hr >= 0 && cloak == 0;
    }
    let owner = unsafe { GetWindow(hwnd, 4) }; // GW_OWNER, never activate the owner's unrelated children
    let enabled = unsafe { IsWindowEnabled(hwnd) };
    CloseSurface {
        id: if live(id) {
            id
        } else {
            Identity {
                hwnd,
                thread: 0,
                process: 0,
            }
        },
        owner,
        visible: i32::from(visible),
        enabled,
        visibility_hr: hr,
    }
}

fn snapshot(hwnd: isize) -> Result<(MoveSnapshot, i32), i32> {
    let id = identify(hwnd);
    if !live(id) {
        return Err(STALE);
    }
    let mut s = MoveSnapshot {
        thread: id.thread,
        process: id.process,
        ..Default::default()
    };
    s.placement.length = size_of::<Placement>() as u32;
    if unsafe { GetWindowPlacement(hwnd, &mut s.placement) } == 0
        || unsafe { GetWindowRect(hwnd, &mut s.outer) } == 0
    {
        return Err(error());
    }
    unsafe { SetLastError(0) };
    s.style = unsafe { GetWindowLongW(hwnd, -20) } as u32;
    if s.style == 0 && unsafe { GetLastError() } != 0 {
        return Err(error());
    }
    let mut cloak = 0u32;
    let hr = attribute(hwnd, 14, &mut cloak);
    if hr < 0 {
        return Err(hr);
    }
    let hr = attribute(hwnd, 9, &mut s.frame);
    if hr < 0 {
        s.frame = s.outer;
    }
    s.available = i32::from(
        unsafe { IsWindowVisible(hwnd) } != 0
            && unsafe { IsIconic(hwnd) } == 0
            && cloak == 0
            && (s.style & 0x40000 != 0 || s.style & 0x80 == 0),
    );
    if !live(id) {
        return Err(STALE);
    }
    Ok((s, hr))
}

/// # Safety
/// Both output pointers must be writable, aligned and disjoint.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_move_read(
    hwnd: isize,
    out: *mut MoveSnapshot,
    frame_hr: *mut i32,
) -> i32 {
    if out.is_null() || frame_hr.is_null() {
        return INVALID;
    }
    match snapshot(hwnd) {
        Ok((s, h)) => {
            unsafe {
                out.write(s);
                frame_hr.write(h)
            };
            0
        }
        Err(e) => e,
    }
}

fn ready_for_move(id: Identity, expected: &MoveSnapshot) -> Result<(), i32> {
    if !live(id) {
        return Err(STALE);
    }
    let (now, _) = snapshot(id.hwnd)?;
    if now.thread != id.thread
        || now.process != id.process
        || now.available == 0
        || now.style != expected.style
        || now.placement != expected.placement
        || now.outer != expected.outer
        || !live(id)
    {
        return Err(STALE);
    }
    Ok(())
}

/// # Safety
/// `expected` must point to a snapshot obtained for the same target.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_move_position(
    id: Identity,
    expected: *const MoveSnapshot,
    desired: Rect,
    cancel: Option<Cancel>,
) -> i32 {
    let Some(cancel) = cancel else { return INVALID };
    let Some(s) = (unsafe { expected.as_ref() }) else {
        return INVALID;
    };
    let (Some(w), Some(h)) = (
        desired.r.checked_sub(desired.l),
        desired.b.checked_sub(desired.t),
    ) else {
        return INVALID;
    };
    if w <= 0 || h <= 0 {
        return INVALID;
    }
    if let Err(e) = ready_for_move(id, s) {
        return e;
    }
    if cancel() != 0 {
        return CANCELLED;
    }
    if !live(id) {
        return STALE;
    }
    if unsafe { SetWindowPos(id.hwnd, 0, desired.l, desired.t, w, h, 0x14) } == 0 {
        error()
    } else {
        0
    } // NOZORDER | NOACTIVATE
}
/// # Safety
/// `expected` must point to a snapshot obtained for the same target.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_move_placement(
    id: Identity,
    expected: *const MoveSnapshot,
    normal: Rect,
    max_x: i32,
    max_y: i32,
    cancel: Option<Cancel>,
) -> i32 {
    let Some(cancel) = cancel else { return INVALID };
    let Some(s) = (unsafe { expected.as_ref() }) else {
        return INVALID;
    };
    if s.placement.show != MAXIMIZED as u32 || normal.l >= normal.r || normal.t >= normal.b {
        return INVALID;
    }
    if let Err(e) = ready_for_move(id, s) {
        return e;
    }
    let p = Placement {
        flags: 0,
        show: 8,
        normal,
        max: Point { x: max_x, y: max_y },
        ..s.placement
    }; // SW_SHOWNA
    if cancel() != 0 {
        return CANCELLED;
    }
    if !live(id) {
        return STALE;
    }
    if unsafe { SetWindowPlacement(id.hwnd, &p) } == 0 {
        error()
    } else {
        0
    }
}

/// # Safety
/// `out` must address one writable rectangle.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_move_map(frame: Rect, from: Rect, to: Rect, out: *mut Rect) -> i32 {
    if out.is_null() {
        return INVALID;
    }
    fn axis(l: i32, r: i32, s: i32, e: i32, t: i32, b: i32) -> Option<(i32, i32)> {
        let w = (r.checked_sub(l)?).min(b.checked_sub(t)?);
        let span = e.checked_sub(s)?;
        if w <= 0 || span <= 0 {
            return None;
        }
        let center = (f64::from(l) + f64::from(r) - 2.0 * f64::from(s)) / (2.0 * f64::from(span));
        let pos = (f64::from(t) + center * f64::from(b - t) - f64::from(w) / 2.0)
            .round_ties_even()
            .clamp(f64::from(t), f64::from(b - w)) as i32;
        Some((pos, pos + w))
    }
    let (Some((l, r)), Some((t, b))) = (
        axis(frame.l, frame.r, from.l, from.r, to.l, to.r),
        axis(frame.t, frame.b, from.t, from.b, to.t, to.b),
    ) else {
        return INVALID;
    };
    unsafe { out.write(Rect { l, t, r, b }) };
    0
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_hotkey(
    hwnd: isize,
    id: i32,
    modifiers: u32,
    key: u32,
    register: i32,
) -> i32 {
    let owner = identify(hwnd);
    if !hotkey_id(id)
        || owner.process != unsafe { GetCurrentProcessId() }
        || owner.thread != unsafe { GetCurrentThreadId() }
    {
        return INVALID;
    }
    let ok = if register == 0 {
        unsafe { UnregisterHotKey(hwnd, id) }
    } else {
        // These are Win32 MOD_* flags (Alt=1, Ctrl=2). System Tab is never registered.
        if key == 0
            || key > 254
            || modifiers & !15 != 0
            || (key == 9 && matches!(modifiers & !4, 1 | 8))
        {
            return INVALID;
        }
        unsafe { RegisterHotKey(hwnd, id, modifiers | 0x4000, key) } // MOD_NOREPEAT
    };
    if ok == 0 { error() } else { 0 }
}

fn hotkey_id(id: i32) -> bool {
    (0x4d10..=0xbfff).contains(&id)
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_exact_system_tab(mods: i32, key: i32) -> i32 {
    i32::from(exact_tab(mods, key, |k| unsafe { GetAsyncKeyState(k) } < 0))
}
fn exact_tab(mods: i32, key: i32, held: impl Fn(i32) -> bool) -> bool {
    // The parsed project's Alt bit is 2. Right Alt/AltGr is not left Alt+Tab.
    if key != 9 || held(0x11) || held(0x10) != (mods & 4 != 0) {
        return false;
    }
    match mods & !4 {
        8 => (held(0x5b) || held(0x5c)) && !held(0x12),
        2 => held(0xa4) && !held(0xa5) && !held(0x5b) && !held(0x5c),
        _ => false,
    }
}

#[derive(Default)]
#[repr(C)]
pub struct Dwell {
    entered: i64,
    cooldown_until: i64,
    phase: i32,
}

/// # Safety
/// `state` is the writable dwell state of a single UI-thread timer, initially zeroed.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_corner_tick(
    state: *mut Dwell,
    monitor: Rect,
    x: i32,
    y: i32,
    corner: i32,
    delay: i32,
    now: i64,
) -> i32 {
    let Some(s) = (unsafe { state.as_mut() }) else {
        return -1;
    };
    if now < 0
        || delay < 0
        || monitor.r <= monitor.l
        || monitor.b <= monitor.t
        || !(0..4).contains(&corner)
    {
        return -1;
    }
    let on_monitor = (monitor.l..monitor.r).contains(&x) && (monitor.t..monitor.b).contains(&y);
    let near_corner = if corner & 1 == 0 {
        x <= monitor.l.saturating_add(5)
    } else {
        x >= monitor.r.saturating_sub(5)
    } && if corner & 2 == 0 {
        y <= monitor.t.saturating_add(5)
    } else {
        y >= monitor.b.saturating_sub(5)
    };
    if !on_monitor || !near_corner {
        s.phase = 0;
    } else if s.phase == 0 {
        s.phase = 1;
        s.entered = now;
    } else if s.phase == 1
        && now.saturating_sub(s.entered) >= i64::from(delay)
        && now >= s.cooldown_until
    {
        s.phase = 2;
        s.cooldown_until = now.saturating_add(2000);
        return 1;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hotkey_ids_stay_inside_the_listener_application_range() {
        assert!(hotkey_id(0x4d10) && hotkey_id(0x4d12) && hotkey_id(0xbfff));
        assert!(!hotkey_id(-1) && !hotkey_id(0x4d0f) && !hotkey_id(0xc000));
    }

    #[test]
    fn project_masks_distinguish_left_alt_from_altgr_and_win_tab() {
        let matches = |mods, keys: &[i32]| exact_tab(mods, 9, |k| keys.contains(&k));
        assert!(matches(2, &[0xa4]));
        assert!(!matches(1, &[0xa4]));
        assert!(!matches(2, &[0xa5]));
        assert!(!matches(2, &[0x11, 0xa5]));
        assert!(matches(6, &[0x10, 0xa4]));
        assert!(!matches(6, &[0xa4]));
        assert!(matches(8, &[0x5c]));
        assert!(!matches(8, &[0x5c, 0x12]));
    }

    #[test]
    fn corner_dwell_requires_reentry_even_after_cooldown() {
        let mut state = Dwell::default();
        let bounds = Rect {
            l: -1920,
            t: -80,
            r: 0,
            b: 1000,
        };
        let mut tick = |x, t| unsafe { amon_corner_tick(&mut state, bounds, x, -80, 0, 500, t) };
        assert_eq!(tick(-1920, 0), 0);
        assert_eq!(tick(-1915, 499), 0);
        assert_eq!(tick(-1915, 500), 1);
        assert_eq!(tick(-1920, 3000), 0);
        assert_eq!(tick(-1914, 3100), 0);
        assert_eq!(tick(-1920, 3200), 0);
        assert_eq!(tick(-1920, 3700), 1);
    }

    #[test]
    fn gap_sample_breaks_corner_dwell_but_preserves_cooldown() {
        let bounds = Rect {
            l: -100,
            t: -80,
            r: 0,
            b: 20,
        };
        for (corner, entry, gap) in [
            (0, (-100, -80), (-101, -80)),
            (0, (-100, -80), (-100, -81)),
            (1, (-1, -80), (0, -80)),
            (2, (-100, 19), (-100, 20)),
        ] {
            let mut state = Dwell::default();
            let mut tick = |(x, y), now| unsafe {
                amon_corner_tick(&mut state, bounds, x, y, corner, 100, now)
            };
            assert_eq!(tick(entry, 0), 0);
            assert_eq!(tick(gap, 100), 0);
            assert_eq!(tick(entry, 200), 0);
            assert_eq!(tick(entry, 299), 0);
            assert_eq!(tick(entry, 300), 1);
            assert_eq!(tick(gap, 301), 0);
            assert_eq!(tick(entry, 302), 0);
            assert_eq!(tick(entry, 2299), 0);
            assert_eq!(tick(entry, 2300), 1);
        }
    }
}
