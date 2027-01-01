//! Main.xaml, Launcher.CreatePanel / UpdateTabs / MeasureTiles.
//! The three rails occupy the original 44 DIP edge insets, never grid columns.
use super::*;
use crate::panel::{self, Panel, Viewport};

pub(super) fn thumb(track: Rect, v: &Viewport) -> (i32, i32) {
    let height = (track.h() * v.rows / (v.rows + v.last)).max(18);
    let y = (track.h() - height) as i64 * v.top as i64 / v.last.max(1) as i64;
    (track.y + y as i32, height)
}

fn label_size(theme: &Value) -> i32 {
    match theme.num("LabelSize", 14) {
        n @ 10..=20 => n,
        _ => 14,
    }
}
impl App {
    pub(super) fn measure_tiles(&self) -> Viewport {
        let b = client(self.windows[PANEL]);
        let line = label_size(self.root.cfg().get("Appearance")) + 4;
        let mut v = Viewport {
            width: (scale(b.w(), 1. / self.dpi) - 90) as f64,
            height: (scale(b.h(), 1. / self.dpi) - 90) as f64,
            row_height: (70 + line * 2).max(108) as f64,
            count: self.view.len() as i32,
            ..Default::default()
        };
        panel::qige_viewport(&mut v);
        v.top = self.offset as i32 / v.columns;
        panel::qige_viewport(&mut v);
        v
    }
    pub(super) fn grid(&self) -> (usize, usize) {
        let v = self.measure_tiles();
        (v.columns as usize, v.rows as usize)
    }
    pub(super) fn panel_layout(&self) -> Panel {
        let cfg = self.root.cfg();
        let mut p = Panel {
            mode: cfg.num("TabMode", 0),
            flags: i32::from(!self.groups.is_empty())
                | (i32::from(self.groups.iter().any(|g| !g.is_empty())) << 1)
                | (i32::from(self.searching && self.full_search()) << 2)
                | (i32::from(self.searching) << 3)
                | (i32::from(!cfg.flag("HideSettingsButton")) << 4),
            ..Default::default()
        };
        panel::qige_panel(&mut p);
        p
    }
    fn search_frame(&self, p: &Panel) -> Rect {
        let b = client(self.windows[PANEL]);
        let w = scale(b.w(), 1. / self.dpi);
        let h = scale(b.h(), 1. / self.dpi);
        let width = (w - 2 - p.search_start - p.search_end).clamp(200, 700);
        rect(
            (w + p.search_start - p.search_end - width) / 2,
            if p.search_row == 2 { h - 43 } else { 3 },
            width - 175,
            40,
        )
    }
    pub(super) fn search_edit(&self) -> Rect {
        // Keep EDIT focused for the initial keystroke and IME while SearchBar has opacity zero.
        if !self.searching {
            return rect(-2, -2, 1, 1);
        }
        let b = self.search_frame(&self.panel_layout());
        rect(b.x + 37, b.y + 9, (b.w() - 75).max(1), 22)
    }
    pub(super) fn set_search_visible(&mut self, on: bool) {
        if self.searching == on {
            return;
        }
        self.searching = on;
        if on {
            let hint = wide(if self.full_search() {
                "输入文件名，在 Everything 索引中搜索"
            } else {
                "搜索软件名称或入口文件名"
            });
            unsafe {
                SendMessageW(self.controls[0], 0x1501, 1, hint.as_ptr() as H);
            }
        }
        let b = self.search_edit().scaled(self.dpi);
        unsafe {
            SetWindowPos(self.controls[0], 0, b.x, b.y, b.w(), b.h(), 0x14);
        }
        redraw(self.windows[PANEL]);
    }
    pub(super) fn search_focus(&mut self) {
        self.browsing = false;
        if !self.testing {
            unsafe {
                SetFocus(self.controls[0]);
            }
        }
    }
    pub(super) fn leave_query_editor(&mut self) -> bool {
        if !self.searching || self.query.is_empty() || self.composing || self.browsing {
            return false;
        }
        self.browsing = true;
        if !self.testing {
            unsafe {
                SetFocus(self.windows[PANEL]);
            }
        }
        true
    }
    pub(super) fn reset_search(&mut self) {
        let changed = self.full_search() || self.letter != 0 || !self.query.is_empty();
        self.composing = false;
        self.scope = None;
        self.letter = 0;
        self.query.clear();
        set_text(self.controls[0], "");
        self.set_search_visible(false);
        if changed {
            self.filter();
        }
        self.search_focus();
    }
    fn toolbar(&self, c: &Canvas, hits: &mut Hits, p: &Panel, v: &Viewport, accent: u32) {
        for (y, glyph, action, size) in [(3, 0xe711, A::Close, 12), (c.h - 43, 0xe713, A::Settings, 15)] {
            if action == A::Settings && p.flags & 16 == 0 {
                continue;
            }
            let r = rect(c.w - 45, y, 40, 40);
            c.box_at(r.inset(7), 13, if self.hover[PANEL] == action { 0xffffff } else { 0xf8faff }, 0xb7c4d5);
            c.glyph(r, glyph, size, 0x24314a);
            hits.push((r, action));
        }
        if v.last > 0 {
            let pager = rect(c.w - 1 - p.status_end - 132, c.h - 39, 132, 32);
            c.tint(pager, 11, 0xf9fbff, 239);
            let number = if v.pages < 1000 {
                format!("{} / {}", v.page, v.pages)
            } else {
                format!("{}/{}", v.page, v.pages)
            };
            c.center(rect(pager.x + 28, pager.y, 76, 32), &number, 13, 0x24314a);
            for (x, g, a, on) in [
                (pager.x, 0xe76b, A::Turn(-1), v.top > 0),
                (pager.right - 34, 0xe76c, A::Turn(1), v.top < v.last),
            ] {
                let button = rect(x, pager.y, 34, 32);
                if on {
                    if self.hover[PANEL] == a {
                        c.fill(button.inset(3), 8, 0xe1eaf8);
                    }
                    hits.push((button, a));
                }
                c.glyph(button, g, 14, if on { accent } else { 0x98a3b7 });
            }
        }
        if !self.searching {
            return;
        }
        let b = self.search_frame(p);
        let full = self.full_search();
        c.box_at(b, 13, 0xf9fbff, if self.browsing { 0xd5dfef } else { accent });
        c.glyph(rect(b.x + 10, b.y, 24, b.h()), 0xe721, 15, 0x637998);
        let draw_edit = self.glass_opacity().is_some();
        #[cfg(native_test)]
        let draw_edit = draw_edit || check::capturing();
        if draw_edit {
            c.draw_editor(self.controls[0], self.search_edit());
        }
        let r = rect(b.right - 38, b.y + 4, 34, 32);
        if self.hover[PANEL] == A::Clear {
            c.fill(r.inset(3), 8, 0xe1eaf8);
        }
        c.glyph(r, 0xe711, 11, 0x56627a);
        hits.push((r, A::Clear));
        let scope = rect(b.right + 9, b.y, 166, 40);
        c.box_at(scope, 13, 0xf9fbff, 0xd5dfef);
        for (i, text) in ["仅已收纳", "全盘搜索"].into_iter().enumerate() {
            let r = rect(scope.x + 3 + i as i32 * 80, scope.y + 3, 80, 34);
            let action = A::SearchScope(i == 1);
            let selected = full == (i == 1);
            if selected || self.hover[PANEL] == action {
                c.fill(r, 10, if selected { accent } else { 0xe1eaf8 });
            }
            c.center(r, text, 13, if selected { 0xffffff } else { 0x354961 });
            hits.push((r, action));
        }
        let summary = if self.index.note.is_empty() {
            format!("{} 项", v.count)
        } else if self.index.note == "未连接" {
            "未连接".into()
        } else {
            "搜索中…".into()
        };
        let status = rect(15, c.h - 37, 74, 28);
        c.tint(status, 11, 0xf9fbff, 239);
        c.center(status, &summary, 13, 0x24314a);
    }
    fn alphabet_rail(&self, c: &Canvas, hits: &mut Hits, v: &Viewport, accent: u32) {
        let flags = crate::controls::qige_panel_controls(
            v.top,
            v.last,
            self.searching as i32,
            (self.letter != 0) as i32,
        );
        if v.last > 0 {
            let track = rect(c.w - 42, 45, 12, c.h - 90);
            let (y, thumb) = thumb(track, v);
            c.tint(rect(track.x + 5, track.y, 3, track.h()), 1, 0x8c9db4, 68);
            let hot = self.hover[PANEL] == A::Rail || matches!(self.drag, Some((PANEL, A::Rail, _)));
            c.fill(rect(track.x + 3, y, 6, thumb), 3, if hot { accent } else { 0x8a9bb2 });
            hits.push((track, A::Rail));
        }
        if flags & 1 == 0 {
            return;
        }
        let now = Instant::now();
        let height = c.h - 102;
        for n in 1..=26 {
            let y = 51 + (n - 1) * height / 26;
            let b = rect(c.w - 28, y, 22, 51 + n * height / 26 - y);
            let active = n == self.letter;
            let enabled = self.alphabet[n as usize];
            let mut color = crate::controls::COLORS[n as usize - 1];
            if !enabled {
                color = ((color >> 1) & 0x7f7f7f) + 0x777777;
            }
            let scale = 1. + 0.55 * self.letter_progress(n, now);
            let font = (if active { 14. } else { 12. } * scale).round() as i32;
            c.center(b, char::from(64 + n as u8).encode_utf8(&mut [0; 4]), font, color);
            if active || self.hover[PANEL] == A::Letter(n) {
                c.fill(rect(b.x + 6, b.bottom - 3, 10, 1), 0, color);
            }
            if enabled {
                hits.push((b, A::Letter(n)));
            }
        }
    }
    fn group_rail(&mut self, c: &Canvas, hits: &mut Hits, p: &Panel, accent: u32) {
        if p.visible == 0 {
            return;
        }
        let side = p.group_row == 1;
        let top = p.group_row == 0;
        let room = if side { c.h - 90 } else { c.w - 2 * p.group_inset - 2 };
        let upright = |title: &str| title.chars().any(|ch| ('\u{2e80}'..='\u{9fff}').contains(&ch));
        let measure = |i: usize| {
            let title = name(&self.groups[i]);
            let count = self.group_counts.get(i).copied().unwrap_or(0);
            let vertical = side && upright(title);
            let text = title
                .chars()
                .map(|ch| {
                    if vertical {
                        16
                    } else if ch.is_ascii() {
                        8
                    } else if side {
                        16
                    } else {
                        13
                    }
                })
                .sum::<i32>();
            let badge = (count.max(1).ilog10() as i32 * 7 + 17).max(21);
            ((54 + text + badge).min(room - 70), badge, count)
        };
        let total = (0..self.groups.len()).map(|i| measure(i).0).sum::<i32>();
        let overflow = total + 10 > room;
        let length = (total + 10).min(room);
        let start = (if side { c.h } else { c.w } - length) / 2;
        let extent = |pos, len| {
            if side {
                rect(1, pos, 36, len)
            } else {
                rect(pos, if top { 1 } else { c.h - 37 }, len, 36)
            }
        };
        let rail = extent(start, length);
        c.tint(rail, 14, 0xf9fbff, 223);
        let pad = if overflow { 31 } else { 5 };
        let room = length - 2 * pad;
        self.group_scroll = self.group_scroll.clamp(0, (total - room).max(0));
        if overflow {
            for (pos, delta, g) in [
                (start + 2, -room, if side { 0xe70e } else { 0xe76b }),
                (start + length - 28, room, if side { 0xe70d } else { 0xe76c }),
            ] {
                let b = extent(pos, 26);
                c.glyph(b, g, 12, 0x405672);
                hits.push((b, A::ScrollGroups(delta)));
            }
        }
        let mut pos = start + pad - self.group_scroll;
        for i in 0..self.groups.len() {
            let (len, badge, count) = measure(i);
            if pos >= start + pad + room {
                break;
            }
            let first = pos;
            pos += len;
            if pos <= start + pad {
                continue;
            }
            let begin = first.max(start + pad);
            let end = pos.min(start + pad + room);
            if end - begin < 44 {
                continue;
            }
            let mut b = extent(begin + 1, end - begin - 2);
            if side {
                b.x += 3;
                b.right -= 3;
            } else {
                b.y += 3;
                b.bottom -= 3;
            }
            let a = A::Group(i + 1);
            let selected = self.group == i + 1;
            if selected {
                c.box_at(b, 10, 0xf0f6ff, 0x94b5e6);
            } else if self.hover[PANEL] == a {
                c.tint(b, 10, 0xffffff, 140);
            }
            let color = if selected { 0x174b9a } else { 0x24314a };
            let icon = if side { rect(b.x, b.y + 6, 30, 16) } else { rect(b.x + 9, b.y, 16, 30) };
            c.folder_mark(icon, accent, selected, false);
            let count_box = if side {
                rect(b.x + 2, b.bottom - 24, 26, 18)
            } else {
                rect(b.right - badge - 9, b.y + 6, badge, 18)
            };
            if end - begin >= 60 {
                c.fill(count_box, 6, if selected { 0xd3e6ff } else { 0xe8eff9 });
                c.center(count_box, &count.to_string(), 12, if selected { 0x174b9a } else { 0x405672 });
            }
            let title = name(&self.groups[i]);
            if side && !upright(title) {
                let length = (count_box.y - b.y - 31).max(1);
                let area = rect(b.x + (b.w() - length) / 2, b.y + 26 + length / 2 - 10, length, 20);
                animation::rotate(c, area, 90., || c.center(area, title, 13, color));
            } else if side {
                let mut y = b.y + 29;
                for ch in title.chars() {
                    if y + 16 > count_box.y {
                        break;
                    }
                    c.center(rect(b.x, y, b.w(), 16), ch.encode_utf8(&mut [0; 4]), 13, color);
                    y += 16;
                }
            } else {
                c.text(rect(b.x + 32, b.y, (count_box.x - b.x - 38).max(0), 30), title, 13, color);
            }
            hits.push((b, a));
        }
    }
    fn empty_view(&self, c: &Canvas, hits: &mut Hits, accent: u32) {
        let (title, description, button, action) = if self.searching && self.full_search() {
            if self.index.note == "未连接" {
                (
                    "连接 Everything 后搜索全盘软件",
                    "请启动 Everything。使用命名实例时，可在设置中填写实例名。",
                    "启动 Everything",
                    A::StartIndex,
                )
            } else if self.query.trim().is_empty() {
                ("查找电脑上的软件", "输入名称，搜索已索引的软件启动器。", "", A::None)
            } else if !self.index.note.is_empty() {
                return;
            } else {
                (
                    "没有找到匹配的软件",
                    "试试更短的文件名，并确认目标目录已被 Everything 索引。",
                    "清除搜索",
                    A::Clear,
                )
            }
        } else if self.searching {
            ("没有找到匹配的软件", "试试更短的名称，或清除搜索查看原来的列表。", "清除搜索", A::Clear)
        } else if self.group != 0 {
            (
                "这个分组还是空的",
                "把软件或快捷方式拖到分组标签上，即可收纳到此组。",
                "查看全部软件",
                A::Group(0),
            )
        } else {
            ("还没有收纳软件", "可以扫描文件夹，也可以从开始菜单添加软件。", "打开软件管理", A::Settings)
        };
        let h = if button.is_empty() { 130 } else { 177 };
        let b = rect((c.w - 388) / 2, (c.h - h) / 2, 388, h);
        c.box_at(b, 18, 0xf9fbff, 0xd5dfef);
        c.icon(rect(b.x + 24, b.y + 22, 22, 22), self.logo);
        c.bold(rect(b.x + 56, b.y + 20, 310, 26), title, 17, 0x24314a);
        c.paragraph(rect(b.x + 24, b.y + 56, 340, 44), description, 14, 0x637998);
        if !button.is_empty() {
            let r = rect(b.x + 24, b.bottom - 59, 138, 36);
            c.fill(r, 10, accent);
            c.center(r, button, 14, 0xffffff);
            hits.push((r, action));
        }
    }
    pub(super) fn panel(&mut self, c: &Canvas, hits: &mut Hits) {
        let frame_time = Instant::now();
        self.observe_selection(frame_time);
        let cfg = self.root.cfg();
        let theme = cfg.get("Appearance");
        let wallpaper = theme.text("WallpaperId");
        let index = WALLS.iter().position(|w| w.1 == wallpaper).unwrap_or(0);
        let opacity = theme.num("Opacity", 32).clamp(0, 100);
        let color =
            |s: &str| u32::from_str_radix(s.trim_start_matches('#'), 16).ok().map(|rgb| rgb & 0xffffff);
        let bg = color(theme.text("BackgroundColor")).unwrap_or(PANEL_BASE);
        let fixed = color(theme.text("LabelColor"));
        let accent = color(theme.text("AccentColor")).unwrap_or(0x514b9e);
        let custom = match theme.get("BackgroundPng") {
            Value::Image(data) if wallpaper.is_empty() => Some(data.clone()),
            _ => None,
        };
        let transparency = theme.num("DesktopTransparency", 0);
        let fade = self.glass_opacity();
        let frame = self.wall.frame_for(c, index, custom, theme.num("Fit", 0), bg, opacity);
        let (fixed, mark) = if let Some(frame) = frame {
            c.background(Some(frame), bg);
            (fixed, fade)
        } else {
            // All tiles share one label contrast on the untextured first
            // frame. Premultiply the uniform background in the same fill.
            c.solid_background(bg, transparency, fade);
            (Some(fixed.unwrap_or_else(|| Canvas::solid_ink(bg, transparency))), None)
        };
        let size = label_size(theme);
        let mut p = self.panel_layout();
        let v = self.measure_tiles();
        if v.last > 0 && p.group_row == 2 {
            p.group_inset = p.group_inset.max(p.status_end + 140);
        }
        let tile = |k: i32| {
            let column = k % v.columns;
            let row = k / v.columns;
            let x = |i| 45 + i * (c.w - 90) / v.columns;
            let y = |i| 45 + i * (c.h - 90) / v.rows;
            let cell = rect(x(column) + 1, y(row), x(column + 1) - x(column) - 2, y(row + 1) - y(row));
            let y0 = cell.y + (cell.h() - 66 - 2 * (size + 4) - 2) / 2;
            let icon = rect(cell.x + (cell.w() - 60) / 2, y0 + 3, 60, 60);
            let text = rect(cell.x + 9, y0 + 67, cell.w() - 18, 2 * (size + 4));
            (cell, icon, text)
        };
        // LabelContrast samples the backdrop once, before painting any glyphs.
        let inks: Vec<u32> = if fixed.is_some() {
            Vec::new()
        } else {
            (0..v.visible).map(|k| c.ink(tile(k).2, transparency)).collect()
        };
        if let Some(fade) = mark {
            c.mark_backdrop(transparency, fade);
        }
        self.toolbar(c, hits, &p, &v, accent);
        self.alphabet_rail(c, hits, &v, accent);
        let apps = self.root.apps();
        let extra = &self.index.items;
        let item_at = |id: usize| {
            if id < apps.len() { &apps[id] } else { &extra[id - apps.len()] }
        };
        let visible = self.view.iter().skip(v.first as usize).take(v.visible as usize).copied();
        self.worker.begin_grid(v.visible as usize, visible.clone().map(|id| item_at(id).text("Target")));
        if self.tile_surface.as_ref().is_some_and(|s| s.dpi != c.dpi) {
            self.tile_surface = None;
        }
        for (k, id) in visible.enumerate() {
            let indexed = id >= apps.len();
            let item = item_at(id);
            let (b, mut icon, text) = tile(k as i32);
            let opacity = self.animation.tile_opacity(id, frame_time);
            if opacity > 0. {
                let lift = opacity.round() as i32;
                icon.y -= lift;
                icon.bottom -= lift;
                c.selection_ring(icon.inset(-3), accent, opacity);
            }
            let plate = self.tile_surface.get_or_insert_with(|| TileSurface::new(c.dpi));
            let path = item.text("Target");
            let mut drawn = false;
            if let Value::Image(bytes) = item.get("IconPng") {
                if let Some(pic) = self.worker.image(path, bytes) {
                    c.tile_surface(icon, plate, None);
                    c.picture(icon.inset(5), &pic.pic, 1);
                    drawn = true;
                }
            }
            if !drawn {
                let handle = self.worker.icon(path);
                c.tile_surface(icon, plate, (handle == 0).then_some(accent));
                if handle != 0 {
                    c.icon(icon.inset(5), handle);
                }
            }
            hits.push((b, A::Entry(id)));
            if indexed {
                let add = rect(b.right - 24, b.y, 24, 24);
                c.fill(add, 12, if self.hover[PANEL] == A::Collect(id) { accent } else { 0xffffff });
                c.glyph(add, 0xe710, 13, if self.hover[PANEL] == A::Collect(id) { 0xffffff } else { accent });
                hits.push((add, A::Collect(id)));
            } else if item.flag("IsNew") {
                let badge = rect(icon.right - 24, icon.y, 36, 16);
                c.box_at(badge, 8, 0xd42147, 0xffffff);
                c.center_bold(badge, "NEW", 10, 0xffffff);
            }
            c.app_label(text, item.text("Name"), size, fixed.unwrap_or_else(|| inks[k]));
        }
        self.worker.end_grid();
        if self.view.is_empty() {
            self.empty_view(c, hits, accent);
        }
        self.group_rail(c, hits, &p, accent);
    }
}
