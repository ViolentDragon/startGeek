//! Buffered drawing shared by all native windows. The large paint buffer
//! and decoded wallpaper are transient, including when only the tray remains.
use crate::win::*;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    Arc,
};
use std::{cell::RefCell, collections::HashMap};
#[path = "backdrop.rs"]
mod backdrop;
#[path = "tile_pixels.rs"]
mod tile_pixels;
#[path = "../visual.rs"]
mod visual;
pub(crate) use tile_pixels::{light_icon, TilePicture, TilePixels};
#[repr(C)]
struct Startup {
    version: u32,
    callback: H,
    worker: i32,
    codecs: i32,
}
extern "system" {
    fn GdiplusStartup(token: &mut H, settings: &Startup, output: H) -> i32;
    fn GdiplusShutdown(token: H);
    fn GdipDeleteGraphics(g: H) -> i32;
    fn GdipSetSmoothingMode(g: H, mode: i32) -> i32;
    fn GdipSetInterpolationMode(g: H, mode: i32) -> i32;
    fn GdipCreateSolidFill(color: u32, b: &mut H) -> i32;
    fn GdipDeleteBrush(b: H) -> i32;
    fn GdipCreatePath(fill: i32, p: &mut H) -> i32;
    fn GdipDeletePath(p: H) -> i32;
    fn GdipAddPathArcI(p: H, x: i32, y: i32, w: i32, h: i32, start: f32, sweep: f32) -> i32;
    fn GdipClosePathFigure(p: H) -> i32;
    fn GdipFillPath(g: H, b: H, p: H) -> i32;
    fn GdipFillRectangleI(g: H, b: H, x: i32, y: i32, w: i32, h: i32) -> i32;
    fn GdipLoadImageFromStream(stream: H, image: &mut H) -> i32;
    fn GdipDisposeImage(image: H) -> i32;
    fn GdipGetImageWidth(image: H, w: &mut u32) -> i32;
    fn GdipGetImageHeight(image: H, h: &mut u32) -> i32;
    fn GdipDrawImageRectI(g: H, image: H, x: i32, y: i32, w: i32, h: i32) -> i32;
    fn GdipCreateBitmapFromScan0(
        w: i32,
        h: i32,
        stride: i32,
        format: i32,
        bytes: *mut u8,
        image: &mut H,
    ) -> i32;
    fn GdipGetImageGraphicsContext(image: H, g: &mut H) -> i32;
    fn SHCreateMemStream(data: *const u8, size: u32) -> H;
    fn CreateCompatibleDC(dc: H) -> H;
    fn CreateDIBSection(dc: H, header: *const i32, usage: u32, bits: &mut *mut u8, file: H, offset: u32)
        -> H;
    fn UpdateLayeredWindow(
        h: H,
        dst: H,
        at: H,
        size: &Point,
        src: H,
        origin: &Point,
        key: u32,
        blend: &u32,
        flags: u32,
    ) -> i32;
    fn GdiFlush() -> i32;
    fn DeleteDC(dc: H) -> i32;
    fn BitBlt(dc: H, x: i32, y: i32, w: i32, h: i32, src: H, sx: i32, sy: i32, op: u32) -> i32;
    fn DrawTextW(dc: H, s: *const u16, len: i32, rect: &mut Rect, flags: u32) -> i32;
    fn SetBkMode(dc: H, mode: i32) -> i32;
    fn DrawIconEx(dc: H, x: i32, y: i32, icon: H, w: i32, h: i32, step: u32, brush: H, flags: u32) -> i32;
}
pub struct Engine(H);
impl Engine {
    pub fn new() -> Option<Self> {
        let mut token = 0;
        let input = Startup { version: 1, callback: 0, worker: 0, codecs: 1 };
        if unsafe { GdiplusStartup(&mut token, &input, 0) } == 0 {
            Some(Self(token))
        } else {
            None
        }
    }
}
impl Drop for Engine {
    fn drop(&mut self) {
        unsafe {
            GdiplusShutdown(self.0);
        }
    }
}
pub struct Picture {
    stream: H,
    pub(crate) image: H,
    w: u32,
    h: u32,
}
impl Picture {
    // A user can assign a full resolution photo as an icon. Keep only a
    // transparent, aspect-preserving tile, never its stream or decoded source.
    pub fn tile(bytes: &[u8]) -> Option<Self> {
        let source = Self::load(bytes)?;
        let longest = source.w.max(source.h);
        if longest <= 160 && bytes.len() <= 32768 {
            return Some(source);
        }
        let side = |x: u32| ((x as u64 * longest.min(160) as u64 / longest as u64) as u32).max(1);
        let (w, h) = (side(source.w), side(source.h));
        let mut tile = Self { stream: 0, image: 0, w, h };
        unsafe {
            if GdipCreateBitmapFromScan0(
                w as i32,
                h as i32,
                0,
                0x26200a,
                std::ptr::null_mut(),
                &mut tile.image,
            ) != 0
            {
                return None;
            }
            let mut graphics = 0;
            if GdipGetImageGraphicsContext(tile.image, &mut graphics) != 0 {
                return None;
            }
            GdipSetInterpolationMode(graphics, 7);
            let ok = GdipDrawImageRectI(graphics, source.image, 0, 0, w as i32, h as i32);
            GdipDeleteGraphics(graphics);
            (ok == 0).then_some(tile)
        }
    }
    #[cfg(native_test)]
    pub fn tile_check() {
        tile_pixels::check();
        backdrop::check();
        assert_eq!(Canvas::solid_ink(0x000000, 0), 0xffffff);
        assert_eq!(Canvas::solid_ink(0xffffff, 0), 0);
        assert_eq!(Canvas::solid_ink(0x757575, 0), 0xffffff);
        assert_eq!(Canvas::solid_ink(0x767676, 0), 0);
        assert_eq!(Canvas::solid_ink(0, 100), Canvas::solid_ink(0xffffff, 100));
        assert_eq!(Canvas::backdrop_pixel(0x123456, 255), 0xff123456);
        assert_eq!(Canvas::backdrop_pixel(0x123456, 127), 0x7f091a2b);
        let tile = Self::tile(WALLS[0].2).unwrap();
        assert_eq!(tile.w.max(tile.h), 160);
        assert_eq!(tile.stream, 0);
        assert!(Self::tile(&[]).is_none());
    }
    pub fn load(bytes: &[u8]) -> Option<Self> {
        if bytes.is_empty() || bytes.len() > 64 * 1024 * 1024 {
            return None;
        }
        unsafe {
            let stream = SHCreateMemStream(bytes.as_ptr(), bytes.len() as u32);
            if stream == 0 {
                return None;
            }
            let mut p = Self { stream, image: 0, w: 0, h: 0 };
            if GdipLoadImageFromStream(stream, &mut p.image) != 0 || p.image == 0 {
                return None;
            }
            GdipGetImageWidth(p.image, &mut p.w);
            GdipGetImageHeight(p.image, &mut p.h);
            if p.w == 0 || p.h == 0 || p.w as u64 * p.h as u64 > 40_000_000 {
                return None;
            }
            Some(p)
        }
    }
}
impl Drop for Picture {
    fn drop(&mut self) {
        unsafe {
            if self.image != 0 {
                GdipDisposeImage(self.image);
            }
            if self.stream == 0 {
                return;
            }
            let release: unsafe extern "system" fn(H) -> u32 =
                std::mem::transmute(*(*(self.stream as *const *const H)).add(2));
            release(self.stream);
        }
    }
}
// Link the bytes themselves, not a relocatable pointer, into an ordered
// read-only section. Code and translated labels can change independently.
macro_rules! wallpaper {
    ($name:literal, $file:literal, $section:literal) => {{
        #[link_section = $section]
        static IMAGE: [u8; include_bytes!(concat!("../", $file)).len()] = *include_bytes!(concat!("../", $file));
        ($name, $file, &IMAGE)
    }};
}
pub const WALLS: [(&str, &str, &[u8]); 9] = [
    wallpaper!("星潮", "StarTide.jpg", ".qige$50"),
    wallpaper!("纸灯", "WallpaperLantern.jpg", ".qige$11"),
    wallpaper!("听雨", "WallpaperRain.png", ".qige$12"),
    wallpaper!("月门", "WallpaperMoon.png", ".qige$13"),
    wallpaper!("疏梅", "WallpaperPlum.png", ".qige$14"),
    wallpaper!("雪境", "WallpaperAlpine.jpg", ".qige$15"),
    wallpaper!("暮湾", "WallpaperDusk.jpg", ".qige$16"),
    wallpaper!("松影", "WallpaperPine.jpg", ".qige$17"),
    wallpaper!("远轨", "WallpaperOrbit.jpg", ".qige$18"),
];
pub fn bgr(rgb: u32) -> u32 {
    (rgb & 255) << 16 | (rgb & 0xff00) | ((rgb >> 16) & 255)
}

