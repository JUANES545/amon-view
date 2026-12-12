use super::{GetForegroundWindow, Rect, Row, input, last_error, track_popup};
use std::{cell::Cell, ptr, rc::Rc};

const CALLBACK: u32 = 0x8001;
const ICON_ID: u32 = 1;
const SUBCLASS: usize = 1;
const ACTIVATE: u32 = 1;
const POPUP: u32 = 2;
const ERROR: u32 = 3;
const DESTROYED: u32 = 4;
const NOT_READY: u32 = 21;
const INVALID_HANDLE: u32 = 6;
const NIM_ADD: u32 = 0;
const NIM_MODIFY: u32 = 1;
const NIM_DELETE: u32 = 2;
const NIM_SETFOCUS: u32 = 3;
const NIM_SETVERSION: u32 = 4;

type Notify = extern "C" fn(isize, u32, u32);
type SubclassProc = unsafe extern "system" fn(isize, u32, usize, isize, usize, usize) -> isize;

#[derive(Default)]
#[repr(C)]
struct IconId {
    size: u32,
    hwnd: isize,
    id: u32,
    guid: [u32; 4],
}

#[repr(C)]
struct IconData {
    size: u32,
    hwnd: isize,
    id: u32,
    flags: u32,
    callback: u32,
    icon: isize,
    tip: [u16; 128],
    state: u32,
    state_mask: u32,
    info: [u16; 256],
    version_or_timeout: u32,
    title: [u16; 64],
    info_flags: u32,
    guid: [u32; 4],
    balloon_icon: isize,
}
const _: () = assert!(size_of::<IconData>() == 976 && size_of::<IconId>() == 40);

impl IconData {
    fn new(hwnd: isize) -> Self {
        // NOTIFYICONDATAW only contains integers and inline arrays.
        let mut d: Self = unsafe { std::mem::zeroed() };
        d.size = size_of::<Self>() as u32;
        d.hwnd = hwnd;
        d.id = ICON_ID;
        d
    }
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn Shell_NotifyIconW(op: u32, data: *const IconData) -> i32;
    fn Shell_NotifyIconGetRect(id: *const IconId, rect: *mut Rect) -> i32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn RegisterWindowMessageW(name: *const u16) -> u32;
    fn CreateWindowExW(
        ex: u32,
        class: *const u16,
        title: *const u16,
        style: u32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        parent: isize,
        menu: isize,
        instance: isize,
        param: *const std::ffi::c_void,
    ) -> isize;
    fn DestroyWindow(hwnd: isize) -> i32;
    fn GetWindowThreadProcessId(hwnd: isize, pid: *mut u32) -> u32;
    fn CopyIcon(icon: isize) -> isize;
    fn DestroyIcon(icon: isize) -> i32;
    fn EndMenu() -> i32;
}
#[link(name = "comctl32")]
unsafe extern "system" {
    fn SetWindowSubclass(hwnd: isize, proc: SubclassProc, id: usize, data: usize) -> i32;
    fn GetWindowSubclass(hwnd: isize, proc: SubclassProc, id: usize, data: *mut usize) -> i32;
    fn RemoveWindowSubclass(hwnd: isize, proc: SubclassProc, id: usize) -> i32;
    fn DefSubclassProc(hwnd: isize, msg: u32, w: usize, l: isize) -> isize;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleHandleW(name: *const u16) -> isize;
    fn GetCurrentThreadId() -> u32;
}

struct Icon {
    image: isize,
    restarted: u32,
    notify: Notify,
    registered: Cell<bool>,
    tracking: Cell<bool>,
    closing: Cell<bool>,
    destroyed: Cell<bool>,
}
impl Drop for Icon {
    fn drop(&mut self) {
        unsafe { DestroyIcon(self.image) };
    }
}

