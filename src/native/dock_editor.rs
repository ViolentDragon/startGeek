//! Settings edits only the shared draft. The shelf displays resolvable
//! entries but keeps the original positions of temporarily missing paths.
use super::*;
use std::hash::{BuildHasher, RandomState};
#[path = "dock_plate.rs"]
pub(in crate::app) mod plate;

extern "system" {
    fn GetFocus() -> H;
    fn GetCapture() -> H;
}
const PINS: usize = 0;
const STYLE: usize = 1;
const CLEAR: usize = 2;
const PREV: usize = 3;
const NEXT: usize = 4;
const REMOVE: usize = 5;
const CANCEL: usize = 6;
const RESET: usize = 7;
const DISPLAY: usize = 8;
const QUICK: usize = 9;
const TRAY: usize = 10;
const REFLECT: usize = 11;
const SIZE: usize = 12;
const GAP: usize = 13;
const STRENGTH: usize = 14;
const LENGTH: usize = 15;
const LIBRARY_SCROLL: usize = 16;
const ALIGN: usize = 20;
const MATERIAL: usize = 23;
const CELL: usize = 100;
const APP: usize = 0;
const FIXED: usize = 1;
const UNPIN: usize = 2;
// SettingsEngine.DockColumns(988, 688) => floor((688-18)/84).
const COLUMNS: usize = 7;
const ROWS: usize = 2;
const SLOTS: usize = COLUMNS * ROWS;

fn cell(i: usize, kind: usize) -> Action {
    A::DockEditor(CELL + i * 3 + kind)
}
fn item(id: usize) -> (usize, usize) {
    ((id - CELL) / 3, (id - CELL) % 3)
}
fn shelf(offset: i32) -> Rect {
    rect(217, 101 - offset, 718, 126)
}
fn library(offset: i32) -> Rect {
    rect(217, 239 - offset, 718, 259)
}
fn track(id: usize) -> Rect {
    match id {
        SIZE => rect(239, 728, 315, 24),
        GAP => rect(593, 728, 315, 24),
        STRENGTH => rect(551, 946, 357, 24),
        _ => rect(551, 1005, 357, 24),
    }
}
fn adjust(id: usize, x: i32) -> i32 {
    let b = track(id);
    let step = (x - b.x).clamp(0, b.w());
    let (min, count, snap) = match id {
        SIZE => (65, 14, 5),
        GAP => (0, 40, 2),
        STRENGTH => (10, 70, 1),
        _ => (10, 20, 1),
    };
    min + snap * ((count * step + b.w() / 2) / b.w())
}
fn eligible(path: &str) -> bool {
    let prefix = r"shell:AppsFolder\";
    !path.is_empty()
        && !path.contains('\0')
        && (path.get(..prefix.len()).is_some_and(|p| p.eq_ignore_ascii_case(prefix))
            || path.rsplit_once('.').is_some_and(|(_, ext)| {
                ["exe", "lnk", "appref-ms"].iter().any(|s| ext.eq_ignore_ascii_case(s))
            }))
}
#[derive(Default)]
pub(crate) struct Editor {
    secondary: Option<String>,
    board: Option<Box<Board>>,
    backdrop: plate::Backdrop,
    bar_backdrop: plate::Backdrop,
}
fn monitor_label(root: &Value, secondary: Option<&str>) -> String {
    if root.cfg().get("Dock").text("Monitor").is_empty() {
        "主显示器".into()
    } else {
        secondary.unwrap_or("已选显示器（未连接）").into()
    }
}
#[derive(Clone, Copy)]
struct Press {
    id: usize,
    start: Point,
    at: Point,
    moving: bool,
}
#[derive(Default)]
struct Board {
    query: String,
    valid: Vec<bool>,
    rows: Vec<usize>,
    // (slot in the stored pin array, index in the software library)
    pins: Vec<(usize, usize)>,
    snapshot: (usize, usize, usize, usize),
    first: usize,
    offset: usize,
    scroll_origin: usize,
    selected: Option<usize>,
    confirm: Option<usize>,
    press: Option<Press>,
    display_label: String,
    samples: Option<[Option<Picture>; 3]>,
    sample_x: i32,
    sample_frame: Option<Instant>,
    poses: [Sample; 3],
}
#[derive(Default)]
struct Sample {
    zoom: crate::motion::Spring,
    x: crate::motion::Spring,
    y: crate::motion::Spring,
    angle: crate::motion::Spring,
}
impl Sample {
    fn step(&mut self, d: &Value, i: usize, focus: i32, dt: f64) -> bool {
        use crate::motion::*;
        let mut t = Target::default();
        let center = 47. + i as f64 * 63.;
        let distance = if d.flag("DisableMagnification") { 3. } else { (center - f64::from(focus)) / 63. };
        qige_hover(d.num("HoverStyle", 0).clamp(0, 9), distance, 1, 0., 220., center, 40., &mut t);
        if dt == 0. || self.zoom.value == 0. {
            self.zoom.value = t.zoom;
            self.x.value = t.x;
            self.y.value = t.y;
            self.angle.value = t.angle;
            return false;
        }
        qige_step(&mut self.zoom, &mut self.x, &mut self.y, &mut self.angle, &t, dt) != 0
    }
}
fn signature(root: &Value) -> (usize, usize, usize, usize) {
    let (apps, pins) = (root.apps(), root.pins());
    (apps.as_ptr() as usize, apps.len(), pins.as_ptr() as usize, pins.len())
}

// Borrow the profile strings during this one pass. The common ASCII path
// needs only a stack scratch buffer, even with 10,000 different targets.
#[derive(Eq)]
struct Target<'a>(&'a str);
impl PartialEq for Target<'_> {
    fn eq(&self, other: &Self) -> bool {
        crate::data::same_group(self.0, other.0)
    }
}
impl std::hash::Hash for Target<'_> {
    fn hash<H: std::hash::Hasher>(&self, state: &mut H) {
        if self.0.len() <= 32 && self.0.is_ascii() {
            // A fixed block can be folded in place by vector instructions.
            let mut key = [0u8; 32];
            key[..self.0.len()].copy_from_slice(self.0.as_bytes());
            key.make_ascii_lowercase();
            state.write(&key[..self.0.len()]);
            return;
        }
        let mut short = [0u8; 128];
        if self.0.len() <= short.len() && crate::data::ascii_fold_only(self.0) {
            let key = &mut short[..self.0.len()];
            key.copy_from_slice(self.0.as_bytes());
            key.make_ascii_lowercase();
            state.write(key);
        } else {
            state.write(self.0.to_lowercase().as_bytes());
        }
    }
}

