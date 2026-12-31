//! Decode with WIC on a worker. Using GDI+ for large JPEGs here also
//! stalled GDI+ paths on the UI thread behind the process-wide codec lock.
use super::*;
use crate::com::*;
extern "system" {
    fn CoCreateInstance(clsid: &Id, outer: H, context: u32, id: &Id, out: &mut H) -> i32;
    fn WICConvertBitmapSource(format: &Id, input: H, out: &mut H) -> i32;
}
const FACTORY: Id = iid(0xcacaf26293704615a13b9f5539da4c0a);
const INTERFACE: Id = iid(0xec5ec8a9c39543149c7754d7a935ff70);
const PBGRA: Id = iid(0x6fddc3244e034bfeb1853d77768dc910);

fn blend(pixel: u32, bg: u32, pct: u32) -> u32 {
    let weight = 25500 - (pixel >> 24) * pct;
    let channel = |shift: u32| {
        let a = (pixel >> shift) & 255;
        let b = (bg >> shift) & 255;
        ((a * pct * 255 + b * weight + 12750) / 25500).min(255) << shift
    };
    channel(0) | channel(8) | channel(16)
}

// Keep decoder, stream and borrowed bytes alive through the last CopyPixels.
fn with_source<T>(bytes: &[u8], read: impl FnOnce(&Com, &Com, u32, u32) -> Option<T>) -> Option<T> {
    if bytes.is_empty() || bytes.len() > 64 * 1024 * 1024 {
        return None;
    }
    let factory = Com::out(|out| unsafe { CoCreateInstance(&FACTORY, 0, 1, &INTERFACE, out) })?;
    let stream = Com::out(|out| method!(factory.0,14,*mut H=>out))?;
    if method!(stream.0,16,*const u8=>bytes.as_ptr(),u32=>bytes.len() as u32) < 0 {
        return None;
    }
    let decoder = Com::out(|out| method!(factory.0,4,H=>stream.0,H=>0,u32=>0,*mut H=>out))?;
    let frame = Com::out(|out| method!(decoder.0,13,u32=>0,*mut H=>out))?;
    let (mut width, mut height) = (0u32, 0u32);
    if method!(frame.0,3,*mut u32=>&mut width,*mut u32=>&mut height) < 0
        || width == 0
        || height == 0
        || width as u64 * height as u64 > 40_000_000
        || width.max(height) > 65535
    {
        return None;
    }
    read(&factory, &frame, width, height)
}
pub(super) fn icon_pixels(bytes: &[u8]) -> Option<(Vec<u32>, i32, i32)> {
    const BGRA: Id = iid(0x6fddc3244e034bfeb1853d77768dc90f);
    with_source(bytes, |factory, frame, width, height| {
        let longest = width.max(height);
        let side = |n: u32| ((n * longest.min(160) + longest / 2) / longest).max(1) as i32;
        let (w, h) = (side(width), side(height));
        let scaler;
        let input = if longest > 160 {
            scaler = Com::out(|out| method!(factory.0,11,*mut H=>out))?;
            if method!(scaler.0,8,H=>frame.0,i32=>w,i32=>h,u32=>2) < 0 {
                return None;
            }
            scaler.0
        } else {
            frame.0
        };
        let src = Com::out(|out| unsafe { WICConvertBitmapSource(&BGRA, input, out) })?;
        let mut data = vec![0u32; (w * h) as usize];
        if method!(src.0,7,H=>0,i32=>w*4,i32=>w*h*4,*mut u32=>data.as_mut_ptr()) < 0 {
            return None;
        }
        Some((data, w, h))
    })
}
pub(super) fn render(
    bytes: &[u8],
    w: i32,
    h: i32,
    fit: i32,
    bg: u32,
    opacity: i32,
    stop: &AtomicBool,
) -> Option<Vec<u8>> {
    let stopped = || stop.load(Ordering::Acquire);
    if stopped()
        || w <= 0
        || h <= 0
        || w as i64 * h as i64 > 16_000_000
        || bytes.is_empty()
        || bytes.len() > 64 * 1024 * 1024
    {
        return None;
    }
    with_source(bytes, |factory, frame, width, height| {
        if stopped() {
            return None;
        }
        let target = placement(width, height, rect(0, 0, w, h), fit);
        if target.w() <= 0 || target.h() <= 0 || target.w().max(target.h()) > 65535 {
            return None;
        }
        let scale = Com::out(|out| method!(factory.0,11,*mut H=>out))?;
        if method!(scale.0,8,H=>frame.0,i32=>target.w(),i32=>target.h(),u32=>1) < 0 {
            return None;
        }
        let source = Com::out(|out| unsafe { WICConvertBitmapSource(&PBGRA, scale.0, out) })?;
        if stopped() {
            return None;
        }
        // The composited frame is opaque. Store aligned BGR triples and keep
        // alpha only in a small reusable WIC strip, never a second full frame.
        let stride = (w as usize * 3 + 3) & !3;
        let mut pixels = vec![0u8; stride * h as usize];
        let x = target.x.max(0);
        let span = target.right.min(w) - x;
        let begin = target.y.max(0);
        let end = target.bottom.min(h);
        if span <= 0 || begin >= end {
            return None;
        }
        let lines = 32.min(end - begin);
        let mut strip = vec![0u32; span as usize * lines as usize];
        let opacity = opacity.clamp(0, 100) as u32;
        let bg_pixel = bg.to_le_bytes();
        let fill = |data: &mut [u8]| {
            for p in data.chunks_exact_mut(3) {
                p.copy_from_slice(&bg_pixel[..3]);
            }
        };
        if begin > 0 || end < h {
            let (head, tail) = pixels.split_at_mut(end as usize * stride);
            for row in head.chunks_exact_mut(stride).take(begin as usize).chain(tail.chunks_exact_mut(stride))
            {
                fill(&mut row[..w as usize * 3]);
            }
        }
        for y in (begin..end).step_by(lines as usize) {
            if stopped() {
                return None;
            }
            let rows = lines.min(end - y);
            let region = [x - target.x, y - target.y, span, rows];
            let len = rows as usize * span as usize;
            if method!(source.0,7,*const i32=>region.as_ptr(),i32=>4*span,u32=>4*len as u32,*mut u32=>strip.as_mut_ptr())
                < 0
            {
                return None;
            }
            for (n, source) in strip[..len].chunks_exact(span as usize).enumerate() {
                let first = (y as usize + n) * stride;
                let row = &mut pixels[first..first + w as usize * 3];
                let (margin, row) = row.split_at_mut(x as usize * 3);
                let (image, tail) = row.split_at_mut(span as usize * 3);
                fill(margin);
                fill(tail);
                for (dst, &p) in image.chunks_exact_mut(3).zip(source) {
                    dst.copy_from_slice(&blend(p, bg, opacity).to_le_bytes()[..3]);
                }
            }
        }
        Some(pixels)
    })
}
// Expand the opaque wallpaper straight into the canvas DIB. GDI's
// 24-bit SetDIBitsToDevice can allocate a second 32-bit conversion buffer
// every time the pointer crosses a tile. The row stride includes padding.
pub(super) fn paint(frame: &[u8], width: usize, dst: &mut [u32]) {
    if is_x86_feature_detected!("ssse3") {
        unsafe {
            paint_fast(frame, width, dst);
        }
    } else {
        for (row, out) in frame.chunks_exact((width * 3 + 3) & !3).zip(dst.chunks_exact_mut(width)) {
            paint_tail(row, out);
        }
    }
}
fn paint_tail(row: &[u8], out: &mut [u32]) {
    for (p, src) in out.iter_mut().zip(row.chunks_exact(3)) {
        *p = u32::from_le_bytes([src[0], src[1], src[2], 0]);
    }
}
#[target_feature(enable = "ssse3")]
unsafe fn paint_fast(frame: &[u8], width: usize, dst: &mut [u32]) {
    use std::arch::x86_64::*;
    let expand = _mm_setr_epi8(0, 1, 2, -1, 3, 4, 5, -1, 6, 7, 8, -1, 9, 10, 11, -1);
    for (row, out) in frame.chunks_exact((width * 3 + 3) & !3).zip(dst.chunks_exact_mut(width)) {
        // Three unaligned loads cover exactly 16 triples. Never read into
        // a following row or past the last byte of a tightly packed image.
        let mut i = 0;
        while i + 16 <= width {
            let src = row.as_ptr().add(3 * i);
            let ptr = out.as_mut_ptr().add(i).cast::<__m128i>();
            let a = _mm_loadu_si128(src.cast());
            let b = _mm_loadu_si128(src.add(16).cast());
            let c = _mm_loadu_si128(src.add(32).cast());
            _mm_storeu_si128(ptr, _mm_shuffle_epi8(a, expand));
            _mm_storeu_si128(ptr.add(1), _mm_shuffle_epi8(_mm_alignr_epi8::<12>(b, a), expand));
            _mm_storeu_si128(ptr.add(2), _mm_shuffle_epi8(_mm_alignr_epi8::<8>(c, b), expand));
            _mm_storeu_si128(ptr.add(3), _mm_shuffle_epi8(_mm_srli_si128::<4>(c), expand));
            i += 16;
        }
        paint_tail(&row[i * 3..], &mut out[i..]);
    }
}
#[cfg(native_test)]
pub(super) fn check() {
    for width in 1..=129 {
        let stride = (width * 3 + 3) & !3;
        let data: Vec<u8> = (0..stride * 3).map(|i| (i * 71 + 13) as u8).collect();
        let mut pixels = vec![0xffffffff; 3 * width + 2];
        paint(&data, width, &mut pixels[1..3 * width + 1]);
        for i in 0..3 * width {
            let j = i / width * stride + i % width * 3;
            assert_eq!(pixels[1 + i], u32::from_le_bytes([data[j], data[j + 1], data[j + 2], 0]));
        }
        assert_eq!(pixels[0], 0xffffffff);
        assert_eq!(pixels[3 * width + 1], 0xffffffff);
    }
    let stop = AtomicBool::new(false);
    assert_eq!(blend(0xff0000ff, 0x000000, 100), 255);
    assert_eq!(blend(0x80800000, 0, 100), 0x800000);
    assert_eq!(blend(0, 0xabcdef, 55), 0xabcdef);
    let frame = render(WALLS[0].2, 50, 120, 1, 0x123456, 100, &stop).unwrap();
    assert_eq!(frame.len(), 152 * 120);
    assert_eq!(&frame[..3], &[0x56, 0x34, 0x12]);
    let middle = 60 * 152 + 25 * 3;
    assert_ne!(&frame[middle..middle + 3], &[0x56, 0x34, 0x12]);
    for w in 73..=76 {
        let frame = render(WALLS[0].2, w, 29, 1, 0x712032, 0, &stop).unwrap();
        let stride = (w as usize * 3 + 3) & !3;
        assert_eq!(frame.len(), stride * 29);
        for row in frame.chunks_exact(stride) {
            assert!(row[..w as usize * 3].chunks_exact(3).all(|p| p == [0x32, 0x20, 0x71]));
        }
    }
    assert!(render(b"bad", 32, 42, 0, 0, 100, &stop).is_none());
    stop.store(true, Ordering::Release);
    assert!(render(WALLS[1].2, 160, 90, 0, 0, 100, &stop).is_none());
}
