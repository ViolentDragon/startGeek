//! One coalescing animation timer for all surfaces. At rest the only timer
//! that can remain is the mascot's own frame deadline while it is visible.
use super::*;
use crate::motion::{qige_hover, qige_step, Spring, Target};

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
    fn SystemParametersInfoW(action: u32, param: u32, value: &mut i32, flags: u32) -> i32;
    fn SetGraphicsMode(dc: H, mode: i32) -> i32;
    fn SetWorldTransform(dc: H, matrix: *const f32) -> i32;
    fn GdipRotateWorldTransform(g: H, degrees: f32, order: i32) -> i32;
    fn GdipTranslateWorldTransform(g: H, x: f32, y: f32, order: i32) -> i32;
    fn GdipResetWorldTransform(g: H) -> i32;
    fn CreateCompatibleDC(dc: H) -> H;
    fn CreateCompatibleBitmap(dc: H, w: i32, h: i32) -> H;
    fn DeleteDC(dc: H) -> i32;
    fn BitBlt(dc: H, x: i32, y: i32, w: i32, h: i32, src: H, sx: i32, sy: i32, op: u32) -> i32;
    fn GdiAlphaBlend(
        dst: H,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        src: H,
        sx: i32,
        sy: i32,
        sw: i32,
        sh: i32,
        blend: u32,
    ) -> i32;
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
        GdipTranslateWorldTransform(c.g, cx, cy, 0);
        GdipRotateWorldTransform(c.g, degrees, 0);
        GdipTranslateWorldTransform(c.g, -cx, -cy, 0);
        paint();
        GdipResetWorldTransform(c.g);
        SetWorldTransform(c.dc, [1., 0., 0., 1., 0., 0.].as_ptr());
        SetGraphicsMode(c.dc, mode);
    }
}
pub(super) fn reflection(c: &Canvas, r: Rect, settings: &Value) {
    if !settings.flag("ShowReflection") {
        return;
    }
    let strength = match settings.num("ReflectionOpacity", 50) {
        0 => 50,
        n => n.clamp(10, 80),
    };
    let length = match settings.num("ReflectionLength", 24) {
        0 => 24,
        n => n.clamp(10, 30),
    };
    let r = r.scaled(c.dpi);
    let h = (r.h() * length / 100).min(scale(c.h, c.dpi) - r.bottom - 1);
    let source = (r.h() * 55 / 100).max(1);
    if h < 1 || r.w() <= 0 {
        return;
    }
    // Read the already painted art, excluding the later badges and lights.
    unsafe {
        let scratch = CreateCompatibleDC(c.dc);
        if scratch == 0 {
            return;
        }
        let bmp = CreateCompatibleBitmap(c.dc, r.w(), source);
        if bmp != 0 {
            let old = SelectObject(scratch, bmp);
            if BitBlt(scratch, 0, 0, r.w(), source, c.dc, r.x, r.bottom - source, 0xcc0020) != 0 {
                for i in 0..h {
                    let alpha = (strength * 255 * (h - i) / (h * 100)) as u32;
                    GdiAlphaBlend(
                        c.dc,
                        r.x,
                        r.bottom + 1 + i,
                        r.w(),
                        1,
                        scratch,
                        0,
                        source - 1 - i * source / h,
                        r.w(),
                        1,
                        alpha << 16,
                    );
                }
            }
            SelectObject(scratch, old);
            DeleteObject(bmp);
        }
        DeleteDC(scratch);
    }
}

