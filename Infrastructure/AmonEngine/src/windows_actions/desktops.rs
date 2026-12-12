use super::{GetCurrentProcessId, GetForegroundWindow, INVALID, Identity, error, live};
use std::{mem::size_of, ptr};

const ROOT: &str = r"Software\Microsoft\Windows\CurrentVersion\Explorer";
const NOT_FOUND: i32 = 2;
const INCONSISTENT: i32 = 13;
const MAX_DESKTOPS: usize = 128;
type Id = [u8; 16];

#[link(name = "advapi32")]
unsafe extern "system" {
    fn RegGetValueW(
        key: isize,
        sub: *const u16,
        name: *const u16,
        flags: u32,
        kind: *mut u32,
        bytes: *mut u8,
        size: *mut u32,
    ) -> i32;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn binary(sub: &[u16], name: &[u16], buffer: &mut [u8]) -> Result<usize, i32> {
    let mut size = buffer.len() as u32;
    let status = unsafe {
        RegGetValueW(
            -2147483647,
            sub.as_ptr(),
            name.as_ptr(),
            8,
            ptr::null_mut(),
            buffer.as_mut_ptr(),
            &mut size,
        )
    };
    if status != 0 {
        Err(status)
    } else if size as usize > buffer.len() {
        Err(INCONSISTENT)
    } else {
        Ok(size as usize)
    }
}
fn stable() -> Result<(Vec<Id>, Id), i32> {
    let sub = wide(&format!(r"{ROOT}\VirtualDesktops"));
    let ids = wide("VirtualDesktopIDs");
    let active = wide("CurrentVirtualDesktop");
    let read_ids = || {
        let mut data = [0u8; MAX_DESKTOPS * 16];
        let n = binary(&sub, &ids, &mut data)?;
        if n == 0 || n % 16 != 0 {
            return Err(INCONSISTENT);
        }
        let mut list = Vec::<Id>::with_capacity(n / 16);
        for &id in data[..n].as_chunks::<16>().0 {
            if id == [0; 16] || list.contains(&id) {
                return Err(INCONSISTENT);
            }
            list.push(id);
        }
        Ok(list)
    };
    let read_active = || {
        let mut id = [0; 16];
        let n = match binary(&sub, &active, &mut id) {
            Err(NOT_FOUND) => {
                let mut session = 0;
                if unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut session) } == 0 {
                    return Err(error());
                }
                binary(
                    &wide(&format!(r"{ROOT}\SessionInfo\{session}\VirtualDesktops")),
                    &active,
                    &mut id,
                )?
            }
            other => other?,
        };
        if n != 16 { Err(INCONSISTENT) } else { Ok(id) }
    };
    let list = read_ids()?;
    let id = read_active()?;
    if list != read_ids()? || id != read_active()? || !list.contains(&id) {
        return Err(INCONSISTENT);
    }
    Ok((list, id))
}

/// # Safety
/// `ids` addresses `capacity` writable GUIDs; `active` and `count` are disjoint writable outputs.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_desktop_read(
    ids: *mut Id,
    capacity: i32,
    active: *mut Id,
    count: *mut i32,
) -> i32 {
    if capacity != MAX_DESKTOPS as i32 || ids.is_null() || active.is_null() || count.is_null() {
        return INVALID;
    }
    match stable() {
        Ok((list, id)) => {
            unsafe {
                ptr::copy_nonoverlapping(list.as_ptr(), ids, list.len());
                active.write(id);
                count.write(list.len() as i32)
            };
            0
        }
        Err(e) => e,
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Key {
    vk: u16,
    scan: u16,
    flags: u32,
    time: u32,
    extra: usize,
}
// Win64 INPUT is 40 bytes: INPUT_KEYBOARD and the union sized for MOUSEINPUT.
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Input {
    kind: u32,
    key: Key,
    tail: u64,
}
const _: () = assert!(size_of::<Input>() == 40 && std::mem::offset_of!(Input, key) == 8);
#[link(name = "user32")]
unsafe extern "system" {
    fn SendInput(count: u32, inputs: *const Input, size: i32) -> u32;
}
#[repr(C)]
#[derive(Default)]
pub struct ChordResult {
    sent: u32,
    error: i32,
    cleanup_error: i32,
}

/// # Safety
/// `out` addresses one writable result. Only the existing single-hop and create chords are accepted.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_desktop_chord(
    expected: Identity,
    action: i32,
    cancel: Option<super::Cancel>,
    out: *mut ChordResult,
) -> i32 {
    let Some(cancel) = cancel else { return INVALID };
    if out.is_null() {
        return INVALID;
    }
    let (vk, flags) = match action {
        -1 => (0x25, 1),
        1 => (0x27, 1),
        0 => (0x44, 0),
        _ => return INVALID,
    };
    let key = |vk, flags| Input {
        kind: 1,
        key: Key {
            vk,
            flags,
            ..Default::default()
        },
        ..Default::default()
    };
    let chord = [
        key(0xa2, 0),
        key(0x5b, 1),
        key(vk, flags),
        key(vk, flags | 2),
        key(0x5b, 3),
        key(0xa2, 2),
    ];
    let mut r = ChordResult::default();
    if cancel() != 0 {
        return super::CANCELLED;
    }
    if expected.process != unsafe { GetCurrentProcessId() }
        || !live(expected)
        || unsafe { GetForegroundWindow() } != expected.hwnd
    {
        unsafe { out.write(r) };
        return 0;
    }
    let stride = size_of::<Input>() as i32;
    r.sent = unsafe { SendInput(6, chord.as_ptr(), stride) };
    if r.sent != 6 {
        r.error = error();
        let n = r.sent.min(6u32.saturating_sub(r.sent)) as usize;
        if n != 0 && unsafe { SendInput(n as u32, chord[6 - n..].as_ptr(), stride) } != n as u32 {
            r.cleanup_error = error();
        }
    }
    unsafe { out.write(r) };
    0
}
