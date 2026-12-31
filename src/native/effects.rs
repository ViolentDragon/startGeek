//! MessageHint.Bounce and Blink. Keep the 16 fps blink independent of
//! the short, frame-rate Dock jump and stop both when the surface hides.
use super::*;
use std::collections::HashMap;

fn jump(ms: u32) -> f32 {
    let phase = ms / 185;
    let t = (ms % 185) as f32 / 185.;
    let lift = if phase % 2 == 0 { 1. - (1. - t).powi(2) } else { 1. - t * t };
    match phase {
        0 | 1 => lift,
        2 | 3 => lift * 0.48,
        _ => 0.,
    }
}
fn blink(ms: u32) -> f32 {
    0.35 * (1. - (std::f32::consts::PI * (ms % 1300) as f32 / 650.).cos())
}
#[derive(Default)]
struct Cue {
    previous: u128,
    started: Option<Instant>,
    frame: u32,
    jumping: u128,
}
impl Cue {
    fn watch(&mut self, mask: u128, reduced: bool, now: Instant) -> bool {
        let added = mask & !self.previous;
        self.previous = mask;
        self.jumping &= mask;
        if mask == 0 || reduced {
            self.started = None;
            self.jumping = 0;
            self.frame = 0;
        } else if added != 0 {
            self.jumping = added;
            self.started = Some(now);
            self.frame = 0;
            return true;
        }
        false
    }
    fn advance(&mut self, now: Instant, bar: bool) -> bool {
        let Some(at) = self.started else { return false };
        let ms = now.saturating_duration_since(at).as_millis();
        if !bar && ms >= 740 {
            self.started = None;
            self.jumping = 0;
            self.frame = 0;
            return true;
        }
        let frame = if bar { ((ms * 16 / 1000) * 1000 / 16 % 1300) as u32 } else { ms as u32 };
        std::mem::replace(&mut self.frame, frame) != frame
    }
}
#[derive(Default)]
pub(super) struct Effects {
    icons: HashMap<String, Option<usize>>,
    bar: Cue,
    dock: Cue,
}
impl Effects {
    pub(super) fn reset_icons(&mut self) {
        self.icons.clear();
    }
    pub(super) fn icon<'a>(&mut self, apps: &'a [Value], target: &str) -> Option<&'a Value> {
        if let Some(index) = self.icons.get(target) {
            return index.and_then(|i| apps.get(i)).filter(|a| a.text("Target") == target);
        }
        let index = apps.iter().position(|a| a.text("Target") == target);
        if self.icons.len() >= 192 {
            self.icons.clear();
        }
        self.icons.insert(target.to_owned(), index);
        index.map(|i| &apps[i])
    }
    pub(super) fn lift(&self, index: usize, size: i32) -> i32 {
        if self.dock.jumping & (1u128 << index.min(127)) == 0 {
            return 0;
        }
        scale(if size < 32 { 7 } else { 12 }, jump(self.dock.frame))
    }
    pub(super) fn dim(&self) -> u32 {
        (255. * blink(self.bar.frame)).round() as u32
    }
}
impl App {
    pub(super) fn mark_cues(&mut self, window: usize, unread: u128) {
        let cue = if window == BAR { &mut self.effects.bar } else { &mut self.effects.dock };
        if cue.watch(unread, self.animation.reduced, Instant::now()) {
            self.update_frame_timer();
        }
    }
    pub(super) fn effect_interval(&self) -> Option<u32> {
        if self.effects.dock.started.is_some() {
            Some(16)
        } else if self.effects.bar.started.is_some() {
            Some(62)
        } else {
            None
        }
    }
    pub(super) fn effect_frame(&mut self) {
        if self.effect_interval().is_none() {
            return;
        }
        let now = Instant::now();
        for (i, cue) in [(BAR, &mut self.effects.bar), (DOCK, &mut self.effects.dock)] {
            if self.animation.reduced || !visible(self.windows[i]) {
                *cue = Cue::default();
            } else if cue.advance(now, i == BAR) {
                redraw(self.windows[i]);
            }
        }
    }
}
#[cfg(native_test)]
pub(super) fn check() {
    let mut cue = Cue::default();
    let now = Instant::now();
    assert!(cue.watch(4, false, now));
    assert!(!cue.watch(4, false, now));
    assert_eq!([0, 185, 370, 555, 740].map(jump), [0., 1., 0., 0.48, 0.]);
    assert!(cue.advance(now + std::time::Duration::from_millis(185), false));
    assert_eq!(jump(cue.frame), 1.);
    assert!(cue.advance(now + std::time::Duration::from_millis(740), false));
    assert!(cue.started.is_none());
    assert!(!cue.watch(4, false, now));
    assert!(!cue.watch(1, true, now));
    assert!(cue.watch(2, false, now));
    assert_eq!([0, 650, 1300].map(blink), [0., 0.7, 0.]);
    assert!(cue.advance(now + std::time::Duration::from_secs(6), true));
    assert!(cue.started.is_some());
    assert!(!cue.watch(0, false, now));
    assert!(cue.started.is_none());
    let mut e = Effects::default();
    let mut apps = vec![Value::app("test", "a", "")];
    assert!(e.icon(&apps, "b").is_none());
    apps.push(Value::app("new", "b", ""));
    e.reset_icons();
    assert_eq!(e.icon(&apps, "b").unwrap().text("Name"), "new");
}
