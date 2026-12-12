use super::{GetCurrentProcessId, INVALID, Identity, IsWindowVisible, STALE, live};
use std::{ffi::c_void, ptr};

// Documented IVirtualDesktopManager and CLSID_VirtualDesktopManager (shobjidl_core.h).
#[repr(C)]
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct Guid {
    a: u32,
    b: u16,
    c: u16,
    d: [u8; 8],
}
const CLASS: Guid = Guid {
    a: 0xaa509086,
    b: 0x5ca9,
    c: 0x4c25,
    d: [0x8f, 0x95, 0x58, 0x9d, 0x3c, 0x07, 0xb4, 0x8a],
};
const IID: Guid = Guid {
    a: 0xa5cd92ff,
    b: 0x29be,
    c: 0x454c,
    d: [0x8d, 0x04, 0xd8, 0x28, 0x79, 0xfb, 0x3f, 0x1b],
};
const EMPTY: Guid = Guid {
    a: 0,
    b: 0,
    c: 0,
    d: [0; 8],
};
#[repr(C)]
struct Interface {
    v: *const VTable,
}
#[repr(C)]
struct VTable {
    query: unsafe extern "system" fn(*mut Interface, *const Guid, *mut *mut c_void) -> i32,
    add_ref: unsafe extern "system" fn(*mut Interface) -> u32,
    release: unsafe extern "system" fn(*mut Interface) -> u32,
    on_current: unsafe extern "system" fn(*mut Interface, isize, *mut i32) -> i32,
    desktop_id: unsafe extern "system" fn(*mut Interface, isize, *mut Guid) -> i32,
    move_window: unsafe extern "system" fn(*mut Interface, isize, *const Guid) -> i32,
}
#[link(name = "ole32")]
unsafe extern "system" {
    fn CoInitializeEx(reserved: *mut c_void, coinit: u32) -> i32;
    fn CoUninitialize();
    fn CoCreateInstance(
        class: *const Guid,
        outer: *mut c_void,
        context: u32,
        iid: *const Guid,
        object: *mut *mut Interface,
    ) -> i32;
}
struct Apartment(bool);
impl Drop for Apartment {
    fn drop(&mut self) {
        if self.0 {
            unsafe { CoUninitialize() }
        }
    }
}
struct Manager {
    p: *mut Interface,
    _apartment: Apartment,
}
impl Drop for Manager {
    fn drop(&mut self) {
        unsafe { ((*(*self.p).v).release)(self.p) };
    }
}
impl Manager {
    fn open() -> Result<Self, i32> {
        let hr = unsafe { CoInitializeEx(ptr::null_mut(), 0) };
        // WPF's STA is already initialized. Do not change it or uninitialize it.
        if hr < 0 && hr != 0x80010106u32 as i32 {
            return Err(hr);
        }
        let apartment = Apartment(hr >= 0);
        let mut p = ptr::null_mut();
        let hr = unsafe { CoCreateInstance(&CLASS, ptr::null_mut(), 1 | 4, &IID, &mut p) };
        if hr < 0 {
            return Err(hr);
        }
        if p.is_null() {
            return Err(0x80004003u32 as i32);
        }
        Ok(Self {
            p,
            _apartment: apartment,
        })
    }
    fn id(&self, hwnd: isize) -> Result<Guid, i32> {
        let mut id = EMPTY;
        let hr = unsafe { ((*(*self.p).v).desktop_id)(self.p, hwnd, &mut id) };
        if hr < 0 {
            Err(hr)
        } else if id == EMPTY {
            Err(0x80070490u32 as i32) // No assigned desktop; distinct from invalid arguments or access failure.
        } else {
            Ok(id)
        }
    }
    fn current(&self, hwnd: isize) -> Result<bool, i32> {
        let mut active = 0;
        let hr = unsafe { ((*(*self.p).v).on_current)(self.p, hwnd, &mut active) };
        if hr < 0 { Err(hr) } else { Ok(active != 0) }
    }
}

