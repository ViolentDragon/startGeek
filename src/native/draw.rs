//! Buffered drawing shared by all native windows. The large paint buffer
//! and decoded wallpaper are transient, including when only the tray remains.
use crate::win::*;
use std::{cell::RefCell, collections::HashMap};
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
    fn GdipCreateFromHDC(dc: H, g: &mut H) -> i32;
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
    fn SetDIBitsToDevice(
        dc: H,
        x: i32,
        y: i32,
        w: u32,
        h: u32,
        sx: i32,
        sy: i32,
        start: u32,
        lines: u32,
        data: *const u32,
        info: *const u32,
        usage: u32,
    ) -> i32;
    fn SHCreateMemStream(data: *const u8, size: u32) -> H;
    fn CreateCompatibleDC(dc: H) -> H;
    fn CreateCompatibleBitmap(dc: H, w: i32, h: i32) -> H;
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
    image: H,
    w: u32,
    h: u32,
}
impl Picture {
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

/// Decode and resample once outside the message pump. No GDI+ handle crosses
/// threads. Retain only viewport pixels while the panel is visible.
#[derive(Default)]
pub struct Backdrop {
    frame: Option<Vec<u32>>,
    job: Option<std::thread::JoinHandle<Option<Vec<u32>>>>,
    size: (i32, i32),
    stale: bool,
}
impl Backdrop {
    #[cfg(native_test)]
    pub fn ready(&self) -> bool {
        self.frame.is_some()
    }
    pub fn clear(&mut self) {
        self.frame = None;
        self.stale = true;
    }
    pub fn finished(&mut self) -> bool {
        if !self.job.as_ref().is_some_and(|job| job.is_finished()) {
            return false;
        }
        let result = self.job.take().unwrap().join().ok().flatten();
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
            let info = [40, w as u32, (-h) as u32, 0x200001, 0, 0, 0, 0, 0, 0];
            unsafe {
                SetDIBitsToDevice(
                    c.dc,
                    0,
                    0,
                    w as u32,
                    h as u32,
                    0,
                    0,
                    0,
                    h as u32,
                    frame.as_ptr(),
                    info.as_ptr(),
                    0,
                );
            }
            return;
        }
        c.fill(rect(0, 0, c.w + 1, c.h + 1), 0, bg);
        if opacity == 0 || self.job.is_some() || !self.stale {
            return;
        }
        self.stale = false;
        let window = c.window;
        self.job = Some(std::thread::spawn(move || {
            let pixels = Self::render(custom.as_deref().unwrap_or(WALLS[id].2), w, h, fit, bg, opacity);
            unsafe {
                PostMessageW(window, crate::work::READY, 0, 0);
            }
            pixels
        }));
    }
    fn render(bytes: &[u8], w: i32, h: i32, fit: i32, bg: u32, opacity: i32) -> Option<Vec<u32>> {
        if w as i64 * h as i64 > 16_000_000 {
            return None;
        }
        let picture = Picture::load(bytes)?;
        let mut pixels = vec![bg; w as usize * h as usize];
        unsafe {
            let mut image = 0;
            if GdipCreateBitmapFromScan0(w, h, w * 4, 0x22009, pixels.as_mut_ptr().cast(), &mut image) != 0 {
                return None;
            }
            let mut g = 0;
            if GdipGetImageGraphicsContext(image, &mut g) != 0 {
                GdipDisposeImage(image);
                return None;
            }
            GdipSetInterpolationMode(g, 3);
            let b = picture.placement(rect(0, 0, w, h), fit);
            GdipDrawImageRectI(g, picture.image, b.x, b.y, b.w(), b.h());
            let mut brush = 0;
            if GdipCreateSolidFill((((100 - opacity) * 255 / 100) as u32) << 24 | bg, &mut brush) == 0 {
                GdipFillRectangleI(g, brush, 0, 0, w, h);
                GdipDeleteBrush(brush);
            }
            GdipDeleteGraphics(g);
            GdipDisposeImage(image);
        }
        Some(pixels)
    }
}
impl Drop for Backdrop {
    fn drop(&mut self) {
        if let Some(job) = self.job.take() {
            let _ = job.join();
        }
    }
}
/// Build small swatches serially and only when the Appearance tab is visited.
/// Like the main wallpaper, a thumbnail never keeps its source bitmap alive.
#[derive(Default)]
pub struct Gallery {
    next: Option<std::thread::JoinHandle<Option<Vec<u32>>>>,
    photos: Vec<Option<Vec<u32>>>,
}
impl Gallery {
    #[cfg(native_test)]
    pub fn loaded(&self) -> usize {
        self.photos.iter().filter(|p| p.is_some()).count()
    }
    pub fn collect(&mut self) -> bool {
        if !self.next.as_ref().is_some_and(|j| j.is_finished()) {
            return false;
        }
        self.photos.push(self.next.take().unwrap().join().ok().flatten());
        true
    }
    pub fn prepare(&mut self, window: H) {
        self.collect();
        if self.next.is_some() || self.photos.len() == WALLS.len() {
            return;
        }
        let i = self.photos.len();
        self.next = Some(std::thread::spawn(move || {
            let result = Backdrop::render(WALLS[i].2, 116, 68, 0, 0, 100);
            unsafe {
                PostMessageW(window, crate::work::READY, 0, 0);
            }
            result
        }));
    }
    pub fn draw(&self, c: &Canvas, i: usize, b: Rect) {
        if let Some(Some(pic)) = self.photos.get(i) {
            let r = b.scaled(c.dpi);
            let info = [40, 116, (-68i32) as u32, 0x200001, 0, 0, 0, 0, 0, 0];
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
impl Drop for Gallery {
    fn drop(&mut self) {
        if let Some(job) = self.next.take() {
            let _ = job.join();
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
        data: *const u32,
        info: *const u32,
        usage: u32,
        op: u32,
    ) -> i32;
}
impl Picture {
    fn placement(&self, b: Rect, fit: i32) -> Rect {
        if fit == 2 {
            return b;
        }
        let sx = b.w() as f32 / self.w as f32;
        let sy = b.h() as f32 / self.h as f32;
        let ratio = if fit == 1 { sx.min(sy) } else { sx.max(sy) };
        let w = scale(self.w as i32, ratio);
        let h = scale(self.h as i32, ratio);
        rect(b.x + (b.w() - w) / 2, b.y + (b.h() - h) / 2, w, h)
    }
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
    g: H,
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
    pub fn new(window: H, dpi: f32, fonts: &'a Fonts) -> Option<Self> {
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
            let bmp = CreateCompatibleBitmap(screen, b.w(), b.h());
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
            GdipCreateFromHDC(dc, &mut g);
            GdipSetSmoothingMode(g, 4);
            GdipSetInterpolationMode(g, 6);
            SetBkMode(dc, 1);
            Some(Self {
                window,
                dc,
                g,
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
    pub fn fill(&self, r: Rect, radius: i32, rgb: u32) {
        self.tint(r, radius, rgb, 255)
    }
    pub fn tint(&self, r: Rect, radius: i32, rgb: u32, alpha: u32) {
        if r.w() <= 0 || r.h() <= 0 {
            return;
        }
        let b = r.scaled(self.dpi);
        let d = scale(radius * 2, self.dpi).min(b.w()).min(b.h());
        unsafe {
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
            GdipDrawImageRectI(self.g, p.image, b.x, b.y, b.w(), b.h());
        }
    }
}
impl Drop for Canvas<'_> {
    fn drop(&mut self) {
        unsafe {
            GdipDeleteGraphics(self.g);
            BitBlt(self.screen, 0, 0, self.width, self.height, self.dc, 0, 0, 0xcc0020);
            SelectObject(self.dc, self.old);
            #[cfg(native_test)]
            crate::app::check::snapshot(self.bmp);
            DeleteObject(self.bmp);
            DeleteDC(self.dc);
            ReleaseDC(self.window, self.screen);
        }
    }
}
