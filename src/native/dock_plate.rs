//! The preview and the actual Dock use the same material, icon scale and
//! alignment. Load Composition only for the acrylic option.
use super::*;
#[path = "../backdrop.rs"]
mod acrylic;
#[path = "../outline.rs"]
mod outline;

#[repr(C)]
#[derive(Default)]
struct Screen {
    size: u32,
    screen: Rect,
    work: Rect,
    flags: u32,
    device: [u16; 32],
}
extern "system" {
    fn GdipAddPathLine(p: H, x: f32, y: f32, u: f32, v: f32) -> i32;
    fn GdipAddPathBezier(p: H, x: f32, y: f32, a: f32, b: f32, c: f32, d: f32, u: f32, v: f32) -> i32;
    fn GdipAddPathArc(p: H, x: f32, y: f32, w: f32, h: f32, start: f32, sweep: f32) -> i32;
    fn GdipAddPathEllipse(p: H, x: f32, y: f32, w: f32, h: f32) -> i32;
    fn GdipCreatePathGradientFromPath(p: H, out: &mut H) -> i32;
    fn GdipSetPathGradientCenterColor(brush: H, color: u32) -> i32;
    fn GdipSetPathGradientSurroundColorsWithCount(brush: H, colors: &u32, count: &mut i32) -> i32;
    fn EnumDisplayMonitors(
        dc: H,
        clip: H,
        proc: unsafe extern "system" fn(H, H, H, H) -> i32,
        data: H,
    ) -> i32;
    fn GetMonitorInfoW(monitor: H, data: &mut Screen) -> i32;
    fn GdipCreatePath(fill: i32, path: &mut H) -> i32;
    fn GdipDeletePath(path: H) -> i32;
    fn GdipAddPathArcI(path: H, x: i32, y: i32, w: i32, h: i32, start: f32, sweep: f32) -> i32;
    fn GdipClosePathFigure(path: H) -> i32;
    fn GdipFillPath(g: H, brush: H, path: H) -> i32;
    fn GdipDrawPath(g: H, pen: H, path: H) -> i32;
    fn GdipCreateLineBrushFromRectI(
        r: *const i32,
        top: u32,
        bottom: u32,
        mode: i32,
        wrap: i32,
        brush: &mut H,
    ) -> i32;
    fn GdipSetLinePresetBlend(brush: H, colors: *const u32, positions: *const f32, count: i32) -> i32;
    fn GdipCreatePen2(brush: H, width: f32, unit: i32, pen: &mut H) -> i32;
    fn GdipDeleteBrush(brush: H) -> i32;
    fn GdipDeletePen(pen: H) -> i32;
}

