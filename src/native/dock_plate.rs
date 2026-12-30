//! The preview and the actual Dock use the same material, icon scale and
//! alignment. Load Composition only for the acrylic option.
use super::*;
#[path = "../backdrop.rs"]
mod acrylic;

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
pub(super) fn choices() -> Vec<(String, String)> {
    let mut values = vec![(String::new(), "主显示器".into())];
    for (i, d) in monitors().into_iter().enumerate() {
        if d.flags & 1 == 0 {
            values
                .push((string(&d.device), format!("显示器 {} · {} × {}", i + 1, d.screen.w(), d.screen.h())));
        }
    }
    values
}
pub(super) fn material(d: &Value) -> i32 {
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
    previous: Option<(Rect, i32)>,
    failed: bool,
}
impl Surface {
    fn new() -> Self {
        // The ABI stores only pointer-sized handles, all initially null.
        unsafe {
            Self { context: std::mem::zeroed(), glass: std::mem::zeroed(), previous: None, failed: false }
        }
    }
    fn place(&mut self, h: H, b: Rect, r: i32) {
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
                Some((pos, radius)) if pos == b && r == radius => 0,
                Some((pos, radius)) if pos.w() == b.w() && pos.h() == b.h() && r == radius => 2,
                _ => 3,
            };
            if acrylic::qige_glass_place(&self.glass, h, b.x, b.y, b.w(), b.h(), r, -1, changed) == 0 {
                acrylic::qige_glass_close(&mut self.glass);
                self.failed = true;
                self.previous = None;
            } else {
                self.previous = Some((b, r));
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
pub(super) struct Backdrop(Option<Box<Surface>>);

pub(super) fn draw(c: &Canvas, b: Rect, finish: i32, preview: bool) {
    if b.w() < 5 || b.h() < 5 {
        return;
    }
    let radius = 19;
    // Non-zero alpha keeps the transparent gaps between icons draggable.
    if finish == 2 {
        c.tint(b, radius, 0xffffff, 1);
    }
    let line = b.inset(1).scaled(c.dpi);
    let d = scale(radius * 2, c.dpi).max(1).min(line.w()).min(line.h());
    let coords = [line.x, line.y, line.w(), line.h()];
    let (upper, lower) = match finish {
        0 if !preview => (0x74e5f2ff, 0x906e87ac),
        0 => (0xbee5f2ff, 0xcb6e87ac),
        _ => (0xff2f435d, 0xff131f31),
    };
    unsafe {
        let mut path = 0;
        if GdipCreatePath(0, &mut path) != 0 {
            return;
        }
        for (x, y, a) in [
            (line.x, line.y, 180.),
            (line.right - d, line.y, 270.),
            (line.right - d, line.bottom - d, 0.),
            (line.x, line.bottom - d, 90.),
        ] {
            GdipAddPathArcI(path, x, y, d, d, a, 90.);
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
                GdipFillPath(c.g, brush, path);
                GdipSetLinePresetBlend(brush, [0x99e7f4ff, 0x727e9dc4].as_ptr(), [0., 1.].as_ptr(), 2);
            }
            if GdipCreatePen2(brush, c.dpi * (if finish == 2 { 1.5 } else { 1. }), 2, &mut pen) == 0 {
                GdipDrawPath(c.g, pen, path);
                GdipDeletePen(pen);
            }
            GdipDeleteBrush(brush);
        }
        GdipDeletePath(path);
    }
}

impl App {
    pub(crate) fn dock_scale(&self) -> i32 {
        match self.root.cfg().get("Dock").num("Scale", 100) {
            0 => 100,
            v => v.clamp(65, 135),
        }
    }
    pub(crate) fn dock_workarea(&self, primary: Rect) -> Rect {
        let name = self.root.cfg().get("Dock").text("Monitor");
        if name.is_empty() {
            return primary;
        }
        monitors()
            .into_iter()
            .find(|d| d.flags & 1 == 0 && string(&d.device).eq_ignore_ascii_case(name))
            .map_or(primary, |d| d.work)
    }
    pub(crate) fn dock_bounds(&self, area: Rect, w: i32, h: i32) -> Rect {
        locate(area, w, h, self.root.cfg().get("Dock"), self.dpi, self.alongside)
    }
    pub(crate) fn sync_dock_plate(&mut self) {
        let h = self.windows[DOCK];
        let surface = &mut self.dock_editor.backdrop.0;
        if self.testing || material(self.root.cfg().get("Dock")) != 0 || !visible(h) {
            *surface = None;
            return;
        }
        surface.get_or_insert_with(|| Box::new(Surface::new())).place(
            h,
            bounds(h).inset(1),
            scale(19, self.dpi),
        );
    }
    pub(crate) fn dock_plate(&self, c: &Canvas) {
        let mut finish = material(self.root.cfg().get("Dock"));
        if finish == 0 && !self.testing && self.dock_editor.backdrop.0.as_ref().is_none_or(|s| s.failed) {
            finish = 1;
        }
        draw(c, rect(0, 0, c.w, c.h), finish, false);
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
