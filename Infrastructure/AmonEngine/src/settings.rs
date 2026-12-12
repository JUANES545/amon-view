use crate::input;
mod faces;
mod model;

const ERROR_INVALID_PARAMETER: u32 = 87;
const ERROR_CANCELLED: u32 = 1223;
const MF_BYPOSITION: u32 = 0x400;
const TPM_RIGHTALIGN: u32 = 8;
const TPM_VERTICAL: u32 = 0x40;
const TPM_NONOTIFY: u32 = 0x80;
const TPM_RETURNCMD: u32 = 0x100;
const TPM_WORKAREA: u32 = 0x10000;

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
    fn AppendMenuW(menu: isize, flags: u32, id: usize, title: *const u16) -> i32;
    fn CheckMenuRadioItem(menu: isize, first: u32, last: u32, checked: u32, flags: u32) -> i32;
    fn GetSystemMetrics(index: i32) -> i32;
    fn TrackPopupMenuEx(
        menu: isize,
        flags: u32,
        x: i32,
        y: i32,
        owner: isize,
        params: *const PopupParams,
    ) -> i32;
    fn MessageBoxW(owner: isize, body: *const u16, title: *const u16, flags: u32) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn SetLastError(error: u32);
    fn GetLastError() -> u32;
}

struct Menu(isize);
impl Drop for Menu {
    fn drop(&mut self) {
        unsafe { DestroyMenu(self.0) };
    }
}

/// # Safety
/// Called on the owner's UI thread. `labels` contains `count` live NUL-terminated
/// UTF-16 strings; `selected` is writable and disjoint. No pointers are retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_choose(
    owner: isize,
    anchor: Rect,
    labels: *const *const u16,
    count: i32,
    current: i32,
    selected: *mut i32,
) -> u32 {
    if selected.is_null() {
        return ERROR_INVALID_PARAMETER;
    }
    unsafe { selected.write(-1) };
    if owner == 0
        || !(0..count).contains(&current)
        || anchor.left >= anchor.right
        || anchor.top >= anchor.bottom
    {
        return ERROR_INVALID_PARAMETER;
    }
    let Some(labels) = (unsafe { input(labels, count) }) else {
        return ERROR_INVALID_PARAMETER;
    };
    let handle = unsafe { CreatePopupMenu() };
    if handle == 0 {
        return unsafe { GetLastError() }.max(1);
    }
    let menu = Menu(handle);
    for (i, &label) in labels.iter().enumerate() {
        if label.is_null() {
            return ERROR_INVALID_PARAMETER;
        }
        if unsafe { AppendMenuW(menu.0, 0, i + 1, label) } == 0 {
            return unsafe { GetLastError() }.max(1);
        }
    }
    if unsafe { CheckMenuRadioItem(menu.0, 0, count as u32 - 1, current as u32, MF_BYPOSITION) }
        == 0
    {
        return unsafe { GetLastError() }.max(1);
    }
    let params = PopupParams {
        size: size_of::<PopupParams>() as u32,
        exclude: anchor,
    };
    let right = unsafe { GetSystemMetrics(40) } != 0; // SM_MENUDROPALIGNMENT
    let x = if right { anchor.right } else { anchor.left };
    let flags = TPM_VERTICAL
        | TPM_NONOTIFY
        | TPM_RETURNCMD
        | TPM_WORKAREA
        | if right { TPM_RIGHTALIGN } else { 0 };
    unsafe { SetLastError(0) };
    let command = unsafe { TrackPopupMenuEx(menu.0, flags, x, anchor.bottom, owner, &params) };
    if command == 0 {
        return match unsafe { GetLastError() } {
            ERROR_CANCELLED => 0,
            error => error,
        };
    }
    if !(1..=count).contains(&command) {
        return ERROR_INVALID_PARAMETER;
    }
    unsafe { selected.write(command - 1) };
    0
}

/// # Safety
/// The UI thread owns `owner` for this modal call; both strings are NUL-terminated UTF-16.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_confirm_reset(
    owner: isize,
    body: *const u16,
    title: *const u16,
    confirmed: *mut i32,
) -> u32 {
    if owner == 0 || body.is_null() || title.is_null() || confirmed.is_null() {
        return ERROR_INVALID_PARAMETER;
    }
    unsafe { confirmed.write(0) };
    const YES_NO_QUESTION_DEFAULT_NO: u32 = 0x04 | 0x20 | 0x100;
    match unsafe { MessageBoxW(owner, body, title, YES_NO_QUESTION_DEFAULT_NO) } {
        6 => {
            unsafe { confirmed.write(1) };
            0
        }
        7 => 0,
        _ => unsafe { GetLastError() }.max(1),
    }
}