unsafe extern "system" fn collect(h: H, _dc: H, _r: H, state: H) -> i32 {
    let mut d = Screen { size: std::mem::size_of::<Screen>() as u32, ..Screen::default() };
    if GetMonitorInfoW(h, &mut d) != 0 {
        (*(state as *mut Vec<Screen>)).push(d);
    }
    1
}
fn monitors() -> Vec<Screen> {
    let mut list = Vec::new();
    unsafe {
        EnumDisplayMonitors(0, 0, collect, &mut list as *mut _ as H);
    }
    list
}
fn display_name(i: usize, d: &Screen) -> String {
    format!("显示器 {} · {} × {}", i + 1, d.screen.w(), d.screen.h())
}
pub(super) fn choices() -> Vec<(String, String)> {
    let mut values = vec![(String::new(), "主显示器".into())];
    for (i, d) in monitors().into_iter().enumerate() {
        if d.flags & 1 == 0 {
            values.push((string(&d.device), display_name(i, &d)));
        }
    }
    values
}
pub(in crate::app) fn material(d: &Value) -> i32 {
    match d.num("Material", 2) {
        0 => 0,
        1 => 1,
        _ => 2,
    }
}
pub(super) fn alignment(d: &Value, space: i32) -> i32 {
    match d.num("Alignment", 0) {
        1 => 0,
        2 => space,
        _ => space / 2,
    }
}
pub(super) fn offset(d: &Value) -> i32 {
    d.num("BottomOffset", 0).clamp(0, 80)
}
fn locate(area: Rect, w: i32, h: i32, d: &Value, dpi: f32, coexist: bool) -> Rect {
    let x = area.x + alignment(d, (area.w() - w).max(0));
    let margin = if coexist { 94 } else { 2 };
    let y = (area.bottom - h - scale(margin + offset(d), dpi)).max(area.y);
    rect(x, y, w, h)
}
struct Surface {
    context: acrylic::Context,
    glass: acrylic::Glass,
    previous: Option<(Rect, i32, i32)>,
    hidden: bool,
    failed: bool,
}
impl Surface {
    fn new() -> Self {
        // The ABI stores only pointer-sized handles, all initially null.
        unsafe {
            Self {
                context: std::mem::zeroed(),
                glass: std::mem::zeroed(),
                previous: None,
                hidden: false,
                failed: false,
            }
        }
    }
    fn place(&mut self, h: H, b: Rect, r: i32) {
        self.place_edge(h, b, r, -1);
    }
    fn place_edge(&mut self, h: H, b: Rect, r: i32, side: i32) {
        if self.failed {
            return;
        }
        unsafe {
            if self.previous.is_none() && acrylic::qige_glass_open(&mut self.context, &mut self.glass, h) == 0
            {
                self.failed = true;
                return;
            }
            let changed = match self.previous {
                _ if self.hidden => 3,
                Some((pos, radius, edge)) if pos == b && r == radius && edge == side => 0,
                Some((pos, radius, edge))
                    if pos.w() == b.w() && pos.h() == b.h() && r == radius && edge == side =>
                {
                    2
                }
                _ => 3,
            };
            if acrylic::qige_glass_place(&self.glass, h, b.x, b.y, b.w(), b.h(), r, side, changed) == 0 {
                acrylic::qige_glass_close(&mut self.glass);
                self.failed = true;
                self.previous = None;
            } else {
                self.previous = Some((b, r, side));
                self.hidden = false;
            }
        }
    }
}
impl Drop for Surface {
    fn drop(&mut self) {
        unsafe {
            acrylic::qige_glass_close(&mut self.glass);
            acrylic::qige_glass_shutdown(&mut self.context);
        }
    }
}
#[derive(Default)]
pub(in crate::app) struct Backdrop(Option<Box<Surface>>);
impl Backdrop {
    pub(in crate::app) fn conceal(&mut self) {
        if let Some(s) = self.0.as_mut().filter(|s| !s.failed && !s.hidden) {
            unsafe {
                acrylic::qige_glass_hide(&s.glass);
            }
            s.hidden = true;
        }
    }
    pub(in crate::app) fn island(&mut self, h: H, b: Rect, r: i32, side: i32) {
        self.0.get_or_insert_with(|| Box::new(Surface::new())).place_edge(h, b, r, side);
    }
    pub(in crate::app) fn popup(&mut self, h: H, card: Rect, radius: i32, glass: bool) {
        if glass {
            self.0.get_or_insert_with(|| Box::new(Surface::new())).place(h, card.inset(1), radius);
        } else {
            self.0 = None;
        }
    }
    pub(in crate::app) fn ready(&self) -> bool {
        self.0.as_ref().is_some_and(|s| !s.failed && !s.hidden)
    }
}

