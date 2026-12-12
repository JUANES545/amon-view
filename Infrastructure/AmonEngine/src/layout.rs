use crate::{cmp, input};
use std::{
    cmp::Ordering,
    collections::{HashMap, HashSet, hash_map::Entry},
};

const BASE_TOOLBAR: f64 = 64.0;
const EPS: f64 = 1e-7;
const BAD_BUFFER: i32 = -1;
const BAD_SCREEN: i32 = -10;
const BAD_SIZE: i32 = -11;
const BAD_RECT: i32 = -12;
const NO_SPACE: i32 = -13;
const DUPLICATE: i32 = -14;
const BAD_COLUMNS: i32 = -15;

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
#[repr(C)]
pub struct Identity {
    handle: i64,
    thread: u32,
    process: u32,
}

#[derive(Clone, Copy, PartialEq, Eq)]
#[repr(C)]
struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Window {
    handle: i64,
    identity: Identity,
    rect: Rect,
    maximized: i32,
}

impl Window {
    fn width(self) -> f64 {
        self.rect.right as f64 - self.rect.left as f64
    }
    fn height(self) -> f64 {
        self.rect.bottom as f64 - self.rect.top as f64
    }
    fn cx(self) -> f64 {
        self.rect.left as f64 + self.width() / 2.0
    }
    fn cy(self) -> f64 {
        self.rect.top as f64 + self.height() / 2.0
    }
    fn verified(self) -> bool {
        self.identity.handle == self.handle
            && self.identity.thread != 0
            && self.identity.process != 0
    }
}

fn spatial(a: Window, b: Window) -> Ordering {
    cmp(a.cy(), b.cy()).then_with(|| row_order(a, b))
}
fn row_order(a: Window, b: Window) -> Ordering {
    cmp(a.cx(), b.cx()).then_with(|| a.handle.cmp(&b.handle))
}

#[derive(Clone, Copy, PartialEq)]
#[repr(C)]
pub struct Context {
    width: f64,
    height: f64,
    dpi: f64,
    toolbar: f64,
    size: i32,
}

struct Area {
    left: f64,
    top: f64,
    width: f64,
    height: f64,
    side: f64,
    bottom: f64,
}

impl Area {
    fn new(c: Context) -> Self {
        let padding = (16.0 * c.dpi).min(c.width.min(c.height) * 0.025);
        let side = 14.0 * c.dpi + 1.0;
        let bottom = 36.0 * c.dpi + 1.0;
        let left = padding + side;
        let top = c.toolbar * c.dpi + side;
        Self {
            left,
            top,
            width: c.width - padding - side - left,
            height: c.height - padding - bottom - top,
            side,
            bottom,
        }
    }
}

#[derive(Clone, Copy)]
struct Tile {
    index: usize,
    win: Window,
    x: f64,
    y: f64,
    w: f64,
    h: f64,
}

impl Tile {
    fn at(index: usize, win: Window, scale: f64, x: f64, y: f64) -> Self {
        Self {
            index,
            win,
            x,
            y,
            w: win.width() * scale,
            h: win.height() * scale,
        }
    }
}

#[repr(C)]
pub struct Slot {
    x: f64,
    y: f64,
    w: f64,
    h: f64,
    orig_w: f64,
    orig_h: f64,
    index: i32,
}

type Point = (f64, f64);
type History = HashMap<Identity, (Rect, Point)>;
#[derive(Default)]
pub struct Calculator {
    previous: History,
    context: Option<Context>,
    scale: f64,
}

