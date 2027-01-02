//! Main.xaml icon background and placeholder. Both premultiplied images
//! share the same nine-slice geometry, including the offset drop shadow.
pub struct TileSurface {
    pub dpi: f32,
    side: usize,
    center: std::ops::Range<usize>,
    normal: Vec<u32>,
    empty: Vec<u32>,
}

fn over(src: u32, dst: u32) -> u32 {
    let k = 256 - (src >> 24);
    let scaled = |p: u32| (((p & 0xff00ff) * k) >> 8) & 0xff00ff;
    src.saturating_add(scaled(dst) | (scaled(dst >> 8) << 8))
}

const OFFSET: f32 = std::f32::consts::SQRT_2; // ShadowDepth 2 at 315 degrees
const RADIUS: f32 = 16.;
const HALF: f32 = 29.;

fn sample(x: f32, y: f32, dpi: f32) -> (u32, u32) {
    let depth = |x: f32, y: f32, half: f32| {
        let corner = half - RADIUS;
        let dx = (x.abs() - corner).max(0.);
        let dy = (y.abs() - corner).max(0.);
        RADIUS - (dx * dx + dy * dy).sqrt()
    };
    let pixel = |rgb: u32, alpha: f32| {
        let a = alpha.round().clamp(0., 255.) as u32;
        let channel = |s: u32| ((((rgb >> s) & 255) * a + 127) / 255) << s;
        (a << 24) | channel(16) | channel(8) | channel(0)
    };
    let border = |distance: f32, bg: u32, a: f32, stroke: f32| {
        let outer = (distance * dpi + 0.5).clamp(0., 1.);
        let inner = ((distance - 1.) * dpi + 0.5).clamp(0., 1.);
        // The stroke and interior occupy disjoint fractions of a pixel.
        pixel(0xffffff, stroke * (outer - inner)) + pixel(bg, a * inner)
    };
    // Approximate the Gaussian edge of the 9 DIP drop shadow.
    let t = (depth(x - OFFSET, y - OFFSET, HALF) / 9.).clamp(-1., 1.);
    let blur = 0.5 + 0.5 * t * (1.5 - 0.5 * t * t);
    let shadow = pixel(0x3e527f, 190. * 0.16 * blur);
    let plate = over(border(depth(x, y, HALF), 0xffffff, 190., 221.), shadow);
    (plate, over(border(depth(x, y, HALF + 1.), 0xe6ebfb, 223., 189.), plate))
}

impl TileSurface {
    pub fn new(dpi: f32) -> Self {
        let side = (80. * dpi).round().max(1.) as usize;
        let coord = |i: usize| (i as f32 + 0.5 - side as f32 * 0.5) / dpi;
        // Where both distances clamp to zero, that axis contributes nothing
        // to either corner or its shadow. Keep one such row and column.
        let flat = |i: usize| {
            let v = coord(i);
            v.abs() <= HALF - RADIUS && (v - OFFSET).abs() <= HALF - RADIUS
        };
        let start = (0..side / 2).find(|&i| flat(i)).unwrap_or(side / 2);
        let end = (side / 2 + 1..side).find(|&i| !flat(i)).unwrap_or(side);
        let skipped = end - start - 1;
        let pitch = side - skipped;
        let at = |i| coord(if i > start { i + skipped } else { i });
        let mut normal = vec![0; pitch * pitch];
        let mut empty = vec![0; pitch * pitch];
        // Both shadow offsets are identical, so reflection about x=y is exact.
        for i in 0..pitch {
            let y = at(i);
            for j in 0..=i {
                let (a, b) = sample(at(j), y, dpi);
                normal[i * pitch + j] = a;
                normal[j * pitch + i] = a;
                empty[i * pitch + j] = b;
                empty[j * pitch + i] = b;
            }
        }
        Self { dpi, side, center: start..end, normal, empty }
    }

