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
    if let Some(Value::Image(bytes)) = app.map(|v| v.get("IconPng")) {
        if let Some(pic) = w.image(path, bytes) {
            c.picture(b, pic, 1);
            return;
        }
    }
    let handle = if path.starts_with("pid:") { 0 } else { w.icon(path) };
    if handle != 0 {
        c.icon(b, handle);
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
        let d = self.root.cfg().get("Dock");
        let hidden = u32::from(d.flag("HideSystemTray"))
            | 2 * u32::from(d.flag("HideQuickSettings"))
            | 4 * u32::from(d.flag("HideOpenApps"));
        let pins = self.root.pins().len();
        let mut nodes = vec![0; pins + 3];
        let count = unsafe {
            crate::controls::qige_dock_nodes(pins as i32, hidden, nodes.as_mut_ptr(), nodes.len() as i32)
        };
        nodes[..count.max(0) as usize]
            .iter()
            .map(|&n| match n {
                -1 => A::DockTray,
                -2 => A::DockQuick,
                -3 => A::DockRunning,
                _ => A::Pin(n as usize),
            })
            .collect()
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
    pub(super) fn dock_width(&self, width: i32) -> i32 {
        let pitch = self.pitch();
        16 + pitch * (self.dock_actions().len() as i32).min((width - 28) / pitch)
    }
    pub(super) fn dock(&mut self, c: &Canvas, hits: &mut Hits) {
        let pitch = self.pitch();
        let mut items = self.dock_actions();
        let count = ((c.w - 15) / pitch) as usize;
        if items.len() > count {
            let end = items
                .iter()
                .position(|a| matches!(a, A::DockTray | A::DockQuick | A::DockRunning))
                .unwrap_or(items.len());
            let keep = (items.len() - end).min(count.saturating_sub(2));
            let start = count.saturating_sub(keep + 1);
            items.splice(start..items.len() - keep, [A::More]);
        }
        self.dock_plate(c);
        self.animation.dock_backdrop(c, pitch);
        let mut badges = 0u128;
        let on_bar = self.on_bar();
        for (j, action) in items.into_iter().enumerate() {
            let s = self.dock_scale() as f32 / 100.;
            let b = rect(8 + j as i32 * pitch, scale(23, s), pitch, scale(63, s));
            let hover = self.hover[DOCK] == action;
            let settings = self.root.cfg().get("Dock");
            let (mut r, angle) = self.animation.dock_pose(j, b, settings.flag("ShowReflection"));
            if action == A::DockRunning {
                let rise = (self.running_lift() * s).round() as i32;
                r.y -= rise;
                r.bottom -= rise;
            }
            self.animation.decoration(c, b, hover);
            match action {
                A::DockTray | A::DockQuick | A::DockRunning => {
                    animation::rotate(c, r, angle, || self.dock_artwork(c, r, action))
                }
                A::More => c.glyph(r, 0xe712, r.w() * 2 / 3, 0xffffff),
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
                    animation::reflection(c, r, settings);
                    if unread {
                        let size = if r.w() < 32 { 10 } else { 12 };
                        let dot = rect(r.right + 2 - size, r.y - 2, size, size);
                        c.fill(dot, size / 2, 0xffffff);
                        c.fill(dot.inset(1), size / 2 - 1, 0xff364f);
                    }
                    if task.is_some() {
                        c.fill(rect(b.x + pitch / 2 - 2, b.bottom - 8, 5, 5), 2, 0xffffff);
                    }
                }
                _ => {}
            }
            if !matches!(action, A::Pin(_) | A::Task(_)) {
                animation::reflection(c, r, settings);
            }
            hits.push((b, action));
        }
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
