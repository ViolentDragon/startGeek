//! IconContrast and Settings.xaml SoftwareIcon. Only bounded BGRA pixels
//! cross threads. WIC objects never leave the decoding apartment.
use super::*;

fn kind(data: &[u32], w: i32, h: i32) -> i32 {
    unsafe {
        let mut bounds = std::mem::zeroed();
        visual::qige_icon(data.as_ptr().cast(), (data.len() * 4) as i32, w, h, &mut bounds)
    }
}
pub(crate) struct TilePixels {
    data: Vec<u32>,
    w: i32,
    h: i32,
    light: bool,
}

impl TilePixels {
    pub(crate) fn decode(bytes: &[u8]) -> Option<Self> {
        let (data, w, h) = backdrop::icon_pixels(bytes)?;
        let class = kind(&data, w, h);
        (class > 0).then_some(Self { data, w, h, light: class == 2 })
    }
    pub(crate) fn attach(mut self) -> Option<TilePicture> {
        let mut pic = Picture { stream: 0, image: 0, w: self.w as u32, h: self.h as u32 };
        let status = unsafe {
            GdipCreateBitmapFromScan0(
                self.w,
                self.h,
                self.w * 4,
                0x26200a,
                self.data.as_mut_ptr().cast(),
                &mut pic.image,
            )
        };
        if status != 0 || pic.image == 0 {
            return None;
        }
        Some(TilePicture { pic, light: self.light, _pixels: self.data })
    }
}

// GDI+ borrows Scan0. Rust drops fields in declaration order.
pub(crate) struct TilePicture {
    pub pic: Picture,
    pub light: bool,
    _pixels: Vec<u32>,
}

pub(crate) fn light_icon(icon: H) -> bool {
    if icon == 0 {
        return false;
    }
    const SIDE: i32 = 96;
    unsafe {
        let dc = CreateCompatibleDC(0);
        if dc == 0 {
            return false;
        }
        let header = [40, SIDE, -SIDE, 1 | (32 << 16), 0, 0, 0, 0, 0, 0, 0];
        let mut bits = std::ptr::null_mut();
        let bmp = CreateDIBSection(dc, header.as_ptr(), 0, &mut bits, 0, 0);
        let mut light = false;
        if bmp != 0 && !bits.is_null() {
            let prev = SelectObject(dc, bmp);
            let buf = std::slice::from_raw_parts_mut(bits.cast::<u32>(), (SIDE * SIDE) as usize);
            buf.fill(0);
            if DrawIconEx(dc, 0, 0, icon, SIDE, SIDE, 0, 0, 3) != 0 {
                GdiFlush();
                // DrawIconEx yields premultiplied BGRA, the original
                // classifier consumes straight color channels.
                for p in buf.iter_mut() {
                    let a = *p >> 24;
                    if (16..255).contains(&a) {
                        let ch = |s: u32| ((((*p >> s) & 255) * 255 / a).min(255)) << s;
                        *p = (a << 24) | ch(16) | ch(8) | ch(0);
                    }
                }
                light = kind(buf, SIDE, SIDE) == 2;
            }
            SelectObject(dc, prev);
        }
        if bmp != 0 {
            DeleteObject(bmp);
        }
        DeleteDC(dc);
        light
    }
}
#[cfg(native_test)]
pub(crate) fn check() {
    assert_eq!(kind(&[0, 0x0fffffff], 2, 1), 0);
    assert_eq!(kind(&[0, 0xffffffff], 2, 1), 2);
    assert_eq!(kind(&[0, 0xff203756], 2, 1), 1);
    let icon = TilePixels::decode(WALLS[0].2).unwrap();
    assert_eq!(icon.w.max(icon.h), 160);
    assert!(icon.attach().is_some());
    assert!(TilePixels::decode(b"invalid png").is_none());
}