// Replay the same outline used by DockPlate. Coordinates stay in the
// unscaled Dock space until the final conversion to physical pixels.
unsafe fn raised_path(p: H, b: Rect, dpi: f32, s: f32, lift: f32, finish: i32) {
    let (w, h) = (b.w() as f64 / s as f64, b.h() as f64 / s as f64);
    let half = if finish == 2 { 0.75 } else { 0.5 };
    let mut segments = [outline::Segment::default(); 9];
    let n = outline::qige_outline(
        0,
        w,
        h,
        w.min(h) / 2. - half,
        half,
        lift as f64,
        90.,
        segments.as_mut_ptr(),
        9,
    );
    let x = |v: f64| (b.x as f32 + v as f32 * s) * dpi;
    let y = |v: f64| (b.y as f32 + v as f32 * s) * dpi;
    for pair in segments[..n as usize].windows(2) {
        let (prev, t) = (pair[0], pair[1]);
        match t.verb {
            2 => {
                GdipAddPathBezier(p, x(prev.x), y(prev.y), x(t.a), y(t.b), x(t.c), y(t.d), x(t.x), y(t.y));
            }
            1 => {
                let right = t.y > prev.y;
                let side = if right { t.x - t.a } else { t.x };
                let d = 2. * t.a as f32 * s * dpi;
                GdipAddPathArc(p, x(side), y(half), d, d, if right { 0. } else { 90. }, 90.);
            }
            _ => {
                GdipAddPathLine(p, x(prev.x), y(prev.y), x(t.x), y(t.y));
            }
        }
    }
}
unsafe fn glint(c: &Canvas, path: H, b: Rect, s: f32, lift: f32) {
    let cx = (b.right as f32 - 36. * s) * c.dpi;
    let cy = (b.y as f32 + (0.5 - lift) * s) * c.dpi;
    for (stroke, rx, ry, alpha, rgb) in
        [(false, 49., 32., 104., 0x6ac9ffu32), (true, 38., 21., 240., 0xdbf5ff)]
    {
        let (rx, ry) = (rx * s * c.dpi, ry * s * c.dpi);
        let mut ellipse = 0;
        if GdipCreatePath(0, &mut ellipse) != 0 {
            continue;
        }
        let mut brush = 0;
        if GdipAddPathEllipse(ellipse, cx - rx, cy - ry, 2. * rx, 2. * ry) == 0
            && GdipCreatePathGradientFromPath(ellipse, &mut brush) == 0
        {
            let mut count = 1;
            GdipSetPathGradientCenterColor(brush, ((alpha * lift / 16.).round() as u32) << 24 | rgb);
            GdipSetPathGradientSurroundColorsWithCount(brush, &rgb, &mut count);
            if stroke {
                let mut pen = 0;
                if GdipCreatePen2(brush, 1.8 * c.dpi * s, 2, &mut pen) == 0 {
                    GdipDrawPath(c.graphics(), pen, path);
                    GdipDeletePen(pen);
                }
            } else {
                GdipFillPath(c.graphics(), brush, path);
            }
            GdipDeleteBrush(brush);
        }
        GdipDeletePath(ellipse);
    }
}
pub(in crate::app) fn card(c: &Canvas, b: Rect, finish: i32, radius: i32) {
    draw_plate(c, b, finish, false, Some(radius), 0., 1.);
}