impl Calculator {
    fn calculate(&mut self, windows: &[Window], ctx: Context) -> Result<Vec<Tile>, i32> {
        if !(ctx.width + ctx.height + ctx.dpi + ctx.toolbar).is_finite()
            || ctx.width <= 0.0
            || ctx.height <= 0.0
            || ctx.dpi <= 0.0
            || ctx.toolbar < 0.0
        {
            return Err(BAD_SCREEN);
        }
        let cap: f64 = match ctx.size {
            0 => 0.35,
            1 => 0.5,
            2 => 0.75,
            _ => return Err(BAD_SIZE),
        };
        if self.context != Some(ctx) || windows.is_empty() {
            self.previous.clear();
        }
        if windows.is_empty() {
            return Ok(Vec::new());
        }
        if windows
            .iter()
            .any(|w| w.width() <= 0.0 || w.height() <= 0.0)
        {
            return Err(BAD_RECT);
        }

        let a = Area::new(ctx);
        let mut ordered: Vec<_> = (0..windows.len()).collect();
        ordered.sort_by(|&i, &j| spatial(windows[i], windows[j]));
        let (floor, columns) = grid_fit(windows, &ordered, &a, cap).ok_or(NO_SPACE)?;
        let mut search: Vec<_> = (0..windows.len()).collect();
        search.sort_by(|&i, &j| {
            let (u, v) = (windows[i], windows[j]);
            cmp(v.width() * v.height(), u.width() * u.height())
                .then_with(|| cmp(u.cx(), v.cx()))
                .then_with(|| cmp(u.cy(), v.cy()))
                .then_with(|| u.handle.cmp(&v.handle))
        });
        let mut scale = windows.iter().fold(cap, |s, w| {
            s.min((a.width / w.width()).min(a.height / w.height()))
        });
        if (windows.len() != 1 || windows[0].maximized == 0)
            && self.scale > 0.0
            && self.scale <= scale
        {
            let mut retained = History::new();
            for w in windows {
                if !w.verified() {
                    continue;
                }
                let Some(&old) = self.previous.get(&w.identity) else {
                    continue;
                };
                if old.0 == w.rect && retained.insert(w.identity, old).is_some() {
                    return Err(DUPLICATE);
                }
            }
            if !retained.is_empty()
                && let Some(tiles) = try_place(windows, &search, self.scale, &a, Some(&retained))
            {
                return self.remember(tiles, ctx, self.scale);
            }
        }
        loop {
            if let Some(tiles) = try_place(windows, &search, scale, &a, None) {
                return self.remember(tiles, ctx, scale);
            }
            if scale <= floor {
                let tiles = grid(windows, &ordered, floor, columns, &a, ctx.dpi);
                return self.remember(tiles, ctx, floor);
            }
            scale = floor.max(scale * 0.9);
        }
    }

    fn remember(&mut self, tiles: Vec<Tile>, ctx: Context, scale: f64) -> Result<Vec<Tile>, i32> {
        self.previous.clear();
        for t in &tiles {
            if t.win.verified() {
                match self.previous.entry(t.win.identity) {
                    Entry::Vacant(e) => {
                        e.insert((t.win.rect, (t.x, t.y)));
                    }
                    Entry::Occupied(_) => return Err(DUPLICATE),
                }
            }
        }
        self.context = Some(ctx);
        self.scale = scale;
        Ok(tiles)
    }
}

fn grid_fit(wins: &[Window], order: &[usize], a: &Area, cap: f64) -> Option<(f64, usize)> {
    let (mut best, mut shape, mut cols) = (0.0, f64::INFINITY, 0);
    for columns in 1..=order.len() {
        let full = (order.len() - 1) / columns;
        let mut height = 0.0;
        let (mut widest, mut last_w): (f64, f64) = (0.0, 0.0);
        for (r, row) in order.chunks(columns).enumerate() {
            let w = row.iter().map(|&i| wins[i].width()).sum::<f64>();
            height += row.iter().map(|&i| wins[i].height()).fold(0.0, f64::max);
            if r == full {
                last_w = w;
            } else {
                widest = widest.max(w);
            }
        }
        let full_gaps = (columns - 1) as f64 * 2.0 * a.side;
        let last_gaps = (order.len() - full * columns - 1) as f64 * 2.0 * a.side;
        let vertical = full as f64 * (a.side + a.bottom);
        let mut scale = cap.min((a.height - vertical) / height);
        if full > 0 {
            scale = scale.min((a.width - full_gaps) / widest);
        }
        scale = scale.min((a.width - last_gaps) / last_w);
        if scale <= 0.0 {
            continue;
        }
        let mut w = last_w * scale + last_gaps;
        if full > 0 {
            w = w.max(widest * scale + full_gaps);
        }
        let candidate = (w / (height * scale + vertical) / (a.width / a.height))
            .ln()
            .abs();
        if scale > best + 1e-10 || ((scale - best).abs() <= 1e-10 && candidate < shape) {
            (best, shape, cols) = (scale, candidate, columns);
        }
    }
    (cols > 0).then_some((best, cols))
}

fn grid(
    wins: &[Window],
    order: &[usize],
    scale: f64,
    cols: usize,
    a: &Area,
    dpi: f64,
) -> Vec<Tile> {
    let dx = 2.0 * (14.0 * dpi + 1.0);
    let dy = 50.0 * dpi + 2.0;
    let rows = order.chunks(cols);
    let height = |row: &[usize]| {
        row.iter()
            .map(|&i| wins[i].height())
            .reduce(f64::max)
            .unwrap()
            * scale
    };
    let group_h = rows.clone().map(height).sum::<f64>() + (rows.len() as f64 - 1.0) * dy;
    let mut y = a.top + (a.height - group_h) / 2.0;
    let mut result = Vec::with_capacity(wins.len());
    for row in rows {
        let h = height(row);
        let w =
            row.iter().map(|&i| wins[i].width()).sum::<f64>() * scale + (row.len() - 1) as f64 * dx;
        let mut x = a.left + (a.width - w) / 2.0;
        let mut sorted = row.to_vec();
        sorted.sort_by(|&i, &j| row_order(wins[i], wins[j]));
        for i in sorted {
            let t = Tile::at(
                i,
                wins[i],
                scale,
                x,
                y + (h - wins[i].height() * scale) / 2.0,
            );
            x += t.w + dx;
            result.push(t);
        }
        y += h + dy;
    }
    result
}

