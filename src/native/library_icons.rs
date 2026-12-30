//! Library icon import deliberately keeps just the resized, metadata-free PNG.
//! The Windows Imaging Component selects the largest ICO frame before scaling.
use crate::com::{iid, method, Com, Id};
use crate::win::*;
use std::{os::windows::fs::OpenOptionsExt, path::Path};

const FACTORY: Id = iid(0xcacaf26293704615a13b9f5539da4c0a);
const INTERFACE: Id = iid(0xec5ec8a9c39543149c7754d7a935ff70);
const PNG: Id = iid(0x1b7cfaf4713f473cbbcd6137425faeaf);
const BGRA: Id = iid(0x6fddc3244e034bfeb1853d77768dc90f);
const SIDE: u32 = 96;
const MAX_SIDE: u32 = 1920;
extern "system" {
    fn CoCreateInstance(clsid: &Id, outer: H, context: u32, id: &Id, out: &mut H) -> i32;
    fn WICConvertBitmapSource(format: &Id, input: H, out: &mut H) -> i32;
    fn CreateStreamOnHGlobal(memory: H, delete: i32, stream: &mut H) -> i32;
}

fn factory() -> Option<Com> {
    Com::out(|out| unsafe { CoCreateInstance(&FACTORY, 0, 1, &INTERFACE, out) })
}
fn encode(factory: &Com, w: u32, h: u32, pixels: &[u8]) -> Option<Vec<u8>> {
    if !(1..=MAX_SIDE).contains(&w) || !(1..=MAX_SIDE).contains(&h) || pixels.len() != (w * h * 4) as usize {
        return None;
    }
    let stream = Com::out(|out| unsafe { CreateStreamOnHGlobal(0, 1, out) })?;
    let encoder = Com::out(|out| method!(factory.0,8,*const Id=>&PNG,H=>0,*mut H=>out))?;
    if method!(encoder.0,3,H=>stream.0,u32=>2) < 0 {
        return None;
    }
    let frame = Com::out(|out| method!(encoder.0,10,*mut H=>out,H=>0))?;
    let mut format = BGRA;
    if method!(frame.0,3,H=>0) < 0
        || method!(frame.0,4,u32=>w,u32=>h) < 0
        || method!(frame.0,6,*mut Id=>&mut format) < 0
        || format != BGRA
        || method!(frame.0,10,u32=>h,u32=>4*w,u32=>4*w*h,*const u8=>pixels.as_ptr()) < 0
        || method!(frame.0, 12) < 0
        || method!(encoder.0, 11) < 0
    {
        return None;
    }
    drop(frame);
    drop(encoder);
    let mut n = 0u64;
    if method!(stream.0,5,i64=>0,u32=>2,*mut u64=>&mut n) < 0
        || !(24..=16 * 1024 * 1024).contains(&n)
        || method!(stream.0,5,i64=>0,u32=>0,H=>0) < 0
    {
        return None;
    }
    let mut bytes = vec![0u8; n as usize];
    let mut copied = 0;
    if method!(stream.0,3,*mut u8=>bytes.as_mut_ptr(),u32=>n as u32,*mut u32=>&mut copied) < 0
        || copied != n as u32
    {
        return None;
    }
    Some(bytes)
}
fn scaled(w: u32, h: u32, side: u32) -> (u32, u32) {
    let longest = w.max(h).max(side);
    let scale = |n: u32| ((n * side + longest / 2) / longest).max(1);
    (scale(w), scale(h))
}
fn decode(file: &Path, side: u32) -> Option<Vec<u8>> {
    if !(1..=MAX_SIDE).contains(&side) {
        return None;
    }
    let guard = std::fs::File::options().read(true).share_mode(1).open(file).ok()?;
    let meta = guard.metadata().ok()?;
    if !meta.is_file() || !(8..=64 * 1024 * 1024).contains(&meta.len()) {
        return None;
    }
    let factory = factory()?;
    let path = wide(file.to_str()?);
    let decoder = Com::out(
        |out| method!(factory.0,3,*const u16=>path.as_ptr(),H=>0,u32=>0x80000000,u32=>0,*mut H=>out),
    )?;
    let mut count = 0;
    if method!(decoder.0,12,*mut u32=>&mut count) < 0 || !(1..=128).contains(&count) {
        return None;
    }
    let mut largest = None;
    let mut area = 0;
    for i in 0..count {
        let frame = Com::out(|out| method!(decoder.0,13,u32=>i,*mut H=>out))?;
        let (mut w, mut h) = (0u32, 0u32);
        if method!(frame.0,3,*mut u32=>&mut w,*mut u32=>&mut h) < 0
            || w == 0
            || h == 0
            || w.max(h) > 16384
            || w * h > 40_000_000
        {
            return None;
        }
        if w * h > area {
            largest = Some((frame, w, h));
            area = w * h;
        }
    }
    let (frame, iw, ih) = largest?;
    let (w, h) = scaled(iw, ih, side);
    let source = if (w, h) != (iw, ih) {
        let scaler = Com::out(|out| method!(factory.0,11,*mut H=>out))?;
        if method!(scaler.0,8,H=>frame.0,u32=>w,u32=>h,i32=>3) < 0 {
            return None;
        }
        scaler
    } else {
        frame
    };
    let bgra = Com::out(|out| unsafe { WICConvertBitmapSource(&BGRA, source.0, out) })?;
    let mut pixels = vec![0u8; (w * h * 4) as usize];
    if method!(bgra.0,7,H=>0,u32=>w*4,u32=>w*h*4,*mut u8=>pixels.as_mut_ptr()) < 0 {
        return None;
    }
    drop(bgra);
    drop(source);
    drop(decoder);
    encode(&factory, w, h, &pixels)
}
pub(super) fn import(file: &Path) -> Option<Vec<u8>> {
    import_scaled(file, SIDE)
}
pub(crate) fn import_scaled(file: &Path, side: u32) -> Option<Vec<u8>> {
    // Called exclusively by the decoder worker. Never change the UI thread's apartment.
    if unsafe { CoInitializeEx(0, 0) } < 0 {
        return None;
    }
    let png = decode(file, side);
    unsafe { CoUninitialize() };
    png
}