/// # Safety
/// `out` addresses a writable GUID. No COM pointer crosses the thread or FFI boundary.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_window_desktop_id(target: Identity, out: *mut Guid) -> i32 {
    if out.is_null() {
        return INVALID;
    }
    if !live(target) {
        return STALE;
    }
    match Manager::open().and_then(|m| m.id(target.hwnd)) {
        Ok(id) if live(target) => {
            unsafe { out.write(id) };
            0
        }
        Ok(_) => STALE,
        Err(hr) => hr,
    }
}
/// # Safety
/// `out` addresses one writable i32 (0 or 1).
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_window_on_desktop(target: Identity, out: *mut i32) -> i32 {
    if out.is_null() {
        return INVALID;
    }
    if !live(target) {
        return STALE;
    }
    match Manager::open().and_then(|m| m.current(target.hwnd)) {
        Ok(active) if live(target) => {
            unsafe { out.write(i32::from(active)) };
            0
        }
        Ok(_) => STALE,
        Err(hr) => hr,
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_desktop_place_owned(
    target: Identity,
    previous: Guid,
    desktop: Guid,
    cancel: Option<super::Cancel>,
) -> i32 {
    let Some(cancel) = cancel else { return INVALID };
    if previous == EMPTY || desktop == EMPTY || target.process != unsafe { GetCurrentProcessId() } {
        return INVALID;
    }
    let hidden = || live(target) && unsafe { IsWindowVisible(target.hwnd) } == 0;
    if !hidden() {
        return STALE;
    }
    let manager = match Manager::open() {
        Ok(m) => m,
        Err(hr) => return hr,
    };
    let current = match manager.id(target.hwnd) {
        Ok(id) => id,
        Err(hr) => return hr,
    };
    if current != previous || !hidden() {
        return STALE;
    }
    if current != desktop {
        if cancel() != 0 {
            return super::CANCELLED;
        }
        if !hidden() {
            return STALE;
        }
        let hr = unsafe { ((*(*manager.p).v).move_window)(manager.p, target.hwnd, &desktop) };
        if hr < 0 {
            return hr;
        }
    }
    confirm_membership(
        || {
            if cancel() != 0 {
                return Err(super::CANCELLED);
            }
            if !hidden() {
                return Err(STALE);
            }
            let placed = manager.id(target.hwnd)? == desktop && manager.current(target.hwnd)?;
            if cancel() != 0 || !hidden() {
                return Err(STALE);
            }
            Ok(placed)
        },
        || std::thread::sleep(std::time::Duration::from_millis(30)),
    )
}

// Shell can accept a move before membership settles. Never retry the move or a failed COM call.
fn confirm_membership(mut read: impl FnMut() -> Result<bool, i32>, mut wait: impl FnMut()) -> i32 {
    for attempt in 0..6 {
        match read() {
            Ok(true) => return 0,
            Ok(false) if attempt < 5 => wait(),
            Ok(false) => break,
            Err(hr) => return hr,
        }
    }
    STALE
}

/// # Safety
/// `ids` and `matches` address `count` disjoint input identities and output bytes respectively.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_desktop_card_members(
    desktop: Guid,
    ids: *const Identity,
    count: i32,
    matches: *mut u8,
) -> i32 {
    let Some(ids) = (unsafe { crate::input(ids, count) }) else {
        return INVALID;
    };
    if ids.is_empty() {
        return 0;
    }
    if matches.is_null() || desktop == EMPTY {
        return INVALID;
    }
    let m = match Manager::open() {
        Ok(m) => m,
        Err(hr) => return hr,
    };
    for (i, &id) in ids.iter().enumerate() {
        let current = if live(id) && m.id(id.hwnd) == Ok(desktop) {
            match m.current(id.hwnd) {
                Ok(true) => live(id),
                Ok(false) => false,
                Err(hr) => return hr,
            }
        } else {
            false
        };
        unsafe { matches.add(i).write(u8::from(current)) };
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn delayed_membership_is_read_again_but_denial_and_expiry_do_not_succeed() {
        let mut replies = [Ok(false), Ok(true)].into_iter();
        let mut waits = 0;
        assert_eq!(
            confirm_membership(|| replies.next().unwrap(), || waits += 1),
            0
        );
        assert_eq!(waits, 1);
        assert_eq!(
            confirm_membership(|| Err(-1), || panic!("retried error")),
            -1
        );
        assert_eq!(confirm_membership(|| Ok(false), || waits += 1), STALE);
        assert_eq!(waits, 6);
    }
}