// A posted window message may arrive before JoinHandle::is_finished becomes
// true. Send the result first so painting never waits for a polling interval.
struct RenderJob {
    cancelled: Arc<AtomicBool>,
    pixels: std::sync::mpsc::Receiver<Option<Vec<u8>>>,
    worker: Option<std::thread::JoinHandle<()>>,
}
impl RenderJob {
    fn start(window: H, draw: impl FnOnce(&AtomicBool) -> Option<Vec<u8>> + Send + 'static) -> Self {
        let (tx, pixels) = std::sync::mpsc::channel();
        let cancelled = Arc::new(AtomicBool::new(false));
        let stop = cancelled.clone();
        let worker = std::thread::spawn(move || {
            background_priority();
            if stop.load(Ordering::Acquire) {
                return;
            }
            let result = if unsafe { CoInitializeEx(0, 0) } >= 0 {
                let result = draw(&stop);
                unsafe {
                    CoUninitialize();
                }
                result
            } else {
                None
            };
            // A cancelled frame must not sit in a hidden window's mailbox.
            let result = if stop.load(Ordering::Acquire) { None } else { result };
            if tx.send(result).is_ok() {
                unsafe {
                    PostMessageW(window, crate::work::READY, 0, 0);
                }
            }
        });
        Self { pixels, worker: Some(worker), cancelled }
    }
    fn take(slot: &mut Option<Self>) -> Option<Option<Vec<u8>>> {
        use std::sync::mpsc::TryRecvError;
        let job = slot.as_mut()?;
        let frame = match job.pixels.try_recv() {
            Ok(v) => v,
            Err(TryRecvError::Empty) => return None,
            Err(TryRecvError::Disconnected) => None,
        };
        // All image processing is complete. The thread has at most a
        // nonblocking PostMessage left to do, with no GDI objects in use.
        job.worker.take();
        *slot = None;
        Some(frame)
    }
}
impl Drop for RenderJob {
    fn drop(&mut self) {
        if let Some(handle) = self.worker.take() {
            self.cancelled.store(true, Ordering::Release);
            let _ = handle.join();
        }
    }
}