#[derive(Default)]
struct SpringPose {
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
struct Reveal {
    from: Rect,
    to: Rect,
    now: Rect,
    start: Instant,
}
fn ease(t: f32) -> f32 {
    1. - (1. - t.clamp(0., 1.)).powi(3)
}
impl Reveal {
    fn at(&mut self, time: Instant) -> bool {
        let t = time.saturating_duration_since(self.start).as_secs_f32() / 0.19;
        let interpolate = |a, b| a + scale(b - a, ease(t));
        let (a, b) = (self.from, self.to);
        self.now = rect(
            interpolate(a.x, b.x),
            interpolate(a.y, b.y),
            interpolate(a.w(), b.w()),
            interpolate(a.h(), b.h()),
        );
        t < 1.
    }
}
// DWM supplies live projections. We never copy other application pixels into
// the process or install a global hook. A click creates one input-transparent
// overlay and releases its projections at the end of this transition.
#[repr(C)]
struct Projection {
    flags: u32,
    dest: Rect,
    src: Rect,
    opacity: u8,
    visible: i32,
    client_only: i32,
}
extern "system" {
    fn DwmRegisterThumbnail(dst: H, src: H, id: &mut H) -> i32;
    fn DwmQueryThumbnailSourceSize(id: H, size: &mut Point) -> i32;
    fn DwmUpdateThumbnailProperties(id: H, data: &Projection) -> i32;
    fn DwmUnregisterThumbnail(id: H) -> i32;
    fn CreateRectRgn(x: i32, y: i32, right: i32, bottom: i32) -> H;
    fn CombineRgn(r: H, a: H, b: H, mode: i32) -> i32;
}
const BANDS: i32 = 14;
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
fn duration(dock: &Value) -> i32 {
    match dock.num("AnimationDuration", 400) {
        0 => 400,
        n => n.clamp(50, 2000),
    }
}
struct Transition {
    overlay: H,
    source: H,
    images: [H; BANDS as usize],
    extent: Point,
    window: Rect,
    icon: Rect,
    restore: bool,
    start: Instant,
    seconds: f32,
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
    fn begin(source: H, icon: Rect, restore: bool, ms: i32) -> Option<Self> {
        let window = bounds(source);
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
        if t >= 1. || unsafe { IsWindow(self.source) } == 0 {
            return false;
        }
        let phase = if self.restore { 1. - t } else { t };
        unsafe {
            let area = CreateRectRgn(0, 0, 0, 0);
            if area == 0 {
                return false;
            }
            for j in 0..BANDS {
                let y = j * self.extent.y / BANDS;
                let src = Rect { x: 0, y, right: self.extent.x, bottom: (j + 1) * self.extent.y / BANDS };
                let dest = band(self.window, self.icon, phase, j);
                let data = Projection { flags: 0x1f, dest, src, opacity: 255, visible: 1, client_only: 0 };
                let clip = CreateRectRgn(dest.x, dest.y, dest.right, dest.bottom);
                if clip == 0 {
                    DeleteObject(area);
                    return false;
                }
                let ok = CombineRgn(area, area, clip, 2) != 0;
                DeleteObject(clip);
                if !ok || DwmUpdateThumbnailProperties(self.images[j as usize], &data) < 0 {
                    DeleteObject(area);
                    return false;
                }
            }
            if SetWindowRgn(self.overlay, area, 0) == 0 {
                DeleteObject(area);
                return false;
            }
            SetLayeredWindowAttributes(self.overlay, 0, (255. * (1. - phase.powi(5))) as u8, 2) != 0
        }
    }
}

#[derive(Default)]
pub(super) struct Animation {
    transition: Option<Transition>,
    checked: bool,
    os_reduced: bool,
    pub(super) reduced: bool,
    poses: Vec<SpringPose>,
    pending: Option<Instant>,
    bounce: Option<(usize, Instant)>,
    pointer: Option<i32>,
    tracking: bool,
    style: usize,
    island: Option<Rect>,
    reveal: Option<Reveal>,
    panel: Option<Instant>,
    timer: u32,
}
impl Animation {
    pub(super) fn dock_pose(&self, j: usize, b: Rect, reflection: bool) -> (Rect, f32) {
        let base = (b.w() - 12).max(8);
        let mut n = base;
        let (mut dx, mut dy, mut a) = (0, 0, 0.);
        if let Some(p) = self.poses.get(j) {
            n = scale(base, p.zoom.value as f32);
            dx = p.x.value.round() as i32;
            dy = p.y.value.round() as i32;
            a = p.angle.value as f32;
        }
        if let Some((id, start)) = self.bounce {
            if j == id {
                let t = (start.elapsed().as_secs_f32() / 0.5).min(1.);
                dy -= scale(13, (t * std::f32::consts::TAU).sin().abs() * (1. - t));
            }
        }
        let mid = b.y + b.h() / 2 - if reflection { 4 } else { 1 };
        let y = (mid - n / 2 + dy - (n - base) / 6).max(2);
        let size = n.min(b.bottom - y + 2);
        (rect(b.x + (b.w() - size) / 2 + dx, y, size, size), a)
    }
    pub(super) fn decoration(&self, c: &Canvas, b: Rect, hot: bool) {
        if !hot {
            return;
        }
        let x = self.pointer.unwrap_or(b.x + b.w() / 2);
        match self.style {
            2 => {
                c.box_at(b.inset(-2), 19, 0xf1f7ff, 0xffffff);
            }
            4 => {
                c.fill(b.inset(-3), 20, 0x91bfff);
                c.fill(b.inset(1), 16, 0xc0daff);
            }
            5 => {
                for i in (1..=5).rev() {
                    let r = b.w() * i / 7;
                    c.tint(rect(x - r, b.y + b.h() / 2 - r, 2 * r, 2 * r), r, 0xffffff, 53);
                }
            }
            6 => {
                c.fill(rect(b.x + 6, b.bottom - 4, b.w() - 12, 3), 1, 0x4398e9);
            }
            7 => {
                c.fill(rect(b.x + 4, 0, b.w() - 8, b.bottom - 2), 9, 0x9ac2fb);
            }
            8 => {
                c.box_at(b, 26, 0xe5f0ff, 0x6597e8);
                c.fill(rect(x, b.y, 5, 5), 2, 0x296ad2);
            }
            9 => {
                c.box_at(b, 8, 0xbad6fb, 0x92b1d9);
                c.box_at(rect(b.x - 2, b.y - 4, b.w(), b.h()), 9, 0xf7faff, 0xffffff);
            }
            _ => c.fill(b, 12, 0xf7faff),
        }
    }
    fn active(&self) -> bool {
        self.pending.is_some()
            || self.reveal.is_some()
            || self.panel.is_some()
            || self.bounce.is_some()
            || self.transition.is_some()
    }
}
impl App {
    pub(super) fn animate_task(&mut self, index: usize, window: H, restore: bool) {
        let dock = self.root.cfg().get("Dock");
        if self.testing
            || self.alongside
            || self.animation.reduced
            || dock.flag("DisableGenie")
            || restore && dock.flag("DisableOpenAnimation")
        {
            return;
        }
        let Some(task) = self.tasks.get(index) else {
            return;
        };
        let i = if self.on_bar() { BAR } else { DOCK };
        let h = self.windows[i];
        if !visible(h) {
            return;
        }
        let Some(&(slot, _)) = self.hits[i].iter().find(|(_, action)| match *action {
            A::Task(idx) => idx == index,
            A::Pin(pin) => self
                .root
                .pins()
                .get(pin)
                .is_some_and(|item| self.worker.target(item.string()).eq_ignore_ascii_case(&task.path)),
            _ => false,
        }) else {
            return;
        };
        let a = bounds(h);
        let b = slot.inset(if i == DOCK { 6 } else { 4 }).scaled(self.dpi);
        let icon = rect(a.x + b.x, a.y + b.y, b.w(), b.h());
        self.animation.transition = Transition::begin(window, icon, restore, duration(dock));
        self.schedule();
    }
    pub(super) fn motion_name(&self) -> &'static str {
        let d = self.root.cfg().get("Dock");
        if d.flag("DisableMagnification") {
            "关闭"
        } else {
            STYLES[d.num("HoverStyle", 0).clamp(0, 9) as usize]
        }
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
            (12, "DisableOpenAnimation", "打开动效", true),
            (13, "ShowReflection", "图标倒影", false),
            (14, "ReduceMotion", "减少动画", false),
            (15, "DisableGenie", "窗口神灯动画", true),
        ] {
            menu_items.push((i, format!("{}{}", if dock.flag(key) != invert { "✓  " } else { "" }, caption)));
        }
        menu_items.push((0, String::new()));
        for (i, ms) in [180, 400, 650].into_iter().enumerate() {
            menu_items.push((
                16 + i as u32,
                format!("{}神灯时长  {ms} 毫秒", if ms == duration(dock) { "✓  " } else { "" }),
            ));
        }
        let owner = self.windows[if self.backup.is_some() { PREFS } else { DOCK }];
        let result = menu(owner, &menu_items);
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
            _ => return,
        }
        if self.backup.is_none() {
            self.persist();
        }
        self.layout();
    }
    fn schedule(&mut self) {
        let interval = if self.animation.active() { 16 } else { self.pet.interval().unwrap_or(0) };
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
                a.transition = None;
                a.pending = None;
                a.bounce = None;
                a.poses.clear();
                if let Some(reveal) = a.reveal.take() {
                    position(self.windows[ISLAND], reveal.to, scale(18, self.dpi), true);
                }
                if a.panel.take().is_some() {
                    let h = self.windows[PANEL];
                    SetWindowLongW(h, -20, GetWindowLongW(h, -20) & !WS_EX_LAYERED);
                    redraw(h);
                }
            }
        }
    }
    fn retarget(&mut self, x: Option<i32>) {
        let pitch = self.pitch();
        let width = scale(client(self.windows[DOCK]).w(), 1. / self.dpi);
        let count = ((width - 15) / pitch).max(0) as usize;
        let d = self.root.cfg().get("Dock");
        let anim = &mut self.animation;
        let enabled = !d.flag("DisableMagnification");
        anim.style = if enabled { d.num("HoverStyle", 0).clamp(0, 9) as usize } else { 0 };
        anim.pointer = if enabled { x } else { None };
        anim.poses.resize_with(count, SpringPose::new);
        if !enabled {
            for item in &mut anim.poses {
                *item = SpringPose::new();
            }
            anim.pending = None;
            return;
        }
        for (j, item) in anim.poses.iter_mut().enumerate() {
            let center = 8. + (j as f64 + 0.5) * pitch as f64;
            let distance = anim.pointer.map_or(3., |v| (center - v as f64) / pitch as f64);
            qige_hover(
                anim.style as i32,
                distance,
                1,
                0.,
                width as f64,
                center,
                (pitch - 12) as f64,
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
            anim.pending = None;
            redraw(self.windows[DOCK]);
        } else if anim.pending.is_none() {
            anim.pending = Some(Instant::now());
        }
        self.schedule();
    }
    fn frame(&mut self) {
        let now = Instant::now();
        let anim = &mut self.animation;
        if anim.transition.as_ref().is_some_and(|t| !t.render(now)) {
            anim.transition = None;
        }
        if let Some(start) = anim.panel {
            let t = now.saturating_duration_since(start).as_secs_f32() / 0.14;
            let h = self.windows[PANEL];
            unsafe {
                if t >= 1. || !visible(h) {
                    SetLayeredWindowAttributes(h, 0, 255, 2);
                    SetWindowLongW(h, -20, GetWindowLongW(h, -20) & !WS_EX_LAYERED);
                    redraw(h);
                    anim.panel = None;
                } else {
                    SetLayeredWindowAttributes(h, 0, (126. + 129. * ease(t)) as u8, 2);
                }
            }
        }
        if let Some(tween) = &mut anim.reveal {
            let more = tween.at(now);
            position(self.windows[ISLAND], tween.now, scale(18, self.dpi), true);
            redraw(self.windows[ISLAND]);
            if !more {
                anim.reveal = None;
            }
        }
        if let Some((_, from)) = anim.bounce {
            if now.saturating_duration_since(from).as_millis() >= 500 {
                anim.bounce = None;
            }
            redraw(self.windows[DOCK]);
        }
        if let Some(prev) = anim.pending {
            let dt = now.saturating_duration_since(prev).as_secs_f64().min(0.05);
            let mut active = false;
            for item in &mut anim.poses {
                active |= item.update(dt);
            }
            anim.pending = active.then_some(now);
            redraw(self.windows[DOCK]);
        }
        if self.pet.tick(now) {
            let h = self.windows[if self.root.cfg().flag("RustPet") { PET } else { ISLAND }];
            if visible(h) {
                redraw(h);
            }
        }
        self.schedule();
    }
    pub(super) fn sync_animation(&mut self) {
        if !self.animation.checked {
            let mut enabled = 1;
            if !self.testing {
                unsafe {
                    SystemParametersInfoW(0x1042, 0, &mut enabled, 0);
                }
            }
            self.animation.os_reduced = enabled == 0;
            self.animation.checked = true;
        }
        let reduced =
            self.testing || self.animation.os_reduced || self.root.cfg().get("Dock").flag("ReduceMotion");
        self.animation.reduced = reduced;
        if reduced || self.alongside || self.root.cfg().get("Dock").flag("DisableGenie") {
            self.animation.transition = None;
        }
        self.pet_sync(!reduced);
        let h = self.windows[ISLAND];
        if visible(h) {
            let target = bounds(h);
            let previous = self.animation.island.replace(target);
            if reduced || self.pet.pressed() {
                self.animation.reveal = None;
            } else if let Some(from) = previous {
                if (from.w(), from.h()) != (target.w(), target.h()) {
                    let start = self.animation.reveal.as_ref().map_or(from, |t| t.now);
                    self.animation.reveal =
                        Some(Reveal { from: start, to: target, now: start, start: Instant::now() });
                } else if from != target {
                    self.animation.reveal = None;
                }
                if let Some(reveal) = &self.animation.reveal {
                    position(h, reveal.now, scale(18, self.dpi), true);
                }
            }
        } else {
            self.animation.island = None;
            self.animation.reveal = None;
        }
        if !visible(self.windows[DOCK]) {
            self.animation.pending = None;
            self.animation.pointer = None;
            self.animation.bounce = None;
            self.animation.poses.clear();
        } else if self.animation.pointer.is_some() || self.animation.pending.is_some() {
            self.retarget(self.animation.pointer);
        }
        self.schedule();
    }
    pub(super) fn animate_panel(&mut self) {
        if self.testing || self.animation.reduced || self.root.cfg().get("Dock").flag("DisableOpenAnimation")
        {
            return;
        }
        let h = self.windows[PANEL];
        unsafe {
            let style = GetWindowLongW(h, -20);
            if style & WS_EX_LAYERED != 0 {
                return;
            }
            SetWindowLongW(h, -20, style | WS_EX_LAYERED);
            if SetLayeredWindowAttributes(h, 0, 126, 2) == 0 {
                SetWindowLongW(h, -20, style);
                return;
            }
        }
        self.animation.panel = Some(Instant::now());
        self.schedule();
    }
    pub(super) fn animate_event(&mut self, i: usize, m: &Msg, p: Point) -> bool {
        if self.animation.transition.is_some() && matches!(m.id, 0x201 | 0x205 | 0x312 | 0x8119) {
            self.animation.transition = None;
            self.schedule();
        }
        if m.id == 0x113 && i == PANEL {
            if m.w == FRAME {
                self.frame();
                return true;
            }
            if self.pet.pressed() {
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
            match m.id {
                0x200 if self.animation.pointer != Some(p.x) => self.retarget(Some(p.x)),
                0x2a3 => {
                    self.animation.tracking = false;
                    self.hover[i] = A::None;
                    self.retarget(None);
                    redraw(m.hwnd);
                }
                0x202
                    if !self.animation.reduced
                        && !self.root.cfg().get("Dock").flag("DisableOpenAnimation") =>
                {
                    if let Some((DOCK, action, from)) = self.drag {
                        if action == self.hit(i, p)
                            && action != A::None
                            && (from.x - p.x).abs() + (from.y - p.y).abs() <= 6
                        {
                            self.animation.bounce =
                                Some((((p.x - 8) / self.pitch()).max(0) as usize, Instant::now()));
                            self.schedule();
                        }
                    }
                }
                _ => {}
            }
        } else if matches!(m.id, 0x200 | 0x201 | 0x202 | 0x215 | 0x2a3) {
            self.pet_event(i, m.id, p);
            if m.id == 0x2a3 {
                self.hover[i] = A::None;
                redraw(m.hwnd);
            }
            self.schedule();
        }
        false
    }
    #[cfg(native_test)]
    pub(super) fn test_animation(&mut self, base: &Path) {
        assert!(self.testing);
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
        let start = Instant::now();
        let from = rect(204, 0, 152, 12);
        let to = rect(90, 0, 380, 222);
        let mut reveal = Reveal { from, to, now: from, start };
        assert!(reveal.at(start + Duration::from_millis(70)));
        assert!(reveal.now.w() > 152 && reveal.now.w() < 380 && reveal.now.y == 0);
        assert!(!reveal.at(start + Duration::from_millis(200)));
        assert_eq!(reveal.now, to);
        let window = rect(-900, -60, 1024, 839);
        for icon in [rect(-12, 950, 34, 34), rect(-1083, -170, 32, 25)] {
            for pct in 0..=100 {
                let phase = pct as f32 / 100.;
                let rows: Vec<_> = (0..BANDS).map(|j| band(window, icon, phase, j)).collect();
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
        let result = if let Some(transition) = Transition::begin(source, target, false, 400) {
            for ms in [16, 80, 160, 300, 390] {
                assert!(transition.render(transition.start + Duration::from_millis(ms)));
            }
            assert!(!transition.render(transition.start + Duration::from_millis(401)));
            let h = transition.overlay;
            drop(transition);
            assert_eq!(unsafe { IsWindow(h) }, 0);
            "PASS DWM projection, curved bands and overlay teardown on private desktop"
        } else {
            "SKIP DWM projection unavailable on private desktop"
        };
        std::fs::write(base.join("motion.txt"),format!("PASS ten Dock effects, island, bounded GIF, desktop pet drag, 202 transition positions\n{result}\n")).unwrap();
        self.expanded = was_open;
        self.layout();
    }
}
