//! Local product notes remain available offline. Only the expanded page
//! measures the text, using the same typeface and DPI as the rest of Settings.
use super::*;
include!("notes.rs");

const OPEN: usize = 0;
const BACK: usize = 1;
const NEWER: usize = 2;
const OLDER: usize = 3;
const WRAP: u32 = 0x10 | 0x800;
extern "system" {
    fn DrawTextW(dc: H, s: *const u16, n: i32, area: &mut Rect, flags: u32) -> i32;
    fn SaveDC(dc: H) -> i32;
    fn RestoreDC(dc: H, level: i32) -> i32;
    fn IntersectClipRect(dc: H, x: i32, y: i32, r: i32, b: i32) -> i32;
}
#[derive(Default)]
pub(crate) struct History {
    open: bool,
    offset: i32,
    limit: i32,
    dpi: f32,
    ends: Vec<i32>,
}
impl App {
    pub(crate) fn history_action(&mut self, id: usize) {
        if self.page != 6 || self.backup.is_none() {
            return;
        }
        match id {
            OPEN => self.history.open = true,
            BACK => self.history = History::default(),
            NEWER | OLDER if self.history.open => {
                self.history_scroll(if id == NEWER { -6 } else { 6 });
                return;
            }
            _ => return,
        }
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn history_scroll(&mut self, step: i32) -> bool {
        if self.page != 6 || !self.history.open {
            return false;
        }
        let state = &mut self.history;
        let shift = step.saturating_mul(scale(66, self.dpi));
        let next = state.offset.saturating_add(shift).clamp(0, state.limit);
        if next != state.offset {
            state.offset = next;
            redraw(self.windows[PREFS]);
        }
        true
    }
    pub(super) fn history_view(&mut self, f: &mut Form) -> bool {
        let state = &mut self.history;
        if !state.open {
            f.button(rect(225, 561, 260, 38), A::History(OPEN), "更新日志", false);
            return false;
        }
        let c = f.c;
        let px = |n| scale(n, c.dpi);
        c.bold(rect(219, 59, 206, 44), "更新日志", 17, f.s.text);
        c.text(rect(311, 59, 315, 44), &format!("共 {} 个版本", NOTES.len()), 13, f.s.muted);
        f.button(rect(838, 64, 114, 34), A::History(BACK), "返回关于", false);
        c.box_at(rect(217, 112, 735, 437), 14, f.s.card, f.s.stroke);
        let clip = rect(235, 120, 697, 420).scaled(c.dpi);
        let left = px(346);
        let saved = unsafe { SaveDC(c.dc) };
        if saved == 0 {
            return true;
        }
        unsafe {
            IntersectClipRect(c.dc, clip.x, clip.y, clip.right, clip.bottom);
            SelectObject(c.dc, self.fonts.get(px(14), 400));
        }
        if state.dpi != c.dpi || state.ends.len() != NOTES.len() {
            let mut y = 0;
            state.ends.clear();
            for &(_, body) in NOTES {
                let mut size = rect(left, 0, clip.right - left, 0);
                let s = wide(body);
                let height =
                    unsafe { DrawTextW(c.dc, s.as_ptr(), (s.len() - 1) as i32, &mut size, WRAP | 0x400) };
                y += height.max(px(20)) + px(32);
                state.ends.push(y);
            }
            state.limit = (y - clip.h()).max(0);
            state.offset = 0;
            state.dpi = c.dpi;
        }
        let start = state.ends.partition_point(|&y| y <= state.offset);
        let mut y = clip.y - state.offset + if start == 0 { 0 } else { state.ends[start - 1] };
        let mut last = start;
        for (i, &(version, note)) in NOTES.iter().enumerate().skip(start) {
            if y >= clip.bottom {
                break;
            }
            last = i + 1;
            let bottom = clip.y - state.offset + state.ends[i];
            let mut tag = rect(clip.x, y + px(14), left - clip.x - px(4), px(30));
            let mut area = rect(left, y + px(14), clip.right - left, bottom - y - px(20));
            let label = wide(version);
            let body = wide(note);
            unsafe {
                SelectObject(c.dc, self.fonts.get(px(14), 700));
                SetTextColor(c.dc, bgr(f.s.highlight));
                DrawTextW(c.dc, label.as_ptr(), (label.len() - 1) as i32, &mut tag, 0x800 | 0x20);
                SelectObject(c.dc, self.fonts.get(px(14), 400));
                SetTextColor(c.dc, bgr(f.s.text));
                DrawTextW(c.dc, body.as_ptr(), (body.len() - 1) as i32, &mut area, WRAP);
            }
            if bottom > clip.y + 1 && bottom < clip.bottom && last < NOTES.len() {
                c.fill(rect(237, scale(bottom, 1. / c.dpi), 690, 1), 0, f.s.stroke);
            }
            y = bottom;
        }
        unsafe {
            RestoreDC(c.dc, saved);
        }
        if state.limit > 0 {
            let length = (410 * clip.h() / (state.limit + clip.h())).max(22);
            c.fill(rect(941, 125 + state.offset * (410 - length) / state.limit, 4, length), 2, f.s.stroke);
        }
        c.text(rect(220, 561, 400, 38), &format!("第 {} – {} 条", start + 1, last), 13, f.s.muted);
        if state.offset > 0 {
            f.button(rect(724, 561, 110, 38), A::History(NEWER), "较新版本", false);
        }
        if state.offset < state.limit {
            f.button(rect(842, 561, 110, 38), A::History(OLDER), "较早版本", false);
        }
        true
    }
    #[cfg(native_test)]
    pub(crate) fn history_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        assert!(NOTES.len() >= 22);
        assert_eq!(NOTES.last().unwrap().0, "v3.2.178");
        let version = |s: &str| {
            s.trim_start_matches('v').split('.').map(|v| v.parse::<u32>().unwrap()).collect::<Vec<_>>()
        };
        assert!(NOTES.windows(2).all(|r| version(r[0].0) > version(r[1].0)));
        assert!(NOTES.iter().all(|(_, s)| !s.trim().is_empty()));
        let page = self.page;
        self.settings(6);
        self.paint(PREFS);
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::History(OPEN)));
        self.history_action(OPEN);
        crate::app::check::capture(self, base, PREFS, "history");
        assert!(self.history.limit > 0);
        self.history_action(OLDER);
        assert!(self.history.offset > 0);
        self.history_scroll(i32::MAX);
        assert_eq!(self.history.offset, self.history.limit);
        self.paint(PREFS);
        assert!(!self.hits[PREFS].iter().any(|(_, a)| *a == A::History(OLDER)));
        self.history_scroll(i32::MIN);
        assert_eq!(self.history.offset, 0);
        self.history_action(BACK);
        assert!(!self.history_scroll(1));
        self.settings(page);
    }
}