impl Icon {
    fn remove(&self, hwnd: isize) -> u32 {
        if self.registered.replace(false)
            && unsafe { Shell_NotifyIconW(NIM_DELETE, &IconData::new(hwnd)) } == 0
        {
            return NOT_READY;
        }
        0
    }
    fn register(&self, hwnd: isize) -> u32 {
        let mut d = IconData::new(hwnd);
        d.flags = 1 | 2 | 4 | 0x80; // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
        d.callback = CALLBACK;
        d.icon = self.image;
        for (c, v) in d.tip.iter_mut().zip("Amon View".encode_utf16()) {
            *c = v;
        }
        if unsafe { Shell_NotifyIconW(NIM_ADD, &d) } == 0 {
            return NOT_READY;
        }
        self.registered.set(true);
        if self.closing.get() {
            self.remove(hwnd);
            return NOT_READY;
        }
        d.version_or_timeout = 4;
        if unsafe { Shell_NotifyIconW(NIM_SETVERSION, &d) } == 0 {
            self.remove(hwnd);
            return NOT_READY;
        }
        0
    }
    fn close(&self, hwnd: isize) -> u32 {
        self.closing.set(true);
        let status = self.remove(hwnd);
        if self.tracking.get() {
            // TrackPopupMenuEx pumps messages. Its outer frame destroys the window after it returns.
            if unsafe { EndMenu() } == 0 {
                return last_error();
            }
        } else if !self.destroyed.get() && unsafe { DestroyWindow(hwnd) } == 0 {
            return last_error();
        }
        status
    }
}

// The HWND owns one strong reference. A temporary reference protects each stack frame
// across a Shell call: the native menu can pump WM_NCDESTROY before that call returns.
unsafe fn retain(raw: usize) -> Rc<Icon> {
    let p = raw as *const Icon;
    unsafe {
        Rc::increment_strong_count(p);
        Rc::from_raw(p)
    }
}
fn lookup(hwnd: isize) -> Result<Rc<Icon>, u32> {
    let mut raw = 0;
    if hwnd == 0
        || unsafe { GetWindowThreadProcessId(hwnd, ptr::null_mut()) }
            != unsafe { GetCurrentThreadId() }
        || unsafe { GetWindowSubclass(hwnd, proc, SUBCLASS, &mut raw) } == 0
        || raw == 0
    {
        return Err(INVALID_HANDLE);
    }
    Ok(unsafe { retain(raw) })
}

unsafe extern "system" fn proc(
    hwnd: isize,
    msg: u32,
    w: usize,
    l: isize,
    id: usize,
    raw: usize,
) -> isize {
    let host = unsafe { retain(raw) };
    if msg == 0x0082 && !host.destroyed.replace(true) {
        // WM_NCDESTROY
        host.closing.set(true);
        let detached = unsafe { RemoveWindowSubclass(hwnd, proc, id) } != 0;
        let status = host.remove(hwnd);
        (host.notify)(
            hwnd,
            DESTROYED,
            if detached { status } else { INVALID_HANDLE },
        );
        // Never free a callback's reference while Windows still holds its address.
        if detached {
            unsafe { drop(Rc::from_raw(raw as *const Icon)) };
        }
    } else if !host.closing.get() {
        if msg == host.restarted {
            // Explorer may have lost the icon already, but can also rebroadcast after a DPI change.
            host.remove(hwnd);
            if !host.closing.get()
                && let status = host.register(hwnd)
                && status != 0
                && !host.closing.get()
            {
                (host.notify)(hwnd, ERROR, status);
            }
            return 0;
        }
        if msg == CALLBACK && ((l as u32) >> 16) == ICON_ID {
            if !host.tracking.get() && host.registered.get() {
                match l as u16 {
                    0x0400 | 0x0401 => (host.notify)(hwnd, ACTIVATE, 0), // NIN_SELECT / NIN_KEYSELECT
                    0x007b => (host.notify)(hwnd, POPUP, 0), // WM_CONTEXTMENU from mouse or keyboard
                    _ => {}
                }
            }
            return 0;
        }
    }
    unsafe { DefSubclassProc(hwnd, msg, w, l) }
}

