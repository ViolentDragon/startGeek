//! Launcher.Edit and Dialogs.Dialog. Keep the form independent of the settings search and draft.
use super::*;

extern "system" {
    fn EnableWindow(hwnd: H, enabled: i32) -> i32;
    fn AdjustWindowRectEx(r: *mut Rect, style: u32, menu: i32, ex: u32) -> i32;
    fn GetFocus() -> H;
    fn IsChild(parent: H, child: H) -> i32;
    fn DrawTextW(dc: H, s: *const u16, len: i32, rect: &mut Rect, flags: u32) -> i32;
}
const NAME_BOX: Rect = Rect { x: 50, y: 115, right: 456, bottom: 137 };
const GROUP_BOX: Rect = Rect { x: 50, y: 187, right: 438, bottom: 209 };
const VISIBLE_GROUPS: usize = 7;
const BUTTONS: [A; 5] = [A::Library(BROWSE), A::Library(RESTORE), A::Library(PRESET), A::Cancel, A::Submit];
pub(super) struct EntryEdit {
    index: usize,
    owner: usize,
    fields: [H; 2],
    focus: A,
    dropdown: Option<usize>,
    offset: usize,
    scroll: i32,
    overflow: i32,
    note_height: i32,
    path: String,
    icon: Option<Arc<[u8]>>,
    picture: Option<Picture>,
    message: String,
    status: String,
}
impl EntryEdit {
    fn rail(&self) -> Option<(Rect, Rect)> {
        if self.overflow <= 0 || self.dropdown.is_some() {
            return None;
        }
        let track = rect(466, 78, 13, 369 - self.overflow);
        let height = (track.h() * track.h() / 369).max(16);
        if height >= track.h() {
            return None;
        }
        let top = track.y + (track.h() - height) * self.scroll / self.overflow;
        Some((track, rect(track.x, top, track.w(), height)))
    }
    fn detail(path: &str) -> &str {
        if path.get(..17).is_some_and(|v| v.eq_ignore_ascii_case("shell:AppsFolder\\")) {
            "开始菜单"
        } else {
            path
        }
    }
    fn note<'a>(&'a self, status: &'a str) -> &'a str {
        if !self.message.is_empty() {
            &self.message
        } else if !status.is_empty() {
            status
        } else {
            Self::detail(&self.path)
        }
    }
    fn scroll_to(&mut self, y: i32, dpi: f32) {
        let next = y.clamp(0, self.overflow);
        if self.scroll == next {
            return;
        }
        self.scroll = next;
        for (field, b) in self.fields.into_iter().zip([NAME_BOX, GROUP_BOX]) {
            let y = b.y - next;
            let visible = y >= 78 && y + b.h() <= 447 - self.overflow;
            unsafe {
                SetWindowPos(
                    field,
                    0,
                    scale(b.x, dpi),
                    scale(y, dpi),
                    0,
                    0,
                    0x15 | if visible { 0x40 } else { 0x80 },
                );
            }
        }
    }
    pub(super) fn replace(&mut self, bytes: Option<Arc<[u8]>>) {
        self.picture = bytes.as_deref().and_then(Picture::load);
        self.icon = bytes;
        self.message.clear();
    }
    fn preset(&self) -> Option<usize> {
        match self.focus {
            A::Library(i) if (PRESET..PRESET + icons::COUNT).contains(&i) => Some(i - PRESET),
            _ => None,
        }
    }
}
impl App {
    pub(crate) fn entry_note(&self) -> Option<&str> {
        Some(self.editor.edit.as_ref()?.note(&self.status))
    }
    pub(crate) fn entry_modal(&self) -> bool {
        if self.editor.edit.is_none() {
            return false;
        }
        if !self.testing {
            unsafe {
                SetForegroundWindow(self.windows[ENTRY]);
            }
        }
        true
    }
    #[cfg(native_test)]
    pub(crate) fn entry_fields(&self) -> [H; 2] {
        self.editor.edit.as_ref().unwrap().fields
    }
    pub(crate) fn begin_entry_edit(&mut self) {
        if self.page == 0 && self.backup.is_some() {
            if let Some(index) = self.selected {
                self.open_entry(index, PREFS);
            }
        }
    }
    pub(crate) fn open_entry(&mut self, index: usize, owner: usize) {
        if self.entry_modal()
            || self.library_busy()
            || self.scanning
            || self.prompt != A::None
            || !matches!(owner, PANEL | PREFS)
            || (owner == PANEL) != self.backup.is_none()
        {
            return;
        }
        let Some(item) = self.root.apps().get(index) else { return };
        let parent = self.windows[owner];
        let dpi = self.dpi;
        let px = |v| scale(v, dpi);
        let mut fields = [0; 2];
        let note_height = unsafe {
            let dc = GetDC(parent);
            let old = SelectObject(dc, self.fonts.get(px(12), 400));
            let mut b = rect(0, 0, px(458), 0);
            let value = wide(EntryEdit::detail(item.text("Target")));
            DrawTextW(dc, value.as_ptr(), -1, &mut b, 0x800 | 0x400 | 0x10);
            SelectObject(dc, old);
            ReleaseDC(parent, dc);
            (b.h() as f32 / dpi).ceil().clamp(20., 46.) as i32
        };
        let overflow;
        let h = unsafe {
            let module = GetModuleHandleW(std::ptr::null());
            let style = 0x02c80000; // non-resizable owned window with native caption and close button
            let mut outer = rect(0, 0, px(506), px(531 + note_height));
            AdjustWindowRectEx(&mut outer, style, 0, 0);
            let area = self.screen;
            let anchor = if visible(parent) { bounds(parent) } else { area };
            let (w, h) = (outer.w(), outer.h().min(area.h() - px(12)).max(px(260)));
            overflow = ((outer.h() - h) as f32 / dpi).ceil().max(0.) as i32;
            let x = (anchor.x + (anchor.w() - w) / 2).clamp(area.x, (area.right - w).max(area.x));
            let y = (anchor.y + (anchor.h() - h) / 2).clamp(area.y, (area.bottom - h).max(area.y));
            let h = CreateWindowExW(
                0,
                wide("Qige.Rust.Desktop").as_ptr(),
                wide(TITLES[ENTRY]).as_ptr(),
                style,
                x,
                y,
                w,
                h,
                parent,
                0,
                module,
                0,
            );
            if h == 0 {
                return;
            }
            for (j, b) in [NAME_BOX, GROUP_BOX].into_iter().enumerate() {
                let field = CreateWindowExW(
                    0,
                    wide("EDIT").as_ptr(),
                    wide("").as_ptr(),
                    0x50010080,
                    px(b.x),
                    px(b.y),
                    px(b.w()),
                    px(b.h()),
                    h,
                    (j + 1) as H,
                    module,
                    0,
                );
                if field == 0 {
                    DestroyWindow(h);
                    return;
                }
                fields[j] = field;
                SendMessageW(field, 0x30, self.fonts.get(px(14), 400) as usize, 0);
            }
            SendMessageW(fields[0], 0xc5, 200, 0);
            h
        };
        set_text(fields[0], item.text("Name"));
        set_text(fields[1], item.text("Category"));
        let mut edit = EntryEdit {
            index,
            owner,
            fields,
            focus: A::None,
            dropdown: None,
            offset: 0,
            scroll: -1,
            overflow,
            note_height,
            path: item.text("Target").to_owned(),
            icon: None,
            picture: None,
            message: String::new(),
            status: std::mem::take(&mut self.status),
        };
        edit.scroll_to(0, dpi);
        if let Value::Image(bytes) = item.get("IconPng") {
            edit.replace(Some(bytes.clone()));
        }
        self.editor.previews = (0..icons::COUNT)
            .map(|i| {
                let bytes = icons::preset(i)?;
                let pic = Picture::load(&bytes)?;
                Some((bytes, pic))
            })
            .collect();
        LIGHT_EDITOR.set(h);
        self.windows[ENTRY] = h;
        self.prompt = A::EditSoftware;
        self.editor.edit = Some(edit);
        self.drag = None;
        unsafe {
            EnableWindow(parent, 0);
        }
        show(h, !self.testing);
        if !self.testing {
            unsafe {
                SetFocus(fields[0]);
                SendMessageW(fields[0], 0xb1, 0, -1);
            }
        }
    }
    fn close_entry(&mut self) {
        let Some(edit) = self.editor.edit.take() else { return };
        self.editor.pending = None;
        self.editor.previews = Vec::new();
        self.status = edit.status;
        self.prompt = A::None;
        self.hits[ENTRY].clear();
        self.hover[ENTRY] = A::None;
        self.drag = None;
        let owner = self.windows[edit.owner];
        LIGHT_EDITOR.set(0);
        let h = std::mem::take(&mut self.windows[ENTRY]);
        unsafe {
            EnableWindow(owner, 1);
            DestroyWindow(h);
            if !self.testing && visible(owner) {
                SetForegroundWindow(owner);
            }
        }
        redraw(owner);
    }
    pub(crate) fn entry_key(&mut self, m: &Msg) -> bool {
        let Some(edit) = self.editor.edit.as_mut() else { return false };
        let h = self.windows[ENTRY];
        if m.hwnd != h && unsafe { IsChild(h, m.hwnd) } == 0 {
            return false;
        }
        let focus = unsafe { GetFocus() };
        if focus == edit.fields[1] || edit.dropdown.is_some() {
            let count = self.groups.iter().filter(|g| !g.is_empty()).count();
            match m.w {
                115 if m.id == 0x100 => {
                    self.entry_edit_action(A::DefaultGroup);
                    return true;
                }
                38 | 40 if count > 0 => {
                    let next = edit.dropdown.map_or(0, |i| {
                        i.saturating_add_signed(if m.w == 38 { -1 } else { 1 }).min(count - 1)
                    });
                    edit.dropdown = Some(next);
                    edit.offset = edit.offset.clamp((next + 1).saturating_sub(VISIBLE_GROUPS), next);
                    redraw(h);
                    return true;
                }
                13 if edit.dropdown.is_some() => {
                    let id = edit.dropdown.unwrap();
                    self.entry_edit_action(A::Group(id));
                    return true;
                }
                _ if edit.dropdown.take().is_some() => {
                    redraw(h);
                    if m.w == 27 {
                        return true;
                    }
                }
                _ => {}
            }
        }
        let on_button = focus == h && edit.focus != A::None;
        match m.w {
            27 => self.close_entry(),
            13 | 32 if on_button => {
                let a = edit.focus;
                self.entry_edit_action(a);
            }
            13 => self.entry_edit_action(A::Submit),
            9 => {
                let cur = if focus == edit.fields[0] {
                    0
                } else if !on_button {
                    1
                } else if edit.preset().is_some() {
                    4
                } else {
                    2 + BUTTONS.iter().position(|a| *a == edit.focus).unwrap_or(0)
                };
                let next = (cur + if unsafe { GetKeyState(16) } < 0 { 6 } else { 1 }) % 7;
                if next < 5 {
                    edit.scroll_to(
                        match next {
                            0 => (edit.overflow - 303).max(0),
                            1 => (edit.overflow - 231).max(0),
                            4 => edit.overflow,
                            _ => (edit.overflow - 155).max(0),
                        },
                        self.dpi,
                    );
                }
                let dest = if next < 2 {
                    edit.focus = A::None;
                    edit.fields[next]
                } else {
                    edit.focus = if next == 4 {
                        let i = self
                            .editor
                            .previews
                            .iter()
                            .position(|p| {
                                p.as_ref().is_some_and(|(v, _)| Some(v.as_slice()) == edit.icon.as_deref())
                            })
                            .unwrap_or(0);
                        A::Library(PRESET + i)
                    } else {
                        BUTTONS[next - 2]
                    };
                    h
                };
                unsafe {
                    SetFocus(dest);
                }
                redraw(h);
            }
            37..=40 if on_button && edit.preset().is_some() => {
                let step = match m.w {
                    37 => -1,
                    38 => -6,
                    39 => 1,
                    _ => 6,
                };
                let next = (edit.preset().unwrap() as i32 + step).rem_euclid(icons::COUNT as i32);
                edit.focus = A::Library(PRESET + next as usize);
                let action = edit.focus;
                self.entry_edit_action(action);
            }
            _ => return false,
        }
        true
    }
    pub(crate) fn entry_rail(&mut self, m: &Msg, p: Point) -> bool {
        let Some(edit) = self.editor.edit.as_mut() else { return false };
        let Some((track, thumb)) = edit.rail() else { return false };
        let next = match m.id {
            0x201 if track.inside(p) => {
                if thumb.inside(p) {
                    self.drag = Some((ENTRY, A::Rail, Point { x: edit.scroll, y: p.y }));
                    if !self.testing {
                        unsafe { SetCapture(m.hwnd); }
                    }
                    edit.scroll
                } else {
                    edit.scroll + if p.y < thumb.y { -track.h() } else { track.h() }
                }
            }
            0x200 | 0x202 => {
                let Some((ENTRY, A::Rail, start)) = self.drag else { return false };
                if m.id == 0x202 {
                    self.drag = None;
                    if !self.testing {
                        unsafe { ReleaseCapture(); }
                    }
                }
                let travel = track.h() - thumb.h();
                start.x + ((p.y - start.y) * edit.overflow + travel / 2).div_euclid(travel)
            }
            _ => return false,
        };
        edit.scroll_to(next, self.dpi);
        redraw(m.hwnd);
        true
    }
    pub(crate) fn entry_wheel(&mut self, up: bool) {
        let Some(edit) = self.editor.edit.as_mut() else { return };
        if edit.dropdown.is_none() {
            if edit.overflow > 0 {
                edit.scroll_to(edit.scroll + if up { -48 } else { 48 }, self.dpi);
                redraw(self.windows[ENTRY]);
            }
            return;
        }
        let count = self.groups.iter().filter(|g| !g.is_empty()).count();
        edit.offset = edit
            .offset
            .saturating_add_signed(if up { -1 } else { 1 })
            .min(count.saturating_sub(VISIBLE_GROUPS));
        redraw(self.windows[ENTRY]);
    }
    pub(crate) fn entry_edit_action(&mut self, a: Action) {
        if matches!(a, A::Cancel | A::Close) {
            self.close_entry();
            return;
        }
        if self.library_busy() {
            return;
        }
        let Some(edit) = self.editor.edit.as_mut() else { return };
        let popup = edit.dropdown.take();
        if popup.is_some() && !matches!(a, A::Group(_) | A::Close) {
            redraw(self.windows[ENTRY]);
            return;
        }
        match a {
            A::DefaultGroup => {
                let current = title(edit.fields[1]);
                let mut groups = self.groups.iter().filter(|g| !g.is_empty());
                let count = groups.clone().count();
                if count > 0 {
                    let index = groups.position(|g| *g == current).unwrap_or(0);
                    edit.dropdown = Some(index);
                    edit.offset = index.min(count.saturating_sub(VISIBLE_GROUPS));
                }
                if !self.testing {
                    unsafe {
                        SetFocus(edit.fields[1]);
                    }
                }
            }
            A::Group(index) if popup.is_some() => {
                if let Some(group) = self.groups.iter().filter(|g| !g.is_empty()).nth(index) {
                    set_text(edit.fields[1], group);
                    unsafe {
                        SendMessageW(edit.fields[1], 0xb1, 0, -1);
                    }
                }
            }
            A::Library(BROWSE) => {
                let id = edit.index;
                self.browse_icon(id);
            }
            A::Library(RESTORE) => {
                edit.replace(None);
                self.status.clear();
            }
            A::Library(n) if (PRESET..PRESET + icons::COUNT).contains(&n) => {
                if let Some(Some((bytes, _))) = self.editor.previews.get(n - PRESET) {
                    edit.replace(Some(Arc::from(bytes.as_slice())));
                    self.status.clear();
                }
            }
            A::Submit => {
                let name = title(edit.fields[0]);
                let category = title(edit.fields[1]);
                let (name, category) = (name.trim(), category.trim());
                let idx = edit.index;
                if name.is_empty() {
                    edit.message = "请输入软件名称。".into();
                } else if category.encode_utf16().count() > MAX_GROUP {
                    edit.message = "分组名称最多可包含 40 个字符。".into();
                } else if !self.root.apps().get(idx).is_some_and(|item| item.text("Target") == edit.path) {
                    edit.message = "软件列表已变化，请重新选择。".into();
                } else {
                    let direct = edit.owner == PANEL;
                    let mut replacement = self.root.apps()[idx].clone();
                    replacement.set("Name", name);
                    if replacement.text("Category") != category {
                        replacement.set("Category", category);
                        replacement.remove_key("AllOnly");
                    }
                    if let Some(bytes) = edit.icon.clone() {
                        replacement.set("IconPng", Value::Image(bytes));
                    } else {
                        replacement.remove_key("IconPng");
                    }
                    let path = edit.path.clone();
                    // Launcher.Edit persists the row on its own Save button. Never
                    // commit the preferences draft or apply an index from a sorted
                    // or filtered view to a different item on disk.
                    let saved = if direct {
                        Some(idx)
                    } else {
                        self.backup
                            .as_ref()
                            .and_then(|root| root.apps().iter().position(|item| item.text("Target") == path))
                    };
                    if let Some(id) = saved {
                        self.complete_history();
                        let library = self.backup.as_mut().unwrap_or(&mut self.root);
                        let mut row = library.apps()[id].clone();
                        for key in ["Name", "Category", "IconPng", "AllOnly"] {
                            let value = replacement.get(key);
                            if matches!(value, Value::Nil) {
                                row.remove_key(key);
                            } else {
                                row.set(key, value.clone());
                            }
                        }
                        let previous = std::mem::replace(&mut library.entries()[id], row);
                        if let Err(error) = self.store.save(library) {
                            library.entries()[id] = previous;
                            self.editor.edit.as_mut().unwrap().message = format!("无法保存收纳库。 {error}");
                            redraw(self.windows[ENTRY]);
                            return;
                        }
                    }
                    if !direct {
                        self.root.entries()[idx] = replacement;
                    }
                    self.worker.retain_images(|key| !key.eq_ignore_ascii_case(&path));
                    self.close_entry();
                    self.rebuild();
                    if !direct && self.view.contains(&idx) {
                        self.select_with(idx, false, false);
                    }
                    for i in [DOCK, BAR, TOOLS] {
                        if visible(self.windows[i]) {
                            redraw(self.windows[i]);
                        }
                    }
                    return;
                }
            }
            _ => return,
        }
        redraw(self.windows[ENTRY]);
    }
    pub(crate) fn entry_edit_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let Some(edit) = self.editor.edit.as_ref() else { return };
        let s = Style::new(false);
        let mut f = Form { c, s, hot: self.hover[ENTRY], pressed: self.pressed_action(ENTRY), hits };
        c.fill(rect(0, 0, c.w, c.h), 0, s.bg);
        let scroll = edit.scroll;
        let bottom = 457 - edit.overflow;
        c.box_at(rect(22, 68, 462, bottom - 68), 15, s.card, s.line);
        let focus = unsafe { GetFocus() };
        for (j, (y, label)) in [(84, "软件名称"), (156, "分组（可输入新名称）")].into_iter().enumerate()
        {
            let y = y - scroll;
            c.text(rect(41, y, 424, 18), label, 13, if j == 0 { 0x405875 } else { s.text });
            let active = focus == edit.fields[j] || unsafe { IsChild(edit.fields[j], focus) } != 0;
            c.box_at(
                rect(41, y + 24, 424, 36),
                7,
                s.field,
                if active || j == 1 && edit.dropdown.is_some() {
                    s.accent
                } else if j == 1 && f.hot == A::DefaultGroup {
                    0x80b2fb
                } else {
                    s.stroke
                },
            );
        }
        let arrow = rect(438, 180 - scroll, 27, 36);
        c.glyph(arrow, 0xe70d, 10, s.muted);
        f.hits.push((arrow, A::DefaultGroup));
        let tile = rect(41, 232 - scroll, 48, 48);
        if let Some(pic) = &edit.picture {
            c.picture(tile, pic, 1);
        } else {
            icon(c, &mut self.worker, tile, &edit.path, None);
        }
        f.icon_button(rect(109, 238 - scroll, 136, 36), A::Library(BROWSE), 0xe91b, "从文件选择…", false);
        f.button(rect(253, 238 - scroll, 118, 36), A::Library(RESTORE), "恢复软件图标", false);
        c.text(rect(41, 291 - scroll, 240, 18), "内置图标", 13, s.text);
        for (i, preset) in self.editor.previews.iter().enumerate() {
            let Some((bytes, pic)) = preset else { continue };
            let b = rect(43 + i as i32 % 6 * 70, 313 - scroll + i as i32 / 6 * 67, 66, 63);
            let a = A::Library(PRESET + i);
            let checked = edit.icon.as_deref() == Some(bytes.as_slice());
            if checked {
                c.box_at(b, 9, 0xeaf2ff, 0x80b2fb);
            } else if f.hot == a {
                c.fill(b, 9, 0xf1f6fd);
            }
            c.picture(rect(b.x + 17, b.y + 6, 32, 32), pic, 1);
            c.center(
                rect(b.x, b.y + 40, b.w(), 18),
                icons::label(i),
                12,
                if checked { 0x1455bf } else { s.body },
            );
            f.hits.push((b, a));
        }
        if edit.overflow > 0 {
            f.hits.retain_mut(|(b, _)| {
                b.y = b.y.max(78);
                b.bottom = b.bottom.min(bottom - 10);
                b.h() > 0
            });
            c.fill(rect(0, 0, c.w, 68), 0, s.bg);
            c.fill(rect(0, bottom, c.w, c.h - bottom), 0, s.bg);
            c.fill(rect(40, 69, 426, 9), 0, s.card);
            c.fill(rect(40, bottom - 10, 426, 9), 0, s.card);
            c.outline(rect(22, 68, 462, bottom - 68), 15, 1, s.line, 255);
            if let Some((track, thumb)) = edit.rail() {
                let active = f.hot == A::Rail || matches!(self.drag, Some((ENTRY, A::Rail, _)));
                let width = if active { 7 } else { 5 };
                let b = rect(thumb.x + (thumb.w() - width) / 2, thumb.y, width, thumb.h());
                c.fill(b, 3, if active { s.accent } else { s.muted });
                f.hits.push((track, A::Rail));
            }
        }
        c.fill(rect(22, 18, 36, 36), 10, 0xe6efff);
        c.glyph(rect(22, 18, 36, 36), 0xe70f, 19, s.accent);
        c.semibold(rect(69, 18, 360, 36), TITLES[ENTRY], 22, s.text);
        let note = rect(24, bottom + 9, 458, edit.note_height);
        c.paragraph(note, edit.note(&self.status), 12, s.muted);
        f.hits.push((note, A::None));
        f.button(rect(316, c.h - 52, 74, 36), A::Cancel, "取消", false);
        f.button(rect(398, c.h - 52, 86, 36), A::Submit, "保存", true);
        if focus == self.windows[ENTRY] && edit.focus != A::None {
            if let Some((b, _)) = f.hits.iter().find(|(_, a)| *a == edit.focus) {
                c.outline(b.inset(1), 9, 1, if edit.preset().is_some() { 0x104db6 } else { s.accent }, 255);
            }
        }
        if let Some(selected) = edit.dropdown {
            let groups = self.groups.iter().filter(|g| !g.is_empty());
            let n = groups.clone().count();
            let height = 10 + n.min(VISIBLE_GROUPS) as i32 * 34;
            let popup = rect(41, (216 - scroll).min(c.h - height).max(0), 424, height);
            c.box_at(popup, 11, s.card, s.stroke);
            f.hits.clear();
            for (row, (i, g)) in groups.enumerate().skip(edit.offset).take(VISIBLE_GROUPS).enumerate() {
                let b = rect(46, popup.y + 5 + 34 * row as i32, 414, 34);
                let a = A::Group(i);
                if f.hot == a || selected == i {
                    c.fill(b, 7, if f.hot == a { s.hover } else { s.selected });
                }
                c.text(b.inset(8), g, 14, s.text);
                f.hits.push((b, a));
            }
            if n > VISIBLE_GROUPS {
                let size = (238 * VISIBLE_GROUPS / n).max(18);
                c.fill(
                    rect(
                        457,
                        popup.y + 5 + ((238 - size) * edit.offset / (n - VISIBLE_GROUPS)) as i32,
                        4,
                        size as i32,
                    ),
                    2,
                    s.muted,
                );
            }
        }
        #[cfg(native_test)]
        if check::capturing() {
            for (field, b) in edit.fields.into_iter().zip([NAME_BOX, GROUP_BOX]) {
                if visible(field) {
                    c.draw_editor(field, rect(b.x, b.y - scroll, b.w(), b.h()));
                }
            }
        }
    }
}
