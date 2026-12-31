//! One coalescing animation timer for all surfaces. At rest the only timer
//! that can remain is the mascot's own frame deadline while it is visible.
use super::*;
use crate::motion::{qige_hover, qige_step, Spring, Target};
#[path = "window_animation.rs"]
mod global;
#[path = "island_shape.rs"]
mod island_shape;

const STYLES: [&str; 10] = [
    "平滑波浪",
    "扇形展开",
    "磨砂透镜",
    "磁吸跟随",
    "墨滴相连",
    "聚光追踪",
    "弹线落点",
    "抽屉书签",
    "星环环绕",
    "层叠卡片",
];
pub(super) const NOTIFY: u32 = 0x8153;
const FRAME: usize = 2;
const WS_EX_LAYERED: i32 = 0x80000;
#[repr(C)]
struct Tracking {
    size: u32,
    flags: u32,
    hwnd: H,
    time: u32,
}
extern "system" {
    fn TrackMouseEvent(data: &mut Tracking) -> i32;
    fn GetWindowLongW(h: H, index: i32) -> i32;
    fn SetWindowLongW(h: H, index: i32, value: i32) -> i32;
    fn SetLayeredWindowAttributes(h: H, key: u32, alpha: u8, flags: u32) -> i32;
    fn SetGraphicsMode(dc: H, mode: i32) -> i32;
    fn SetWorldTransform(dc: H, matrix: *const f32) -> i32;
    fn GdipRotateWorldTransform(g: H, degrees: f32, order: i32) -> i32;
    fn GdipTranslateWorldTransform(g: H, x: f32, y: f32, order: i32) -> i32;
    fn GdipResetWorldTransform(g: H) -> i32;
}
pub(super) fn rotate(c: &Canvas, r: Rect, degrees: f32, paint: impl FnOnce()) {
    if degrees.abs() < 0.05 {
        paint();
        return;
    }
    let r = r.scaled(c.dpi);
    let (cx, cy) = ((r.x + r.right) as f32 / 2., (r.y + r.bottom) as f32 / 2.);
    let (sin, cos) = degrees.to_radians().sin_cos();
    let xf = [cos, sin, -sin, cos, cx - cx * cos + cy * sin, cy - cx * sin - cy * cos];
    unsafe {
        let mode = SetGraphicsMode(c.dc, 2);
        SetWorldTransform(c.dc, xf.as_ptr());
        GdipTranslateWorldTransform(c.graphics(), cx, cy, 0);
        GdipRotateWorldTransform(c.graphics(), degrees, 0);
        GdipTranslateWorldTransform(c.graphics(), -cx, -cy, 0);
        paint();
        GdipResetWorldTransform(c.graphics());
        SetWorldTransform(c.dc, [1., 0., 0., 1., 0., 0.].as_ptr());
        SetGraphicsMode(c.dc, mode);
    }
}
pub(super) fn reflection(c: &Canvas, r: Rect, settings: &Value) {
    if !settings.flag("ShowReflection") {
        return;
    }
    let strength = PARAMETERS[1].read(settings);
    let length = PARAMETERS[2].read(settings);
    c.mirror(r, r.h(), length, strength);
}
pub(super) fn dock_reflection(c: &Canvas, r: Rect, base: i32, settings: &Value) {
    if settings.flag("ShowReflection") {
        c.mirror(r, base, PARAMETERS[2].read(settings), PARAMETERS[1].read(settings));
    }
}

