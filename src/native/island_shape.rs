//! The native window occupies the full animation envelope. Its region and
//! outline move together, so controls stay at native size and remain aligned
//! with their pointer targets throughout the opening reveal.
use super::*;
use std::time::Duration;
#[path = "../desktop.rs"]
mod geometry;

const LEFT: i32 = 0;
const TOP: i32 = 1;
const RIGHT: i32 = 2;
const BOTTOM: i32 = 3;
const SHOULDER: i32 = 12;

#[repr(C)]
#[derive(Default)]
struct Display {
    size: u32,
    bounds: Rect,
    work: Rect,
    flags: u32,
    device: [u16; 32],
}
struct Search<'a> {
    name: &'a str,
    found: Option<Display>,
}
extern "system" {
    fn EnumDisplayMonitors(
        dc: H,
        clip: H,
        callback: unsafe extern "system" fn(H, H, H, H) -> i32,
        data: H,
    ) -> i32;
    fn MonitorFromPoint(point: Point, flags: u32) -> H;
    fn GetMonitorInfoW(monitor: H, display: &mut Display) -> i32;
    fn CreatePolygonRgn(points: *const Point, count: i32, mode: i32) -> H;
    fn GdipCreateLineBrushFromRectI(
        rect: *const i32,
        top: u32,
        bottom: u32,
        mode: i32,
        wrap: i32,
        brush: &mut H,
    ) -> i32;
    fn GdipSetLinePresetBlend(brush: H, colors: *const u32, positions: *const f32, count: i32) -> i32;
    fn GdipFillPolygonI(g: H, brush: H, points: *const Point, count: i32, mode: i32) -> i32;
    fn GdipSetCompositingMode(g: H, mode: i32) -> i32;
    fn GdipDeleteBrush(brush: H) -> i32;
}

fn display(h: H) -> Option<Display> {
    let mut d = Display { size: std::mem::size_of::<Display>() as u32, ..Display::default() };
    (h != 0 && unsafe { GetMonitorInfoW(h, &mut d) } != 0).then_some(d)
}
unsafe extern "system" fn find_monitor(h: H, _dc: H, _r: H, data: H) -> i32 {
    let s = &mut *(data as *mut Search);
    if let Some(d) = display(h) {
        if string(&d.device).eq_ignore_ascii_case(s.name) {
            s.found = Some(d);
            return 0;
        }
    }
    1
}
fn by_name(name: &str) -> Option<Display> {
    if name.is_empty() {
        return None;
    }
    let mut s = Search { name, found: None };
    unsafe {
        EnumDisplayMonitors(0, 0, find_monitor, &mut s as *mut _ as H);
    }
    s.found
}

