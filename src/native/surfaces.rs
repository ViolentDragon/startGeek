use super::*;

// Keep the outlined news icon legible on builds of Segoe MDL2 Assets
// that leave its private-use character blank.
fn widget_icon(c: &Canvas, r: Rect, glyph: u32, size: i32, color: u32) {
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
    if let Some(Value::Image(bytes)) = app.map(|v| v.get("IconPng")) {
        if let Some(pic) = w.image(path, bytes) {
            c.picture(b, pic, 1);
            return;
        }
    }
    let handle = if path.starts_with("pid:") { 0 } else { w.icon(path) };
    if handle != 0 {
        c.icon(b, handle);
    } else {
        c.fill(b, b.w() / 4, 0x4279d6);
        let text = app
            .map(|a| a.text("Name"))
            .unwrap_or_else(|| path.rsplit(['\\', '/']).next().unwrap_or_default());
        c.center(b, &text.chars().next().unwrap_or('·').to_uppercase().to_string(), b.w() / 2, 0xffffff);
    }
}
impl App {
    pub(super) fn grid(&self) -> (usize, usize) {
        let width = scale(client(self.windows[PANEL]).w(), 1. / self.dpi);
        let mode = self.root.cfg().num("TabMode", 0);
        (((width - if mode == 2 { 218 } else { 90 }) / 132).clamp(4, 8) as usize, 5)
    }
    pub(super) fn panel(&mut self, c: &Canvas, hits: &mut Hits) {
        let cfg = self.root.cfg();
        let theme = cfg.get("Appearance");
        let index = WALLS.iter().position(|w| w.1 == theme.text("WallpaperId")).unwrap_or(0);
        let opacity = theme.num("Opacity", 32).clamp(0, 100);
        let color = |s: &str, fallback| {
            u32::from_str_radix(s.trim_start_matches('#'), 16).unwrap_or(fallback) & 0xffffff
        };
        let bg = color(theme.text("BackgroundColor"), 0xdfe6f4);
        let label = color(theme.text("LabelColor"), 0x142036);
        let accent = color(theme.text("AccentColor"), 0x2367dc);
        let custom = match theme.get("BackgroundPng") {
            Value::Image(data) if theme.text("WallpaperId").is_empty() => Some(data.clone()),
            _ => None,
        };
        self.wall.paint(c, index, custom, theme.num("Fit", 0), bg, opacity);
        c.box_at(rect(16, 8, 316, 34), 17, 0xffffff, 0xe1e8f5);
        c.glyph(rect(20, 8, 34, 34), 0xe721, 15, 0x637998);
        let active = self.full_search() && self.group == 0 && self.letter == 0;
        let switch = rect(344, 8, 190, 34);
        c.tint(switch, 16, 0xffffff, 218);
        for (j, text) in ["仅已收纳", "全盘搜索"].into_iter().enumerate() {
            let b = rect(347 + j as i32 * 92, 11, 92, 28);
            let a = A::SearchScope(j == 1);
            let on = active == (j == 1);
            if on || self.hover[PANEL] == a {
                c.fill(b, 14, if on { accent } else { 0xe1eaf8 });
            }
            c.center(b, text, 13, if on { 0xffffff } else { 0x354961 });
            hits.push((b, a));
        }
        if !self.index.note.is_empty() {
            c.text(rect(548, 8, (c.w - 610).max(0), 34), self.index.note, 13, label);
        }
        if !self.query.is_empty() {
            let b = rect(310, 10, 21, 29);
            c.glyph(b, 0xe711, 11, 0x56627a);
            hits.push((b, A::Clear));
        }
        let close = rect(c.w - 43, 9, 32, 32);
        c.tint(close, 16, 0xffffff, if self.hover[PANEL] == A::Close { 255 } else { 145 });
        c.glyph(close, 0xe711, 13, 0x32455f);
        hits.push((close, A::Close));
        if !cfg.flag("HideSettingsButton") {
            let gear = rect(c.w - 48, c.h - 48, 38, 38);
            c.tint(gear, 19, 0xffffff, if self.hover[PANEL] == A::Settings { 255 } else { 155 });
            c.glyph(gear, 0xe713, 20, 0x2d476b);
            hits.push((gear, A::Settings));
        }
        let mode = cfg.num("TabMode", 0);
        let left = mode == 2 || mode == 0 && self.groups.len() > 7;
        let top = mode == 1;
        let start = if left { 168 } else { 42 };
        let (cols, rows) = self.grid();
        let capacity = cols * rows;
        let cw = (c.w - start - 44) / cols as i32;
        let y0 = if top { 80 } else { 44 };
        let ch = (c.h - y0 - if top { 16 } else { 54 }) / rows as i32;
        if self.view.len() > capacity || self.letter != 0 {
            for (n, &available) in self.alphabet.iter().enumerate() {
                let b = rect(c.w - 33, 52 + n as i32 * 20, 23, 20);
                let text = match n {
                    0 => "全".into(),
                    27 => "#".into(),
                    _ => ((64 + n as u8) as char).to_string(),
                };
                let active = n as i32 == self.letter;
                if active {
                    c.fill(b, 9, accent);
                }
                c.center(
                    b,
                    &text,
                    11,
                    if active {
                        0xffffff
                    } else if available {
                        0x244369
                    } else {
                        0x9aa9be
                    },
                );
                if available || n == 0 {
                    hits.push((b, A::Letter(n as i32)));
                }
            }
        }
        let size = match theme.num("LabelSize", 14) {
            n @ 10..=20 => n,
            _ => 14,
        };
        for (k, &id) in self.view.iter().skip(self.offset).take(capacity).enumerate() {
            let indexed = id >= self.root.apps().len();
            let item =
                if indexed { &self.index.items[id - self.root.apps().len()] } else { &self.root.apps()[id] };
            let (x, y) = (start + (k % cols) as i32 * cw, y0 + (k / cols) as i32 * ch);
            let b = rect(x + 4, y, cw - 8, ch - 1);
            let hot = self.hover[PANEL] == A::Entry(id) || self.focus == self.offset + k;
            let tile = rect(x + (cw - 60) / 2, y + (ch - 94) / 2, 60, 60);
            if hot {
                c.box_at(tile.inset(-5), 20, 0xe8f1ff, accent);
            }
            c.tint(rect(tile.x, tile.y + 3, 60, 60), 16, 0x384d73, 30);
            c.box_at(tile, 16, 0xe8eef9, 0xfafcff);
            icon(c, &mut self.worker, tile.inset(6), item.text("Target"), Some(item));
            if indexed {
                c.fill(rect(tile.right - 14, tile.bottom - 14, 19, 19), 9, accent);
                c.glyph(rect(tile.right - 14, tile.bottom - 14, 19, 19), 0xe721, 10, 0xffffff);
            }
            c.center(rect(x + 3, tile.bottom + 7, cw - 6, 28), item.text("Name"), size, label);
            hits.push((b, A::Entry(id)));
        }
        if self.view.is_empty() {
            let empty = self.root.apps().is_empty();
            c.center(
                rect(0, c.h / 2 - 54, c.w, 34),
                if empty { "将软件或快捷方式拖到这里" } else { "没有匹配的软件" },
                18,
                label,
            );
            let b = rect(c.w / 2 - 67, c.h / 2, 134, 36);
            c.fill(b, 10, accent);
            c.center(b, if empty { "添加软件" } else { "查看全部" }, 14, 0xffffff);
            hits.push((b, if empty { A::Add } else { A::Clear }));
        }
        if mode != 3 && !self.groups.is_empty() {
            let count = self.groups.len() + 1;
            let n = count.min(if left { 12 } else { ((c.w - 148) / 110) as usize });
            let first = self.group.saturating_sub(n / 2).min(count - n);
            for j in 0..n {
                let i = j + first;
                let group = if i == 0 { "全部" } else { name(&self.groups[i - 1]) };
                let selected = i == self.group;
                let b = if left {
                    rect(16, 59 + j as i32 * 45, 138, 38)
                } else {
                    rect(
                        (c.w - n as i32 * 110) / 2 + j as i32 * 110,
                        if top { 43 } else { c.h - 46 },
                        106,
                        36,
                    )
                };
                c.tint(b, 13, 0xffffff, if selected { 234 } else { 107 });
                c.glyph(rect(b.x + 3, b.y, 30, b.h()), if i == 0 { 0xe80a } else { 0xe8b7 }, 16, accent);
                c.text(
                    rect(b.x + 33, b.y, b.w() - 37, b.h()),
                    group,
                    14,
                    if selected { accent } else { label },
                );
                hits.push((b, A::Group(i)));
            }
            if n < count {
                let b = rect(10, c.h - 46, 36, 36);
                c.glyph(b, 0xe712, 20, label);
                hits.push((b, A::Menu));
            }
        }
    }
    pub(super) fn on_bar(&self) -> bool {
        self.root.cfg().flag("ShowTopBar") && self.root.cfg().flag("TopBarRunningApps")
    }
    pub(super) fn pin(&self, path: &str) -> bool {
        self.root.pins().iter().any(|p| p.string().eq_ignore_ascii_case(path))
    }
    pub(super) fn pitch(&self) -> i32 {
        52 * self.dock_scale() / 100
    }
    pub(super) fn dock_actions(&self) -> Vec<Action> {
        let mut items = vec![A::Panel];
        items.extend((0..self.root.pins().len()).map(A::Pin));
        if !self.on_bar() && !self.root.cfg().get("Dock").flag("HideOpenApps") {
            items.extend(
                self.tasks
                    .iter()
                    .enumerate()
                    .filter(|(_, t)| {
                        !self
                            .root
                            .pins()
                            .iter()
                            .any(|p| self.worker.target(p.string()).eq_ignore_ascii_case(&t.path))
                    })
                    .map(|(i, _)| A::Task(i)),
            );
        }
        let d = self.root.cfg().get("Dock");
        if !d.flag("HideSystemTray") {
            items.push(A::DockTray);
        }
        if !d.flag("HideQuickSettings") {
            items.push(A::DockQuick);
        }
        items.push(A::Settings);
        items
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
                .position(|a| matches!(a, A::DockTray | A::DockQuick | A::Settings))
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
            let b = rect(8 + j as i32 * pitch, 5, pitch, c.h - 10);
            let hover = self.hover[DOCK] == action;
            let settings = self.root.cfg().get("Dock");
            let (r, angle) = self.animation.dock_pose(j, b, settings.flag("ShowReflection"));
            self.animation.decoration(c, b, hover);
            match action {
                A::Panel => animation::rotate(c, r, angle, || c.icon(r, self.logo)),
                A::DockTray | A::DockQuick => animation::rotate(c, r, angle, || {
                    let tray = action == A::DockTray;
                    c.fill(r, (r.w() / 4).max(3), if tray { 0x376fbd } else { 0x425b82 });
                    c.glyph(r, if tray { 0xe70e } else { 0xe9e9 }, r.w() * 3 / 5, 0xffffff);
                }),
                A::Settings | A::More => animation::rotate(c, r, angle, || {
                    let gear = action == A::Settings;
                    c.tint(r, (r.w() / 4).max(3), 0x263954, 193);
                    c.glyph(r, if gear { 0xe713 } else { 0xe712 }, r.w() * 2 / 3, 0xffffff);
                }),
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
                        let lift = self.effects.lift().min((r.y - 2).max(0));
                        r.y -= lift;
                        r.bottom -= lift;
                    }
                    let app = self.effects.icon(self.root.apps(), target);
                    animation::rotate(c, r, angle, || icon(c, &mut self.worker, r, target, app));
                    animation::reflection(c, r, settings);
                    if unread {
                        c.fill(rect(r.right - 8, r.y, 10, 10), 5, 0xf24962);
                    }
                    if task.is_some() {
                        c.fill(rect(b.x + pitch / 2 - 3, c.h - 9, 6, 4), 2, 0x2464c4);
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
        let defaults = if cfg.text("TopBarCity").is_empty() { 127 } else { 127 | 1024 };
        cfg.num("TopBarItems", defaults) & 0xf7f
    }
    pub(super) fn bar(&mut self, c: &Canvas, hits: &mut Hits) {
        self.draw_bar(c, hits, widget_icon);
    }
}
