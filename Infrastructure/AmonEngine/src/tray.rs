use crate::input;
use std::{cell::Cell, ptr};

mod icon;

const MF_GRAYED: u32 = 1;
const MF_CHECKED: u32 = 8;
const MF_SEPARATOR: u32 = 0x0800;
const TPM_RIGHTBUTTON: u32 = 2;
const TPM_RIGHTALIGN: u32 = 8;
const TPM_BOTTOMALIGN: u32 = 0x20;
const TPM_NONOTIFY: u32 = 0x80;
const TPM_RETURNCMD: u32 = 0x100;
const TPM_WORKAREA: u32 = 0x10000;

#[repr(C)]
pub struct Row {
    label: *const u16,
    disabled: i32,
    checked: i32,
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

#[repr(C)]
struct PopupParams {
    size: u32,
    exclude: Rect,
}

#[link(name = "user32")]
unsafe extern "system" {
    fn CreatePopupMenu() -> isize;
    fn DestroyMenu(menu: isize) -> i32;
    fn AppendMenuW(menu: isize, flags: u32, id: usize, label: *const u16) -> i32;
    fn GetForegroundWindow() -> isize;
    fn SetForegroundWindow(hwnd: isize) -> i32;
    fn GetSystemMetrics(index: i32) -> i32;
    fn TrackPopupMenuEx(
        menu: isize,
        flags: u32,
        x: i32,
        y: i32,
        hwnd: isize,
        params: *const PopupParams,
    ) -> i32;
    fn PostMessageW(hwnd: isize, msg: u32, w: usize, l: isize) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLastError() -> u32;
    fn SetLastError(code: u32);
}

struct Menu(isize);
impl Drop for Menu {
    fn drop(&mut self) {
        unsafe { DestroyMenu(self.0) };
    }
}

fn last_error() -> u32 {
    unsafe { GetLastError() }.max(1)
}

fn track_popup(
    owner: isize,
    anchor: Rect,
    rows: &[Row],
    closing: &Cell<bool>,
    selected: &mut i32,
) -> u32 {
    *selected = -1;
    if owner == 0 || rows.is_empty() || anchor.left >= anchor.right || anchor.top >= anchor.bottom {
        return 87; // ERROR_INVALID_PARAMETER
    }
    let handle = unsafe { CreatePopupMenu() };
    if handle == 0 {
        return last_error();
    }
    let menu = Menu(handle);
    for (i, row) in rows.iter().enumerate() {
        let (flags, id, label) = if row.label.is_null() {
            (MF_SEPARATOR, 0, ptr::null())
        } else {
            let flags = (if row.disabled != 0 { MF_GRAYED } else { 0 })
                | (if row.checked != 0 { MF_CHECKED } else { 0 });
            (flags, i + 1, row.label)
        };
        if unsafe { AppendMenuW(menu.0, flags, id, label) } == 0 {
            return last_error();
        }
    }
    if unsafe { GetForegroundWindow() } != owner && unsafe { SetForegroundWindow(owner) } == 0 {
        return 5; // Windows denied foreground activation.
    }
    let right = unsafe { GetSystemMetrics(40) } != 0; // SM_MENUDROPALIGNMENT
    let x = if right { anchor.right } else { anchor.left };
    let params = PopupParams {
        size: size_of::<PopupParams>() as u32,
        exclude: anchor,
    };
    let flags = TPM_RIGHTBUTTON
        | TPM_BOTTOMALIGN
        | TPM_NONOTIFY
        | TPM_RETURNCMD
        | TPM_WORKAREA
        | if right { TPM_RIGHTALIGN } else { 0 };
    // Foreground activation can dispatch a managed shutdown before the modal loop starts.
    if closing.get() {
        *selected = 0;
        return 0;
    }
    unsafe { SetLastError(0) };
    let id = unsafe { TrackPopupMenuEx(menu.0, flags, x, anchor.top, owner, &params) };
    let error = if id == 0 {
        unsafe { GetLastError() }
    } else {
        0
    };
    *selected = id;
    // Required for reliable dismissal on subsequent notification-area menu invocations.
    if unsafe { PostMessageW(owner, 0, 0, 0) } == 0 {
        return last_error();
    }
    if error == 1223 { 0 } else { error } // ERROR_CANCELLED
}
