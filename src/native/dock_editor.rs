//! Settings edits only the shared draft. The shelf displays resolvable
//! entries but keeps the original positions of temporarily missing paths.
use super::*;
use std::collections::HashMap;
#[path = "dock_plate.rs"]
mod plate;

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
const ALIGN: usize = 20;
const MATERIAL: usize = 23;
const CELL: usize = 100;
const APP: usize = 0;
const FIXED: usize = 1;
const UNPIN: usize = 2;
const COLUMNS: usize = 4;
const ROWS: usize = 3;
const SLOTS: usize = COLUMNS * ROWS;

fn cell(i: usize, kind: usize) -> Action {
    A::DockEditor(CELL + i * 3 + kind)
}
fn item(id: usize) -> (usize, usize) {
    ((id - CELL) / 3, (id - CELL) % 3)
}
fn shelf() -> Rect {
    rect(217, 61, 735, 123)
}
fn library() -> Rect {
    rect(217, 194, 735, 304)
}
fn track(id: usize) -> Rect {
    rect(if id == SIZE { 239 } else { 599 }, 346, 315, 24)
}
fn adjust(id: usize, x: i32) -> i32 {
    let b = track(id);
    let step = (x - b.x).clamp(0, b.w());
    if id == SIZE {
        65 + (70 * step + b.w() / 2) / b.w()
    } else {
        (80 * step + b.w() / 2) / b.w()
    }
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
    board: Option<Box<Board>>,
    backdrop: plate::Backdrop,
    bar_backdrop: plate::Backdrop,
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
    style: bool,
    query: String,
    valid: Vec<bool>,
    rows: Vec<usize>,
    // (slot in the stored pin array, index in the software library)
    pins: Vec<(usize, usize)>,
    snapshot: (usize, usize, usize, usize),
    first: usize,
    offset: usize,
    selected: Option<usize>,
    confirm: Option<usize>,
    press: Option<Press>,
    display_label: String,
}
fn signature(root: &Value) -> (usize, usize, usize, usize) {
    let (apps, pins) = (root.apps(), root.pins());
    (apps.as_ptr() as usize, apps.len(), pins.as_ptr() as usize, pins.len())
}

