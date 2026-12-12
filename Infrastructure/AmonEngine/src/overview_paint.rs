// Retained vector paint in DIPs. No HWNDs, strings, icon handles or callbacks cross this ABI.
#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Op {
    kind: u32,
    ink: u32,
    x: f64,
    y: f64,
    w: f64,
    h: f64,
    radius: f64,
    weight: f64,
    opacity: f64,
}

const MAX_OPS: usize = 12;
const SELECTED: u32 = 1;
const HOVER: u32 = 2;
const PRESSED: u32 = 4;
const FOCUS: u32 = 8;
const OUTLINE: u32 = 16;
const ICON: u32 = 32;
const CONTRAST: u32 = 64;
const DISABLED: u32 = 128;
const OPAQUE_SHELF: u32 = 256;

#[derive(Clone, Copy)]
#[repr(u32)]
enum Ink {
    Transparent,
    White,
    Graphite,
    Dock,
    Raised,
    Text,
    Secondary,
    Emphasis,
    Accent,
    Window,
    WindowText,
    Highlight,
    HighlightText,
    Search,
    SearchEdge,
    SearchFocus,
    Badge,
}

#[derive(Clone, Copy)]
#[repr(u32)]
enum Mark {
    Fill,
    Stroke,
    Dashes,
    Line,
    Label,
    Image,
}

struct Scene {
    ops: [Op; MAX_OPS],
    len: usize,
}

impl Scene {
    fn add(&mut self, kind: Mark, ink: Ink, [x, y, w, h]: [f64; 4], radius: f64, weight: f64) {
        if !matches!(kind, Mark::Line) && (w <= 0.0 || h <= 0.0) {
            return;
        }
        self.ops[self.len] = Op {
            kind: kind as u32,
            ink: ink as u32,
            x,
            y,
            w,
            h,
            radius,
            weight,
            opacity: 1.0,
        };
        self.len += 1;
    }

    fn line(&mut self, ink: Ink, points: [f64; 4], weight: f64) {
        self.add(Mark::Line, ink, points, 0.0, weight);
    }
}

fn compose(face: u32, w: f64, h: f64, state: u32) -> Option<Scene> {
    use Ink::*;
    use Mark::*;
    if !w.is_finite() || !h.is_finite() || w <= 0.0 || h <= 0.0 || state > 511 {
        return None;
    }
    let has = |flag| state & flag != 0;
    let themed = |regular, system| if has(CONTRAST) { system } else { regular };
    let text = themed(Text, WindowText);
    let edge = themed(Accent, Highlight);
    let inset = |i| [i, i, w - 2.0 * i, h - 2.0 * i];
    let mut s = Scene {
        ops: [Op::default(); MAX_OPS],
        len: 0,
    };
    match face {
        0 => {
            // Minimized shelf, including the header above its scroll viewport.
            let background = if has(OPAQUE_SHELF) { Graphite } else { Dock };
            s.add(Fill, themed(background, Window), inset(0.0), 20.0, 0.0);
            s.add(
                Label,
                themed(Secondary, WindowText),
                [12.0, 10.0, w - 24.0, 16.0],
                0.0,
                12.0,
            );
        }
        1 => {
            let selected = has(SELECTED);
            let bg = if selected {
                themed(Emphasis, Highlight)
            } else if has(HOVER | PRESSED) {
                themed(Emphasis, Window)
            } else {
                themed(Raised, Window)
            };
            let fg = if selected {
                themed(Text, HighlightText)
            } else {
                text
            };
            s.add(Fill, Transparent, inset(0.0), 0.0, 0.0);
            s.add(Fill, bg, inset(0.0), 10.0, 0.0);
            if selected && has(OUTLINE) {
                s.add(Stroke, themed(White, HighlightText), inset(3.0), 7.0, 2.0);
            }
            let cy = h / 2.0;
            // The close button already occupies a separate column. On a narrow tile keep the check legible.
            if !selected || w >= 60.0 {
                if has(ICON) {
                    s.add(Image, fg, [10.0, cy - 12.0, 24.0, 24.0], 0.0, 0.0);
                } else {
                    s.add(Stroke, fg, [11.0, cy - 10.0, 21.0, 19.0], 1.0, 1.5);
                    s.line(fg, [11.0, cy - 5.0, 32.0, cy - 5.0], 1.5);
                }
            }
            s.add(Label, fg, [44.0, 0.0, w - 70.0, h], 0.0, 14.0);
            if selected {
                s.line(fg, [w - 24.0, cy, w - 20.0, cy + 4.0], 2.0);
                s.line(fg, [w - 20.0, cy + 4.0, w - 13.0, cy - 5.0], 2.0);
            }
            if has(FOCUS) {
                s.add(Dashes, themed(White, WindowText), inset(0.5), 10.0, 1.0);
            }
        }
        2 => {
            // Outside the preview only; never fill its DWM content rectangle.
            s.add(Stroke, edge, inset(1.5), 6.5, 3.0);
            s.add(Stroke, themed(Graphite, Window), inset(4.0), 4.0, 2.0);
        }
        3 => {
            let fg = themed(Graphite, WindowText);
            let border = if has(HOVER) {
                edge
            } else {
                themed(Graphite, Highlight)
            };
            let stroke = if has(HOVER) { 2.5 } else { 1.5 };
            let r = w.min(h) / 2.0;
            s.add(Fill, Transparent, inset(0.0), 0.0, 0.0);
            s.add(Fill, themed(Text, Window), inset(0.0), r, 0.0);
            s.add(Stroke, border, inset(stroke / 2.0), r, stroke);
            if has(PRESSED) {
                for op in &mut s.ops[..s.len] {
                    op.opacity = 0.7;
                }
            }
            let (x, y) = (w / 2.0, h / 2.0);
            s.line(fg, [x - 5.0, y - 5.0, x + 5.0, y + 5.0], 1.75);
            s.line(fg, [x + 5.0, y - 5.0, x - 5.0, y + 5.0], 1.75);
            if has(FOCUS) {
                s.add(Dashes, fg, inset(2.5), r, 1.0);
            }
            if has(DISABLED) {
                for op in &mut s.ops[..s.len] {
                    op.opacity *= 0.5;
                }
            }
        }
        4 | 5 => {
            let field = face == 4;
            let radius = if field { 12.0 } else { 6.0 };
            s.add(Fill, themed(Search, Window), inset(0.0), radius, 0.0);
            if field {
                let edge = if has(FOCUS) {
                    themed(SearchFocus, Highlight)
                } else {
                    themed(SearchEdge, WindowText)
                };
                s.add(Stroke, edge, inset(1.0), radius - 1.0, 2.0);
                let cy = h / 2.0;
                s.add(Stroke, text, [13.0, cy - 8.0, 12.0, 12.0], 6.0, 2.0);
                s.line(text, [23.5, cy + 2.5, 30.0, cy + 9.0], 2.0);
                s.add(
                    Fill,
                    themed(Badge, Window),
                    [w - 42.0, cy - 10.0, 30.0, 20.0],
                    4.0,
                    0.0,
                );
                s.add(Label, text, [w - 36.0, cy - 10.0, 24.0, 20.0], 0.0, 12.0);
            }
        }
        _ => return None,
    }
    Some(s)
}