pub(super) fn draw(c: &Canvas, b: Rect, finish: i32, preview: bool) {
    draw_plate(c, b, finish, preview, None, 0., 1.);
}
fn draw_plate(c: &Canvas, b: Rect, finish: i32, preview: bool, corner: Option<i32>, lift: f32, s: f32) {
    if b.w() < 5 || b.h() < 5 {
        return;
    }
    let radius = if let Some(r) = corner {
        r
    } else if finish == 3 {
        scale(12, b.w() as f32 / 41.)
    } else if finish == 4 {
        scale(11, b.w() as f32 / 42.)
    } else {
        b.h() / 2
    };
    // Non-zero alpha keeps the transparent gaps between icons draggable.
    if finish == 2 {
        c.tint(b, radius, 0xffffff, 1);
    }
    let line = b.inset(1).scaled(c.dpi);
    let d = scale(radius * 2, c.dpi).max(1).min(line.w()).min(line.h());
    let coords = [line.x, line.y, line.w(), line.h()];
    let (upper, lower) = match finish {
        3 => (0xff5b769c, 0xff273959),
        4 => (0xff52a4ff, 0xff2a4dc5),
        0 if !preview => (0x74e5f2ff, 0x906e87ac),
        0 => (0xbee5f2ff, 0xcb6e87ac),
        _ => (0xff2f435d, 0xff131f31),
    };
    unsafe {
        let mut path = 0;
        if GdipCreatePath(0, &mut path) != 0 {
            return;
        }
        if lift > 0. {
            raised_path(path, b, c.dpi, s, lift, finish);
        } else {
            for (x, y, a) in [
                (line.x, line.y, 180.),
                (line.right - d, line.y, 270.),
                (line.right - d, line.bottom - d, 0.),
                (line.x, line.bottom - d, 90.),
            ] {
                GdipAddPathArcI(path, x, y, d, d, a, 90.);
            }
        }
        GdipClosePathFigure(path);
        let mut brush = 0;
        if GdipCreateLineBrushFromRectI(
            coords.as_ptr(),
            upper,
            lower,
            if finish == 2 { 0 } else { 1 },
            1,
            &mut brush,
        ) == 0
        {
            if finish >= 3 {
                GdipFillPath(c.graphics(), brush, path);
                GdipDeleteBrush(brush);
                GdipDeletePath(path);
                return;
            }
            let mut pen = 0;
            if finish == 2 {
                let colors =
                    [0xf2ffffff, 0xa1ddf2ff, 0x5192b1d3, 0x3a7fa4c9, 0x5192b1d3, 0xa1ddf2ff, 0xf2ffffff];
                GdipSetLinePresetBlend(
                    brush,
                    colors.as_ptr(),
                    [0., 0.06, 0.2, 0.5, 0.8, 0.94, 1.].as_ptr(),
                    7,
                );
            } else {
                GdipFillPath(c.graphics(), brush, path);
                GdipSetLinePresetBlend(brush, [0x99e7f4ff, 0x727e9dc4].as_ptr(), [0., 1.].as_ptr(), 2);
            }
            if GdipCreatePen2(brush, c.dpi * (if finish == 2 { 1.5 } else { 1. }), 2, &mut pen) == 0 {
                GdipDrawPath(c.graphics(), pen, path);
                GdipDeletePen(pen);
            }
            GdipDeleteBrush(brush);
        }
        if lift > 0. {
            glint(c, path, b, s, lift);
        }
        GdipDeletePath(path);
    }
}