impl Board {
    fn index_paths(&mut self, root: &Value) {
        let apps = root.apps();
        // Borrow paths by row number. A slot holds a one-based row in its
        // low bits and a hash fingerprint above it. Leave at least a third
        // empty so a missing path always terminates the probe.
        let width = (apps.len() + apps.len() / 2 + 2).next_power_of_two();
        // Even a 256 MiB profile consisting entirely of one-byte values
        // leaves ample room for the row number in a 32-bit slot.
        let mask = u32::try_from(width - 1).expect("profile too large");
        let mut local = [0u32; 32];
        let mut heap;
        let slots = if width <= local.len() {
            &mut local[..width]
        } else {
            heap = vec![0u32; width];
            &mut heap[..]
        };
        let random = RandomState::new();
        let mut resolve = |path: &str, insert: Option<usize>| {
            let hash = random.hash_one(Target(path)) as u32;
            let tag = hash & !mask;
            let mut pos = hash & mask;
            loop {
                let slot = &mut slots[pos as usize];
                if *slot == 0 {
                    if let Some(i) = insert {
                        *slot = tag | (i + 1) as u32;
                    }
                    return insert;
                }
                // A consumed pin remains a tombstone so collisions farther
                // down the chain are still reachable. No row can equal mask.
                if *slot != u32::MAX && *slot & !mask == tag {
                    let i = (*slot & mask) as usize - 1;
                    if crate::data::same_group(apps[i].text("Target"), path) {
                        if insert.is_none() {
                            *slot = u32::MAX;
                        }
                        return Some(i);
                    }
                }
                pos = pos.wrapping_add(1) & mask;
            }
        };
        self.valid.clear();
        self.valid.reserve(apps.len());
        for (i, app) in apps.iter().enumerate() {
            let path = app.text("Target");
            self.valid.push(eligible(path) && resolve(path, Some(i)) == Some(i));
        }
        self.pins.clear();
        for (raw, p) in root.pins().iter().enumerate() {
            if let Some(i) = resolve(p.string(), None) {
                self.pins.push((raw, i));
            }
        }
    }
    fn load(&mut self, root: &Value, initials: &[u8], ordered: Option<&[usize]>) {
        self.index_paths(root);
        self.snapshot = signature(root);
        self.press = None;
        self.confirm = None;
        self.selected = self.selected.filter(|&i| self.saved(i).is_some());
        self.filter(root, initials, ordered);
    }
    fn filter(&mut self, root: &Value, initials: &[u8], ordered: Option<&[usize]>) {
        // The unfiltered panel and the Dock picker share the same order.
        // Never reuse filtered results after a group or search transition.
        if let Some(ids) = ordered.filter(|ids| self.query.trim().is_empty() && ids.len() == self.valid.len())
        {
            self.rows.clear();
            self.rows.extend_from_slice(ids);
        } else {
            self.rows = root.matches(&self.query, None, 0, initials);
        }
        self.rows.retain(|&i| self.valid.get(i) == Some(&true));
        self.offset = 0;
        self.confirm = None;
    }
    fn last_row(&self) -> usize {
        self.rows.len().div_ceil(COLUMNS).saturating_sub(ROWS) * COLUMNS
    }
    fn visible_cells(&self, page_y: i32) -> impl ExactSizeIterator<Item = (usize, Rect)> + Clone + '_ {
        let top = library(page_y).y + 59;
        let clipped = ((101 - top).max(0) / 84) as usize * COLUMNS;
        self.rows.iter().skip(self.offset).take(SLOTS).enumerate().skip(clipped).map(move |(j, &i)| {
            (i, rect(232 + (j % COLUMNS) as i32 * 95, top + (j / COLUMNS) as i32 * 84, 95, 84))
        })
    }
    fn library_bar(&self, page_y: i32) -> Option<(Rect, Rect)> {
        let limit = self.last_row() / COLUMNS;
        if limit == 0 {
            return None;
        }
        // The last partial row occupies a whole row in DockAvailableApps.
        let track = rect(909, library(page_y).y + 59, 14, 168);
        let height = (track.h() as usize * ROWS / (limit + ROWS)).max(16);
        let travel = track.h() as usize - height;
        let top = (travel * (self.offset / COLUMNS) + limit / 2) / limit;
        Some((track, rect(track.x, track.y + top as i32, track.w(), height as i32)))
    }
    fn saved(&self, i: usize) -> Option<usize> {
        self.pins.iter().position(|&(_, app)| app == i)
    }
    fn ensure_visible(&mut self, visible: usize) {
        if let Some(pos) = self.selected.and_then(|i| self.saved(i)) {
            if pos < self.first {
                self.first = pos;
            } else if pos >= self.first + visible {
                self.first = pos + 1 - visible;
            }
        }
        self.first = self.first.min(self.pins.len().saturating_sub(visible));
    }
    // A gap is an insertion position, not a destination row. Removing an
    // earlier tile before inserting shifts the destination one slot left.
    fn drop_at(&mut self, root: &mut Value, i: usize, gap: usize) -> bool {
        if self.valid.get(i) != Some(&true) || gap > self.pins.len() {
            return false;
        }
        self.confirm = None;
        self.selected = Some(i);
        if let Some(from) = self.saved(i) {
            let to = if gap > from { gap - 1 } else { gap };
            if to == from {
                return false;
            }
            let pins = root.options().field("DockPins").edit();
            let (a, b) = (from.min(to), from.max(to));
            for step in a..b {
                let j = if from < to { step } else { b - 1 - (step - a) };
                pins.swap(self.pins[j].0, self.pins[j + 1].0);
            }
            if from < to {
                for j in from..to {
                    self.pins[j].1 = self.pins[j + 1].1;
                }
            } else {
                for j in (to + 1..=from).rev() {
                    self.pins[j].1 = self.pins[j - 1].1;
                }
            }
            self.pins[to].1 = i;
        } else {
            let raw = self.pins.get(gap).map_or(root.pins().len(), |p| p.0);
            let target = root.apps()[i].text("Target").to_owned();
            root.options().field("DockPins").edit().insert(raw, target.into());
            for p in &mut self.pins[gap..] {
                p.0 += 1;
            }
            self.pins.insert(gap, (raw, i));
        }
        self.snapshot = signature(root);
        true
    }
    fn remove(&mut self, root: &mut Value, i: usize) -> bool {
        self.confirm = None;
        let Some(at) = self.saved(i) else {
            return false;
        };
        let (raw, _) = self.pins.remove(at);
        root.options().field("DockPins").edit().remove(raw);
        for p in &mut self.pins[at..] {
            p.0 -= 1;
        }
        self.selected = self.pins.get(at.min(self.pins.len().saturating_sub(1))).map(|p| p.1);
        self.snapshot = signature(root);
        true
    }
}

struct Shelf {
    area: Rect,
    pitch: i32,
    visible: usize,
    tools: Vec<u32>,
}
impl Shelf {
    fn new(app: &App, count: usize) -> Self {
        let d = app.root.cfg().get("Dock");
        let pitch = app.pitch().clamp(34, 62);
        let mut tools = vec![];
        if !d.flag("HideSystemTray") {
            tools.push(0xe70e);
        }
        if !d.flag("HideQuickSettings") {
            tools.push(0xe9e9);
        }
        if !d.flag("HideOpenApps") {
            tools.push(0xe7f4);
        }
        let width = 641;
        let extras = tools.len() as i32;
        let visible = ((width - 16) / pitch - extras).max(1) as usize;
        let cells = count.min(visible).max(if count == 0 { 3 } else { 1 }) as i32;
        let w = 16 + (cells + extras) * pitch;
        let area =
            rect(255 + plate::alignment(d, width - w), 156 - app.sections.y - plate::offset(d) / 6, w, 61);
        Self { area, pitch, visible, tools }
    }
    fn slot(&self, index: i32) -> Rect {
        rect(self.area.x + 8 + index * self.pitch, self.area.y + 2, self.pitch, 57)
    }
    fn gap(&self, board: &Board, p: Point) -> usize {
        let begin = self.slot(0).x;
        let relative = ((p.x - begin + self.pitch / 2).max(0) / self.pitch) as usize;
        (board.first + relative.min(self.visible)).min(board.pins.len())
    }
}