/// # Safety
/// `output` addresses `capacity` writable, aligned `Op` slots. No pointers are retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_overview_paint(
    face: u32,
    w: f64,
    h: f64,
    state: u32,
    output: *mut Op,
    capacity: usize,
) -> i32 {
    let Some(scene) = compose(face, w, h, state) else {
        return -1;
    };
    if output.is_null() || capacity < scene.len {
        return -2;
    }
    unsafe { std::ptr::copy_nonoverlapping(scene.ops.as_ptr(), output, scene.len) };
    scene.len as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn suppressing_a_selected_shelf_ring_preserves_the_check_and_keyboard_focus() {
        let marks = |flags| {
            let s = compose(1, 150.0, 46.0, SELECTED | FOCUS | CONTRAST | ICON | flags).unwrap();
            s.ops[..s.len]
                .iter()
                .map(|op| (op.kind, op.ink))
                .collect::<Vec<_>>()
        };
        let mut outlined = marks(OUTLINE);
        let ring = (Mark::Stroke as u32, Ink::HighlightText as u32);
        assert!(outlined.contains(&ring));
        outlined.retain(|op| *op != ring);
        assert_eq!(outlined, marks(0));
        assert!(outlined.contains(&(Mark::Dashes as u32, Ink::WindowText as u32)));
        assert!(outlined.contains(&(Mark::Line as u32, Ink::HighlightText as u32)));
    }

    #[test]
    fn rejection_does_not_write_a_partial_scene() {
        let mut out = Op::default();
        assert_eq!(
            unsafe { amon_overview_paint(2, 200.0, 120.0, 0, &mut out, 1) },
            -2
        );
        assert_eq!(out.weight, 0.0);
        assert!(compose(2, f64::NAN, 1.0, 0).is_none());
    }

    #[test]
    fn shelf_honors_reduced_effects_and_the_system_palette() {
        let surface = |state| compose(0, 264.0, 88.0, state).unwrap().ops[0].ink;
        assert_eq!(surface(0), Ink::Dock as u32);
        assert_eq!(surface(OPAQUE_SHELF), Ink::Graphite as u32);
        assert_eq!(surface(OPAQUE_SHELF | CONTRAST), Ink::Window as u32);
    }
}
