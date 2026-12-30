//! Verify the signature, file end, frame count, physical dimensions and
//! every decoded row before passing a static photo to Windows.
use super::com::*;
use super::*;
use std::{
    io::{Seek, SeekFrom},
    os::windows::fs::OpenOptionsExt,
};
extern "system" {
    fn CoCreateInstance(clsid: &Id, outer: H, context: u32, id: &Id, out: &mut H) -> i32;
    fn WICConvertBitmapSource(format: &Id, input: H, out: &mut H) -> i32;
}
const FACTORY: Id = iid(0xcacaf26293704615a13b9f5539da4c0a);
const INTERFACE: Id = iid(0xec5ec8a9c39543149c7754d7a935ff70);
const PNG: Id = iid(0x1b7cfaf4713f473cbbcd6137425faeaf);
const BGRA: Id = iid(0x6fddc3244e034bfeb1853d77768dc90f);
fn format(file: &mut File, n: u64) -> Option<&'static str> {
    if !(24..=LIMIT).contains(&n) {
        return None;
    }
    let mut begin = [0; 24];
    file.read_exact(&mut begin).ok()?;
    let mut end = [0; 12];
    file.seek(SeekFrom::End(-12)).ok()?;
    file.read_exact(&mut end).ok()?;
    if begin.starts_with(&[0xff, 0xd8, 0xff]) && end.ends_with(&[0xff, 0xd9]) {
        return Some("jpg");
    }
    if begin.starts_with(b"\x89PNG\r\n\x1a\n") && &end == b"\0\0\0\0IEND\xaeB\x60\x82" {
        let mut offset = 8u64;
        for _ in 0..16384 {
            let mut chunk = [0u8; 8];
            file.seek(SeekFrom::Start(offset)).ok()?;
            file.read_exact(&mut chunk).ok()?;
            if &chunk[4..] == b"acTL" {
                return None;
            }
            if &chunk[4..] == b"IDAT" {
                return Some("png");
            }
            offset += 12 + u32::from_be_bytes(chunk[..4].try_into().ok()?) as u64;
            if offset >= n {
                return None;
            }
        }
    }
    if begin.starts_with(b"RIFF")
        && &begin[8..12] == b"WEBP"
        && u32::from_le_bytes(begin[4..8].try_into().ok()?) as u64 + 8 == n
        && (&begin[12..16] != b"VP8X" || begin[20] & 2 == 0)
    {
        return Some("webp");
    }
    None
}
struct Png {
    frame: Com,
    encoder: Com,
    _stream: Com,
}
impl Png {
    fn open(factory: &Com, target: &Path, (w, h): Size) -> Option<Self> {
        let stream = Com::out(|out| method!(factory.0,14,*mut H=>out))?;
        let text = wide(target.to_str()?);
        let encoder = Com::out(|out| method!(factory.0,8,*const Id=>&PNG,H=>0,*mut H=>out))?;
        if method!(stream.0,15,*const u16=>text.as_ptr(),u32=>0x40000000) < 0
            || method!(encoder.0,3,H=>stream.0,u32=>2) < 0
        {
            return None;
        }
        let frame = Com::out(|out| method!(encoder.0,10,*mut H=>out,H=>0))?;
        let mut bgra = BGRA;
        if method!(frame.0,3,H=>0) < 0
            || method!(frame.0,4,i32=>w,i32=>h) < 0
            || method!(frame.0,6,*mut Id=>&mut bgra) < 0
            || bgra != BGRA
        {
            return None;
        }
        Some(Self { frame, encoder, _stream: stream })
    }
}
pub(super) fn validate(
    file: &Path,
    generated: &Path,
    size: Size,
    cancel: &AtomicBool,
) -> Result<&'static str> {
    running(cancel)?;
    let meta = file.symlink_metadata().map_err(|_| INVALID)?;
    use std::os::windows::fs::MetadataExt;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
        return Err(INVALID);
    }
    let mut lock = File::options().read(true).share_mode(1).open(file).map_err(|_| INVALID)?;
    let ext = format(&mut lock, meta.len()).ok_or(INVALID)?;
    let factory =
        Com::out(|out| unsafe { CoCreateInstance(&FACTORY, 0, 1, &INTERFACE, out) }).ok_or(INVALID)?;
    let path = wide(file.to_str().ok_or(WRITE)?);
    let decoder = Com::out(
        |out| method!(factory.0,3,*const u16=>path.as_ptr(),H=>0,u32=>0x80000000,u32=>0,*mut H=>out),
    )
    .ok_or(INVALID)?;
    let mut count = 0;
    if method!(decoder.0,12,*mut u32=>&mut count) < 0 || count != 1 {
        return Err(INVALID);
    }
    let frame = Com::out(|out| method!(decoder.0,13,u32=>0,*mut H=>out)).ok_or(INVALID)?;
    let (mut w, mut h) = (0, 0);
    if method!(frame.0,3,*mut i32=>&mut w,*mut i32=>&mut h) < 0 || (w, h) != size || !fits(size, (1, 1)) {
        return Err(INVALID);
    }
    let source = Com::out(|out| unsafe { WICConvertBitmapSource(&BGRA, frame.0, out) }).ok_or(INVALID)?;
    let png = if ext == "webp" {
        File::create_new(generated).map_err(|_| WRITE)?;
        Some(Png::open(&factory, generated, size).ok_or(WRITE)?)
    } else {
        None
    };
    let stride = w as u32 * 4;
    let mut data = vec![0u8; stride as usize * 32];
    for y in (0..h).step_by(32) {
        running(cancel)?;
        let rows = (h - y).min(32);
        let region = [0, y, w, rows];
        let len = rows as u32 * stride;
        if method!(source.0,7,*const i32=>region.as_ptr(),u32=>stride,u32=>len,*mut u8=>data.as_mut_ptr()) < 0
        {
            return Err(INVALID);
        }
        if let Some(p) = &png {
            if method!(p.frame.0,10,i32=>rows,u32=>stride,u32=>len,*const u8=>data.as_ptr()) < 0 {
                return Err(WRITE);
            }
        }
    }
    if let Some(p) = png {
        if method!(p.frame.0, 12) < 0 || method!(p.encoder.0, 11) < 0 {
            return Err(WRITE);
        }
        drop(p);
        if !generated.metadata().is_ok_and(|m| m.len() <= LIMIT) {
            return Err(WRITE);
        }
    }
    Ok(ext)
}
#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    let photo = base.join("hao-fixture.jpg");
    let out = base.join("hao-fixture.tmp");
    let jpg = crate::draw::WALLS[1].2;
    fs::write(&photo, jpg).unwrap();
    assert_eq!(format(&mut File::open(&photo).unwrap(), jpg.len() as u64), Some("jpg"));
    assert_eq!(validate(&photo, &out, (4476, 2984), &AtomicBool::new(false)), Ok("jpg"));
    assert!(validate(&photo, &out, (1, 1), &AtomicBool::new(false)).is_err());
    fs::write(&photo, &jpg[..jpg.len() - 2]).unwrap();
    assert!(format(&mut File::open(&photo).unwrap(), jpg.len() as u64 - 2).is_none());
    synthetic_png(&out);
    assert_eq!(validate(&out, &photo, (2, 1), &AtomicBool::new(false)), Ok("png"));
    assert_eq!(validate(&out, &photo, (2, 1), &AtomicBool::new(true)), Err(STOP));
    fs::remove_file(out).unwrap();
    fs::remove_file(photo).unwrap();
}
#[cfg(native_test)]
pub(super) fn synthetic_png(out: &Path) {
    let factory = Com::out(|out| unsafe { CoCreateInstance(&FACTORY, 0, 1, &INTERFACE, out) }).unwrap();
    let writer = Png::open(&factory, out, (2, 1)).unwrap();
    let pixels = [240, 100, 10, 255, 140, 184, 18, 255u8];
    assert!(method!(writer.frame.0,10,i32=>1,u32=>8,u32=>8,*const u8=>pixels.as_ptr()) >= 0);
    assert!(method!(writer.frame.0, 12) >= 0 && method!(writer.encoder.0, 11) >= 0);
    drop(writer);
}