fn overlaps(x: f64, y: f64, w: f64, h: f64, other: Tile, a: &Area) -> bool {
    x < other.x + other.w + 2.0 * a.side - EPS
        && x + w + 2.0 * a.side > other.x + EPS
        && y < other.y + other.h + a.side + a.bottom - EPS
        && y + h + a.side + a.bottom > other.y + EPS
}

fn reverses(t: Tile, (x, y): Point, other: Tile, (bx, by): Point) -> bool {
    let dx = (t.win.cx() - other.win.rect.left as f64 - other.win.width() / 2.0)
        / t.win.width().min(other.win.width());
    let dy = (t.win.cy() - other.win.rect.top as f64 - other.win.height() / 2.0)
        / t.win.height().min(other.win.height());
    if dx.abs() >= dy.abs() {
        dx.abs() >= 0.5 && dx * (x + t.w / 2.0 - bx - other.w / 2.0) < -EPS
    } else {
        dy.abs() >= 0.5 && dy * (y + t.h / 2.0 - by - other.h / 2.0) < -EPS
    }
}

fn reversals(t: Tile, p: Point, tiles: &[Tile], placed: &[usize]) -> usize {
    placed
        .iter()
        .filter(|&&i| reverses(t, p, tiles[i], (tiles[i].x, tiles[i].y)))
        .count()
}

fn candidates(
    (x, y): Point,
    w: f64,
    h: f64,
    tiles: &[Tile],
    placed: &[usize],
    a: &Area,
) -> (Vec<f64>, Vec<f64>) {
    let max_x = a.left.max(a.left + a.width - w);
    let max_y = a.top.max(a.top + a.height - h);
    let mut xs = vec![x, a.left, max_x];
    let mut ys = vec![y, a.top, max_y];
    for &i in placed {
        let t = tiles[i];
        xs.extend([t.x - w - 2.0 * a.side, t.x + t.w + 2.0 * a.side]);
        ys.extend([t.y - h - a.side - a.bottom, t.y + t.h + a.side + a.bottom]);
    }
    for (v, lo, hi) in [(&mut xs, a.left, max_x), (&mut ys, a.top, max_y)] {
        for n in v.iter_mut() {
            *n = n.clamp(lo, hi);
        }
        v.sort_by(|x, y| cmp(*x, *y));
        v.dedup();
    }
    (xs, ys)
}

fn individuals(tiles: &mut [Tile], placed: &mut Vec<usize>, a: &Area) -> bool {
    for i in 0..tiles.len() {
        if placed.contains(&i) {
            continue;
        }
        let t = tiles[i];
        let (xs, ys) = candidates((t.x, t.y), t.w, t.h, tiles, placed, a);
        let (mut best_r, mut best_d) = (usize::MAX, f64::INFINITY);
        for x in xs {
            for &y in &ys {
                let d = (x - t.x) * (x - t.x) + (y - t.y) * (y - t.y);
                if (best_r == 0 && d >= best_d)
                    || placed
                        .iter()
                        .any(|&j| overlaps(x, y, t.w, t.h, tiles[j], a))
                {
                    continue;
                }
                let r = reversals(t, (x, y), tiles, placed);
                if r > best_r || (r == best_r && d >= best_d) {
                    continue;
                }
                (best_r, best_d) = (r, d);
                (tiles[i].x, tiles[i].y) = (x, y);
            }
        }
        if best_r == usize::MAX {
            return false;
        }
        placed.push(i);
    }
    true
}

