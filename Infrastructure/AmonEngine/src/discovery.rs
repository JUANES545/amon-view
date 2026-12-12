use crate::window_placement::{GetWindowPlacement, GetWindowRect, Placement, Point, Rect};
use std::{
    collections::HashSet,
    ffi::{CStr, c_void},
    mem::size_of,
    ptr, slice,
    sync::OnceLock,
};

#[derive(Default)]
#[repr(C)]
struct MonitorInfo {
    size: u32,
    bounds: Rect,
    work: Rect,
    flags: u32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Monitor {
    handle: isize,
    bounds: Rect,
    work: Rect,
    flags: u32,
    dpi: u32,
}

#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
#[repr(i32)]
enum State {
    #[default]
    Candidate,
    Excluded,
    StyleError,
    CloakError,
    PlacementError,
    RectError,
    Uncertain,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Window {
    handle: isize,
    monitor: isize,
    thread: u32,
    process: u32,
    style: u32,
    minimized: i32,
    maximized: i32,
    rect: Rect,
    state: State,
    error: i32,
    frame_hr: i32,
}

#[repr(C)]
pub struct Batch {
    data: *mut c_void,
    count: i32,
    error: u32,
}

#[link(name = "user32")]
unsafe extern "system" {
    fn EnumWindows(proc: unsafe extern "system" fn(isize, isize) -> i32, context: isize) -> i32;
    fn IsWindowVisible(h: isize) -> i32;
    fn GetWindowThreadProcessId(h: isize, pid: *mut u32) -> u32;
    fn IsIconic(h: isize) -> i32;
    fn GetWindowLongW(h: isize, index: i32) -> i32;
    fn MonitorFromWindow(h: isize, flags: u32) -> isize;
    fn GetTopWindow(h: isize) -> isize;
    fn GetWindow(h: isize, command: u32) -> isize;
    fn EnumDisplayMonitors(
        dc: isize,
        clip: *const Rect,
        proc: unsafe extern "system" fn(isize, isize, *mut Rect, isize) -> i32,
        context: isize,
    ) -> i32;
    fn GetMonitorInfoW(m: isize, info: *mut MonitorInfo) -> i32;
    fn MonitorFromPoint(pt: Point, flags: u32) -> isize;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLastError() -> u32;
    fn SetLastError(code: u32);
    fn LoadLibraryExW(path: *const u16, file: isize, flags: u32) -> isize;
    fn GetProcAddress(module: isize, name: *const std::ffi::c_char) -> *mut c_void;
    fn FreeLibrary(module: isize) -> i32;
}
#[link(name = "ole32")]
unsafe extern "system" {
    fn CoTaskMemAlloc(bytes: usize) -> *mut c_void;
}

type DwmAttribute = unsafe extern "system" fn(isize, u32, *mut c_void, u32) -> i32;
type MonitorDpi = unsafe extern "system" fn(isize, u32, *mut u32, *mut u32) -> i32;

struct SystemApi {
    attribute: Result<DwmAttribute, i32>,
    dpi: Option<MonitorDpi>,
}

fn system_export(library: &str, name: &CStr) -> Result<*mut c_void, i32> {
    let path: Vec<u16> = library.encode_utf16().chain([0]).collect();
    unsafe {
        let module = LoadLibraryExW(path.as_ptr(), 0, 0x800); // LOAD_LIBRARY_SEARCH_SYSTEM32
        let proc = if module != 0 {
            GetProcAddress(module, name.as_ptr())
        } else {
            ptr::null_mut()
        };
        if proc.is_null() {
            let hr = (0x8007_0000 | (GetLastError() & 0xffff)) as i32;
            if module != 0 {
                FreeLibrary(module);
            }
            Err(hr)
        } else {
            Ok(proc) // Keep the system module loaded for the life of the function pointer.
        }
    }
}

fn system_api() -> &'static SystemApi {
    static API: OnceLock<SystemApi> = OnceLock::new();
    API.get_or_init(|| unsafe {
        SystemApi {
            attribute: system_export("dwmapi.dll", c"DwmGetWindowAttribute")
                .map(|p| std::mem::transmute::<*mut c_void, DwmAttribute>(p)),
            dpi: system_export("shcore.dll", c"GetDpiForMonitor")
                .ok()
                .map(|p| std::mem::transmute::<*mut c_void, MonitorDpi>(p)),
        }
    })
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_discovery_prepare() {
    system_api();
}

fn attribute<T>(hwnd: isize, attr: u32, value: &mut T) -> i32 {
    match system_api().attribute {
        Ok(read) => unsafe {
            read(
                hwnd,
                attr,
                ptr::from_mut(value).cast(),
                size_of::<T>() as u32,
            )
        },
        Err(hr) => hr,
    }
}
fn style_eligible(style: u32) -> bool {
    style & 0x40000 != 0 || style & 0x80 == 0
}

fn inspect_window(handle: isize, minimized: bool) -> Window {
    let mut w = Window {
        handle,
        state: State::Excluded,
        ..Window::default()
    };
    unsafe {
        if IsWindowVisible(handle) == 0 {
            return w;
        }
        w.minimized = IsIconic(handle);
        if w.minimized != 0 && !minimized {
            return w;
        }
        w.thread = GetWindowThreadProcessId(handle, &mut w.process);
        if w.thread == 0 || w.process == 0 {
            w.state = State::Uncertain;
            return w;
        }
        SetLastError(0); // A zero extended style is valid.
        w.style = GetWindowLongW(handle, -20) as u32;
        if w.style == 0 {
            w.error = GetLastError() as i32;
            if w.error != 0 {
                w.state = State::StyleError;
                return w;
            }
        }
        if !style_eligible(w.style) {
            return w;
        }
        let mut cloak = 0i32;
        w.error = attribute(handle, 14, &mut cloak);
        if w.error < 0 {
            w.state = State::CloakError;
        } else if cloak == 0 {
            w.state = State::Candidate;
        }
    }
    w
}

struct WindowList {
    minimized: bool,
    diagnostics: bool,
    rows: Vec<Window>,
}

unsafe extern "system" fn visit_window(h: isize, context: isize) -> i32 {
    let list = unsafe { &mut *(context as *mut WindowList) };
    let row = inspect_window(h, list.minimized);
    if row.state != State::Excluded || list.diagnostics {
        list.rows.push(row);
    }
    1
}

unsafe extern "system" fn visit_monitor(h: isize, _: isize, _: *mut Rect, context: isize) -> i32 {
    unsafe { &mut *(context as *mut Vec<isize>) }.push(h);
    1
}

fn dpi_at(x: i32, y: i32) -> u32 {
    unsafe {
        let m = MonitorFromPoint(Point { x, y }, 2);
        let (mut dx, mut dy) = (0, 0);
        if m != 0
            && system_api()
                .dpi
                .is_some_and(|read| read(m, 0, &mut dx, &mut dy) == 0)
            && dx != 0
        {
            dx
        } else {
            96
        }
    }
}

fn monitor(handle: isize) -> Result<Monitor, u32> {
    let mut info = MonitorInfo {
        size: size_of::<MonitorInfo>() as u32,
        ..MonitorInfo::default()
    };
    if unsafe { GetMonitorInfoW(handle, &mut info) } == 0 {
        return Err(unsafe { GetLastError() });
    }
    let b = info.bounds;
    let center = |a: i32, b: i32| a.wrapping_add(b.wrapping_sub(a) / 2);
    Ok(Monitor {
        handle,
        bounds: b,
        work: info.work,
        flags: info.flags,
        dpi: dpi_at(center(b.l, b.r), center(b.t, b.b)),
    })
}

fn copy_batch<T: Copy>(rows: &[T], output: &mut Batch) -> i32 {
    if rows.is_empty() {
        return 0;
    }
    let Ok(count) = rows.len().try_into() else {
        return 4;
    };
    let data = unsafe { CoTaskMemAlloc(size_of_val(rows)) };
    if data.is_null() {
        return 4;
    }
    unsafe { ptr::copy_nonoverlapping(rows.as_ptr(), data.cast(), rows.len()) };
    output.data = data;
    output.count = count;
    0
}

/// # Safety
/// `output` receives a single caller-owned CoTaskMem block, or null on empty/error.
/// kind: 0 windows, 1 monitors, 2 front-to-back stacking. No callbacks outlive this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_discovery_list(
    kind: i32,
    minimized: i32,
    diagnostic: i32,
    output: *mut Batch,
) -> i32 {
    let Some(out) = (unsafe { output.as_mut() }) else {
        return -1;
    };
    *out = Batch {
        data: ptr::null_mut(),
        count: 0,
        error: 0,
    };
    match kind {
        0 => {
            let mut list = WindowList {
                minimized: minimized != 0,
                diagnostics: diagnostic != 0,
                rows: Vec::new(),
            };
            if unsafe { EnumWindows(visit_window, ptr::from_mut(&mut list) as isize) } == 0 {
                out.error = unsafe { GetLastError() };
                return 1;
            }
            copy_batch(&list.rows, out)
        }
        1 => {
            let mut handles = Vec::<isize>::new();
            if unsafe {
                EnumDisplayMonitors(
                    0,
                    ptr::null(),
                    visit_monitor,
                    ptr::from_mut(&mut handles) as isize,
                )
            } == 0
            {
                out.error = unsafe { GetLastError() };
                return 1;
            }
            let mut rows = Vec::with_capacity(handles.len());
            for h in handles {
                match monitor(h) {
                    Ok(m) => rows.push(m),
                    Err(error) => {
                        out.error = error;
                        return 2;
                    }
                }
            }
            copy_batch(&rows, out)
        }
        2 => {
            let mut rows = Vec::<isize>::new();
            let mut seen = HashSet::new();
            let mut h = unsafe { GetTopWindow(0) };
            while h != 0 {
                if rows.len() >= 8192 || !seen.insert(h) {
                    return 3;
                }
                rows.push(h);
                h = unsafe { GetWindow(h, 2) };
            }
            copy_batch(&rows, out)
        }
        _ => -1,
    }
}

fn measured_state(before: &Window, after: &Window) -> State {
    // Invisible windows are excluded before their identity is read.
    if after.state == State::Excluded && after.thread == 0 && after.process == 0 {
        return State::Excluded;
    }
    if before.thread != after.thread || before.process != after.process {
        return State::Uncertain;
    }
    if after.state == State::Excluded {
        return State::Excluded;
    }
    if (before.minimized != 0) != (after.minimized != 0) {
        return State::Uncertain;
    }
    // TOOLWINDOW changes whether rcNormalPosition is in screen or workspace coordinates.
    if after.state == State::Candidate && (before.style ^ after.style) & 0x80 != 0 {
        return State::Uncertain;
    }
    after.state
}

/// # Safety
/// `rows` contains `count` writable Window records from the initial snapshot.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_discovery_geometry(rows: *mut Window, count: i32) -> i32 {
    if count == 0 {
        return 0;
    }
    if rows.is_null() || count < 0 {
        return -1;
    }
    for w in unsafe { slice::from_raw_parts_mut(rows, count as usize) } {
        let mut pid = 0;
        unsafe {
            if IsWindowVisible(w.handle) == 0 {
                w.state = State::Excluded;
                continue;
            }
            if GetWindowThreadProcessId(w.handle, &mut pid) != w.thread
                || pid != w.process
                || (IsIconic(w.handle) != 0) != (w.minimized != 0)
            {
                w.state = State::Uncertain;
                continue;
            }
            let mut p = Placement {
                length: size_of::<Placement>() as u32,
                ..Placement::default()
            };
            if GetWindowPlacement(w.handle, &mut p) == 0 {
                w.error = GetLastError() as i32;
                w.state = State::PlacementError;
            } else if w.minimized != 0 {
                w.monitor = MonitorFromWindow(w.handle, 2);
                w.rect = p.normal;
                w.maximized = (p.flags & 2 != 0) as i32;
            } else if GetWindowRect(w.handle, &mut w.rect) == 0 {
                w.error = GetLastError() as i32;
                w.state = State::RectError;
            } else {
                let mut frame = Rect::default();
                w.frame_hr = attribute(w.handle, 9, &mut frame);
                if w.frame_hr >= 0 {
                    w.rect = frame;
                }
                w.maximized = (p.show == 3) as i32;
            }
            if w.state == State::Candidate {
                let after = inspect_window(w.handle, true);
                w.state = measured_state(w, &after);
                w.error = after.error;
            }
        }
    }
    0
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_discovery_dpi_at(x: i32, y: i32) -> u32 {
    dpi_at(x, y)
}

/// # Safety
/// `output` and `error` are disjoint, writable output slots.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_discovery_monitor(
    handle: isize,
    output: *mut Monitor,
    error: *mut u32,
) -> i32 {
    let (Some(out), Some(code)) = (unsafe { output.as_mut() }, unsafe { error.as_mut() }) else {
        return -1;
    };
    match monitor(handle) {
        Ok(m) => {
            *out = m;
            0
        }
        Err(e) => {
            *code = e;
            2
        }
    }
}

