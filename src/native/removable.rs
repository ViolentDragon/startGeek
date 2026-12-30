//! Removable storage in the island. Detect off the UI thread, always recheck
//! the volume identity before acting, and never serialize dropped paths.
use super::*;
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc,
    },
    thread,
    time::Duration,
};
#[path = "removable_io.rs"]
mod disk;

const PAGE: usize = 3;
const CANCEL: usize = 0;
const BACK: usize = 1;
const FORWARD: usize = 2;

#[derive(Clone, PartialEq)]
struct Volume {
    id: String,
    letter: char,
    label: String,
}
impl Volume {
    fn display(&self) -> String {
        format!("{} ({}:)", self.label, self.letter)
    }
}
enum Event {
    Progress(usize, u8, Arc<str>),
    Done(String),
}
struct Transfer {
    cancel: Arc<AtomicBool>,
    rx: mpsc::Receiver<Event>,
    title: String,
    file: Option<Arc<str>>,
    total: usize,
    index: usize,
    percent: u8,
}
impl Drop for Transfer {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
    }
}
impl Transfer {
    fn start(volume: Volume, files: Vec<String>) -> Self {
        let cancel = Arc::new(AtomicBool::new(false));
        let token = cancel.clone();
        let (tx, rx) = mpsc::sync_channel(2);
        let title = volume.display();
        let total = files.len();
        thread::spawn(move || disk::transfer(volume, files, token, tx));
        Self { cancel, rx, title, file: None, total, index: 0, percent: 0 }
    }
}
#[derive(Default)]
enum Activity {
    #[default]
    Idle,
    Opening(String),
    // The optional id is the sole volume present immediately before drop.
    Resolving(Option<String>, Vec<String>),
    Choosing(Vec<String>),
    Confirming(String, Vec<String>),
    Copying(Transfer),
}
#[derive(Default)]
pub(super) struct Drives {
    list: Vec<Volume>,
    page: usize,
    revision: usize,
    scan: Option<mpsc::Receiver<Vec<Volume>>>,
    due: Option<Instant>,
    stale: bool,
    activity: Activity,
    feedback: Option<(String, Instant)>,
}

enum Verified {
    Open(char),
    Copy(Volume, Vec<String>),
}
impl Drives {
    fn id(&self, i: usize) -> usize {
        (self.revision << 8) | (i + 16)
    }
    fn pending(&self) -> bool {
        !matches!(self.activity, Activity::Idle | Activity::Opening(_))
    }
    fn height(&self) -> i32 {
        if self.list.is_empty() && self.feedback.is_none() && matches!(self.activity, Activity::Idle) {
            0
        } else {
            68
        }
    }
    fn finish(&mut self, text: impl Into<String>) {
        self.feedback = Some((text.into(), Instant::now() + Duration::from_secs(15)));
        self.activity = Activity::Idle;
    }
    fn request(&mut self, delay: u64) {
        self.due = Some(Instant::now() + Duration::from_millis(delay));
        self.stale = self.scan.is_some();
    }
    fn cancel(&mut self) {
        if let Activity::Copying(transfer) = &self.activity {
            transfer.cancel.store(true, Ordering::Release);
        } else {
            self.activity = Activity::Idle;
        }
    }
    fn resolve(&mut self, mut files: Vec<String>) {
        if self.pending() {
            return;
        }
        self.feedback = None;
        if files.is_empty() {
            return;
        }
        let mut unique = HashSet::new();
        files.retain(|name| unique.insert(name.to_lowercase()));
        let original = (self.list.len() == 1).then(|| self.list[0].id.clone());
        self.activity = Activity::Resolving(original, files);
        self.request(0);
    }
    fn choose(&mut self, id: usize) {
        let Some(i) = (id & 255).checked_sub(16) else { return };
        if self.id(i) != id || i >= self.list.len() {
            return;
        }
        let key = self.list[i].id.clone();
        self.activity = match std::mem::take(&mut self.activity) {
            Activity::Idle => Activity::Opening(key),
            Activity::Choosing(files) => Activity::Confirming(key, files),
            other => other,
        };
        self.feedback = None;
        self.request(0);
    }

