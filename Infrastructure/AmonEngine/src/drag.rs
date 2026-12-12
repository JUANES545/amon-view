use crate::input;

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct Rect {
    l: i32,
    t: i32,
    r: i32,
    b: i32,
}
#[derive(Clone, Copy)]
#[repr(C)]
pub struct Gesture {
    w: i32,
    h: i32,
    gx: i32,
    gy: i32,
}
#[derive(Clone, Copy)]
#[repr(C)]
pub struct Surface {
    monitor: Rect,
    source_w: i32,
    source_h: i32,
}
#[derive(Default)]
#[repr(C)]
pub struct Fragment {
    destination: Rect,
    source: Rect,
    visible: i32,
}

/// # Safety
/// `out` addresses one writable gesture; the caller owns it for the gesture's duration.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_drag_begin(
    tw: f64,
    th: f64,
    ow: i32,
    oh: i32,
    gx: f64,
    gy: f64,
    out: *mut Gesture,
) -> i32 {
    if out.is_null() {
        return -1;
    }
    if !(tw + th + gx + gy).is_finite()
        || tw <= 0.0
        || th <= 0.0
        || ow <= 0
        || oh <= 0
        || !(0.0..=1.0).contains(&gx)
        || !(0.0..=1.0).contains(&gy)
    {
        return -30;
    }
    let mut w = tw.min(f64::from(ow) * 0.7);
    let mut h = w * th / tw;
    let cap = f64::from(oh) * 0.7;
    if h > cap {
        w *= cap / h;
        h = cap;
    }
    let w = (w.round() as i32).max(1);
    let h = (h.round() as i32).max(1);
    unsafe {
        out.write(Gesture {
            w,
            h,
            gx: (f64::from(w) * gx).round() as i32,
            gy: (f64::from(h) * gy).round() as i32,
        })
    };
    0
}

fn at(g: Gesture, x: i32, y: i32) -> Option<Rect> {
    let l = x.checked_sub(g.gx)?;
    let t = y.checked_sub(g.gy)?;
    Some(Rect {
        l,
        t,
        r: l.checked_add(g.w)?,
        b: t.checked_add(g.h)?,
    })
}

fn clip(image: Rect, g: Gesture, s: Surface) -> Result<Fragment, i32> {
    let m = s.monitor;
    if m.l >= m.r || m.t >= m.b || s.source_w <= 0 || s.source_h <= 0 {
        return Err(-32);
    }
    let l = image.l.max(m.l);
    let t = image.t.max(m.t);
    let r = image.r.min(m.r);
    let b = image.b.min(m.b);
    if l >= r || t >= b {
        return Ok(Fragment::default());
    }
    let map = |v, origin, src, extent| {
        (((i64::from(v) - i64::from(origin)) * i64::from(src) + i64::from(extent) / 2)
            / i64::from(extent)) as i32
    };
    let source = Rect {
        l: map(l, image.l, s.source_w, g.w),
        t: map(t, image.t, s.source_h, g.h),
        r: map(r, image.l, s.source_w, g.w),
        b: map(b, image.t, s.source_h, g.h),
    };
    if source.l == source.r || source.t == source.b {
        return Err(-33);
    }
    Ok(Fragment {
        destination: Rect {
            l: l.wrapping_sub(m.l),
            t: t.wrapping_sub(m.t),
            r: r.wrapping_sub(m.l),
            b: b.wrapping_sub(m.t),
        },
        source,
        visible: 1,
    })
}

/// # Safety
/// `g` comes from begin; `surfaces`/`out` address `n` input/output slots respectively.
/// All outputs must be writable and disjoint. Ignore them on failure.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_drag_frame(
    g: Gesture,
    x: i32,
    y: i32,
    surfaces: *const Surface,
    n: i32,
    out: *mut Fragment,
    image: *mut Rect,
    destination: *mut i32,
) -> i32 {
    let Some(surfaces) = (unsafe { input(surfaces, n) }) else {
        return -1;
    };
    if (n > 0 && out.is_null()) || image.is_null() || destination.is_null() || g.w <= 0 || g.h <= 0
    {
        return -1;
    }
    let Some(rect) = at(g, x, y) else { return -31 };
    let mut hit = -1;
    for (i, &s) in surfaces.iter().enumerate() {
        let m = s.monitor;
        if hit < 0 && x >= m.l && x < m.r && y >= m.t && y < m.b {
            hit = i as i32;
        }
        match clip(rect, g, s) {
            Ok(f) => unsafe { out.add(i).write(f) },
            Err(status) => return status,
        }
    }
    unsafe {
        image.write(rect);
        destination.write(hit);
    }
    0
}
