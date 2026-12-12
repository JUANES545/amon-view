// Shared Win32 ABI for discovery and guarded moves (POINT, RECT, WINDOWPLACEMENT).
#[derive(Clone, Copy, Default, PartialEq, Eq)]
#[repr(C)]
pub struct Point {
    pub x: i32,
    pub y: i32,
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
#[repr(C)]
pub struct Rect {
    pub l: i32,
    pub t: i32,
    pub r: i32,
    pub b: i32,
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
#[repr(C)]
pub struct Placement {
    pub length: u32,
    pub flags: u32,
    pub show: u32,
    pub min: Point,
    pub max: Point,
    pub normal: Rect,
}

#[link(name = "user32")]
unsafe extern "system" {
    pub fn GetWindowPlacement(hwnd: isize, placement: *mut Placement) -> i32;
    pub fn GetWindowRect(hwnd: isize, rect: *mut Rect) -> i32;
}