    // A letter may have been reused while the drop or click was in flight.
    // Only a single, unchanged device can receive a drop without another click.
    fn verified(&mut self) -> Option<Verified> {
        let lookup = |id: &str| self.list.iter().find(|v| v.id.eq_ignore_ascii_case(id));
        match std::mem::take(&mut self.activity) {
            Activity::Opening(id) => {
                if let Some(d) = lookup(&id) {
                    return Some(Verified::Open(d.letter));
                }
                self.finish("U 盘已拔出");
            }
            Activity::Resolving(old, files) => {
                if self.list.is_empty() {
                    self.finish(if old.is_some() {
                        "U 盘已拔出，文件未复制"
                    } else {
                        "请先插入 U 盘"
                    });
                } else if self.list.len() == 1 && old.as_deref().is_some_and(|id| lookup(id).is_some()) {
                    return Some(Verified::Copy(self.list[0].clone(), files));
                } else {
                    self.page = 0;
                    self.activity = Activity::Choosing(files);
                }
            }
            Activity::Confirming(id, files) => {
                if let Some(d) = lookup(&id) {
                    return Some(Verified::Copy(d.clone(), files));
                }
                self.finish("所选 U 盘已拔出，文件未复制");
            }
            Activity::Choosing(_) if self.list.is_empty() => self.finish("U 盘已拔出，文件未复制"),
            other => self.activity = other,
        }
        None
    }
    fn replace(&mut self, next: Vec<Volume>) -> bool {
        if next == self.list {
            return false;
        }
        self.list = next;
        self.revision = self.revision.wrapping_add(1);
        self.page = self.page.min(self.list.len().saturating_sub(1) / PAGE);
        true
    }
    fn progress(&mut self) -> bool {
        let Activity::Copying(t) = &mut self.activity else { return false };
        let mut changed = false;
        loop {
            match t.rx.try_recv() {
                Ok(Event::Progress(index, percent, file)) => {
                    t.file = Some(file);
                    t.index = index;
                    t.percent = percent;
                    changed = true;
                }
                Ok(Event::Done(text)) => {
                    self.finish(text);
                    return true;
                }
                Err(mpsc::TryRecvError::Empty) => return changed,
                Err(mpsc::TryRecvError::Disconnected) => {
                    self.finish("复制已中断，请检查 U 盘");
                    return true;
                }
            }
        }
    }
    fn poll(&mut self, visible: bool) -> (bool, Option<char>) {
        let mut dirty = self.progress();
        let mut launch = None;
        if self.feedback.as_ref().is_some_and(|(_, end)| Instant::now() >= *end) {
            self.feedback = None;
            dirty = true;
        }
        if !visible {
            if !matches!(self.activity, Activity::Copying(_)) {
                self.activity = Activity::Idle;
            }
            self.due = None;
            self.stale = self.scan.is_some();
        }
        if let Some(rx) = &self.scan {
            let list = match rx.try_recv() {
                Ok(d) => Some(d),
                Err(mpsc::TryRecvError::Empty) => None,
                Err(mpsc::TryRecvError::Disconnected) => Some(Vec::new()),
            };
            if let Some(next) = list {
                self.scan = None;
                if !self.stale && visible {
                    dirty |= self.replace(next);
                    dirty |= !matches!(self.activity, Activity::Idle | Activity::Copying(_));
                    match self.verified() {
                        Some(Verified::Open(letter)) => launch = Some(letter),
                        Some(Verified::Copy(device, files)) => {
                            self.activity = Activity::Copying(Transfer::start(device, files));
                        }
                        None => {}
                    }
                    self.due = Some(Instant::now() + Duration::from_secs(10));
                }
            }
        }
        if visible && self.scan.is_none() && self.due.is_none_or(|t| Instant::now() >= t) {
            let (tx, rx) = mpsc::channel();
            self.scan = Some(rx);
            self.stale = false;
            thread::spawn(move || {
                let _ = tx.send(disk::discover());
            });
        }
        (dirty, launch)
    }
}

