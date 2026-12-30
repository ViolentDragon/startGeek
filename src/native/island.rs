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

const LIGHT: u32 = 0xf3f7ff;
const MUTED: u32 = 0xbccbe6;
const AQUA: u32 = 0x84e9c2;
const HOT: u32 = 0x273950;
const ROWS: usize = 4;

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
        let h = if self.island.inbox || self.island_mode() != 3 { 222 } else { 58 };
        self.island_layout(self.screen, 420, h + self.media_height() + self.drive_height());
    }
    pub(crate) fn island_clock(&self, c: &Canvas, slot: Rect) {
        let t = time();
        c.bold(rect(slot.x, slot.y, 57, slot.h()), &format!("{:02}:{:02}", t.hour, t.minute), 16, LIGHT);
        c.text(
            rect(slot.x + 57, slot.y, slot.w() - 57, slot.h()),
            &format!("{}月{}日", t.month, t.day),
            13,
            MUTED,
        );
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
        let start = if pinned && !detached { header.x + 70 } else { header.x + 15 };
        let end = if !pinned && !detached { header.right - 70 } else { header.right - 10 };
        let unread = self.unread();
        let slot = rect(start, header.y + 4, end - start - if expanded { 180 } else { 0 }, 40);
        if !self.pet.header(c, hits, pinned, expanded, detached, header) {
            if !self.island_prompt(c, hits, slot, expanded) {
                self.island_clock(c, slot);
                hits.push((slot, A::Widget(2)));
                if !expanded && unread == 0 && self.drive_count() > 0 {
                    c.glyph(rect(end - 36, slot.y + 3, 32, 34), 0xe88e, 17, AQUA);
                }
                if !expanded && unread > 0 {
                    let badge = rect(end - 44, slot.y + 9, 40, 22);
                    c.fill(badge, 11, 0xe04e68);
                    c.center(
                        badge,
                        &if unread > 99 { "99+".into() } else { unread.to_string() },
                        12,
                        0xffffff,
                    );
                    hits.push((badge, A::Inbox(0)));
                }
            }
            if expanded {
                for (idx, (action, glyph)) in [
                    (if self.island.inbox { A::Island(5) } else { A::Inbox(0) }, 0xe715),
                    (A::Media(0), 0xe8d6),
                    (A::Phone(0), 0xe8ea),
                    (A::Panel, 0xe71d),
                    (A::NewTodo, 0xe710),
                    (A::Page(2), 0xe713),
                ]
                .into_iter()
                .enumerate()
                {
                    let b = rect(slot.right + idx as i32 * 30, header.y + 9, 30, 30);
                    let on = idx == 0 && self.island.inbox
                        || idx == 1 && self.media_height() != 0
                        || idx == 4 && self.island_editing();
                    if on || self.hover[ISLAND] == action {
                        c.fill(b, 10, HOT);
                    }
                    self.island_glyph(c, b, action, glyph, 16, if on { AQUA } else { LIGHT });
                    if idx == 0 && unread > 0 {
                        c.fill(rect(b.right - 9, b.y + 1, 8, 8), 4, 0xf24962);
                    }
                    hits.push((b, action));
                }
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
        let slot = rect(body.x, y, body.w(), 164);
        if self.island.inbox {
            self.island_inbox(c, hits, rect(slot.x + 14, slot.y, slot.w() - 28, slot.h()));
            return;
        }
        let mode = self.island_mode();
        if mode == 3 {
            return;
        }
        if self.island_editing() {
            self.draw_todo_input(c, hits, slot);
            return;
        }
        c.fill(rect(slot.x + 16, y, slot.w() - 32, 1), 0, 0x293a50);
        let count = self.root.cfg().get("IslandTodos").array().iter().filter(|v| !v.flag("Done")).count();
        for (j, label) in ["天气".into(), format!("待办  {count}"), "新闻".into()].iter().enumerate() {
            let b = rect(slot.x + 14 + 84 * j as i32, y + 5, 80, 29);
            let action = A::Island(j);
            let selected = mode == j as i32;
            if selected || self.hover[ISLAND] == action {
                c.fill(b, 10, if selected { 0x234445 } else { HOT });
            }
            c.center(b, label, 13, if selected { AQUA } else { MUTED });
            hits.push((b, action));
        }
        let action = if mode == 1 { A::NewTodo } else { A::Island(6) };
        let b = rect(slot.right - 109, y + 5, 95, 29);
        if self.hover[ISLAND] == action {
            c.fill(b, 9, HOT);
        }
        c.center(b, if mode == 1 { "＋ 添加待办" } else { "刷新" }, 13, AQUA);
        hits.push((b, action));
        let card = rect(slot.x + 14, y + 39, slot.w() - 28, 124);
        match mode {
            0 => self.island_weather(c, hits, card),
            2 => self.island_news(c, hits, card),
            _ => {
                let todos = self.root.cfg().get("IslandTodos").array();
                self.island.start = self.island.start.min(todos.len().saturating_sub(ROWS));
                if todos.is_empty() {
                    c.center(card, "点击 ＋ 添加待办", 14, MUTED);
                }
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
                if todos.len() > ROWS {
                    let h = card.h() * ROWS as i32 / todos.len() as i32;
                    let top = (card.h() - h) * self.island.start as i32 / (todos.len() - ROWS) as i32;
                    c.fill(rect(card.right + 4, card.y + top, 3, h.max(4)), 2, 0x697c93);
                }
            }
        }
    }
    pub(super) fn island_scroll(&mut self, step: i32) {
        if self.island.inbox {
            self.island_inbox_scroll(step);
        } else if self.island_mode() == 1 {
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
            100.. => self.change_todo(id - 100, true),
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
            SendMessageW(edit, 0xc5, 128, 0);
            SendMessageW(edit, 0x30, self.fonts.get(scale(15, self.dpi), 400) as usize, 0);
            self.island.editor = edit;
        }
        self.island_todos();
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
        self.cancel_island_editor();
        redraw(self.windows[PREFS]);
    }
    pub(super) fn island_key(&mut self, m: &Msg) -> bool {
        if !self.island_editing() || m.hwnd != self.island.editor {
            return false;
        }
        if m.id == 0x10 || (m.id == 0x104 && m.w == 0x73) {
            self.cancel_island_editor();
        } else if m.id == 0x100 && matches!(m.w, 13 | 27) {
            if m.w == 13 && !self.updates.installing() {
                self.commit_todo();
            } else {
                self.cancel_island_editor();
            }
        } else {
            unsafe {
                TranslateMessage(m);
                DispatchMessageW(m);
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
        self.action(PREFS, A::IslandTab(3));
        self.action(PREFS, A::Select("IslandSide", 3));
        self.action(PREFS, A::Select("IslandWidgetMode", 3));
        check::capture(self, base, PREFS, "island-layout");
        self.expand(true);
        self.paint(ISLAND);
        assert!(self.island_bottom() && self.hits[ISLAND].iter().any(|(_, a)| *a == A::NewTodo));
        self.action(ISLAND, A::NewTodo);
        self.paint(ISLAND);
        let e = self.island.editor;
        assert!(visible(e));
        set_text(e, "  ");
        assert!(self.island_key(&Msg { hwnd: e, id: 0x100, w: 13, ..Msg::default() }));
        assert!(self.island.invalid);
        set_text(e, "  隔离测试  ");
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
        self.action(ISLAND, A::NewTodo);
        self.island_key(&Msg { hwnd: self.island.editor, id: 0x100, w: 27, ..Msg::default() });
        assert!(!self.island_editing());
        self.action(ISLAND, A::Inbox(0));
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
