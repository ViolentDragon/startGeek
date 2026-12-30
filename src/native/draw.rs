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
        backdrop::check();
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
pub const WALLS: [(&str, &str, &[u8]); 9] = [
    ("星潮", "StarTide.jpg", include_bytes!("../StarTide.jpg")),
    ("纸灯", "WallpaperLantern.jpg", include_bytes!("../WallpaperLantern.jpg")),
    ("听雨", "WallpaperRain.png", include_bytes!("../WallpaperRain.png")),
    ("月门", "WallpaperMoon.png", include_bytes!("../WallpaperMoon.png")),
    ("疏梅", "WallpaperPlum.png", include_bytes!("../WallpaperPlum.png")),
    ("雪境", "WallpaperAlpine.jpg", include_bytes!("../WallpaperAlpine.jpg")),
    ("暮湾", "WallpaperDusk.jpg", include_bytes!("../WallpaperDusk.jpg")),
    ("松影", "WallpaperPine.jpg", include_bytes!("../WallpaperPine.jpg")),
    ("远轨", "WallpaperOrbit.jpg", include_bytes!("../WallpaperOrbit.jpg")),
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
    pub fn paint(
        &mut self,
        c: &Canvas,
        id: usize,
        custom: Option<std::sync::Arc<[u8]>>,
        fit: i32,
        bg: u32,
        opacity: i32,
    ) {
        let (w, h) = (c.width, c.height);
        if self.size != (w, h) {
            self.clear();
            self.size = (w, h);
        }
        self.finished();
        if let Some(frame) = &self.frame {
            c.background(Some(frame), bg);
            return;
        }
        c.background(None, bg);
        if opacity == 0 || self.job.is_some() || !self.stale {
            return;
        }
        self.stale = false;
        let window = c.window;
        self.job = Some(RenderJob::start(window, move |stop| {
            backdrop::render(custom.as_deref().unwrap_or(WALLS[id].2), w, h, fit, bg, opacity, stop)
        }));
    }
}
/// Build small swatches serially and only when the Appearance tab is visited.
/// Like the main wallpaper, a thumbnail never keeps its source bitmap alive.
#[derive(Default)]
pub struct Gallery {
    next: Option<RenderJob>,
    photos: Vec<Option<Vec<u8>>>,
    discarded: bool,
}
impl Gallery {
    pub fn clear(&mut self) {
        self.photos.clear();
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
        let Some(photo) = RenderJob::take(&mut self.next) else {
            return false;
        };
        if !self.discarded {
            self.photos.push(photo);
        }
        true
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
pub struct Fonts(RefCell<HashMap<(i32, i32), H>>);
impl Fonts {
    pub fn get(&self, size: i32, weight: i32) -> H {
        *self.0.borrow_mut().entry((size, weight)).or_insert_with(|| unsafe {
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
impl Drop for Fonts {
    fn drop(&mut self) {
        for h in self.0.get_mut().values() {
            unsafe {
                DeleteObject(*h);
            }
        }
    }
}
pub struct Canvas<'a> {
    window: H,
    pub dc: H,
    pub(crate) g: H,
    alpha_image: H,
    pixels: *mut u8,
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
    pub fn create(window: H, dpi: f32, fonts: &'a Fonts, transparent: bool) -> Option<Self> {
        let b = client(window);
        if b.w() <= 0 || b.h() <= 0 {
            return None;
        }
        unsafe {
            let screen = GetDC(window);
            if screen == 0 {
                return None;
            }
            let dc = CreateCompatibleDC(screen);
            let mut pixels = std::ptr::null_mut();
            // GDI text and antialiased GDI+ shapes share a top-down bitmap.
            // Avoid a device bitmap readback for every translucent icon tile.
            let header = [40, b.w(), -b.h(), 1 | (32 << 16), 0, 0, 0, 0, 0, 0];
            let bmp = CreateDIBSection(screen, header.as_ptr(), 0, &mut pixels, 0, 0);
            if dc == 0 || bmp == 0 {
                if dc != 0 {
                    DeleteDC(dc);
                }
                if bmp != 0 {
                    DeleteObject(bmp);
                }
                ReleaseDC(window, screen);
                return None;
            }
            let old = SelectObject(dc, bmp);
            let mut g = 0;
            let mut alpha_image = 0;
            if !pixels.is_null() {
                if transparent {
                    std::ptr::write_bytes(pixels, 0, b.w() as usize * b.h() as usize * 4);
                }
                let format = if transparent { 0xe200b } else { 0x22009 };
                if GdipCreateBitmapFromScan0(b.w(), b.h(), b.w() * 4, format, pixels, &mut alpha_image) == 0 {
                    GdipGetImageGraphicsContext(alpha_image, &mut g);
                }
            }
            if g == 0 {
                if alpha_image != 0 {
                    GdipDisposeImage(alpha_image);
                }
                SelectObject(dc, old);
                DeleteObject(bmp);
                DeleteDC(dc);
                ReleaseDC(window, screen);
                return None;
            }
            GdipSetSmoothingMode(g, 4);
            GdipSetInterpolationMode(g, 6);
            SetBkMode(dc, 1);
            Some(Self {
                window,
                dc,
                g,
                alpha_image,
                pixels,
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
    pub fn fill(&self, r: Rect, radius: i32, rgb: u32) {
        self.tint(r, radius, rgb, 255)
    }
    // Rasterize the long, opaque runs directly into the shared DIB. Only the
    // two corner pixels bordering each span need fractional coverage.
    fn solid(&self, b: Rect, d: i32, rgb: u32) {
        unsafe {
            GdiFlush();
        }
        let stride = self.width as usize;
        let pixels = unsafe {
            std::slice::from_raw_parts_mut(self.pixels.cast::<u32>(), stride * self.height as usize)
        };
        let radius = d.max(0) as f32 * 0.5;
        let fg = rgb & 0xffffff;
        for y in b.y..b.bottom {
            let start = y as usize * stride + b.x as usize;
            let row = &mut pixels[start..start + b.w() as usize];
            let dy = radius - (y - b.y).min(b.bottom - 1 - y) as f32 - 0.5;
            if dy <= 0. {
                row.fill(fg);
                continue;
            }
            let edge = radius - (radius * radius - dy * dy).max(0.).sqrt();
            let x = edge as usize;
            let end = row.len() - x;
            let frac = ((edge - x as f32) * 256.) as u32;
            if frac == 0 {
                row[x..end].fill(fg);
                continue;
            }
            let blend = |bg: u32| {
                let mix = |mask| (((bg & mask) * frac + (fg & mask) * (256 - frac)) >> 8) & mask;
                mix(0xff00ff) | mix(0xff00)
            };
            row[x] = blend(row[x]);
            if end > x + 1 {
                row[end - 1] = blend(row[end - 1]);
                row[x + 1..end - 1].fill(fg);
            }
        }
    }
    pub fn tint(&self, r: Rect, radius: i32, rgb: u32, alpha: u32) {
        if r.w() <= 0 || r.h() <= 0 {
            return;
        }
        let b = r.scaled(self.dpi);
        let d = scale(radius * 2, self.dpi).min(b.w()).min(b.h());
        if !self.transparent
            && alpha == 255
            && b.w() > 0
            && b.h() > 0
            && b.x >= 0
            && b.y >= 0
            && b.right <= self.width
            && b.bottom <= self.height
        {
            self.solid(b, d, rgb);
            return;
        }
        unsafe {
            GdiFlush();
            let mut brush = 0;
            if GdipCreateSolidFill((alpha << 24) | (rgb & 0xffffff), &mut brush) != 0 {
                return;
            }
            if d <= 1 {
                GdipFillRectangleI(self.g, brush, b.x, b.y, b.w(), b.h());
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
                GdipFillPath(self.g, brush, path);
                GdipDeletePath(path);
            }
            GdipDeleteBrush(brush);
        }
    }
    pub fn box_at(&self, b: Rect, r: i32, bg: u32, stroke: u32) {
        self.fill(b, r, stroke);
        self.fill(b.inset(1), r - 1, bg);
    }
    fn label(&self, r: Rect, s: &str, size: i32, weight: i32, rgb: u32, align: u32) {
        if s.is_empty() || r.w() <= 0 {
            return;
        }
        let font = self.fonts.get(scale(size, self.dpi), weight);
        let mut area = r.scaled(self.dpi);
        let units = wide(s);
        unsafe {
            let prev = SelectObject(self.dc, font);
            SetTextColor(self.dc, bgr(rgb));
            DrawTextW(self.dc, units.as_ptr(), (units.len() - 1) as i32, &mut area, 0x800 | 0x8000 | align);
            SelectObject(self.dc, prev);
        }
    }
    pub fn text(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 400, rgb, 0x24)
    }
    pub fn center(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 400, rgb, 0x25)
    }
    pub fn bold(&self, b: Rect, s: &str, size: i32, rgb: u32) {
        self.label(b, s, size, 700, rgb, 0x24)
    }
    pub fn glyph(&self, b: Rect, id: u32, size: i32, rgb: u32) {
        self.label(b, &char::from_u32(id).unwrap_or(' ').to_string(), size, 0, rgb, 0x25)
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
            GdipDrawImageRectI(self.g, p.image, b.x, b.y, b.w(), b.h());
        }
    }
}
impl Drop for Canvas<'_> {
    fn drop(&mut self) {
        unsafe {
            GdipDeleteGraphics(self.g);
            GdipDisposeImage(self.alpha_image);
            if self.transparent {
                GdiFlush();
                // DrawTextW clears alpha on GDI glyphs. A nonzero color
                // with zero alpha is never a valid premultiplied pixel.
                let pixels = std::slice::from_raw_parts_mut(
                    self.pixels.cast::<u32>(),
                    self.width as usize * self.height as usize,
                );
                for p in pixels {
                    if *p != 0 && *p >> 24 == 0 {
                        *p |= 0xff000000;
                    }
                }
                let size = Point { x: self.width, y: self.height };
                let ok = UpdateLayeredWindow(
                    self.window,
                    0,
                    0,
                    &size,
                    self.dc,
                    &Point::default(),
                    0,
                    &0x01ff0000,
                    2,
                );
                #[cfg(native_test)]
                assert_ne!(ok, 0);
                let _ = ok;
            } else {
                BitBlt(self.screen, 0, 0, self.width, self.height, self.dc, 0, 0, 0xcc0020);
            }
            SelectObject(self.dc, self.old);
            #[cfg(native_test)]
            crate::app::check::snapshot(self.bmp);
            DeleteObject(self.bmp);
            DeleteDC(self.dc);
            ReleaseDC(self.window, self.screen);
        }
    }
}
