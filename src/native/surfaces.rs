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
        self.animation.dock_backdrop(c, pitch);
        for (j, action) in items.into_iter().enumerate() {
            let b = rect(8 + j as i32 * pitch, 5, pitch, c.h - 10);
            let hover = self.hover[DOCK] == action;
            let settings = self.root.cfg().get("Dock");
            let (r, angle) = self.animation.dock_pose(j, b, settings.flag("ShowReflection"));
            self.animation.decoration(c, b, hover);
            match action {
                A::Panel => animation::rotate(c, r, angle, || c.icon(r, self.logo)),
                A::Settings => animation::rotate(c, r, angle, || c.glyph(r, 0xe713, r.w() * 4 / 5, 0x405674)),
                A::More => animation::rotate(c, r, angle, || c.glyph(r, 0xe712, r.w() / 2, 0x405674)),
                A::Pin(_) | A::Task(_) => {
                    let target = match action {
                        A::Pin(i) => self.root.pins()[i].string(),
                        A::Task(i) => &self.tasks[i].path,
                        _ => "",
                    };
                    let app = self.root.apps().iter().find(|a| a.text("Target") == target);
                    animation::rotate(c, r, angle, || icon(c, &mut self.worker, r, target, app));
                    animation::reflection(c, r, settings);
                    let target = self.worker.target(target);
                    if !self.on_bar()
                        && self
                            .tasks
                            .iter()
                            .enumerate()
                            .any(|(idx, t)| t.path.eq_ignore_ascii_case(target) && self.task_unread(idx))
                    {
                        c.fill(rect(r.right - 8, r.y, 10, 10), 5, 0xf24962);
                    }
                    if self.tasks.iter().any(|t| t.path.eq_ignore_ascii_case(target)) {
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
    }
    pub(super) fn island(&self, c: &Canvas, hits: &mut Hits) {
        c.fill(rect(0, 0, c.w, c.h), 0, 0x07090e);
        let unread = self.unread();
        if c.h < 27 || c.w < 185 {
            c.fill(rect(c.w / 2 - 18, c.h / 2 - 1, 36, 2), 1, 0x63738a);
            if unread > 0 {
                c.fill(rect(c.w - 17, c.h / 2 - 3, 6, 6), 3, 0xf24962);
            }
            hits.push((rect(0, 0, c.w, c.h), A::Panel));
            return;
        }
        let cfg = self.root.cfg();
        let detached = cfg.flag("RustPet");
        let pinned = cfg.flag("IslandAlwaysVisible");
        let start = if pinned && !detached { 70 } else { 14 };
        let end = if !pinned && !detached { c.w - 70 } else { c.w - 9 };
        let expanded = self.expanded && c.w >= 360;
        if !expanded {
            hits.push((rect(0, 0, c.w, c.h), A::Panel));
        }
        let busy = self.pet.header(c, hits, pinned, expanded, detached);
        if !busy {
            let t = time();
            c.bold(rect(start, 0, 56, 36), &format!("{:02}:{:02}", t.hour, t.minute), 16, 0xf0f4ff);
            if expanded || unread == 0 {
                c.text(rect(start + 56, 0, 74, 36), &format!("{}月{}日", t.month, t.day), 13, 0xbccbe6);
            } else {
                let b = rect(end - 46, 7, 42, 21);
                c.fill(b, 10, 0xe04e68);
                c.center(b, &if unread > 99 { "99+".to_string() } else { unread.to_string() }, 12, 0xffffff);
                hits.push((b, A::Inbox(0)));
            }
            if expanded {
                for (idx, (action, glyph)) in [
                    (A::Inbox(0), 0xe715),
                    (A::Phone(0), 0xe8ea),
                    (A::Panel, 0xe71d),
                    (A::NewTodo, 0xe710),
                    (A::Page(2), 0xe713),
                ]
                .into_iter()
                .enumerate()
                {
                    let b = rect(end - 165 + idx as i32 * 33, 2, 32, 32);
                    if self.hover[ISLAND] == action {
                        c.fill(b, 10, 0x1e2a3d);
                    }
                    c.glyph(b, glyph, 16, 0xe1ebff);
                    if idx == 0 && unread > 0 {
                        c.fill(rect(b.right - 10, 4, 8, 8), 4, 0xf24962);
                    }
                    hits.push((b, action));
                }
            }
        }
        if !expanded {
            return;
        }
        let todos = cfg.get("IslandTodos").array();
        let left = todos.iter().filter(|v| !v.flag("Done")).count();
        c.bold(rect(18, 42, 195, 32), &format!("待办事项  ·  {left}"), 15, 0xf3f7ff);
        for (idx, (glyph, label)) in
            [(0xe753, self.weather_label()), (0xe900, "新闻".into()), (0xe787, "日历".into())]
                .into_iter()
                .enumerate()
        {
            let w = if idx == 0 { 106 } else { 60 };
            let x = c.w - 14 - [226, 120, 60][idx];
            let b = rect(x, 43, w, 30);
            let action = A::Widget(idx);
            if self.hover[ISLAND] == action {
                c.fill(b, 8, 0x192235);
            }
            widget_icon(c, rect(x, 43, 24, 30), glyph, 14, 0xbccbe6);
            c.text(rect(x + 24, 43, w - 27, 30), &label, 12, 0xbccbe6);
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
    pub(super) fn split_bar(&self) -> bool {
        self.on_bar() && self.root.cfg().flag("TopBarSplitApps")
    }
    pub(super) fn bar_items(&self) -> [Vec<Action>; 2] {
        if !self.on_bar() {
            return Default::default();
        }
        let [mut left, right] = self.ordering().map(|paths| {
            paths
                .iter()
                .filter_map(|p| self.tasks.iter().position(|v| v.path.eq_ignore_ascii_case(p)).map(A::Task))
                .collect::<Vec<_>>()
        });
        if self.split_bar() {
            left.extend(right);
            left.retain(|a| match a {
                A::Task(i) => !self
                    .root
                    .pins()
                    .iter()
                    .any(|p| self.worker.target(p.string()).eq_ignore_ascii_case(&self.tasks[*i].path)),
                _ => true,
            });
            [left, (0..self.root.pins().len()).map(A::Pin).collect()]
        } else {
            [left, right]
        }
    }
    pub(super) fn bar(&mut self, c: &Canvas, hits: &mut Hits) {
        self.bar_pulsing = false;
        c.fill(rect(0, 0, c.w, c.h), 0, 0x455872);
        let launcher = rect(5, 1, 82, 32);
        c.glyph(rect(9, 0, 26, 34), 0xe80a, 15, 0xffffff);
        c.text(rect(39, 0, 48, 34), "应用", 14, 0xffffff);
        hits.push((launcher, A::Panel));
        let t = time();
        let sides = self.bar_items();
        let count = (sides[0].len() + sides[1].len()) as i32;
        let crowded = 90 + 200 + 326 + count * 34 > c.w - 14;
        let compact = 90 + 68 + 212 + count * 32 > c.w - 14;
        let mut begin = 90;
        let mut end = c.w - 14;
        for (action, glyph, text, width) in
            [(A::Widget(0), 0xe753, self.weather_label(), 120), (A::Widget(1), 0xe900, "新闻".into(), 80)]
        {
            let b = rect(begin, 0, if crowded { 34 } else { width }, 34);
            if self.hover[BAR] == action {
                c.fill(b.inset(1), 8, 0x687b94);
            }
            widget_icon(c, rect(begin, 0, 34, 34), glyph, 16, 0xffffff);
            if !crowded {
                c.text(rect(begin + 32, 0, width - 35, 34), &text, 14, 0xffffff);
            }
            hits.push((b, action));
            begin += b.w();
        }
        let clock = format!("{:02}:{:02}", t.hour, t.minute);
        let (date, width) = if compact {
            (clock, 64)
        } else {
            let lunar = if crowded { String::new() } else { self.lunar_label() };
            let (suffix, width) =
                if lunar.is_empty() { (String::new(), 212) } else { (format!(" （{lunar}）"), 326) };
            (format!("{}年{}月{}日{suffix}     {clock}", t.year, t.month, t.day), width)
        };
        let pitch = if compact && count > 0 { ((end - begin - width) / count).clamp(26, 34) } else { 34 };
        let joined = self.on_bar()
            && (sides[0].len() as i32 * pitch > c.w / 2 - width / 2 - begin
                || sides[1].len() as i32 * pitch > end - c.w / 2 - width / 2);
        let x = if joined {
            end -= width;
            end
        } else {
            (c.w - width) / 2
        };
        let date_box = rect(x, 0, width, 34);
        if self.hover[BAR] == A::Widget(2) {
            c.fill(date_box.inset(1), 8, 0x687b94);
        }
        c.center(date_box, &date, 14, 0xffffff);
        hits.push((date_box, A::Widget(2)));
        if !self.on_bar() {
            return;
        }
        let max = ((end - begin) / pitch).max(0) as usize;
        let more = max < count as usize;
        let split = self.split_bar();
        let foreground = if split { unsafe { GetForegroundWindow() } } else { 0 };
        let mut remaining = max.saturating_sub(more as usize);
        let reserved = if more && self.split_bar() { sides[1].len().min(remaining / 2) } else { 0 };
        for (j, side) in sides.iter().enumerate() {
            if !joined && j == 1 {
                begin = end - side.len() as i32 * pitch;
            }
            for &action in side {
                if remaining == 0 || j == 0 && remaining <= reserved {
                    break;
                }
                let b = rect(begin, 0, pitch, 34);
                let (path, task) = match action {
                    A::Task(i) => (self.tasks[i].path.as_str(), Some(i)),
                    A::Pin(i) => {
                        let path = self.root.pins()[i].string();
                        (
                            path,
                            self.tasks
                                .iter()
                                .position(|a| a.path.eq_ignore_ascii_case(self.worker.target(path))),
                        )
                    }
                    _ => continue,
                };
                let unread = task.is_some_and(|i| self.task_unread(i));
                let active = foreground != 0
                    && task.is_some_and(|i| {
                        self.tasks[i].windows.contains(&foreground) && unsafe { IsIconic(foreground) == 0 }
                    });
                let background = match (self.hover[BAR] == action, active) {
                    (true, _) => 0x687b94,
                    (_, true) => 0x596f8b,
                    _ => 0x455872,
                };
                if active || self.hover[BAR] == action {
                    c.fill(b.inset(1), 8, background);
                }
                let image = rect(begin + (pitch - 24) / 2, 5, 24, 24);
                icon(c, &mut self.worker, image, path, None);
                if unread && !self.animation.reduced {
                    self.bar_pulsing = true;
                    let alpha = [0, 22, 74, 112, 74, 22][self.tick % 6];
                    c.tint(image, 0, background, alpha);
                }
                if unread {
                    c.fill(rect(b.right - 10, b.y + 2, 9, 9), 5, 0xf24962);
                }
                if task.is_some_and(|i| split || self.tasks[i].windows.len() > 1) {
                    let (width, color) = if active { (16, 0x87dcff) } else { (10, 0xffffff) };
                    c.fill(rect(b.x + (pitch - width) / 2, 30, width, 2), 1, color);
                }
                hits.push((b, action));
                remaining -= 1;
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
