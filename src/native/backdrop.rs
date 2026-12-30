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

pub(super) fn render(
    bytes: &[u8],
    w: i32,
    h: i32,
    fit: i32,
    bg: u32,
    opacity: i32,
    stop: &AtomicBool,
) -> Option<Vec<u32>> {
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
    let factory = Com::out(|out| unsafe { CoCreateInstance(&FACTORY, 0, 1, &INTERFACE, out) })?;
    let stream = Com::out(|out| method!(factory.0,14,*mut H=>out))?;
    // WIC reads the caller's stable byte slice while the decoder is live.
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
        || stopped()
    {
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
    let mut pixels = vec![bg; w as usize * h as usize];
    let x = target.x.max(0);
    let span = target.right.min(w) - x;
    let end = target.bottom.min(h);
    let opacity = opacity.clamp(0, 100) as u32;
    // Copy directly into the viewport. The last row must not include
    // padding beyond the end of this allocation in "fit inside" mode.
    for y in (target.y.max(0)..end).step_by(32) {
        if stopped() {
            return None;
        }
        let rows = 32.min(end - y);
        let region = [x - target.x, y - target.y, span, rows];
        let start = (y * w + x) as usize;
        let len = ((rows - 1) * w + span) as usize;
        let out = pixels.get_mut(start..start + len)?;
        if method!(source.0,7,*const i32=>region.as_ptr(),i32=>4*w,u32=>4*len as u32,*mut u32=>out.as_mut_ptr())
            < 0
        {
            return None;
        }
        for row in out.chunks_mut(w as usize) {
            for p in &mut row[..span as usize] {
                *p = blend(*p, bg, opacity);
            }
        }
    }
    Some(pixels)
}
#[cfg(native_test)]
pub(super) fn check() {
    let stop = AtomicBool::new(false);
    assert_eq!(blend(0xff0000ff, 0x000000, 100), 255);
    assert_eq!(blend(0x80800000, 0, 100), 0x800000);
    assert_eq!(blend(0, 0xabcdef, 55), 0xabcdef);
    let frame = render(WALLS[0].2, 50, 120, 1, 0x123456, 100, &stop).unwrap();
    assert_eq!(frame.len(), 50 * 120);
    assert_eq!(frame[0], 0x123456);
    assert_ne!(frame[60 * 50 + 25], 0x123456);
    assert!(render(b"bad", 32, 42, 0, 0, 100, &stop).is_none());
    stop.store(true, Ordering::Release);
    assert!(render(WALLS[1].2, 160, 90, 0, 0, 100, &stop).is_none());
}
