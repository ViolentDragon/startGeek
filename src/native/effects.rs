//! Redraw only surfaces with a new unread indicator. A short cue settles
//! back to the static dot even if the message stays unread all day.
use super::*;
use std::collections::HashMap;

#[derive(Default)]
struct Cue {
    previous: u128,
    started: Option<Instant>,
    frame: u32,
}
impl Cue {
    fn watch(&mut self, mask: u128, reduced: bool, now: Instant) -> bool {
        let new = mask & !self.previous != 0;
        self.previous = mask;
        if mask == 0 || reduced {
            self.started = None;
        } else if new {
            self.started = Some(now);
            self.frame = 0;
            return true;
        }
        false
    }
    fn advance(&mut self, now: Instant) -> bool {
        let Some(start) = self.started else {
            return false;
        };
        let frame = (now.saturating_duration_since(start).as_millis() / 32).min(45) as u32;
        if frame >= 45 {
            self.started = None;
        }
        if self.frame == frame {
            return false;
        }
        self.frame = frame;
        true
    }
    fn amplitude(&self) -> f32 {
        if self.started.is_none() {
            return 0.;
        }
        let f = self.frame as f32 / 45.;
        (f * std::f32::consts::TAU).sin().powi(2) * (1. - f * 0.45)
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
    pub(super) fn lift(&self) -> i32 {
        scale(8, self.dock.amplitude())
    }
    pub(super) fn dim(&self) -> u32 {
        (115. * self.bar.amplitude()) as u32
    }
}
impl App {
    pub(super) fn mark_cues(&mut self, window: usize, unread: u128) {
        let cue = if window == BAR { &mut self.effects.bar } else { &mut self.effects.dock };
        if cue.watch(unread, self.animation.reduced, Instant::now()) {
            self.update_frame_timer();
        }
    }
    pub(super) fn effect_animating(&self) -> bool {
        self.effects.bar.started.is_some() || self.effects.dock.started.is_some()
    }
    pub(super) fn effect_frame(&mut self) {
        if !self.effect_animating() {
            return;
        }
        let now = Instant::now();
        for (i, cue) in [(BAR, &mut self.effects.bar), (DOCK, &mut self.effects.dock)] {
            if self.animation.reduced || !visible(self.windows[i]) {
                *cue = Cue::default();
            } else if cue.advance(now) {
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
    assert!(cue.advance(now + std::time::Duration::from_millis(350)));
    assert!(cue.amplitude() > 0.7);
    assert!(cue.advance(now + std::time::Duration::from_secs(2)));
    assert_eq!(cue.amplitude(), 0.);
    assert!(!cue.watch(4, false, now));
    assert!(!cue.watch(1, true, now));
    let mut e = Effects::default();
    let mut apps = vec![Value::app("test", "a", "")];
    assert!(e.icon(&apps, "b").is_none());
    apps.push(Value::app("new", "b", ""));
    e.reset_icons();
    assert_eq!(e.icon(&apps, "b").unwrap().text("Name"), "new");
}