// The original 24-unit vector outlines, flattened in tenths of a unit.
// 255,255 starts a new stroke. No fonts, network or external artwork required.
const PRESETS: [(&str, u32, u32, &[u8]); 12] = [
    ("终端", 0x358b9c, 0x12546f, &[55, 70, 110, 120, 55, 170, 255, 255, 125, 170, 185, 170]),
    (
        "代码",
        0x567bdd,
        0x3845a2,
        &[80, 80, 47, 120, 80, 160, 255, 255, 160, 80, 193, 120, 160, 160, 255, 255, 138, 61, 102, 179],
    ),
    (
        "浏览器",
        0x208eb2,
        0x204fb0,
        &[
            194, 120, 193, 130, 191, 139, 188, 148, 184, 157, 179, 165, 172, 172, 165, 179, 157, 184, 148,
            188, 139, 191, 130, 193, 120, 194, 110, 193, 101, 191, 92, 188, 83, 184, 75, 179, 68, 172, 61,
            165, 56, 157, 52, 148, 49, 139, 47, 130, 46, 120, 47, 110, 49, 101, 52, 92, 56, 83, 61, 75, 68,
            68, 75, 61, 83, 56, 92, 52, 101, 49, 110, 47, 120, 46, 130, 47, 139, 49, 148, 52, 157, 56, 165,
            61, 172, 68, 179, 75, 184, 83, 188, 92, 191, 101, 193, 110, 194, 120, 194, 120, 255, 255, 149,
            86, 133, 132, 91, 154, 107, 108, 149, 86,
        ],
    ),
    (
        "文件夹",
        0xd8933d,
        0xa5552d,
        &[
            45, 80, 45, 75, 47, 72, 49, 69, 52, 67, 55, 65, 60, 65, 96, 65, 116, 85, 178, 85, 183, 85, 187,
            87, 191, 89, 193, 92, 195, 95, 195, 100, 195, 161, 195, 165, 193, 169, 191, 172, 188, 173, 185,
            175, 180, 175, 60, 175, 55, 175, 52, 173, 49, 171, 47, 168, 45, 165, 45, 160, 45, 80, 255, 255,
            50, 105, 190, 105,
        ],
    ),
    (
        "笔记",
        0xa878d2,
        0x69449f,
        &[
            82, 48, 168, 48, 172, 48, 175, 49, 177, 51, 179, 53, 180, 56, 180, 60, 180, 180, 180, 184, 179,
            187, 177, 189, 175, 191, 172, 192, 168, 192, 82, 192, 78, 192, 75, 191, 73, 189, 71, 187, 70,
            184, 70, 180, 70, 60, 70, 56, 71, 53, 73, 51, 75, 49, 78, 48, 82, 48, 82, 48, 255, 255, 54, 80,
            85, 80, 255, 255, 54, 120, 85, 120, 255, 255, 54, 160, 85, 160, 255, 255, 110, 90, 150, 90, 255,
            255, 110, 125, 150, 125,
        ],
    ),
    (
        "绘图",
        0xdb7e76,
        0xae456e,
        &[
            88, 143, 159, 62, 163, 58, 168, 55, 172, 54, 176, 54, 181, 55, 185, 58, 188, 62, 190, 66, 191,
            70, 190, 74, 188, 78, 184, 83, 112, 160, 88, 143, 255, 255, 96, 150, 90, 146, 85, 144, 80, 143,
            76, 143, 72, 144, 69, 145, 66, 148, 64, 151, 62, 155, 60, 159, 59, 163, 59, 167, 58, 171, 57,
            175, 56, 179, 54, 182, 52, 185, 49, 188, 58, 190, 67, 191, 75, 190, 82, 190, 89, 188, 95, 186,
            99, 183, 103, 179, 106, 176, 107, 172, 108, 167, 107, 163,
        ],
    ),
    (
        "相机",
        0x6193aa,
        0x386276,
        &[
            50, 80, 83, 80, 97, 60, 143, 60, 157, 80, 190, 80, 192, 80, 194, 81, 195, 83, 196, 84, 197, 87,
            197, 90, 197, 170, 197, 173, 196, 176, 195, 178, 193, 179, 190, 180, 187, 180, 53, 180, 50, 180,
            47, 179, 46, 178, 44, 176, 43, 173, 43, 170, 43, 90, 43, 87, 44, 84, 45, 83, 46, 81, 48, 80, 50,
            80, 50, 80, 255, 255, 152, 129, 151, 138, 147, 146, 141, 153, 133, 158, 125, 161, 115, 161, 107,
            158, 99, 153, 93, 146, 89, 138, 88, 129, 89, 120, 93, 112, 99, 105, 107, 100, 115, 97, 125, 97,
            133, 100, 141, 105, 147, 112, 151, 120, 152, 129, 152, 129,
        ],
    ),
    (
        "音乐",
        0xc96bb0,
        0x89348a,
        &[
            95, 165, 95, 75, 175, 56, 175, 148, 255, 255, 95, 96, 175, 77, 255, 255, 95, 165, 94, 171, 92,
            176, 88, 181, 83, 184, 77, 187, 72, 189, 66, 189, 60, 188, 55, 187, 51, 184, 49, 179, 48, 173,
            49, 168, 51, 163, 55, 159, 60, 155, 66, 153, 72, 151, 77, 150, 83, 151, 88, 152, 92, 155, 94,
            159, 95, 165, 95, 165, 255, 255, 175, 148, 174, 154, 172, 158, 168, 163, 163, 166, 158, 169, 153,
            171, 147, 172, 142, 171, 137, 170, 133, 167, 131, 163, 130, 157, 131, 152, 133, 147, 137, 142,
            142, 139, 147, 136, 153, 135, 158, 134, 163, 134, 168, 136, 172, 138, 174, 142, 175, 148, 175,
            148,
        ],
    ),
    (
        "视频",
        0xdd7658,
        0xb64545,
        &[
            61, 60, 179, 60, 182, 60, 185, 61, 187, 63, 189, 65, 190, 68, 190, 72, 190, 168, 190, 172, 189,
            175, 187, 177, 185, 179, 182, 180, 179, 180, 61, 180, 58, 180, 55, 179, 53, 177, 51, 175, 50,
            172, 50, 168, 50, 72, 50, 68, 51, 65, 53, 63, 55, 61, 58, 60, 61, 60, 61, 60, 255, 255, 103, 90,
            150, 120, 103, 150, 103, 90,
        ],
    ),
    (
        "聊天",
        0x36a58b,
        0x21746e,
        &[
            189, 115, 188, 125, 186, 134, 183, 142, 179, 149, 174, 156, 168, 162, 161, 166, 154, 171, 146,
            174, 137, 176, 128, 178, 119, 178, 115, 178, 111, 178, 107, 177, 103, 176, 98, 175, 94, 174, 57,
            190, 65, 158, 56, 147, 50, 135, 47, 124, 47, 112, 49, 101, 54, 90, 60, 81, 69, 72, 79, 65, 92,
            60, 106, 56, 121, 55, 131, 55, 140, 57, 149, 59, 156, 63, 164, 67, 170, 72, 176, 77, 180, 83,
            184, 90, 187, 98, 188, 106, 189, 115, 189, 115, 255, 255, 87, 115, 90, 115, 255, 255, 118, 115,
            121, 115, 255, 255, 149, 115, 152, 115,
        ],
    ),
    (
        "游戏",
        0x827bde,
        0x5143a0,
        &[
            86, 75, 78, 75, 72, 78, 66, 81, 62, 87, 58, 93, 55, 102, 41, 155, 40, 162, 40, 169, 42, 174, 44,
            177, 47, 180, 51, 181, 56, 180, 61, 179, 67, 175, 73, 170, 80, 163, 87, 155, 153, 155, 160, 163,
            167, 170, 173, 175, 179, 179, 184, 180, 189, 181, 193, 180, 196, 177, 198, 174, 200, 169, 200,
            162, 199, 155, 185, 102, 182, 93, 178, 87, 174, 81, 168, 78, 162, 75, 154, 75, 86, 75, 255, 255,
            71, 117, 107, 117, 255, 255, 89, 99, 89, 135, 255, 255, 148, 121, 150, 121, 255, 255, 167, 103,
            169, 103,
        ],
    ),
    (
        "工具",
        0x71927d,
        0x3f625d,
        &[
            178, 55, 169, 53, 159, 52, 150, 54, 141, 57, 133, 62, 126, 69, 121, 77, 118, 86, 116, 95, 117,
            105, 119, 114, 55, 178, 53, 181, 52, 184, 52, 187, 52, 190, 54, 192, 57, 195, 60, 197, 63, 198,
            66, 198, 69, 197, 72, 196, 75, 193, 138, 130, 147, 131, 156, 130, 164, 127, 172, 122, 179, 117,
            185, 110, 189, 102, 191, 93, 192, 84, 191, 75, 162, 103, 139, 80, 178, 55,
        ],
    ),
];
pub(super) fn label(index: usize) -> &'static str {
    PRESETS[index].0
}
pub(super) const COUNT: usize = PRESETS.len();
fn raster(index: usize) -> Vec<u8> {
    let (_, top, bottom, points) = PRESETS[index];
    let mut stroke = [0u8; 96 * 96];
    let mut previous: Option<(f32, f32)> = None;
    for point in points.chunks_exact(2) {
        if point[0] == 255 {
            previous = None;
            continue;
        }
        let (x, y) = (point[0] as f32 * 0.4, point[1] as f32 * 0.4);
        if let Some((a, b)) = previous {
            let (dx, dy) = (x - a, y - b);
            let length = (dx * dx + dy * dy).max(0.01);
            for j in (b.min(y) - 4.) as usize..((b.max(y) + 5.) as usize).min(96) {
                for i in (a.min(x) - 4.) as usize..((a.max(x) + 5.) as usize).min(96) {
                    let (u, v) = (i as f32 + 0.5 - a, j as f32 + 0.5 - b);
                    let t = ((u * dx + v * dy) / length).clamp(0., 1.);
                    let r = ((u - dx * t).powi(2) + (v - dy * t).powi(2)).sqrt();
                    let mask = &mut stroke[j * 96 + i];
                    *mask = (*mask).max(((3.4 - r) * 255.) as u8);
                }
            }
        }
        previous = Some((x, y));
    }
    let mut pixels = vec![0u8; 96 * 96 * 4];
    for (i, pixel) in pixels.chunks_exact_mut(4).enumerate() {
        let (x, y) = ((i % 96) as f32 - 47.5, (i / 96) as f32 - 47.5);
        let corner = ((x.abs() - 24.4).max(0.).powi(2) + (y.abs() - 24.4).max(0.).powi(2)).sqrt();
        pixel[3] = ((22.1 - corner) * 255.) as u8;
        let t = (0.5 + (x * 0.422618 + y * 0.906308) / 122.26).clamp(0., 1.);
        let ink = stroke[i] as f32 / 255.;
        for (k, channel) in pixel[..3].iter_mut().enumerate() {
            let a = ((top >> (8 * k)) & 255) as f32;
            let b = ((bottom >> (8 * k)) & 255) as f32;
            *channel = ((a + (b - a) * t) * (1. - ink) + 255. * ink + 0.5) as u8;
        }
    }
    pixels
}
pub(super) fn preset(index: usize) -> Option<Vec<u8>> {
    PRESETS.get(index)?;
    encode(&factory()?, SIDE, SIDE, &raster(index))
}

