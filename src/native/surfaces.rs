use super::*;

// Keep the outlined news icon legible on builds of Segoe MDL2 Assets
// that leave its private-use character blank.
fn widget_icon(c: &Canvas, r: Rect, glyph: u32, size: i32, color: u32) {
    if glyph == 0xe80a {
        let x = r.x + (r.w() - 14) / 2;
        let y = r.y + (r.h() - 14) / 2;
        for dy in [0, 8] {
            for dx in [0, 8] {
                c.fill(rect(x + dx, y + dy, 6, 6), 0, color);
            }
        }
        return;
    }
    if glyph != 0xe900 {
        c.glyph(r, glyph, size, color);
        return;
    }
    let x = r.x + (r.w() - 16) / 2;
    let y = r.y + (r.h() - 14) / 2;
    for (dx, dy, w, h) in [
        (0, 0, 12, 1),
        (0, 0, 1, 13),
        (0, 13, 15, 1),
        (11, 0, 1, 13),
        (11, 4, 5, 1),
        (15, 4, 1, 9),
        (3, 4, 6, 1),
        (3, 7, 6, 1),
        (3, 10, 4, 1),
    ] {
        c.fill(rect(x + dx, y + dy, w, h), 0, color);
    }
}

pub(super) fn icon(c: &Canvas, w: &mut Worker, b: Rect, path: &str, app: Option<&Value>) {
    paint_icon(c, w, b, path, app, None)
}
pub(super) fn dock_icon(c: &Canvas, w: &mut Worker, b: Rect, path: &str, app: Option<&Value>) {
    paint_icon(c, w, b, path, app, Some((0, 0xffffff)))
}
pub(super) fn software_icon(c: &Canvas, w: &mut Worker, b: Rect, app: &Value, tint: u32, accent: u32) {
    paint_icon(c, w, b, app.text("Target"), Some(app), Some((tint, accent)))
}
fn paint_icon(
    c: &Canvas,
    w: &mut Worker,
    b: Rect,
    path: &str,
    app: Option<&Value>,
    mark: Option<(u32, u32)>,
) {
    let plate = |light: bool| {
        if light && mark.is_some_and(|(tint, _)| tint != 0) {
            c.fill(b, 8, 0x203756);
            b.inset(3)
        } else {
            b
        }
    };
    if let Some(Value::Image(bytes)) = app.map(|v| v.get("IconPng")) {
        if let Some(pic) = w.image(path, bytes) {
            c.picture(plate(pic.light), &pic.pic, 1);
            return;
        }
    }
    let (handle, light) = if path.starts_with("pid:") { (0, false) } else { w.icon_info(path) };
    if handle != 0 {
        c.icon(plate(light), handle);
    } else if let Some((tint, color)) = mark {
        if tint != 0 {
            c.fill(b, 8, tint);
        }
        c.glyph(b, 0xe756, if tint == 0 { scale(28, b.w() as f32 / 40.) } else { 17 }, color);
    } else {
        c.fill(b, b.w() / 4, 0x4279d6);
        let text = app
            .map(|a| a.text("Name"))
            .unwrap_or_else(|| path.rsplit(['\\', '/']).next().unwrap_or_default());
        c.center(b, &text.chars().next().unwrap_or('·').to_uppercase().to_string(), b.w() / 2, 0xffffff);
    }
}
impl App {
    pub(super) fn on_bar(&self) -> bool {
        self.root.cfg().flag("ShowTopBar") && self.root.cfg().flag("TopBarRunningApps")
    }
    pub(super) fn pin(&self, path: &str) -> bool {
        self.root.pins().iter().any(|p| p.string().eq_ignore_ascii_case(path))
    }
    pub(super) fn pitch(&self) -> i32 {
        scale(57, self.dock_scale() as f32 / 100.)
    }
    pub(super) fn dock_actions(&self) -> Vec<Action> {
        let (pins, tools) = self.dock_items();
        (0..pins).map(A::Pin).chain(tools.into_iter().flatten()).collect()
    }
    fn dock_items(&self) -> (usize, [Option<Action>; 3]) {
        let d = self.root.cfg().get("Dock");
        let hidden = u32::from(d.flag("HideSystemTray"))
            | 2 * u32::from(d.flag("HideQuickSettings"))
            | 4 * u32::from(d.flag("HideOpenApps"));
        let pins = self.root.pins().len();
        let mut nodes = [0; 3];
        unsafe {
            crate::controls::qige_dock_nodes(0, hidden, nodes.as_mut_ptr(), 3);
        }
        (
            pins,
            nodes.map(|n| match n {
                -1 => Some(A::DockTray),
                -2 => Some(A::DockQuick),
                -3 => Some(A::DockRunning),
                _ => None,
            }),
        )
    }
    pub(super) fn running_apps(&self) -> Vec<usize> {
        self.tasks
            .iter()
            .enumerate()
            .filter(|(_, t)| {
                !self.root.pins().iter().any(|p| self.worker.target(p.string()).eq_ignore_ascii_case(&t.path))
            })
            .map(|(i, _)| i)
            .collect()
    }
    pub(super) fn dock_width(&mut self, width: i32) -> i32 {
        let pitch = self.pitch();
        let (pins, tools) = self.dock_items();
        let count = (pins + tools.iter().flatten().count()) as i32;
        let s = self.dock_scale() as f32 / 100.;
        let pad = if self.root.cfg().get("Dock").num("Alignment", 0) == 0 && count > 0 {
            ((width - scale(57, s) - 16 - pitch * count) / 2).clamp(0, scale(70, s))
        } else {
            0
        };
        let extent = 16 + pitch * count + 2 * pad;
        let page = extent.min((width - scale(55, s)).max(scale(64, s)));
        self.animation.scroll.resize(extent, page);
        self.animation.viewport(count.min(page / pitch + 2) as usize, pad);
        page
    }
    pub(super) fn dock(&mut self, c: &Canvas, hits: &mut Hits) {
        let pitch = self.pitch();
        let offset = self.animation.scroll.x;
        let (pins, tools) = self.dock_items();
        let start = (offset / pitch) as usize;
        let items = (start..pins)
            .map(A::Pin)
            .chain(tools.into_iter().flatten().skip(start.saturating_sub(pins)))
            .take(self.animation.slots);
        self.dock_plate(c);
        self.animation.dock_backdrop(c, pitch);
        let mut badges = 0u128;
        let on_bar = self.on_bar();
        for (j, action) in items.enumerate() {
            let s = self.dock_scale() as f32 / 100.;
            let b = rect(8 + j as i32 * pitch - offset % pitch, scale(23, s), pitch, scale(63, s));
            if b.x >= c.w && self.animation.scroll.visible() {
                break;
            }
            let hover = self.hover[DOCK] == action;
            let settings = self.root.cfg().get("Dock");
            let (mut r, angle) = self.animation.dock_pose(j, b, settings.flag("ShowReflection"));
            let b = self.animation.dock_slot(j, b);
            if action == A::DockRunning {
                let rise = (self.running_lift() * s).round() as i32;
                r.y -= rise;
                r.bottom -= rise;
            }
            let pressed = hover && self.drag.is_some_and(|(owner, a, _)| owner == DOCK && a == action);
            let mut draw = || {
                let settings = self.root.cfg().get("Dock");
                match action {
                    A::DockTray | A::DockQuick | A::DockRunning => {
                        animation::rotate(c, r, angle, || self.dock_artwork(c, r, action))
                    }
                    A::Pin(_) | A::Task(_) => {
                        let target = match action {
                            A::Pin(i) => self.root.pins()[i].string(),
                            A::Task(i) => &self.tasks[i].path,
                            _ => "",
                        };
                        let resolved = self.worker.target(target);
                        let task = self.tasks.iter().position(|t| t.path.eq_ignore_ascii_case(resolved));
                        let unread = !on_bar && task.is_some_and(|idx| self.task_unread(idx));
                        let mut r = r;
                        if unread {
                            badges |= 1u128 << j.min(127);
                            let lift = self.effects.lift(j, r.w()).min((r.y - 2).max(0));
                            r.y -= lift;
                            r.bottom -= lift;
                        }
                        let app = self.effects.icon(self.root.apps(), target);
                        animation::rotate(c, r, angle, || dock_icon(c, &mut self.worker, r, target, app));
                        animation::dock_reflection(c, r, scale(41, s), settings);
                        if unread {
                            let size = if r.w() < 32 { 10 } else { 12 };
                            let dot = rect(r.right + 2 - size, r.y - 2, size, size);
                            c.fill(dot, size / 2, 0xffffff);
                            c.fill(dot.inset(1), size / 2 - 1, 0xff364f);
                        }
                        if task.is_some() {
                            let size = scale(7, s);
                            let mark = rect(b.x + (b.w() - size) / 2, b.bottom - scale(10, s), size, size);
                            c.tint(mark, size / 2, 0x0e1a2c, 145);
                            c.fill(mark.inset(1), (size - 2) / 2, 0x22dd69);
                        }
                    }
                    _ => {}
                }
                if !matches!(action, A::Pin(_) | A::Task(_)) {
                    animation::dock_reflection(c, r, scale(41, s), settings);
                }
            };
            if pressed {
                c.pressed_tile(b.inset(-2), draw);
            } else {
                draw();
            }
            hits.push((b, action));
        }
        self.animation.scroll.draw(c, self.dock_scale() as f32 / 100.);
        self.mark_cues(DOCK, badges);
    }
    pub(super) fn ordering(&self) -> [Vec<String>; 2] {
        bar_layout::saved_order(&self.tasks, self.root.cfg().get("TopBarOrder"))
    }
    pub(super) fn split_bar(&self) -> bool {
        self.on_bar() && self.root.cfg().flag("TopBarSplitApps")
    }
    pub(super) fn bar_items(&self) -> [Vec<Action>; 2] {
        bar_layout::active_order(self)
    }
    pub(super) fn bar_flags(&self) -> i32 {
        let cfg = self.root.cfg();
        cfg.num("TopBarItems", 127) & 0xf7f
    }
    pub(super) fn bar(&mut self, c: &Canvas, hits: &mut Hits) {
        self.draw_bar(c, hits, widget_icon);
    }
}
