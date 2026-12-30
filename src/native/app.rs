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
#[path = "animation.rs"]
mod animation;
#[cfg(native_test)]
#[path = "../../tests/native_test.rs"]
pub mod check;
#[path = "cursors.rs"]
mod cursors;
#[path = "deflate.rs"]
mod deflate;
#[path = "effects.rs"]
mod effects;
#[path = "inbox.rs"]
mod inbox;
#[path = "indicators.rs"]
mod indicators;
#[path = "island.rs"]
mod island;
#[path = "media.rs"]
mod media;
#[path = "pet.rs"]
mod pet;
#[path = "phone.rs"]
mod phone;
#[path = "preferences.rs"]
mod preferences;
#[path = "removable.rs"]
mod removable;
#[path = "search.rs"]
mod search;
#[path = "surfaces.rs"]
mod surfaces;
#[path = "taskbar.rs"]
mod taskbar;
#[path = "widgets.rs"]
mod widgets;

const PANEL: usize = 0;
const PREFS: usize = 1;
const DOCK: usize = 2;
const ISLAND: usize = 3;
const BAR: usize = 4;
const INBOX: usize = 5;
const PHONE: usize = 6;
const PET: usize = 7;
const WIDGETS: usize = 8;
const STATUS: usize = 9;
const WINDOW_COUNT: usize = 10;
const TITLES: [&str; WINDOW_COUNT] = [
    "启格 · Rust 预览版",
    "启格设置 · Rust 预览版",
    "启格 Dock",
    "启格灵动岛",
    "启格顶栏",
    "启格消息中心",
    "启格 · 手机互联",
    "启格桌宠",
    "启格 · 天气、新闻与日历",
    "启格 · 系统状态",
];
const PAGES: [(&str, u32); 8] = [
    ("软件管理", 0xe71d),
    ("面板与启动", 0xe8a9),
    ("灵动岛", 0xe7f4),
    ("Dock", 0xe7f8),
    ("外观", 0xe790),
    ("鼠标美化", 0xe962),
    ("关于", 0xe946),
    ("顶栏显示", 0xe8c4),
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
    Island(usize),
    Indicator(i32),
    BarItem(i32),
    Media(usize),
    Drive(usize),
    Inbox(usize),
    Phone(usize),
    Pet(usize),
    Widget(usize),
    Cursor(usize),
    Update,
    CancelUpdate,
    IslandTab(usize),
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
    if id == 0x219 {
        phone::device_event(w, l);
    }
    match id {
        0x14 => return 1,
        0x4a => return search::copy(hwnd, l),
        code if search::message(code) => {}
        0x133 if DARK_EDITOR.get() == hwnd || phone::dark_editor(hwnd) => {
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
        | animation::NOTIFY
        | 0x1a
        | 0x31a
        | 0x31e
        | 0x7e
        | 0x111
        | 0x113
        | 0x200
        | 0x201
        | 0x202
        | 0x203
        | 0x205
        | 0x207
        | 0x208
        | 0x209
        | 0x215
        | 0x219
        | 0x2a3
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
    pub(crate) windows: [H; WINDOW_COUNT],
    inbox: inbox::Inbox,
    island: island::Island,
    indicators: indicators::Indicators,
    media: media::Media,
    effects: effects::Effects,
    removable: removable::Drives,
    phone: phone::Phone,
    widgets: widgets::Widgets,
    cursors: cursors::Cursors,
    pet: pet::Pet,
    animation: animation::Animation,
    taskbar: taskbar::Taskbar,
    updates: crate::update::Service,
    island_tab: usize,
    todo_start: usize,
    controls: [H; 4],
    input_scale: Cell<f32>,
    input_visible: Cell<u8>,
    tray: H,
    wake: H,
    testing: bool,
    running: bool,
    hot: i32,
    fonts: Rc<Fonts>,
    dpi: f32,
    screen: Rect,
    logo: H,
    wall: Backdrop,
    gallery: Gallery,
    dark: bool,
    pub(crate) root: Value,
    store: Store,
    backup: Option<Value>,
    worker: Worker,
    pub(crate) hits: [Hits; WINDOW_COUNT],
    hover: [Action; WINDOW_COUNT],
    drag: Option<(usize, Action, Point)>,
    bar_click: Option<(Action, String)>,
    bar_middle: Option<(Action, String)>,

    group: usize,
    groups: Vec<String>,
    initials: Vec<u8>,
    alphabet: [bool; 28],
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
    tasks_dirty: bool,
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
        let (mut windows, mut controls) = ([0; WINDOW_COUNT], [0; 4]);
        let logo;
        unsafe {
            let module = GetModuleHandleW(std::ptr::null());
            logo = LoadIconW(module, 32512);
            let class = wide("Qige.Rust.Preview");
            let def = Class {
                style: 8, // CS_DBLCLKS, using Windows' configured click timing and distance.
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
            for (i, title) in TITLES.iter().enumerate() {
                if matches!(i, PHONE | INBOX | WIDGETS | BAR | PET | STATUS) {
                    continue;
                }
                windows[i] = CreateWindowExW(
                    if matches!(i, DOCK | ISLAND | BAR | PET) { 0x08000088 } else { 0x40000 },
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
                if i <= PREFS || i == ISLAND {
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
            input_scale: Cell::new(0.),
            input_visible: Cell::new(0),
            wake,
            testing,
            tray: 0,
            running: true,
            hot: 0,
            fonts: Rc::default(),
            dpi: 1.,
            screen: Rect::default(),
            logo,
            wall: Backdrop::default(),
            gallery: Gallery::default(),
            dark: unsafe { settings::qige_dark_apps() != 0 },
            root,
            store,
            backup: None,
            worker: Worker::new(windows[PANEL]),
            hits: Default::default(),
            hover: [A::None; WINDOW_COUNT],
            inbox: Default::default(),
            island: Default::default(),
            indicators: Default::default(),
            media: Default::default(),
            effects: Default::default(),
            removable: Default::default(),
            phone: Default::default(),
            widgets: Default::default(),
            cursors: Default::default(),
            pet: Default::default(),
            animation: Default::default(),
            taskbar: Default::default(),
            updates: Default::default(),
            island_tab: 0,
            todo_start: 0,
            drag: None,
            bar_click: None,
            bar_middle: None,

            group: 0,
            groups: vec![],
            initials: Vec::new(),
            alphabet: [false; 28],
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
            tasks_dirty: true,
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
        if workarea() != self.screen {
            self.layout();
        }
        show(self.windows[PANEL], !self.testing);
        self.animate_panel();
        if !self.testing {
            unsafe {
                SetFocus(self.controls[0]);
            }
        }
    }
    fn hide_panel(&mut self) {
        self.dismiss_panel();
        self.worker.clear_images();
    }
    fn dismiss_panel(&mut self) {
        hide(self.windows[PANEL]);
        self.wall.clear();
        if !self.query.is_empty() {
            set_text(self.controls[0], "");
            self.query.clear();
            self.filter();
        }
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
            self.dismiss_panel();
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
            // Keep only the rows that are also visible in the default
            // settings page. Avoid decoding these icons twice on transition.
            let apps = self.root.apps();
            self.worker.retain_images(|path| {
                self.view.iter().take(5).any(|&i| apps.get(i).is_some_and(|a| a.text("Target") == path))
            });
        }
        if self.page == 5 && page != 5 {
            self.cursor_close();
        }
        self.page = page;
        self.prompt = A::None;
        self.inputs();
        show(self.windows[PREFS], !self.testing);
    }
    fn finish(&mut self, save: bool) {
        let refresh_order = self
            .backup
            .as_ref()
            .is_some_and(|b| b.cfg().flag("CustomTileOrder") != self.root.cfg().flag("CustomTileOrder"));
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
        self.reset_widget();
        let mut rebuild = false;
        if let Some(backup) = self.backup.take() {
            let same = |key: &str| match (backup.get(key), self.root.get(key)) {
                (Value::Nil, Value::Nil) => true,
                (Value::Array(a), Value::Array(b)) => std::sync::Arc::ptr_eq(a, b),
                _ => false,
            };
            // Saved edits are already reflected in view. A cancelled rename,
            // move or group edit restores a different shared library.
            rebuild = !save && (!same("Entries") || !same("CategoryOrder"));
            if !save {
                self.root = backup;
            }
        }
        self.generation += 1;
        self.scanning = false;
        self.hotkey();
        hide(self.windows[PREFS]);
        self.cursor_close();
        let filtered = !self.query.is_empty() || self.group != 0 || self.letter != 0;
        self.group = 0;
        self.letter = 0;
        self.query.clear();
        self.selected = None;
        self.prompt = A::None;
        set_text(self.controls[1], "");
        set_text(self.controls[2], "");
        if rebuild {
            self.rebuild();
        } else if filtered || refresh_order {
            self.filter();
        } else {
            self.focus = 0;
            self.offset = 0;
        }

        self.layout();
        self.taskbar_tick();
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
        self.view = self.root.matches(&self.query, group, self.letter, &self.initials);
        self.offset = 0;
        self.focus = 0;
        self.selected = None;
        redraw(self.windows[self.backup.is_some() as usize]);
    }
    fn rebuild(&mut self) {
        self.effects.reset_icons();
        // A redraw must not walk the entire library or call WideCharToMultiByte
        // for every title. Keep one initial per entry and a constant-size mask.
        self.alphabet.fill(false);
        self.initials.clear();
        self.initials.reserve(self.root.apps().len());
        for app in self.root.apps() {
            let letter = crate::data::initial(app.text("Name")) as u8;
            self.initials.push(letter);
            self.alphabet[letter as usize] = true;
        }
        self.groups = self.root.groups();
        if self.group > self.groups.len() {
            self.group = 0;
        }
        self.filter();
    }
    fn inputs(&self) {
        let editor = if self.dark_mode() { self.windows[PREFS] } else { 0 };
        if DARK_EDITOR.replace(editor) != editor {
            for &h in &self.controls[1..] {
                redraw(h);
            }
        }
        let zoom = self.dpi;
        let resized = self.input_scale.replace(zoom) != zoom;
        let visible = 3 | if self.page == 0 { 4 } else { 0 } | if self.prompt != A::None { 8 } else { 0 };
        let changed = self.input_visible.replace(visible) ^ visible;
        if !resized && changed == 0 {
            return;
        }
        let edits =
            [rect(56, 14, 256, 22), rect(29, 65, 135, 22), rect(262, 211, 253, 22), rect(243, 561, 424, 25)];
        for (i, r) in edits.into_iter().enumerate() {
            let h = self.controls[i];
            let b = r.scaled(zoom);
            unsafe {
                if resized {
                    SendMessageW(h, 0x30, self.fonts.get(scale(14, zoom), 400) as usize, 1);
                    SetWindowPos(h, 0, b.x, b.y, b.w(), b.h(), 0x14);
                }
                if changed & (1 << i) != 0 {
                    ShowWindow(h, if visible & (1 << i) != 0 { 4 } else { 0 });
                }
            }
        }
    }
    fn ensure_window(&mut self, i: usize) -> bool {
        if self.windows[i] == 0 {
            self.windows[i] = unsafe {
                CreateWindowExW(
                    if matches!(i, BAR | PET) {
                        0x08000088
                    } else if i == STATUS {
                        0x88
                    } else {
                        0x40000
                    },
                    wide("Qige.Rust.Preview").as_ptr(),
                    wide(TITLES[i]).as_ptr(),
                    0x82000000,
                    0,
                    0,
                    1,
                    1,
                    0,
                    0,
                    GetModuleHandleW(std::ptr::null()),
                    0,
                )
            };
            if self.windows[i] == 0 {
                if !self.testing {
                    tip(self.windows[PANEL], &format!("无法创建窗口 {}", TITLES[i]));
                }
                return false;
            }
        }
        true
    }
    fn open_auxiliary(&mut self, i: usize) -> bool {
        if self.windows[i] == 0 {
            if !self.ensure_window(i) {
                return false;
            }
            self.layout();
        }
        if i == STATUS {
            self.place_status();
        }
        show(self.windows[i], !self.testing);
        true
    }
    fn place_status(&self) {
        let bar = bounds(self.windows[BAR]);
        let px = |x| scale(x, self.dpi);
        let from = self.hits[BAR]
            .iter()
            .find(|(_, a)| *a == self.hover[BAR])
            .map(|(b, _)| bar.x + px(b.x + b.w() / 2))
            .unwrap_or(bar.right);
        let x = (from - px(165)).clamp(bar.x, (bar.right - px(330)).max(bar.x));
        position(self.windows[STATUS], rect(x, bar.bottom + px(6), px(330), px(156)), px(16), true);
    }
    fn layout(&mut self) {
        if self.root.cfg().flag("ShowTopBar") {
            self.ensure_window(BAR);
        }
        if self.root.cfg().flag("RustPet") {
            self.ensure_window(PET);
        }
        let area = workarea();
        self.screen = area;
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
        position(self.windows[PHONE], center(620, 586), px(16), false);
        position(self.windows[INBOX], center(490, 608), px(20), false);
        position(self.windows[WIDGETS], center(540, 590), px(20), false);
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
        for (index, b, r, on) in [(DOCK, dock, 19, !cfg.flag("HideDock")), (BAR, bar, 15, top)] {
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
        if visible(self.windows[STATUS]) {
            if top {
                self.place_status();
            } else {
                hide(self.windows[STATUS]);
            }
        }
        self.inputs();
        self.arrange_island();
        self.sync_animation();
        for h in [
            self.windows[PANEL],
            self.windows[PREFS],
            self.windows[PHONE],
            self.windows[INBOX],
            self.windows[WIDGETS],
        ] {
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
        let Some(c) = Canvas::create(h, self.dpi, &fonts, matches!(i, PET | ISLAND)) else { return };
        let mut hits = std::mem::take(&mut self.hits[i]);
        hits.clear();
        match i {
            PANEL => self.panel(&c, &mut hits),
            PREFS => self.preferences(&c, &mut hits),
            DOCK => self.dock(&c, &mut hits),
            ISLAND => self.island(&c, &mut hits),
            BAR => self.bar(&c, &mut hits),
            STATUS => self.status_view(&c, &mut hits),
            INBOX => self.inbox_view(&c, &mut hits),
            PHONE => self.phone_view(&c, &mut hits),
            WIDGETS => self.widget_view(&c, &mut hits),
            PET => self.pet_view(&c, &mut hits),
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
        let mut list_icons = false;
        let mut pins_changed = false;
        while let Ok(item) = self.worker.rx.try_recv() {
            match item {
                ResultItem::Loaded(path, icon, link) => {
                    let pinned = link.is_some() && self.pin(&path);
                    if !list_icons && self.backup.is_some() && self.page == 0 {
                        let apps = self.root.apps();
                        list_icons = self
                            .view
                            .iter()
                            .skip(self.offset)
                            .take(5)
                            .any(|&i| apps.get(i).is_some_and(|a| a.text("Target") == path));
                    }
                    self.worker.accept(path, icon, link);
                    icons = true;
                    pins_changed |= pinned;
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
                    if self.drag.is_some() {
                        self.tasks_dirty = true;
                        continue;
                    }
                    if self.tasks != list {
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
        if pins_changed {
            self.layout();
        }
        if icons {
            // E.g. an icon from the previously visible panel should not
            // repaint a preferences form or restart the island renderer.
            for index in [DOCK, BAR, INBOX, PANEL] {
                let h = self.windows[index];
                if visible(h) {
                    redraw(h);
                }
            }
            if list_icons {
                redraw(self.windows[PREFS]);
            }
        }
    }
    fn expand(&mut self, inside: bool) {
        let inside = inside || self.island_editing() || self.pet.pressed() || self.drive_pending();
        if inside {
            self.last_inside = Instant::now();
        }
        let target = inside || self.expanded && self.last_inside.elapsed().as_millis() < 340;
        if self.expanded != target {
            if target && !self.island_editing() {
                self.reset_widget();
            }
            self.expanded = target;
            self.arrange_island();
            self.sync_animation();
            redraw(self.windows[ISLAND]);
        }
    }
    fn update_tick(&mut self) {
        if self.testing {
            return;
        }
        let prefs = self.backup.as_ref().unwrap_or(&self.root).cfg();
        let (changed, exit) = self.updates.poll(
            self.store.directory(),
            prefs.num("RustUpdateSource", 0),
            !prefs.flag("DisableRustUpdate"),
            prefs.flag("RustDownloadUpdates"),
        );
        if exit {
            self.running = false;
            return;
        }
        if changed {
            redraw(self.windows[INBOX]);
            redraw(self.windows[ISLAND]);
            redraw(self.windows[PREFS]);
        } else if self.updates.percent().is_some() && visible(self.windows[PREFS]) && self.page == 6 {
            redraw(self.windows[PREFS]);
        }
    }
    fn start_update(&mut self) {
        if self.testing || self.updates.busy() {
            return;
        }
        if self.updates.ready() {
            if self.phone_active() || self.scanning || self.drive_pending() || self.island_editing() {
                self.status = "请先结束投屏、扫描、文件传输或待办编辑，再安装更新。".into();
                redraw(self.windows[PREFS]);
                return;
            }
            if !self.persist() {
                return;
            }
            self.backup = Some(self.root.clone());
        }
        self.status.clear();
        self.updates.begin(self.store.directory(), self.root.cfg().num("RustUpdateSource", 0), false);
        redraw(self.windows[PREFS]);
    }
    fn timer(&mut self) {
        self.phone_tick();
        self.media_tick();
        self.indicator_tick();

        self.drive_tick();
        self.inbox_tick();
        self.widget_tick();
        self.update_tick();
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
        self.expand(visible(island) && self.island_contains(p));
        let minute = time().minute;
        if self.split_bar() && SHELL.get() == 0 && self.tick % 5 == 0 && visible(self.windows[BAR]) {
            redraw(self.windows[BAR]);
        }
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
        if self.tick % 5 == 0 {
            self.taskbar_tick();
        }
        // Coalesce bursts of shell events and defer changes until a drag ends.
        // Fall back to the short poll only when Windows refused the shell hook.
        let period = if SHELL.get() == 0 { 10 } else { 75 };
        if (self.tasks_dirty || self.tick % period == 0)
            && !self.waiting
            && self.drag.is_none()
            && !self.testing
            && (visible(self.windows[DOCK]) || self.on_bar() || visible(self.windows[INBOX]))
        {
            self.waiting = true;
            self.tasks_dirty = false;
            self.worker.refresh();
        }
        self.tick = self.tick.wrapping_add(1);
    }
    fn hit(&self, i: usize, p: Point) -> Action {
        self.hits[i].iter().rev().find(|(b, _)| b.inside(p)).map(|v| v.1).unwrap_or_default()
    }
    fn dispatch(&mut self, mut m: Msg) {
        let Some(i) = self.windows.iter().position(|&h| h == m.hwnd) else { return };
        let p = Point {
            x: scale(m.l as i16 as i32, 1. / self.dpi),
            y: scale((m.l >> 16) as i16 as i32, 1. / self.dpi),
        };
        if m.id == 0x203 {
            let hit = self.hit(i, p);
            if i == BAR && self.split_bar() && m.w & 12 == 0 && matches!(hit, A::Task(_) | A::Pin(_)) {
                let first = self.bar_click.take();
                if !self.updates.installing() && first.is_some() && first == self.bar_click_key(hit) {
                    self.action(i, hit);
                }
                return;
            }
            // A double-click replaces the second button-down in the shared window class.
            m.id = 0x201;
        }
        if matches!(m.id, 0x201 | 0x205 | 0x207 | 0x209) {
            self.bar_click = None;
            self.bar_middle = None;
        }
        if m.id == 0x201 && i != STATUS && i != BAR && visible(self.windows[STATUS]) {
            hide(self.windows[STATUS]);
        }
        if i == STATUS && self.status_pointer(i, m.id, p) {
            return;
        }
        if self.animate_event(i, &m, p) {
            return;
        }
        if self.updates.installing() && !matches!(m.id, 0x0f | 0x113 | work::READY) {
            return;
        }
        match m.id {
            0x0f => self.paint(i),
            code if search::message(code) => self.index_reply(code, m.w as u32),
            id if id >= 0xc000 && id == SHELL.get() => {
                if matches!(m.w, 1 | 2 | 4 | 0x8004 | 0x8006 | 13 | 14) {
                    self.tasks_dirty = true;
                }
                match m.w {
                    0x8006 => self.inbox_flash(m.l),
                    4 | 0x8004 => self.inbox_activate(m.l),
                    _ => {}
                }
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
                } else if self.split_bar() && matches!(m.w, 4 | 0x8004) {
                    redraw(self.windows[BAR]);
                }
            }
            0x10 => self.action(i, A::Close),
            0x7e => self.layout(),
            0x113 if i == PANEL && m.w == 1 => self.timer(),
            0x219 if i == PANEL => {
                self.phone_device_change(m.w);
                self.drive_changed();
            }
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
                            "面板与启动快捷键分区固定项",
                            "灵动岛待办消息中心通知微信会话定位桌宠手机互联usb投屏天气城市日历新闻音乐播放器停靠边缘布局与内容默认内容贴边隐藏u盘移动硬盘",
                            "dock固定运行软件接管系统任务栏全局窗口动画神灯悬停放大",
                            "外观壁纸颜色透明度在线壁纸哲风",
                            "鼠标美化",
                            "关于版本自动升级更新下载",
                            "顶栏显示时钟位置输入法网络音量声音电量电池cpu处理器内存性能日期时间",
                        ]
                        .iter()
                        .enumerate()
                        {
                            if terms.contains(&q) {
                                if page == 2 {
                                    self.island_tab = if "待办".contains(&q) {
                                        1
                                    } else if "停靠边缘布局与内容默认内容".contains(&q) {3
                                    } else if "桌宠".contains(&q) {
                                        2
                                    } else {
                                        0
                                    };
                                }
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
            0x233 if i == ISLAND => self.drive_drop(drop_paths(m.w as H)),
            0x233 => self.scan(drop_paths(m.w as H).into_iter().map(PathBuf::from).collect(), false),
            0x200 => {
                let a = self.hit(i, p);
                if self.hover[i] != a {
                    self.hover[i] = a;
                    redraw(m.hwnd);
                }
                let cursor =
                    if i == PREFS && self.page == 5 && !self.testing { self.cursor_preview() } else { 0 };
                if cursor != 0 {
                    unsafe {
                        SetCursor(cursor);
                    }
                } else if !self.testing && a != A::None && !self.root.cfg().flag("DisableHand") {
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
                        if i == BAR && self.split_bar() && matches!(to, A::Task(_) | A::Pin(_)) {
                            if m.w & 12 != 0 {
                                self.bar_modified_click(to, m.w);
                            } else {
                                self.bar_click = self.bar_click_key(to);
                            }
                        } else {
                            self.action(i, to);
                        }
                    }
                }
            }
            0x205 => self.context(i, self.hit(i, p)),
            0x207 | 0x209 if i == BAR && self.split_bar() => {
                self.bar_middle = self.bar_click_key(self.hit(i, p));
            }
            0x208 if i == BAR && self.split_bar() => {
                let hit = self.hit(i, p);
                let down = self.bar_middle.take();
                if down.is_some() && down == self.bar_click_key(hit) {
                    self.bar_modified_click(hit, 4);
                }
            }
            0x20a if i == ISLAND => self.island_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == INBOX => self.inbox_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == WIDGETS => self.widget_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == PREFS && self.page == 5 => {
                self.cursor_action(if (m.w >> 16) as i16 > 0 { 1 } else { 2 })
            }
            0x20a if i == PREFS && self.page == 2 && self.island_tab == 1 => {
                let count = self.root.cfg().get("IslandTodos").array().len();
                let step = if (m.w >> 16) as i16 > 0 { -1 } else { 1 };
                self.todo_start = self.todo_start.saturating_add_signed(step).min(count.saturating_sub(6));
                redraw(m.hwnd);
            }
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
            if m.id == 0x100 && m.w == 27 && m.hwnd == self.windows[STATUS] && m.hwnd != 0 {
                hide(m.hwnd);
                continue;
            }
            if self.island_key(&m) {
                self.drain();
                continue;
            }
            if m.id == 0x100 && (self.updates.installing() || self.key(m.w as i32)) {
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
        self.cancel_island_editor();
        self.stop_animation();
        self.taskbar.release();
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
                if h != 0 {
                    DestroyWindow(h);
                }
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
