//! Settings edits always mutate the existing draft, so Close still cancels
//! changes and Save persists them in the same transaction as the other pages.
use super::*;
use crate::data::same_group;
use std::{collections::HashSet, sync::Arc, thread};
#[path = "library_icons.rs"]
mod icons;
pub(crate) use icons::import_scaled;
pub(super) fn preview_icon(index: usize) -> Option<Picture> {
    Picture::load(&icons::preset(index)?)
}
#[path = "entry_edit.rs"]
mod entry_edit;
#[path = "library_rows.rs"]
mod rows;
#[cfg(native_test)]
#[path = "library_editor_check.rs"]
mod tests;

const CREATE: usize = 0;
pub(crate) const MANAGE: usize = 1;
const BACK: usize = 2;
const RENAME: usize = 3;
const UP: usize = 4;
const DOWN: usize = 5;
const DELETE: usize = 6;
const ALL: usize = 7;
const CLEAR: usize = 8;
const MOVE: usize = 9;
const PIN: usize = 10;
const REMOVE: usize = 11;
const MOVE_NEW: usize = 12;
const ICON: usize = 13;
const BROWSE: usize = 14;
const RESTORE: usize = 15;
const UNPIN: usize = 16;
const PRESET: usize = 17;
const ITEM: usize = 32;
const ROWS: usize = 5;
const MAX_GROUP: usize = 40;
const IMPORTING: &str = "正在处理图标…";

struct Pending {
    target: String,
    item: usize,
    worker: thread::JoinHandle<Option<Vec<u8>>>,
}
#[derive(Default)]
pub(crate) struct Editor {
    selection: HashSet<usize>,
    anchor: Option<usize>,
    keep_selection: bool,
    groups: bool,
    group: usize,
    scroll: usize,
    rail_origin: usize,
    resume: Option<usize>,
    palette: Option<usize>,
    edit: Option<entry_edit::EntryEdit>,
    previews: Vec<Option<(Vec<u8>, Picture)>>,
    pending: Option<Pending>,
}
// Keep the full gutter clickable. The software list has an alphabet rail
// immediately after its gutter, while group rows use the full card width.
fn rail_geometry(groups: bool, offset: usize, len: usize) -> Option<(Rect, Rect)> {
    if len <= ROWS {
        return None;
    }
    let track = rect(if groups { 937 } else { 883 }, 290, 14, 254);
    let height = (track.h() as usize * ROWS / len).max(18);
    let travel = track.h() as usize - height;
    let limit = len - ROWS;
    let y = (travel * offset.min(limit) + limit / 2) / limit;
    Some((track, rect(track.x, track.y + y as i32, track.w(), height as i32)))
}
fn list_destination(key: i32, current: usize, len: usize, offset: &mut usize) -> Option<usize> {
    let last = len.checked_sub(1)?;
    let next = match key {
        33 => {
            *offset = offset.saturating_sub(ROWS);
            current.saturating_sub(ROWS)
        }
        34 => {
            *offset = (*offset + ROWS).min(len.saturating_sub(ROWS));
            current + ROWS
        }
        35 => last,
        36 => 0,
        38 => current.saturating_sub(1),
        40 => current + 1,
        _ => return None,
    };
    Some(next.min(last))
}
impl Editor {
    fn group_at(&mut self, at: usize, len: usize) {
        self.group = at.min(len.saturating_sub(1));
        self.scroll = self
            .scroll
            .clamp((self.group + 1).saturating_sub(ROWS), self.group)
            .min(len.saturating_sub(ROWS));
    }
    fn back(&mut self) {
        self.groups = false;
        self.palette = None;
        self.previews = Vec::new();
    }
}
fn group_name(text: &str) -> Result<&str, &'static str> {
    let text = text.trim();
    if text.is_empty() || text.chars().any(char::is_control) || text.encode_utf16().count() > MAX_GROUP {
        Err("分组名称需为 1 至 40 个字符。")
    } else if matches!(text, "全部收纳" | "未分类") {
        Err("「全部收纳」和「未分类」为保留名称。")
    } else {
        Ok(text)
    }
}
fn confirm(owner: H, message: &str) -> bool {
    unsafe { MessageBoxW(owner, wide(message).as_ptr(), wide("启格 · 软件管理").as_ptr(), 0x124) == 6 }
}

