//! Only paint the five visible rows. Selection is tracked by entry ID, not
//! row position, so scrolling and sorted results share the same actions.
use super::*;

fn scroll_mark(f: &Form, offset: usize, len: usize) {
    if len <= ROWS {
        return;
    }
    let height = (254 * ROWS / len).max(18);
    let y = 290 + (254 - height) * offset.min(len - ROWS) / (len - ROWS);
    f.c.fill(rect(939, y as i32, 5, height as i32), 3, f.s.muted);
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
    pub(in super::super) fn library_rows(&mut self, f: &mut Form) {
        let c = f.c;
        c.box_at(rect(217, 248, 735, 306), 14, f.s.card, f.s.stroke);
        c.fill(rect(218, 249, 733, 35), 7, f.s.soft);
        if self.editor.groups {
            self.library_groups(f);
            return;
        }
        if let Some(id) = self.editor.palette {
            self.icon_palette(f, id);
            return;
        }
        let n = self.chosen_len();
        let caption = if n == 0 {
            format!("名称与位置   ·   {} 项", self.view.len())
        } else {
            format!("已选 {n} / {} 项", self.view.len())
        };
        c.bold(rect(237, 249, 276, 35), &caption, 13, f.s.text);
        if n > 0 {
            header_button(f, rect(599, 251, 104, 31), CLEAR, "取消选择");
        }
        if n < self.view.len() {
            header_button(f, rect(704, 251, 120, 31), ALL, "全选当前结果");
        }
        header_button(f, rect(825, 251, 115, 31), MANAGE, "管理分组");
        self.finder_letters(c, f.hits, f.s.highlight, f.s.muted, f.s.accent);
        let apps = self.root.apps();
        for (row, &i) in self.view.iter().skip(self.offset).take(ROWS).enumerate() {
            let Some(entry) = apps.get(i) else { continue };
            let b = rect(223, 310 + row as i32 * 48, 714, 47);
            let toggle = A::Library(ITEM + i);
            let active = self.chosen(i);
            if active || f.hot == A::Entry(i) || f.hot == toggle {
                c.fill(b, 8, f.s.soft);
            }
            let tick = rect(236, b.y + 15, 17, 17);
            if active {
                c.fill(tick, 5, f.s.accent);
                c.glyph(tick, 0xe73e, 11, 0xffffff);
            } else {
                c.box_at(tick, 5, f.s.card, if f.hot == toggle { f.s.highlight } else { f.s.muted });
            }
            icon(c, &mut self.worker, rect(266, b.y + 7, 32, 32), entry.text("Target"), Some(entry));
            c.bold(rect(309, b.y + 2, 430, 22), entry.text("Name"), 14, f.s.text);
            c.text(rect(309, b.y + 24, 430, 20), entry.text("Target"), 12, f.s.muted);
            if self.pin(entry.text("Target")) {
                c.glyph(rect(749, b.y, 31, 47), 0xe718, 14, f.s.highlight);
            }
            let badge = rect(787, b.y + 11, 135, 25);
            let label = if entry.flag("AllOnly") { "仅全部收纳" } else { name(entry.text("Category")) };
            c.fill(badge, 7, if active { f.s.card } else { f.s.soft });
            c.center(badge, label, 12, f.s.highlight);
            f.hits.push((rect(b.x, b.y, 40, b.h()), toggle));
            f.hits.push((rect(b.x + 40, b.y, b.w() - 40, b.h()), A::Entry(i)));
        }
        scroll_mark(f, self.offset, self.view.len());
        if self.view.is_empty() {
            let message = if apps.is_empty() {
                "暂无软件，可拖入快捷方式或从开始菜单添加"
            } else {
                "没有匹配的软件，试试清除筛选"
            };
            c.center(rect(221, 366, 724, 70), message, 15, f.s.muted);
        }
        if self.prompt != A::None {
            return;
        }
        if n > 1 {
            c.text(rect(218, 565, 148, 37), &format!("已选 {n} 项"), 14, f.s.highlight);
            f.button(rect(385, 565, 132, 37), A::Library(PIN), "固定到 Dock", false);
            f.button(rect(526, 565, 128, 37), A::Library(UNPIN), "取消固定", false);
            f.button(rect(663, 565, 134, 37), A::Library(MOVE), "移动到分组", false);
            f.button(rect(806, 565, 146, 37), A::Library(REMOVE), "移出收纳库", false);
        } else if let Some(item) = self.selected.and_then(|i| apps.get(i)) {
            let label =
                if self.pin(item.text("Target")) { "从 Dock 取消固定" } else { "固定到 Dock" };
            f.button(rect(217, 565, 145, 37), A::TogglePin, label, false);
            f.button(rect(466, 565, 108, 37), A::Library(ICON), "编辑图标", false);
            f.button(rect(583, 565, 108, 37), A::EditName, "编辑名称", false);
            f.button(rect(700, 565, 120, 37), A::EditGroupMove, "移动到分组", false);
            f.button(rect(829, 565, 123, 37), A::Remove, "移出收纳库", false);
        } else {
            c.text(
                rect(218, 564, 716, 38),
                "勾选软件进行批量操作    ·    Ctrl 多选    ·    Shift 连选    ·    Ctrl + A 全选",
                13,
                f.s.muted,
            );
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
        scroll_mark(f, self.editor.scroll, count);
        if self.prompt != A::None {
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
        if self.prompt != A::None {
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