/// # Safety
/// `icon` is a live HICON, `notify` remains callable on the UI thread, and `out` is writable.
/// A nonzero output even on a Shell error is a live receiver: Explorer restart will retry.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_tray_create(
    icon: isize,
    notify: Option<Notify>,
    out: *mut isize,
) -> u32 {
    if out.is_null() {
        return 87;
    }
    unsafe { out.write(0) };
    let Some(notify) = notify else { return 87 };
    if icon == 0 {
        return 87;
    }
    let restart: Vec<_> = "TaskbarCreated\0".encode_utf16().collect();
    let restarted = unsafe { RegisterWindowMessageW(restart.as_ptr()) };
    if restarted == 0 {
        return last_error();
    }
    let image = unsafe { CopyIcon(icon) };
    if image == 0 {
        return last_error();
    }
    let host = Rc::new(Icon {
        image,
        restarted,
        notify,
        registered: Cell::new(false),
        tracking: Cell::new(false),
        closing: Cell::new(false),
        destroyed: Cell::new(false),
    });
    // A hidden top-level window receives Explorer's broadcast; HWND_MESSAGE would not.
    let class: Vec<_> = "STATIC\0".encode_utf16().collect();
    let hwnd = unsafe {
        CreateWindowExW(
            0x80,
            class.as_ptr(),
            ptr::null(),
            0x80000000,
            0,
            0,
            0,
            0,
            0,
            0,
            GetModuleHandleW(ptr::null()),
            ptr::null(),
        )
    };
    if hwnd == 0 {
        return last_error();
    }
    let raw = Rc::into_raw(host.clone());
    if unsafe { SetWindowSubclass(hwnd, proc, SUBCLASS, raw as usize) } == 0 {
        let error = last_error();
        unsafe {
            drop(Rc::from_raw(raw));
            DestroyWindow(hwnd)
        };
        return error;
    }
    let status = host.register(hwnd);
    if host.destroyed.get() {
        return INVALID_HANDLE;
    }
    unsafe { out.write(hwnd) };
    status
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_tray_close(hwnd: isize) -> u32 {
    match lookup(hwnd) {
        Ok(host) => host.close(hwnd),
        Err(e) => e,
    }
}

/// # Safety
/// `rows` addresses `count` rows whose labels are null or live NUL-terminated UTF-16.
/// `selected` is writable and disjoint; returns -1 before tracking, 0 on cancellation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_tray_popup(
    hwnd: isize,
    rows: *const Row,
    count: i32,
    selected: *mut i32,
) -> u32 {
    if selected.is_null() {
        return 87;
    }
    unsafe { selected.write(-1) };
    let Some(rows) = (unsafe { input(rows, count) }) else {
        return 87;
    };
    let host = match lookup(hwnd) {
        Ok(h) => h,
        Err(e) => return e,
    };
    if host.closing.get() || !host.registered.get() || host.tracking.replace(true) {
        return NOT_READY;
    }
    let id = IconId {
        size: size_of::<IconId>() as u32,
        hwnd,
        id: ICON_ID,
        ..Default::default()
    };
    let mut anchor = Rect {
        left: 0,
        top: 0,
        right: 0,
        bottom: 0,
    };
    let hr = unsafe { Shell_NotifyIconGetRect(&id, &mut anchor) };
    let mut command = -1;
    let mut status = if host.closing.get() {
        NOT_READY
    } else if hr < 0 {
        hr as u32
    } else {
        track_popup(hwnd, anchor, rows, &host.closing, &mut command)
    };
    if host.closing.get() {
        command = 0;
    } else if command == 0
        && unsafe { GetForegroundWindow() } == hwnd
        && unsafe { Shell_NotifyIconW(NIM_SETFOCUS, &IconData::new(hwnd)) } == 0
        && status == 0
    {
        status = NOT_READY;
    }
    host.tracking.set(false);
    if host.closing.get() && !host.destroyed.get() && unsafe { DestroyWindow(hwnd) } == 0 {
        status = last_error();
    }
    unsafe { selected.write(command) };
    status
}

/// # Safety
/// `title` and `text` address the specified number of readable UTF-16 code units.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_tray_balloon(
    hwnd: isize,
    timeout: u32,
    flags: u32,
    title: *const u16,
    title_n: i32,
    text: *const u16,
    text_n: i32,
) -> u32 {
    let host = match lookup(hwnd) {
        Ok(h) => h,
        Err(e) => return e,
    };
    if host.closing.get() || !host.registered.get() {
        return NOT_READY;
    }
    if !(0..64).contains(&title_n) || !(0..256).contains(&text_n) {
        return 87;
    }
    let (Some(title), Some(text)) = (unsafe { input(title, title_n) }, unsafe {
        input(text, text_n)
    }) else {
        return 87;
    };
    let mut d = IconData::new(hwnd);
    d.flags = 0x10;
    d.version_or_timeout = timeout;
    d.info_flags = flags;
    d.title[..title.len()].copy_from_slice(title);
    d.info[..text.len()].copy_from_slice(text);
    if unsafe { Shell_NotifyIconW(NIM_MODIFY, &d) } == 0 {
        NOT_READY
    } else {
        0
    }
}
