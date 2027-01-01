//! The clock and banner share one clipped slot. Seeing a reminder only
//! removes the island dot. Opening, ticking or clearing changes read history.
use super::*;
use std::collections::HashMap;

const HOLD: Duration = Duration::from_millis(3200);
const TURN: Duration = Duration::from_millis(220);
const FRESH: i64 = 240_000_000;
const PAIR: u64 = 60_000_000;
pub(super) const OPEN: usize = 9;
pub(super) const CLEAR_ALL: usize = 510;
pub(super) const FILTER: usize = 1 << 19;
pub(super) const SYSTEM_NOTICES: usize = FILTER + 1;
const SOURCE: usize = FILTER + 2;
const PREVIEW_LIMIT: usize = 16;
const PREVIEW_ROWS: usize = 4;
const ROW_HEIGHT: i32 = 76;

fn filter_width(name: &str) -> i32 {
    (18 + name.chars().take(21).map(|c| if c.is_ascii() { 8 } else { 13 }).sum::<i32>()).clamp(44, 162)
}
impl Inbox {
    fn filter_height(&self, update: bool) -> i32 {
        if self.categories.len() + usize::from(update) < 2 {
            return 0;
        }
        let mut width = 0;
        for name in &self.categories {
            width += filter_width(name) + 4;
            if width > 295 {
                return 68;
            }
        }
        36
    }
    fn inline_count(&self, update: bool) -> usize {
        let filter = self.inline_filter.as_ref().filter(|_| self.filter_height(update) > 0);
        self.entries.iter().filter(|e| !e.done && filter.is_none_or(|f| f == &e.source)).count()
            + usize::from(update && filter.is_none())
    }
}

