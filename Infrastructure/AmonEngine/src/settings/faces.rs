#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Debug)]
pub struct Mark {
    kind: i32,
    ink: i32,
    x: f64,
    y: f64,
    w: f64,
    h: f64,
    radius: f64,
    weight: f64,
}

/// # Safety
/// `out` addresses `capacity` writable marks. Coordinates are DIPs. Brushes come
/// from the same live Windows/WPF resources as the text, including high contrast.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_settings_face(
    face: i32,
    w: f64,
    h: f64,
    radius: f64,
    edge: f64,
    checked: i32,
    out: *mut Mark,
    capacity: i32,
) -> i32 {
    if out.is_null()
        || capacity < 4
        || !(0..=4).contains(&face)
        || ![w, h, radius, edge]
            .iter()
            .all(|n| n.is_finite() && *n >= 0.)
    {
        return -1;
    }
    if w == 0. || h == 0. {
        return 0;
    }
    let mut ops = [Mark::default(); 4];
    let count = compose(face, w, h, radius, edge, checked, &mut ops);
    unsafe { out.copy_from_nonoverlapping(ops.as_ptr(), count) };
    count as i32
}

fn compose(
    face: i32,
    w: f64,
    h: f64,
    radius: f64,
    edge: f64,
    checked: i32,
    ops: &mut [Mark; 4],
) -> usize {
    let radius = radius.min(w / 2.).min(h / 2.);
    let edge = edge.min(w).min(h);
    let rect = |kind, ink, x, y, w, h, radius, weight| Mark {
        kind,
        ink,
        x,
        y,
        w,
        h,
        radius,
        weight,
    };
    ops[0] = rect(0, 0, 0., 0., w, h, radius, 0.);
    if face == 1 {
        // Header: round the two upper corners; reserve the selection stripe below.
        ops[1] = rect(0, 0, 0., h / 2., w, h / 2., 0., 0.);
        ops[2] = rect(0, 1, 0., h - edge, w, edge, 0., 0.);
        return 3;
    }

    if face == 3 {
        // Slider rail, centered within the larger pointer hit target.
        let height = 4_f64.min(h);
        ops[0] = rect(0, 0, 0., (h - height) / 2., w, height, 1., 0.);
        return 1;
    }
    ops[1] = rect(
        1,
        1,
        edge / 2.,
        edge / 2.,
        w - edge,
        h - edge,
        (radius - edge / 2.).max(0.),
        edge,
    );
    if face == 2 && checked != 0 {
        let tick = |x1, y1, x2, y2| {
            rect(
                2,
                2,
                x1 * w,
                y1 * h,
                x2 * w,
                y2 * h,
                0.,
                (w.min(h) / 9.).min(2.),
            )
        };
        ops[2] = tick(0.18, 0.48, 0.4, 0.7);
        ops[3] = tick(0.4, 0.7, 0.81, 0.29);
        return 4;
    }
    if edge > 0. { 2 } else { 1 }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejected_or_empty_faces_do_not_touch_output() {
        let sentinel = Mark {
            kind: -12,
            ..Mark::default()
        };
        let mut out = [sentinel; 4];
        for (face, width, capacity, expected) in [
            (0, 100., 3, -1),
            (12, 100., 4, -1),
            (2, f64::NAN, 4, -1),
            (2, 0., 4, 0),
        ] {
            assert_eq!(
                unsafe {
                    amon_settings_face(face, width, 18., 3., 1., 1, out.as_mut_ptr(), capacity)
                },
                expected
            );
            assert_eq!(out, [sentinel; 4]);
        }
        assert_eq!(
            unsafe { amon_settings_face(3, 100., 24., 1., 0., 0, out.as_mut_ptr(), 4) },
            1
        );
        assert_eq!(out[1..], [sentinel; 3]);
    }
}