impl Board {
    fn load(&mut self, root: &Value, initials: &[u8]) {
        let mut paths = HashMap::with_capacity(root.apps().len());
        self.valid = root
            .apps()
            .iter()
            .enumerate()
            .map(|(i, a)| {
                let p = a.text("Target");
                if !eligible(p) {
                    return false;
                }
                let row = paths.entry(p.to_lowercase()).or_insert(i);
                *row == i
            })
            .collect();
        self.pins = root
            .pins()
            .iter()
            .enumerate()
            .filter_map(|(raw, p)| paths.remove(&p.string().to_lowercase()).map(|i| (raw, i)))
            .collect();
        self.snapshot = signature(root);
        self.press = None;
        self.confirm = None;
        self.selected = self.selected.filter(|&i| self.saved(i).is_some());
        self.filter(root, initials);
    }
    fn filter(&mut self, root: &Value, initials: &[u8]) {
        self.rows = root.matches(&self.query, None, 0, initials);
        self.rows.retain(|&i| self.valid.get(i) == Some(&true));
        self.offset = 0;
        self.confirm = None;
    }
    fn last_row(&self) -> usize {
        self.rows.len().div_ceil(COLUMNS).saturating_sub(ROWS) * COLUMNS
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
        let width = 658;
        let extras = tools.len() as i32;
        let visible = ((width - 16) / pitch - extras).max(1) as usize;
        let cells = count.min(visible).max(if count == 0 { 3 } else { 1 }) as i32;
        let w = 16 + (cells + extras) * pitch;
        let area = rect(255 + plate::alignment(d, width - w), 111 - plate::offset(d) / 6, w, 61);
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
    pub(crate) fn dock_editor_search(&self) -> bool {
        self.page == 3 && self.prompt == A::None && self.dock_editor.board.as_ref().is_some_and(|b| !b.style)
    }
    pub(crate) fn dock_editor_enter(&mut self) {
        if self.dock_editor.board.is_some() {
            return;
        }
        let mut board = Box::<Board>::default();
        board.load(&self.root, &self.initials);
        self.dock_editor.board = Some(board);
        set_text(self.controls[2], "");
    }
    pub(crate) fn dock_editor_leave(&mut self) {
        if self.dock_editor.board.is_some() {
            self.cancel_dock_drag();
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
        if b.snapshot != signature(&self.root)
            || b.pins.iter().any(|&(raw, i)| {
                self.root.pins()[raw].string() != self.root.apps()[i].text("Target")
                    && self.root.pins()[raw].string().to_lowercase()
                        != self.root.apps()[i].text("Target").to_lowercase()
            })
        {
            b.load(&self.root, &self.initials);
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
        let Some(b) = self.dock_editor.board.as_mut() else {
            return;
        };
        if b.query != q {
            b.query = q;
            b.filter(&self.root, &self.initials);
            self.hover[PREFS] = A::None;
            redraw(self.windows[PREFS]);
        }
    }
    fn dock_adjust(&mut self, id: usize, x: i32) {
        let value = adjust(id, x);
        let key = if id == SIZE { "Scale" } else { "BottomOffset" };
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
        if !matches!(id, REMOVE | CANCEL) {
            b.confirm = None;
        }
        match id {
            PINS | STYLE => {
                b.style = id == STYLE;
                if b.style {
                    let selected = self.root.cfg().get("Dock").text("Monitor");
                    b.display_label = plate::choices()
                        .into_iter()
                        .find(|(key, _)| key.eq_ignore_ascii_case(selected))
                        .map_or_else(|| "已选显示器（未连接）".into(), |(_, name)| name);
                }
                self.inputs();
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
            27 if !b.style && !b.query.is_empty() => self.dock_editor_action(CLEAR),
            13 if !b.style && search => {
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
                    if matches!(id, SIZE | GAP) || id >= CELL && item(id).1 != UNPIN {
                        let b = self.dock_editor.board.as_mut().unwrap();
                        b.press = Some(Press { id, start: p, at: p, moving: false });
                        if matches!(id, SIZE | GAP) {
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
                let slider = matches!(drag.id, SIZE | GAP);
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
                        let changed = if shelf().inside(p) {
                            b.drop_at(&mut self.root, i, strip.gap(b, p))
                        } else if kind == FIXED && library().inside(p) && !b.style {
                            b.remove(&mut self.root, i)
                        } else {
                            false
                        };
                        self.refresh_pins(changed);
                    } else if shelf().inside(p) && count > strip.visible {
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
            0x20a => {
                let b = self.dock_editor.board.as_mut().unwrap();
                let up = (m.w >> 16) as i16 > 0;
                // WM_MOUSEWHEEL carries screen coordinates, unlike WM_MOUSEMOVE.
                let y = p.y - scale(bounds(self.windows[PREFS]).y, 1. / self.dpi);
                if b.style || y < library().y {
                    b.first = if up { b.first.saturating_sub(1) } else { b.first + 1 };
                } else {
                    b.offset = if up {
                        b.offset.saturating_sub(COLUMNS)
                    } else {
                        (b.offset + COLUMNS).min(b.last_row())
                    };
                }
                redraw(self.windows[PREFS]);
                return true;
            }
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
        let style = board.style;
        let scale = self.dock_scale();
        let motion = self.motion_name();
        let cfg = self.root.cfg();
        let d = cfg.get("Dock");
        let c = f.c;
        f.button(rect(510, 12, 126, 35), A::DockEditor(PINS), "固定软件", !style);
        f.button(rect(644, 12, 140, 35), A::DockEditor(STYLE), "显示与外观", style);
        f.button(rect(792, 12, 160, 35), A::Pet(2), "动画效果  ▾", false);

        let b = self.dock_editor.board.as_mut().unwrap();
        b.first = b.first.min(b.pins.len().saturating_sub(strip.visible));
        let drag = b.press.filter(|p| p.moving && p.id >= CELL);
        let dropping = drag.is_some_and(|p| shelf().inside(p.at));
        let removing = !style && drag.is_some_and(|p| item(p.id).1 == FIXED && library().inside(p.at));
        c.box_at(shelf(), 16, 0x2b4565, if dropping { 0x77dabf } else { 0x47688b });
        c.bold(rect(237, 68, 182, 27), &format!("已固定   {} 个", b.pins.len()), 15, 0xf5f9ff);
        let hint = if dropping {
            "松开鼠标，放在指示线处"
        } else if removing {
            "松开鼠标，取消固定"
        } else if drag.is_some() {
            "拖到上方固定，拖回软件库取消固定"
        } else if style {
            "预览   ·   调整后立即显示效果"
        } else if b.pins.is_empty() {
            "把软件拖到这里"
        } else {
            "拖动排序，拖回软件库取消固定"
        };
        c.center(rect(419, 68, 359, 27), hint, 13, if drag.is_some() { 0x9bf9cb } else { 0xdcecff });
        if !b.pins.is_empty() {
            let end = (b.first + strip.visible).min(b.pins.len());
            c.center(
                rect(797, 68, 136, 27),
                &format!("{} – {} / {}", b.first + 1, end, b.pins.len()),
                12,
                0xdcecff,
            );
        }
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
                "暂无固定软件",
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
            let app = &self.root.apps()[i];
            icon(c, &mut self.worker, tile, app.text("Target"), Some(app));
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
        for (x, id, glyph, visible) in
            [(221, PREV, 0xe76b, b.first > 0), (916, NEXT, 0xe76c, b.first + strip.visible < b.pins.len())]
        {
            if visible {
                let r = rect(x, 118, 32, 38);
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

        c.box_at(library(), 14, f.s.card, if removing { 0xe35a4e } else { f.s.stroke });
        if style {
            style_view(f, b, d, scale, motion);
        } else {
            c.box_at(rect(229, 201, 304, 36), 8, f.s.card, f.s.stroke);
            c.glyph(rect(230, 201, 33, 36), 0xe721, 15, f.s.muted);
            c.text(rect(549, 201, 121, 36), &format!("{} 个软件", b.rows.len()), 13, f.s.muted);
            if b.query.is_empty() {
                c.center(rect(664, 201, 112, 36), "Ctrl + F 搜索", 13, f.s.highlight);
            } else {
                f.button(rect(661, 201, 112, 36), A::DockEditor(CLEAR), "清空搜索", false);
            }
            f.button(rect(784, 201, 150, 36), A::Page(0), "软件管理", false);
            c.fill(rect(232, 246, 701, 1), 0, f.s.stroke);
            if b.rows.is_empty() {
                let empty = if b.valid.iter().any(|v| *v) {
                    "没有匹配的软件，试试其他关键词"
                } else {
                    "请先在软件管理中收纳软件"
                };
                c.center(rect(234, 308, 700, 62), empty, 15, f.s.muted);
            }
            for (j, &i) in b.rows.iter().skip(b.offset).take(SLOTS).enumerate() {
                let r = rect(228 + (j % COLUMNS) as i32 * 177, 252 + (j / COLUMNS) as i32 * 64, 173, 60);
                let app = &self.root.apps()[i];
                let saved = b.saved(i).is_some();
                let a = cell(i, APP);
                if f.hot == a || b.confirm == Some(i) {
                    c.fill(r, 11, f.s.soft);
                }
                let tile = rect(r.x + 9, r.y + 13, 34, 34);
                icon(c, &mut self.worker, tile, app.text("Target"), Some(app));
                c.bold(rect(r.x + 52, r.y + 5, 114, 27), app.text("Name"), 14, f.s.text);
                let line = rect(r.x + 52, r.y + 31, 114, 23);
                if saved {
                    c.glyph(rect(line.x, line.y, 15, 23), 0xe73e, 12, f.s.highlight);
                    c.text(rect(line.x + 18, line.y, line.w() - 18, 23), "已固定", 12, f.s.highlight);
                } else {
                    c.text(
                        line,
                        if f.hot == a { "+ 固定到 Dock" } else { name(app.text("Category")) },
                        12,
                        if f.hot == a { f.s.highlight } else { f.s.muted },
                    );
                }
                if drag.is_some_and(|p| item(p.id) == (i, APP)) {
                    c.tint(r, 10, f.s.card, 151);
                }
                f.hits.push((r, a));
            }
            if b.rows.len() > SLOTS {
                let height = (186 * SLOTS / b.rows.len()).max(16) as i32;
                let y = 252 + (186 - height) * b.offset as i32 / b.last_row() as i32;
                c.fill(rect(939, y, 4, height), 2, f.s.muted);
            }
            c.fill(rect(232, 449, 701, 1), 0, f.s.stroke);
            if let Some(i) = b.confirm {
                c.text(
                    rect(235, 453, 478, 40),
                    &format!("从 Dock 移除「{}」？软件仍保留在软件库。", self.root.apps()[i].text("Name")),
                    13,
                    f.s.text,
                );
                f.button(rect(719, 456, 88, 34), A::DockEditor(CANCEL), "取消", false);
                f.button(rect(815, 456, 119, 34), A::DockEditor(REMOVE), "取消固定", true);
            } else {
                let hovered = match f.hot {
                    A::DockEditor(id) if id >= CELL => Some(item(id).0),
                    _ => None,
                };
                if let Some(app) = hovered.or(b.selected).and_then(|i| self.root.apps().get(i)) {
                    c.bold(rect(234, 454, 190, 37), app.text("Name"), 13, f.s.text);
                    c.text(rect(426, 454, 503, 37), app.text("Target"), 12, f.s.muted);
                } else {
                    c.text(rect(234,454,698,37),"点击软件固定到末尾，拖到预览栏可指定位置。选中固定项后按 Ctrl + ← / → 排序，Delete 移除。",12,f.s.muted);
                }
            }
        }
        c.box_at(rect(217, 508, 735, 91), 14, f.s.card, f.s.stroke);
        if self.prompt == A::None {
            for (x, key, label, on) in [
                (237, "HideDock", "显示 Dock", !cfg.flag("HideDock")),
                (451, "HideOpenApps", "运行中的软件", !d.flag("HideOpenApps")),
                (680, "HideWindowsTaskbar", "接管系统任务栏", cfg.flag("HideWindowsTaskbar")),
            ] {
                c.bold(rect(x, 518, 150, 33), label, 14, f.s.text);
                f.toggle(x + 152, 524, key, on);
            }
            c.text(rect(237, 556, 695, 31), self.taskbar.note(self.alongside), 13, f.s.muted);
        } else {
            let label = match self.prompt {
                A::Pet(20) => "窗口动画时长（毫秒）",
                A::Pet(21) => "倒影强度（%）",
                _ => "倒影长度（%）",
            };
            c.bold(rect(237, 516, 570, 27), label, 15, f.s.text);
        }
        if let Some(p) = drag {
            let ghost = rect((p.at.x + 12).clamp(220, 768), (p.at.y + 10).clamp(60, 548), 179, 49);
            let app = &self.root.apps()[item(p.id).0];
            c.box_at(ghost, 12, f.s.card, if removing { 0xe35a4e } else { f.s.highlight });
            icon(c, &mut self.worker, rect(ghost.x + 9, ghost.y + 8, 32, 32), app.text("Target"), Some(app));
            c.bold(rect(ghost.x + 49, ghost.y, 120, 49), app.text("Name"), 13, f.s.text);
        }
    }

    #[cfg(native_test)]
    pub(crate) fn dock_editor_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        plate::check();
        let before = self.root.clone();
        let page = self.page;
        let query = self.query.clone();
        let was = self.root.apps().len();
        assert!(was >= 4);
        self.settings(3);
        self.paint(PREFS);
        assert!(self.dock_editor_search());
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::Toggle("HideDock")));
        check::capture(self, base, PREFS, "dock-pins");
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
        self.dock_editor_action(CANCEL);
        assert!(self.pin(&path));
        self.dock_editor_action(CELL + 2 * 3 + APP);
        self.dock_editor_action(REMOVE);
        assert!(!self.pin(&path));
        self.dock_editor_action(STYLE);
        assert!(!self.dock_editor_search());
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
        assert!(self.dock_shortcut(70, true, false));
        assert!(self.dock_editor_search());
        assert_eq!(self.root.apps().len(), was);
        self.root = before;
        self.settings(page);
        assert_eq!(self.query, query);
        self.layout();
    }
}

fn style_view(f: &mut Form, b: &Board, d: &Value, scale: i32, motion: &str) {
    let c = f.c;
    c.bold(rect(237, 202, 95, 35), "显示器", 14, f.s.text);
    f.button(rect(317, 202, 246, 35), A::DockEditor(DISPLAY), &format!("{}  ▾", b.display_label), false);
    c.bold(rect(593, 202, 76, 35), "底部对齐", 14, f.s.text);
    for (x, y, base, labels, current) in [
        (671, 202, ALIGN, ["居中", "靠左", "靠右"], d.num("Alignment", 0).clamp(0, 2)),
        (317, 254, MATERIAL, ["毛玻璃", "实色", "透明"], plate::material(d)),
    ] {
        c.fill(rect(x, y, 246, 37), 10, f.s.bg);
        for (j, label) in labels.iter().enumerate() {
            let action = A::DockEditor(base + j);
            let r = rect(x + 3 + 80 * j as i32, y + 3, 80, 31);
            let active = current == j as i32;
            if active || f.hot == action {
                c.box_at(r, 8, f.s.card, if active { f.s.highlight } else { f.s.stroke });
            }
            c.center(r, label, 13, if active { f.s.highlight } else { f.s.text });
            f.hits.push((r, action));
        }
    }
    c.bold(rect(237, 254, 78, 37), "背景材质", 14, f.s.text);
    c.bold(rect(593, 254, 86, 37), "悬停动效", 14, f.s.text);
    c.text(rect(687, 254, 146, 37), motion, 13, f.s.muted);
    f.toggle(875, 261, "DisableMagnification", !d.flag("DisableMagnification"));
    c.fill(rect(234, 307, 700, 1), 0, f.s.stroke);
    for (id, label, value, min, max, unit) in
        [(SIZE, "图标大小", scale, 65, 135, "%"), (GAP, "底部间距", plate::offset(d), 0, 80, " px")]
    {
        let r = track(id);
        c.bold(rect(r.x, 316, 170, 30), label, 14, f.s.text);
        c.center(rect(r.right - 66, 316, 66, 30), &format!("{value}{unit}"), 13, f.s.highlight);
        let active = f.hot == A::DockEditor(id) || b.press.is_some_and(|p| p.id == id);
        let w = (value - min) * r.w() / (max - min);
        c.fill(rect(r.x, r.y + 10, r.w(), 4), 2, f.s.stroke);
        c.fill(rect(r.x, r.y + 10, w, 4), 2, f.s.accent);
        let thumb = rect(r.x + w - 8, r.y + 4, 16, 16);
        if active {
            c.fill(thumb.inset(-4), 12, f.s.soft);
        }
        c.fill(thumb, 8, f.s.accent);
        c.fill(thumb.inset(5), 3, 0xffffff);
        f.hits.push((r.inset(-6), A::DockEditor(id)));
    }
    for (x, label, id, active) in [
        (237, "快捷设置", QUICK, !d.flag("HideQuickSettings")),
        (451, "系统托盘", TRAY, !d.flag("HideSystemTray")),
        (680, "图标倒影", REFLECT, d.flag("ShowReflection")),
    ] {
        c.bold(rect(x, 384, 150, 36), label, 14, f.s.text);
        f.switch(x + 152, 391, A::DockEditor(id), active);
    }
    c.fill(rect(234, 433, 700, 1), 0, f.s.stroke);
    c.text(
        rect(237, 445, 548, 39),
        "可在「动画效果」中调整悬停样式、倒影强度和窗口动画时长。",
        13,
        f.s.muted,
    );
    f.button(rect(806, 447, 120, 35), A::DockEditor(RESET), "重置外观", false);
}