/// Decode and resample once outside the message pump. No GDI+ handle crosses
/// threads. Retain only viewport pixels while the panel is visible.
#[derive(Default)]
pub struct Backdrop {
    pending: Option<(H, usize, Option<Arc<[u8]>>, i32, u32, i32)>,
    frame: Option<Vec<u8>>,
    job: Option<RenderJob>,
    size: (i32, i32),
    stale: bool,
}
impl Backdrop {
    #[cfg(native_test)]
    pub fn ready(&self) -> bool {
        self.frame.is_some()
    }
    pub fn clear(&mut self) {
        self.pending = None;
        if let Some(job) = &self.job {
            job.cancelled.store(true, Ordering::Release);
        }
        // A finished render may still be queued while the window is hidden.
        // Reclaim it now, without waiting for a running decoder on the UI thread.
        let _ = RenderJob::take(&mut self.job);
        self.frame = None;
        self.stale = true;
    }
    pub fn finished(&mut self) -> bool {
        let Some(result) = RenderJob::take(&mut self.job) else {
            return false;
        };
        if !self.stale {
            self.frame = result;
        }
        true
    }
    pub fn frame_for(
        &mut self,
        c: &Canvas,
        id: usize,
        custom: Option<std::sync::Arc<[u8]>>,
        fit: i32,
        bg: u32,
        opacity: i32,
    ) -> Option<&[u8]> {
        let (w, h) = (c.width, c.height);
        if self.size != (w, h) {
            self.clear();
            self.size = (w, h);
        }
        self.finished();
        if self.frame.is_some() || opacity == 0 || self.job.is_some() || !self.stale {
            return self.frame.as_deref();
        }
        self.stale = false;
        // Present text and icons before competing with WIC for CPU and disk.
        // A close or Dock -> settings transition cancels the queued work.
        self.pending = Some((c.window, id, custom, fit, bg, opacity));
        unsafe {
            PostMessageW(c.window, crate::work::READY, 0, 0);
        }
        None
    }
    pub fn start_pending(&mut self) {
        let Some((window, id, custom, fit, bg, opacity)) = self.pending.take() else {
            return;
        };
        let (w, h) = self.size;
        self.job = Some(RenderJob::start(window, move |stop| {
            backdrop::render(custom.as_deref().unwrap_or(WALLS[id].2), w, h, fit, bg, opacity, stop)
        }));
    }
}
/// Build small swatches serially and only when the Appearance tab is visited.
/// Like the main wallpaper, a thumbnail never keeps its source bitmap alive.
#[derive(Default)]
pub struct Gallery {
    scene: Backdrop,
    next: Option<RenderJob>,
    photos: Vec<Option<Vec<u8>>>,
    discarded: bool,
}
impl Gallery {
    pub fn clear(&mut self) {
        self.photos.clear();
        self.scene.clear();
        if let Some(job) = &self.next {
            job.cancelled.store(true, Ordering::Release);
        }
        self.discarded = true;
        let _ = RenderJob::take(&mut self.next);
    }
    #[cfg(native_test)]
    pub fn loaded(&self) -> usize {
        self.photos.iter().filter(|p| p.is_some()).count()
    }
    pub fn collect(&mut self) -> bool {
        let ready = self.scene.finished();
        let Some(photo) = RenderJob::take(&mut self.next) else {
            return ready;
        };
        if !self.discarded {
            self.photos.push(photo);
        }
        true
    }
    #[cfg(native_test)]
    pub fn scenic_ready(&self) -> bool {
        self.scene.ready()
    }
    pub fn scenic(&mut self, c: &Canvas, b: Rect) {
        let r = b.scaled(c.dpi);
        let (w, h) = (r.w(), r.h());
        let scene = &mut self.scene;
        if scene.size != (w, h) {
            scene.clear();
            scene.size = (w, h);
        }
        scene.finished();
        if let Some(pic) = scene.frame.as_ref() {
            let stride = (w as usize * 3 + 3) & !3;
            if pic.len() != stride * h as usize {
                return;
            }
            unsafe {
                GdiFlush();
            }
            let dst = unsafe {
                std::slice::from_raw_parts_mut(c.pixels.cast::<u32>(), c.width as usize * c.height as usize)
            };
            let radius = scale(15, c.dpi).min(w / 2).min(h / 2);
            for y in r.y.max(0)..r.bottom.min(c.height) {
                let dy = (radius - (y - r.y).min(r.bottom - y - 1)).max(0);
                let margin = radius - ((radius * radius - dy * dy) as f32).sqrt().round() as i32;
                let start = (r.x + margin).max(0);
                let stop = (r.right - margin).min(c.width);
                if stop <= start {
                    continue;
                }
                let len = (stop - start) as usize;
                let from = (y - r.y) as usize * stride + (start - r.x) as usize * 3;
                let to = (y * c.width + start) as usize;
                for (p, color) in dst[to..to + len].iter_mut().zip(pic[from..from + 3 * len].chunks_exact(3))
                {
                    *p = u32::from_le_bytes([color[0], color[1], color[2], 0]);
                }
            }
        } else if scene.stale && scene.job.is_none() {
            scene.stale = false;
            scene.job = Some(RenderJob::start(c.window, move |stop| {
                backdrop::render(WALLS[0].2, w, h, 0, 0, 100, stop)
            }));
        }
    }
    pub fn prepare(&mut self, window: H) {
        self.collect();
        if self.next.is_some() || self.photos.len() == WALLS.len() {
            return;
        }
        let i = self.photos.len();
        self.discarded = false;
        self.next = Some(RenderJob::start(window, move |stop| {
            backdrop::render(WALLS[i].2, 116, 68, 0, 0, 100, stop)
        }));
    }
    pub fn draw(&self, c: &Canvas, i: usize, b: Rect) {
        if let Some(Some(pic)) = self.photos.get(i) {
            let r = b.scaled(c.dpi);
            let info = [40, 116, (-68i32) as u32, 0x180001, 0, 0, 0, 0, 0, 0];
            unsafe {
                // The default BLACKONWHITE mode combines pixels with bitwise AND.
                let prev = SetStretchBltMode(c.dc, 4);
                SetBrushOrgEx(c.dc, 0, 0, 0);
                StretchDIBits(
                    c.dc,
                    r.x,
                    r.y,
                    r.w(),
                    r.h(),
                    0,
                    0,
                    116,
                    68,
                    pic.as_ptr(),
                    info.as_ptr(),
                    0,
                    0xcc0020,
                );
                SetStretchBltMode(c.dc, prev);
            }
        }
    }
}
extern "system" {
    fn SetStretchBltMode(dc: H, mode: i32) -> i32;
    fn SetBrushOrgEx(dc: H, x: i32, y: i32, old: H) -> i32;
    fn StretchDIBits(
        dc: H,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        sx: i32,
        sy: i32,
        sw: i32,
        sh: i32,
        data: *const u8,
        info: *const u32,
        usage: u32,
        op: u32,
    ) -> i32;
}
impl Picture {
    fn placement(&self, b: Rect, fit: i32) -> Rect {
        placement(self.w, self.h, b, fit)
    }
}
fn placement(width: u32, height: u32, b: Rect, fit: i32) -> Rect {
    if fit == 2 {
        return b;
    }
    let sx = b.w() as f32 / width as f32;
    let sy = b.h() as f32 / height as f32;
    let ratio = if fit == 1 { sx.min(sy) } else { sx.max(sy) };
    let w = scale(width as i32, ratio);
    let h = scale(height as i32, ratio);
    rect(b.x + (b.w() - w) / 2, b.y + (b.h() - h) / 2, w, h)
}
#[derive(Default)]
struct FontSet(HashMap<(i32, i32), H>);
#[derive(Default)]
pub struct Fonts(RefCell<FontSet>);
impl Fonts {
    pub fn get(&self, size: i32, weight: i32) -> H {
        self.0.borrow_mut().get(size, weight)
    }
}
impl FontSet {
    fn get(&mut self, size: i32, weight: i32) -> H {
        *self.0.entry((size, weight)).or_insert_with(|| unsafe {
            CreateFontW(
                -size,
                0,
                0,
                0,
                weight.max(400),
                0,
                0,
                0,
                1,
                0,
                0,
                5,
                0,
                wide(if weight == 0 { "Segoe MDL2 Assets" } else { "Microsoft YaHei UI" }).as_ptr(),
            )
        })
    }
}
impl Drop for FontSet {
    fn drop(&mut self) {
        for h in self.0.values() {
            unsafe {
                DeleteObject(*h);
            }
        }
    }
}
// Main.xaml icon background and Placeholder. Rasterize once per visible grid,
// irrespective of the number of library entries. Pixels are premultiplied.
pub struct TileSurface {
    pub dpi: f32,
    side: usize,
    normal: Vec<u32>,
    empty: Vec<u32>,
}

fn mix_pixel(src: u32, dst: u32, alpha: u32) -> u32 {
    let mix = |s: u32, d: u32| (((s & 0xff00ff) * alpha + (d & 0xff00ff) * (256 - alpha)) >> 8) & 0xff00ff;
    mix(src, dst) | (mix(src >> 8, dst >> 8) << 8)
}
fn over(src: u32, dst: u32) -> u32 {
    let k = 256 - (src >> 24);
    let scaled = |p: u32| (((p & 0xff00ff) * k) >> 8) & 0xff00ff;
    src.saturating_add(scaled(dst) | (scaled(dst >> 8) << 8))
}

