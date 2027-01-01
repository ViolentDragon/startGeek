//! Island controls use the final frame's coordinates even during a resize.
//! The shape clips the reveal, so controls never slide past one another.
use super::*;

#[derive(Default)]
pub(super) struct Island {
    pub(super) inbox: bool,
    content: Option<i32>,
    start: usize,
    editor: H,
    invalid: bool,
}

const LIGHT: u32 = 0xf9fafc;
const MUTED: u32 = 0xbecadc;
const AQUA: u32 = 0x84e9c2;
const HOT: u32 = 0x273950;
const ROWS: usize = 4;

fn todo_thumb(track: Rect, first: usize, len: usize) -> Option<Rect> {
    if len <= ROWS || track.h() <= 0 {
        return None;
    }
    let height = track.h() as usize;
    let size = (height * ROWS / len).max(4).min(height);
    let last = len - ROWS;
    let offset = (height - size) * first.min(last) / last;
    Some(rect(track.right + 4, track.y + offset as i32, 3, size as i32))
}

impl App {
    pub(super) fn default_widget(&self) -> i32 {
        self.root.cfg().num("IslandWidgetMode", 0).clamp(0, 3)
    }
    pub(super) fn island_mode(&self) -> i32 {
        self.island.content.unwrap_or_else(|| self.default_widget())
    }
    pub(super) fn reset_widget(&mut self) {
        self.cancel_island_editor();
        self.island = Island::default();
    }
    pub(super) fn island_todos(&mut self) {
        self.island.inbox = false;
        self.island.content = Some(1);
        self.island.start = 0;
    }
    pub(super) fn arrange_island(&mut self) {
        if self.root.cfg().flag("HideIsland") {
            self.reset_widget();
        }
        let h = 58 + self.island_widget_height() + self.island_notice_height();
        self.island_layout(self.screen, h + self.media_height() + self.drive_height());
    }
    pub(super) fn island_widget_height(&self) -> i32 {
        if self.island_editing() {
            return 164;
        }
        match self.island_mode() {
            0 => 118,
            1 => 116 + self.root.cfg().get("IslandTodos").array().len().min(ROWS) as i32 * 31,
            2 => 174,
            _ => 0,
        }
    }
    pub(crate) fn island_clock(&self, c: &Canvas, slot: Rect) {
        let t = time();
        let x = slot.x + (slot.w() - 128) / 2;
        c.center(rect(x, slot.y, 128, 16), &format!("{}年{}月{}日", t.year, t.month, t.day), 12, MUTED);
        c.center_bold(rect(x, slot.y + 16, 128, 24), &format!("{:02}:{:02}", t.hour, t.minute), 20, 0xffffff);
    }
    pub(super) fn island(&mut self, c: &Canvas, hits: &mut Hits) {
        let Some(body) = self.island_surface(c) else {
            return;
        };
        let expanded = self.island_open_body();
        let bottom = self.island_bottom();
        let header = rect(body.x, if bottom { body.bottom - 48 } else { body.y }, body.w(), 48);
        let cfg = self.root.cfg();
        let detached = cfg.flag("RustPet");
        let pinned = cfg.flag("IslandAlwaysVisible");
        // IslandPetDrag.SetAlwaysVisible mirrors the two end slots, never the text.
        let slot = rect(header.x + (header.w() - 128) / 2, header.y + 4, 128, 40);
        let actions = if pinned { header.right - 12 - if expanded { 72 } else { 36 } } else { header.x + 12 };
        if !self.pet.header(c, hits, pinned, expanded, detached, header) {
            if !self.island_prompt(c, hits, slot, expanded) {
                self.island_clock(c, slot);
                hits.push((slot, A::Widget(2)));
            }
            if self.unread() > 0 {
                let x = if pinned { actions - 10 } else { actions + if expanded { 76 } else { 40 } };
                c.fill(rect(x, header.y + 21, 6, 6), 3, 0xff605f);
                hits.push((rect(x - 4, header.y + 17, 14, 14), A::Inbox(0)));
            }
            if expanded {
                let b = rect(actions, header.y + 6, 36, 36);
                if self.hover[ISLAND] == A::Phone(0) {
                    c.tint(b, 12, 0xffffff, 34);
                }
                self.island_glyph(c, b, A::Phone(0), 0xe8ea, 18, LIGHT);
                hits.push((b, A::Phone(0)));
            }
            let b = rect(actions + if expanded { 36 } else { 0 }, header.y + 6, 36, 36);
            if self.hover[ISLAND] == A::Media(0) {
                c.tint(b, 12, 0xffffff, 34);
            }
            for (i, h) in self.music_bars().into_iter().enumerate() {
                c.fill(rect(b.x + 6 + i as i32 * 5, b.y + (36 - h) / 2, 3, h), 2, AQUA);
            }
            hits.push((b, A::Media(0)));
            let drives = self.drive_count();
            if drives > 0 && header.w() >= 346 {
                let label = if drives == 1 { "U 盘".into() } else { format!("U 盘 ×{drives}") };
                c.semibold(
                    rect(if pinned { header.x + 65 } else { header.right - 109 }, header.y + 12, 44, 24),
                    &label,
                    11,
                    AQUA,
                );
            }
        }
        if !expanded {
            return;
        }
        let mut y = if bottom { body.y + 9 } else { header.bottom };
        let media = self.media_height();
        if media > 0 {
            self.media_card(c, hits, rect(body.x, y, body.w(), media));
            y += media;
        }
        let usb = self.drive_height();
        if usb > 0 {
            self.drive_card(c, hits, rect(body.x, y, body.w(), usb));
            y += usb;
        }
        let height = self.island_widget_height();
        let slot = rect(body.x + 13, y, body.w() - 26, height - 8);
        let notices = rect(body.x + 13, y + height, body.w() - 26, self.island_notice_height());
        self.island_inbox(c, hits, notices);
        let mode = self.island_mode();
        if mode == 3 {
            return;
        }
        if self.island_editing() {
            self.draw_todo_input(c, hits, slot);
            return;
        }
        c.fill(slot, 17, 0x1f2d40);
        let card = rect(slot.x + 14, y + 38, slot.w() - 28, slot.h() - 90);
        match mode {
            0 => {
                self.island_weather(c, hits, slot);
                let refresh = rect(slot.right - 64, y + 6, 54, 27);
                c.center(refresh, "刷新", 13, AQUA);
                hits.push((refresh, A::Island(6)));
            }
            2 => {
                c.bold(rect(slot.x + 14, y + 8, 65, 25), "即时新闻", 14, LIGHT);
                c.text(rect(slot.x + 84, y + 8, 107, 25), "IT之家", 12, MUTED);
                let refresh = rect(slot.right - 64, y + 6, 54, 27);
                c.center(refresh, "刷新", 13, AQUA);
                hits.push((refresh, A::Island(6)));
                self.island_news(c, hits, rect(card.x, card.y, card.w(), 124));
            }
            _ => {
                let todos = self.root.cfg().get("IslandTodos").array();
                let count = todos.iter().filter(|t| !t.flag("Done")).count();
                c.bold(rect(card.x, y + 7, 95, 25), "待办", 14, LIGHT);
                let summary = if todos.is_empty() { "暂无待办".into() } else { format!("{count} 项待完成") };
                c.text(rect(card.right - 100, y + 7, 100, 25), &summary, 12, MUTED);
                let input = rect(card.x, slot.bottom - 45, card.w() - 62, 34);
                c.fill(input, 10, 0x162132);
                c.text(input.inset(6), "输入待办，回车添加", 13, MUTED);
                let add = rect(input.right + 8, input.y, 54, 34);
                c.fill(add, 14, HOT);
                c.center(add, "添加", 13, AQUA);
                hits.push((input, A::NewTodo));
                hits.push((add, A::NewTodo));
                self.island.start = self.island.start.min(todos.len().saturating_sub(ROWS));
                for (row, (i, item)) in
                    todos.iter().enumerate().skip(self.island.start).take(ROWS).enumerate()
                {
                    let b = rect(card.x, card.y + row as i32 * 31, card.w(), 30);
                    let delete = A::Island(100 + i);
                    let hover = self.hover[ISLAND] == A::Todo(i) || self.hover[ISLAND] == delete;
                    if hover {
                        c.fill(b, 8, HOT);
                    }
                    let done = item.flag("Done");
                    c.glyph(rect(b.x, b.y, 30, 30), if done { 0xe73d } else { 0xecca }, 15, AQUA);
                    c.text(
                        rect(b.x + 33, b.y, b.w() - 66, 30),
                        item.text("Text"),
                        14,
                        if done { 0x899bb6 } else { LIGHT },
                    );
                    hits.push((b, A::Todo(i)));
                    if hover {
                        let x = rect(b.right - 30, b.y, 30, 30);
                        c.glyph(x, 0xe74d, 13, if self.hover[ISLAND] == delete { 0xff8191 } else { MUTED });
                        hits.push((x, delete));
                    }
                }
                if let Some(thumb) = todo_thumb(card, self.island.start, todos.len()) {
                    c.fill(thumb, 2, 0x697c93);
                }
            }
        }
    }
    pub(super) fn island_scroll(&mut self, step: i32) {
        if self.island.inbox
            || matches!(self.hover[ISLAND], A::Inbox(_))
            || self.has_inline_notices() && self.island_mode() != 1
        {
            self.island_inbox_scroll(step);
        } else if self.island_mode() == 1 && !self.island_editing() {
            let len = self.root.cfg().get("IslandTodos").array().len();
            self.island.start =
                self.island.start.saturating_add_signed(step as isize).min(len.saturating_sub(ROWS));
        }
        redraw(self.windows[ISLAND]);
    }
    pub(super) fn island_action(&mut self, id: usize) {
        match id {
            0..=2 => {
                self.island.inbox = false;
                self.island.content = Some(id as i32);
            }
            5 => {
                self.cancel_island_editor();
                self.island.inbox = !self.island.inbox;
            }
            6 | 20..=29 => self.island_widget_action(id),
            7 => self.commit_todo(),
            8 => self.cancel_island_editor(),
            100.. => return self.change_todo(id - 100, true),
            _ => return,
        }
        self.arrange_island();
    }
    pub(super) fn change_todo(&mut self, i: usize, delete: bool) {
        let todos = self.root.options().field("IslandTodos");
        if i >= todos.array().len() {
            return;
        }
        let undo = if delete {
            todos.edit().remove(i)
        } else {
            let item = &mut todos.edit()[i];
            let undo = item.get("Done").clone();
            item.set("Done", !item.flag("Done"));
            undo
        };
        if self.backup.is_none() && !self.persist() {
            let list = self.root.options().field("IslandTodos").edit();
            if delete {
                list.insert(i, undo);
            } else {
                list[i].set("Done", undo);
            }
        }
        if delete && self.expanded && self.island_mode() == 1 {
            self.arrange_island();
        }
        redraw(self.windows[PREFS]);
        redraw(self.windows[ISLAND]);
    }
    pub(super) fn island_editing(&self) -> bool {
        self.island.editor != 0
    }
    pub(super) fn new_island_todo(&mut self) {
        if self.island_editing() {
            unsafe {
                SetFocus(self.island.editor);
            }
            return;
        }
        if !self.expanded || self.root.cfg().flag("HideIsland") {
            return;
        }
        // EDIT needs its own surface on a per-pixel layered window.
        unsafe {
            let edit = CreateWindowExW(
                0x88,
                wide("EDIT").as_ptr(),
                wide("").as_ptr(),
                0x80800080,
                0,
                0,
                1,
                1,
                self.windows[ISLAND],
                0,
                GetModuleHandleW(std::ptr::null()),
                0,
            );
            if edit == 0 {
                return;
            }
            SendMessageW(edit, 0xc5, 200, 0);
            SendMessageW(edit, 0x30, self.fonts.get(scale(15, self.dpi), 400) as usize, 0);
            self.island.editor = edit;
        }
        // Opening the editor should not reset the list beneath it. Only a
        // successful insertion moves the viewport back to the newest task.
        self.island.inbox = false;
        self.island.content = Some(1);
        self.arrange_island();
    }
    fn draw_todo_input(&self, c: &Canvas, hits: &mut Hits, slot: Rect) {
        let x = slot.x + 18;
        c.bold(rect(x, slot.y + 4, 230, 32), "添加待办", 16, LIGHT);
        let b = rect(x, slot.y + 44, slot.w() - 36, 37);
        c.fill(b, 10, 0xf6f9fc);
        let owner = bounds(self.windows[ISLAND]);
        let r = b.inset(7).scaled(self.dpi);
        let edit = self.island.editor;
        let target = rect(owner.x + r.x, owner.y + r.y, r.w(), r.h());
        if bounds(edit) != target {
            unsafe {
                SetWindowPos(edit, -1, target.x, target.y, target.w(), target.h(), 0x10);
            }
        }
        if !visible(edit) {
            show(edit, !self.testing);
        }
        if self.island.invalid {
            c.text(rect(x, slot.y + 92, 190, 36), "请填写待办内容", 13, 0xffabb4);
        } else if self.backup.is_some() {
            c.text(rect(x, slot.y + 92, 190, 36), "随设置一起保存", 13, MUTED);
        }
        for (idx, label) in ["取消", "添加"].iter().enumerate() {
            let action = A::Island(8 - idx);
            let b = rect(slot.right - 193 + idx as i32 * 91, slot.y + 92, 84, 36);
            c.fill(b, 11, if idx == 1 { AQUA } else { HOT });
            c.center(b, label, 14, if idx == 1 { 0x142b2b } else { LIGHT });
            hits.push((b, action));
        }
    }
    pub(super) fn cancel_island_editor(&mut self) {
        let h = std::mem::take(&mut self.island.editor);
        self.island.invalid = false;
        if h != 0 {
            unsafe {
                DestroyWindow(h);
            }
            redraw(self.windows[ISLAND]);
        }
    }
    fn commit_todo(&mut self) {
        if !self.island_editing() {
            return;
        }
        let text = title(self.island.editor);
        if text.trim().is_empty() {
            self.island.invalid = true;
            redraw(self.windows[ISLAND]);
            return;
        }
        let mut item = Value::Nil;
        item.set("Text", text.trim());
        item.set("Done", false);
        self.root.options().field("IslandTodos").edit().insert(0, item);
        if self.backup.is_none() && !self.persist() {
            self.root.options().field("IslandTodos").edit().remove(0);
            return;
        }
        self.todo_start = 0;
        self.island.start = 0;
        self.cancel_island_editor();
        self.arrange_island();
        redraw(self.windows[PREFS]);
    }
    pub(super) fn island_key(&mut self, m: &Msg) -> bool {
        if !self.island_editing() || m.hwnd != self.island.editor {
            return false;
        }
        if m.id == 0x10 || (m.id == 0x104 && m.w == 0x73) {
            self.island_action(8);
        } else if m.id == 0x100 && matches!(m.w, 13 | 27) {
            if m.w == 13 && !self.updates.installing() {
                self.commit_todo();
            } else {
                self.island_action(8);
            }
        } else {
            unsafe {
                TranslateMessage(m);
                DispatchMessageW(m);
            }
            if self.island.invalid && !title(self.island.editor).trim().is_empty() {
                self.island.invalid = false;
                redraw(self.windows[ISLAND]);
            }
        }
        true
    }
    #[cfg(native_test)]
    pub(super) fn island_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        let old = self.root.clone();
        let expanded = self.expanded;
        self.settings(2);
        self.action(PREFS, A::Section(2));
        self.reset_widget();
        self.action(PREFS, A::Select("IslandSide", 3));
        self.action(PREFS, A::Select("IslandWidgetMode", 3));
        check::capture(self, base, PREFS, "island-layout");
        self.expand(true);
        self.paint(ISLAND);
        assert!(self.island_bottom() && !self.hits[ISLAND].iter().any(|(_, a)| *a == A::NewTodo));
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Phone(0)));
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Media(0)));
        self.action(PREFS, A::Select("IslandWidgetMode", 1));
        self.paint(ISLAND);
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::NewTodo));
        self.action(ISLAND, A::NewTodo);
        self.paint(ISLAND);
        let e = self.island.editor;
        assert!(visible(e));
        set_text(e, "  ");
        assert!(self.island_key(&Msg { hwnd: e, id: 0x100, w: 13, ..Msg::default() }));
        assert!(self.island.invalid);
        set_text(e, "  隔离测试  ");
        self.island_key(&Msg { hwnd: e, id: 0, ..Msg::default() });
        assert!(!self.island.invalid);
        self.island_key(&Msg { hwnd: e, id: 0x100, w: 13, ..Msg::default() });
        assert!(!self.island_editing());
        assert_eq!(self.root.cfg().get("IslandTodos").array()[0].text("Text"), "隔离测试");
        for i in 0..6 {
            self.action(ISLAND, A::NewTodo);
            set_text(self.island.editor, &format!("待办 {i}"));
            self.action(ISLAND, A::Island(7));
        }
        self.island_scroll(1);
        self.paint(ISLAND);
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Todo(4)));
        self.action(ISLAND, A::Todo(4));
        self.action(ISLAND, A::Island(101));
        check::capture(self, base, ISLAND, "island-bottom");
        let track = rect(10, 25, 230, 142);
        assert!(todo_thumb(track, 0, ROWS).is_none());
        assert_eq!(todo_thumb(track, 0, 10000).unwrap().y, track.y);
        assert_eq!(todo_thumb(track, 10000 - ROWS, 10000).unwrap().bottom, track.bottom);
        assert_eq!(self.island.start, 1);
        self.action(ISLAND, A::NewTodo);
        self.island_scroll(1);
        self.island_key(&Msg { hwnd: self.island.editor, id: 0x100, w: 27, ..Msg::default() });
        assert!(!self.island_editing());
        assert_eq!(self.island.start, 1);
        self.action(ISLAND, A::NewTodo);
        set_text(self.island.editor, "新待办");
        self.action(ISLAND, A::Island(7));
        assert_eq!(self.island.start, 0);
        self.action(ISLAND, A::Island(5));
        assert!(self.island.inbox);
        self.inline_inbox_check(base);
        self.action(ISLAND, A::Island(5));
        for mode in [0, 2] {
            self.action(ISLAND, A::Island(mode));
            self.paint(ISLAND);
            assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Island(6)));
        }
        self.reset_widget();
        self.root = old;
        self.expanded = expanded;
        self.layout();
    }
}