#[derive(Default)]
struct SpringPose {
    offset: f64,
    extra: f64,
    zoom: Spring,
    x: Spring,
    y: Spring,
    angle: Spring,
    target: Target,
}
impl SpringPose {
    fn new() -> Self {
        let mut item = Self::default();
        item.zoom.value = 1.;
        item.target.zoom = 1.;
        item
    }
    fn update(&mut self, dt: f64) -> bool {
        qige_step(&mut self.zoom, &mut self.x, &mut self.y, &mut self.angle, &self.target, dt) != 0
    }
}
fn ease(t: f32) -> f32 {
    1. - (1. - t.clamp(0., 1.)).powi(3)
}
// DWM supplies live projections without copying other applications' pixels
// into the process. A transition creates one input-transparent overlay and
// releases all of its projections when the effect ends.
#[repr(C, packed)]
struct Projection {
    flags: u32,
    dest: Rect,
    src: Rect,
    opacity: u8,
    visible: i32,
    client_only: i32,
}
const _: () = assert!(std::mem::size_of::<Projection>() == 45);
extern "system" {
    fn DwmRegisterThumbnail(dst: H, src: H, id: &mut H) -> i32;
    fn DwmQueryThumbnailSourceSize(id: H, size: &mut Point) -> i32;
    fn DwmUpdateThumbnailProperties(id: H, data: &Projection) -> i32;
    fn DwmUnregisterThumbnail(id: H) -> i32;
    fn ExtCreateRegion(transform: H, size: u32, data: &ClipRegion) -> H;
}
const BANDS: i32 = 14;
const MAX_WINDOWS: usize = 3;
// Includes the gap between the source and its destination. Two 4K surfaces
// or three smaller windows fit without allowing an unbounded desktop burst.
const MAX_PIXELS: u64 = 16 * 1024 * 1024;
const MAX_RADIUS: i32 = 16;
#[repr(C)]
struct ClipRegion {
    header: RegionHeader,
    rows: [Rect; (BANDS + MAX_RADIUS * 2) as usize],
}
// RGNDATA accepts sorted strips with non-overlapping interiors. Submit the
// entire shape at once instead of creating and merging one HRGN per strip.
#[repr(C)]
struct RegionHeader {
    size: u32,
    kind: u32,
    count: u32,
    bytes: u32,
    bounds: Rect,
}
#[repr(C)]
struct BandRegion {
    header: RegionHeader,
    rows: [Rect; BANDS as usize],
}
impl BandRegion {
    /// Round only the outside silhouette. The projection source rectangles
    /// remain unchanged, including the square first frame of a maximized app.
    fn clip(&self, phase: f32, zoomed: bool) -> ClipRegion {
        let bounds = self.header.bounds;
        let mut result = ClipRegion {
            header: RegionHeader { size: self.header.size, kind: 1, count: 0, bytes: 0, bounds },
            rows: [Rect::default(); (BANDS + MAX_RADIUS * 2) as usize],
        };
        let growth = if zoomed { ease(phase / 0.12) } else { 1. };
        let radius = scale(MAX_RADIUS.min(bounds.h() / 2), growth);
        for row in &self.rows {
            let mut y = row.y;
            while y < row.bottom {
                let distance = (y - bounds.y).min(bounds.bottom - 1 - y);
                let arc = distance < radius;
                let y2 = if arc { y + 1 } else { row.bottom.min(bounds.bottom - radius) };
                let inset = if arc {
                    let r = radius as f32;
                    let dy = r - distance as f32 - 0.5;
                    ((r - (r * r - dy * dy).sqrt()).round() as i32).min((row.w() - 1) / 2)
                } else {
                    0
                };
                result.rows[result.header.count as usize] =
                    Rect { x: row.x + inset, y, right: row.right - inset, bottom: y2 };
                result.header.count += 1;
                y = y2;
            }
        }
        result.header.bytes = result.header.count * std::mem::size_of::<Rect>() as u32;
        result
    }
    fn new(window: Rect, icon: Rect, phase: f32) -> Self {
        let rows = std::array::from_fn(|j| band(window, icon, phase, j as i32));
        let mut bounds = rows[0];
        for row in &rows[1..] {
            bounds.x = bounds.x.min(row.x);
            bounds.right = bounds.right.max(row.right);
            bounds.bottom = row.bottom;
        }
        let header = RegionHeader {
            size: std::mem::size_of::<RegionHeader>() as u32,
            kind: 1,
            count: BANDS as u32,
            bytes: std::mem::size_of_val(&rows) as u32,
            bounds,
        };
        Self { header, rows }
    }
}
fn band(window: Rect, icon: Rect, phase: f32, j: i32) -> Rect {
    let progress = phase.clamp(0., 1.);
    let smooth = |x: f32| {
        let x = x.clamp(0., 1.);
        x * x * (3. - 2. * x)
    };
    let row = (j as f32 + 0.5) / BANDS as f32;
    let near = if icon.y + icon.bottom >= window.y + window.bottom { row } else { 1. - row };
    // The nearest edge bends first. Adjacent strips share their Y boundaries
    // even on fractional DPI and for targets on negative-coordinate displays.
    let x_mix = smooth((progress - (1. - near) * 0.29) / 0.71);
    let y_mix = smooth(progress);
    let edge = |a, b| a + scale(b - a, x_mix);
    let line = |k| {
        let a = window.y + k * window.h() / BANDS;
        let b = icon.y + k * icon.h() / BANDS;
        a + scale(b - a, y_mix)
    };
    Rect { x: edge(window.x, icon.x), right: edge(window.right, icon.right), y: line(j), bottom: line(j + 1) }
}
struct Parameter {
    key: &'static str,
    title: &'static str,
    unit: &'static str,
    default: i32,
    min: i32,
    max: i32,
}
const PARAMETERS: [Parameter; 3] = [
    Parameter {
        key: "AnimationDuration",
        title: "窗口动画时长",
        unit: "毫秒",
        default: 400,
        min: 50,
        max: 2000,
    },
    Parameter { key: "ReflectionOpacity", title: "倒影强度", unit: "%", default: 50, min: 10, max: 80 },
    Parameter { key: "ReflectionLength", title: "倒影长度", unit: "%", default: 24, min: 10, max: 30 },
];
impl Parameter {
    fn read(&self, dock: &Value) -> i32 {
        match dock.num(self.key, self.default) {
            0 => self.default,
            n => n.clamp(self.min, self.max),
        }
    }
    fn parse(&self, text: &str) -> Option<i32> {
        let n = text.trim().trim_end_matches(self.unit).trim().parse::<i32>().ok()?;
        (self.min..=self.max).contains(&n).then_some(n)
    }
}
fn duration(dock: &Value) -> i32 {
    PARAMETERS[0].read(dock)
}
struct Transition {
    overlay: H,
    source: H,
    images: [H; BANDS as usize],
    extent: Point,
    window: Rect,
    icon: Rect,
    restore: bool,
    zoomed: bool,
    start: Instant,
    seconds: f32,
}
fn footprint(window: Rect, icon: Rect) -> Option<u64> {
    let w = window.right.max(icon.right).checked_sub(window.x.min(icon.x))?;
    let h = window.bottom.max(icon.bottom).checked_sub(window.y.min(icon.y))?;
    if !(90..=16384).contains(&w) || !(90..=16384).contains(&h) {
        return None;
    }
    let pixels = w as u64 * h as u64;
    (pixels <= MAX_PIXELS).then_some(pixels)
}
#[derive(Default)]
struct Projections(Vec<Transition>);
impl Projections {
    fn prepare(&mut self, source: H, pixels: u64) {
        // Drop old DWM handles before allocating replacements, including
        // a rapid minimize/restore on the same window.
        self.0.retain(|t| t.source != source);
        let mut total = pixels + self.0.iter().map(|t| t.pixels()).sum::<u64>();
        while !self.0.is_empty() && (self.0.len() >= MAX_WINDOWS || total > MAX_PIXELS) {
            total -= self.0.remove(0).pixels();
        }
    }
    fn start(&mut self, event: global::Event, window: Rect, icon: Rect, ms: i32, zoomed: bool) -> bool {
        let Some(cost) = footprint(window, icon) else { return false };
        self.prepare(event.window, cost);
        let Some(t) = Transition::begin(event.window, window, icon, event.restore, ms, zoomed) else {
            return false;
        };
        if self.0.capacity() == 0 {
            self.0.reserve_exact(MAX_WINDOWS);
        }
        self.0.push(t);
        true
    }
    fn active(&self) -> bool {
        !self.0.is_empty()
    }
    fn clear(&mut self) {
        self.0 = Vec::new();
    }
    fn tick(&mut self, now: Instant) {
        if !self.active() {
            return;
        }
        self.0.retain(|t| t.render(now));
        if !self.active() {
            self.clear();
        }
    }
    #[cfg(native_test)]
    fn check() {
        // Synthetic entries own no handles. Test peak budget and admission
        // order independently of compositor availability on a test desktop.
        let mut set = Self::default();
        let mut insert = |source: H, side: i32| {
            let window = rect(0, 0, side, side);
            let icon = rect(0, 0, 40, 40);
            let cost = footprint(window, icon).unwrap();
            set.prepare(source, cost);
            set.0.push(Transition {
                source,
                overlay: 0,
                images: [0; BANDS as usize],
                extent: Point::default(),
                window,
                icon,
                restore: false,
                zoomed: false,
                start: Instant::now(),
                seconds: 0.4,
            });
            assert!(set.0.len() <= MAX_WINDOWS);
            assert!(set.0.iter().map(|t| t.pixels()).sum::<u64>() <= MAX_PIXELS);
            set.0.iter().map(|t| t.source).collect::<Vec<_>>()
        };
        insert(1, 1024);
        insert(2, 1024);
        assert_eq!(insert(3, 1024), [1, 2, 3]);
        assert_eq!(insert(2, 1024), [1, 3, 2]);
        assert_eq!(insert(4, 1024), [3, 2, 4]);
        assert_eq!(insert(5, 4096), [5]);
        assert!(footprint(rect(-4096, 0, 4096, 4096), rect(1, 5, 40, 40)).is_none());
        set.clear();
        assert!(!set.active() && set.0.capacity() == 0);
    }
}
impl Drop for Transition {
    fn drop(&mut self) {
        unsafe {
            for &id in &self.images {
                if id != 0 {
                    DwmUnregisterThumbnail(id);
                }
            }
            if self.overlay != 0 {
                DestroyWindow(self.overlay);
            }
        }
    }
}
impl Transition {
    fn pixels(&self) -> u64 {
        // `window` and `icon` are translated to the overlay origin in begin.
        self.window.right.max(self.icon.right) as u64 * self.window.bottom.max(self.icon.bottom) as u64
    }
    fn begin(source: H, window: Rect, icon: Rect, restore: bool, ms: i32, zoomed: bool) -> Option<Self> {
        footprint(window, icon)?;
        if window.w() < 90 || window.h() < 90 || window.w() > 16384 || window.h() > 16384 || icon.h() < BANDS
        {
            return None;
        }
        let x = window.x.min(icon.x);
        let y = window.y.min(icon.y);
        let w = window.right.max(icon.right) - x;
        let h = window.bottom.max(icon.bottom) - y;
        if w > 16384 || h > 16384 {
            return None;
        }
        let local = |b: Rect| rect(b.x - x, b.y - y, b.w(), b.h());
        let overlay = unsafe {
            CreateWindowExW(
                0x080800a8,
                wide("Static").as_ptr(),
                std::ptr::null(),
                0x80000004,
                x,
                y,
                w,
                h,
                0,
                0,
                GetModuleHandleW(std::ptr::null()),
                0,
            )
        };
        if overlay == 0 {
            return None;
        }
        let mut state = Self {
            overlay,
            source,
            images: [0; BANDS as usize],
            extent: Point::default(),
            window: local(window),
            icon: local(icon),
            restore,
            zoomed,
            start: Instant::now(),
            seconds: ms as f32 / 1000.,
        };
        unsafe {
            if SetLayeredWindowAttributes(overlay, 0, 255, 2) == 0 {
                return None;
            }
            for id in &mut state.images {
                if DwmRegisterThumbnail(overlay, source, id) < 0 {
                    return None;
                }
            }
            if DwmQueryThumbnailSourceSize(state.images[0], &mut state.extent) < 0
                || state.extent.y < BANDS
                || state.extent.x <= 0
            {
                return None;
            }
            state.start = Instant::now();
            if !state.render(state.start) {
                return None;
            }
            ShowWindow(overlay, 4);
        }
        Some(state)
    }
    fn render(&self, now: Instant) -> bool {
        let t = now.saturating_duration_since(self.start).as_secs_f32() / self.seconds;
        if t >= 1. || !visible(self.source) {
            return false;
        }
        let phase = if self.restore { 1. - t } else { t };
        unsafe {
            let region = BandRegion::new(self.window, self.icon, phase);
            for j in 0..BANDS {
                let y = j * self.extent.y / BANDS;
                let src = Rect { x: 0, y, right: self.extent.x, bottom: (j + 1) * self.extent.y / BANDS };
                let dest = region.rows[j as usize];
                let data = Projection { flags: 0x1f, dest, src, opacity: 255, visible: 1, client_only: 0 };
                if DwmUpdateThumbnailProperties(self.images[j as usize], &data) < 0 {
                    return false;
                }
            }
            let clip = region.clip(phase, self.zoomed);
            let area = ExtCreateRegion(0, clip.header.size + clip.header.bytes, &clip);
            if area == 0 {
                return false;
            }
            if SetWindowRgn(self.overlay, area, 0) == 0 {
                DeleteObject(area);
                return false;
            }
            SetLayeredWindowAttributes(self.overlay, 0, (255. * (1. - phase.powi(5))) as u8, 2) != 0
        }
    }
}