impl TileSurface {
    pub fn new(dpi: f32) -> Self {
        let side = scale(80, dpi).max(1) as usize;
        let mut normal = Vec::with_capacity(side * side);
        let mut empty = Vec::with_capacity(side * side);
        let depth = |x: f32, y: f32, half: f32| {
            let corner = half - 16.;
            let dx = (x.abs() - corner).max(0.);
            let dy = (y.abs() - corner).max(0.);
            16. - (dx * dx + dy * dy).sqrt()
        };
        let pixel = |rgb: u32, alpha: f32| {
            let a = alpha.round().clamp(0., 255.) as u32;
            let channel = |s: u32| ((((rgb >> s) & 255) * a + 127) / 255) << s;
            (a << 24) | channel(16) | channel(8) | channel(0)
        };
        let border = |distance: f32, bg: u32, a: f32, stroke: f32| {
            let outer = (distance * dpi + 0.5).clamp(0., 1.);
            let inner = ((distance - 1.) * dpi + 0.5).clamp(0., 1.);
            let edge = outer - inner;
            // The stroke and interior occupy disjoint fractions of a pixel.
            pixel(0xffffff, stroke * edge) + pixel(bg, a * inner)
        };
        let offset = std::f32::consts::SQRT_2; // ShadowDepth 2 at 315 degrees
        for y in 0..side {
            let y = (y as f32 + 0.5 - side as f32 * 0.5) / dpi;
            for x in 0..side {
                let x = (x as f32 + 0.5 - side as f32 * 0.5) / dpi;
                // Approximate the Gaussian edge of the 9 DIP drop shadow.
                let t = (depth(x - offset, y - offset, 29.) / 9.).clamp(-1., 1.);
                let blur = 0.5 + 0.5 * t * (1.5 - 0.5 * t * t);
                let shadow = pixel(0x3e527f, 190. * 0.16 * blur);
                let plate = over(border(depth(x, y, 29.), 0xffffff, 190., 221.), shadow);
                normal.push(plate);
                empty.push(over(border(depth(x, y, 30.), 0xe6ebfb, 223., 189.), plate));
            }
        }
        Self { dpi, side, normal, empty }
    }
}
pub const PANEL_BASE: u32 = 0xdfebfa;

// A process-owned DIB. No device context crosses the thread boundary.
// Joining the reader publishes the buffer and its initial font handles.
pub struct FirstBuffer {
    size: (i32, i32),
    bitmap: H,
    pixels: *mut u8,
    fonts: FontSet,
}
// The pointer is private and only accessible by taking sole ownership.
unsafe impl Send for FirstBuffer {}
unsafe impl Sync for FirstBuffer {}
impl FirstBuffer {
    pub fn prepare(size: (i32, i32), dpi: f32) -> Option<Self> {
        let (w, h) = size;
        if w <= 0 || h <= 0 || w as i64 * h as i64 > 8_388_608 {
            return None;
        }
        let (bitmap, pixels) = dib(0, w, h);
        let mut buffer = Self { size, bitmap, pixels, fonts: FontSet::default() };
        if bitmap == 0 || pixels.is_null() {
            return None;
        }
        // Realize the toolbar font while USER creates the first HWND.
        // The first SelectObject alone does not resolve the glyph outlines.
        // Only touch this private DIB, which is about to be filled anyway.
        unsafe {
            let dc = CreateCompatibleDC(0);
            if dc != 0 {
                let previous = SelectObject(dc, bitmap);
                if previous != 0 && previous != -1 {
                    let mut area = rect(0, 0, w, h);
                    for (font, ch) in [
                        (buffer.fonts.get(scale(12, dpi), 0), 0xe711u16),
                        (buffer.fonts.get(scale(14, dpi), 400), 0x8f6fu16),
                    ] {
                        if font != 0 && SelectObject(dc, font) != 0 {
                            DrawTextW(dc, &ch, 1, &mut area, 0x820);
                        }
                    }
                    GdiFlush();
                    SelectObject(dc, previous);
                }
                DeleteDC(dc);
            }
        }
        unsafe { std::slice::from_raw_parts_mut(pixels.cast::<u32>(), (w * h) as usize) }.fill(PANEL_BASE);
        Some(buffer)
    }
    pub fn take_fonts(&mut self) -> Fonts {
        Fonts(RefCell::new(std::mem::take(&mut self.fonts)))
    }
}
impl Drop for FirstBuffer {
    fn drop(&mut self) {
        if self.bitmap != 0 {
            unsafe { DeleteObject(self.bitmap); }
        }
    }
}
fn dib(dc: H, w: i32, h: i32) -> (H, *mut u8) {
    let mut pixels = std::ptr::null_mut();
    let header = [40, w, -h, 1 | (32 << 16), 0, 0, 0, 0, 0, 0];
    let bmp = unsafe { CreateDIBSection(dc, header.as_ptr(), 0, &mut pixels, 0, 0) };
    (bmp, pixels)
}

pub struct Canvas<'a> {
    window: H,
    pub dc: H,
    graphics: std::cell::OnceCell<(H, H)>,
    layered: std::cell::Cell<bool>,
    opacity: std::cell::Cell<u8>,
    // This memory DC belongs to just one frame. Keep the last font selected
    // across adjacent labels instead of selecting the stock font every time.
    text_font: std::cell::Cell<H>,
    pixels: *mut u8,
    prefilled: bool,
    transparent: bool,
    screen: H,
    bmp: H,
    old: H,
    width: i32,
    height: i32,
    pub w: i32,
    pub h: i32,
    pub dpi: f32,
    fonts: &'a Fonts,
}
impl<'a> Canvas<'a> {
    // A hidden HWND has no visible destination. Render into a display
    // compatible memory DC and acquire the window DC only at presentation.
    pub fn hidden(window: H, dpi: f32, fonts: &'a Fonts, first: Option<FirstBuffer>) -> Option<Self> {
        Self::with_buffer(window, dpi, fonts, false, first, true)
    }
    pub fn finish_hidden_frame(&self) {
        debug_assert_eq!(self.screen, 0);
        unsafe { GdiFlush(); }
    }