const _: () = {
    assert!(size_of::<Placement>() == 44);
    assert!(size_of::<Window>() == 64);
    assert!(size_of::<Monitor>() == 48);
};

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matches_managed_tool_and_app_surface_cases() {
        for (style, eligible) in [(0, true), (0x80, false), (0x40080, true), (0x108, true)] {
            assert_eq!(style_eligible(style), eligible);
        }
    }

    #[test]
    fn geometry_is_only_accepted_for_the_same_eligible_source_and_coordinate_space() {
        let w = Window {
            thread: 7,
            process: 9,
            ..Window::default()
        };
        for stale in [
            Window { thread: 8, ..w },
            Window { process: 10, ..w },
            Window { minimized: 1, ..w },
            Window {
                thread: 0,
                process: 0,
                state: State::Uncertain,
                ..w
            },
            Window {
                style: 0x40080,
                ..w
            },
        ] {
            assert_eq!(measured_state(&w, &stale), State::Uncertain);
        }
        assert_eq!(
            measured_state(
                &w,
                &Window {
                    state: State::Excluded,
                    ..w
                }
            ),
            State::Excluded
        );
        assert_eq!(
            measured_state(
                &w,
                &Window {
                    state: State::Excluded,
                    ..Window::default()
                }
            ),
            State::Excluded
        );
        assert_eq!(measured_state(&w, &w), State::Candidate);
        for failed in [State::StyleError, State::CloakError] {
            assert_eq!(measured_state(&w, &Window { state: failed, ..w }), failed);
        }
    }
}