    pub(crate) fn blend(&self, pixels: &mut [u32], width: usize, x: i32, y: i32, placeholder: bool) {
        let (left, top) = (x.max(0) as usize, y.max(0) as usize);
        let (cut_x, cut_y) = (x.saturating_neg().max(0) as usize, y.saturating_neg().max(0) as usize);
        let n = width.saturating_sub(left).min(self.side.saturating_sub(cut_x));
        if n == 0 || cut_y >= self.side {
            return;
        }
        let src = if placeholder { &self.empty } else { &self.normal };
        let skipped = self.center.len() - 1;
        let pitch = self.side - skipped;
        // Clip before splitting each output row. A visible sliver can lie
        // entirely within the middle span or either corner.
        let l = self.center.start.saturating_sub(cut_x).min(n);
        let r = self.center.end.saturating_sub(cut_x).min(n);
        let from = cut_x.min(self.center.start);
        let to = self.center.start + 1 + cut_x.saturating_sub(self.center.end);
        let blend = |dst: &mut u32, s: u32| {
            if s != 0 {
                *dst = over(s, if *dst >> 24 == 0 { *dst | 0xff000000 } else { *dst });
            }
        };
        let rows = pixels.chunks_exact_mut(width).skip(top).take(self.side - cut_y);
        for (i, dst) in (cut_y..).zip(rows) {
            let k = if i < self.center.end { i.min(self.center.start) } else { i - skipped };
            let row = &src[k * pitch..][..pitch];
            let dst = &mut dst[left..left + n];
            for (d, &s) in dst[..l].iter_mut().zip(&row[from..]) {
                blend(d, s);
            }
            let s = row[self.center.start];
            if s != 0 {
                for d in &mut dst[l..r] {
                    blend(d, s);
                }
            }
            for (d, &s) in dst[r..].iter_mut().zip(&row[to..]) {
                blend(d, s);
            }
        }
    }
}

// Run in isolation with rustc --test src/native/tile_surface.rs.
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matches_full_raster_with_fractional_scaling_and_clipping() {
        for dpi in [0.45, 0.71, 0.8875, 1., 1.17, 1.25, 1.3333334, 1.5, 1.75, 2., 2.4, 3., 4.] {
            let tile = TileSurface::new(dpi);
            let side = (80. * dpi).round() as usize;
            assert_eq!(tile.side, side);
            assert!(tile.normal.len() * 5 <= side * side * 3);
            assert_eq!(tile.empty.len(), tile.normal.len());
            let raw = |i: usize| (i as f32 + 0.5 - side as f32 * 0.5) / dpi;
            let source: Vec<_> = (0..side * side).map(|i| sample(raw(i % side), raw(i / side), dpi)).collect();
            let mid = tile.center.start as i32;
            let end = tile.center.end as i32;
            let d = side as i32;
            for (x, y, w, h) in [
                (3, 7, d + 7, d + 11),
                (-1, -1, d - 2, d - 2),
                (-mid + 1, -mid, 2, d),
                (-mid, -mid, end - mid, end - mid),
                (-end + 1, -end + 1, 2, 2),
                (-end, -end, d, d),
                (-d + 1, -d + 1, d, d),
                (-d, 0, d, d),
                (0, -d, d, d),
                (d - 1, d - 1, d, d),
                (d, 0, d, d),
                (0, d, d, d),
                (0, 0, mid, mid),
            ] {
                for empty in [false, true] {
                    // Vary RGB and include zero alpha (e.g. a GDI background).
                    let mut dest: Vec<_> = (0..(w * h) as u32)
                        .map(|i| i.wrapping_mul(0x9e3779b9) & if i % 3 == 0 { 0xffffff } else { u32::MAX })
                        .collect();
                    let mut reference = dest.clone();
                    for (i, &(a, b)) in source.iter().enumerate() {
                        let (u, v) = (x + (i % side) as i32, y + (i / side) as i32);
                        let s = if empty { b } else { a };
                        if s != 0 && (0..w).contains(&u) && (0..h).contains(&v) {
                            let dst = &mut reference[(u + v * w) as usize];
                            *dst = over(s, if *dst >> 24 == 0 { *dst | 0xff000000 } else { *dst });
                        }
                    }
                    tile.blend(&mut dest, w as usize, x, y, empty);
                    let mismatch = dest.iter().zip(reference).position(|(&a, b)| a != b);
                    assert_eq!(mismatch, None, "scale={dpi} at {x},{y} size={w}x{h} empty={empty}");
                }
            }
        }
    }
}