// Hover artwork is drawn before the icons, using the same 52-unit
// coordinate system as the original Dock effects.
mod artwork {
    use super::*;
    const GOLD: [u32; 2] = [0xffffeaaf, 0xffff995e];
    const LILAC: [u32; 2] = [0xffbdb4ff, 0xdf7363d8];
    const WHITE: [u32; 2] = [0xffffffff; 2];
    const RIM: [u32; 2] = [0xe6ffffff, 0x559accf3];

    extern "system" {
        fn GdipCreatePath(fill: i32, p: &mut H) -> i32;
        fn GdipDeletePath(p: H) -> i32;
        fn GdipAddPathLine(p: H, x: f32, y: f32, u: f32, v: f32) -> i32;
        fn GdipAddPathArc(p: H, x: f32, y: f32, w: f32, h: f32, start: f32, sweep: f32) -> i32;
        fn GdipAddPathEllipse(p: H, x: f32, y: f32, w: f32, h: f32) -> i32;
        fn GdipAddPathBezier(p: H, x: f32, y: f32, a: f32, b: f32, c: f32, d: f32, u: f32, v: f32) -> i32;
        fn GdipClosePathFigure(p: H) -> i32;
        fn GdipFillPath(g: H, b: H, p: H) -> i32;
        fn GdipDrawPath(g: H, b: H, p: H) -> i32;
        fn GdipCreateLineBrushFromRectI(
            r: *const i32,
            top: u32,
            bottom: u32,
            mode: i32,
            wrap: i32,
            brush: &mut H,
        ) -> i32;
        fn GdipCreatePen2(brush: H, width: f32, unit: i32, pen: &mut H) -> i32;
        fn GdipDeleteBrush(b: H) -> i32;
        fn GdipDeletePen(b: H) -> i32;
        fn GdipScaleWorldTransform(g: H, x: f32, y: f32, order: i32) -> i32;
    }
    struct Path(H);
    impl Drop for Path {
        fn drop(&mut self) {
            unsafe {
                GdipDeletePath(self.0);
            }
        }
    }
    impl Path {
        fn round(&self, x: f32, y: f32, w: f32, h: f32, r: f32) {
            let d = 2. * r;
            unsafe {
                for (u, v, a) in
                    [(x, y, 180.), (x + w - d, y, 270.), (x + w - d, y + h - d, 0.), (x, y + h - d, 90.)]
                {
                    GdipAddPathArc(self.0, u, v, d, d, a, 90.);
                }
                GdipClosePathFigure(self.0);
            }
        }
    }
    struct Paint {
        g: H,
        opacity: f32,
    }
    impl Paint {
        fn path(&self, colors: [u32; 2], width: f32, draw: impl FnOnce(&Path)) {
            let (mut raw, mut brush) = (0, 0);
            let [a, b] = colors.map(|x| (x & 0xffffff) | ((((x >> 24) as f32 * self.opacity) as u32) << 24));
            unsafe {
                if GdipCreatePath(0, &mut raw) != 0 {
                    return;
                }
                let p = Path(raw);
                draw(&p);
                if GdipCreateLineBrushFromRectI([-32, -3, 64, 58].as_ptr(), a, b, 1, 1, &mut brush) != 0 {
                    return;
                }
                if width <= 0. {
                    GdipFillPath(self.g, brush, raw);
                } else {
                    let mut pen = 0;
                    if GdipCreatePen2(brush, width, 0, &mut pen) == 0 {
                        GdipDrawPath(self.g, pen, raw);
                        GdipDeletePen(pen);
                    }
                }
                GdipDeleteBrush(brush);
            }
        }
        fn orb(&self, colors: [u32; 2], x: f32, y: f32, r: f32, width: f32) {
            self.path(colors, width, |p| unsafe {
                GdipAddPathEllipse(p.0, x - r, y - r, r * 2., r * 2.);
            });
        }
    }