#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    let path = base.join(format!("library-icon-{}.tmp", std::process::id()));
    assert!(!path.exists());
    assert_eq!(scaled(20, 30, SIDE), (20, 30));
    assert_eq!(scaled(1440, 2560, SIDE), (54, 96));
    assert_eq!(scaled(3840, 2160, MAX_SIDE), (1920, 1080));
    let mut unique = std::collections::HashSet::new();
    for i in 0..COUNT {
        let png = preset(i).unwrap();
        assert_eq!(&png[0..8], b"\x89PNG\r\n\x1a\n");
        assert_eq!(&png[16..24], &[0, 0, 0, 96, 0, 0, 0, 96]);
        assert!(unique.insert(png));
    }
    assert!(preset(COUNT).is_none());
    std::fs::write(&path, b"not an icon").unwrap();
    assert!(decode(&path, SIDE).is_none());
    // An ICO often places its smallest frame first.
    let small = encode(&factory().unwrap(), 16, 16, &[255; 16 * 16 * 4]).unwrap();
    let large = preset(1).unwrap();
    let mut ico = vec![0, 0, 1, 0, 2, 0];
    let mut offset = 38u32;
    for (side, frame) in [(16, &small), (96, &large)] {
        ico.extend_from_slice(&[side, side, 0, 0, 1, 0, 32, 0]);
        ico.extend_from_slice(&(frame.len() as u32).to_le_bytes());
        ico.extend_from_slice(&offset.to_le_bytes());
        offset += frame.len() as u32;
    }
    ico.extend(small);
    ico.extend(large);
    std::fs::write(&path, ico).unwrap();
    assert_eq!(&decode(&path, SIDE).unwrap()[16..24], &[0, 0, 0, 96, 0, 0, 0, 96]);
    std::fs::write(&path, crate::draw::WALLS[1].2).unwrap();
    let input = path.clone();
    let png = std::thread::spawn(move || import(&input)).join().unwrap().unwrap();
    assert_eq!(&png[16..24], &[0, 0, 0, 96, 0, 0, 0, 64]);
    assert!(png.len() <= 65536);
    std::fs::remove_file(path).unwrap();
}
