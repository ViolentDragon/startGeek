//! Only paint the five visible rows. Selection is tracked by entry ID, not
//! row position, so scrolling and sorted results share the same actions.
use super::*;

fn scroll_mark(f: &mut Form, groups: bool, offset: usize, len: usize, enabled: bool) {
    let Some((track, thumb)) = rail_geometry(groups, offset, len) else { return };
    let active = enabled && (f.hot == A::Rail || f.pressed == A::Rail);
    if active {
        f.c.fill(rect(track.x + 3, track.y, 7, track.h()), 3, f.s.line);
    }
    let w = if active { 7 } else { 5 };
    let bar = rect(thumb.x + (thumb.w() - w) / 2, thumb.y, w, thumb.h());
    f.c.fill(bar, 3, if active { f.s.highlight } else { f.s.muted });
    if enabled {
        f.hits.push((track, A::Rail));
    }
}
fn header_button(f: &mut Form, b: Rect, id: usize, label: &str) {
    let a = A::Library(id);
    if f.hot == a {
        f.c.fill(b, 7, f.s.card);
    }
    f.c.center(b, label, 13, f.s.highlight);
    f.hits.push((b, a));
}
impl App {
    pub(in super::super) fn selection_count(&self) -> usize {
        self.chosen_len()
    }
    pub(in super::super) fn library_rows(&mut self, f: &mut Form) {
        let c = f.c;
        c.box_at(rect(217, 248, 735, 306), 14, f.s.card, f.s.stroke);
        c.fill(rect(218, 249, 733, 35), 7, f.s.soft);
        // The library owns the same viewport as the hidden launcher. Retire
        // pending requests for rows scrolled out of view, but keep unscoped
        // requests shared by the Dock, top bar and other windows.
        if self.editor.groups || self.editor.palette.is_some() {
            self.worker.begin_grid(0, std::iter::empty());
            self.worker.end_grid();
            if let Some(id) = self.editor.palette {
                self.icon_palette(f, id);
            } else {
                self.library_groups(f);
            }
            return;
        }
        let n = self.chosen_len();
        c.bold(rect(234, 249, 240, 35), "名称与位置", 12, f.s.body);
        c.text(rect(790, 249, 155, 35), "可直接拖入软件或快捷方式", 12, f.s.muted);
        if !self.view.is_empty() {
            self.finder_letters(c, f.hits, f.s.body, f.s.muted, f.s.accent);
        }
        let apps = self.root.apps();
        let rows = self.view.iter().copied().skip(self.offset).take(ROWS);
        self.worker.begin_grid(
            rows.len(),
            rows.clone().filter_map(|id| apps.get(id).map(|a| a.text("Target"))),
        );
        // The label rectangles don't touch the icons or other rows. Paint
        // all backgrounds first, then select each text font only once.
        let mut labels = [None; ROWS];
        for (row, i) in rows.enumerate() {
            let Some(entry) = apps.get(i) else { continue };
            let b = rect(223, 290 + row as i32 * 51, 660, 50);
            let toggle = A::Library(ITEM + i);
            let active = self.chosen(i);
            if active {
                c.box_at(b, 8, f.s.selected, f.s.selection_line);
            } else if f.hot == A::Entry(i) || f.hot == toggle {
                c.fill(b, 8, f.s.hover);
            }
            surfaces::software_icon(
                c,
                &mut self.worker,
                rect(234, b.y + 9, 32, 32),
                entry,
                f.s.soft,
                f.s.highlight,
            );
            if active {
                let mark = rect(253, b.y + 27, 17, 17);
                c.box_at(mark, 9, f.s.accent, 0xffffff);
                c.glyph(mark, 0xe73e, 11, 0xffffff);
            }
            let label = if entry.flag("AllOnly") { "仅全部收纳" } else { name(entry.text("Category")) };
            let w = (16 + label.chars().count() as i32 * 12).min(124);
            let badge = rect(b.right - w - 10, b.y + 12, w, 25);
            c.fill(badge, 6, f.s.soft);
            labels[row] = Some((entry, b, badge, label));
            f.hits.push((rect(b.x, b.y, 48, b.h()), toggle));
            f.hits.push((rect(b.x + 48, b.y, b.w() - 48, b.h()), A::Entry(i)));
        }
        self.worker.end_grid();
        for (entry, b, badge, label) in labels.iter().flatten() {
            c.center(*badge, label, 12, f.s.highlight);
            let line = badge.x - 286;
            let target = entry.text("Target");
            let leaf = target.rsplit(['\\', '/']).next().unwrap_or(target);
            let pos = target.len() - leaf.len();
            let prefix = &target[..pos];
            let width =
                |text: &str| text.chars().take(128).map(|ch| if ch.is_ascii() { 7 } else { 12 }).sum::<i32>();
            if width(target) <= line || prefix.is_empty() {
                c.text(rect(276, b.y + 25, line, 20), target, 12, f.s.muted);
            } else {
                let tail = width(leaf).min(168);
                c.text(rect(276, b.y + 25, line - tail, 20), prefix, 12, f.s.muted);
                c.text(rect(276 + line - tail, b.y + 25, tail, 20), leaf, 12, f.s.muted);
            }
        }
        for (entry, b, badge, _) in labels.into_iter().flatten() {
            c.bold(rect(276, b.y + 3, badge.x - 286, 21), entry.text("Name"), 14, f.s.text);
        }
        scroll_mark(f, false, self.offset, self.view.len(), self.prompt == A::None);
        if self.view.is_empty() {
            let (title, hint, button) = if !self.query.trim().is_empty() || self.letter != 0 {
                ("未找到匹配的软件", "换个关键词，或清除筛选后查看全部软件", Some("清除筛选"))
            } else if self.group != 0 {
                ("这个分组还没有软件", "在全部收纳中选中软件，再点击「移动到分组」", Some("查看全部收纳"))
            } else {
                ("还没有收纳软件", "将软件拖到这里，或从上方选择添加方式", None)
            };
            c.glyph(rect(559, 371, 50, 37), 0xe8b7, 32, f.s.highlight);
            c.center_bold(rect(221, 417, 724, 25), title, 16, f.s.text);
            c.center(rect(221, 444, 724, 22), hint, 12, f.s.muted);
            if let Some(label) = button.filter(|_| self.prompt == A::None) {
                f.button(rect(523, 476, 120, 34), A::Clear, label, false);
            }
        }
        if !matches!(self.prompt, A::None | A::EditSoftware) {
            return;
        }
        for (x, w, label, action, on) in [
            (217, 110, "全选当前结果", A::Library(ALL), n < self.view.len()),
            (645, 103, "编辑软件", A::EditSoftware, n == 1),
            (754, 96, "移动到分组", A::Library(MOVE), n != 0),
            (856, 96, "移出收纳库", A::Library(REMOVE), n != 0),
        ] {
            let b = rect(x, 565, w, 37);
            if on && action == A::EditSoftware {
                f.icon_button(b, action, 0xe70f, label, false);
                continue;
            }
            c.box_at(
                b,
                9,
                if !on {
                    f.s.field
                } else if f.hot == action {
                    f.s.hover
                } else {
                    f.s.card
                },
                if on { f.s.stroke } else { f.s.line },
            );
            let text = if action == A::EditSoftware {
                c.glyph(rect(b.x + 8, b.y, 23, b.h()), 0xe70f, 14, f.s.off);
                rect(b.x + 30, b.y, b.w() - 39, b.h())
            } else {
                b
            };
            c.center(
                text,
                label,
                13,
                if !on {
                    f.s.off
                } else if action == A::Library(REMOVE) {
                    f.s.danger
                } else {
                    f.s.body
                },
            );
            if on {
                f.hits.push((b, action));
            }
        }
    }
    fn library_groups(&self, f: &mut Form) {
        let c = f.c;
        c.bold(rect(237, 249, 330, 35), &format!("分组顺序   ·   {} 个", self.groups.len()), 13, f.s.text);
        header_button(f, rect(802, 251, 136, 31), BACK, "返回软件列表");
        let count = self.groups.len();
        if count == 0 {
            c.center(rect(221, 366, 724, 70), "还没有分组，点击「新建分组」开始整理", 15, f.s.muted);
        }
        for (row, (i, key)) in self.groups.iter().enumerate().skip(self.editor.scroll).take(ROWS).enumerate()
        {
            let b = rect(223, 289 + row as i32 * 52, 714, 51);
            let action = A::Library(ITEM + i);
            if i == self.editor.group || f.hot == action {
                c.fill(b, 8, f.s.soft);
            }
            c.center(rect(b.x + 8, b.y, 48, b.h()), &(i + 1).to_string(), 13, f.s.muted);
            c.bold(rect(b.x + 64, b.y, 430, b.h()), name(key), 14, f.s.text);
            if self.group == i + 1 {
                c.center(rect(b.right - 172, b.y, 112, b.h()), "当前筛选", 12, f.s.highlight);
            }
            if i == self.editor.group {
                c.glyph(rect(b.right - 52, b.y, 40, b.h()), 0xe73e, 14, f.s.highlight);
            }
            f.hits.push((b, action));
        }
        scroll_mark(f, true, self.editor.scroll, count, self.prompt == A::None);
        if !matches!(self.prompt, A::None | A::EditSoftware) {
            return;
        }
        f.button(rect(217, 565, 130, 37), A::EditGroup, "新建分组", false);
        let at = self.editor.group;
        let Some(key) = self.groups.get(at) else { return };
        for (left, w, enabled, id, label) in [
            (466, 112, true, RENAME, "重命名"),
            (587, 102, at > 0, UP, "上移"),
            (698, 102, at + 1 < count, DOWN, "下移"),
            (809, 143, !key.is_empty(), DELETE, "删除分组"),
        ] {
            let b = rect(left, 565, w, 37);
            if enabled {
                f.button(b, A::Library(id), label, false);
            } else {
                c.box_at(b, 10, f.s.bg, f.s.stroke);
                c.center(b, label, 14, f.s.muted);
            }
        }
    }
    fn icon_palette(&mut self, f: &mut Form, id: usize) {
        let c = f.c;
        let Some(item) = self.root.apps().get(id) else { return };
        c.bold(rect(237, 249, 518, 35), &format!("更换图标   ·   {}", item.text("Name")), 13, f.s.text);
        header_button(f, rect(802, 251, 136, 31), BACK, "返回软件列表");
        let previews = &mut self.editor.previews;
        if previews.is_empty() {
            previews.extend((0..icons::COUNT).map(|n| {
                let png = icons::preset(n)?;
                let pic = Picture::load(&png)?;
                Some((png, pic))
            }));
        }
        for (idx, preview) in previews.iter().enumerate() {
            let Some((bytes, pic)) = preview else { continue };
            let b = rect(230 + idx as i32 % 6 * 118, 293 + idx as i32 / 6 * 126, 112, 117);
            let action = A::Library(PRESET + idx);
            let same = matches!(item.get("IconPng"),Value::Image(icon)if icon.as_ref()==bytes.as_slice());
            if f.hot == action || same {
                c.box_at(b, 12, f.s.soft, if same { f.s.highlight } else { f.s.stroke });
            }
            c.picture(rect(b.x + 25, b.y + 12, 62, 62), pic, 1);
            c.center(rect(b.x, b.y + 78, b.w(), 29), icons::label(idx), 13, f.s.text);
            f.hits.push((b, action));
        }
        if !matches!(self.prompt, A::None | A::EditSoftware) {
            return;
        }
        if self.library_busy() {
            c.text(rect(222, 565, 375, 37), IMPORTING, 14, f.s.muted);
            f.button(rect(820, 565, 132, 37), A::Library(BACK), "取消更换", false);
        } else {
            f.button(rect(217, 565, 155, 37), A::Library(BROWSE), "从文件选择…", false);
            f.button(rect(381, 565, 165, 37), A::Library(RESTORE), "恢复软件原图标", false);
            c.text(rect(586, 565, 365, 37), "支持 ICO、PNG、JPG、BMP", 13, f.s.muted);
        }
    }
}
