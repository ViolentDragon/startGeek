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
        if kind == CLEAR_ALL {
            self.inbox.read(self.store.directory(), |_| true);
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
    pub(crate) fn island_inbox_scroll(&mut self, step: i32) {
        let count = self.inbox.entries.iter().filter(|v| !v.done).count();
        self.inbox.inline_offset =
            self.inbox.inline_offset.saturating_add_signed(step as isize).min(count.saturating_sub(3));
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
        self.paint(ISLAND);
        let generation = self.inbox.generation;
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Inbox(generation + INLINE)));
        assert_eq!(self.inbox.seen.len(), 3);
        assert_eq!(self.inbox.selected().count(), 8);
        self.island_scroll(99);
        self.paint(ISLAND);
        assert_eq!(self.inbox.inline_offset, 5);
        assert_eq!(self.inbox.seen.len(), 6);
        assert_eq!(self.inbox.selected().count(), 8);
        assert!(self.hits[ISLAND].iter().any(|(_, a)| *a == A::Inbox(generation + INLINE + 7)));
        super::super::check::capture(self, base, ISLAND, "island-inbox");
        self.island_scroll(-99);
        self.paint(ISLAND);
        assert_eq!(self.inbox.inline_offset, 0);
        self.inbox_action(generation + ROW + 1);
        self.inbox_action(generation + CLEAR_ALL);
        assert_eq!(self.inbox.selected().count(), 7, "stale clear must be ignored");
        self.inbox_action(self.inbox.generation + CLEAR_ALL);
        assert_eq!(self.inbox.selected().count(), 0);
        assert!(self.inbox.seen.is_empty());
        self.inbox = previous;
    }
    pub(crate) fn island_inbox(&mut self, c: &Canvas, hits: &mut Hits, slot: Rect) {
        let state = &mut self.inbox;
        let hot = self.hover[ISLAND];
        let count = state.entries.iter().filter(|e| !e.done).count();
        state.inline_offset = state.inline_offset.min(count.saturating_sub(3));
        let label = if count > 99 { "99+".to_owned() } else { count.to_string() };
        c.bold(rect(slot.x + 3, slot.y, slot.w() - 204, 32), &format!("今日通知  ·  {label}"), 15, 0xf9fafc);
        let button = |hits: &mut Hits, b: Rect, id: usize, s: &str| {
            let a = A::Inbox(id);
            c.fill(b, 10, if hot == a { 0x30465d } else { 0x1b2a3b });
            c.center(b, s, 12, 0x84e9c2);
            hits.push((b, a));
        };
        if count > 0 {
            button(
                hits,
                rect(slot.right - 175, slot.y + 2, 80, 28),
                state.generation + CLEAR_ALL,
                "一键清除",
            );
        }
        button(hits, rect(slot.right - 89, slot.y + 2, 88, 28), 0, "消息中心  ›");
        let rows = rect(slot.x, slot.y + 37, slot.w(), slot.h() - 38);
        c.fill(rows, 14, 0x162132);
        if count == 0 {
            c.center(rows, "暂无未读通知", 14, 0xbecadc);
            return;
        }
        let h = (rows.h() / 3).max(1);
        let previous = state.seen.len();
        for (j, (i, entry)) in state
            .entries
            .iter()
            .enumerate()
            .filter(|(_, e)| !e.done)
            .skip(state.inline_offset)
            .take(3)
            .enumerate()
        {
            let top = rows.y + j as i32 * h;
            let body = rect(rows.x + 3, top + 2, rows.w() - 43, h - 4);
            let check = rect(body.right + 2, top + (h - 30) / 2, 31, 30);
            let open = A::Inbox(state.generation + INLINE + i);
            let read = A::Inbox(state.generation + ROW + 2 * i + 1);
            if hot == open {
                c.fill(body, 10, 0x263a52);
            }
            if hot == read {
                c.fill(check, 10, 0x263a52);
            }
            let stamp = entry.stamp.minute;
            c.text(rect(body.x + 9, top, 86, h), &entry.source, 13, 0x84e9c2);
            let (title, bodytext) = entry.summary();
            let text = if title != entry.source {
                title
            } else if bodytext.is_empty() {
                "有新消息，点击查看"
            } else {
                &bodytext
            };
            c.text(rect(body.x + 97, top, body.w() - 152, h), text, 13, 0xedf2fc);
            c.center(
                rect(body.right - 52, top, 50, h),
                &format!("{:02}:{:02}", stamp / 60, stamp % 60),
                12,
                0xbecadc,
            );
            c.glyph(check, 0xe73e, 13, 0x84e9c2);
            if j > 0 {
                c.fill(rect(rows.x + 13, top, rows.w() - 26, 1), 0, 0x2c3c52);
            }
            hits.push((body, open));
            hits.push((check, read));
            state.seen.insert(Mark::of(entry));
        }
        if count > 3 {
            let height = (rows.h() - 16).max(12);
            let thumb = (height * 3 / count as i32).max(12);
            let top = rows.y + 8 + (height - thumb) * state.inline_offset as i32 / (count as i32 - 3);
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