impl App {
    pub(crate) fn library_reset(&mut self) {
        if self.editor.edit.is_some() {
            return;
        }
        self.end_library_rail(true);
        let pending = if self.backup.is_some() { self.editor.pending.take() } else { None };
        let resume = self.editor.resume.take();
        // Assigning categories keeps entry indices intact. Reuse the
        // selection only on that path and only for results still visible.
        let keep = self.editor.keep_selection && self.backup.is_some();
        let mut selected = std::mem::take(&mut self.editor.selection);
        self.editor = Editor { pending, ..Default::default() };
        if keep {
            let mut count = 0;
            for (pos, &id) in self.view.iter().enumerate() {
                if selected.contains(&id) {
                    if count == 0 {
                        self.selected = Some(id);
                        self.editor.anchor = Some(id);
                        self.focus = pos;
                        self.offset = pos.min(self.view.len().saturating_sub(ROWS));
                    }
                    count += 1;
                    if count == selected.len() {
                        break;
                    }
                }
            }
            if count == selected.len() {
                self.editor.selection = selected;
            } else if count != 0 {
                self.editor.selection.extend(self.view.iter().copied().filter(|i| selected.remove(i)));
            }
        }
        if let Some(index) = resume.filter(|_| self.backup.is_some() && self.page == 0) {
            self.editor.groups = true;
            self.editor.group_at(index, self.groups.len());
        }
    }
    pub(crate) fn library_busy(&self) -> bool {
        self.editor.pending.is_some()
    }
    fn library_status(&mut self, message: &str) {
        self.status = message.into();
        if self.editor.edit.is_some() {
            redraw(self.windows[ENTRY]);
        }
        redraw(self.windows[PREFS]);
    }
    fn chosen(&self, i: usize) -> bool {
        self.selected == Some(i) || self.editor.selection.contains(&i)
    }
    fn chosen_len(&self) -> usize {
        self.editor.selection.len().max(self.selected.is_some() as usize)
    }
    fn chosen_ids(&self) -> Vec<usize> {
        // Restrict all bulk actions to the current results, in visual order.
        let count = self.chosen_len();
        if count == 0 {
            return Vec::new();
        }
        let len = self.root.apps().len();
        let mut ids = Vec::with_capacity(count.min(self.view.len()));
        for &id in &self.view {
            if id < len && self.chosen(id) {
                ids.push(id);
                if ids.len() == count {
                    break;
                }
            }
        }
        ids
    }
    fn select_with(&mut self, id: usize, ctrl: bool, shift: bool) {
        // A pointer hit is normally in the five visible rows, including
        // when the user has scrolled to the end of a large library.
        let position = self.view
            .iter()
            .skip(self.offset)
            .take(ROWS)
            .position(|&i| i == id)
            .map(|row| self.offset + row)
            .or_else(|| self.view.iter().position(|&i| i == id));
        let Some(position) = position else { return };
        self.select_position(position, ctrl, shift);
    }
    fn select_position(&mut self, position: usize, ctrl: bool, shift: bool) {
        let Some(&id) = self.view.get(position) else { return };
        if id >= self.root.apps().len() {
            return;
        }
        let edit = &mut self.editor;
        if ctrl {
            if let Some(current) = self.selected {
                edit.selection.insert(current);
            }
        } else if !shift && edit.selection.capacity() > 64 {
            // A click after Select All should not keep a full-library
            // hash table around for the rest of the settings session.
            edit.selection = HashSet::new();
        } else {
            edit.selection.clear();
        }
        if shift {
            let anchor =
                edit.anchor.and_then(|key| self.view.iter().position(|&i| i == key)).unwrap_or(position);
            edit.anchor = Some(self.view[anchor]);
            edit.selection.extend(&self.view[anchor.min(position)..=anchor.max(position)]);
        } else {
            edit.anchor = Some(id);
            if !ctrl || !edit.selection.remove(&id) {
                edit.selection.insert(id);
            }
        }
        self.focus = position;
        self.selected =
            if edit.selection.contains(&id) { Some(id) } else { edit.selection.iter().next().copied() };
        self.offset = self.offset.clamp((position + 1).saturating_sub(ROWS), position);
        if !self.testing {
            unsafe {
                SetFocus(self.windows[PREFS]);
            }
        }
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn library_select(&mut self, id: usize) {
        if self.editor.groups || self.editor.palette.is_some() {
            return;
        }
        let ctrl = !self.testing && unsafe { GetKeyState(17) } < 0;
        let shift = !self.testing && unsafe { GetKeyState(16) } < 0;
        self.select_with(id, ctrl, shift);
    }
    fn library_select_all(&mut self) {
        self.editor.selection.clear();
        self.editor.selection.extend(self.view.iter().copied());
        self.selected = self.view.get(self.offset).copied();
        self.editor.anchor = self.selected;
        self.focus = self.offset;
        if !self.testing {
            unsafe {
                SetFocus(self.windows[PREFS]);
            }
        }
    }
    pub(crate) fn library_scroll(&mut self, step: i32) -> bool {
        if self.page != 0 {
            return false;
        }
        if self.editor.groups {
            self.editor.scroll = self
                .editor
                .scroll
                .saturating_add_signed(step as isize)
                .min(self.groups.len().saturating_sub(ROWS));
            redraw(self.windows[PREFS]);
            true
        } else {
            self.editor.palette.is_some()
        }
    }
    fn end_library_rail(&mut self, release: bool) {
        if matches!(self.drag, Some((PREFS, A::Rail, _))) {
            self.drag = None;
            if release && !self.testing {
                unsafe {
                    ReleaseCapture();
                }
            }
            redraw(self.windows[PREFS]);
        }
    }
    pub(crate) fn library_rail(&mut self, m: &Msg, p: Point) -> bool {
        let drag = self.drag.filter(|(i, a, _)| *i == PREFS && *a == A::Rail);
        if m.id == 0x215 && drag.is_some() {
            self.end_library_rail(false);
            return true;
        }
        if self.page != 0 || self.backup.is_none() || self.prompt != A::None || self.editor.palette.is_some() {
            self.end_library_rail(true);
            return false;
        }
        if m.id != 0x201 && !(drag.is_some() && matches!(m.id, 0x200 | 0x202 | 0x20a)) {
            return false;
        }
        let groups = self.editor.groups;
        let (offset, count) = if groups {
            (self.editor.scroll, self.groups.len())
        } else {
            (self.offset, self.view.len())
        };
        let Some((track, thumb)) = rail_geometry(groups, offset, count) else {
            self.end_library_rail(true);
            return false;
        };
        let next = if let Some((_, _, start)) = drag {
            if m.id == 0x20a {
                return true;
            }
            // Calculate from the original row, not from a rounded thumb
            // position. Even a 10k-row list must stay put on click/release.
            let travel = (track.h() - thumb.h()) as i64;
            let limit = (count - ROWS) as i64;
            let delta = ((p.y - start.y) as i64 * limit + travel / 2).div_euclid(travel);
            if m.id == 0x202 {
                self.end_library_rail(true);
                self.hover[PREFS] = self.hit(PREFS, p);
            }
            (self.editor.rail_origin as i64 + delta).clamp(0, limit) as usize
        } else {
            if !track.inside(p) || self.hit(PREFS, p) != A::Rail {
                return false;
            }
            if !self.testing {
                unsafe {
                    SetFocus(m.hwnd);
                }
            }
            if thumb.inside(p) {
                self.editor.rail_origin = offset;
                self.drag = Some((PREFS, A::Rail, p));
                if !self.testing {
                    unsafe {
                        SetCapture(m.hwnd);
                    }
                }
                redraw(m.hwnd);
                return true;
            }
            if p.y < thumb.y { offset.saturating_sub(ROWS) } else { (offset + ROWS).min(count - ROWS) }
        };
        if next != offset {
            if groups {
                self.editor.scroll = next;
            } else {
                self.offset = next;
                self.focus = next;
            }
            redraw(m.hwnd);
        }
        true
    }
    pub(crate) fn library_key(&mut self, i: usize, key: i32) -> bool {
        if i != PREFS || self.page != 0 || self.prompt != A::None {
            return false;
        }
        if !self.testing && unsafe { GetForegroundWindow() } != self.windows[PREFS] {
            return false;
        }
        if matches!(self.drag, Some((PREFS, A::Rail, _))) {
            if key == 27 {
                self.end_library_rail(true);
            }
            return true;
        }
        if key == 27 && (self.editor.groups || self.editor.palette.is_some()) {
            self.library_action(BACK);
            return true;
        }
        if !self.testing {
            extern "system" {
                fn GetFocus() -> H;
            }
            let active = unsafe { GetFocus() };
            if self.controls.contains(&active) {
                return false;
            }
        }
        if self.editor.palette.is_some() {
            return false;
        }
        if self.editor.groups {
            let n = self.groups.len();
            if let Some(next) = list_destination(key, self.editor.group, n, &mut self.editor.scroll) {
                self.editor.group_at(next, n);
                redraw(self.windows[PREFS]);
                return true;
            }
            match key {
                113 => self.library_action(RENAME),
                46 => self.library_action(DELETE),
                _ => return false,
            }
            return true;
        }
        let ctrl = !self.testing && unsafe { GetKeyState(17) } < 0;
        let shift = !self.testing && unsafe { GetKeyState(16) } < 0;
        let current = if self.selected.is_some() { self.focus } else { self.offset };
        if let Some(next) = list_destination(key, current, self.view.len(), &mut self.offset) {
            let at = if self.selected.is_none() && matches!(key, 38 | 40) { self.offset } else { next };
            self.select_position(at, ctrl && shift, shift);
            return true;
        }
        match key {
            65 if ctrl => self.library_action(ALL),
            27 if self.chosen_len() > 1 => self.library_action(CLEAR),
            46 if self.chosen_len() > 0 => self.library_action(REMOVE),
            113 if self.chosen_len() == 1 => self.action(PREFS, A::EditName),
            _ => return false,
        }
        true
    }
    // In a large import the number of pinned apps is normally tiny compared
    // with the selection. Do not clone every selected path just to unpin it.
    fn unpin_ids(&mut self, ids: &[usize]) {
        let mut keep: HashSet<_> = self.root.pins().iter().map(|s| s.string().to_ascii_lowercase()).collect();
        if keep.is_empty() {
            return;
        }
        let before = keep.len();
        for &id in ids {
            if let Some(entry) = self.root.apps().get(id) {
                keep.remove(&entry.text("Target").to_ascii_lowercase());
                if keep.is_empty() {
                    break;
                }
            }
        }
        if before != keep.len() {
            self.root
                .options()
                .field("DockPins")
                .edit()
                .retain(|p| keep.contains(&p.string().to_ascii_lowercase()));
        }
    }
    fn selected_pin(&mut self, pin: bool) {
        let ids = self.chosen_ids();
        if ids.is_empty() {
            return;
        }
        if !pin {
            self.unpin_ids(&ids);
            self.status = "已从 Dock 取消固定所选软件。".into();
        } else {
            let mut existing: HashSet<_> =
                self.root.pins().iter().map(|s| s.string().to_ascii_lowercase()).collect();
            let additions: Vec<_> = ids
                .into_iter()
                .map(|id| self.root.apps()[id].text("Target"))
                .filter(|path| !path.is_empty() && existing.insert(path.to_ascii_lowercase()))
                .map(Value::from)
                .collect();
            if !additions.is_empty() {
                self.root.options().field("DockPins").edit().extend(additions);
            }
            self.status = "已将所选软件固定到 Dock。".into();
        }
        self.layout();
    }
    fn preserve_group_filter(&mut self) {
        // Older profiles derive some groups from their entries. Without
        // freezing that order, moving the last item could silently switch
        // the current filter to the following group.
        if self.group != 0 && self.root.get("CategoryOrder").array().len() < self.groups.len() {
            let order = self.groups.iter().map(|g| Value::from(g.as_str())).collect();
            self.root.set("CategoryOrder", Value::list(order));
        }
    }
    fn remove_selected(&mut self, ids: &mut [usize]) {
        if ids.is_empty() {
            return;
        }
        self.preserve_group_filter();
        self.unpin_ids(ids);
        // chosen_ids is unique but in display order. Reuse the list for
        // an in-order pass instead of building a second selection table.
        ids.sort_unstable();
        let mut remaining = ids.iter().copied().peekable();
        let mut pos = 0;
        self.root.entries().retain(|_| {
            let keep = remaining.next_if_eq(&pos).is_none();
            pos += 1;
            keep
        });
        self.worker.clear_images();
        self.status = format!("已移出 {} 项软件，原文件保留。", ids.len());
        self.changed();
    }
    fn move_selected(&mut self, group: Option<&str>) -> bool {
        let ids = self.chosen_ids();
        if ids.is_empty() {
            return false;
        }
        let count = ids.len();
        // Multi-select already owns the IDs. A single selected item may
        // have been selected programmatically without touching the set.
        if let [id] = ids.as_slice() {
            self.editor.selection.insert(*id);
        }
        self.editor.keep_selection = true;
        self.preserve_group_filter();
        let entries = self.root.entries();
        for id in ids {
            let entry = &mut entries[id];
            entry.set("Category", group.unwrap_or(""));
            entry.set("AllOnly", group.is_none());
        }
        self.status = match group {
            Some(group) => format!("已将 {count} 项软件移至「{}」。", name(group)),
            None => format!("已将 {count} 项软件设为仅在全部收纳中显示。"),
        };
        true
    }
    pub(crate) fn library_move_menu(&mut self) {
        if self.testing || self.chosen_len() == 0 {
            return;
        }
        let mut items = vec![(1, "新建分组…".into()), (2, "仅在全部显示".into()), (3, "未分类".into())];
        items.extend(
            self.groups
                .iter()
                .enumerate()
                .filter(|(_, g)| !g.is_empty())
                .map(|(i, g)| (i as u32 + 4, g.clone())),
        );
        let group = match menu(self.windows[PREFS], &items) {
            0 => return,
            1 => {
                self.prompt(A::Library(MOVE_NEW), "");
                self.library_status("输入新分组名称，确认后将移动所选软件。");
                return;
            }
            2 => None,
            3 => Some(String::new()),
            other => {
                let Some(g) = self.groups.get(other as usize - 4) else { return };
                Some(g.clone())
            }
        };
        if self.move_selected(group.as_deref()) {
            self.changed();
        }
    }
    fn order_groups(&mut self, order: &[String]) {
        self.root.set("CategoryOrder", Value::list(order.iter().map(|s| Value::from(s.as_str())).collect()));
    }
    fn reorder_group(&mut self, step: isize) {
        let from = self.editor.group;
        let Some(to) = from.checked_add_signed(step).filter(|&n| n < self.groups.len()) else { return };
        if from >= self.groups.len() {
            return;
        }
        // Imported profiles may omit some groups or contain duplicates. Only
        // materialize a complete order if it is not already synchronized.
        let order = self.root.get("CategoryOrder").array();
        if order.len() != self.groups.len() || !order.iter().zip(&self.groups).all(|(a, b)| a.string() == b) {
            let labels = self.groups.iter().map(|s| Value::from(s.as_str())).collect();
            self.root.set("CategoryOrder", Value::list(labels));
        }
        self.root.field("CategoryOrder").edit().swap(from, to);
        self.groups.swap(from, to);
        self.group_counts.swap(from, to);
        self.group = if self.group == from + 1 {
            to + 1
        } else if self.group == to + 1 {
            from + 1
        } else {
            self.group
        };
        // The visible entries and desktop layout are unchanged. The caller
        // redraws the settings list, and the panel reads this order on show.
        self.editor.group_at(to, self.groups.len());
    }
    fn edit_group(&mut self, new: Option<&str>) -> bool {
        let at = self.editor.group;
        let Some(old) = self.groups.get(at).cloned() else { return false };
        if new.is_none() && old.is_empty() {
            return false;
        }
        if new == Some(&old) {
            return true;
        }
        let mut order = self.groups.clone();
        let mut changed = 0;
        let same = |entry: &Value| !entry.flag("AllOnly") && same_group(entry.text("Category"), &old);
        if self.group_counts[at] != 0 {
            for entry in self.root.entries().iter_mut().filter(|e| same(e)) {
                entry.set("Category", new.unwrap_or(""));
                changed += 1;
            }
        }
        if !matches!(self.root.cfg().get("DisplayCategory"), Value::Nil)
            && same_group(self.root.cfg().text("DisplayCategory"), &old)
        {
            if let Some(label) = new {
                self.root.options().set("DisplayCategory", label);
            } else {
                self.root.options().remove_key("DisplayCategory");
            }
        }
        if let Some(label) = new {
            order[at] = label.to_string();
            self.status = format!("已将「{}」改为「{label}」。", name(&old));
        } else {
            order.remove(at);
            if self.group == at + 1 {
                self.group = 0;
            } else if self.group > at + 1 {
                self.group -= 1;
            }
            self.status = if changed == 0 {
                format!("已删除空分组「{old}」。")
            } else {
                format!("已删除「{old}」，{changed} 项软件已移到「未分类」。")
            };
        }
        self.order_groups(&order);
        self.editor.resume = Some(at.min(order.len().saturating_sub(1)));
        true
    }
    pub(crate) fn library_submit(&mut self, id: usize, text: &str) -> bool {
        if id == RENAME
            && self.editor.groups
            && text.trim() == "未分类"
            && self.groups.get(self.editor.group).is_some_and(String::is_empty)
        {
            self.editor.resume = Some(self.editor.group);
            return true;
        }
        let label = match group_name(text) {
            Ok(value) => value,
            Err(error) => {
                self.library_status(error);
                return false;
            }
        };
        if self
            .groups
            .iter()
            .enumerate()
            .any(|(i, g)| !(id == RENAME && i == self.editor.group) && same_group(g.trim(), label))
        {
            self.library_status("分组名称重复，请换一个名称。");
            return false;
        }
        match id {
            CREATE | MOVE_NEW => {
                if id == MOVE_NEW && !self.move_selected(Some(label)) {
                    self.library_status("当前选择已失效，请重新选择。");
                    return false;
                }
                let mut order = self.groups.clone();
                order.push(label.into());
                self.order_groups(&order);
                if self.editor.groups {
                    self.editor.resume = Some(order.len() - 1);
                }
                if id == CREATE {
                    self.status = format!("已新建分组「{label}」。");
                }
                true
            }
            RENAME if self.editor.groups => self.edit_group(Some(label)),
            _ => false,
        }
    }
    fn apply_icon(&mut self, id: usize, png: Option<Vec<u8>>) {
        let Some(item) = self.root.apps().get(id) else { return };
        let unchanged = match (item.get("IconPng"), &png) {
            (Value::Nil, None) => true,
            (Value::Image(current), Some(next)) => current.as_ref() == next.as_slice(),
            _ => false,
        };
        if unchanged {
            self.editor.back();
            self.library_status("已在使用该图标。");
            return;
        }
        let target = item.text("Target").to_owned();
        if let Some(bytes) = png {
            self.root.entries()[id].set("IconPng", Value::Image(Arc::from(bytes)));
            self.status = "已更换软件图标。".into();
        } else {
            self.root.entries()[id].remove_key("IconPng");
            self.status = "已恢复软件原图标。".into();
        }
        self.worker.retain_images(|key| !key.eq_ignore_ascii_case(&target));
        self.effects.reset_icons();
        self.editor.back();
        for h in [PREFS, PANEL, BAR, DOCK] {
            redraw(self.windows[h]);
        }
        if self.backup.is_none() {
            self.persist();
        }
    }
    pub(crate) fn library_icon(&mut self, owner: usize, id: usize, restore: bool) {
        if id >= self.root.apps().len() || self.library_busy() {
            return;
        }
        if restore {
            self.apply_icon(id, None);
            return;
        }
        if owner != PREFS {
            self.settings(0);
        }
        self.editor.back();
        self.editor.selection = HashSet::new();
        self.editor.anchor = Some(id);
        self.selected = Some(id);
        self.editor.palette = Some(id);
        redraw(self.windows[PREFS]);
    }
    fn browse_icon(&mut self, id: usize) {
        if self.testing || self.library_busy() || id >= self.root.apps().len() {
            return;
        }
        let filter = "图标与图片\0*.ico;*.png;*.jpg;*.jpeg;*.bmp\0";
        let Some(file) =
            pick(self.windows[if self.editor.edit.is_some() { ENTRY } else { PREFS }], filter, false)
                .into_iter()
                .next()
        else {
            return;
        };
        let target = self.root.apps()[id].text("Target").to_owned();
        let Ok(worker) =
            thread::Builder::new().name("library-icon".into()).spawn(move || icons::import(Path::new(&file)))
        else {
            self.library_status("暂时无法处理图标，请稍后再试。");
            return;
        };
        self.editor.pending = Some(Pending { target, item: id, worker });
        self.library_status(IMPORTING);
    }
    pub(crate) fn library_tick(&mut self) {
        if self.page != 0 && self.editor.edit.is_none() && !self.editor.previews.is_empty() {
            self.editor.previews = Vec::new();
        }
        if !self.editor.pending.as_ref().is_some_and(|job| job.worker.is_finished()) {
            return;
        }
        let Some(job) = self.editor.pending.take() else { return };
        if self.backup.is_none() && self.editor.edit.is_none() {
            return;
        }
        if !self.root.apps().get(job.item).is_some_and(|v| v.text("Target") == job.target) {
            self.library_status("软件列表已变化，请重新选择图标。");
            return;
        }
        match job.worker.join() {
            Ok(Some(bytes)) => {
                if let Some(edit) = self.editor.edit.as_mut() {
                    edit.replace(Some(Arc::from(bytes)));
                    self.library_status("");
                } else {
                    self.apply_icon(job.item, Some(bytes));
                }
            }
            _ => self.library_status("无法读取图标，请选择有效的 ICO、PNG、JPG 或 BMP 图片。"),
        }
    }
    pub(crate) fn library_action(&mut self, id: usize) {
        if self.backup.is_none() || self.page != 0 || self.prompt != A::None {
            return;
        }
        if self.library_busy() {
            if id == BACK {
                self.editor.pending = None;
                self.editor.back();
                self.library_status("已取消更换图标。");
            }
            return;
        }
        if let Some(i) = self.editor.palette {
            match id {
                BACK => self.editor.back(),
                BROWSE => self.browse_icon(i),
                RESTORE => self.apply_icon(i, None),
                n if (PRESET..PRESET + icons::COUNT).contains(&n) => {
                    if let Some(bytes) = self
                        .editor
                        .previews
                        .get_mut(n - PRESET)
                        .and_then(Option::take)
                        .map(|(png, _)| png)
                        .or_else(|| icons::preset(n - PRESET))
                    {
                        self.apply_icon(i, Some(bytes));
                    } else {
                        self.library_status("无法载入内置图标。");
                    }
                }
                _ => return,
            }
        } else if self.editor.groups {
            match id {
                BACK => self.editor.back(),
                RENAME => {
                    if let Some(group) = self.groups.get(self.editor.group) {
                        let initial = name(group).to_owned();
                        self.prompt(A::Library(RENAME), &initial);
                        self.library_status("请输入新的分组名称。");
                    }
                }
                UP => self.reorder_group(-1),
                DOWN => self.reorder_group(1),
                DELETE => {
                    let Some(old) = self.groups.get(self.editor.group).filter(|s| !s.is_empty()) else {
                        return;
                    };
                    let count = self.group_counts[self.editor.group];
                    let msg = if count == 0 {
                        format!("删除空分组「{old}」？")
                    } else {
                        format!("删除「{old}」？组内 {count} 项软件将移至「未分类」，原文件保留。")
                    };
                    if !self.testing && confirm(self.windows[PREFS], &msg) && self.edit_group(None) {
                        self.changed();
                    }
                }
                n if n >= ITEM && n - ITEM < self.groups.len() => {
                    self.editor.group_at(n - ITEM, self.groups.len());
                    if !self.testing {
                        unsafe {
                            SetFocus(self.windows[PREFS]);
                        }
                    }
                }
                _ => return,
            }
        } else {
            match id {
                MANAGE => {
                    self.editor.groups = true;
                    self.editor.group_at(self.group.saturating_sub(1), self.groups.len());
                    if !self.testing {
                        unsafe {
                            SetFocus(self.windows[PREFS]);
                        }
                    }
                }
                ALL => self.library_select_all(),
                CLEAR => {
                    self.editor.selection = HashSet::new();
                    self.editor.anchor = None;
                    self.selected = None;
                }
                PIN => self.selected_pin(true),
                UNPIN => self.selected_pin(false),
                MOVE => self.library_move_menu(),
                REMOVE => {
                    let mut ids = self.chosen_ids();
                    let msg = format!("从收纳库移出 {} 项软件？原文件将保留。", ids.len());
                    if !ids.is_empty() && !self.testing && confirm(self.windows[PREFS], &msg) {
                        self.remove_selected(&mut ids);
                    }
                }
                ICON if self.chosen_len() == 1 => {
                    if let Some(i) = self.selected {
                        self.library_icon(PREFS, i, false);
                    }
                }
                n if n >= ITEM => self.select_with(n - ITEM, true, false),
                _ => return,
            }
        }
        redraw(self.windows[PREFS]);
    }
}