impl App {
    pub(crate) fn dock_sample_active(&self) -> bool {
        self.dock_editor.board.as_ref().is_some_and(|b| b.sample_frame.is_some())
    }
    pub(crate) fn dock_sample_frame(&mut self) {
        let Some(b) = self.dock_editor.board.as_mut() else {
            return;
        };
        let Some(last) = b.sample_frame else {
            return;
        };
        let now = Instant::now();
        let dt = now.saturating_duration_since(last).as_secs_f64().min(0.05);
        let d = self.root.cfg().get("Dock");
        let mut active = false;
        for (i, pose) in b.poses.iter_mut().enumerate() {
            active |= pose.step(d, i, b.sample_x, dt);
        }
        b.sample_frame = active.then_some(now);
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn dock_editor_search(&self) -> bool {
        self.page == 3
            && self.prompt == A::None
            && self.dock_editor.board.as_ref().is_some_and(|b| b.confirm.is_none())
            && self.sections.y <= 155
    }
    pub(super) fn dock_editor_confirming(&self) -> bool {
        self.dock_editor.board.as_ref().is_some_and(|b| b.confirm.is_some())
    }
    pub(super) fn dock_scroll_changed(&self) {
        // Once the search field has scrolled out, only the visibility mask
        // can change. Do not reposition all four child windows on every tick.
        if self.dock_editor_search() {
            self.input_scale.set(0.);
        }
        self.inputs();
    }
    pub(super) fn dock_inner_scroll(&mut self, m: &Msg, p: Point) -> bool {
        let Some(b) = self.dock_editor.board.as_mut() else { return false };
        if b.press.is_some() {
            return true;
        }
        let win = bounds(self.windows[PREFS]);
        let x = p.x - scale(win.x, 1. / self.dpi);
        let y = p.y - scale(win.y, 1. / self.dpi);
        if !(217..935).contains(&x) || !(101..602).contains(&y) {
            return false;
        }
        let up = (m.w >> 16) as i16 > 0;
        let y = y + self.sections.y;
        let (pos, max, step) = if (291..464).contains(&y) {
            let max = b.last_row();
            (&mut b.offset, max, COLUMNS)
        } else if (101..227).contains(&y) {
            let count = b.pins.len();
            let max = count.saturating_sub(Shelf::new(self, count).visible);
            let b = self.dock_editor.board.as_mut().unwrap();
            (&mut b.first, max, 1)
        } else {
            return false;
        };
        let old = *pos;
        *pos = if up { old.saturating_sub(step) } else { (old + step).min(max) };
        if *pos == old {
            return false;
        }
        redraw(self.windows[PREFS]);
        true
    }
    pub(crate) fn dock_editor_enter(&mut self) {
        if self.dock_editor.board.is_some() {
            return;
        }
        let mut board = Box::<Board>::default();
        board.load(&self.root, &self.initials, self.unfiltered.then_some(self.view.as_slice()));
        board.sample_x = 110;
        board.display_label = monitor_label(&self.root, self.dock_editor.secondary.as_deref());
        self.dock_editor.board = Some(board);
        set_text(self.controls[2], "");
    }
    pub(crate) fn dock_editor_leave(&mut self) {
        if self.dock_editor.board.is_some() {
            self.cancel_dock_drag();
            self.worker.begin_grid(0, std::iter::empty());
            self.worker.end_grid();
            self.dock_editor.board = None;
            set_text(self.controls[2], &self.query);
        }
    }
    fn cancel_dock_drag(&mut self) {
        if self.dock_editor.board.as_mut().and_then(|b| b.press.take()).is_some() {
            self.drag = None;
            if !self.testing && unsafe { GetCapture() } == self.windows[PREFS] {
                unsafe {
                    ReleaseCapture();
                }
            }
            redraw(self.windows[PREFS]);
        }
    }
    fn check_dock_board(&mut self) {
        let Some(b) = self.dock_editor.board.as_mut() else {
            return;
        };
        let (apps, pins) = (self.root.apps(), self.root.pins());
        if b.snapshot != signature(&self.root)
            || b.pins.iter().any(|&(raw, i)| {
                let (path, target) = (pins[raw].string(), apps[i].text("Target"));
                path != target && !crate::data::same_group(path, target)
            })
        {
            let confirming = b.confirm.is_some();
            b.load(&self.root, &self.initials, self.unfiltered.then_some(self.view.as_slice()));
            if confirming {
                self.inputs();
            }
        }
    }
    fn refresh_pins(&mut self, changed: bool) {
        let Some(b) = self.dock_editor.board.as_ref() else {
            return;
        };
        let visible = Shelf::new(self, b.pins.len()).visible;
        self.dock_editor.board.as_mut().unwrap().ensure_visible(visible);
        if changed {
            self.hits[DOCK].clear();
            self.hits[BAR].clear();
            self.tasks_dirty = true;
            self.layout();
        }
        redraw(self.windows[PREFS]);
    }
    fn focus_dock_search(&mut self) {
        if !self.testing {
            unsafe {
                SetFocus(self.controls[2]);
                SendMessageW(self.controls[2], 0xb1, 0, -1);
            }
        }
    }
    fn dock_query(&mut self, q: String) {
        if self.dock_editor.board.as_ref().is_some_and(|b| b.query != q && b.press.is_some()) {
            self.cancel_dock_drag();
        }
        let Some(b) = self.dock_editor.board.as_mut() else {
            return;
        };
        if b.query != q {
            b.query = q;
            let confirming = b.confirm.is_some();
            b.filter(&self.root, &self.initials, self.unfiltered.then_some(self.view.as_slice()));
            if confirming {
                self.inputs();
            }
            self.hover[PREFS] = A::None;
            redraw(self.windows[PREFS]);
        }
    }
    fn dock_adjust(&mut self, id: usize, x: i32) {
        let value = adjust(id, x);
        let key = match id {
            SIZE => "Scale",
            GAP => "BottomOffset",
            STRENGTH => "ReflectionOpacity",
            _ => "ReflectionLength",
        };
        let d = self.root.options().field("Dock");
        if d.num(key, -1) != value {
            d.set(key, value);
            self.layout();
            redraw(self.windows[PREFS]);
        }
    }

    pub(crate) fn dock_editor_action(&mut self, id: usize) {
        if self.backup.is_none() || self.page != 3 || self.prompt != A::None {
            return;
        }
        self.check_dock_board();
        let Some(b) = self.dock_editor.board.as_mut() else {
            return;
        };
        b.press = None;
        let confirming = b.confirm.is_some();
        if !matches!(id, REMOVE | CANCEL) {
            b.confirm = None;
        }
        match id {
            PINS | STYLE => {
                self.jump_setting(id);
            }
            CLEAR => {
                self.dock_query(String::new());
                set_text(self.controls[2], "");
                self.focus_dock_search();
            }
            PREV | NEXT => {
                b.first = if id == PREV { b.first.saturating_sub(1) } else { b.first + 1 };
            }
            REMOVE => {
                if let Some(i) = b.confirm.take() {
                    let changed = b.remove(&mut self.root, i);
                    self.refresh_pins(changed);
                }
            }
            CANCEL => b.confirm = None,
            RESET => {
                let d = self.root.options().field("Dock");
                for (key, value) in [
                    ("Scale", 100),
                    ("Material", 2),
                    ("Alignment", 0),
                    ("BottomOffset", 0),
                    ("HoverStyle", 0),
                    ("ReflectionOpacity", 50),
                    ("ReflectionLength", 24),
                ] {
                    d.set(key, value);
                }
                d.set("DisableMagnification", false);
                d.set("ShowReflection", false);
                d.set("Monitor", "");
                b.display_label = "主显示器".into();
                self.layout();
            }
            DISPLAY if !self.testing => {
                let choices = plate::choices();
                let current = self.root.cfg().get("Dock").text("Monitor");
                let list = choices
                    .iter()
                    .enumerate()
                    .map(|(j, (key, label))| {
                        (
                            (j + 1) as u32,
                            if key.eq_ignore_ascii_case(current) {
                                format!("✓  {label}")
                            } else {
                                label.clone()
                            },
                        )
                    })
                    .collect::<Vec<_>>();
                let id = menu(self.windows[PREFS], &list);
                if let Some((key, label)) = choices.get(id.wrapping_sub(1) as usize) {
                    b.display_label = label.clone();
                    self.root.options().field("Dock").set("Monitor", key.clone());
                    self.layout();
                }
            }
            QUICK | TRAY | REFLECT => {
                let key = match id {
                    QUICK => "HideQuickSettings",
                    TRAY => "HideSystemTray",
                    _ => "ShowReflection",
                };
                let d = self.root.options().field("Dock");
                d.set(key, !d.flag(key));
                self.layout();
            }
            20..=25 => {
                let (key, n) =
                    if id < MATERIAL { ("Alignment", id - ALIGN) } else { ("Material", id - MATERIAL) };
                self.root.options().field("Dock").set(key, n as i32);
                self.layout();
            }
            id if id >= CELL => {
                let (i, kind) = item(id);
                if b.valid.get(i) != Some(&true) {
                    return;
                }
                let changed = match kind {
                    APP if b.saved(i).is_some() => {
                        b.confirm = Some(i);
                        false
                    }
                    APP => b.drop_at(&mut self.root, i, b.pins.len()),
                    UNPIN => b.remove(&mut self.root, i),
                    _ => {
                        b.selected = Some(i);
                        if !self.testing {
                            unsafe {
                                SetFocus(self.windows[PREFS]);
                            }
                        }
                        false
                    }
                };
                self.refresh_pins(changed);
            }
            _ => return,
        }
        // The native search EDIT is a child HWND above the painted dialog.
        // Keep it out of both paint and keyboard navigation while confirming.
        if confirming != self.dock_editor_confirming() {
            self.inputs();
        }
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn dock_editor_key(&mut self, key: i32) -> bool {
        if self.backup.is_none() || self.page != 3 || self.prompt != A::None {
            return false;
        }
        let ctrl = !self.testing && unsafe { GetKeyState(17) } < 0;
        let search = self.testing || unsafe { GetFocus() } == self.controls[2];
        self.dock_shortcut(key, ctrl, search)
    }
    fn dock_shortcut(&mut self, key: i32, ctrl: bool, search: bool) -> bool {
        self.check_dock_board();
        let Some(b) = self.dock_editor.board.as_mut() else {
            return false;
        };
        match key {
            27 if b.press.is_some() => self.cancel_dock_drag(),
            27 if b.confirm.is_some() => self.dock_editor_action(CANCEL),
            13 if b.confirm.is_some() => self.dock_editor_action(REMOVE),
            70 if ctrl => {
                self.dock_editor_action(PINS);
                self.focus_dock_search();
            }
            27 if self.sections.y <= 155 && !b.query.is_empty() => self.dock_editor_action(CLEAR),
            13 if self.sections.y <= 155 && search => {
                if let Some(&i) = b.rows.first() {
                    let changed = if b.saved(i).is_none() {
                        b.drop_at(&mut self.root, i, b.pins.len())
                    } else {
                        b.selected = Some(i);
                        false
                    };
                    self.refresh_pins(changed);
                    self.focus_dock_search();
                }
            }
            46 | 37 | 39 if !search && (self.testing || unsafe { GetFocus() } == self.windows[PREFS]) => {
                let Some(i) = b.selected else {
                    return false;
                };
                let Some(position) = b.saved(i) else {
                    return false;
                };
                let changed = match key {
                    46 => b.remove(&mut self.root, i),
                    37 if ctrl && position > 0 => b.drop_at(&mut self.root, i, position - 1),
                    39 if ctrl && position + 1 < b.pins.len() => b.drop_at(&mut self.root, i, position + 2),
                    _ => return false,
                };
                self.refresh_pins(changed);
            }
            _ => return false,
        }
        true
    }
    pub(crate) fn dock_editor_event(&mut self, m: &Msg, p: Point) -> bool {
        if self.page != 3 || self.backup.is_none() || self.dock_editor.board.is_none() {
            return false;
        }
        if matches!(m.id, 0x200 | 0x2a3) {
            let b = self.dock_editor.board.as_mut().unwrap();
            let sample = rect(685, 780 - self.sections.y, 220, 84);
            let x = if m.id == 0x200 && sample.inside(p) { (p.x - 685).clamp(47, 173) } else { 110 };
            if b.sample_x != x {
                b.sample_x = x;
                if !self.testing && !self.animation.reduced {
                    b.sample_frame = Some(Instant::now());
                    self.schedule();
                } else {
                    redraw(self.windows[PREFS]);
                }
            }
        }
        if m.id == 0x111 && m.l == self.controls[2] && m.w >> 16 == 0x300 {
            self.dock_query(title(m.l));
            return true;
        }
        if self.prompt != A::None {
            return false;
        }
        match m.id {
            0x201 => {
                if let A::DockEditor(id) = self.hit(PREFS, p) {
                    if id == LIBRARY_SCROLL {
                        let b = self.dock_editor.board.as_mut().unwrap();
                        let Some((track, thumb)) = b.library_bar(self.sections.y) else { return false };
                        if b.confirm.is_some() || !track.inside(p) {
                            return false;
                        }
                        if !thumb.inside(p) {
                            b.offset = if p.y < thumb.y {
                                b.offset.saturating_sub(SLOTS)
                            } else {
                                (b.offset + SLOTS).min(b.last_row())
                            };
                            redraw(self.windows[PREFS]);
                            return true;
                        }
                        // The common dispatcher captures and releases the mouse.
                        b.scroll_origin = b.offset / COLUMNS;
                        b.press = Some(Press { id, start: p, at: p, moving: false });
                        return false;
                    }
                    if matches!(id, SIZE | GAP | STRENGTH | LENGTH) || id >= CELL && item(id).1 != UNPIN {
                        let b = self.dock_editor.board.as_mut().unwrap();
                        b.press = Some(Press { id, start: p, at: p, moving: false });
                        if matches!(id, SIZE | GAP | STRENGTH | LENGTH) {
                            self.dock_adjust(id, p.x);
                        }
                    }
                }
            }
            0x200 | 0x202 => {
                let Some(mut drag) = self.dock_editor.board.as_ref().unwrap().press else {
                    return false;
                };
                let released = m.id == 0x202;
                if drag.id == LIBRARY_SCROLL {
                    let b = self.dock_editor.board.as_mut().unwrap();
                    if released {
                        b.press = None;
                        self.drag = None;
                    }
                    if let Some((track, thumb)) = b.library_bar(self.sections.y) {
                        // Use the exact starting row. Converting the rounded
                        // thumb position back to a row would jump on release.
                        let travel = i64::from(track.h() - thumb.h());
                        let limit = (b.last_row() / COLUMNS) as i64;
                        let delta = (i64::from(p.y - drag.start.y) * limit + travel / 2).div_euclid(travel);
                        let next = (b.scroll_origin as i64 + delta).clamp(0, limit) as usize * COLUMNS;
                        if next != b.offset {
                            b.offset = next;
                            redraw(self.windows[PREFS]);
                        }
                    }
                    if released {
                        self.hover[PREFS] = self.hit(PREFS, p);
                    }
                    return !released;
                }
                let slider = matches!(drag.id, SIZE | GAP | STRENGTH | LENGTH);
                drag.at = p;
                drag.moving |= slider || (p.x - drag.start.x).abs().max((p.y - drag.start.y).abs()) >= 4;
                self.dock_editor.board.as_mut().unwrap().press = (!released).then_some(drag);
                if !drag.moving {
                    return false;
                }
                if released {
                    self.drag = None;
                }
                if slider {
                    self.dock_adjust(drag.id, p.x);
                } else {
                    let count = self.dock_editor.board.as_ref().unwrap().pins.len();
                    let strip = Shelf::new(self, count);
                    let b = self.dock_editor.board.as_mut().unwrap();
                    let (i, kind) = item(drag.id);
                    if released {
                        let changed = if shelf(self.sections.y).inside(p) {
                            b.drop_at(&mut self.root, i, strip.gap(b, p))
                        } else if kind == FIXED && library(self.sections.y).inside(p) {
                            b.remove(&mut self.root, i)
                        } else {
                            false
                        };
                        self.refresh_pins(changed);
                    } else if shelf(self.sections.y).inside(p) && count > strip.visible {
                        if p.x < strip.area.x + 18 {
                            b.first = b.first.saturating_sub(1);
                        }
                        if p.x > strip.area.right - 18 {
                            b.first = (b.first + 1).min(count - strip.visible);
                        }
                    }
                }
                redraw(self.windows[PREFS]);
                // Let the shared dispatcher release capture after drag completion.
                return !released;
            }
            0x215 | 0x1f => self.cancel_dock_drag(),
            _ => {}
        }
        false
    }

    pub(super) fn dock_editor_view(&mut self, f: &mut Form) {
        if self.dock_editor.board.is_none() {
            self.dock_editor_enter();
        }
        self.check_dock_board();
        let board = self.dock_editor.board.as_ref().unwrap();
        let strip = Shelf::new(self, board.pins.len());
        let offset = self.sections.y;
        let scale = self.dock_scale();
        let motion = self.motion_name();
        let cfg = self.root.cfg();
        let apps = self.root.apps();
        let d = cfg.get("Dock");
        let c = f.c;
        let b = self.dock_editor.board.as_mut().unwrap();
        b.first = b.first.min(b.pins.len().saturating_sub(strip.visible));
        let drag = b.press.filter(|p| p.moving && p.id >= CELL);
        let dropping = drag.is_some_and(|p| shelf(offset).inside(p.at));
        let removing = drag.is_some_and(|p| item(p.id).1 == FIXED && library(offset).inside(p.at));
        if offset < 126 {
            let scene = shelf(offset);
            c.fill(scene, 16, 0x2b4565);
            self.gallery.scenic(c, scene);
            c.tint(scene, 16, 0x071c3c, 62);
            c.bold(rect(232, 108 - offset, 101, 27), "固定在 Dock", 15, 0xffffff);
            c.tint(rect(330, 112 - offset, 40, 19), 8, 0x0b2340, 135);
            c.center(rect(330, 112 - offset, 40, 19), &format!("{} 个", b.pins.len()), 12, 0xffffff);
            let hint = if dropping {
                "松开鼠标，放在指示线处"
            } else if removing {
                "松开鼠标，取消固定"
            } else {
                "拖动排序，拖回软件库取消固定"
            };
            c.center(rect(740, 108 - offset, 188, 27), hint, 12, 0xffffff);
            plate::draw(c, strip.area, plate::material(d), true);
            let fixed_len = b.pins.len().min(strip.visible);
            let size = (strip.pitch - 14).clamp(25, 42);
            let preview_icon = |j: i32, hot: bool| {
                let r = strip.slot(j);
                let n = if hot && !d.flag("DisableMagnification") { (size + 5).min(46) } else { size };
                rect(
                    r.x + (r.w() - n) / 2,
                    r.y + (r.h() - n) / 2 - if d.flag("ShowReflection") { 4 } else { 0 },
                    n,
                    n,
                )
            };
            let tone = if plate::material(d) == 0 { 0x15283d } else { 0xe7f0ff };
            if b.pins.is_empty() {
                c.center(
                    rect(strip.slot(0).x, strip.area.y, strip.pitch * 3, strip.area.h()),
                    "把软件拖到这里",
                    13,
                    tone,
                );
            }
            for (j, &(_, i)) in b.pins.iter().skip(b.first).take(strip.visible).enumerate() {
                let a = cell(i, FIXED);
                let r = strip.slot(j as i32);
                let active = f.hot == a || f.hot == cell(i, UNPIN) || b.selected == Some(i);
                if active {
                    c.tint(r.inset(1), 12, 0xffffff, 58);
                }
                let tile = preview_icon(j as i32, active);
                let app = &apps[i];
                surfaces::software_icon(c, &mut self.worker, tile, app, f.s.soft, f.s.highlight);
                animation::reflection(c, tile, d);
                f.hits.push((r, a));
                if active && drag.is_none() {
                    let remove = rect(r.right - 16, r.y, 17, 17);
                    c.fill(remove, 9, if f.hot == cell(i, UNPIN) { 0xe6535a } else { 0x21354c });
                    c.glyph(remove, 0xe711, 9, 0xffffff);
                    f.hits.push((remove.inset(-1), cell(i, UNPIN)));
                }
                if drag.is_some_and(|p| item(p.id) == (i, FIXED)) {
                    c.tint(r, 10, 0x21354c, 152);
                }
            }
            let end = if fixed_len == 0 { 3 } else { fixed_len as i32 };
            for (j, &glyph) in strip.tools.iter().enumerate() {
                let r = preview_icon(end + j as i32, false);
                plate::artwork(
                    c,
                    r,
                    match glyph {
                        0xe70e => A::DockTray,
                        0xe9e9 => A::DockQuick,
                        _ => A::DockRunning,
                    },
                );
                animation::reflection(c, r, d);
            }
            for (x, id, glyph, visible) in [
                (221, PREV, 0xe76b, b.first > 0),
                (900, NEXT, 0xe76c, b.first + strip.visible < b.pins.len()),
            ] {
                if visible {
                    let r = rect(x, 165 - offset, 32, 38);
                    if f.hot == A::DockEditor(id) {
                        c.tint(r, 10, 0xffffff, 38);
                    }
                    c.glyph(r, glyph, 16, 0xe8f4ff);
                    f.hits.push((r, A::DockEditor(id)));
                }
            }
            if let Some(p) = drag.filter(|_| dropping) {
                let pos = strip.gap(b, p.at).saturating_sub(b.first);
                c.fill(rect(strip.slot(pos as i32).x - 2, strip.area.y + 4, 4, 53), 2, 0x78ffd3);
            }
        }
        if offset < 397 {
            let y = 239 - offset;
            c.box_at(library(offset), 14, f.s.card, if removing { f.s.danger } else { f.s.stroke });
            c.bold(rect(232, y + 12, 51, 36), "软件库", 14, f.s.text);
            c.text(rect(285, y + 12, 61, 36), &format!("{} 个", b.rows.len()), 12, f.s.muted);
            c.box_at(rect(349, y + 12, 571, 36), 8, f.s.field, f.s.stroke);
            c.glyph(rect(351, y + 12, 33, 36), 0xe721, 15, f.s.muted);
            if !b.query.is_empty() {
                f.button(rect(868, y + 15, 46, 30), A::DockEditor(CLEAR), "清空", false);
            }
            if b.rows.is_empty() {
                let message = if b.valid.iter().any(|v| *v) {
                    "没有匹配的软件，试试其他关键词"
                } else {
                    "请先在软件管理中收纳软件"
                };
                c.center(rect(234, y + 110, 688, 62), message, 13, f.s.muted);
            }
            // Only picker icons belong to this viewport. Pinned icons and
            // the drag preview must survive scrolling or filtering the list.
            let cells = b.visible_cells(offset);
            self.worker.begin_grid(cells.len(), cells.clone().map(|(i, _)| apps[i].text("Target")));
            for (i, r) in cells {
                let app = &apps[i];
                let saved = b.saved(i).is_some();
                let a = cell(i, APP);
                if f.hot == a || b.confirm == Some(i) {
                    c.fill(r, 10, f.s.soft);
                }
                let tile = rect(r.x + 30, r.y + 5, 34, 34);
                surfaces::software_icon(c, &mut self.worker, tile, app, f.s.soft, f.s.highlight);
                if saved || f.hot == a {
                    let badge = rect(r.x + 56, r.y + 26, 18, 18);
                    c.box_at(badge, 9, if saved { 0x03866d } else { 0x2064e5 }, 0xffffff);
                    c.glyph(badge, if saved { 0xe73e } else { 0xe710 }, 10, 0xffffff);
                }
                c.app_label(rect(r.x + 4, r.y + 47, 87, 32), app.text("Name"), 12, f.s.text);
                if drag.is_some_and(|p| item(p.id) == (i, APP)) {
                    c.tint(r, 10, f.s.card, 151);
                }
                f.hits.push((r, a));
            }
            self.worker.end_grid();
            if let Some((track, thumb)) = b.library_bar(offset) {
                let action = A::DockEditor(LIBRARY_SCROLL);
                let active = f.hot == action || b.press.is_some_and(|p| p.id == LIBRARY_SCROLL);
                if active {
                    c.fill(rect(track.x + 3, track.y, 7, track.h()), 3, f.s.line);
                }
                let w = if active { 7 } else { 4 };
                let mark = rect(thumb.x + (thumb.w() - w) / 2, thumb.y, w, thumb.h());
                c.fill(mark, w / 2, if active { f.s.highlight } else { f.s.off });
                f.hits.push((track, action));
            }
            c.text(
                rect(232, y + 230, 538, 22),
                "点击 ＋ 添加，点击 ✓ 移除，或拖到上方指定位置",
                12,
                f.s.muted,
            );
            c.glyph(rect(861, y + 230, 18, 22), 0xe73e, 12, f.s.success);
            c.text(rect(882, y + 230, 46, 22), "已固定", 12, f.s.muted);
        } else {
            self.worker.begin_grid(0, std::iter::empty());
            self.worker.end_grid();
        }
        style_view(f, b, d, scale, motion, offset);
        if let Some(i) = b.confirm {
            f.hits.retain(|(r, _)| r.x < 195);
            c.tint(rect(195, 101, 777, 501), 0, 0x000000, 70);
            c.box_at(rect(363, 248, 441, 201), 16, f.s.card, f.s.stroke);
            c.bold(rect(391, 266, 380, 30), "从 Dock 移除", 18, f.s.text);
            c.text(
                rect(391, 308, 386, 31),
                &format!("是否从 Dock 中移除「{}」？", apps[i].text("Name")),
                14,
                f.s.body,
            );
            c.text(rect(391, 343, 380, 26), "仅取消固定，软件仍保留在软件库中。", 12, f.s.muted);
            f.button(rect(592, 391, 86, 35), A::DockEditor(CANCEL), "取消", false);
            f.button(rect(688, 391, 86, 35), A::DockEditor(REMOVE), "移除", true);
        }
        if let Some(p) = drag {
            let ghost = rect((p.at.x + 12).clamp(220, 768), (p.at.y + 10).clamp(60, 548), 179, 49);
            let app = &apps[item(p.id).0];
            c.box_at(ghost, 12, f.s.card, if removing { 0xe35a4e } else { f.s.highlight });
            surfaces::software_icon(
                c,
                &mut self.worker,
                rect(ghost.x + 9, ghost.y + 8, 32, 32),
                app,
                f.s.soft,
                f.s.highlight,
            );
            c.bold(rect(ghost.x + 49, ghost.y, 120, 49), app.text("Name"), 13, f.s.text);
        }
    }

    #[cfg(native_test)]
    fn check_library_bar(&mut self) {
        let board = self.dock_editor.board.as_mut().unwrap();
        let rows = std::mem::replace(&mut board.rows, (0..SLOTS).collect());
        board.offset = 0;
        assert!(board.library_bar(0).is_none());
        let boundary = library(0).y + 59 + 84 - 101;
        assert_eq!(board.visible_cells(boundary - 1).len(), SLOTS);
        let (id, r) = board.visible_cells(boundary).next().unwrap();
        assert_eq!((id, r.y), (COLUMNS, 101));
        assert_eq!(board.visible_cells(boundary + 84).len(), 0);
        board.rows.resize(10_000, 0);
        board.offset = 13 * COLUMNS;
        let max = board.last_row();
        assert_eq!(board.visible_cells(0).len(), SLOTS);
        board.offset = max;
        assert_eq!(board.visible_cells(0).len(), 10_000 - max);
        board.offset = 13 * COLUMNS;
        board.rows[..SLOTS].fill(0);
        let (track, thumb) = board.library_bar(self.sections.y).unwrap();
        self.paint(PREFS);
        let send = |app: &mut App, id, y| {
            app.dispatch(Msg {
                hwnd: app.windows[PREFS],
                id,
                l: (scale(track.x + 6, app.dpi) | (scale(y, app.dpi) << 16)) as H,
                ..Msg::default()
            });
        };
        for id in [0x201, 0x202] {
            send(self, id, thumb.y + 4);
        }
        assert_eq!(self.dock_editor.board.as_ref().unwrap().offset, 13 * COLUMNS);
        send(self, 0x201, thumb.y + 4);
        send(self, 0x200, track.bottom + 8);
        assert_eq!(self.dock_editor.board.as_ref().unwrap().offset, max);
        send(self, 0x202, track.bottom + 8);
        assert!(self.drag.is_none() && self.dock_editor.board.as_ref().unwrap().press.is_none());
        for id in [0x201, 0x202] {
            send(self, id, track.y + 3);
        }
        assert_eq!(self.dock_editor.board.as_ref().unwrap().offset, max - SLOTS);
        send(self, 0x201, track.bottom - 4);
        send(self, 0x215, track.bottom - 4);
        let board = self.dock_editor.board.as_mut().unwrap();
        assert!(self.drag.is_none() && board.press.is_none());
        assert_eq!(board.offset, max - SLOTS);
        board.rows = rows;
        board.offset = 0;
        self.hover[PREFS] = A::None;
        self.paint(PREFS);
    }

    #[cfg(native_test)]
    pub(crate) fn dock_editor_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        plate::check();
        let mut sample = Value::Nil;
        let mut board = Board::default();
        board.index_paths(&sample);
        assert!(board.valid.is_empty() && board.pins.is_empty());
        for path in [
            "",
            "A.exe",
            "a.EXE",
            "not.an.app",
            "甲\\工具.LNK",
            "İ.exe",
            "ΟΣ\\Test.exe",
            "bad\0A.exe",
            "",
        ] {
            sample.entries().push(Value::app("Test", path, ""));
        }
        sample.options().set(
            "DockPins",
            Value::list(vec![
                "missing.exe".into(),
                "甲\\工具.lnk".into(),
                "a.exe".into(),
                "A.exe".into(),
                "i\u{307}.exe".into(),
                "ος\\test.exe".into(),
            ]),
        );
        board.index_paths(&sample);
        assert_eq!(board.valid, [false, true, false, false, true, true, true, false, false]);
        assert_eq!(board.pins, [(1, 4), (2, 1), (4, 5), (5, 6)]);
        let long = format!("{}\\Long.exe", "应用".repeat(30));
        sample.entries().push(Value::app("Long", &long, ""));
        sample.entries().push(Value::app("Kelvin", "K.exe", ""));
        sample.entries().push(Value::app("Duplicate", "K.EXE", ""));
        sample.options().set("DockPins", Value::list(vec![long.to_lowercase().into(), "k.exe".into()]));
        board.index_paths(&sample);
        assert_eq!(&board.valid[9..], &[true, true, false]);
        assert_eq!(board.pins, [(0, 9), (1, 10)]);
        assert_eq!(monitor_label(&sample, None), "主显示器");
        sample.options().field("Dock").set("Monitor", "test-secondary");
        assert_eq!(monitor_label(&sample, None), "已选显示器（未连接）");
        assert_eq!(monitor_label(&sample, Some("显示器 2 · 1920 × 1080")), "显示器 2 · 1920 × 1080");
        board.index_paths(&Value::Nil);
        assert!(board.valid.is_empty() && board.pins.is_empty());
        let before = self.root.clone();
        let page = self.page;
        let query = self.query.clone();
        let was = self.root.apps().len();
        assert!(was >= 4);
        self.settings(3);
        self.paint(PREFS);
        assert!(self.dock_editor_search());
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::Toggle("HideDock")));
        let started = Instant::now();
        while !self.gallery.scenic_ready() && started.elapsed() < std::time::Duration::from_secs(4) {
            std::thread::sleep(std::time::Duration::from_millis(8));
            self.paint(PREFS);
        }
        assert!(self.gallery.scenic_ready());
        assert!(self.dock_editor.board.as_ref().unwrap().samples.is_none());
        check::capture(self, base, PREFS, "dock-pins");
        self.check_library_bar();
        let path = self.root.apps()[2].text("Target").to_owned();
        let q = self.root.apps()[2].text("Name").to_owned();
        self.dock_query(q);
        assert!(self.dock_shortcut(13, false, true));
        assert!(self.pin(&path));
        let count = self.root.pins().len();
        self.dock_shortcut(13, false, true);
        assert_eq!(self.root.pins().len(), count);
        self.dock_shortcut(27, false, true);
        self.dock_editor_action(CELL + 2 * 3 + FIXED);
        self.dock_shortcut(37, true, false);
        self.dock_shortcut(39, true, false);
        assert!(self.dock_shortcut(46, false, false));
        assert!(!self.pin(&path));
        let mut pins = self.root.pins().to_vec();
        let missing = r"X:\Qige-Test\missing.exe";
        pins.insert(1, missing.into());
        self.root.options().set("DockPins", Value::list(pins));
        self.paint(PREFS);
        let first = self.root.pins()[0].clone();
        let drag = |app: &mut App, action: Action, dest: Point| {
            let r = app.hits[PREFS].iter().find(|(_, a)| *a == action).unwrap().0;
            let start = Point { x: r.x + r.w() / 2, y: r.y + r.h() / 2 };
            for (id, p) in [(0x201, start), (0x200, dest), (0x202, dest)] {
                app.dock_editor_event(&Msg { id, ..Msg::default() }, p);
            }
            app.paint(PREFS);
        };
        drag(self, cell(0, FIXED), Point { x: 926, y: 133 });
        assert_eq!(&self.root.pins()[2], &first);
        assert_eq!(self.root.pins()[1].string(), missing);
        self.dock_query(self.root.apps()[2].text("Name").to_owned());
        self.paint(PREFS);
        drag(self, cell(2, APP), Point { x: 228, y: 130 });
        assert_eq!(self.root.pins()[0].string(), path);
        drag(self, cell(2, FIXED), Point { x: 512, y: 335 });
        assert!(!self.pin(&path));
        self.dock_editor_action(CELL + 2 * 3 + APP);
        self.dock_editor_action(CELL + 2 * 3 + APP);
        assert_eq!(self.dock_editor.board.as_ref().unwrap().confirm, Some(2));
        assert!(!visible(self.controls[2]));
        assert!(self.section_event(&Msg { id: 0x20a, w: 0xff88 << 16, ..Default::default() }, Point::default()));
        assert_eq!(self.sections.y, 0);
        self.dock_editor_action(CANCEL);
        assert!(visible(self.controls[2]));
        assert!(self.pin(&path));
        self.dock_editor_action(CELL + 2 * 3 + APP);
        self.dock_editor_action(REMOVE);
        assert!(visible(self.controls[2]));
        assert!(!self.pin(&path));
        self.dock_editor_action(STYLE);
        assert!(!self.dock_editor_search());
        self.paint(PREFS);
        assert!(self.dock_editor.board.as_ref().unwrap().samples.is_some());
        self.dock_adjust(SIZE, track(SIZE).x);
        assert_eq!(self.dock_scale(), 65);
        self.dock_adjust(SIZE, track(SIZE).right);
        assert_eq!(self.dock_scale(), 135);
        self.dock_adjust(GAP, track(GAP).right);
        assert_eq!(plate::offset(self.root.cfg().get("Dock")), 80);
        for id in [QUICK, TRAY, REFLECT] {
            self.dock_editor_action(id);
            self.dock_editor_action(id);
        }
        for mode in 0..=2 {
            self.dock_editor_action(ALIGN + mode);
            self.dock_editor_action(MATERIAL + mode);
            self.paint(DOCK);
        }
        self.dock_editor_action(RESET);
        assert_eq!(self.dock_scale(), 100);
        check::capture(self, base, PREFS, "dock-style");
        self.action(PREFS, A::Section(3));
        self.paint(PREFS);
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::DockEditor(REFLECT)));
        assert!(!self.hits[PREFS].iter().any(|(_, a)| *a == A::DockEditor(STRENGTH)));
        self.dock_editor_action(REFLECT);
        self.paint(PREFS);
        for (id, key, max) in [(STRENGTH, "ReflectionOpacity", 80), (LENGTH, "ReflectionLength", 30)] {
            let b = self.hits[PREFS].iter().find(|(_, a)| *a == A::DockEditor(id)).unwrap().0;
            assert!(b.y >= 101 && b.bottom <= 602);
            for msg in [0x201, 0x202] {
                self.dock_editor_event(
                    &Msg { id: msg, ..Msg::default() },
                    Point { x: b.right - 2, y: b.y + 8 },
                );
            }
            assert_eq!(self.root.cfg().get("Dock").num(key, 0), max);
        }
        check::capture(self, base, PREFS, "dock-reflections");
        for x in 0..320 {
            assert_eq!(adjust(SIZE, track(SIZE).x + x) % 5, 0);
            assert_eq!(adjust(GAP, track(GAP).x + x) % 2, 0);
        }
        assert!(self.dock_shortcut(70, true, false));
        assert!(self.dock_editor_search());
        assert_eq!(self.root.apps().len(), was);
        self.root = before;
        self.settings(page);
        assert_eq!(self.query, query);
        self.layout();
    }
}