// DesktopIsland.OpenNotifications. Only dispatched by a click on the bell.
#[cfg(not(native_test))]
fn system_notifications() {
    #[link(name = "ntdll")]
    extern "system" {
        fn RtlGetVersion(version: *mut u32) -> i32;
    }
    extern "system" {
        fn keybd_event(key: u8, scan: u8, flags: u32, extra: usize);
    }
    let mut version = [0u32; 69];
    version[0] = std::mem::size_of_val(&version) as u32;
    unsafe {
        if RtlGetVersion(version.as_mut_ptr()) != 0 {
            return;
        }
        let key = if version[3] >= 22000 { b'N' } else { b'A' };
        keybd_event(0x5b, 0, 0, 0);
        keybd_event(key, 0, 0, 0);
        keybd_event(key, 0, 2, 0);
        keybd_event(0x5b, 0, 2, 0);
    }
}
#[cfg(native_test)]
fn system_notifications() {
    panic!("system notification center must not open in tests");
}
pub(super) const INLINE: usize = 1 << 20;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(super) enum Mark {
    Toast(u64, i64),
    Flash(H, i64),
}
impl Mark {
    fn of(e: &Entry) -> Self {
        if let Some(win) = &e.window {
            Self::Flash(win.hwnd, e.stamp.utc)
        } else {
            let (id, stamp) = e.key();
            Self::Toast(id, stamp)
        }
    }
    fn stamp(self) -> i64 {
        match self {
            Self::Toast(_, t) | Self::Flash(_, t) => t,
        }
    }
}
struct Arrival {
    source: Option<String>,
    day: u32,
    matched: bool,
    page: u64,
}
pub(super) struct Banner {
    since: i64,
    tracked: HashMap<Mark, Arrival>,
    page: u64,
    run: Option<Instant>,
    moving: Option<Instant>,
    origin: f32,
    progress: f32,
    label: String,
    target: Option<Mark>,
}
impl Default for Banner {
    fn default() -> Self {
        Self {
            since: Stamp::utc_now(),
            tracked: HashMap::new(),
            page: 1,
            run: None,
            moving: None,
            origin: 0.,
            progress: 0.,
            label: String::new(),
            target: None,
        }
    }
}
impl Banner {
    fn advance(&mut self, now: Instant) {
        let Some(at) = self.moving else { return };
        let t = (now.saturating_duration_since(at).as_secs_f32() / TURN.as_secs_f32()).min(1.);
        let eased = if t < 0.5 { 4. * t * t * t } else { 1. - 4. * (1. - t).powi(3) };
        let end = if self.run.is_some() { 1. } else { 0. };
        self.progress = self.origin + (end - self.origin) * eased;
        if t >= 1. {
            self.progress = end;
            self.moving = None;
        }
        if self.progress == 0. && self.run.is_none() {
            self.label.clear();
        }
    }
    fn turn(&mut self, now: Instant, show: bool, reduced: bool) {
        self.origin = self.progress;
        if show {
            self.run = Some(now)
        } else {
            self.run = None;
            self.target = None;
            self.page = self.page.wrapping_add(1).max(1);
        }
        self.moving = Some(now);
        if reduced {
            self.advance(now + TURN)
        }
    }
    fn remember(&mut self, entry: &Entry, eligible: bool) -> u64 {
        let mark = Mark::of(entry);
        if let Some(a) = self.tracked.get(&mark) {
            return a.page;
        }
        let mut page = if eligible { self.page } else { 0 };
        if entry.window.is_none() && entry.schedule.is_none() {
            let recent = self
                .tracked
                .iter_mut()
                .filter(|(key, a)| {
                    !a.matched
                        && a.source.as_deref() == Some(entry.source.as_str())
                        && a.day == entry.stamp.day
                        && key.stamp().abs_diff(entry.stamp.utc) <= PAIR
                })
                .max_by_key(|(key, _)| key.stamp());
            if let Some((_, flash)) = recent {
                flash.matched = true;
                page = flash.page;
            }
        }
        self.tracked.insert(
            mark,
            Arrival {
                source: entry.window.as_ref().map(|_| entry.source.clone()),
                day: entry.stamp.day,
                matched: false,
                page,
            },
        );
        page
    }
    fn observe<'a>(
        &mut self,
        entries: impl Iterator<Item = (&'a Entry, bool)>,
        utc: i64,
        now: Instant,
        shown: bool,
        reduced: bool,
    ) -> bool {
        let cutoff = self.since.max(utc.saturating_sub(FRESH));
        self.tracked.retain(|key, _| key.stamp() > cutoff);
        let mut changed = false;
        if self.run.is_some_and(|s| now.saturating_duration_since(s) >= HOLD) {
            self.turn(now, false, reduced);
            changed = true;
        }
        let mut latest: Option<&Entry> = None;
        let mut active = HashSet::new();
        for (entry, eligible) in entries {
            if entry.done || entry.stamp.utc <= cutoff {
                continue;
            }
            let eligible = eligible && shown;
            if self.remember(entry, eligible) != self.page || !eligible || !active.insert(Mark::of(entry)) {
                continue;
            }
            if latest.is_none_or(|v| entry.stamp.utc > v.stamp.utc) {
                latest = Some(entry)
            }
        }
        if let Some(last) = latest {
            let label = match active.len() {
                1 if last.schedule.is_some() => format!("日程提醒 · {}", last.title),
                1 => "叮……收到新通知啦".to_owned(),
                100.. => "叮……99+ 条新通知".to_owned(),
                n => format!("叮……{n} 条新通知"),
            };
            changed |= self.label != label || self.target != Some(Mark::of(last));
            self.label = label;
            self.target = Some(Mark::of(last));
            if self.run.is_none() {
                self.turn(now, true, reduced);
                changed = true;
            }
        } else if self.run.is_some() || !shown && self.moving.is_some() {
            self.turn(now, false, true);
            changed = true;
        }
        changed
    }
}
impl Inbox {
    pub(super) fn unseen(&self, e: &Entry) -> bool {
        !e.done && !self.seen.contains(&Mark::of(e))
    }
    pub(super) fn prune_seen(&mut self) {
        if self.seen.is_empty() {
            return;
        }
        let keep: HashSet<_> = self.entries.iter().filter(|e| !e.done).map(Mark::of).collect();
        self.seen.retain(|k| keep.contains(k));
    }
    pub(super) fn seen_page(&mut self) -> bool {
        let mut page = [None; PAGE];
        for (slot, (_, entry)) in page.iter_mut().zip(self.selected().skip(self.offset)) {
            *slot = Some(Mark::of(entry));
        }
        let count = self.seen.len();
        self.seen.extend(page.into_iter().flatten());
        count != self.seen.len()
    }
}
impl App {
    pub(crate) fn prompt_animating(&self) -> bool {
        self.inbox.banner.moving.is_some()
    }
    pub(crate) fn prompt_frame(&mut self) {
        if self.prompt_animating() {
            self.inbox.banner.advance(Instant::now());
            redraw(self.windows[ISLAND]);
        }
    }
    pub(super) fn prompt_tick(&mut self) {
        let b = &self.inbox.banner;
        let utc = Stamp::utc_now();
        let cutoff = b.since.max(utc.saturating_sub(FRESH));
        // recalc() keeps newest first. Avoid scanning a whole day's inbox on
        // every idle timer and converting the clock to local time each pass.
        if b.run.is_none()
            && b.tracked.is_empty()
            && b.moving.is_none()
            && self.inbox.entries.first().is_none_or(|e| e.stamp.utc <= cutoff)
        {
            return;
        }
        let enabled = !self.muted() && !self.root.cfg().flag("HideIsland") && visible(self.windows[ISLAND]);
        let waiting = enabled && self.island_parked();
        let shown = enabled && !waiting;
        let bar = self.on_bar();
        let state = &mut self.inbox;
        let pending =
            state.entries.iter().take_while(|e| !waiting && e.stamp.utc > cutoff).filter(|e| !e.done).map(
                |e| {
                    let seen = state.seen.contains(&Mark::of(e));
                    let routed =
                        bar && e.schedule.is_none() && !seen && self.tasks.iter().any(|t| e.matches(&t.path));
                    (e, !seen && !routed)
                },
            );
        if state.banner.observe(pending, utc, Instant::now(), shown, self.animation.reduced) {
            redraw(self.windows[ISLAND]);
            self.update_frame_timer();
        }
    }
    pub(crate) fn island_prompt(&self, c: &Canvas, hits: &mut Hits, slot: Rect, _expanded: bool) -> bool {
        let banner = &self.inbox.banner;
        if banner.progress <= 0. || banner.label.is_empty() || self.muted() || slot.h() < 20 || slot.w() < 58
        {
            return false;
        }
        extern "system" {
            fn SaveDC(dc: H) -> i32;
            fn RestoreDC(dc: H, level: i32) -> i32;
            fn IntersectClipRect(dc: H, x: i32, y: i32, r: i32, b: i32) -> i32;
        }
        let clip = slot.scaled(c.dpi);
        let state = unsafe { SaveDC(c.dc) };
        if state == 0 {
            return false;
        }
        if unsafe { IntersectClipRect(c.dc, clip.x, clip.y, clip.right, clip.bottom) } == 0 {
            unsafe {
                RestoreDC(c.dc, state);
            }
            return false;
        }
        let dy = (banner.progress * slot.h() as f32).round() as i32;
        if dy < slot.h() {
            self.island_clock(c, rect(slot.x, slot.y - dy, slot.w(), slot.h()));
        }
        let text = rect(slot.x, slot.y + slot.h() - dy, slot.w(), slot.h());
        c.center(text, &banner.label, if slot.w() < 132 { 12 } else { 14 }, 0x84e9c2);
        unsafe {
            RestoreDC(c.dc, state);
        }
        c.invalidate_text_font();
        if banner.target.is_some() && banner.progress > 0.45 {
            hits.push((slot, A::Inbox(self.inbox.generation + OPEN)));
        }
        true
    }
    pub(super) fn prompt_action(&mut self, id: usize) {
        let kind = id & ACTION_MASK;
        if id & !ACTION_MASK != self.inbox.generation {
            return;
        }
        if kind == SYSTEM_NOTICES {
            if !self.testing {
                system_notifications();
            }
            return;
        } else if (FILTER..INLINE).contains(&kind) {
            let filter = if kind == FILTER {
                None
            } else {
                let Some(source) = self.inbox.categories.get(kind - SOURCE) else { return };
                Some(source.clone())
            };
            if self.inbox.inline_filter != filter {
                self.inbox.inline_filter = filter;
                self.inbox.inline_offset = 0;
                // An old "clear" hit must not be applied to the new source.
                self.inbox.generation = self.inbox.generation.wrapping_add(ACTION_MASK + 1);
                self.redraw_inbox();
            }
            return;
        } else if kind == CLEAR_ALL {
            let filter = self.inbox.inline_filter.clone();
            self.inbox.read(self.store.directory(), |e| filter.as_ref().is_none_or(|f| *f == e.source));
        } else {
            let idx = if kind == OPEN {
                let Some(target) = self.inbox.banner.target else { return };
                self.inbox.entries.iter().position(|e| self.inbox.unseen(e) && Mark::of(e) == target)
            } else {
                Some(kind - INLINE)
            };
            let Some(index) = idx else { return };
            let Some(e) = self.inbox.entries.get(index).filter(|e| !e.done) else { return };
            let source = e.source.clone();
            let direct = source != "微信"
                && (e.window.is_some()
                    || e.schedule.is_some()
                    || registered(&e.app_id)
                    || self.tasks.iter().any(|t| e.matches(&t.path)));
            if direct {
                self.inbox_action(self.inbox.generation + ROW + 2 * index);
            }
            if !direct || !self.inbox.status.is_empty() {
                self.inbox.filter = Some(source);
                let offset = self.inbox.selected().position(|(i, _)| i == index).unwrap_or(0);
                let end = self.inbox.selected().count().saturating_sub(PAGE);
                self.inbox.offset = offset.min(end);
                // A click on this row goes straight to its category. Sending
                // the island toggle here would require clicking a second time.
                self.action(INBOX, A::Inbox(0));
            }
        }
        self.inbox.banner.turn(Instant::now(), false, true);
        self.redraw_inbox();
    }
    pub(crate) fn has_inline_notices(&self) -> bool {
        self.inbox.entries.iter().any(|e| !e.done)
    }
    fn preview_rows(&self) -> usize {
        let available = scale(self.screen.h(), 1.0 / self.dpi)
            - 58
            - self.island_widget_height()
            - self.media_height()
            - self.drive_height()
            - 46
            - self.inbox.filter_height(self.updates.available() || self.updates.percent().is_some());
        (available / ROW_HEIGHT).clamp(1, PREVIEW_ROWS as i32) as usize
    }
    pub(crate) fn island_notice_height(&self) -> i32 {
        let update = self.updates.available() || self.updates.percent().is_some();
        let count = self.inbox.inline_count(update);
        let filters = self.inbox.filter_height(update);
        46 + filters + if count == 0 { 32 } else { ROW_HEIGHT * count.min(self.preview_rows()) as i32 }
    }
    pub(crate) fn island_inbox_scroll(&mut self, step: i32) {
        let update = self.updates.available() || self.updates.percent().is_some();
        let count = self.inbox.inline_count(update).min(PREVIEW_LIMIT);
        if matches!(self.hover[ISLAND], A::Inbox(id) if (FILTER..INLINE).contains(&(id & ACTION_MASK))) {
            self.inbox.inline_category_start = self
                .inbox
                .inline_category_start
                .saturating_add_signed(step as isize)
                .min(self.inbox.categories.len().saturating_sub(1));
        } else {
            self.inbox.inline_offset = self
                .inbox
                .inline_offset
                .saturating_add_signed(step as isize)
                .min(count.saturating_sub(self.preview_rows()));
        }
        redraw(self.windows[ISLAND]);
    }
    #[cfg(native_test)]
    pub(crate) fn inline_inbox_check(&mut self, base: &Path) {
        assert!(self.testing && self.island.inbox);
        let previous = std::mem::take(&mut self.inbox);
        let now = Stamp::now().unwrap();
        for i in 0..8 {
            let at = Stamp { utc: now.utc - i * 10_000_000, ..now };
            let mut entry = Entry::toast(i as u32, at, "Teams", "Teams").unwrap();
            entry.title = format!("项目提醒 {}", i + 1);
            entry.window = Some(Window { hwnd: i as H + 1, pid: 0, birth: 0, path: String::new() });
            self.inbox.entries.push(entry);
        }
        self.inbox.recalc();
        self.arrange_island();
        self.paint(ISLAND);
        let generation = self.inbox.generation;
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Inbox(generation + INLINE)));
        assert_eq!(self.inbox.seen.len(), 8);
        assert_eq!(self.inbox.selected().count(), 8);
        self.island_scroll(99);
        self.paint(ISLAND);
        assert_eq!(self.inbox.inline_offset, 8 - self.preview_rows());
        assert_eq!(self.inbox.seen.len(), 8);
        assert_eq!(self.inbox.selected().count(), 8);
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Inbox(generation + INLINE + 7)));
        super::super::check::capture(self, base, ISLAND, "island-inbox");
        self.island_scroll(-99);
        self.paint(ISLAND);
        assert_eq!(self.inbox.inline_offset, 0);
        self.inbox_action(generation + ROW + 1);
        self.inbox_action(generation + CLEAR_ALL);
        assert_eq!(self.inbox.selected().count(), 7, "stale clear must be ignored");
        self.inbox.entries[1].source = "Outlook".into();
        self.inbox.recalc();
        self.arrange_island();
        self.paint(ISLAND);
        let filter = self.inbox.generation + SOURCE;
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Inbox(filter)));
        self.action(ISLAND, A::Inbox(filter));
        assert_eq!(self.inbox.inline_filter.as_deref(), Some("Outlook"));
        assert_eq!(self.inbox.inline_count(false), 1);
        assert_eq!(self.inbox.inline_count(true), 1);
        super::super::check::capture(self, base, ISLAND, "island-filter");
        self.inbox_action(self.inbox.generation + CLEAR_ALL);
        assert_eq!(self.inbox.selected().count(), 6);
        assert!(self.inbox.entries.iter().all(|e| e.done || e.source == "Teams"));
        assert_eq!(self.inbox.inline_count(true), 7);
        self.inbox_action(self.inbox.generation + CLEAR_ALL);
        assert_eq!(self.inbox.selected().count(), 0);
        assert!(self.inbox.seen.is_empty());
        let saved = std::mem::take(&mut self.updates);
        for (step, name) in [(1, "island-update"), (2, "island-progress"), (3, "island-ready")] {
            self.updates.fixture_notice(step);
            self.arrange_island();
            super::super::check::capture(self, base, ISLAND, name);
            let hits = &self.hits[ISLAND];
            assert_eq!(hits.iter().any(|(_, a)| *a == A::DownloadUpdate), step == 1);
            assert!(hits.iter().any(|(_, a)| *a == A::Inbox(UPDATE)));
        }
        self.updates = saved;
        self.inbox = previous;
    }
    pub(crate) fn island_inbox(&mut self, c: &Canvas, hits: &mut Hits, slot: Rect) {
        let rows_per_page = self.preview_rows();
        let state = &mut self.inbox;
        let hot = self.hover[ISLAND];
        let update = self.updates.available() || self.updates.percent().is_some();
        let filters = state.filter_height(update);
        if filters == 0 {
            state.inline_filter = None;
            state.inline_category_start = 0;
        }
        let filter = state.inline_filter.as_ref();
        let count = state.inline_count(update);
        let limit = count.min(PREVIEW_LIMIT);
        state.inline_offset = state.inline_offset.min(limit.saturating_sub(rows_per_page));
        let generation = state.generation;
        c.bold(rect(slot.x + 6, slot.y, 40, 32), "通知", 15, 0xf9fafc);
        if count > 0 {
            let badge = rect(slot.x + 43, slot.y + 6, if count < 10 { 22 } else { 32 }, 20);
            c.fill(badge, 10, 0x284648);
            c.center_bold(badge, &count.to_string(), 12, 0x84e9c2);
        }
        let button = |hits: &mut Hits, b: Rect, id: usize, label: &str, selected: bool, enabled: bool| {
            let a = A::Inbox(id);
            if selected || hot == a && enabled {
                c.fill(b, 10, if selected { 0x284648 } else { 0x30465d });
            }
            c.center(
                b,
                label,
                13,
                if !enabled {
                    0x677689
                } else if selected {
                    0x84e9c2
                } else {
                    0xedf2fc
                },
            );
            if enabled {
                hits.push((b, a));
            }
        };
        let mut right = slot.right;
        if state.access == Access::Unspecified {
            right -= 48;
            button(hits, rect(right, slot.y + 2, 48, 28), PROMPT, "授权", false, true);
        }
        let bell = rect(right - 32, slot.y, 32, 32);
        let bell_action = A::Inbox(generation + SYSTEM_NOTICES);
        if hot == bell_action {
            c.fill(bell, 10, 0x30465d);
        }
        c.glyph(bell, 0xea8f, 17, 0x84e9c2);
        hits.push((bell, bell_action));
        button(
            hits,
            rect(bell.x - 79, slot.y + 2, 76, 28),
            generation + CLEAR_ALL,
            if filter.is_some() { "清除此类" } else { "一键清除" },
            false,
            count > usize::from(update && filter.is_none()),
        );
        if filters > 0 {
            let y = slot.y + 36;
            button(hits, rect(slot.x + 2, y, 48, 28), generation + FILTER, "全部", filter.is_none(), true);
            let left = slot.x + 53;
            let mut x = left;
            let mut top = y;
            for (i, name) in state.categories.iter().enumerate().skip(state.inline_category_start) {
                let w = filter_width(name);
                if x + w > slot.right - 2 {
                    x = left;
                    top += 32;
                }
                if top >= y + filters {
                    break;
                }
                button(hits, rect(x, top, w, 28), generation + SOURCE + i, name, filter == Some(name), true);
                x += 4 + w;
            }
        }
        let rows = rect(slot.x, slot.y + 36 + filters, slot.w(), slot.h() - 46 - filters);
        if count == 0 {
            let label = match state.access {
                Access::Denied => "Windows 通知权限已关闭。",
                Access::Failed => "读取失败，稍后将自动重试。",
                Access::Unspecified => "授权后可查看 Windows 通知详情。",
                _ => "暂无通知",
            };
            c.text(rect(rows.x + 6, rows.y, rows.w() - 12, rows.h()), label, 13, 0xbecadc);
            return;
        }
        c.fill(rows, 16, 0x162132);
        let previous = state.seen.len();
        let mut index = usize::from(update && filter.is_none());
        if index == 1 && state.inline_offset == 0 {
            let b = rect(rows.x + 3, rows.y + 2, rows.w() - 6, ROW_HEIGHT - 4);
            c.tint(b, 14, 0x84e9c2, 36);
            let mut open = b;
            if self.updates.can_download() {
                let button = rect(b.right - 108, b.y + (b.h() - 30) / 2, 99, 30);
                open.right = button.x - 4;
                c.tint(button, 12, 0x84e9c2, if hot == A::DownloadUpdate { 68 } else { 36 });
                c.center(button, "后台静默更新", 13, 0x84e9c2);
                hits.push((button, A::DownloadUpdate));
            }
            if hot == A::Inbox(UPDATE) {
                c.tint(open, 12, 0xffffff, 34);
            }
            let progress = self.updates.percent();
            let action = if self.updates.ready() {
                "立即安装"
            } else if progress.is_some() {
                "查看详情"
            } else {
                "立即更新"
            };
            let info =
                if progress.is_some() { self.updates.note() } else { self.updates.latest().to_owned() };
            c.center_bold(rect(open.right - 74, b.y, 70, b.h()), action, 13, 0x84e9c2);
            c.bold(rect(b.x + 11, b.y + 10, open.w() - 88, 23), self.updates.update_title(), 14, 0xfafafc);
            c.text(rect(b.x + 11, b.y + 34, open.w() - 88, 24), &info, 12, 0xbecadc);
            hits.push((open, A::Inbox(UPDATE)));
        }
        for (i, entry) in state.entries.iter().enumerate() {
            if entry.done || filter.is_some_and(|f| f != &entry.source) {
                continue;
            }
            state.seen.insert(Mark::of(entry));
            let row = index;
            index += 1;
            if row < state.inline_offset || row >= limit || row >= state.inline_offset + rows_per_page {
                continue;
            }
            let top = rows.y + (row - state.inline_offset) as i32 * ROW_HEIGHT;
            let body = rect(rows.x + 2, top + 1, rows.w() - 4, ROW_HEIGHT - 2);
            let open = A::Inbox(generation + INLINE + i);
            if hot == open {
                c.fill(body, 14, 0x263a52);
            }
            if top > rows.y {
                c.fill(rect(rows.x + 56, top, rows.w() - 68, 1), 0, 0x2c3c52);
            }
            let icon = rect(body.x + 9, top + 21, 34, 34);
            let path = entry
                .window
                .as_ref()
                .map(|w| w.path.as_str())
                .filter(|p| !p.is_empty())
                .or_else(|| self.tasks.iter().find(|t| entry.matches(&t.path)).map(|t| t.path.as_str()));
            let handle = path.map_or(0, |p| self.worker.icon(p));
            if handle != 0 {
                c.icon(icon, handle);
            } else {
                c.fill(icon, 11, 0x284648);
                let end = entry.source.chars().next().map_or(0, char::len_utf8);
                c.center_bold(icon, &entry.source[..end], 15, 0x84e9c2);
            }
            let (title, summary) = entry.summary();
            c.bold(rect(body.x + 53, top + 8, body.w() - 136, 22), title, 14, 0x84e9c2);
            let stamp = entry.stamp.minute;
            c.center(
                rect(body.right - 78, top + 8, 50, 22),
                &format!("{:02}:{:02}", stamp / 60, stamp % 60),
                12,
                0xbecadc,
            );
            c.paragraph(
                rect(body.x + 53, top + 31, body.w() - 82, 38),
                if summary.is_empty() { "有新消息，点击查看" } else { &summary },
                13,
                0xbecadc,
            );
            c.glyph(rect(body.right - 25, top, 20, ROW_HEIGHT), 0xe76c, 11, 0xbecadc);
            hits.push((body, open));
        }
        if limit > rows_per_page {
            let height = (rows.h() - 16).max(12);
            let thumb = (height * rows_per_page as i32 / limit as i32).max(12);
            let top =
                rows.y + 8 + (height - thumb) * state.inline_offset as i32 / (limit - rows_per_page) as i32;
            c.fill(rect(rows.right - 5, top, 3, thumb), 2, 0x697e98);
        }
        if state.seen.len() != previous {
            redraw(self.windows[ISLAND]);
        }
    }
}

