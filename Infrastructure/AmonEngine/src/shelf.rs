#[derive(Default)]
#[repr(C)]
pub struct Shelf {
    width: f64,
    height: f64,
    top: f64,
    item_width: f64,
    gutter: f64,
    columns: i32,
    rows: i32,
    scrolls: i32,
}

fn calculate(w: f64, h: f64, n: i32, scrollbar: f64) -> Result<Shelf, i32> {
    if n < 0 || !(w + h + scrollbar).is_finite() || w <= 0.0 || h <= 0.0 || scrollbar < 0.0 {
        return Err(-20);
    }
    if n == 0 {
        return Ok(Shelf::default());
    }
    if 112.0 > h * 0.35 {
        return Err(-21);
    }
    let available = w - 32.0;
    let max_rows = if 166.0 <= h * 0.35 { 2 } else { 1 };
    let columns_for =
        |gutter| n.min((((available - 24.0 - gutter + 8.0) / 248.0) as i32).clamp(1, 4));
    let mut columns = columns_for(0.0);
    let scrolls = n > columns * max_rows;
    let gutter = if scrolls { scrollbar } else { 0.0 };
    if scrolls {
        columns = columns_for(gutter);
    }
    let item_width = 240.0_f64
        .min((available - 24.0 - gutter - f64::from((columns - 1) * 8)) / f64::from(columns));
    if item_width < 74.0 {
        return Err(-22);
    }
    let rows = max_rows.min(n.wrapping_add(columns).wrapping_sub(1) / columns);
    let width = 24.0 + f64::from(columns) * item_width + f64::from((columns - 1) * 8) + gutter;
    let height = f64::from(88_i32.wrapping_add((rows - 1).wrapping_mul(54)));
    Ok(Shelf {
        width,
        height,
        top: h - height - 12.0,
        item_width,
        columns,
        rows,
        scrolls: i32::from(scrolls),
        gutter,
    })
}

/// # Safety
/// `result` must address one aligned, writable shelf result.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_shelf(
    w: f64,
    h: f64,
    count: i32,
    scrollbar: f64,
    result: *mut Shelf,
) -> i32 {
    if result.is_null() {
        return -1;
    }
    match calculate(w, h, count, scrollbar) {
        Ok(shelf) => {
            unsafe { result.write(shelf) };
            0
        }
        Err(status) => status,
    }
}
