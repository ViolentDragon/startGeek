use super::*;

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
        if !self.index.note.is_empty() {
            c.text(rect(348, 8, 405, 34), self.index.note, 13, label);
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
        let mut enabled = [false; 28];
        if self.view.len() > capacity || self.letter != 0 {
            for a in self.root.apps() {
                enabled[crate::data::initial(a.text("Name")) as usize] = true;
            }
            for (n, &available) in enabled.iter().enumerate() {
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
        let scale = self.root.cfg().get("Dock").num("Scale", 100);
        52 * (if scale == 0 { 100 } else { scale.clamp(70, 140) }) / 100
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
            items.truncate(count.saturating_sub(2));
            items.extend([A::More, A::Settings]);
        }
        c.box_at(rect(0, 0, c.w, c.h), 19, 0xe1eaf7, 0xffffff);
        for (j, action) in items.into_iter().enumerate() {
            let b = rect(8 + j as i32 * pitch, 5, pitch, c.h - 10);
            let hover = self.hover[DOCK] == action;
            if hover {
                c.fill(b, 12, 0xf7faff);
            }
            let zoom = hover && !self.root.cfg().get("Dock").flag("DisableMagnification");
            let r = rect(b.x, b.y + if zoom { 1 } else { 5 }, pitch, pitch).inset(if zoom { 2 } else { 6 });
            match action {
                A::Panel => c.icon(r, self.logo),
                A::Settings => c.glyph(r, 0xe713, pitch * 3 / 5, 0x405674),
                A::More => c.glyph(r, 0xe712, 21, 0x405674),
                A::Pin(_) | A::Task(_) => {
                    let target = match action {
                        A::Pin(i) => self.root.pins()[i].string(),
                        A::Task(i) => &self.tasks[i].path,
                        _ => "",
                    };
                    let app = self.root.apps().iter().find(|a| a.text("Target") == target);
                    icon(c, &mut self.worker, r, target, app);
                    let target = self.worker.target(target);
                    if !self.on_bar()
                        && self.tasks.iter().any(|t| {
                            t.path.eq_ignore_ascii_case(target)
                                && t.windows.iter().any(|h| self.attention.contains(h))
                        })
                    {
                        c.fill(rect(r.right - 8, r.y, 10, 10), 5, 0xf24962);
                    }
                    if self.tasks.iter().any(|t| t.path.eq_ignore_ascii_case(target)) {
                        c.fill(rect(b.x + pitch / 2 - 3, c.h - 9, 6, 4), 2, 0x2464c4);
                    }
                }
                _ => {}
            }
            hits.push((b, action));
        }
    }
    pub(super) fn island(&self, c: &Canvas, hits: &mut Hits) {
        c.fill(rect(0, 0, c.w, c.h), 0, 0x07090e);
        let t = time();
        let todos = self.root.cfg().get("IslandTodos").array();
        let left = todos.iter().filter(|v| !v.flag("Done")).count();
        c.fill(rect(15, 14, 8, 8), 4, 0x69d8c2);
        c.bold(rect(32, 0, 72, 36), &format!("{:02}:{:02}", t.hour, t.minute), 16, 0xf0f4ff);
        c.text(rect(103, 0, 86, 36), &format!("{}月{}日", t.month, t.day), 13, 0xbccbe6);
        if !self.expanded {
            hits.push((rect(0, 0, c.w, c.h), A::Panel));
            return;
        }
        c.bold(rect(18, 42, 195, 32), &format!("待办事项  ·  {left}"), 15, 0xf3f7ff);
        for (idx, action) in [A::Panel, A::NewTodo, A::Page(2)].into_iter().enumerate() {
            let b = rect(c.w - 128 + idx as i32 * 38, 10, 32, 32);
            c.glyph(b, [0xe71d, 0xe710, 0xe713][idx], 16, 0xe1ebff);
            hits.push((b, action));
        }
        if todos.is_empty() {
            c.center(rect(0, 90, c.w, 54), "点击右上角 ＋ 添加待办", 14, 0x9ba9c2);
        }
        for (i, item) in todos.iter().take(4).enumerate() {
            let b = rect(14, 77 + i as i32 * 33, c.w - 28, 30);
            if self.hover[ISLAND] == A::Todo(i) {
                c.fill(b, 7, 0x192235);
            }
            let done = item.flag("Done");
            c.glyph(rect(b.x, b.y, 28, 30), if done { 0xe73d } else { 0xecca }, 15, 0x69d8c2);
            c.text(
                rect(48, b.y, c.w - 64, 30),
                item.text("Text"),
                14,
                if done { 0x78849c } else { 0xf3f7ff },
            );
            hits.push((b, A::Todo(i)));
        }
    }
    pub(super) fn ordering(&self) -> [Vec<String>; 2] {
        let mut sides: [Vec<String>; 2] = Default::default();
        let order = self.root.cfg().get("TopBarOrder");
        for (i, key) in ["Left", "Right"].iter().enumerate() {
            for path in order.get(key).array() {
                if !sides.iter().flatten().any(|p| p.eq_ignore_ascii_case(path.string())) {
                    sides[i].push(path.string().to_owned());
                }
            }
        }
        for task in &self.tasks {
            if !sides.iter().flatten().any(|p| p.eq_ignore_ascii_case(&task.path)) {
                sides[0].push(task.path.clone());
            }
        }
        sides
    }
    pub(super) fn bar(&mut self, c: &Canvas, hits: &mut Hits) {
        c.fill(rect(0, 0, c.w, c.h), 0, 0x455872);
        let launcher = rect(5, 1, 82, 32);
        c.glyph(rect(9, 0, 26, 34), 0xe80a, 15, 0xffffff);
        c.text(rect(39, 0, 48, 34), "应用", 14, 0xffffff);
        hits.push((launcher, A::Panel));
        let t = time();
        let date = format!("{}年{}月{}日     {:02}:{:02}", t.year, t.month, t.day, t.hour, t.minute);
        let width = 216;
        let (mut begin, mut end) = (90, c.w - 14);
        let sides = self.ordering().map(|paths| {
            paths
                .iter()
                .filter_map(|p| self.tasks.iter().position(|v| v.path.eq_ignore_ascii_case(p)))
                .collect::<Vec<_>>()
        });
        let pitch = 34;
        let joined = self.on_bar()
            && (sides[0].len() as i32 * pitch > c.w / 2 - width / 2 - begin
                || sides[1].len() as i32 * pitch > end - c.w / 2 - width / 2);
        let x = if joined {
            end -= width;
            end
        } else {
            (c.w - width) / 2
        };
        c.center(rect(x, 0, width, 34), &date, 14, 0xffffff);
        if !self.on_bar() {
            return;
        }
        let max = ((end - begin) / pitch).max(0) as usize;
        let more = max < self.tasks.len();
        let total = max.saturating_sub(more as usize);
        for (j, side) in sides.iter().enumerate() {
            if !joined && j == 1 {
                begin = end - side.len() as i32 * pitch;
            }
            for &i in side {
                if hits.len() > total {
                    break;
                }
                let b = rect(begin, 0, pitch, 34);
                if self.hover[BAR] == A::Task(i) {
                    c.fill(b.inset(1), 8, 0x687b94);
                }
                icon(c, &mut self.worker, b.inset(5), &self.tasks[i].path, None);
                if self.tasks[i].windows.iter().any(|h| self.attention.contains(h)) {
                    c.fill(rect(b.right - 10, b.y + 2, 9, 9), 5, 0xf24962);
                }
                if self.tasks[i].windows.len() > 1 {
                    c.fill(rect(b.x + 12, 30, 10, 2), 1, 0xffffff);
                }
                hits.push((b, A::Task(i)));
                begin += pitch;
            }
        }
        if more {
            let b = rect(begin, 0, pitch, 34);
            c.glyph(b, 0xe712, 17, 0xffffff);
            hits.push((b, A::More));
        }
    }
}