    pub(super) fn draw(
        c: &Canvas,
        style: usize,
        center: f32,
        pitch: i32,
        amount: f32,
        delta: f32,
        spin: f32,
    ) {
        if amount < 0.002 || c.graphics() == 0 {
            return;
        }
        let t = amount.clamp(0., 1.);
        let paint = Paint { g: c.graphics(), opacity: t };
        let s = c.dpi * pitch as f32 / 52.;
        unsafe {
            GdipTranslateWorldTransform(c.graphics(), center * c.dpi, c.h as f32 * c.dpi / 2. - 26. * s, 0);
            GdipScaleWorldTransform(c.graphics(), s, s, 0);
            match style {
                2 => {
                    let radius = 25. + 6. * t;
                    let lens =
                        |p: &Path| p.round(-radius, 26. - radius, 2. * radius, 2. * radius, radius * 0.71);
                    paint.path([0x77f7fcff, 0x256ab8e9], 0., lens);
                    paint.path(RIM, 1.2, lens);
                    paint.path(WHITE, 0., |p| p.round(-8., 28. - radius, 16., 1.6, 0.8));
                }
                4 => {
                    let ink = [0xf01b2037, 0xed090e1a];
                    if delta.abs() < 0.5 {
                        paint.orb(ink, 0., 26., 29., 0.);
                    } else {
                        let d = delta.abs();
                        let r = 29. - 0.32 * d;
                        let neck = d * 0.54;
                        if delta < 0. {
                            GdipScaleWorldTransform(c.graphics(), -1., 1., 0);
                        }
                        paint.path(ink, 0., |p| {
                            GdipAddPathArc(p.0, -29., -3., 58., 58., -90., -180.);
                            GdipAddPathBezier(p.0, 0., 55., neck, 55., neck, 23. + r, d, 26. + r);
                            GdipAddPathArc(p.0, d - r, 26. - r, r * 2., r * 2., 90., -180.);
                            GdipAddPathBezier(p.0, d, 26. - r, neck, 29. - r, neck, -3., 0., -3.);
                            GdipClosePathFigure(p.0);
                        });
                    }
                }
                5 => {
                    paint.path([0xabfff1bf, 0x00ffc883], 0., |p| {
                        GdipAddPathLine(p.0, -12., 1., 12., 1.);
                        GdipAddPathLine(p.0, 33., 57., -33., 57.);
                        GdipClosePathFigure(p.0);
                    });
                    paint.path(GOLD, 0., |p| p.round(-13., -1., 26., 3., 1.5));
                }
                6 => {
                    let y = 44. + 3. * t - delta.abs() * 0.13;
                    let x = delta * 0.37;
                    paint.path(WHITE, 1.25, |p| {
                        GdipAddPathBezier(p.0, -29., 41., -18., 41., x - 9., y, x, y);
                        GdipAddPathBezier(p.0, x, y, x + 9., y, 18., 41., 29., 41.);
                    });
                    paint.orb(GOLD, x, y, 4., 0.);
                }
                7 => {
                    GdipTranslateWorldTransform(c.graphics(), 0., 52. * (1. - t), 0);
                    let ribbon = |p: &Path| {
                        GdipAddPathLine(p.0, -26., 55., -26., -8.);
                        GdipAddPathArc(p.0, -26., -18., 20., 20., 180., 90.);
                        GdipAddPathArc(p.0, 6., -18., 20., 20., 270., 90.);
                        GdipAddPathLine(p.0, 26., 55., 0., 46.);
                        GdipClosePathFigure(p.0);
                    };
                    paint.path(LILAC, 0., ribbon);
                    paint.path(RIM, 1.2, ribbon);
                    paint.path(WHITE, 0., |p| p.round(-7., -13., 14., 2., 1.));
                }
                8 => {
                    GdipTranslateWorldTransform(c.graphics(), 0., 26., 0);
                    GdipRotateWorldTransform(c.graphics(), spin + 210. * (t - 1.), 0);
                    GdipTranslateWorldTransform(c.graphics(), 0., -26., 0);
                    paint.orb([0xffa6f9ff, 0xe08c93ff], 0., 26., 31., 1.7);
                    paint.orb(GOLD, 22., 4., 4.5, 0.);
                    paint.orb(WHITE, -22., 48., 3., 0.);
                }
                9 => {
                    for (side, color) in [(-1., LILAC), (1., [0xffc2fcf1, 0xdb42aeab])] {
                        let turn = |angle| {
                            GdipTranslateWorldTransform(c.graphics(), 0., 46., 0);
                            GdipRotateWorldTransform(c.graphics(), angle, 0);
                            GdipTranslateWorldTransform(c.graphics(), 0., -46., 0);
                        };
                        turn(16. * t * side);
                        let card = |p: &Path| p.round(-23., 2., 46., 46., 11.);
                        paint.path(color, 0., card);
                        paint.path(RIM, 1.2, card);
                        turn(-16. * t * side);
                    }
                }
                _ => {}
            }
            GdipResetWorldTransform(c.graphics());
        }
    }
}
#[path = "dock_scroll.rs"]
mod dock_scroll;
#[derive(Default)]
pub(super) struct Animation {
    pub(super) scroll: dock_scroll::Scroll,
    focus: f32,
    spin: f32,
    tail: Spring,
    transitions: Projections,
    listener: global::Listener,
    openings: global::Openings,
    os_windows: bool,
    pub(super) bar_colors: Option<(u32, u32)>,
    checked: bool,
    os_reduced: bool,
    pub(super) reduced: bool,
    poses: Vec<SpringPose>,
    pub(super) slots: usize,
    pad: i32,
    plate_shift: Spring,
    left: i32,
    growth: i32,
    pending: Option<Instant>,
    pointer: Option<i32>,
    next_pointer: Option<Option<i32>>,
    tracking: bool,
    style: usize,
    island: island_shape::Island,
    glass: bool,
    letters: Vec<(i32, Instant, f32, bool)>,
    selected: Option<usize>,
    tiles: Vec<(usize, Instant, f32, bool)>,
    island_leave: bool,
    music_start: Option<Instant>,
    music_bars: [i32; 5],
    timer: u32,
}
impl Animation {
    pub(super) fn viewport(&mut self, slots: usize, pad: i32) {
        if (slots, pad) != (self.slots, self.pad) {
            self.slots = slots;
            self.pad = pad;
            self.collapse_slots();
        }
    }
    fn collapse_slots(&mut self) {
        self.poses.clear();
        self.left = self.pad;
        self.growth = 0;
        self.plate_shift = Spring::default();
    }
    pub(super) fn plate_span(&self, w: i32) -> (i32, i32) {
        (self.left, w - 2 * self.pad + self.growth)
    }
    // DesktopDock.RestPointer maps the expanded hit area back to its resting pitch.
    fn rest_pointer(&self, pointer: f64, pitch: f64) -> f64 {
        if self.pad == 0 || self.style == 3 {
            return pointer;
        }
        for (j, p) in self.poses.iter().enumerate() {
            let rest = 8. + self.pad as f64 + j as f64 * pitch;
            let delta = pointer - (rest + p.offset + p.x.value - p.extra / 2.);
            if delta < 0. {
                return rest + delta;
            }
            if delta < pitch + p.extra || j + 1 == self.poses.len() {
                return rest + delta * pitch / (pitch + p.extra);
            }
        }
        pointer
    }
    // DesktopDock.UpdateMagnifiedLayout keeps the HWND still while the plate expands.
    fn expand_slots(&mut self, dt: f64, pitch: i32) -> bool {
        let art = 41. * pitch as f64 / 57.;
        let total: f64 = self.poses.iter().map(|p| (p.zoom.value - 1.).max(0.) * art).sum();
        let pad = self.pad as f64;
        let growth = total.min(2. * pad);
        let ratio = if total > 0. { growth / total } else { 0. };
        if dt <= 0. {
            self.plate_shift = Spring::default();
            self.plate_shift.value = -growth / 2.;
        }
        let moving = dt > 0.
            && crate::motion::qige_spring(&mut self.plate_shift, -growth / 2., dt, 32., 0.85, 0.05) != 0;
        let mut x = self.plate_shift.value.clamp(-pad, pad - growth);
        self.left = (pad + x).round() as i32;
        self.growth = ((pad + x + growth).round() as i32) - self.left;
        for p in &mut self.poses {
            p.extra = (p.zoom.value - 1.).max(0.) * art * ratio;
            p.offset = x + p.extra / 2.;
            x += p.extra;
        }
        moving
    }
    pub(super) fn dock_slot(&self, j: usize, mut b: Rect) -> Rect {
        let x = b.x + self.pad;
        let (shift, half, rise) = self.poses.get(j).map_or((0., 0., 0.), |p| {
            (
                p.offset + p.x.value,
                p.extra / 2.,
                (p.zoom.value - 1.).max(0.) * 41. * b.w() as f64 / 57. + (-p.y.value).max(0.),
            )
        });
        b.right = x + b.w() + (shift + half).round() as i32;
        b.x = x + (shift - half).round() as i32;
        b.y = (b.y - rise.round() as i32).max(0);
        b
    }
    pub(super) fn finish_island_leave(&mut self) -> bool {
        std::mem::take(&mut self.island_leave) && !self.island.dragging()
    }
    pub(super) fn tile_opacity(&self, id: usize, now: Instant) -> f32 {
        if let Some(&(_, start, value, enter)) = self.tiles.iter().find(|v| v.0 == id) {
            let t = now.saturating_duration_since(start).as_secs_f32() / 0.12;
            let target = if enter { 1. } else { 0. };
            target + (value - target) * (1. - t).max(0.).powi(3)
        } else if self.selected == Some(id) {
            1.
        } else {
            0.
        }
    }
    pub(super) fn dock_pose(&self, j: usize, b: Rect, reflection: bool) -> (Rect, f32) {
        let base = scale(41, b.w() as f32 / 57.).max(8);
        let mut n = base;
        let (mut dy, mut a) = (0, 0.);
        if let Some(p) = self.poses.get(j) {
            n = scale(base, p.zoom.value as f32);
            dy = p.y.value.round() as i32;
            a = p.angle.value as f32;
        }
        let bottom = b.y + scale(if reflection { 48 } else { 52 }, b.w() as f32 / 57.);
        let y = (bottom + dy - n).max(2);
        let size = n.min(b.bottom - y + 2);
        let slot = self.dock_slot(j, b);
        (rect(slot.x + (slot.w() - size) / 2, y, size, size), a)
    }
    pub(super) fn dock_backdrop(&self, c: &Canvas, pitch: i32) {
        if self.style < 2 || self.style == 3 {
            return;
        }
        let amount = match self.style {
            6 => 0.24,
            7 => 0.12,
            9 => 0.10,
            _ => 0.16,
        };
        let total: f64 = self.poses.iter().map(|p| (p.zoom.value - 1.).max(0.)).sum();
        if total < 0.0003 {
            return;
        }
        let weighted: f64 = self
            .poses
            .iter()
            .enumerate()
            .map(|(j, p)| {
                let center = 8. + self.pad as f64 + (j as f64 + 0.5) * pitch as f64 + p.offset + p.x.value;
                center * (p.zoom.value - 1.).max(0.)
            })
            .sum();
        let center = ((weighted / total) as f32).clamp(32., (c.w as f32 - 32.).max(32.));
        let delta = ((self.tail.value as f32 - center) * 52. / pitch as f32).clamp(-42., 42.);
        artwork::draw(c, self.style, center, pitch, (total / amount) as f32, delta, self.spin);
    }
    pub(super) fn active(&self) -> bool {
        self.pending.is_some()
            || !self.letters.is_empty()
            || !self.tiles.is_empty()
            || self.island.active()
            || self.transitions.active()
    }
}
impl App {
    pub(super) fn observe_selection(&mut self, now: Instant) {
        let selected = self.view.get(self.focus).copied();
        let anim = &mut self.animation;
        if selected == anim.selected {
            return;
        }
        if anim.reduced || self.testing || anim.selected.is_none() {
            anim.tiles.clear();
        } else {
            for (item, enter) in [(anim.selected, false), (selected, true)] {
                if let Some(id) = item {
                    let opacity = anim.tile_opacity(id, now);
                    anim.tiles.retain(|v| v.0 != id);
                    anim.tiles.push((id, now, opacity, enter));
                }
            }
        }
        anim.selected = selected;
        if !anim.tiles.is_empty() {
            self.schedule();
        }
    }
    pub(super) fn animate_letter(&mut self, next: Action) {
        let previous = self.hover[PANEL];
        if self.animation.reduced || !matches!(previous, A::Letter(_)) && !matches!(next, A::Letter(_)) {
            return;
        }
        let now = Instant::now();
        for (a, enter) in [(previous, false), (next, true)] {
            if let A::Letter(n) = a {
                let value = self.letter_progress(n, now);
                self.animation.letters.retain(|v| v.0 != n);
                self.animation.letters.push((n, now, value, enter));
            }
        }
        self.schedule();
    }
    pub(super) fn letter_progress(&self, n: i32, now: Instant) -> f32 {
        if let Some(&(_, start, value, enter)) = self.animation.letters.iter().find(|v| v.0 == n) {
            let dt = now.saturating_duration_since(start).as_secs_f32();
            if enter {
                1. - (1. - value) * (1. - dt / 0.10).max(0.).powi(3)
            } else {
                value * (1. - dt / 0.08).max(0.)
            }
        } else if self.hover[PANEL] == A::Letter(n) {
            1.
        } else {
            0.
        }
    }
    pub(super) fn stop_animation(&mut self) {
        self.animation.listener.stop();
        self.animation.openings = global::Openings::default();
        self.animation.transitions.clear();
        if self.animation.timer != 0 {
            unsafe {
                KillTimer(self.windows[PANEL], FRAME);
            }
            self.animation.timer = 0;
        }
    }
    pub(super) fn prepare_launch(&mut self, path: &str) {
        if self.window_motion(false, true) {
            self.animation.openings.arm(self.worker.target(path));
        }
    }
    fn window_motion(&self, system: bool, restore: bool) -> bool {
        let d = self.root.cfg().get("Dock");
        !self.testing
            && !self.alongside
            && !self.animation.reduced
            && self.animation.os_windows
            && !self.updates.installing()
            && global::permits(d, system, restore)
    }
    fn animation_slot(&self, path: &str, overflow: bool) -> Option<Rect> {
        let i = if self.on_bar() { BAR } else { DOCK };
        let h = self.windows[i];
        if !visible(h) {
            return None;
        }
        let mut more = None;
        let slot = self.hits[i]
            .iter()
            .find_map(|&(area, action)| match action {
                A::Task(idx) if self.tasks.get(idx).is_some_and(|t| t.path.eq_ignore_ascii_case(path)) => {
                    Some(area)
                }
                A::Pin(pin)
                    if self
                        .root
                        .pins()
                        .get(pin)
                        .is_some_and(|p| self.worker.target(p.string()).eq_ignore_ascii_case(path)) =>
                {
                    Some(area)
                }
                A::More if overflow => {
                    more = Some(area);
                    None
                }
                _ => None,
            })
            .or(more)?;
        let a = bounds(h);
        let b = if i == DOCK {
            slot.inset(6)
        } else {
            rect(slot.x + slot.w() / 2 - 11, slot.y + slot.h() / 2 - 11, 22, 22)
        }
        .scaled(self.dpi);
        Some(rect(a.x + b.x, a.y + b.y, b.w(), b.h()))
    }
    fn project(&mut self, event: global::Event, source: global::Source, slot: Option<Rect>) {
        // The stable launcher can start between the normal coexistence polls.
        if alongside() {
            self.animation.listener.stop();
            self.animation.transitions.clear();
            self.schedule();
            return;
        }
        let Some(icon) = source.target(slot) else {
            return;
        };
        let ms = duration(self.root.cfg().get("Dock"));
        if self.animation.transitions.start(event, source.frame, icon, ms, source.zoomed) {
            self.animation.listener.remember(event);
        }
        self.schedule();
    }
    fn project_task(&mut self, index: Option<usize>, event: global::Event) {
        let Some(source) = global::source_bounds(event.window) else {
            return;
        };
        let icon =
            index.and_then(|i| self.tasks.get(i)).and_then(|task| self.animation_slot(&task.path, true));
        if !source.has_slot(icon) && !global::has_regular_owner(event.window, source.frame) {
            return;
        }
        self.project(event, source, icon);
    }
    pub(super) fn animate_task(&mut self, index: usize, window: H, restore: bool) {
        if self.window_motion(false, restore) {
            self.project_task(Some(index), global::Event::local(window, restore));
        } else {
            self.animation.transitions.0.retain(|t| t.source != window);
        }
    }
    fn system_animation(&mut self) {
        for event in self.animation.listener.take() {
            if self.window_motion(true, event.restore) {
                let index = self.tasks.iter().position(|t| t.windows.contains(&event.window));
                self.project_task(index, event);
            }
        }
    }
    fn first_window(&mut self, activated: H) {
        let Some(window) = self.animation.openings.next(activated) else {
            return;
        };
        if !self.window_motion(false, true) || self.tasks.iter().any(|t| t.windows.contains(&window)) {
            return;
        }
        let Some(source) = global::source_bounds(window) else {
            return;
        };
        let allow_external = self.window_motion(true, true);
        let Some(path) = self.animation.openings.claim(window, source.frame, allow_external) else {
            return;
        };
        let icon = self.animation_slot(&path, false);
        self.project(global::Event::local(window, true), source, icon);
    }
    pub(super) fn motion_name(&self) -> &'static str {
        let d = self.root.cfg().get("Dock");
        if d.flag("DisableMagnification") {
            "关闭"
        } else {
            STYLES[d.num("HoverStyle", 0).clamp(0, 9) as usize]
        }
    }
    pub(super) fn submit_motion(&mut self, id: usize, text: &str) -> bool {
        let Some(p) = PARAMETERS.get(id.wrapping_sub(20)) else {
            return false;
        };
        let Some(n) = p.parse(text) else {
            if !self.testing {
                tip(
                    self.windows[PREFS],
                    &format!("{}请输入 {} 至 {} {} 之间的整数。", p.title, p.min, p.max, p.unit),
                );
            }
            return false;
        };
        let d = self.root.options().field("Dock");
        d.set(p.key, n);
        if id != 20 {
            d.set("ShowReflection", true);
        }
        true
    }
    pub(super) fn motion_menu(&mut self) {
        if self.testing {
            return;
        }
        let dock = self.root.cfg().get("Dock");
        let mut menu_items: Vec<_> = STYLES
            .iter()
            .enumerate()
            .map(|(i, &s)| {
                (i as u32 + 1, format!("{}{}", if self.motion_name() == s { "✓  " } else { "" }, s))
            })
            .collect();
        menu_items.push((0, String::new()));
        for (i, key, caption, invert) in [
            (11, "DisableMagnification", "悬停动效", true),
            (12, "DisableOpenAnimation", "打开与还原动效", true),
            (13, "ShowReflection", "图标倒影", false),
            (14, "ReduceMotion", "减少动画", false),
            (15, "DisableGenie", "窗口神灯动画", true),
            (19, "DisableGlobalGenie", "系统最小化与还原", true),
        ] {
            let checked = dock.flag(key) != invert && (i != 19 || !dock.flag("DisableGenie"));
            menu_items.push((i, format!("{}{}", if checked { "✓  " } else { "" }, caption)));
        }
        menu_items.push((0, String::new()));
        for (i, ms) in [180, 400, 650].into_iter().enumerate() {
            menu_items.push((
                16 + i as u32,
                format!("{}神灯时长  {ms} 毫秒", if ms == duration(dock) { "✓  " } else { "" }),
            ));
        }
        menu_items.push((0, String::new()));
        for (i, p) in PARAMETERS.iter().enumerate() {
            menu_items.push((
                20 + i as u32,
                format!("{}  {} {} （{}–{}）…", p.title, p.read(dock), p.unit, p.min, p.max),
            ));
        }
        let owner = self.windows[if self.backup.is_some() { PREFS } else { DOCK }];
        let result = menu(owner, &menu_items);
        if (20..=22).contains(&result) {
            let value = PARAMETERS[(result - 20) as usize].read(dock);
            if self.backup.is_none() || self.page != 3 {
                self.settings(3);
            }
            self.prompt(A::Pet(result as usize), &value.to_string());
            return;
        }
        let d = self.root.options().field("Dock");
        match result {
            1..=10 => {
                d.set("HoverStyle", result as i32 - 1);
                d.set("DisableMagnification", false);
            }
            11..=15 => {
                let k = [
                    "DisableMagnification",
                    "DisableOpenAnimation",
                    "ShowReflection",
                    "ReduceMotion",
                    "DisableGenie",
                ][(result - 11) as usize];
                d.set(k, !d.flag(k));
            }
            16..=18 => d.set("AnimationDuration", [180, 400, 650][result as usize - 16]),
            19 => {
                let enable = d.flag("DisableGlobalGenie") || d.flag("DisableGenie");
                d.set("DisableGlobalGenie", !enable);
                if enable {
                    d.set("DisableGenie", false);
                }
            }
            _ => return,
        }
        if self.backup.is_none() {
            self.persist();
        }
        self.layout();
    }
    pub(super) fn update_frame_timer(&mut self) {
        self.schedule();
    }
    pub(super) fn music_bars(&self) -> [i32; 5] {
        if self.animation.music_start.is_none() {
            [8, 15, 21, 13, 9]
        } else {
            self.animation.music_bars
        }
    }
    fn pulse(ms: u128) -> [i32; 5] {
        let mut heights = [8, 15, 21, 13, 9];
        for (index, h) in heights.iter_mut().enumerate() {
            let period = 340 + 53 * index as u128;
            let t = (ms % (2 * period)) as f32 / period as f32;
            *h = scale(*h, 0.715 - 0.285 * (std::f32::consts::PI * t).cos());
        }
        heights
    }
    pub(super) fn schedule(&mut self) {
        if !self.testing && !self.animation.reduced && !self.island_parked() && visible(self.windows[ISLAND])
        {
            if self.animation.music_start.is_none() {
                self.animation.music_start = Some(Instant::now());
                self.animation.music_bars = Self::pulse(0);
            }
        } else {
            self.animation.music_start = None;
        }
        let interval = if self.animation.active()
            || self.dock_sample_active()
            || self.prompt_animating()
            || self.cards_moving()
        {
            16
        } else if self.animation.music_start.is_some() {
            self.pet.interval().unwrap_or(40).min(40)
        } else {
            self.pet.interval().unwrap_or(0)
        };
        let interval = match self.effect_interval() {
            Some(ms) if interval == 0 => ms,
            Some(ms) => ms.min(interval),
            None => interval,
        };
        let interval = match self.pet_preview_delay() {
            Some(ms) if interval == 0 => ms,
            Some(ms) => ms.min(interval),
            None => interval,
        };
        if self.testing || interval == self.animation.timer {
            return;
        }
        self.animation.timer = interval;
        unsafe {
            if interval == 0 {
                KillTimer(self.windows[PANEL], FRAME);
            } else if SetTimer(self.windows[PANEL], FRAME, interval, 0) == 0 {
                // A failed timer must never leave an overlay or a translucent
                // main panel on the desktop. Snap to the final frame.
                let a = &mut self.animation;
                a.timer = 0;
                a.transitions.clear();
                a.pending = None;
                a.poses.clear();
                a.letters.clear();
                a.tiles.clear();
                a.island.snap(self.windows[ISLAND]);
            }
        }
    }
    fn retarget(&mut self, x: Option<i32>) {
        self.animation.next_pointer = None;
        let pitch = self.pitch();
        let width = scale(client(self.windows[DOCK]).w(), 1. / self.dpi);
        let count = self.animation.slots;
        let x = x.filter(|_| !self.running_layer());
        let d = self.root.cfg().get("Dock");
        let anim = &mut self.animation;
        let enabled = !d.flag("DisableMagnification");
        let old_style = anim.style;
        anim.style = if enabled { d.num("HoverStyle", 0).clamp(0, 9) as usize } else { 0 };
        if let Some(pos) = x {
            let focus = pos as f32;
            if anim.reduced || old_style != anim.style || anim.pointer.is_none() {
                anim.tail = Spring::default();
                anim.tail.value = focus as f64;
                anim.spin = 0.;
            } else if anim.style == 8 {
                anim.spin = (anim.spin + (focus - anim.focus) * 2.2) % 360.;
            }
            anim.focus = focus;
        }
        anim.pointer = if enabled { x } else { None };
        anim.poses.resize_with(count, SpringPose::new);
        if !enabled {
            anim.collapse_slots();
            anim.pending = None;
            self.sync_dock_surface();
            redraw(self.windows[DOCK]);
            return;
        }
        let pointer = anim.pointer.map(|p| anim.rest_pointer(p as f64, pitch as f64));
        for (j, item) in anim.poses.iter_mut().enumerate() {
            let center =
                8. + anim.pad as f64 + (j as f64 + 0.5) * pitch as f64 - (anim.scroll.x % pitch) as f64;
            let distance = pointer.map_or(3., |v| (center - v) / pitch as f64);
            qige_hover(
                anim.style as i32,
                distance,
                i32::from(anim.pad == 0),
                0.,
                width as f64,
                center,
                (pitch * 41) as f64 / 57.,
                &mut item.target,
            );
            if anim.reduced {
                item.zoom.value = item.target.zoom;
                item.x.value = item.target.x;
                item.y.value = item.target.y;
                item.angle.value = item.target.angle;
            }
        }
        if anim.reduced {
            anim.expand_slots(0., pitch);
            anim.pending = None;
            self.sync_dock_surface();
            redraw(self.windows[DOCK]);
        } else if anim.pending.is_none() {
            anim.pending = Some(Instant::now());
        }
        self.schedule();
    }
    fn frame(&mut self) {
        if let Some(pointer) = self.animation.next_pointer.take() {
            self.retarget(pointer);
        }
        self.prompt_frame();
        self.effect_frame();
        self.cards_frame(Instant::now());
        self.dock_sample_frame();
        let now = Instant::now();
        let was_parked = self.island_parked();
        let pitch = self.pitch();
        let anim = &mut self.animation;
        anim.transitions.tick(now);
        if !anim.tiles.is_empty() {
            anim.tiles.retain(|&(_, start, _, _)| now.saturating_duration_since(start).as_millis() < 120);
            redraw(self.windows[PANEL]);
        }
        if !anim.letters.is_empty() {
            anim.letters.retain(|&(_, start, _, enter)| {
                now.saturating_duration_since(start).as_millis() < if enter { 100 } else { 80 }
            });
            redraw(self.windows[PANEL]);
        }
        anim.island.tick(self.windows[ISLAND], now);
        if let Some(prev) = anim.pending {
            let dt = now.saturating_duration_since(prev).as_secs_f64().min(0.05);
            let mut active = false;
            if matches!(anim.style, 4 | 6) && anim.pointer.is_some() {
                active |=
                    crate::motion::qige_spring(&mut anim.tail, anim.focus as f64, dt, 28., 0.8, 0.10) != 0;
            }
            for item in &mut anim.poses {
                active |= item.update(dt);
            }
            let span = anim.plate_span(0);
            active |= anim.expand_slots(dt, pitch);
            anim.pending = active.then_some(now);
            if span != anim.plate_span(0) {
                self.sync_dock_surface();
            }
            redraw(self.windows[DOCK]);
        }
        if !was_parked && self.island_parked() && !self.root.cfg().flag("RustPet") {
            self.pet_sync(!self.animation.reduced);
        }
        if let Some(start) = self.animation.music_start {
            let next = Self::pulse(now.saturating_duration_since(start).as_millis());
            if self.animation.music_bars != next {
                self.animation.music_bars = next;
                redraw(self.windows[ISLAND]);
            }
        }
        self.pet_preview_tick(now);
        if self.pet.tick(now) {
            if self.pet_preview_visible() {
                redraw(self.windows[PREFS]);
            }
            let h = self.windows[if self.root.cfg().flag("RustPet") { PET } else { ISLAND }];
            if visible(h) {
                redraw(h);
            }
        }
        self.schedule();
    }
    pub(super) fn sync_animation(&mut self) {
        if !self.animation.checked {
            if !self.testing {
                (self.animation.os_reduced, self.animation.os_windows, self.animation.bar_colors) =
                    global::preferences();
            }
            self.animation.checked = true;
        }
        let reduced =
            self.testing || self.animation.os_reduced || self.root.cfg().get("Dock").flag("ReduceMotion");
        self.animation.reduced = reduced;
        let surface = if self.on_bar() { BAR } else { DOCK };
        let on_screen = visible(self.windows[surface]);
        let subscribe = on_screen && self.window_motion(true, false);
        if !subscribe && self.animation.listener.subscribed() {
            self.animation.transitions.clear();
        }
        self.animation.listener.enable(self.windows[PANEL], subscribe);
        if !on_screen || !self.window_motion(false, false) {
            self.animation.transitions.clear();
        } else if !self.window_motion(false, true) {
            self.animation.transitions.0.retain(|t| !t.restore);
        }
        if !on_screen || !self.window_motion(false, true) {
            self.animation.openings = global::Openings::default();
        }
        if reduced && self.animation.island.active() {
            self.animation.island.snap(self.windows[ISLAND]);
        }
        self.pet_sync(!reduced);
        if !visible(self.windows[DOCK]) {
            self.animation.pending = None;
            self.animation.pointer = None;
            self.animation.next_pointer = None;
            self.animation.collapse_slots();
        } else if self.animation.pointer.is_some() || self.animation.pending.is_some() {
            self.retarget(self.animation.pointer);
        }
        self.schedule();
    }
    pub(super) fn configure_panel_layer(&mut self) {
        let glass = self.root.cfg().get("Appearance").num("DesktopTransparency", 0) > 0;
        if self.animation.glass == glass {
            return;
        }
        let h = self.windows[PANEL];
        unsafe {
            let style = GetWindowLongW(h, -20);
            SetWindowLongW(h, -20, if glass { style | WS_EX_LAYERED } else { style & !WS_EX_LAYERED });
            self.animation.glass = GetWindowLongW(h, -20) & WS_EX_LAYERED != 0;
        }
    }
    pub(super) fn glass_opacity(&self) -> Option<u8> {
        self.animation.glass.then_some(255)
    }
    pub(super) fn stop_panel_effects(&mut self) {
        self.animation.tiles.clear();
        self.animation.selected = None;
        self.animation.letters.clear();
    }
    pub(super) fn animate_event(&mut self, i: usize, m: &Msg, p: Point) -> bool {
        if i == PANEL {
            match m.id {
                id if id >= 0xc000 && id == SHELL.get() && !self.testing => {
                    if m.w == 1
                        && self.window_motion(false, true)
                        && visible(self.windows[if self.on_bar() { BAR } else { DOCK }])
                    {
                        self.animation.openings.created(m.l);
                    }
                    if matches!(m.w, 1 | 4 | 0x8004) {
                        self.first_window(m.l);
                    }
                }
                0x113 if m.w == 1 && !self.testing => self.first_window(0),
                NOTIFY => {
                    self.system_animation();
                    return true;
                }
                0x1a | 0x31a | 0x31e => {
                    self.animation.checked = false;
                    self.sync_animation();
                    if visible(self.windows[BAR]) {
                        self.sync_dock_plate();
                        redraw(self.windows[BAR]);
                    }
                    return true;
                }
                _ => {}
            }
        }
        if self.animation.transitions.active()
            && matches!(m.id, 0x201 | 0x205 | 0x312 | 0x8119)
            && !matches!(i, DOCK | BAR)
        {
            self.animation.transitions.clear();
            self.schedule();
        }
        if m.id == 0x113 && i == PANEL {
            if m.w == FRAME {
                self.frame();
                return true;
            }
            if self.pet.pressed() || self.animation.island.dragging() {
                self.last_inside = Instant::now();
            }
        }
        if i != ISLAND && i != PET && i != DOCK {
            return false;
        }
        if m.id == 0x200 && !self.testing && (i != DOCK || !self.animation.tracking) {
            let mut tracking =
                Tracking { size: std::mem::size_of::<Tracking>() as u32, flags: 2, hwnd: m.hwnd, time: 0 };
            let started = unsafe { TrackMouseEvent(&mut tracking) } != 0;
            if i == DOCK {
                self.animation.tracking = started;
            }
        }
        if i == DOCK {
            if self.scroll_dock(m, p) {
                return true;
            }
            match m.id {
                0x200 => {
                    let pointer = (p.y <= scale(86, self.dock_scale() as f32 / 100.)
                        && !self.running_layer())
                    .then_some(p.x);
                    if self.animation.next_pointer.unwrap_or(self.animation.pointer) != pointer {
                        if self.animation.reduced {
                            self.retarget(pointer);
                        } else {
                            // DesktopDock.MoveHover consumes at most one sample per rendered frame.
                            self.animation.next_pointer = Some(pointer);
                            if self.animation.pending.is_none() {
                                self.animation.pending = Some(Instant::now());
                                self.schedule();
                            }
                        }
                    }
                }
                0x2a3 => {
                    self.animation.tracking = false;
                    self.running_hover(A::None);
                    self.hover[i] = A::None;
                    self.retarget(None);
                    redraw(m.hwnd);
                }
                _ => {}
            }
        } else if matches!(m.id, 0x200 | 0x201 | 0x202 | 0x215 | 0x2a3) {
            if i == ISLAND && matches!(m.id, 0x200 | 0x201 | 0x202) {
                self.pet.retain_hit(&mut self.hits[i], p);
            }
            if i == ISLAND && !self.testing {
                if m.id == 0x2a3 && self.expanded {
                    self.last_inside = Instant::now();
                    self.animation.island_leave = unsafe { SetTimer(m.hwnd, 3, 230, 0) } != 0;
                } else if m.id == 0x200 && self.animation.island_leave {
                    unsafe {
                        KillTimer(m.hwnd, 3);
                    }
                    self.animation.island_leave = false;
                }
            }
            if i == ISLAND && self.island_pointer(m.id, p) {
                self.schedule();
                return true;
            }
            self.pet_event(i, m.id, p);
            if m.id == 0x2a3 {
                if i == PANEL {
                    self.animate_letter(A::None);
                }
                self.hover[i] = A::None;
                redraw(m.hwnd);
            }
            self.schedule();
        }
        false
    }
    #[cfg(native_test)]
    pub(super) fn test_animation(&mut self, base: &Path) {
        dock_scroll::check(self);
        let mut anim = Animation::default();
        anim.viewport(3, 70);
        anim.poses.resize_with(3, SpringPose::new);
        let middle = rect(65, 23, 57, 63);
        let (before, _) = anim.dock_pose(1, middle, false);
        anim.poses[1].zoom.value = 1.52;
        anim.expand_slots(0., 57);
        let (after, _) = anim.dock_pose(1, middle, false);
        assert!(after.w() > before.w() && after.bottom == before.bottom);
        assert!((anim.rest_pointer(163.5, 57.) - 163.5).abs() < 0.01);
        assert_eq!(anim.dock_slot(0, rect(8, 23, 57, 63)).right, anim.dock_slot(1, middle).x);
        for pad in [0, 4, 70] {
            anim.viewport(3, pad);
            anim.poses.resize_with(3, SpringPose::new);
            for index in [0, 2, 1, 0] {
                for (j, p) in anim.poses.iter_mut().enumerate() {
                    p.zoom.value = if j == index { 1.52 } else { 1. };
                }
                anim.expand_slots(0.016, 57);
                let w = 187 + 2 * pad;
                let (x, width) = anim.plate_span(w);
                assert!(x >= 0 && x + width <= w && width >= 187);
            }
        }
        assert!(self.testing);
        let old_hover = self.hover[PANEL];
        let reduced = self.animation.reduced;
        self.animation.reduced = false;
        self.hover[PANEL] = A::None;
        self.animate_letter(A::Letter(3));
        self.hover[PANEL] = A::Letter(3);
        let start = self.animation.letters[0].1;
        assert_eq!(self.letter_progress(3, start), 0.);
        assert!(self.letter_progress(3, start + std::time::Duration::from_millis(50)) > 0.8);
        assert_eq!(self.letter_progress(3, start + std::time::Duration::from_millis(100)), 1.);
        self.animation.letters.clear();
        self.animate_letter(A::None);
        let start = self.animation.letters[0].1;
        assert_eq!(self.letter_progress(3, start + std::time::Duration::from_millis(80)), 0.);
        self.animation.letters.clear();
        self.animation.reduced = reduced;
        self.hover[PANEL] = old_hover;
        global::check(self.windows[PANEL]);
        Projections::check();
        if let Some(canvas) = Canvas::create(self.windows[DOCK], self.dpi, &self.fonts, false) {
            for style in [2, 4, 5, 6, 7, 8, 9] {
                artwork::draw(&canvas, style, 70., 52, 0.9, 12., 25.);
            }
        }
        for p in &PARAMETERS {
            assert_eq!(p.read(&Value::Nil), p.default);
            assert_eq!(p.parse(&p.min.to_string()), Some(p.min));
            assert_eq!(p.parse(&format!("{} {}", p.max, p.unit)), Some(p.max));
            assert_eq!(p.parse(&(p.min - 1).to_string()), None);
            assert_eq!(p.parse(&(p.max + 1).to_string()), None);
            assert_eq!(p.parse("1.5"), None);
        }
        for style in 0..10 {
            let mut p = SpringPose::new();
            qige_hover(style, 0.3, 1, 0., 640., 120., 48., &mut p.target);
            assert!(p.target.zoom > 1.);
            assert!(p.update(1. / 60.));
            for _ in 0..90 {
                p.update(1. / 60.);
            }
            assert!(!p.update(1. / 60.));
            assert_eq!(p.zoom.value, p.target.zoom);
            qige_hover(style, 4., 1, 0., 640., 120., 48., &mut p.target);
            for _ in 0..90 {
                p.update(1. / 60.);
            }
            assert_eq!((p.zoom.value, p.angle.value, p.x.value, p.y.value), (1., 0., 0., 0.));
        }
        use std::time::Duration;
        island_shape::check();
        for (i, h) in [8, 15, 21, 13, 9].into_iter().enumerate() {
            let period = 340 + 53 * i as u128;
            assert_eq!(Self::pulse(period)[i], h);
            assert_eq!(Self::pulse(2 * period)[i], scale(h, 0.43));
        }
        self.animation.selected = Some(2);
        let now = Instant::now();
        self.animation.tiles.push((2, now, 0., true));
        assert_eq!(self.animation.tile_opacity(2, now), 0.);
        assert_eq!(self.animation.tile_opacity(2, now + Duration::from_millis(60)), 0.875);
        assert_eq!(self.animation.tile_opacity(2, now + Duration::from_millis(120)), 1.);
        self.animation.tiles.clear();
        self.animation.selected = None;
        let window = rect(-900, -60, 1024, 839);
        for icon in [rect(-12, 950, 34, 34), rect(-1083, -170, 32, 25)] {
            for pct in 0..=100 {
                let phase = pct as f32 / 100.;
                let region = BandRegion::new(window, icon, phase);
                let mask = region.clip(phase, true);
                let visible = &mask.rows[..mask.header.count as usize];
                assert!(visible.iter().all(|r| r.h() > 0 && r.w() > 0));
                assert!(visible.windows(2).all(|p| p[0].bottom == p[1].y));
                if pct == 0 {
                    assert_eq!(visible[0], region.rows[0]);
                }
                if pct == 12 {
                    assert!(visible[0].x > region.rows[0].x);
                }
                let rows = region.rows;
                assert_eq!(region.header.count, BANDS as u32);
                assert_eq!(region.header.size, 32);
                let extent = region.header.bounds;
                assert!(rows.iter().all(|b| b.x >= extent.x
                    && b.right <= extent.right
                    && b.y >= extent.y
                    && b.bottom <= extent.bottom));
                assert!(rows.iter().all(|b| b.w() > 0 && b.h() > 0));
                assert!(rows.windows(2).all(|p| p[0].bottom == p[1].y));
                if pct == 0 || pct == 100 {
                    let b = if pct == 0 { window } else { icon };
                    assert_eq!((rows[0].x, rows[0].y), (b.x, b.y));
                    assert_eq!(rows.last().unwrap().bottom, b.bottom);
                    assert!(rows.iter().all(|r| r.right == b.right));
                }
            }
        }
        self.test_pet(base);
        // The harness verifies its private desktop before entering any UI tests.
        // The source is our own freshly painted island, never another program.
        let source = self.windows[ISLAND];
        let was_open = self.expanded;
        self.expanded = true;
        self.layout();
        self.paint(ISLAND);
        let area = bounds(source);
        let target = rect(area.right + 10, area.bottom + 85, 38, 38);
        let result = if let Some(transition) = Transition::begin(source, area, target, false, 400, true) {
            for ms in [16, 80, 160, 300, 390] {
                assert!(transition.render(transition.start + Duration::from_millis(ms)));
            }
            assert!(!transition.render(transition.start + Duration::from_millis(401)));
            let h = transition.overlay;
            let mut concurrent = Projections(vec![transition]);
            assert!(concurrent.start(global::Event::local(source, true), area, target, 400, false));
            assert_eq!(concurrent.0.len(), 1);
            assert_eq!(unsafe { IsWindow(h) }, 0);
            let restored = &concurrent.0[0];
            assert!(restored.render(restored.start + Duration::from_millis(200)));
            assert!(!restored.render(restored.start + Duration::from_millis(410)));
            let h = restored.overlay;
            concurrent.tick(restored.start + Duration::from_millis(411));
            assert!(!concurrent.active());
            assert_eq!(unsafe { IsWindow(h) }, 0);
            "PASS DWM projection, minimize/restore curved bands and overlay teardown on private desktop"
        } else {
            "SKIP DWM projection unavailable on private desktop"
        };
        let report=format!(
            "PASS ten Dock effects, island, bounded GIF, desktop pet drag, 202 transition positions\n\
             PASS island edge geometry, monitor offsets, reversal, reduced motion, hover and shoulders at 5 scales\n\
             PASS pet sticky target, drag track, parked GIF frame resume and vector playback pause\n\
             PASS three concurrent projection slots, per-source replacement, pixel quota and burst coalescing\n\
             PASS synthetic WinEvent filters, controls, deduplication, timestamp rollover, minimized placement\n\
             PASS new process selection, per-monitor fallback, rounded handoff and parameter ranges\n\
             {result}\n"
        );
        std::fs::write(base.join("motion.txt"), report).unwrap();
        self.expanded = was_open;
        self.layout();
    }
}