    pub fn create(window: H, dpi: f32, fonts: &'a Fonts, transparent: bool) -> Option<Self> {
        Self::with_buffer(window, dpi, fonts, transparent, None, false)
    }
    fn with_buffer(
        window: H, dpi: f32, fonts: &'a Fonts, transparent: bool, first: Option<FirstBuffer>, hidden: bool,
    ) -> Option<Self> {
        let b = client(window);
        if b.w() <= 0 || b.h() <= 0 {
            return None;
        }
        unsafe {
            let screen = if hidden { 0 } else { GetDC(window) };
            if !hidden && screen == 0 {
                return None;
            }
            let dc = CreateCompatibleDC(screen);
            // GDI text and antialiased GDI+ shapes share a top-down bitmap.
            // Reserving the top bar may have changed the predicted size.
            let first = first.filter(|v| !transparent && v.size == (b.w(), b.h()));
            let prefilled = first.is_some();
            let (bmp, pixels) = if let Some(mut prepared) = first {
                (std::mem::take(&mut prepared.bitmap), prepared.pixels)
            } else {
                dib(screen, b.w(), b.h())
            };
            if dc == 0 || bmp == 0 {
                if dc != 0 {
                    DeleteDC(dc);
                }
                if bmp != 0 {
                    DeleteObject(bmp);
                }
                if screen != 0 { ReleaseDC(window, screen); }
                return None;
            }
            let old = SelectObject(dc, bmp);
            if pixels.is_null() {
                SelectObject(dc, old);
                DeleteObject(bmp);
                DeleteDC(dc);
                if screen != 0 { ReleaseDC(window, screen); }
                return None;
            }
            if transparent {
                std::ptr::write_bytes(pixels, 0, b.w() as usize * b.h() as usize * 4);
            }
            SetBkMode(dc, 1);
            Some(Self {
                window,
                dc,
                graphics: Default::default(),
                layered: std::cell::Cell::new(transparent),
                opacity: std::cell::Cell::new(255),
                text_font: std::cell::Cell::new(0),
                pixels,
                prefilled,
                transparent,
                screen,
                bmp,
                old,
                width: b.w(),
                height: b.h(),
                w: scale(b.w(), 1. / dpi),
                h: scale(b.h(), 1. / dpi),
                dpi,
                fonts,
            })
        }
    }
    // A text and icon frame needs no GDI+ bitmap. Create the context only
    // for decoded images, layer masks or transformed antialiased shapes.
    pub(crate) fn graphics(&self) -> H {
        self.graphics
            .get_or_init(|| unsafe {
                let mut image = 0;
                let mut g = 0;
                let format = if self.transparent { 0xe200b } else { 0x22009 };
                if GdipCreateBitmapFromScan0(
                    self.width,
                    self.height,
                    self.width * 4,
                    format,
                    self.pixels,
                    &mut image,
                ) == 0
                {
                    if GdipGetImageGraphicsContext(image, &mut g) == 0 {
                        GdipSetSmoothingMode(g, 4);
                        GdipSetInterpolationMode(g, 6);
                    }
                }
                (g, image)
            })
            .0
    }
    pub fn layer_opacity(&self, alpha: u8) {
        debug_assert!(self.transparent);
        self.opacity.set(alpha);
    }
    // Only used for the first opaque layer, before any GDI commands.
    pub fn background(&self, frame: Option<&[u8]>, rgb: u32) {
        debug_assert!(!self.transparent);
        let w = self.width as usize;
        let h = self.height as usize;
        let dst = unsafe { std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), w * h) };
        if let Some(frame) = frame.filter(|v| v.len() == ((w * 3 + 3) & !3) * h) {
            backdrop::paint(frame, w, dst);
        } else {
            dst.fill(rgb & 0xffffff);
        }
    }
    fn backdrop_pixel(p: u32, a: u32) -> u32 {
        let scale = |mask| (((p & mask) * (a + 1)) >> 8) & mask;
        scale(0xff00ff) | scale(0xff00) | (a << 24)
    }
    fn backdrop_alpha(&self, transparency: i32, fade: u8) -> u32 {
        self.layered.set(true);
        self.opacity.set(fade);
        ((100 - transparency.clamp(0, 100)) * 255 / 100).max(1) as u32
    }
    // The untextured first frame can tag the entire surface in one fill.
    pub fn solid_background(&self, bg: u32, transparency: i32, fade: Option<u8>) {
        debug_assert!(!self.transparent);
        let bg = bg & 0xffffff;
        let p = fade.map_or(bg, |f| Self::backdrop_pixel(bg, self.backdrop_alpha(transparency, f)));
        if self.prefilled && p == PANEL_BASE {
            return;
        }
        let len = self.width as usize * self.height as usize;
        unsafe { std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), len) }.fill(p);
    }
    // Tag only the background. Text, tiles and the edit control are painted
    // afterwards and stay opaque. No desktop capture or extra full-size bitmap.
    pub fn mark_backdrop(&self, transparency: i32, fade: u8) {
        let a = self.backdrop_alpha(transparency, fade);
        let pixels = unsafe {
            std::slice::from_raw_parts_mut(
                self.pixels.cast::<u32>(),
                self.width as usize * self.height as usize,
            )
        };
        for p in pixels {
            *p = Self::backdrop_pixel(*p, a);
        }
    }
    // LabelContrast.At: sample the original 6-DIP grid directly from the
    // first layer before painting tiles, without a second full screen bitmap.
    fn luminance(transparency: i32) -> impl Fn(u32) -> f64 {
        static LINEAR: std::sync::LazyLock<[f64; 256]> = std::sync::LazyLock::new(|| {
            std::array::from_fn(|i| {
                if i <= 10 {
                    i as f64 / 3294.6
                } else {
                    ((i as f64 / 255. + 0.055) / 1.055).powf(2.4)
                }
            })
        });
        let alpha = (100 - transparency.clamp(0, 100)) as usize * 255 / 100;
        let grey = (255 - alpha) / 2;
        let linear = &*LINEAR;
        move |p| {
            let value = |s: u32| linear[((p >> s) & 255) as usize * alpha / 255 + grey];
            0.2126 * value(16) + 0.7152 * value(8) + 0.0722 * value(0)
        }
    }
    pub fn solid_ink(bg: u32, transparency: i32) -> u32 {
        if Self::luminance(transparency)(bg) < 0.17913 { 0xffffff } else { 0 }
    }
    pub fn ink(&self, b: Rect, transparency: i32) -> u32 {
        let luminance = Self::luminance(transparency);
        let mut light = 0.;
        let mut count = 0;
        for y in (b.y.max(0) / 6)..((b.bottom + 5) / 6) {
            let sy = scale(6 * y + 3, self.dpi).clamp(0, self.height - 1);
            for x in (b.x.max(0) / 6)..((b.right + 5) / 6) {
                let sx = scale(6 * x + 3, self.dpi).clamp(0, self.width - 1);
                let p = unsafe {
                    *self.pixels.cast::<u32>().add(sy as usize * self.width as usize + sx as usize)
                };
                light += luminance(p);
                count += 1;
            }
        }
        if light < 0.17913 * count as f64 {
            0xffffff
        } else {
            0
        }
    }
    pub fn draw_editor(&self, edit: H, b: Rect) {
        extern "system" {
            fn SaveDC(dc: H) -> i32;
            fn RestoreDC(dc: H, state: i32) -> i32;
            fn SetViewportOrgEx(dc: H, x: i32, y: i32, old: *mut Point) -> i32;
            fn GetCaretPos(p: *mut Point) -> i32;
            fn GetFocus() -> H;
        }
        let mut old = Point::default();
        let mut caret = Point::default();
        unsafe {
            let state = SaveDC(self.dc);
            if state == 0 {
                return;
            }
            SetViewportOrgEx(self.dc, scale(b.x, self.dpi), scale(b.y, self.dpi), &mut old);
            SendMessageW(edit, 0x318, self.dc as usize, 12);
            RestoreDC(self.dc, state);
            if GetFocus() == edit && GetCaretPos(&mut caret) != 0 {
                self.fill(rect(b.x + scale(caret.x, 1. / self.dpi), b.y + 1, 1, 19), 0, 0x243442);
            }
        }
    }
    pub fn fill(&self, r: Rect, radius: i32, rgb: u32) {
        self.tint(r, radius, rgb, 255)
    }
    // Rasterize the long, opaque runs directly into the shared DIB. Only the
    // two corner pixels bordering each span need fractional coverage.
    fn solid(&self, b: Rect, d: i32, rgb: u32, alpha: u32) {
        self.solid_runs(b, d, rgb, alpha, None)
    }
    fn solid_runs(&self, b: Rect, d: i32, rgb: u32, alpha: u32, skip: Option<Rect>) {
        unsafe {
            GdiFlush();
        }
        self.fill_pixels(b, d, rgb, alpha, skip);
    }
    // The caller flushes pending GDI commands once for a batch of CPU fills.
    fn fill_pixels(&self, b: Rect, d: i32, rgb: u32, alpha: u32, skip: Option<Rect>) {
        let stride = self.width as usize;
        let pixels = unsafe {
            std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), stride * self.height as usize)
        };
        let radius = d.max(0) as f32 * 0.5;
        let fg = rgb & 0xffffff;
        let opacity = (alpha.min(255) * 256 + 127) / 255;
        let blend = |bg: u32, a: u32| {
            let mix = |mask| (((bg & mask) * (256 - a) + (fg & mask) * a) >> 8) & mask;
            mix(0xff00ff) | mix(0xff00)
        };
        for y in b.y..b.bottom {
            let start = y as usize * stride + b.x as usize;
            let row = &mut pixels[start..start + b.w() as usize];
            if let Some(middle) = skip {
                if y >= middle.y && y < middle.bottom {
                    row[..(middle.x - b.x) as usize].fill(fg);
                    row[(middle.right - b.x) as usize..].fill(fg);
                    continue;
                }
            }
            let dy = radius - (y - b.y).min(b.bottom - 1 - y) as f32 - 0.5;
            let edge = if dy <= 0. { 0. } else { radius - (radius * radius - dy * dy).max(0.).sqrt() };
            let mut x = edge as usize;
            let mut end = row.len() - x;
            let frac = ((edge - x as f32) * 256.) as u32;
            if frac > 0 && end > x {
                let a = (256 - frac) * opacity / 256;
                row[x] = blend(row[x], a);
                x += 1;
                if x >= end {
                    continue;
                }
                end -= 1;
                row[end] = blend(row[end], a);
            }
            if opacity == 256 {
                row[x..end].fill(fg);
            } else {
                for p in &mut row[x..end] {
                    *p = blend(*p, opacity);
                }
            }
        }
    }
    pub fn tint(&self, r: Rect, radius: i32, rgb: u32, alpha: u32) {
        if r.w() <= 0 || r.h() <= 0 || r.bottom <= 0 || r.y >= self.h || r.right <= 0 || r.x >= self.w {
            return;
        }
        let b = r.scaled(self.dpi);
        let d = scale(radius * 2, self.dpi).min(b.w()).min(b.h());
        if !self.transparent
            && b.w() > 0
            && b.h() > 0
            && b.x >= 0
            && b.y >= 0
            && b.right <= self.width
            && b.bottom <= self.height
        {
            self.solid(b, d, rgb, alpha);
            return;
        }
        unsafe {
            GdiFlush();
            let mut brush = 0;
            if GdipCreateSolidFill((alpha << 24) | (rgb & 0xffffff), &mut brush) != 0 {
                return;
            }
            if d <= 1 {
                GdipFillRectangleI(self.graphics(), brush, b.x, b.y, b.w(), b.h());
            } else {
                let mut path = 0;
                GdipCreatePath(0, &mut path);
                for (x, y, angle) in [
                    (b.x, b.y, 180.),
                    (b.right - d, b.y, 270.),
                    (b.right - d, b.bottom - d, 0.),
                    (b.x, b.bottom - d, 90.),
                ] {
                    GdipAddPathArcI(path, x, y, d, d, angle, 90.);
                }
                GdipClosePathFigure(path);
                GdipFillPath(self.graphics(), brush, path);
                GdipDeletePath(path);
            }
            GdipDeleteBrush(brush);
        }
    }
    // The Dock already owns a top-down DIB. Reflect the bottom 55% in
    // place, preserving premultiplied alpha without an extra DC per icon.
    pub fn mirror(&self, r: Rect, base: i32, length: i32, strength: i32) {
        let r = r.scaled(self.dpi);
        let top = r.bottom + scale(1, self.dpi).max(1);
        let height = scale(base, self.dpi * length as f32 / 100.);
        let source = (r.h() * 55 / 100).max(1);
        let start = r.x.max(0);
        let end = r.right.min(self.width);
        if height < 1 || top >= self.height || r.bottom < source || end <= start {
            return;
        }
        let stride = self.width as usize;
        unsafe {
            GdiFlush();
            let buf =
                std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), stride * self.height as usize);
            for i in 0..height.min(self.height - top) {
                let alpha = (strength.clamp(0, 100) * 256 * (height - i) / (100 * height)) as u32;
                let from = (r.bottom - 1 - i * source / height) as usize * stride;
                let to = (top + i) as usize * stride;
                for x in start as usize..end as usize {
                    buf[to + x] = mix_pixel(buf[from + x], buf[to + x], alpha);
                }
            }
        }
    }
    pub fn pressed_tile(&self, b: Rect, draw: impl FnOnce()) {
        let r = b.scaled(self.dpi);
        let (x, y) = (r.x.max(0), r.y.max(0));
        let (w, h) = (r.right.min(self.width) - x, r.bottom.min(self.height) - y);
        if w <= 0 || h <= 0 {
            draw();
            return;
        }
        let mut background = Vec::with_capacity((w * h) as usize);
        let rows = || (y..y + h).map(|j| (j * self.width + x) as usize);
        unsafe {
            GdiFlush();
            for i in rows() {
                background.extend_from_slice(std::slice::from_raw_parts(
                    self.pixels.cast::<u32>().add(i),
                    w as usize,
                ));
            }
        }
        draw();
        unsafe {
            GdiFlush();
            for (i, prev) in rows().zip(background.chunks_exact(w as usize)) {
                let line = std::slice::from_raw_parts_mut(self.pixels.cast::<u32>().add(i), w as usize);
                for (p, &back) in line.iter_mut().zip(prev) {
                    *p = mix_pixel(*p, back, 184);
                }
            }
        }
    }
    pub fn tile_surface(&self, icon: Rect, surface: &TileSurface, placeholder: Option<u32>) {
        let x = scale(icon.x - 10, self.dpi);
        let y = scale(icon.y - 10, self.dpi);
        let src = if placeholder.is_some() { &surface.empty } else { &surface.normal };
        let start = (-x).max(0) as usize;
        let end = ((self.width - x).max(0) as usize).min(surface.side);
        if start >= end {
            return;
        }
        unsafe {
            GdiFlush();
        }
        let stride = self.width as usize;
        let pixels = unsafe {
            std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), stride * self.height as usize)
        };
        for (i, row) in src.chunks_exact(surface.side).enumerate() {
            let line = y + i as i32;
            if line < 0 || line >= self.height {
                continue;
            }
            let at = line as usize * stride + (x + start as i32) as usize;
            for (dst, &s) in pixels[at..at + end - start].iter_mut().zip(&row[start..end]) {
                if s != 0 {
                    *dst = over(s, if *dst >> 24 == 0 { *dst | 0xff000000 } else { *dst });
                }
            }
        }
        // Both parts write directly to the DIB. No GDI work is submitted
        // between them, so the plate and fallback glyph need only one flush.
        let Some(accent) = placeholder else { return };
        let r = icon.inset(17);
        let glyph = rect(r.x, r.y + 2, 26, 22);
        for (part, radius) in [
            (rect(glyph.x, glyph.y, 2, glyph.h()), 1),
            (rect(glyph.right - 2, glyph.y, 2, glyph.h()), 1),
            (rect(glyph.x, glyph.y, glyph.w(), 2), 1),
            (rect(glyph.x, glyph.bottom - 2, glyph.w(), 2), 1),
            (rect(r.x, r.y + 8, 26, 2), 0),
            (rect(r.x + 4, r.y + 5, 3, 1), 0),
            (rect(r.x + 9, r.y + 5, 3, 1), 0),
        ] {
            let b = part.scaled(self.dpi);
            if b.w() > 0 && b.h() > 0 && b.x >= 0 && b.y >= 0 && b.right <= self.width && b.bottom <= self.height {
                let d = scale(radius * 2, self.dpi).min(b.w()).min(b.h());
                self.fill_pixels(b, d, accent, 255, None);
            }
        }
    }
    // Main.xaml SelectionRing. Composite the white backing, Accent and
    // diagonal gradient as a single group so the 120 ms fade applies once.
    pub fn selection_ring(&self, b: Rect, accent: u32, opacity: f32) {
        let b = b.scaled(self.dpi);
        let radius = 20. * self.dpi;
        let mix = |a: u32, b: u32, t: f32| -> u32 {
            let channel = |s: u32| {
                let x = ((a >> s) & 255) as f32;
                let y = ((b >> s) & 255) as f32;
                ((x + (y - x) * t).round() as u32) << s
            };
            channel(16) | channel(8) | channel(0)
        };
        unsafe {
            GdiFlush();
        }
        let stride = self.width as usize;
        let pixels = unsafe {
            std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), stride * self.height as usize)
        };
        for y in b.y.max(0)..b.bottom.min(self.height) {
            let dy = (radius - (y - b.y).min(b.bottom - 1 - y) as f32 - 0.5).max(0.);
            for x in b.x.max(0)..b.right.min(self.width) {
                let dx = (radius - (x - b.x).min(b.right - 1 - x) as f32 - 0.5).max(0.);
                let depth = radius - (dx * dx + dy * dy).sqrt();
                if depth <= -0.5 {
                    continue;
                }
                let edge = (depth + 0.5).min(1.);
                let band = (depth - self.dpi + 0.5).min(3. * self.dpi - depth + 0.5).clamp(0., 1.);
                let mut color = 0xffffff;
                if band > 0. {
                    let t = ((x - b.x + y - b.y + 1) as f32) / (b.w() + b.h()) as f32;
                    let line = mix(accent, mix(0x426de9, 0x694acd, t), (186. + 19. * t) / 255.);
                    color = mix(color, line, band);
                }
                let alpha = if depth < self.dpi { 245. } else { 235. + 20. * band };
                let dst = &mut pixels[y as usize * stride + x as usize];
                *dst = mix(*dst, color, opacity * edge * alpha / 255.);
            }
        }
    }
    pub fn outline(&self, r: Rect, radius: i32, width: i32, rgb: u32, alpha: u32) {
        extern "system" {
            fn GdipDrawPath(g: H, pen: H, p: H) -> i32;
            fn GdipCreatePen1(color: u32, width: f32, unit: i32, pen: &mut H) -> i32;
            fn GdipDeletePen(pen: H) -> i32;
        }
        if alpha == 0 || r.w() <= 0 || r.h() <= 0 {
            return;
        }
        let b = r.scaled(self.dpi);
        let d = scale(radius * 2, self.dpi).min(b.w()).min(b.h());
        unsafe {
            GdiFlush();
            let (mut path, mut pen) = (0, 0);
            if GdipCreatePath(0, &mut path) != 0 {
                return;
            }
            for (x, y, a) in [
                (b.x, b.y, 180.),
                (b.right - d, b.y, 270.),
                (b.right - d, b.bottom - d, 0.),
                (b.x, b.bottom - d, 90.),
            ] {
                GdipAddPathArcI(path, x, y, d, d, a, 90.);
            }
            GdipClosePathFigure(path);
            if GdipCreatePen1((alpha << 24) | (rgb & 0xffffff), width as f32 * self.dpi, 2, &mut pen) == 0 {
                GdipDrawPath(self.graphics(), pen, path);
                GdipDeletePen(pen);
            }
            GdipDeletePath(path);
        }
    }
    pub fn box_at(&self, b: Rect, r: i32, bg: u32, stroke: u32) {
        // Leave the middle to the opaque inner fill. Keep the complete
        // stroke under the antialiased corners at fractional scales.
        let outer = b.scaled(self.dpi);
        let inner = b.inset(1).scaled(self.dpi);
        let d = scale(r * 2, self.dpi);
        let di = scale((r - 1) * 2, self.dpi);
        let cap = (d + 1) / 2 + 2;
        if !self.transparent
            && r >= 1
            && outer.w() > d + 4
            && outer.h() > 2 * cap
            && outer.x >= 0
            && outer.y >= 0
            && outer.right <= self.width
            && outer.bottom <= self.height
            && inner.x >= outer.x
            && inner.right <= outer.right
            && inner.w() > di
            && inner.y >= outer.y
            && inner.bottom <= outer.bottom
            && inner.y + (di + 1) / 2 <= outer.y + cap
            && inner.bottom - (di + 1) / 2 >= outer.bottom - cap
        {
            let hole = rect(inner.x, outer.y + cap, inner.w(), outer.h() - 2 * cap);
            self.solid_runs(outer, d, stroke, 255, Some(hole));
            self.fill_pixels(inner, di, bg, 255, None);
            return;
        }
        self.fill(b, r, stroke);
        self.fill(b.inset(1), r - 1, bg);
    }
    pub fn text_width(&self, s: &str, size: i32) -> i32 {
        self.label_width(s, size, 400)
    }
    pub fn semibold_width(&self, s: &str, size: i32) -> i32 {
        self.label_width(s, size, 600)
    }
    pub fn invalidate_text_font(&self) {
        self.text_font.set(0);
    }
    fn select_font(&self, size: i32, weight: i32) {
        let font = self.fonts.get(scale(size, self.dpi), weight);
        if font != self.text_font.get() && unsafe { SelectObject(self.dc, font) } != 0 {
            self.text_font.set(font);
        }
    }
    fn label_width(&self, s: &str, size: i32, weight: i32) -> i32 {
        self.select_font(size, weight);
        let mut area = rect(0, 0, 0, 0);
        // Use the stack for short labels, just as when drawing them. Keep
        // the terminating NUL here because this call measures with -1.
        let mut local = [0u16; 96];
        let long;
        let units = if s.len() < local.len() {
            for (dest, ch) in local.iter_mut().zip(s.encode_utf16()) {
                *dest = ch;
            }
            local.as_slice()
        } else {
            long = wide(s);
            long.as_slice()
        };
        unsafe {
            DrawTextW(self.dc, units.as_ptr(), -1, &mut area, 0x800 | 0x400 | 0x20);
        }
        (area.w() as f32 / self.dpi).ceil() as i32
    }
    fn label(&self, r: Rect, s: &str, size: i32, weight: i32, rgb: u32, align: u32) {
        if s.is_empty() || r.w() <= 0 || r.bottom <= 0 || r.y >= self.h || r.right <= 0 || r.x >= self.w {
            return;
        }
        self.select_font(size, weight);
        let mut area = r.scaled(self.dpi);
        // DrawTextW accepts an explicit UTF-16 length. Short labels and
        // glyphs need no heap allocation.
        let mut short = [0u16; 96];
        let long;
        let units: &[u16] = if s.len() <= short.len() {
            let mut len = 0;
            for ch in s.encode_utf16() {
                short[len] = ch;
                len += 1;
            }
            &short[..len]
        } else {
            long = s.encode_utf16().collect::<Vec<_>>();
            &long
        };
        unsafe {
            SetTextColor(self.dc, bgr(rgb));
            // Common single-line labels need neither DrawText's line breaking
            // nor trimming. Measure in the selected font and clip to the same
            // device rectangle. Keep DrawText for ellipses and complex scripts.
            extern "system" {
                fn GetTextExtentPoint32W(dc: H, s: *const u16, n: i32, size: *mut Point) -> i32;
                fn ExtTextOutW(
                    dc: H,
                    x: i32,
                    y: i32,
                    options: u32,
                    clip: *const Rect,
                    s: *const u16,
                    n: u32,
                    dx: *const i32,
                ) -> i32;
            }
            let mut extent = Point::default();
            let simple=matches!(align,0x24|0x25) && units.len()<=64 &&
                units.iter().all(|&ch|matches!(ch,0x20..=0x7e|0x3000..=0x303f|0x4e00..=0x9fff|0xe000..=0xf8ff|0xff01..=0xff60));
            if !simple
                || GetTextExtentPoint32W(self.dc, units.as_ptr(), units.len() as i32, &mut extent) == 0
                || extent.x > area.w()
                || ExtTextOutW(
                    self.dc,
                    area.x + if align == 0x25 { (area.w() - extent.x) / 2 } else { 0 },
                    area.y + (area.h() - extent.y) / 2,
                    4,
                    &area,
                    units.as_ptr(),
                    units.len() as u32,
                    std::ptr::null(),
                ) == 0
            {
                DrawTextW(self.dc, units.as_ptr(), units.len() as i32, &mut area, 0x800 | 0x8000 | align);
            }
        }
    }
    pub fn text(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 400, rgb, 0x24)
    }
    pub fn paragraph(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 400, rgb, 0x10)
    }
    pub fn center(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 400, rgb, 0x25)
    }
    pub fn bold(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 700, rgb, 0x24)
    }
    // Main.xaml CategoryIcon and Settings.xaml FolderMark differ by one DIP.
    pub fn folder_mark(&self, b: Rect, ink: u32, selected: bool, settings: bool) {
        let h = if settings { 10 } else { 9 };
        let x = b.x + (b.w() - 15) / 2;
        let y = b.y + (b.h() - h - 1) / 2;
        if selected {
            self.tint(rect(x + 1, y + 3, 13, h - 3), 0, 0x5380ed, 53);
        }
        for (dx, dy, w, height) in [
            (0, 0, 6, 1),
            (0, 0, 1, h),
            (5, 0, 1, 1),
            (6, 1, 1, 1),
            (7, 2, 8, 1),
            (14, 2, 1, h - 2),
            (0, h, 15, 1),
        ] {
            self.fill(rect(x + dx, y + dy, w, height), 0, ink);
        }
    }
    pub fn semibold(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 600, rgb, 0x24)
    }
    pub fn center_bold(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 600, rgb, 0x25)
    }
    pub fn app_label(&self, mut b: Rect, s: &str, size: i32, rgb: u32) {
        if b.h() >= 2 * (size + 4) && s.chars().count() as i32 * size > b.w() {
            b.bottom = b.y + 2 * (size + 4);
            self.label(b, s, size, 400, rgb, 0x11);
        } else {
            b.bottom = b.y + (size + 4).min(b.h());
            self.center(b, s, size, rgb);
        }
    }
    pub fn glyph(&self, b: Rect, id: u32, size: i32, rgb: u32) {
        self.label(b, char::from_u32(id).unwrap_or(' ').encode_utf8(&mut [0; 4]), size, 0, rgb, 0x25)
    }
    pub fn icon(&self, r: Rect, icon: H) {
        let b = r.scaled(self.dpi);
        if icon != 0 {
            unsafe {
                DrawIconEx(self.dc, b.x, b.y, icon, b.w(), b.h(), 0, 0, 3);
            }
        }
    }
    pub fn picture(&self, r: Rect, p: &Picture, fit: i32) {
        let b = p.placement(r.scaled(self.dpi), fit);
        unsafe {
            GdiFlush();
            GdipDrawImageRectI(self.graphics(), p.image, b.x, b.y, b.w(), b.h());
        }
    }
}
impl Drop for Canvas<'_> {
    fn drop(&mut self) {
        unsafe {
            if let Some((g, image)) = self.graphics.take() {
                if g != 0 {
                    GdipDeleteGraphics(g);
                }
                if image != 0 {
                    GdipDisposeImage(image);
                }
            }
            if self.layered.get() {
                GdiFlush();
                // DrawTextW clears alpha on GDI glyphs. A nonzero color
                // with zero alpha is never a valid premultiplied pixel.
                let pixels = std::slice::from_raw_parts_mut(
                    self.pixels.cast::<u32>(),
                    self.width as usize * self.height as usize,
                );
                for p in pixels {
                    if (*p != 0 || !self.transparent) && *p >> 24 == 0 {
                        *p |= 0xff000000;
                    }
                }
            }
            if self.layered.get() {
                let size = Point { x: self.width, y: self.height };
                let ok = UpdateLayeredWindow(
                    self.window,
                    0,
                    0,
                    &size,
                    self.dc,
                    &Point::default(),
                    0,
                    &(0x01000000 | ((self.opacity.get() as u32) << 16)),
                    2,
                );
                #[cfg(native_test)]
                assert_ne!(ok, 0);
                let _ = ok;
            } else {
                let first = self.screen == 0;
                if first {
                    self.screen = GetDC(self.window);
                }
                let copied = self.screen != 0
                    && BitBlt(self.screen, 0, 0, self.width, self.height, self.dc, 0, 0, 0xcc0020) != 0;
                if first && !copied {
                    redraw(self.window);
                }
                #[cfg(native_test)]
                assert!(!first || copied, "first frame must reach the visible panel");
            }
            SelectObject(self.dc, self.old);
            #[cfg(native_test)]
            crate::app::check::snapshot(self.bmp);
            DeleteObject(self.bmp);
            DeleteDC(self.dc);
            if self.screen != 0 {
                ReleaseDC(self.window, self.screen);
            }
        }
    }
}