#[derive(Clone, Copy, Debug, PartialEq)]
struct Anchor {
    side: i32,
    along: f64,
}
impl Default for Anchor {
    fn default() -> Self {
        Self { side: -1, along: 0.5 }
    }
}
impl Anchor {
    fn read(v: &Value) -> Self {
        let side = v.num("Side", -1);
        let along = match v.get("Along") {
            Value::Int(n) => *n as f64,
            Value::Real(s) => s.parse().unwrap_or(-1.),
            _ => -1.,
        };
        if (LEFT..=BOTTOM).contains(&side) && (0.0..=1.).contains(&along) {
            Self { side, along }
        } else {
            Self::default()
        }
    }
    fn write(self, monitor: String) -> Value {
        let mut v = Value::Nil;
        v.set("Side", self.side);
        v.set("Along", Value::Real(format!("{:.9}", self.along)));
        v.set("Monitor", monitor);
        v
    }
    fn drop_at(area: Rect, point: Point, panel: Rect) -> Self {
        let side = geometry::qige_edge(
            (point.x - area.x) as f64,
            (point.y - area.y) as f64,
            (area.right - point.x) as f64,
            (area.bottom - point.y) as f64,
        );
        let (offset, space) = if matches!(side, LEFT | RIGHT) {
            (panel.y - area.y, area.h() - panel.h())
        } else {
            (panel.x - area.x, area.w() - panel.w())
        };
        Self { side, along: if space <= 0 { 0.5 } else { (offset as f64 / space as f64).clamp(0., 1.) } }
    }
    fn locate(self, area: Rect, w: i32, h: i32) -> Rect {
        let (w, h) = (w.min(area.w()).max(1), h.min(area.h()).max(1));
        let (mut x, mut y) = (0., 0.);
        geometry::qige_anchor(
            if self.side < 0 { TOP } else { self.side },
            self.along,
            (area.w() - w) as f64,
            (area.h() - h) as f64,
            &mut x,
            &mut y,
        );
        rect(area.x + x.round() as i32, area.y + y.round() as i32, w, h)
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
struct Frame {
    anchor: Anchor,
    area: Rect,
    rect: Rect,
    open: bool,
    parked: bool,
    side: i32,
    dpi: f32,
}
impl Frame {
    fn new(
        mut area: Rect,
        anchor: Anchor,
        pinned: bool,
        open: bool,
        dpi: f32,
        width: i32,
        height: i32,
    ) -> Self {
        let parked = !pinned && !open;
        let side = if anchor.side >= 0 {
            anchor.side
        } else if pinned {
            -1
        } else {
            TOP
        };
        let shoulder = if open && matches!(side, TOP | BOTTOM) { SHOULDER } else { 0 };
        let (w, h) = if parked {
            if matches!(side, LEFT | RIGHT) {
                (6, 76)
            } else {
                (260, 6)
            }
        } else if !open {
            (width, 48)
        } else {
            // With all cards disabled, the title alone is shorter than a
            // vertical edge tab. Keep both ends of the old target covered.
            let min_h = if !pinned && matches!(side, LEFT | RIGHT) { 76 } else { 48 };
            (width + 2 * shoulder, height.max(min_h))
        };
        if side < 0 {
            area.y += scale(8, dpi);
        }
        let rect = anchor.locate(area, scale(w, dpi), scale(h, dpi));
        Self { anchor, area, rect, open, parked, side, dpi }
    }
    fn shoulder(self) -> i32 {
        if self.open && matches!(self.side, TOP | BOTTOM) {
            SHOULDER
        } else {
            0
        }
    }
    fn radius(self) -> i32 {
        if !self.open {
            24
        } else if self.side < 0 {
            30
        } else {
            28
        }
    }
    // IslandGlass.UpdateMaterial samples only the fully tinted body. The
    // attached edge has no inset. Both shoulders stay outside the blur.
    fn material(self) -> (Rect, i32) {
        let trim = if self.open { 3 } else { 2 };
        let inset = |side| scale(if self.side == side { 0 } else { trim }, self.dpi);
        let shoulder = scale(self.shoulder(), self.dpi);
        let mut b = self.rect;
        b.x += shoulder + inset(LEFT);
        b.y += inset(TOP);
        b.right -= shoulder + inset(RIGHT);
        b.bottom -= inset(BOTTOM);
        (b, scale(self.radius() - trim, self.dpi))
    }
    fn body(self, host: Rect) -> Rect {
        let b = relative(self.rect, host).scaled(1. / self.dpi);
        let gap = self.shoulder();
        rect(b.x + gap, b.y, b.w() - gap * 2, b.h())
    }
}

fn relative(b: Rect, host: Rect) -> Rect {
    rect(b.x - host.x, b.y - host.y, b.w(), b.h())
}
#[cfg(native_test)]
fn union(a: Rect, b: Rect) -> Rect {
    Rect { x: a.x.min(b.x), y: a.y.min(b.y), right: a.right.max(b.right), bottom: a.bottom.max(b.bottom) }
}

#[derive(Clone, Copy)]
struct Tween {
    from: Rect,
    to: Rect,
    start: Instant,
    seconds: f32,
}
impl Tween {
    fn sample(self, time: Instant) -> (Rect, bool) {
        let phase = time.saturating_duration_since(self.start).as_secs_f32() / self.seconds;
        if phase >= 1. {
            return (self.to, false);
        }
        let blend = |a, b| a + scale(b - a, ease(phase));
        let (a, b) = (self.from, self.to);
        (
            Rect {
                x: blend(a.x, b.x),
                y: blend(a.y, b.y),
                right: blend(a.right, b.right),
                bottom: blend(a.bottom, b.bottom),
            },
            true,
        )
    }
}

#[derive(Clone, Copy)]
struct Drag {
    grab: Point,
    start: Point,
    original: Rect,
    anchor: Option<Anchor>,
}
#[derive(Default)]
pub(super) struct Island {
    glass: preferences::dock_editor::plate::Backdrop,
    target: Option<Frame>,
    content: Option<Frame>,
    host: Rect,
    now: Rect,
    tween: Option<Tween>,
    swing: Option<(Action, Instant)>,
    drag: Option<Drag>,
}
impl Island {
    pub(super) fn active(&self) -> bool {
        self.tween.is_some() || self.swing.is_some()
    }
    pub(super) fn dragging(&self) -> bool {
        self.drag.is_some()
    }
    fn aim(&mut self, target: Frame, animated: bool, time: Instant) {
        let previous = self.target.replace(target);
        if previous == Some(target) && animated {
            return;
        }
        let can_move = previous.is_some_and(|p| {
            p.anchor == target.anchor && p.area == target.area && p.dpi == target.dpi && p.side == target.side
        });
        let current = self.now;
        // IslandGlass.SetState records revealFrom only on a closed -> open
        // transition. DesktopIsland already delayed collapse by 230 ms.
        if animated
            && can_move
            && target.open
            && previous.is_some_and(|p| !p.open)
            && current.h() > 0
            && current.h() < target.rect.h()
        {
            self.content = Some(target);
            self.host = target.rect;
            self.tween = Some(Tween { from: current, to: target.rect, start: time, seconds: 0.205 });
        } else {
            self.settle();
        }
    }
    fn settle(&mut self) {
        self.tween = None;
        self.content = self.target;
        if let Some(frame) = self.target {
            self.now = frame.rect;
            self.host = frame.rect;
        }
    }
    fn sampled(&mut self, time: Instant) -> bool {
        let Some(t) = self.tween else {
            return false;
        };
        let (next, more) = t.sample(time);
        if !more {
            self.settle();
            return true;
        }
        if self.now == next {
            return false;
        }
        self.now = next;
        true
    }
    fn place(&self, h: H) {
        if self.content.is_none() {
            return;
        }
        if bounds(h) != self.host {
            unsafe {
                SetWindowPos(h, -1, self.host.x, self.host.y, self.host.w(), self.host.h(), 0x10);
            }
        }
        self.mask(h);
    }
    pub(super) fn snap(&mut self, h: H) {
        self.swing = None;
        self.settle();
        self.place(h);
        redraw(h);
    }
    pub(super) fn tick(&mut self, h: H, now: Instant) {
        let mut update = self.sampled(now);
        if update {
            self.place(h);
        }
        if let Some((_, start)) = self.swing {
            update = true;
            if now.saturating_duration_since(start) >= Duration::from_millis(380) {
                self.swing = None;
            }
        }
        if update {
            redraw(h);
        }
    }
}

const ARC: usize = 9;
struct Contour {
    points: [Point; 4 * (ARC + 1)],
    count: usize,
}
impl Contour {
    fn add(&mut self, x: i32, y: i32) {
        self.points[self.count] = Point { x, y };
        self.count += 1;
    }
    fn arc(&mut self, x: i32, y: i32, r: i32, from: f32, to: f32) {
        if r <= 0 {
            self.add(x, y);
            return;
        }
        for k in 0..=ARC {
            let angle = (from + (to - from) * (k as f32 / ARC as f32)).to_radians();
            let (sin, cos) = angle.sin_cos();
            self.add(x + scale(r, cos), y + scale(r, sin));
        }
    }
    fn shape(frame: Frame, b: Rect, inset: i32) -> Self {
        let mut out = Self { points: [Point::default(); 4 * (ARC + 1)], count: 0 };
        let mut side = frame.side;
        let flip = side == BOTTOM;
        if flip {
            side = TOP;
        }
        let shoulder = scale(frame.shoulder(), frame.dpi).min(b.h() / 3).min(b.w() / 6);
        let radius = scale(frame.radius(), frame.dpi);
        let radius = radius.min((b.h() - shoulder) / 2).min((b.w() - 2 * shoulder) / 2);
        let d = inset.min(radius.saturating_sub(1).max(0));
        let r = radius - d;
        let right = b.right - shoulder;
        let left = b.x + shoulder;
        if shoulder > 0 {
            out.arc(b.right, b.y + shoulder, shoulder + d, -90., -180.);
            out.arc(right - radius, b.bottom - radius, r, 0., 90.);
            out.arc(left + radius, b.bottom - radius, r, 90., 180.);
            out.arc(b.x, b.y + shoulder, shoulder + d, 0., -90.);
        } else {
            match side {
                LEFT => out.add(left, b.y + d),
                TOP => out.add(left + d, b.y),
                _ => out.arc(left + radius, b.y + radius, r, 180., 270.),
            }
            match side {
                RIGHT => out.add(right, b.y + d),
                TOP => out.add(right - d, b.y),
                _ => out.arc(right - radius, b.y + radius, r, 270., 360.),
            }
            if side == RIGHT {
                out.add(right, b.bottom - d);
            } else {
                out.arc(right - radius, b.bottom - radius, r, 0., 90.);
            }
            if side == LEFT {
                out.add(left, b.bottom - d);
            } else {
                out.arc(left + radius, b.bottom - radius, r, 90., 180.);
            }
        }
        if flip {
            for p in &mut out.points[..out.count] {
                p.y = b.y + b.bottom - p.y;
            }
        }
        out
    }
}

impl Island {
    // SetWindowRgn clips both the window and its hit target, including GDI
    // text. We do not scale fonts, icons or their click rectangles.
    fn mask(&self, h: H) {
        let Some(frame) = self.content else {
            return;
        };
        unsafe {
            let b = relative(self.now, self.host);
            let region = if frame.parked {
                CreateRoundRectRgn(0, 0, b.w() + 1, b.h() + 1, 0, 0)
            } else {
                let outline = Contour::shape(frame, b, 0);
                CreatePolygonRgn(outline.points.as_ptr(), outline.count as i32, 1)
            };
            if region != 0 && SetWindowRgn(h, region, 0) == 0 {
                DeleteObject(region);
            }
        }
    }
    fn paint(&self, c: &Canvas, frame: Frame) {
        let b = relative(self.now, self.host);
        if b.w() < 1 || b.h() < 1 {
            return;
        }
        let depth = scale(if frame.open { 3 } else { 2 }, frame.dpi).min(b.w() / 3).min(b.h() / 3);
        let line = [b.x, b.y, b.w(), b.h()];
        let mut brush = 0;
        let stops = if self.glass.ready() {
            [0xd41f2e44u32, 0xd218263b, 0xdc0e192a]
        } else {
            [0xeb1d2b40u32, 0xea121d2d, 0xef0e1928]
        };
        unsafe {
            if GdipCreateLineBrushFromRectI(line.as_ptr(), stops[0], stops[2], 1, 1, &mut brush) != 0 {
                c.tint(b.scaled(1. / c.dpi), 0, 0x121d2d, 234);
                return;
            }
            // Cumulative alpha rather than multiple full translucent coats.
            // On small or low DPI surfaces equal physical insets are folded.
            GdipSetCompositingMode(c.graphics(), 1);
            let levels = [31u32, 77, 135, 186, 222, 242, 255];
            for i in 0..levels.len() {
                let d = (depth * i as i32 + 3) / 6;
                if i + 1 < levels.len() && (depth * (i as i32 + 1) + 3) / 6 == d {
                    continue;
                }
                let contour = Contour::shape(frame, b, d);
                let opacity = levels[i];
                let colors = stops.map(|color| {
                    let a = (color >> 24) * opacity / 255;
                    (color & 0xffffff) | (a << 24)
                });
                GdipSetLinePresetBlend(brush, colors.as_ptr(), [0., 0.5, 1.].as_ptr(), 3);
                GdipFillPolygonI(c.graphics(), brush, contour.points.as_ptr(), contour.count as i32, 1);
            }
            GdipSetCompositingMode(c.graphics(), 0);
            GdipDeleteBrush(brush);
        }
    }
}

fn angle(seconds: f32) -> f32 {
    if seconds < 0.12 {
        seconds * 100.
    } else if seconds < 0.25 {
        12. - 18. * (seconds - 0.12) / 0.13
    } else if seconds < 0.38 {
        -6. + 6. * (seconds - 0.25) / 0.13
    } else {
        0.
    }
}

impl App {
    pub(crate) fn island_contains(&self, p: Point) -> bool {
        let island = &self.animation.island;
        island.drag.is_some() || (island.target.is_some() && island.now.inside(p))
    }
    pub(crate) fn island_parked(&self) -> bool {
        self.animation.island.content.map_or(true, |f| f.parked)
    }
    pub(crate) fn island_open_body(&self) -> bool {
        self.animation.island.content.is_some_and(|f| f.open)
    }
    pub(crate) fn island_bottom(&self) -> bool {
        self.animation.island.content.is_some_and(|f| f.side == BOTTOM)
    }
    pub(crate) fn island_side(&self) -> i32 {
        Anchor::read(self.root.cfg().get("IslandPosition")).side
    }
    fn store_anchor(&mut self, anchor: Value) {
        self.animation.island.drag = None;
        self.animation.island.target = None;
        self.root.options().set("IslandPosition", anchor);
        if self.backup.is_none() && !self.testing {
            self.persist();
        }
        self.arrange_island();
    }
    pub(crate) fn reset_island_position(&mut self) {
        self.store_anchor(Value::Nil);
    }
    pub(crate) fn set_island_side(&mut self, side: i32) {
        if !(LEFT..=BOTTOM).contains(&side) {
            self.reset_island_position();
            return;
        }
        let previous = self.root.cfg().get("IslandPosition");
        let anchor = Anchor { side, along: Anchor::read(previous).along };
        self.store_anchor(anchor.write(previous.text("Monitor").to_owned()));
    }
    fn island_area(&self, primary: Rect, monitor: Option<&Display>) -> Rect {
        let mut area = monitor.map_or(primary, |d| d.work);
        if monitor.is_none_or(|d| d.flags & 1 != 0) {
            area = self.bar_avoid(primary);
        }
        area
    }
    fn island_width(expanded: bool, usb: bool) -> i32 {
        // Island.xaml widens the pinned header for the 44 DIP USB badge.
        // Keep it outside the centered 128 DIP clock/notification target.
        if expanded { 372 } else if usb { 346 } else { 260 }
    }
    pub(crate) fn island_layout(&mut self, area: Rect, height: i32) {
        let h = self.windows[ISLAND];
        if h == 0 {
            return;
        }
        let cfg = self.root.cfg();
        if cfg.flag("HideIsland") {
            if visible(h) {
                hide(h);
            }
            self.animation.island = Island::default();
            self.hits[ISLAND].clear();
            self.schedule();
            return;
        }
        if self.animation.island.drag.is_some() {
            return;
        }
        let spec = cfg.get("IslandPosition");
        let anchor = Anchor::read(spec);
        let display = if anchor.side < 0 { None } else { by_name(spec.text("Monitor")) };
        let mut area = self.island_area(area, display.as_ref());
        let pinned = cfg.flag("IslandAlwaysVisible");
        if !pinned && anchor.side < 0 && !cfg.flag("ShowTopBar") && !self.alongside {
            area = desktop();
        }
        let width = Self::island_width(self.expanded, self.drive_count() > 0);
        let frame = Frame::new(area, anchor, pinned, self.expanded, self.dpi, width, height);
        let shown = visible(h);
        let animated = shown
            && self.animation.checked
            && !self.testing
            && !self.animation.os_reduced
            && !cfg.get("Dock").flag("ReduceMotion")
            && !self.pet.pressed();
        if !shown {
            unsafe {
                SetWindowLongW(h, -20, GetWindowLongW(h, -20) | WS_EX_LAYERED);
            }
        }
        let island = &mut self.animation.island;
        let changed = island.target != Some(frame);
        if changed || !shown || !animated && island.tween.is_some() {
            if changed {
                island.swing = None;
                self.hits[ISLAND].clear();
                self.hover[ISLAND] = A::None;
            }
            island.aim(frame, animated, Instant::now());
            island.place(h);
        }
        if !shown {
            show(h, false);
        }
        redraw(h);
        self.schedule();
    }
    pub(crate) fn island_surface(&mut self, c: &Canvas) -> Option<Rect> {
        let shape = &mut self.animation.island;
        let frame = shape.content?;
        if self.shell_ready && !self.testing && !frame.parked && shape.tween.is_none() && shape.drag.is_none()
        {
            let (b, r) = frame.material();
            shape.glass.island(self.windows[ISLAND], b, r, frame.side);
        } else if shape.tween.is_some() || shape.drag.is_some() {
            shape.glass.conceal();
        } else {
            shape.glass = Default::default();
        }
        if frame.parked {
            let vertical = matches!(frame.side, LEFT | RIGHT);
            // Keep the whole six-pixel target interactive, including the
            // almost invisible pixels between the arc and its bounding box.
            c.tint(rect(0, 0, c.w, c.h), 0, 0x101721, 1);
            let arc = match frame.side {
                LEFT => rect(-42, 2, 46, c.h - 4),
                RIGHT => rect(c.w - 4, 2, 46, c.h - 4),
                BOTTOM => rect(2, c.h - 4, c.w - 4, 46),
                _ => rect(2, -42, c.w - 4, 46),
            };
            c.tint(arc, 23, 0x101b2a, 228);
            if self.drive_count() > 0 {
                let marker = match frame.side {
                    LEFT => rect(1, c.h - 32, 3, 9),
                    RIGHT => rect(c.w - 4, 23, 3, 9),
                    BOTTOM => rect(24, c.h - 4, 9, 3),
                    _ => rect(24, 1, 9, 3),
                };
                c.fill(marker, 2, 0x84e9c2);
            }
            if self.unread() > 0 {
                let (x, y) = if vertical {
                    (1, if frame.side == LEFT { 23 } else { c.h - 27 })
                } else {
                    (c.w - 29, if frame.side == TOP { 0 } else { c.h - 4 })
                };
                c.fill(rect(x, y, 4, 4), 2, 0xff605f);
            }
            return None;
        }
        shape.paint(c, frame);
        let body = frame.body(shape.host);
        if let Some(choice) = shape.drag.as_ref().and_then(|d| d.anchor) {
            let b = match choice.side {
                LEFT => rect(body.x + 3, body.y + (body.h() - 36) / 2, 3, 36),
                RIGHT => rect(body.right - 6, body.y + (body.h() - 36) / 2, 3, 36),
                BOTTOM => rect(body.x + (body.w() - 48) / 2, body.bottom - 6, 48, 3),
                _ => rect(body.x + (body.w() - 48) / 2, body.y + 3, 48, 3),
            };
            c.fill(b, 2, 0x84e9c2);
        }
        Some(body)
    }
    pub(crate) fn island_glyph(
        &self,
        c: &Canvas,
        b: Rect,
        action: Action,
        glyph: u32,
        size: i32,
        color: u32,
    ) {
        let degrees = self
            .animation
            .island
            .swing
            .filter(|(a, _)| *a == action)
            .map_or(0., |(_, start)| angle(start.elapsed().as_secs_f32()));
        rotate(c, b, degrees, || c.glyph(b, glyph, size, color));
    }

    pub(super) fn island_pointer(&mut self, id: u32, p: Point) -> bool {
        let h = self.windows[ISLAND];
        if id == 0x2a3 {
            self.animation.island.swing = None;
            return false;
        }
        if id == 0x215 {
            if let Some(drag) = self.animation.island.drag.take() {
                self.drag = None;
                if drag.anchor.is_some() {
                    self.animation.island = Island::default();
                    self.arrange_island();
                }
            }
            return false;
        }
        let hit = self.hit(ISLAND, p);
        if id == 0x200
            && self.hover[ISLAND] != hit
            && !self.animation.reduced
            && !self.pet.pressed()
            && !self.animation.island.dragging()
        {
            let icon = matches!(
                hit,
                A::Inbox(0) | A::Island(5) | A::Media(0) | A::Phone(0) | A::Panel | A::NewTodo | A::Page(2)
            );
            self.animation.island.swing = icon.then_some((hit, Instant::now()));
        }
        let host = self.animation.island.host;
        let grab = Point { x: scale(p.x, self.dpi), y: scale(p.y, self.dpi) };
        let point = Point { x: host.x + grab.x, y: host.y + grab.y };
        // The shared dispatcher owns capture and handles an ordinary clock
        // click. Buttons, the editor and the pet have their own gestures.
        if id == 0x201 && matches!(hit, A::None | A::Widget(2)) && self.animation.island.content.is_some() {
            if self.animation.island.tween.is_some() {
                self.animation.island.snap(h);
            }
            let original = self.animation.island.host;
            let grab = Point { x: point.x - original.x, y: point.y - original.y };
            self.animation.island.drag = Some(Drag { start: point, grab, original, anchor: None });
            self.animation.island.swing = None;
            return false;
        }
        if !matches!(id, 0x200 | 0x202) {
            return false;
        }
        let Some(mut d) = self.animation.island.drag else {
            return false;
        };
        let released = id == 0x202;
        if d.anchor.is_none()
            && (point.x - d.start.x).abs().max((point.y - d.start.y).abs()) < scale(4, self.dpi).max(1)
        {
            if released {
                self.animation.island.drag = None;
            }
            return !released;
        }
        self.last_inside = Instant::now();
        let monitor = display(unsafe { MonitorFromPoint(point, 2) });
        let area = self.island_area(self.screen, monitor.as_ref());
        let moved = rect(
            (point.x - d.grab.x).clamp(area.x, (area.right - d.original.w()).max(area.x)),
            (point.y - d.grab.y).clamp(area.y, (area.bottom - d.original.h()).max(area.y)),
            d.original.w(),
            d.original.h(),
        );
        let anchor = Anchor::drop_at(area, point, moved);
        if released {
            self.drag = None;
            self.store_anchor(anchor.write(monitor.as_ref().map_or_else(String::new, |d| string(&d.device))));
            return false;
        }
        let state = &mut self.animation.island;
        let guide = d.anchor.map(|a| a.side);
        d.anchor = Some(anchor);
        state.drag = Some(d);
        state.host = moved;
        state.now = moved;
        if let Some(content) = &mut state.content {
            content.rect = moved;
        }
        if !self.testing && moved != host {
            unsafe {
                SetWindowPos(h, 0, moved.x, moved.y, 0, 0, 0x15);
            }
        }
        if guide != Some(anchor.side) {
            redraw(h);
        }
        true
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    let area = rect(-1920, 40, 1920, 1040);
    let start = Instant::now();
    for side in LEFT..=BOTTOM {
        for along in [0., 0.37, 1.] {
            let anchor = Anchor { side, along };
            let saved = anchor.write(r"\\.\DISPLAY2".into());
            assert_eq!(Anchor::read(&saved), anchor);
            for dpi in [0.8, 1., 1.25, 1.5, 2.] {
                let parked = Frame::new(area, anchor, false, false, dpi, 420, 222);
                let open = Frame::new(area, anchor, false, true, dpi, 420, 222);
                assert_eq!(union(open.rect, parked.rect), open.rect);
                let title = Frame::new(area, anchor, false, true, dpi, 420, 58);
                assert_eq!(union(title.rect, parked.rect), title.rect);
                let b = open.rect;
                let (blur, r) = open.material();
                assert_eq!(r, scale(25, dpi));
                assert_eq!(blur.x == b.x, side == LEFT);
                assert_eq!(blur.y == b.y, side == TOP);
                assert_eq!(blur.right == b.right, side == RIGHT);
                assert_eq!(blur.bottom == b.bottom, side == BOTTOM);
                assert!(blur.w() > 0 && blur.h() > 0);
                let edge = match side {
                    LEFT => Point { x: b.x, y: b.y + b.h() / 2 },
                    RIGHT => Point { x: b.right - 1, y: b.y + b.h() / 2 },
                    TOP => Point { x: b.x + b.w() / 2, y: b.y },
                    _ => Point { x: b.x + b.w() / 2, y: b.bottom - 1 },
                };
                let dropped = Anchor::drop_at(area, edge, b);
                assert_eq!(dropped.side, side);
                assert_eq!(dropped.locate(area, b.w(), b.h()), b);
                let body = open.body(b);
                assert!((body.w() - 420).abs() <= 1 && (body.h() - 222).abs() <= 1);
                let outline = Contour::shape(open, b, 0);
                assert!(outline.points[..outline.count]
                    .iter()
                    .all(|p| p.x >= b.x && p.x <= b.right && p.y >= b.y && p.y <= b.bottom));
                let mut state = Island::default();
                state.aim(parked, false, start);
                state.aim(open, true, start);
                assert_eq!(state.host, open.rect);
                let now = start + Duration::from_millis(60);
                assert!(state.sampled(now));
                let mid = state.now;
                assert_ne!(mid, open.rect);
                assert_eq!(union(mid, parked.rect), mid);
                state.aim(parked, true, now);
                assert_eq!(state.now, parked.rect);
                assert_eq!(state.content, Some(parked));
                assert_eq!(state.host, parked.rect);
                assert!(!state.active());
                state.aim(open, true, now);
                state.sampled(now + Duration::from_millis(204));
                assert!(state.active());
                state.sampled(now + Duration::from_millis(205));
                assert_eq!(state.now, b);
                assert!(!state.active());
                state.aim(open, false, start);
                assert_eq!(state.now, b);
                assert!(!state.active());
            }
        }
    }
    let compact = App::island_width(false, false);
    let floating = Frame::new(area, Anchor::default(), true, false, 1., compact, 222);
    assert_eq!(floating.rect, rect(-1090, 48, 260, 48));
    for expanded in [false, true] {
        let width = App::island_width(expanded, true);
        assert!(65 + 44 <= (width - 128) / 2);
        let frame = Frame::new(area, Anchor::default(), true, expanded, 1., width, 222);
        assert_eq!(frame.rect.w(), if expanded { 372 } else { 346 });
    }
    assert_eq!(Anchor::read(&Anchor { side: 1, along: 1.2 }.write(String::new())), Anchor::default());
    assert!((angle(0.12) - 12.).abs() < 0.001 && (angle(0.25) + 6.).abs() < 0.001 && angle(0.38) == 0.);
}
