//! Windows send messages recursively during focus changes and modal menus.
//! Keep the state on the owning thread, outside any window procedure.
use crate::{
    data::{Store, Value},
    draw::*,
    settings, tray,
    win::*,
    work::{self, ResultItem, Task, Worker},
};
use std::{
    cell::{Cell, RefCell},
    collections::{HashSet, VecDeque},
    path::{Path, PathBuf},
    rc::Rc,
    time::Instant,
};
#[path = "actions.rs"]
mod actions;
#[cfg(native_test)]
#[path = "../../tests/native_test.rs"]
pub mod check;
#[path = "preferences.rs"]
mod preferences;
#[path = "search.rs"]
mod search;
#[path = "surfaces.rs"]
mod surfaces;

const PANEL: usize = 0;
const PREFS: usize = 1;
const DOCK: usize = 2;
const ISLAND: usize = 3;
const BAR: usize = 4;
const PAGES: [(&str, u32); 7] = [
    ("软件管理", 0xe71d),
    ("面板与启动", 0xe8a9),
    ("灵动岛", 0xe7f4),
    ("Dock", 0xe7f8),
    ("外观", 0xe790),
    ("鼠标美化", 0xe962),
    ("关于", 0xe946),
];

#[derive(Copy, Clone, PartialEq, Debug, Default)]
pub(crate) enum Action {
    #[default]
    None,
    Close,
    Panel,
    Settings,
    Quit,
    Save,
    Hide,
    Page(usize),
    Add,
    Scan,
    Import,
    Toggle(&'static str),
    Select(&'static str, i32),
    Wallpaper(usize),
    Group(usize),
    Letter(i32),
    Entry(usize),
    Pin(usize),
    Task(usize),
    More,
    Menu,
    EditGroup,
    EditGroupMove,
    EditName,
    Remove,
    TogglePin,
    Submit,
    Cancel,
    Todo(usize),
    NewTodo,
    Clear,
}
use Action as A;
type Hits = Vec<(Rect, Action)>;
thread_local! {
    static EVENTS:RefCell<VecDeque<Msg>>=const{RefCell::new(VecDeque::new())};
    static SHELL:Cell<u32>=const{Cell::new(0)};
    static DARK_EDITOR:Cell<H>=const{Cell::new(0)};
}
unsafe extern "system" fn procedure(hwnd: H, id: u32, w: usize, l: H) -> H {
    match id {
        0x14 => return 1,
        0x4a => return search::copy(hwnd, l),
        code if search::message(code) => {}
        0x133 if DARK_EDITOR.get() == hwnd => {
            let dc = w as H;
            let bg = bgr(0x1c293a);
            SetTextColor(dc, bgr(0xf2f6ff));
            SetBkColor(dc, bg);
            SetDCBrushColor(dc, bg);
            return GetStockObject(18);
        }
        0x0f => {
            ValidateRect(hwnd, 0);
        }
        0x10
        | 0x7e
        | 0x111
        | 0x113
        | 0x200
        | 0x201
        | 0x202
        | 0x205
        | 0x20a
        | 0x233
        | 0x312
        | 0x8119
        | work::READY => {}
        _ if id >= 0xc000 && SHELL.get() == id => {}
        _ => return DefWindowProcW(hwnd, id, w, l),
    }
    EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        if matches!(id, 0x200 | 0x0f | work::READY) && q.back().is_some_and(|m| m.hwnd == hwnd && m.id == id)
        {
            q.pop_back();
        }
        q.push_back(Msg { hwnd, id, w, l, ..Msg::default() });
    });
    0
}

