use crate::input;

const INVALID: i32 = -2;
const NONE: i32 = -1;

#[repr(C)]
pub struct Placement {
    left: f64,
    top: f64,
    width: f64,
    height: f64,
    card_width: f64,
    image_width: f64,
    image_height: f64,
    caption_height: f64,
    padding: f64,
    bottom_gap: f64,
}

/// # Safety
/// `output` is writable. The fixed creation slot is outside the scrolling viewport.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_spaces_strip_layout(
    width: f64,
    height: f64,
    aspect: f64,
    font: f64,
    scrollbar: f64,
    count: i32,
    create: i32,
    search_bottom: f64,
    right_inset: f64,
    minimum_caption: f64,
    output: *mut Placement,
) -> i32 {
    if output.is_null()
        || count < 0
        || aspect <= 0.
        || font <= 0.
        || ![
            width,
            height,
            aspect,
            font,
            scrollbar,
            search_bottom,
            right_inset,
            minimum_caption,
        ]
        .iter()
        .all(|n| n.is_finite() && *n >= 0.)
    {
        return INVALID;
    }
    let well = (height * 0.12)
        .clamp(42., 78.)
        .min((width * 0.18).clamp(101., 186.) / aspect);
    let image = well * aspect;
    let card_width = image.max(84.).max(minimum_caption) + 10.;
    let caption = (font * 1.65).ceil().max(26.);
    let pad = (12. / aspect).clamp(4., 7.);
    let mut top = (24. / aspect).clamp(5., 16.);
    if !(0..=2).contains(&create) {
        return INVALID;
    }
    let accessory = f64::from(create) * 48.;
    let desired = f64::from(count) * (card_width + 4.) + 2. * pad + accessory;
    let rail = (width - 24.).max(0.).min(desired);
    let offset = if create == 1 { 48. } else { 0. };
    let mut left = ((width - rail + offset) / 2.)
        .min(width - 12. - rail)
        .max(0.);
    if width - right_inset - 68. >= rail {
        left = left.clamp(68., width - right_inset - rail);
    } else if left < 68. || left + rail > width - right_inset {
        top = top.max(68.);
    }
    if search_bottom > 0. {
        top = top.max(search_bottom + 8.);
    }
    unsafe {
        output.write(Placement {
            left,
            top,
            width: rail,
            height: 2. * pad + well + caption + 12. + if desired > rail { scrollbar } else { 0. },
            card_width,
            image_width: image,
            image_height: well,
            caption_height: caption,
            padding: pad,
            bottom_gap: (39. / aspect).clamp(7., 24.),
        })
    };
    0
}

/// # Safety
/// `allowed` addresses `count` provider capability bytes for the displayed snapshot.
/// The trailing action is `count`; the optional leading action is `count + 1`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_spaces_action(
    allowed: *const u8,
    count: i32,
    active: i32,
    create: i32,
    index: i32,
    gesture: i32,
) -> i32 {
    let Some(allowed) = (unsafe { input(allowed, count) }) else {
        return INVALID;
    };
    if !(0..count).contains(&active) || !(0..=2).contains(&create) || !(-1..=count + 1).contains(&index) {
        return INVALID;
    }
    let leading = (create == 2).then_some(count + 1);
    let enabled = |&i: &i32| {
        if i == count {
            create != 0
        } else {
            (0..count).contains(&i) && active.abs_diff(i) == 1 && allowed[i as usize] != 0
        }
    };
    match gesture {
        0 if index == count + 1 => leading,
        0 => Some(index).filter(enabled),
        1 => leading.or_else(|| (0..=count).find(enabled)),
        2 if index == count + 1 => None,
        2 => (0..index).rev().find(enabled).or(leading),
        3 if index == count + 1 => leading.and_then(|_| (0..=count).find(enabled)),
        3 => (index.saturating_add(1)..=count).find(enabled),
        _ => return INVALID,
    }
    .unwrap_or(NONE)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn centers_outer_card_edges_in_monitor_dips_with_fixed_actions() {
        for (width, height) in [(4096., 1152.), (1280., 480.)] {
            for count in [1, 2, 3] {
                for create in [0, 1, 2] {
                    let mut p = std::mem::MaybeUninit::uninit();
                    assert_eq!(
                        unsafe {
                            amon_spaces_strip_layout(
                                width,
                                height,
                                width / height,
                                13.,
                                17.,
                                count,
                                create,
                                0.,
                                124.,
                                84.,
                                p.as_mut_ptr(),
                            )
                        },
                        0
                    );
                    let p = unsafe { p.assume_init() };
                    let center = p.left + p.padding + if create == 2 { 48. } else { 0. }
                        + f64::from(count) * (p.card_width + 4.) / 2.;
                    assert!((center - width / 2.).abs() <= 1.);
                    assert!(p.left >= 68. && p.left + p.width <= width - 124.);
                }
            }
        }
    }

    #[test]
    fn focus_and_invoke_share_the_displayed_adjacent_whitelist() {
        let allowed = [1, 1, 1, 0, 1];
        let pick = |i, key| unsafe { amon_spaces_action(allowed.as_ptr(), 5, 2, 1, i, key) };
        assert_eq!([pick(0, 0), pick(2, 0), pick(3, 0), pick(4, 0)], [-1; 4]);
        assert_eq!(
            [pick(-1, 1), pick(1, 3), pick(5, 2), pick(5, 3)],
            [1, 5, 1, -1]
        );
        assert_eq!(
            unsafe { amon_spaces_action(allowed.as_ptr(), 5, 2, 0, 5, 0) },
            -1
        );
        let both = |i, key| unsafe { amon_spaces_action(allowed.as_ptr(), 5, 2, 2, i, key) };
        assert_eq!([both(-1, 1), both(6, 0), both(6, 3), both(1, 2), both(6, 2)], [6, 6, 1, 6, -1]);
        assert_eq!(pick(6, 0), -1);
    }

    #[test]
    fn compact_overflow_preserves_a_fixed_add_target_and_separate_panorama_aperture() {
        let mut p = std::mem::MaybeUninit::uninit();
        assert_eq!(
            unsafe {
                amon_spaces_strip_layout(
                    320.,
                    640.,
                    21. / 9.,
                    13.,
                    17.,
                    5,
                    1,
                    84.,
                    12.,
                    84.,
                    p.as_mut_ptr(),
                )
            },
            0
        );
        let p = unsafe { p.assume_init() };
        assert_eq!(p.width, 296.);
        assert_eq!(p.top, 92.);
        assert!((p.image_width / p.image_height - 21. / 9.).abs() < 1e-8);
        assert!(p.height >= p.image_height + p.caption_height + 17.);
    }
}