// DesktopDock.TrayArtwork, DockQuickSettings.Icon and DockRunningGrid.Icon.
pub(super) fn artwork(c: &Canvas, r: Rect, a: Action) {
    let px = |v| scale(v, r.w() as f32 / 42.);
    let area = |x, y, w, h| rect(r.x + px(x), r.y + px(y), px(w), px(h));
    match a {
        A::DockTray => {
            draw(c, r, 3, false);
            c.glyph(r, 0xe70e, px(23), 0xffffff);
        }
        A::DockQuick => {
            for (x, y) in [(3, 5), (30, 25)] {
                c.tint(area(1, y, 40, 13), px(6), 0xfafbfd, 245);
                c.fill(area(x, y + 2, 9, 9), px(5), 0x343438);
            }
        }
        A::DockRunning => {
            draw(c, r, 4, false);
            c.tint(area(7, 9, 22, 17), px(4), 0xe0f7ff, 170);
            c.fill(area(12, 14, 24, 20), px(5), 0x3767ce);
            c.fill(area(14, 16, 20, 16), px(3), 0xffffff);
            c.fill(area(16, 19, 16, 2), 0, 0x3767ce);
        }
        _ => {}
    }
}
impl App {
    pub(crate) fn dock_artwork(&self, c: &Canvas, r: Rect, a: Action) {
        artwork(c, r, a)
    }
    fn plate_rect(&self, w: i32, h: i32) -> Rect {
        let scale_factor = self.dock_scale() as f32 / 100.;
        let (left, width) = self.animation.plate_span(w);
        rect(left, scale(25, scale_factor), width, scale(60, scale_factor).min(h))
    }
    pub(crate) fn dock_scale(&self) -> i32 {
        match self.root.cfg().get("Dock").num("Scale", 100) {
            0 => 100,
            v => v.clamp(65, 135),
        }
    }
    fn secondary_display(&self) -> Option<(usize, Screen)> {
        let name = self.root.cfg().get("Dock").text("Monitor");
        if name.is_empty() {
            return None;
        }
        monitors().into_iter().enumerate()
            .find(|(_, d)| d.flags & 1 == 0 && string(&d.device).eq_ignore_ascii_case(name))
    }
    pub(crate) fn dock_workarea(&self, primary: Rect) -> Rect {
        self.secondary_display().map_or(primary, |(_, d)| d.work)
    }
    // Reuse the monitor lookup already needed by layout. WM_DISPLAYCHANGE
    // also passes through here while the settings page is open.
    pub(crate) fn layout_dock_workarea(&mut self, primary: Rect) -> Rect {
        let monitor = self.secondary_display();
        self.dock_editor.secondary = monitor.as_ref().map(|(i, d)| display_name(*i, d));
        if let Some(board) = self.dock_editor.board.as_mut() {
            board.display_label = super::monitor_label(&self.root, self.dock_editor.secondary.as_deref());
        }
        monitor.map_or(primary, |(_, d)| d.work)
    }
    pub(crate) fn dock_bounds(&self, area: Rect, w: i32, h: i32) -> Rect {
        locate(area, w, h, self.root.cfg().get("Dock"), self.dpi, self.alongside)
    }
    pub(crate) fn sync_dock_plate(&mut self) {
        let bar = self.windows[BAR];
        if self.shell_ready
            && !self.testing
            && visible(bar)
            && self.animation.bar_colors.is_none()
            && !self.root.cfg().flag("ClearTopBar")
        {
            self.dock_editor.bar_backdrop.0.get_or_insert_with(|| Box::new(Surface::new())).place(
                bar,
                bounds(bar),
                0,
            );
        } else {
            self.dock_editor.bar_backdrop.0 = None;
        }
        self.sync_dock_surface();
    }
    pub(crate) fn sync_dock_surface(&mut self) {
        let h = self.windows[DOCK];
        let window = bounds(h);
        let plate = self
            .plate_rect(scale(window.w(), 1. / self.dpi), scale(window.h(), 1. / self.dpi))
            .scaled(self.dpi);
        let surface = &mut self.dock_editor.backdrop.0;
        if !self.shell_ready || self.testing || material(self.root.cfg().get("Dock")) != 0 || !visible(h) {
            *surface = None;
            return;
        }
        surface.get_or_insert_with(|| Box::new(Surface::new())).place(
            h,
            rect(window.x + plate.x, window.y + plate.y, plate.w(), plate.h()).inset(1),
            plate.h() / 2,
        );
    }
    pub(crate) fn dock_plate(&self, c: &Canvas) {
        let mut finish = material(self.root.cfg().get("Dock"));
        if finish == 0 && !self.testing && self.dock_editor.backdrop.0.as_ref().is_none_or(|s| s.failed) {
            finish = 1;
        }
        draw_plate(
            c,
            self.plate_rect(c.w, c.h),
            finish,
            false,
            None,
            self.running_lift(),
            self.dock_scale() as f32 / 100.,
        );
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    let mut d = Value::Nil;
    let area = rect(-1920, 40, 1920, 900);
    for side in 0..=2 {
        d.set("Alignment", side);
        d.set("BottomOffset", 40);
        let pos = locate(area, 600, 80, &d, 1.5, false);
        assert_eq!(pos.x, [-1260, -1920, -600][side as usize]);
        assert_eq!(pos.bottom, area.bottom - 63);
    }
    d.set("BottomOffset", 250);
    assert_eq!(offset(&d), 80);
    assert_eq!(material(&d), 2);
}