pub(crate) struct App {
    pub(crate) windows: [H; 5],
    controls: [H; 4],
    tray: H,
    wake: H,
    testing: bool,
    running: bool,
    hot: i32,
    fonts: Rc<Fonts>,
    dpi: f32,
    logo: H,
    wall: Backdrop,
    gallery: Gallery,
    dark: bool,
    pub(crate) root: Value,
    store: Store,
    backup: Option<Value>,
    worker: Worker,
    pub(crate) hits: [Hits; 5],
    hover: [Action; 5],
    drag: Option<(usize, Action, Point)>,
    group: usize,
    groups: Vec<String>,
    letter: i32,
    query: String,
    view: Vec<usize>,
    offset: usize,
    focus: usize,
    page: usize,
    selected: Option<usize>,
    prompt: Action,
    status: String,
    generation: u64,
    scanning: bool,
    tasks: Vec<Task>,
    waiting: bool,
    expanded: bool,
    last_inside: Instant,
    minute: u16,
    tick: usize,
    alongside: bool,
    attention: HashSet<H>,
    index: search::Index,
}
fn time() -> Time {
    let mut t = Time::default();
    unsafe {
        GetLocalTime(&mut t);
    }
    t
}
fn name(group: &str) -> &str {
    if group.is_empty() {
        "未分类"
    } else {
        group
    }
}
fn option<'a>(cfg: &'a Value, key: &str) -> &'a Value {
    match key {
        "DarkSettings" | "Opacity" | "Fit" | "LabelSize" => cfg.get("Appearance"),
        "HideOpenApps" | "Scale" | "DisableMagnification" => cfg.get("Dock"),
        _ => cfg,
    }
}
fn change<'a>(root: &'a mut Value, key: &str) -> &'a mut Value {
    match key {
        "DarkSettings" | "Opacity" | "Fit" | "LabelSize" => root.options().field("Appearance"),
        "HideOpenApps" | "Scale" | "DisableMagnification" => root.options().field("Dock"),
        _ => root.options(),
    }
}
impl App {
    pub(crate) fn open(base: &Path, wake: H, testing: bool) -> Result<Self, String> {
        let (store, root) = Store::open(base).map_err(|e| e.to_string())?;
        let (mut windows, mut controls) = ([0; 5], [0; 4]);
        let logo;
        unsafe {
            let module = GetModuleHandleW(std::ptr::null());
            logo = LoadIconW(module, 32512);
            let class = wide("Qige.Rust.Preview");
            let def = Class {
                style: 0,
                proc: procedure,
                class_bytes: 0,
                window_bytes: 0,
                instance: module,
                icon: logo,
                cursor: LoadCursorW(0, 32512),
                background: 0,
                menu: std::ptr::null(),
                name: class.as_ptr(),
            };
            if RegisterClassW(&def) == 0 {
                return Err("无法注册窗口类".into());
            }
            for (i, title) in
                ["启格 · Rust 预览版", "启格设置 · Rust 预览版", "启格 Dock", "启格灵动岛", "启格顶栏"]
                    .iter()
                    .enumerate()
            {
                windows[i] = CreateWindowExW(
                    if i >= DOCK { 0x08000088 } else { 0x40000 },
                    class.as_ptr(),
                    wide(title).as_ptr(),
                    0x82000000,
                    0,
                    0,
                    1,
                    1,
                    0,
                    0,
                    module,
                    0,
                );
                if windows[i] == 0 {
                    return Err(format!("无法创建窗口 {title}"));
                }
                if i <= PREFS {
                    DragAcceptFiles(windows[i], 1);
                }
            }
            for (i, h) in controls.iter_mut().enumerate() {
                *h = CreateWindowExW(
                    0,
                    wide("EDIT").as_ptr(),
                    wide("").as_ptr(),
                    0x40010080,
                    0,
                    0,
                    1,
                    1,
                    windows[i.min(PREFS)],
                    (100 + i) as H,
                    module,
                    0,
                );
                if *h == 0 {
                    return Err("无法创建输入框".into());
                }
                SendMessageW(*h, 0xc5, if i == 3 { 128 } else { 512 }, 0);
                let hint = wide(["搜索软件", "搜索设置", "搜索软件、分组或路径", "请输入内容"][i]);
                SendMessageW(*h, 0x1501, 1, hint.as_ptr() as H);
            }
        }
        let mut app = App {
            windows,
            controls,
            wake,
            testing,
            tray: 0,
            running: true,
            hot: 0,
            fonts: Rc::default(),
            dpi: 1.,
            logo,
            wall: Backdrop::default(),
            gallery: Gallery::default(),
            dark: unsafe { settings::qige_dark_apps() != 0 },
            root,
            store,
            backup: None,
            worker: Worker::new(windows[PANEL]),
            hits: Default::default(),
            hover: [A::None; 5],
            drag: None,
            group: 0,
            groups: vec![],
            letter: 0,
            query: String::new(),
            view: vec![],
            offset: 0,
            focus: 0,
            page: 0,
            selected: None,
            prompt: A::None,
            status: String::new(),
            generation: 0,
            scanning: false,
            tasks: vec![],
            waiting: false,
            expanded: false,
            last_inside: Instant::now(),
            minute: 61,
            tick: 0,
            alongside: !testing && alongside(),
            attention: HashSet::new(),
            index: Default::default(),
        };
        app.rebuild();
        app.layout();
        if !testing {
            unsafe {
                let event = RegisterWindowMessageW(wide("SHELLHOOK").as_ptr());
                if event != 0 && RegisterShellHookWindow(windows[0]) != 0 {
                    SHELL.set(event);
                }
                app.tray = tray::qige_tray_open(windows[0]);
                app.hotkey();
                if SetTimer(windows[0], 1, 200, 0) == 0 {
                    return Err("无法启动窗口计时器".into());
                }
            }
        }
        Ok(app)
    }
    fn hotkey(&mut self) -> bool {
        let key = self.root.cfg().num("RustHotkey", 81);
        if self.testing || self.hot == key {
            return true;
        }
        unsafe {
            if self.hot != 0 {
                UnregisterHotKey(self.windows[PANEL], 1);
            }
            if (65..=90).contains(&key) && RegisterHotKey(self.windows[PANEL], 1, 0x4003, key as u32) != 0 {
                self.hot = key;
                return true;
            }
            if self.hot != 0 && RegisterHotKey(self.windows[PANEL], 1, 0x4003, self.hot as u32) == 0 {
                self.hot = 0;
            }
            false
        }
    }
    fn show_panel(&mut self) {
        if self.backup.is_some() {
            show(self.windows[PREFS], !self.testing);
            return;
        }
        self.layout();
        show(self.windows[PANEL], !self.testing);
        if !self.testing {
            unsafe {
                SetFocus(self.controls[0]);
            }
        }
    }
    fn hide_panel(&mut self) {
        hide(self.windows[PANEL]);
        self.wall.clear();
        if !self.query.is_empty() {
            set_text(self.controls[0], "");
            self.query.clear();
            self.filter();
        }
        self.worker.clear_images();
    }
    fn toggle_panel(&mut self) {
        if visible(self.windows[PANEL]) {
            self.hide_panel();
        } else {
            self.show_panel();
        }
    }
    fn settings(&mut self, page: usize) {
        if self.backup.is_none() {
            self.hide_panel();
            self.backup = Some(self.root.clone());
            if self.group != 0 || self.letter != 0 {
                self.group = 0;
                self.letter = 0;
                self.filter();
            } else {
                self.offset = 0;
                self.focus = 0;
                self.selected = None;
            }
            self.status.clear();
        }
        self.page = page;
        self.prompt = A::None;
        self.inputs();
        show(self.windows[PREFS], !self.testing);
    }
    fn finish(&mut self, save: bool) {
        if save {
            if self
                .backup
                .as_ref()
                .is_some_and(|b| b.cfg().num("RustHotkey", 81) != self.root.cfg().num("RustHotkey", 81))
                && !self.hotkey()
            {
                self.status = "快捷键已被占用，请在「面板与启动」中更换。".into();
                redraw(self.windows[PREFS]);
                return;
            }
            if !self.persist() {
                return;
            }
        }
        if let Some(backup) = self.backup.take() {
            if !save {
                self.root = backup;
            }
        }
        self.generation += 1;
        self.scanning = false;
        self.hotkey();
        hide(self.windows[PREFS]);
        self.query.clear();
        self.selected = None;
        self.prompt = A::None;
        set_text(self.controls[1], "");
        set_text(self.controls[2], "");
        self.rebuild();
        self.layout();
        self.worker.clear_images();
    }
    fn persist(&self) -> bool {
        if let Err(e) = self.store.save(&self.root) {
            if !self.testing {
                tip(self.windows[self.backup.is_some() as usize], &format!("无法保存预览版收纳库\n{e}"));
            }
            return false;
        }
        true
    }
    fn changed(&mut self) {
        self.rebuild();
        self.layout();
        if self.backup.is_none() {
            self.persist();
        }
    }
    fn filter(&mut self) {
        self.index.reset(
            self.backup.is_none()
                && self.root.cfg().flag("SearchEntireIndex")
                && self.group == 0
                && self.letter == 0
                && !self.query.trim().is_empty(),
        );
        let group = if self.group == 0 { None } else { self.groups.get(self.group - 1).map(String::as_str) };
        self.view = self.root.matches(&self.query, group, self.letter);
        self.offset = 0;
        self.focus = 0;
        self.selected = None;
        redraw(self.windows[self.backup.is_some() as usize]);
    }
    fn rebuild(&mut self) {
        self.groups = self.root.groups();
        if self.group > self.groups.len() {
            self.group = 0;
        }
        self.filter();
    }
    fn inputs(&self) {
        DARK_EDITOR.set(if self.dark_mode() { self.windows[PREFS] } else { 0 });
        let zoom = self.dpi;
        let edits =
            [rect(56, 14, 256, 22), rect(29, 65, 135, 22), rect(262, 211, 253, 22), rect(243, 561, 424, 25)];
        for (i, r) in edits.into_iter().enumerate() {
            let h = self.controls[i];
            let b = r.scaled(zoom);
            let on = match i {
                0 => true,
                1 => true,
                2 => self.page == 0,
                _ => self.prompt != A::None,
            };
            unsafe {
                SendMessageW(h, 0x30, self.fonts.get(scale(14, zoom), 400) as usize, 1);
                SetWindowPos(h, 0, b.x, b.y, b.w(), b.h(), 0x14);
                ShowWindow(h, if on { 4 } else { 0 });
            }
        }
    }
    fn layout(&mut self) {
        let area = workarea();
        self.dpi = (unsafe { GetDpiForSystem() } as f32 / 96.)
            .min((area.w() - 16) as f32 / 980.)
            .min((area.h() - 16) as f32 / 690.)
            .max(0.45);
        let zoom = self.dpi;
        let px = |n| scale(n, zoom);
        let width = scale(area.w(), 1. / zoom);
        let center =
            |w, h| rect(area.x + (area.w() - px(w)) / 2, area.y + (area.h() - px(h)) / 2, px(w), px(h));
        position(self.windows[PANEL], center(1180.min(width - 16), 686), px(22), false);
        position(self.windows[PREFS], center(974, 674), px(16), false);
        let cfg = self.root.cfg();
        let dock_width = self.dock_width(width);
        let dock_height = self.pitch() + 22;
        let dock = rect(
            area.x + (area.w() - px(dock_width)) / 2,
            area.bottom - px(dock_height + if self.alongside { 94 } else { 6 }),
            px(dock_width),
            px(dock_height),
        );
        let top = cfg.flag("ShowTopBar");
        let top_y = area.y + px(if self.alongside { 48 } else { 0 });
        let bar = rect(area.x, top_y, area.w(), px(34));
        let (iw, ih) = if self.expanded { (380, 222) } else { (196, 36) };
        let island =
            rect(area.x + (area.w() - px(iw)) / 2, top_y + px(if top { 38 } else { 3 }), px(iw), px(ih));
        for (index, b, r, on) in [
            (DOCK, dock, 19, !cfg.flag("HideDock")),
            (ISLAND, island, 18, !cfg.flag("HideIsland")),
            (BAR, bar, 15, top),
        ] {
            let h = self.windows[index];
            if on {
                position(h, b, px(r), true);
                if !visible(h) {
                    show(h, false);
                } else {
                    redraw(h);
                }
            } else if visible(h) {
                hide(h);
            }
        }
        self.inputs();
        for &h in &self.windows[..2] {
            if visible(h) {
                redraw(h);
            }
        }
    }
    pub(crate) fn paint(&mut self, i: usize) {
        let h = self.windows[i];
        if !visible(h) {
            return;
        }
        let fonts = self.fonts.clone();
        let Some(c) = Canvas::new(h, self.dpi, &fonts) else { return };
        let mut hits = Vec::with_capacity(64);
        match i {
            PANEL => self.panel(&c, &mut hits),
            PREFS => self.preferences(&c, &mut hits),
            DOCK => self.dock(&c, &mut hits),
            ISLAND => self.island(&c, &mut hits),
            BAR => self.bar(&c, &mut hits),
            _ => {}
        }
        self.hits[i] = hits;
    }
    fn results(&mut self) {
        if self.gallery.collect() {
            redraw(self.windows[PREFS]);
        }
        if self.wall.finished() {
            redraw(self.windows[PANEL]);
        }
        let mut icons = false;
        while let Ok(item) = self.worker.rx.try_recv() {
            match item {
                ResultItem::Loaded(path, icon, link) => {
                    let pinned = link.is_some() && self.pin(&path);
                    self.worker.accept(path, icon, link);
                    icons = true;
                    if pinned {
                        self.layout();
                    }
                }
                ResultItem::Scanned(id, items) if id == self.generation => {
                    self.scanning = false;
                    let n = self.root.add(items);
                    self.status = format!("新增 {n} 项");
                    self.changed();
                }
                ResultItem::Failed(path) if !self.testing => {
                    tip(self.windows[0], &format!("无法打开\n{path}"))
                }
                ResultItem::Running(list) => {
                    self.waiting = false;
                    if self.tasks != list && self.drag.is_none() {
                        self.attention.retain(|h| list.iter().any(|t| t.windows.contains(h)));
                        self.tasks = list;
                        self.hits[DOCK].clear();
                        self.hits[BAR].clear();
                        self.layout();
                    }
                }
                _ => {}
            }
        }
        if icons {
            for &h in &self.windows {
                if visible(h) {
                    redraw(h);
                }
            }
        }
    }
    fn expand(&mut self, inside: bool) {
        if inside {
            self.last_inside = Instant::now();
        }
        let target = inside || self.expanded && self.last_inside.elapsed().as_millis() < 340;
        if self.expanded != target {
            self.expanded = target;
            self.layout();
        }
    }
    fn timer(&mut self) {
        if self.gallery.collect() {
            redraw(self.windows[PREFS]);
        }
        self.index_tick();
        if self.wall.finished() {
            redraw(self.windows[PANEL]);
        }
        if self.wake != 0 && unsafe { WaitForSingleObject(self.wake, 0) } == 0 {
            self.toggle_panel();
        }
        let p = cursor();
        for (i, &h) in self.windows.iter().enumerate() {
            if self.hover[i] != A::None && !bounds(h).inside(p) {
                self.hover[i] = A::None;
                redraw(h);
            }
        }
        let island = self.windows[ISLAND];
        self.expand(visible(island) && bounds(island).inside(p));
        let minute = time().minute;
        if minute != self.minute {
            self.minute = minute;
            redraw(island);
            redraw(self.windows[BAR]);
        }
        if self.tick % 20 == 0 && !self.testing {
            let next = alongside();
            if next != self.alongside {
                self.alongside = next;
                self.layout();
            }
        }
        if self.tick % 10 == 0
            && !self.waiting
            && !self.testing
            && (visible(self.windows[DOCK]) || self.on_bar())
        {
            self.waiting = true;
            self.worker.refresh();
        }
        self.tick = self.tick.wrapping_add(1);
    }
    fn hit(&self, i: usize, p: Point) -> Action {
        self.hits[i].iter().rev().find(|(b, _)| b.inside(p)).map(|v| v.1).unwrap_or_default()
    }
    fn dispatch(&mut self, m: Msg) {
        let Some(i) = self.windows.iter().position(|&h| h == m.hwnd) else { return };
        let p = Point {
            x: scale(m.l as i16 as i32, 1. / self.dpi),
            y: scale((m.l >> 16) as i16 as i32, 1. / self.dpi),
        };
        match m.id {
            0x0f => self.paint(i),
            code if search::message(code) => self.index_reply(code, m.w as u32),
            id if id >= 0xc000 && id == SHELL.get() => {
                let changed = match m.w {
                    0x8006 if self.tasks.iter().any(|t| t.windows.contains(&m.l)) => {
                        self.attention.insert(m.l)
                    }
                    2 | 4 | 0x8004 => self.attention.remove(&m.l),
                    _ => false,
                };
                if changed {
                    redraw(self.windows[BAR]);
                    redraw(self.windows[DOCK]);
                }
            }
            0x10 => self.action(i, A::Close),
            0x7e => self.layout(),
            0x113 => self.timer(),
            0x312 => self.toggle_panel(),
            0x8119 if self.tray != 0 && self.tray == m.l => match m.w {
                1 => self.show_panel(),
                2 => self.settings(0),
                3 => self.running = false,
                4 => self.toggle_panel(),
                _ => {}
            },
            work::READY => self.results(),
            0x111 if m.w >> 16 == 0x300 => {
                if m.l == self.controls[1] && self.backup.is_some() {
                    let q = title(m.l).to_lowercase();
                    if !q.is_empty() {
                        for (page, terms) in [
                            "软件管理分组添加扫描",
                            "面板与启动快捷键顶栏",
                            "灵动岛待办",
                            "dock固定运行软件",
                            "外观壁纸颜色透明度",
                            "鼠标美化",
                            "关于版本",
                        ]
                        .iter()
                        .enumerate()
                        {
                            if terms.contains(&q) {
                                self.settings(page);
                                break;
                            }
                        }
                    }
                } else if (m.l == self.controls[0] && self.backup.is_none())
                    || (m.l == self.controls[2] && self.backup.is_some())
                {
                    let q = title(m.l);
                    if q != self.query {
                        self.query = q;
                        self.filter();
                    }
                }
            }
            0x233 => self.scan(drop_paths(m.w as H).into_iter().map(PathBuf::from).collect(), false),
            0x200 => {
                let a = self.hit(i, p);
                if self.hover[i] != a {
                    self.hover[i] = a;
                    redraw(m.hwnd);
                }
                if !self.testing && a != A::None && !self.root.cfg().flag("DisableHand") {
                    unsafe {
                        SetCursor(LoadCursorW(0, 32649));
                    }
                }
                if i == ISLAND && !self.expanded {
                    self.expand(true);
                }
            }
            0x201 => {
                self.drag = Some((i, self.hit(i, p), p));
                if !self.testing {
                    unsafe {
                        SetCapture(m.hwnd);
                    }
                }
            }
            0x202 => {
                if !self.testing {
                    unsafe {
                        ReleaseCapture();
                    }
                }
                if let Some((index, from, start)) = self.drag.take() {
                    if index != i {
                        return;
                    }
                    let to = self.hit(i, p);
                    if (p.x - start.x).abs() + (p.y - start.y).abs() > 6
                        && matches!(from, A::Pin(_) | A::Task(_) | A::Entry(_))
                    {
                        self.reorder(i, from, to, p);
                    } else if from == to {
                        self.action(i, to);
                    }
                }
            }
            0x205 => self.context(i, self.hit(i, p)),
            0x20a if i <= PREFS => {
                let direction = if (m.w >> 16) as i16 > 0 { -1 } else { 1 };
                self.scroll(i, direction);
            }
            _ => {}
        }
    }
    fn drain(&mut self) {
        while let Some(m) = EVENTS.with(|q| q.borrow_mut().pop_front()) {
            self.dispatch(m);
        }
    }
    fn pump(&mut self) {
        self.show_panel();
        let mut m = Msg::default();
        while self.running && unsafe { GetMessageW(&mut m, 0, 0, 0) } > 0 {
            if m.id == 0x100 && self.key(m.w as i32) {
                self.drain();
                continue;
            }
            unsafe {
                TranslateMessage(&m);
                DispatchMessageW(&m);
            }
            self.drain();
        }
    }
}
impl Drop for App {
    fn drop(&mut self) {
        unsafe {
            if SHELL.replace(0) != 0 {
                DeregisterShellHookWindow(self.windows[PANEL]);
            }
            if self.tray != 0 {
                tray::qige_tray_close(self.tray);
            }
            if self.hot != 0 {
                UnregisterHotKey(self.windows[0], 1);
            }
            KillTimer(self.windows[0], 1);
            for &h in self.windows.iter().rev() {
                DestroyWindow(h);
            }
        }
    }
}
#[cfg(not(native_test))]
pub(crate) fn run() -> i32 {
    use crate::launcher;
    let mut wake = std::ptr::null_mut();
    unsafe {
        SetProcessDpiAwarenessContext(-4);
        match launcher::qige_start(wide("Local\\Qige.Rust.Preview.v1").as_ptr(), 0, &mut wake) {
            0 => return 0,
            1 => {}
            _ => return 1,
        }
        let com = CoInitializeEx(0, 2) >= 0;
        let result = (|| {
            let base = std::env::var_os("LOCALAPPDATA").ok_or("缺少本地应用数据目录")?;
            let _graphics = Engine::new().ok_or("无法初始化绘图引擎")?;
            let mut app = App::open(Path::new(&base), wake as H, false)?;
            app.pump();
            Ok::<(), String>(())
        })();
        if let Err(e) = &result {
            tip(0, e);
        }
        if com {
            CoUninitialize();
        }
        CloseHandle(wake as H);
        result.is_err() as i32
    }
}