impl App {
    pub(super) fn drive_count(&self) -> usize {
        self.removable.list.len()
    }
    pub(super) fn drive_height(&self) -> i32 {
        self.removable.height()
    }
    pub(super) fn drive_pending(&self) -> bool {
        self.removable.pending()
    }
    pub(super) fn drive_changed(&mut self) {
        if !self.testing {
            self.removable.request(350);
        }
    }
    fn drive_repaint(&mut self, before: i32) {
        if self.drive_height() != before {
            self.arrange_island();
        }
        redraw(self.windows[ISLAND]);
    }
    pub(super) fn drive_tick(&mut self) {
        if self.testing {
            return;
        }
        let before = self.drive_height();
        let (changed, open) =
            self.removable.poll(visible(self.windows[ISLAND]) && !self.root.cfg().flag("HideIsland"));
        if let Some(c) = open.filter(|c| c.is_ascii_uppercase()) {
            self.worker.launch(format!("{c}:\\"));
        }
        if changed || before != self.drive_height() {
            self.drive_repaint(before);
        }
    }
    pub(super) fn drive_drop(&mut self, files: Vec<String>) {
        if self.testing
            || self.drive_pending()
            || files.is_empty()
            || self.root.cfg().flag("HideIsland")
            || !visible(self.windows[ISLAND])
        {
            return;
        }
        let before = self.drive_height();
        self.removable.resolve(files);
        self.expand(true);
        self.drive_repaint(before);
        self.drive_tick();
    }
    pub(super) fn drive_action(&mut self, id: usize) {
        let before = self.drive_height();
        let d = &mut self.removable;
        match id {
            CANCEL if d.pending() => d.cancel(),
            BACK => d.page = d.page.saturating_sub(1),
            FORWARD if (d.page + 1) * PAGE < d.list.len() => d.page += 1,
            _ if matches!(d.activity, Activity::Idle | Activity::Choosing(_)) => d.choose(id),
            _ => return,
        }
        self.drive_repaint(before);
        self.drive_tick();
    }
    pub(super) fn drive_card(&mut self, c: &Canvas, hits: &mut Hits, slot: Rect) {
        if self.drive_height() == 0 || slot.w() < 300 {
            return;
        }
        const MINT: u32 = 0x84e9c2;
        const LIGHT: u32 = 0xf3f7ff;
        const MUTED: u32 = 0xbccbe6;
        let d = &self.removable;
        let count = d.list.len();
        let r = rect(slot.x + 12, slot.y + 2, slot.w() - 24, slot.h() - 6);
        let hovered = self.hover[ISLAND];
        let single = count == 1 && matches!(d.activity, Activity::Idle);
        let choices =
            matches!(d.activity, Activity::Choosing(_)) || count > 1 && matches!(d.activity, Activity::Idle);
        let busy = d.pending();
        let hot = single && hovered == A::Drive(d.id(0));
        c.fill(r, 16, if hot { 0x203345 } else { 0x141d2b });
        let mut button = |b: Rect, id: usize, text: &str, glyph: u32| {
            let action = A::Drive(id);
            c.fill(b, 9, if hovered == action { 0x315267 } else { 0x24364b });
            if glyph != 0 {
                c.glyph(b, glyph, 12, MINT)
            } else {
                c.center(b, text, 12, LIGHT)
            }
            hits.push((b, action));
        };
        if busy {
            button(rect(r.right - 62, r.y + 6, 51, 24), CANCEL, "取消", 0);
        }
        if choices {
            let status = if let Activity::Choosing(files) = &d.activity {
                format!("选择目标 U 盘 · {} 个文件将复制到根目录", files.len())
            } else if let Some((text, _)) = &d.feedback {
                text.clone()
            } else {
                format!("{count} 个 U 盘已连接 · 点击打开，拖入文件后选择目标盘")
            };
            c.glyph(rect(r.x + 9, r.y + 4, 23, 26), 0xe88e, 16, MINT);
            c.text(rect(r.x + 37, r.y + 4, r.w() - if busy { 103 } else { 47 }, 26), &status, 12, MUTED);
            let page = d.page;
            let paged = count > PAGE;
            let mut x = r.x + 10;
            let y = r.y + 31;
            if paged {
                if page > 0 {
                    button(rect(x, y, 25, 25), BACK, "", 0xe76b)
                }
                if (page + 1) * PAGE < count {
                    button(rect(r.right - 35, y, 25, 25), FORWARD, "", 0xe76c)
                }
                x += 30;
            }
            let limit = count.min(PAGE);
            let width = (r.w() - 15 - if paged { 60 } else { 0 }) / limit.max(1) as i32;
            for (idx, vol) in d.list.iter().enumerate().skip(page * PAGE).take(PAGE) {
                button(rect(x, y, width - 5, 25), d.id(idx), &format!("{}:  {}", vol.letter, vol.label), 0);
                x += width;
            }
            return;
        }
        let (title, detail) = match &d.activity {
            Activity::Opening(_) => ("U 盘".into(), "正在确认盘符…".to_string()),
            Activity::Resolving(_, files) | Activity::Confirming(_, files) => {
                (format!("准备复制 {} 个文件", files.len()), "正在确认目标 U 盘…".into())
            }
            Activity::Copying(t) => {
                let action = if t.cancel.load(Ordering::Acquire) { "正在取消" } else { "正在复制" };
                let width = r.w() - 32;
                let bar = rect(r.x + 16, r.bottom - 5, width, 2);
                c.fill(bar, 1, 0x334357);
                let progress = (t.index * 100 + t.percent as usize) * width as usize / (100 * t.total.max(1));
                if progress > 0 {
                    c.fill(rect(bar.x, bar.y, progress as i32, 2), 1, MINT);
                }
                let title = t.file.as_deref().unwrap_or(&t.title).to_owned();
                let target = if t.file.is_some() { format!("  ·  {}", t.title) } else { String::new() };
                (title, format!("{action}  {}/{}  ·  {}%{target}", t.index + 1, t.total, t.percent))
            }
            _ => {
                let name = d.list.first().map(Volume::display).unwrap_or_else(|| "U 盘".into());
                let detail = d
                    .feedback
                    .as_ref()
                    .map(|(s, _)| s.as_str())
                    .unwrap_or("点击打开根目录，拖入文件即可复制");
                (name, detail.into())
            }
        };
        c.fill(rect(r.x + 12, r.y + 13, 36, 36), 12, 0x214243);
        c.glyph(rect(r.x + 12, r.y + 13, 36, 36), 0xe88e, 20, MINT);
        c.bold(rect(r.x + 59, r.y + 7, r.w() - if busy { 127 } else { 96 }, 23), &title, 14, LIGHT);
        c.text(rect(r.x + 59, r.y + 31, r.w() - if single { 94 } else { 70 }, 23), &detail, 12, MUTED);
        if single {
            c.glyph(rect(r.right - 37, r.y, 29, r.h()), 0xe76c, 13, if hot { MINT } else { MUTED });
            hits.push((r, A::Drive(d.id(0))));
        }
    }
    #[cfg(native_test)]
    pub(super) fn drive_check(&mut self, base: &Path) {
        assert!(self.testing);
        check(base);
        let was = self.expanded;
        let old = std::mem::take(&mut self.removable);
        self.drive_drop(vec![r"D:\test.txt".into()]);
        self.drive_changed();
        self.drive_tick();
        assert!(self.removable.scan.is_none() && !self.drive_pending() && self.drive_height() == 0);
        self.expanded = true;
        self.removable.replace(volumes());
        self.removable.activity = Activity::Choosing(vec!["demo.txt".into()]);
        self.arrange_island();
        assert_eq!(self.drive_height(), 68);
        self.paint(ISLAND);
        let has = |app: &App, id| app.hits[ISLAND].iter().any(|(_, a)| *a == A::Drive(id));
        assert!(has(self, CANCEL) && has(self, self.removable.id(1)));
        self.drive_action(CANCEL);
        assert!(!self.drive_pending());
        self.expanded = was;
        self.removable = old;
        self.arrange_island();
    }
}