#[cfg(native_test)]
pub(super) fn check(window: &Window, stamp: Stamp) {
    let mut state = Banner::default();
    let start = Instant::now();
    state.since = stamp.utc - 10_000_000;
    let mut toast = Entry::toast(9, stamp, "微信", "WeChat").unwrap();
    let mut flash = toast.clone();
    flash.window = Some(window.clone());
    let mut old = toast.clone();
    old.stamp.utc = state.since;
    assert!(!state.observe([(&old, true)].into_iter(), stamp.utc, start, true, false));
    assert!(state.observe([(&flash, true)].into_iter(), stamp.utc, start, true, false));
    assert!(state.moving.is_some());
    state.advance(start + TURN / 2);
    assert!((state.progress - 0.5).abs() < 0.02);
    state.advance(start + TURN);
    assert_eq!(state.progress, 1.);
    toast.stamp.utc += 3_000_000;
    let mut second = toast.clone();
    second.id = 11;
    second.stamp.utc += 1;
    state.observe(
        [(&toast, true), (&second, true)].into_iter(),
        second.stamp.utc,
        start + Duration::from_secs(1),
        true,
        false,
    );
    assert_eq!(state.label, "叮……2 条新通知");
    assert_eq!(state.target, Some(Mark::of(&second)));
    state.observe(
        [(&toast, true), (&second, true)].into_iter(),
        stamp.utc + 32_000_000,
        start + HOLD,
        true,
        false,
    );
    assert!(state.target.is_none());
    state.advance(start + HOLD + TURN);
    assert_eq!(state.progress, 0.);
    assert!(!state.observe(
        [(&second, true)].into_iter(),
        stamp.utc + 36_000_000,
        start + HOLD + TURN,
        true,
        false
    ));
    let mut next = Entry::toast(12, stamp, "日程提醒", "").unwrap();
    next.schedule = Some(1);
    next.title = "测试日程".into();
    next.stamp.utc += 40_000_000;
    state.observe([(&next, true)].into_iter(), next.stamp.utc, start + Duration::from_secs(4), true, true);
    assert_eq!(state.label, "日程提醒 · 测试日程");
    assert_eq!(state.progress, 1.);
    state.observe([(&next, false)].into_iter(), next.stamp.utc, start + Duration::from_secs(4), true, true);
    assert_eq!(state.progress, 0.);
    let mut late = Banner::default();
    late.since = state.since;
    late.observe([(&flash, true)].into_iter(), stamp.utc, start, true, true);
    late.observe([(&flash, true)].into_iter(), stamp.utc + 33_000_000, start + HOLD, true, true);
    late.observe([(&toast, true)].into_iter(), stamp.utc + 34_000_000, start + HOLD + TURN, true, true);
    assert!(late.run.is_none(), "a delayed toast must not replay its flash");
    late.observe(
        [(&toast, true)].into_iter(),
        stamp.utc + FRESH + 10_000_000,
        start + Duration::from_secs(30),
        true,
        true,
    );
    assert!(late.tracked.is_empty());
    let mut data = Inbox::default();
    data.entries = (0..8).map(|i| Entry::toast(i, stamp, "Teams", "Teams").unwrap()).collect();
    assert!(data.seen_page());
    assert_eq!(data.entries.iter().filter(|e| data.unseen(e)).count(), 2);
    assert_eq!(data.selected().count(), 8);
    data.offset = 2;
    assert!(data.seen_page());
    assert!(data.entries.iter().all(|e| !e.done && !data.unseen(e)));
    data.entries.clear();
    data.recalc();
    assert!(data.seen.is_empty());
}