fn style_view(f: &mut Form, b: &mut Board, d: &Value, scale: i32, motion: &str, offset: i32) {
    let c = f.c;
    let y = 510 - offset;
    c.box_at(rect(217, y, 718, 261), 14, f.s.card, f.s.line);
    f.heading(y + 16, 0xe7f4, "位置与外观");
    f.button(rect(848, y + 16, 68, 29), A::DockEditor(RESET), "重置外观", false);
    if y + 55 > 602 {
        return;
    }
    c.text(rect(236, y + 52, 220, 23), "显示器", 13, f.s.body);
    f.dropdown(rect(236, y + 77, 331, 36), A::DockEditor(DISPLAY), &b.display_label);
    c.text(rect(584, y + 52, 222, 23), "底部对齐", 13, f.s.body);
    c.text(rect(236, y + 125, 140, 37), "背景材质", 14, f.s.body);
    for (x, top, width, base, labels, current) in [
        (584, y + 77, 332, ALIGN, ["居中", "靠左", "靠右"], d.num("Alignment", 0).clamp(0, 2)),
        (365, y + 125, 551, MATERIAL, ["毛玻璃", "实色", "透明"], plate::material(d)),
    ] {
        c.fill(rect(x, top, width, 37), 10, f.s.track);
        for (j, label) in labels.iter().enumerate() {
            let a = A::DockEditor(base + j);
            let w = (width - 6) / 3;
            let r = rect(x + 3 + w * j as i32, top + 3, w, 31);
            let active = current == j as i32;
            if active || f.hot == a {
                c.box_at(r, 8, f.s.card, if active { f.s.selection_line } else { f.s.stroke });
            }
            c.center(r, label, 13, if active { f.s.highlight } else { f.s.body });
            f.hits.push((r, a));
        }
    }
    let reflect = d.flag("ShowReflection");
    if y + 268 < 602 {
        c.box_at(rect(217, y + 269, 718, 283), 14, f.s.card, f.s.line);
        c.bold(rect(236, y + 291, 107, 36), "悬停动效", 14, f.s.text);
        f.toggle(350, y + 298, "DisableMagnification", !d.flag("DisableMagnification"));
        f.dropdown(rect(451, y + 291, 156, 36), A::Pet(2), motion);
        c.fill(rect(236, y + 363, 680, 1), 0, f.s.line);
        c.bold(rect(236, y + 378, 160, 31), "图标倒影", 14, f.s.text);
        f.switch(875, y + 382, A::DockEditor(REFLECT), reflect);
        // Rasterization and PNG encoding are only needed when this section
        // first becomes visible. Reuse its three images throughout the page.
        let samples = b.samples.get_or_insert_with(|| [3, 4, 8].map(library_editor::preview_icon));
        for (i, pose) in b.poses.iter_mut().enumerate() {
            if b.sample_frame.is_none() {
                pose.step(d, i, b.sample_x, 0.);
            }
            let Some(pic) = samples[i].as_ref() else {
                continue;
            };
            let size = (40. * pose.zoom.value).round() as i32;
            let tile = rect(
                732 + i as i32 * 63 + pose.x.value.round() as i32 - size / 2,
                y + 322 + pose.y.value.round() as i32 - size / 2,
                size,
                size,
            );
            animation::rotate(c, tile, pose.angle.value as f32, || c.picture(tile, pic, 1));
            if d.flag("DisableMagnification") {
                c.tint(tile, 6, f.s.card, 115);
            }
            let tile = rect(315 + 40 * i as i32, y + 449, 32, 32);
            c.picture(tile, pic, 1);
            animation::reflection(c, tile, d);
        }
    }
    for (id, label, value, min, max, unit) in [
        (SIZE, "图标大小", scale, 65, 135, "%"),
        (GAP, "距离底边", plate::offset(d), 0, 80, " px"),
        (STRENGTH, "倒影强度", d.num("ReflectionOpacity", 50), 10, 80, "%"),
        (LENGTH, "倒影长度", d.num("ReflectionLength", 24), 10, 30, "%"),
    ] {
        let mut r = track(id);
        r.y -= offset;
        r.bottom -= offset;
        if r.y > 632 {
            continue;
        }
        let enabled = id <= GAP || reflect;
        let color = if enabled { f.s.accent } else { f.s.off };
        c.text(rect(r.x, r.y - 27, 170, 27), label, 14, if enabled { f.s.body } else { f.s.muted });
        c.center(rect(r.right - 65, r.y - 27, 65, 27), &format!("{value}{unit}"), 13, f.s.highlight);
        let w = (value.clamp(min, max) - min) * r.w() / (max - min);
        c.fill(rect(r.x, r.y + 10, r.w(), 4), 2, f.s.stroke);
        c.fill(rect(r.x, r.y + 10, w, 4), 2, color);
        let thumb = rect(r.x + w - 8, r.y + 4, 16, 16);
        if f.hot == A::DockEditor(id) || b.press.is_some_and(|p| p.id == id) {
            c.fill(thumb.inset(-4), 12, f.s.soft);
        }
        c.fill(thumb, 8, color);
        c.fill(thumb.inset(5), 3, 0xffffff);
        if enabled {
            f.hits.push((r.inset(-6), A::DockEditor(id)));
        }
    }
}
