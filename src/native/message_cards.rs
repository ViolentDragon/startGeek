//! MessageReminders.ShowEdge and MessageHint.CreateCard. Only the compact
//! app label leaves the inbox. Never render private chat text on the desktop.
use super::*;
const SLIDE: Duration = Duration::from_millis(240);
const FOLD: Duration = Duration::from_secs(4);
const STEP: i32 = 64;
const WIDTH: i32 = 246;
fn slide(elapsed: Duration) -> i32 {
    scale(60, (1. - (elapsed.as_secs_f32() / SLIDE.as_secs_f32()).min(1.)).powi(3))
}
struct Card {
    source: String,
    action: usize,
    utc: i64,
    first: Instant,
    slide: Option<Instant>,
    folded: bool,
    closed: bool,
    failed: bool,
    shown: bool,
}
pub(super) struct Cards {
    active: Vec<Card>,
    moving: bool,
    since: i64,
}
impl Default for Cards {
    fn default() -> Self {
        Self { active: Vec::new(), moving: false, since: Stamp::utc_now() }
    }
}
impl App {
    fn dock_visible_for(&self, e: &Entry) -> bool {
        if e.schedule.is_some() || !visible(self.windows[DOCK]) {
            return false;
        }
        let dock = bounds(self.windows[DOCK]);
        self.hits[DOCK].iter().any(|&(r, a)| {
            let path = match a {
                A::Pin(id) => self.root.pins().get(id).map(|v| self.worker.target(v.string())),
                A::Task(id) => self.tasks.get(id).map(|t| t.path.as_str()),
                _ => None,
            };
            if !path.is_some_and(|path| e.matches(path)) {
                return false;
            }
            if self.testing {
                return true;
            }
            extern "system" {
                fn WindowFromPoint(p: Point) -> H;
            }
            let center = Point {
                x: dock.x + scale(r.x + r.w() / 2, self.dpi),
                y: dock.y + scale(r.y + r.h() / 2, self.dpi),
            };
            unsafe { WindowFromPoint(center) == self.windows[DOCK] }
        })
    }
    pub(crate) fn cards_tick(&mut self, now: Instant) {
        let enabled = !self.root.cfg().flag("DisableMessageReminders");
        let since = self.inbox.cards.since;
        let window = self.windows[CARDS];
        if !enabled {
            self.inbox.cards.since = i64::MAX;
        } else if since == i64::MAX {
            self.inbox.cards.since = Stamp::utc_now();
        }
        let mut previous = std::mem::take(&mut self.inbox.cards.active);
        if previous.is_empty()
            && (!enabled
                || self.muted()
                || (self.on_bar()
                    && !self
                        .inbox
                        .entries
                        .iter()
                        .any(|e| e.schedule.is_some() && !e.done && e.stamp.utc >= since))
                || self.inbox.entries.first().is_none_or(|e| e.stamp.utc < since))
        {
            return;
        }
        let mut next: Vec<Card> = Vec::new();
        let mut dirty = false;
        if window != 0 && self.hover[CARDS] != A::None && !self.testing && !bounds(window).inside(cursor()) {
            self.hover[CARDS] = A::None;
            previous.iter_mut().for_each(|v| v.closed = false);
            dirty = true;
        }
        let mut shown = 0;
        let bar = self.root.cfg().flag("ShowTopBar");
        let merged = self.on_bar();
        if enabled {
            for (idx, e) in self.inbox.entries.iter().enumerate() {
                if e.stamp.utc < since {
                    break;
                }
                if e.done
                    || (e.schedule.is_none() && (merged || known(&e.source).is_none()))
                    || next.iter().any(|v| v.source == e.source)
                {
                    continue;
                }
                let id = self.inbox.generation + ROW + 2 * idx;
                let mut card = if let Some(i) = previous.iter().position(|v| v.source == e.source) {
                    previous.remove(i)
                } else {
                    if self.inbox.quiet {
                        continue;
                    }
                    Card {
                        source: e.source.clone(),
                        action: id,
                        utc: e.stamp.utc,
                        first: now,
                        slide: None,
                        folded: false,
                        closed: false,
                        failed: false,
                        shown: false,
                    }
                };
                let folded = now.saturating_duration_since(card.first) >= FOLD;
                let flags = u32::from(bar)
                    | 2 * u32::from(merged)
                    | 4 * u32::from(e.schedule.is_some())
                    | 8 * u32::from(self.dock_visible_for(e))
                    | 16 * u32::from(folded);
                let current = !self.inbox.quiet && notice::qige_route_hint(flags) & 8 != 0;
                dirty |= card.action != id
                    || card.folded != folded
                    || current != card.shown
                    || card.utc != e.stamp.utc;
                if card.utc != e.stamp.utc {
                    card.failed = false;
                    card.utc = e.stamp.utc;
                }
                if !current {
                    card.slide = None;
                    card.closed = false;
                } else if !card.shown && !folded && !self.animation.reduced {
                    card.slide = Some(now);
                }
                card.action = id;
                card.folded = folded;
                card.shown = current;
                shown += i32::from(current);
                next.push(card);
            }
        }
        dirty |= !previous.is_empty();
        self.inbox.cards.active = next;
        self.inbox.cards.moving = self.inbox.cards.active.iter().any(|v| v.slide.is_some());
        if shown == 0 {
            if window != 0 {
                self.hover[CARDS] = A::None;
                self.hits[CARDS].clear();
                self.windows[CARDS] = 0;
                unsafe {
                    DestroyWindow(window);
                }
            }
            return;
        }
        if !self.ensure_window(CARDS) {
            self.inbox.cards.moving = false;
            return;
        }
        let h = self.windows[CARDS];
        let area = self.screen;
        let w = scale(WIDTH, self.dpi);
        let height = scale(shown * STEP, self.dpi).min(area.h());
        let y = (area.bottom - scale(area.h(), 0.16) - height).max(area.y);
        if bounds(h) != rect(area.right - w, y, w, height) {
            unsafe {
                SetWindowPos(h, -1, area.right - w, y, w, height, 0x10);
            }
            dirty = true;
        }
        if !visible(h) {
            show(h, false);
            dirty = true;
        }
        if dirty {
            redraw(h);
        }
        if self.inbox.cards.moving {
            self.update_frame_timer();
        }
    }
    pub(crate) fn cards_moving(&self) -> bool {
        self.inbox.cards.moving
    }
    pub(crate) fn cards_frame(&mut self, now: Instant) {
        if !self.cards_moving() {
            return;
        }
        let state = &mut self.inbox.cards;
        state.moving = false;
        for card in &mut state.active {
            if card.slide.is_some_and(|t| self.animation.reduced || now.saturating_duration_since(t) >= SLIDE)
            {
                card.slide = None;
            }
            state.moving |= card.slide.is_some();
        }
        redraw(self.windows[CARDS]);
    }
    pub(crate) fn cards_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let now = Instant::now();
        for (row, card) in self.inbox.cards.active.iter().filter(|v| v.shown).enumerate() {
            if card.action & !ACTION_MASK != self.inbox.generation {
                continue;
            }
            let index = ((card.action & ACTION_MASK) - ROW) / 2;
            let Some(e) = self.inbox.entries.get(index) else { continue };
            let hover = matches!(self.hover[CARDS],A::Inbox(id)|A::FoldNotice(id) if id==card.action);
            let compact = card.closed || (card.folded && !hover);
            let w = if compact { 51 } else { WIDTH };
            let x = WIDTH - w + card.slide.map_or(0, |t| slide(now.saturating_duration_since(t)));
            let y = row as i32 * STEP + 4;
            if y >= c.h {
                break;
            }
            let face = rect(x, y, w + 16, 56);
            c.tint(face, 14, 0x15253d, 242);
            c.outline(face.inset(1), 14, 1, 0xffffff, 65);
            let tile = rect(x + 11, y + 13, 30, 30);
            if e.schedule.is_some() {
                c.glyph(tile, 0xe787, 24, 0xffffff);
            } else {
                let path = e
                    .window
                    .as_ref()
                    .map(|w| w.path.as_str())
                    .or_else(|| self.tasks.iter().find(|t| e.matches(&t.path)).map(|t| t.path.as_str()));
                if let Some(path) = path {
                    surfaces::icon(c, &mut self.worker, tile, path, None);
                } else if let Some(ch) = e.source.chars().next() {
                    c.center(tile, ch.encode_utf8(&mut [0; 4]), 17, 0xffffff);
                }
            }
            let dot = rect(tile.right - 8, tile.y - 2, 10, 10);
            c.fill(dot, 5, 0xffffff);
            c.fill(dot.inset(1), 4, 0xff364f);
            hits.push((rect(x, y, w, 56), A::Inbox(card.action)));
            if !compact {
                c.semibold(rect(x + 53, y + 8, 155, 20), &card.source, 14, 0xffffff);
                let summary = if card.failed {
                    "未能打开，点击重试"
                } else if e.schedule.is_some() {
                    &e.title
                } else {
                    "有新消息，点击查看"
                };
                c.text(rect(x + 53, y + 30, 155, 18), summary, 12, 0xcadbf1);
                let fold = rect(x + 217, y, 29, 56);
                c.center(fold, "›", 20, 0xffffff);
                hits.push((fold, A::FoldNotice(card.action)));
            }
        }
    }
    pub(crate) fn card_action(&mut self, a: A) {
        match a {
            A::FoldNotice(id) => {
                if let Some(card) = self.inbox.cards.active.iter_mut().find(|v| v.action == id) {
                    card.closed = true;
                }
            }
            A::Inbox(id) => {
                self.inbox_action(id);
                if !self.inbox.status.is_empty() {
                    if let Some(card) = self.inbox.cards.active.iter_mut().find(|v| v.action == id) {
                        card.failed = true;
                    }
                }
                self.cards_tick(Instant::now());
            }
            _ => {}
        }
        redraw(self.windows[CARDS]);
    }
    pub(crate) fn card_leave(&mut self, action: A) {
        for c in &mut self.inbox.cards.active {
            if !matches!(action,A::Inbox(id)|A::FoldNotice(id) if id==c.action) {
                c.closed = false;
            }
        }
    }
}
#[cfg(native_test)]
impl App {
    pub(crate) fn cards_check(&mut self, base: &Path) {
        assert!(self.testing);
        assert_eq!([0, 120, 240, 360].map(|t| slide(Duration::from_millis(t))), [60, 8, 0, 0]);
        let now = Instant::now();
        let original = self.root.clone();
        let since = self.inbox.cards.since;
        self.inbox.cards.since = 0;
        self.cards_tick(now);
        assert_eq!(self.windows[CARDS], 0);
        self.root.options().set("ShowTopBar", false);
        self.cards_tick(now);
        assert!(visible(self.windows[CARDS]));
        check::capture(self, base, CARDS, "message-cards");
        let fold = self.hits[CARDS].iter().find(|(_, a)| matches!(a, A::FoldNotice(_))).unwrap().1;
        self.card_action(fold);
        self.paint(CARDS);
        assert!(!self.hits[CARDS].iter().any(|(_, a)| *a == fold));
        self.card_leave(A::None);
        self.cards_tick(now + FOLD);
        check::capture(self, base, CARDS, "message-compact");
        assert!(self.hits[CARDS].iter().all(|(b, _)| b.w() == 51));
        self.hover[CARDS] = self.hits[CARDS][0].1;
        self.paint(CARDS);
        assert!(self.hits[CARDS].iter().any(|(_, a)| matches!(a, A::FoldNotice(_))));
        self.inbox.quiet = true;
        self.cards_tick(now + FOLD);
        assert_eq!(self.windows[CARDS], 0);
        self.inbox.quiet = false;
        self.root = original;
        self.cards_tick(now + FOLD);
        self.inbox.cards.since = since;
        assert_eq!(self.windows[CARDS], 0);
    }
}