fn groups(tiles: &mut [Tile], placed: &mut Vec<usize>, a: &Area) {
    let mut remaining: Vec<_> = (0..tiles.len()).filter(|i| !placed.contains(i)).collect();
    while !remaining.is_empty() {
        let mut group = vec![remaining.remove(0)];
        let mut k = 0;
        while k < group.len() {
            let t = tiles[group[k]];
            remaining.retain(|&i| {
                if overlaps(t.x, t.y, t.w, t.h, tiles[i], a) {
                    group.push(i);
                    false
                } else {
                    true
                }
            });
            k += 1;
        }
        group.sort_by(|&i, &j| spatial(tiles[i].win, tiles[j].win));
        let mut best = None;
        let (mut best_r, mut best_d) = (usize::MAX, f64::INFINITY);
        for columns in 1..=group.len() {
            let rows = group.chunks(columns);
            let row_w = |r: &[usize]| {
                r.iter().map(|&i| tiles[i].w).sum::<f64>() + (r.len() - 1) as f64 * 2.0 * a.side
            };
            let row_h = |r: &[usize]| r.iter().map(|&i| tiles[i].h).fold(0.0, f64::max);
            let w = rows.clone().map(row_w).fold(0.0, f64::max);
            let h = rows.clone().map(row_h).sum::<f64>()
                + (rows.len() - 1) as f64 * (a.side + a.bottom);
            if w > a.width || h > a.height {
                continue;
            }
            let mut offsets = vec![(0.0, 0.0); tiles.len()];
            let mut row_y = 0.0;
            for row in rows {
                let rh = row_h(row);
                let mut row_x = (w - row_w(row)) / 2.0;
                let mut sorted = row.to_vec();
                sorted.sort_by(|&i, &j| row_order(tiles[i].win, tiles[j].win));
                for i in sorted {
                    offsets[i] = (row_x, row_y + (rh - tiles[i].h) / 2.0);
                    row_x += tiles[i].w + 2.0 * a.side;
                }
                row_y += rh + a.side + a.bottom;
            }
            let mut internal = 0;
            for (k, &i) in group.iter().enumerate() {
                internal += group[..k]
                    .iter()
                    .filter(|&&j| reverses(tiles[i], offsets[i], tiles[j], offsets[j]))
                    .count();
            }
            if internal > best_r {
                continue;
            }
            let center = (
                group
                    .iter()
                    .map(|&i| tiles[i].x - offsets[i].0)
                    .sum::<f64>()
                    / group.len() as f64,
                group
                    .iter()
                    .map(|&i| tiles[i].y - offsets[i].1)
                    .sum::<f64>()
                    / group.len() as f64,
            );
            let (xs, ys) = candidates(center, w, h, tiles, placed, a);
            let mut winning = None;
            for x in xs {
                for &y in &ys {
                    if placed.iter().any(|&j| overlaps(x, y, w, h, tiles[j], a)) {
                        continue;
                    }
                    let mut r = internal;
                    let mut d = 0.0;
                    for &i in &group {
                        let p = (x + offsets[i].0, y + offsets[i].1);
                        r += reversals(tiles[i], p, tiles, placed);
                        d += (p.0 - tiles[i].x).powi(2) + (p.1 - tiles[i].y).powi(2);
                    }
                    if r > best_r || (r == best_r && d >= best_d) {
                        continue;
                    }
                    (best_r, best_d) = (r, d);
                    winning = Some((x, y));
                }
            }
            if let Some(p) = winning {
                best = Some((offsets, p));
            }
        }
        if let Some((offsets, (x, y))) = best {
            for i in group {
                (tiles[i].x, tiles[i].y) = (x + offsets[i].0, y + offsets[i].1);
                placed.push(i);
            }
        }
    }
}

fn try_place(
    wins: &[Window],
    order: &[usize],
    scale: f64,
    a: &Area,
    retained: Option<&History>,
) -> Option<Vec<Tile>> {
    let mut tiles: Vec<_> = order
        .iter()
        .map(|&i| {
            let w = wins[i];
            let x = (w.rect.left as f64 + w.width() * (1.0 - scale) / 2.0)
                .clamp(a.left, a.left.max(a.left + a.width - w.width() * scale));
            let y = (w.rect.top as f64 + w.height() * (1.0 - scale) / 2.0)
                .clamp(a.top, a.top.max(a.top + a.height - w.height() * scale));
            Tile::at(i, w, scale, x, y)
        })
        .collect();
    let mut placed: Vec<usize> = Vec::new();
    if let Some(retained) = retained {
        for i in 0..tiles.len() {
            let t = tiles[i];
            if let Some(&(_, (x, y))) = retained.get(&t.win.identity) {
                if !(x + y).is_finite()
                    || x < a.left
                    || y < a.top
                    || x + t.w > a.left + a.width + EPS
                    || y + t.h > a.top + a.height + EPS
                    || placed
                        .iter()
                        .any(|&j| overlaps(x, y, t.w, t.h, tiles[j], a))
                {
                    return None;
                }
                (tiles[i].x, tiles[i].y) = (x, y);
                placed.push(i);
            }
        }
    }
    for (i, &t) in tiles.iter().enumerate() {
        if !placed.contains(&i)
            && !tiles
                .iter()
                .enumerate()
                .any(|(j, &u)| j != i && overlaps(t.x, t.y, t.w, t.h, u, a))
            && reversals(t, (t.x, t.y), &tiles, &placed) == 0
        {
            placed.push(i);
        }
    }
    if placed.len() == tiles.len() {
        return Some(tiles);
    }
    let original: Vec<_> = tiles.iter().map(|t| (t.x, t.y)).collect();
    let mut independent = placed.clone();
    groups(&mut tiles, &mut placed, a);
    let kept = placed.len() > independent.len();
    if placed.len() == tiles.len() || individuals(&mut tiles, &mut placed, a) {
        return Some(tiles);
    }
    if !kept {
        return None;
    }
    // A compact group can block individual slots; retry from the pre-group anchors.
    for (t, p) in tiles.iter_mut().zip(original) {
        (t.x, t.y) = p;
    }
    individuals(&mut tiles, &mut independent, a).then_some(tiles)
}