#[cfg(native_test)]
fn volumes() -> Vec<Volume> {
    vec![
        Volume { id: "one".into(), letter: 'E', label: "工作资料".into() },
        Volume { id: "two".into(), letter: 'F', label: "备份".into() },
    ]
}

#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    disk::check(base);
    let mut d = Drives::default();
    let mut one = volumes();
    one.pop();
    d.replace(one);
    d.resolve(vec!["a".into(), "A".into()]);
    assert!(matches!(d.verified(),Some(Verified::Copy(v,files)) if v.id=="one"&&files.len()==1));
    let stale = d.id(0);
    d.resolve(vec!["b".into()]);
    let mut other = volumes().pop().unwrap();
    other.letter = 'E';
    d.replace(vec![other]);
    assert!(d.verified().is_none() && matches!(d.activity, Activity::Choosing(_)));
    d.choose(stale);
    assert!(matches!(d.activity, Activity::Choosing(_)));
    d.replace(volumes());
    d.choose(d.id(1));
    assert!(matches!(d.verified(),Some(Verified::Copy(v,_)) if v.id=="two"));
    d.choose(d.id(1));
    assert!(matches!(d.verified(), Some(Verified::Open('F'))));
    d.resolve(vec!["c".into()]);
    assert!(d.verified().is_none() && d.pending());
    d.choose(d.id(1));
    d.replace(Vec::new());
    assert!(d.verified().is_none() && !d.pending() && d.feedback.is_some());
    let (tx, rx) = mpsc::sync_channel(2);
    let cancel = Arc::new(AtomicBool::new(false));
    d.activity = Activity::Copying(Transfer {
        cancel: cancel.clone(),
        rx,
        title: "测试".into(),
        file: None,
        total: 1,
        index: 0,
        percent: 0,
    });
    tx.send(Event::Progress(0, 20, "测试文件".into())).unwrap();
    assert!(d.progress());
    d.cancel();
    assert!(cancel.load(Ordering::Acquire));
    tx.send(Event::Done("已取消".into())).unwrap();
    assert!(d.progress() && !d.pending());
}
