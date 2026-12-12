use std::os::windows::io::{FromRawHandle, OwnedHandle};
use std::ptr;

const SIGNAL: u8 = 1;
const ABORTED: u32 = 995;
const BROKEN_PIPE: u32 = 109;
const INVALID: u32 = 87;
const INFINITE: u32 = u32::MAX;

#[repr(C)]
#[derive(Default)]
struct Overlapped {
    internal: usize,
    internal_high: usize,
    offset: u64,
    event: isize,
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLastError() -> u32;
    fn GetCurrentProcessId() -> u32;
    fn GetNamedPipeClientSessionId(pipe: isize, session: *mut u32) -> i32;
    fn GetNamedPipeServerProcessId(pipe: isize, pid: *mut u32) -> i32;
    fn CreateEventW(attr: usize, manual: i32, initial: i32, name: *const u16) -> isize;
    fn WaitForSingleObject(handle: isize, milliseconds: u32) -> u32;
    fn WaitForMultipleObjects(n: u32, handles: *const isize, all: i32, milliseconds: u32) -> u32;
    fn ReadFile(h: isize, data: *mut u8, size: u32, n: *mut u32, op: *mut Overlapped) -> i32;
    fn WriteFile(h: isize, data: *const u8, size: u32, n: *mut u32, op: *mut Overlapped) -> i32;
    fn CancelIoEx(h: isize, op: *mut Overlapped) -> i32;
    fn GetOverlappedResult(h: isize, op: *mut Overlapped, n: *mut u32, wait: i32) -> i32;
}

#[link(name = "user32")]
unsafe extern "system" {
    fn AllowSetForegroundWindow(pid: u32) -> i32;
}

fn last_error() -> u32 {
    unsafe { GetLastError() }.max(1)
}

// Keep the event, OVERLAPPED and single wire byte live until the kernel completes
// the operation, including cancellation. The low event bit suppresses delivery
// to the BCL pipe's completion port: it must never receive our stack OVERLAPPED.
fn transfer(pipe: isize, stop: isize, byte: &mut u8, write: bool) -> Result<(), u32> {
    match unsafe { WaitForSingleObject(stop, 0) } {
        258 => (),
        0 => return Err(ABORTED),
        _ => return Err(last_error()),
    }
    let event = unsafe { CreateEventW(0, 1, 0, ptr::null()) };
    if event == 0 {
        return Err(last_error());
    }
    let _event = unsafe { OwnedHandle::from_raw_handle(event as _) };
    let mut op = Overlapped {
        event: event | 1,
        ..Overlapped::default()
    };
    let op = &raw mut op;
    let mut count = 0;
    let started = unsafe {
        if write {
            WriteFile(pipe, byte, 1, ptr::null_mut(), op)
        } else {
            ReadFile(pipe, byte, 1, ptr::null_mut(), op)
        }
    };
    if started == 0 {
        let error = last_error();
        if error != 997 {
            return Err(error);
        } // ERROR_IO_PENDING
        let wait = unsafe { WaitForMultipleObjects(2, [stop, event].as_ptr(), 0, INFINITE) };
        if wait != 1 {
            let error = if wait == 0 { ABORTED } else { last_error() };
            unsafe {
                CancelIoEx(pipe, op);
                GetOverlappedResult(pipe, op, &mut count, 1);
            }
            return Err(error);
        }
    }
    if unsafe { GetOverlappedResult(pipe, op, &mut count, 0) } == 0 {
        return Err(last_error());
    }
    if count == 1 { Ok(()) } else { Err(BROKEN_PIPE) }
}

/// # Safety
/// `mutex` is a borrowed, user/session-scoped mutex from the BCL. Called on the
/// UI thread which releases it on exit. Only `owned == 1` requires a release.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_instance_claim(mutex: isize, owned: *mut i32) -> u32 {
    if mutex == 0 || owned.is_null() {
        return INVALID;
    }
    let result = unsafe { WaitForSingleObject(mutex, 0) };
    unsafe { owned.write(i32::from(matches!(result, 0 | 0x80))) };
    match result {
        0 | 0x80 | 258 => 0,
        _ => last_error(),
    }
}

/// # Safety
/// `pipe` is a connected, current-user-only overlapped client. `stop` is the
/// launcher's deadline event. Both handles stay open for this call only.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_activation_request(
    pipe: isize,
    stop: isize,
    warning: *mut i32,
) -> u32 {
    if pipe == 0 || stop == 0 || warning.is_null() {
        return INVALID;
    }
    let mut pid = 0;
    let result = if unsafe { GetNamedPipeServerProcessId(pipe, &mut pid) } == 0 || pid == 0 {
        1
    } else if pid != unsafe { GetCurrentProcessId() }
        && unsafe { AllowSetForegroundWindow(pid) } == 0
    {
        2
    } else {
        0
    };
    unsafe { warning.write(result) };
    let mut byte = SIGNAL;
    match transfer(pipe, stop, &mut byte, true).and_then(|_| transfer(pipe, stop, &mut byte, false))
    {
        Ok(()) if byte == SIGNAL => 0,
        Ok(()) => 13, // ERROR_INVALID_DATA: never accept a different acknowledgment.
        Err(e) => e,
    }
}

/// # Safety
/// `pipe` is a connected, current-user-only overlapped server; `stop` covers
/// shutdown and this request's deadline. No handles or pointers are retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_activation_receive(
    pipe: isize,
    stop: isize,
    session: u32,
    dispatch: *mut i32,
) -> u32 {
    if pipe == 0 || stop == 0 || dispatch.is_null() {
        return INVALID;
    }
    unsafe { dispatch.write(0) };
    let mut client = 0;
    if unsafe { GetNamedPipeClientSessionId(pipe, &mut client) } == 0 || client != session {
        return 0;
    }
    let mut byte = 0;
    match transfer(pipe, stop, &mut byte, false) {
        Ok(()) => {
            unsafe { dispatch.write(i32::from(byte == SIGNAL)) };
            0
        }
        Err(BROKEN_PIPE) => 0,
        Err(e) => e,
    }
}

/// Only after dispatch succeeds: acknowledge, then keep the pipe alive until the
/// launcher consumes the byte and closes its end (or the same deadline expires).
///
/// # Safety
/// Both handles are borrowed as for `amon_activation_receive`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_activation_ack(pipe: isize, stop: isize) -> u32 {
    if pipe == 0 || stop == 0 {
        return INVALID;
    }
    let mut byte = SIGNAL;
    if let Err(e) = transfer(pipe, stop, &mut byte, true) {
        return e;
    }
    match transfer(pipe, stop, &mut byte, false) {
        Ok(()) | Err(BROKEN_PIPE) => 0,
        Err(e) => e,
    }
}