#[unsafe(no_mangle)]
pub extern "C" fn amon_layout_create() -> *mut Calculator {
    Box::into_raw(Box::default())
}

/// # Safety
/// Pass the live, exclusively owned pointer from create exactly once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_layout_drop(p: *mut Calculator) {
    if !p.is_null() {
        drop(unsafe { Box::from_raw(p) });
    }
}

/// # Safety
/// `p` is an exclusive live calculator. `ids` addresses `n` initialized identities.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_layout_keep(p: *mut Calculator, ids: *const Identity, n: i32) -> i32 {
    let (Some(calc), Some(ids)) = (unsafe { p.as_mut() }, unsafe { input(ids, n) }) else {
        return BAD_BUFFER;
    };
    let registered: HashSet<_> = ids.iter().copied().collect();
    calc.previous.retain(|k, _| registered.contains(k));
    0
}

unsafe fn output(slots: *mut Slot, tiles: &[Tile]) {
    for (i, t) in tiles.iter().enumerate() {
        let value = Slot {
            x: t.x,
            y: t.y,
            w: t.w,
            h: t.h,
            orig_w: t.win.width(),
            orig_h: t.win.height(),
            index: t.index as i32,
        };
        unsafe { slots.add(i).write(value) };
    }
}

/// # Safety
/// `p` is exclusively owned during the call. `windows` addresses `n` initialized inputs;
/// `slots` addresses `n` writable slots. Both outputs must be writable and disjoint from other buffers.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_layout_calculate(
    p: *mut Calculator,
    windows: *const Window,
    n: i32,
    ctx: Context,
    optional: i32,
    slots: *mut Slot,
    used_toolbar: *mut i32,
) -> i32 {
    let (Some(calc), Some(windows)) = (unsafe { p.as_mut() }, unsafe { input(windows, n) }) else {
        return BAD_BUFFER;
    };
    if used_toolbar.is_null() || (n != 0 && slots.is_null()) {
        return BAD_BUFFER;
    }
    let first = calc.calculate(windows, ctx);
    let retry = matches!(first, Err(NO_SPACE)) && optional != 0;
    let result = if retry {
        calc.calculate(
            windows,
            Context {
                toolbar: BASE_TOOLBAR,
                ..ctx
            },
        )
    } else {
        first
    };
    match result {
        Ok(tiles) => {
            unsafe {
                output(slots, &tiles);
                used_toolbar.write(i32::from(!retry));
            }
            0
        }
        Err(e) => e,
    }
}

/// # Safety
/// `windows` addresses `n` initialized inputs; `slots` addresses `n` disjoint writable slots.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_layout_grid(
    windows: *const Window,
    n: i32,
    scale: f64,
    columns: i32,
    left: f64,
    top: f64,
    width: f64,
    height: f64,
    dpi: f64,
    slots: *mut Slot,
) -> i32 {
    let Some(wins) = (unsafe { input(windows, n) }) else {
        return BAD_BUFFER;
    };
    if n != 0 && slots.is_null() {
        return BAD_BUFFER;
    }
    if columns <= 0 {
        return BAD_COLUMNS;
    }
    let mut order: Vec<_> = (0..wins.len()).collect();
    order.sort_by(|&i, &j| spatial(wins[i], wins[j]));
    let a = Area {
        left,
        top,
        width,
        height,
        side: 14.0 * dpi + 1.0,
        bottom: 36.0 * dpi + 1.0,
    };
    let result = grid(wins, &order, scale, columns as usize, &a, dpi);
    unsafe { output(slots, &result) };
    0
}
