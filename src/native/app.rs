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
#[path = "bar_layout.rs"]
mod bar_layout;
#[cfg(native_test)]
#[path = "../../tests/native_test.rs"]
pub mod check;
#[path = "cursors.rs"]
mod cursors;
#[path = "deflate.rs"]
mod deflate;
#[path = "dock_tools.rs"]
mod dock_tools;
#[path = "effects.rs"]
mod effects;
#[path = "hints.rs"]
mod hints;
#[path = "history_write.rs"]
mod history_write;
use history_write::HistoryWrite;
#[path = "inbox.rs"]
mod inbox;
#[path = "indicators.rs"]
mod indicators;
#[path = "launch_options.rs"]
mod launch_options;
#[path = "setting_search.rs"]
mod setting_search;
#[path = "window_preview.rs"]
mod window_preview;
use indicators::dock_quick;
#[path = "island.rs"]
mod island;
#[path = "media.rs"]
mod media;
#[path = "panel_frame.rs"]
mod panel_frame;
#[path = "panel_view.rs"]
mod panel_view;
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
const TOOLS: usize = 10;
const PREVIEW: usize = 11;
const WIFI_LIST: usize = 12;
const ENTRY: usize = 13;
const CARDS: usize = 14;
const WINDOW_COUNT: usize = 15;
const TITLES: [&str; WINDOW_COUNT] = [
    "启格 · 软件收纳",
    "启格设置",
    "启格 Dock",
    "启格灵动岛",
    "启格顶栏",
    "启格消息中心",
    "启格 · 手机互联",
    "启格桌宠",
    "启格 · 天气、新闻与日历",
    "启格 · 系统状态",
    "启格 · Dock 工具",
    "启格 · 窗口预览",
    "可用网络",
    "编辑软件",
    "启格消息提醒",
];
const PAGES: [(&str, u32); 7] = [
    ("软件管理", 0xe8a9),
    ("面板与启动", 0xe765),
    ("灵动岛", 0xe7f4),
    ("Dock", 0xeca5),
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
    DockTray,
    DockRunning,
    IslandCity,
    DockQuick,
    TrayItem(usize),
    DockTool(usize),
    DefaultGroup,
    Section(usize),
    EditSoftware,
    Login,
    CaptureShortcut,
    StartIndex,
    Instance,
    Find,
    SearchScope(bool),
    ScrollGroups(i32),
    SearchResult(usize),
    History(usize),
    Preview(usize),
    Network(usize),
    Appearance(usize),
    DockEditor(usize),
    Library(usize),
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
    Collect(usize),
    Turn(i32),
    Rail,
    Pin(usize),
    Task(usize),
    More,
    EditGroup,
    EditName,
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
    FoldNotice(usize),
    Phone(usize),
    Pet(usize),
    Widget(usize),
    Cursor(usize),
    Update,
    RefreshUpdate,
    ProjectHome,
    UpdateSource,
    CancelUpdate,
    DownloadUpdate,
    Clear,
}
use Action as A;
type Hits = Vec<(Rect, Action)>;
thread_local! {
    static EVENTS:RefCell<VecDeque<Msg>>=const{RefCell::new(VecDeque::new())};
    static SHELL:Cell<u32>=const{Cell::new(0)};
    static LIGHT_EDITOR:Cell<H>=const{Cell::new(0)};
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
        0x133 if LIGHT_EDITOR.get() == hwnd => {
            let dc = w as H;
            SetTextColor(dc, bgr(0x162c49));
            SetBkColor(dc, bgr(0xf8fafe));
            SetDCBrushColor(dc, bgr(0xf8fafe));
            return GetStockObject(18);
        }
        0x133 if DARK_EDITOR.get() == hwnd || phone::dark_editor(hwnd) => {
            let dc = w as H;
            let bg = bgr(if DARK_EDITOR.get() == hwnd { 0x152031 } else { 0x1c2839 });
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
        | 0x80af
        | 0x200
        | 0x201
        | 0x202
        | 0x203
        | 0x204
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

#[derive(Default)]
struct PanelIdle {
    presented: bool,
    release_at: Option<Instant>,
    trim_at: Option<Instant>,
    last_trim: Option<Instant>,
}
impl PanelIdle {
    fn cancel(&mut self) {
        self.release_at = None;
        self.trim_at = None;
    }
    fn arm(&mut self, now: Instant) {
        self.cancel();
        self.release_at = Some(now + std::time::Duration::from_secs(2));
    }
}
// Only full, read-only data pages belonging to one packaged asset. An
// adjacent page can contain a hot wallpaper or the start of another ZIP.
// Both the native build and the test harness target x86-64 Windows.
fn asset_pages(data: &'static [u8]) -> std::ops::Range<usize> {
    let base = data.as_ptr() as usize;
    base.next_multiple_of(4096)..(base + data.len()) / 4096 * 4096
}
// Initializing the UI apartment may load several DLLs. Do it on the owning
// thread while the independent library reader is already working. The field
// order keeps COM available through GDI+ shutdown, including error paths.
pub(crate) struct UiResources {
    _graphics: Engine,
    _apartment: UiApartment,
}
struct UiApartment(bool, std::marker::PhantomData<Rc<()>>);
impl Drop for UiApartment {
    fn drop(&mut self) {
        if self.0 {
            unsafe { CoUninitialize(); }
        }
    }
}

// A second launch signals an auto-reset event. Wait for it in the same
// queue as ordinary messages instead of sampling it after each timer tick.
enum Input {
    Wake,
    Pending,
    Message,
    Quit,
}
fn next_input(wake: H, msg: &mut Msg) -> Result<Input, String> {
    extern "system" {
        fn MsgWaitForMultipleObjectsEx(n: u32, handles: *const H, ms: u32, mask: u32, flags: u32) -> u32;
        fn PeekMessageW(msg: &mut Msg, hwnd: H, first: u32, last: u32, remove: u32) -> i32;
    }
    unsafe {
        loop {
            // MWMO_INPUTAVAILABLE can return a queued paint before a signal
            // already present at entry. Give the shortcut priority even
            // during sustained mouse motion and animated Dock redraws.
            if wake != 0 && WaitForSingleObject(wake, 0) == 0 {
                return Ok(Input::Wake);
            }
            if EVENTS.with(|q| !q.borrow().is_empty()) {
                return Ok(Input::Pending);
            }
            if PeekMessageW(msg, 0, 0, 0, 1) != 0 {
                return Ok(if msg.id == 0x12 { Input::Quit } else { Input::Message });
            }
            // PeekMessage can dispatch a synchronous message into procedure()
            // yet return FALSE. Do not park queued work until the next timer.
            if EVENTS.with(|q| !q.borrow().is_empty()) {
                return Ok(Input::Pending);
            }
            let count = u32::from(wake != 0);
            match MsgWaitForMultipleObjectsEx(count, &wake, u32::MAX, 0x04ff, 4) {
                n if n == count => continue,
                0 => return Ok(Input::Wake),
                _ => return Err(std::io::Error::last_os_error().to_string()),
            }
        }
    }
}
pub(crate) struct App {
    frame: panel_frame::Frame,
    tile_surface: Option<TileSurface>,
    first_buffer: Option<FirstBuffer>,
    pref_focus: Action,
    idle: PanelIdle,
    hidden_at: Option<Instant>,
    reveal: Option<RevealLayer>,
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
    shell_ready: bool,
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
    write_history: RefCell<Option<HistoryWrite>>,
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
    searching: bool,
    composing: bool,
    browsing: bool,
    group_scroll: i32,
    group_counts: Vec<usize>,
    view: Vec<usize>,
    all_apps: Option<Vec<usize>>,
    unfiltered: bool,
    editor: preferences::library_editor::Editor,
    dock_editor: preferences::dock_editor::Editor,
    bar_layout: bar_layout::BarLayout,
    tools: dock_tools::Tools,
    quick: dock_quick::Quick,
    appearance: preferences::appearance::Appearance,
    launch: launch_options::State,
    finder: setting_search::Finder,
    history: preferences::history::History,
    preview: window_preview::Preview,
    scope: Option<bool>,
    offset: usize,
    focus: usize,
    page: usize,
    sections: preferences::Sections,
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
        "DarkSettings" | "Opacity" | "Fit" | "LabelSize" | "DesktopTransparency" => cfg.get("Appearance"),
        "HideOpenApps"
        | "Scale"
        | "DisableMagnification"
        | "DisableGenie"
        | "DisableOpenAnimation"
        | "DisableGlobalGenie" => cfg.get("Dock"),
        _ => cfg,
    }
}
fn change<'a>(root: &'a mut Value, key: &str) -> &'a mut Value {
    match key {
        "DarkSettings" | "Opacity" | "Fit" | "LabelSize" | "DesktopTransparency" => {
            root.options().field("Appearance")
        }
        "HideOpenApps"
        | "Scale"
        | "DisableMagnification"
        | "DisableGenie"
        | "DisableOpenAnimation"
        | "DisableGlobalGenie" => root.options().field("Dock"),
        _ => root.options(),
    }
}
impl App {
    fn prepare_windows(
        windows: &mut [H; WINDOW_COUNT],
        controls: &mut [H; 4],
    ) -> Result<(UiApartment, H), String> {
        let apartment = UiApartment(unsafe { CoInitializeEx(0, 2) } >= 0, std::marker::PhantomData);
        let logo;
        unsafe {
            let module = GetModuleHandleW(std::ptr::null());
            logo = LoadIconW(module, 32512);
            let class = wide("Qige.Rust.Desktop");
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
        }
        Self::create_windows(windows, controls, &[PANEL], 0..1)?;
        Ok((apartment, logo))
    }
    fn create_windows(
        windows: &mut [H; WINDOW_COUNT],
        controls: &mut [H; 4],
        surfaces: &[usize],
        edits: std::ops::Range<usize>,
    ) -> Result<(), String> {
        unsafe {
            let module = GetModuleHandleW(std::ptr::null());
            let class = wide("Qige.Rust.Desktop");
            for &i in surfaces {
                let title = TITLES[i];
                windows[i] = CreateWindowExW(
                    if i == DOCK {
                        0x08080088
                    } else if i == ISLAND {
                        0x08000088
                    } else {
                        0x40000
                    },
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
                if matches!(i, PANEL | PREFS) {
                    // Both windows present their own fully drawn frame.
                    // Avoid waiting for DWM's implicit show/hide effects on
                    // the first reveal after idle. This is per HWND only.
                    extern "system" {
                        fn DwmSetWindowAttribute(hwnd: H, attr: u32, value: &i32, size: u32) -> i32;
                    }
                    const DWMWA_TRANSITIONS_FORCEDISABLED: u32 = 3;
                    DwmSetWindowAttribute(windows[i], DWMWA_TRANSITIONS_FORCEDISABLED, &1, 4);
                }
                if i <= PREFS || i == ISLAND {
                    DragAcceptFiles(windows[i], 1);
                }
            }
            for i in edits {
                let h = &mut controls[i];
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
                SendMessageW(*h, 0xc5, [512, 200, 200, 128][i], 0);
                if matches!(i, 1 | 2) && preferences::install_cue(*h, i) {
                    continue;
                }
                let hint = wide(["搜索软件", "搜索设置", "名称、路径或分组", "请输入内容"][i]);
                SendMessageW(*h, 0x1501, 1, hint.as_ptr() as H);
            }
        }
        Ok(())
    }
    // Prepare the other windows on the UI thread after presenting the grid,
    // but before any Dock click or queued message can reach the settings UI.
    fn start_desktop(&mut self) -> Result<(), String> {
        if self.windows[PREFS] == 0 {
            Self::create_windows(&mut self.windows, &mut self.controls, &[PREFS, DOCK, ISLAND], 1..4)?;
            self.input_scale.set(0.);
            self.inputs();
        }
        self.layout_desktop();
        // After the first panel frame (or a hidden login), before dispatching
        // input. Do not depend on an idle timer: settings can stay open for
        // the whole session, and a login may never show the panel at all.
        self.release_cold_assets();
        Ok(())
    }
    fn layout_dpi(area: Rect) -> f32 {
        (unsafe { GetDpiForSystem() } as f32 / 96.)
            .min((area.w() - 16) as f32 / 980.)
            .min((area.h() - 16) as f32 / 690.)
            .max(0.45)
    }
    pub(crate) fn open(base: &Path, wake: H, testing: bool, startup: bool) -> Result<(UiResources, Self), String> {
        let (mut windows, mut controls) = ([0; WINDOW_COUNT], [0; 4]);
        // Let whichever side finishes first precompute the shared icon plate.
        // A tray-only startup should allocate nothing for the hidden grid.
        let plate = std::sync::OnceLock::new();
        let area = (!startup).then(workarea);
        let scale = area.map(Self::layout_dpi);
        let buffer = std::sync::Mutex::new(None);
        let warm = |tiles| {
            // With a small library the reader is usually first. With a large
            // library USER finishes first. Neither waits on the other here.
            if let (Some(area), Some(dpi), Ok(mut slot)) = (area, scale, buffer.try_lock()) {
                if slot.is_none() {
                    *slot = FirstBuffer::prepare(panel_frame::initial_size(area, dpi));
                }
            }
            if let Some(dpi) = scale.filter(|_| tiles) {
                plate.get_or_init(|| TileSurface::new(dpi));
            }
        };
        // Build the initial view while USER32 creates the windows. No HWND,
        // COM object or partially initialised App crosses the thread boundary.
        #[cfg(native_test)]
        let start = Instant::now();
        let (prepared, fonts) = std::thread::scope(|scope| {
            let read = || {
                let (store, root) = Store::open(base).map_err(|e| e.to_string())?;
                let dark = unsafe { settings::qige_dark_apps() != 0 };
                let mut initials = Vec::new();
                index_initials(&root, &mut initials);
                let (groups, counts) = root.groups_with_counts();
                let group = root.default_group(&groups);
                let all = root.matches("", None, 0, &initials);
                // Filtering the sorted view is valid except for the special
                // newest-first ordering of newly collected entries in 全部.
                let (view, reserve) = if group == 0 {
                    (all, None)
                } else {
                    let name = &groups[group - 1];
                    let visible = if root.apps().iter().any(|row| row.flag("IsNew")) {
                        root.matches("", Some(name), 0, &initials)
                    } else {
                        all.iter()
                            .copied()
                            .filter(|&i| {
                                let row = &root.apps()[i];
                                !row.flag("AllOnly") && crate::data::same_group(row.text("Category"), name)
                            })
                            .collect()
                    };
                    (visible, Some(all))
                };
                #[cfg(native_test)]
                check::open_phase(0, start);
                warm(!view.is_empty());
                Ok::<_, String>((store, root, groups, counts, initials, group, view, reserve, dark))
            };
            let worker = std::thread::Builder::new().name("library-load".into()).spawn_scoped(scope, read);
            // GDI+ startup can overlap COM and window creation. Join before
            // any image is created. UiResources still outlives every image.
            let raster = std::thread::Builder::new()
                .name("first-frame".into())
                .spawn_scoped(scope, || {
                    let graphics = Engine::new();
                    let dpi = scale.unwrap_or_else(|| Self::layout_dpi(workarea()));
                    let fonts = Fonts::prepare(dpi);
                    #[cfg(native_test)]
                    check::open_phase(1, start);
                    warm(false);
                    (graphics, fonts)
                });
            let ui = Self::prepare_windows(&mut windows, &mut controls);
            #[cfg(native_test)]
            check::open_phase(2, start);
            let library = match worker {
                Ok(job) => {
                    if !job.is_finished() {
                        warm(true);
                    }
                    job.join().unwrap_or_else(|_| Err("无法读取收纳库".into()))
                }
                Err(_) => read(),
            };
            let (graphics, fonts) = raster.ok().and_then(|job| job.join().ok())
                .unwrap_or_else(|| (Engine::new(), Fonts::default()));
            #[cfg(native_test)]
            check::open_phase(3, start);
            let prepared = ui.and_then(|(apartment, logo)| {
                let engine = UiResources {
                    _graphics: graphics.ok_or("无法初始化绘图引擎")?,
                    _apartment: apartment,
                };
                library.map(|library| ((engine, logo), library))
            });
            (prepared, fonts)
        });
        let ((engine, logo), (store, root, groups, group_counts, initials, group, view, all_apps, dark)) = prepared
            .map_err(|error| {
                for &window in windows.iter().rev().filter(|&&h| h != 0) {
                    unsafe {
                        DestroyWindow(window);
                    }
                }
                error
            })?;
        let fonts = Rc::new(fonts);
        let first_buffer = buffer.into_inner().unwrap_or_default();
        let mut app = App {
            frame: Default::default(),
            tile_surface: if view.is_empty() { None } else { plate.into_inner() },
            first_buffer,
            pref_focus: A::None,
            windows,
            controls,
            input_scale: Cell::new(0.),
            input_visible: Cell::new(0),
            wake,
            testing,
            idle: PanelIdle::default(),
            hidden_at: startup.then(Instant::now),
            reveal: None,
            tray: 0,
            shell_ready: false,
            running: true,
            hot: 0,
            fonts,
            dpi: 1.,
            screen: Rect::default(),
            logo,
            wall: Backdrop::default(),
            gallery: Gallery::default(),
            dark,
            root,
            store,
            write_history: Default::default(),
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

            group,
            groups,
            initials,
            alphabet: [false; 28],
            letter: 0,
            query: String::new(),
            searching: false,
            composing: false,
            browsing: false,
            group_scroll: 0,
            group_counts,
            view,
            all_apps,
            unfiltered: group == 0,
            editor: Default::default(),
            dock_editor: Default::default(),
            bar_layout: Default::default(),
            tools: Default::default(),
            quick: Default::default(),
            appearance: Default::default(),
            launch: Default::default(),
            finder: Default::default(),
            history: Default::default(),
            preview: Default::default(),
            scope: None,
            offset: 0,
            focus: 0,
            page: 0,
            sections: Default::default(),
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
        app.refresh_panel_letters();
        // A normal launch paints the grid before secondary window placement,
        // monitor enumeration and composition. Login starts with those surfaces.
        // With no top bar there has been no work-area reservation since
        // preparing the DIB. Reuse the same measurements for the actual HWND.
        if let Some((screen, dpi)) = area.zip(scale).filter(|_| !app.root.cfg().flag("ShowTopBar")) {
            app.screen = screen;
            app.dpi = dpi;
            app.layout_frame();
            app.inputs();
        } else {
            app.layout_primary();
        }
        if startup {
            app.start_desktop()?;
        }
        Ok((engine, app))
    }
    fn start_events(&mut self) -> Result<(), String> {
        if self.testing {
            return Ok(());
        }
        unsafe {
            let event = RegisterWindowMessageW(wide("SHELLHOOK").as_ptr());
            if event != 0 && RegisterShellHookWindow(self.windows[PANEL]) != 0 {
                SHELL.set(event);
            }
            self.hotkey();
            if SetTimer(self.windows[PANEL], 1, 200, 0) == 0 {
                return Err("无法启动窗口计时器".into());
            }
        }
        Ok(())
    }
    fn hotkey(&mut self) -> bool {
        let key = launch_options::shortcut(self.root.cfg());
        if self.testing || self.hot == key {
            return true;
        }
        unsafe {
            if self.hot != 0 {
                UnregisterHotKey(self.windows[PANEL], 1);
            }
            if RegisterHotKey(self.windows[PANEL], 1, 0x4000 | (key >> 8) as u32, (key & 255) as u32) != 0 {
                self.hot = key;
                return true;
            }
            if self.hot != 0
                && RegisterHotKey(
                    self.windows[PANEL],
                    1,
                    0x4000 | (self.hot >> 8) as u32,
                    (self.hot & 255) as u32,
                ) == 0
            {
                self.hot = 0;
            }
            false
        }
    }
    // Only the first frame after a long idle needs a direct submission.
    // Normal starts, panel swaps and rapid toggles keep the regular GDI path.
    fn cold_reveal(&mut self) -> bool {
        self.hidden_at.take().is_some_and(|t| t.elapsed().as_secs() >= 10)
    }
    fn show_panel(&mut self) {
        self.present_panel(false);
    }
    fn present_panel(&mut self, just_laid_out: bool) {
        if self.entry_modal() {
            return;
        }
        if self.backup.is_some() {
            show(self.windows[PREFS], !self.testing);
            return;
        }
        if !just_laid_out && workarea() != self.screen {
            self.layout();
        }
        self.idle.cancel();
        self.configure_panel_layer();
        let h = self.windows[PANEL];
        // Hiding releases the backing surface and hit map. Rebuild them
        // before *every* reveal, including a resident hotkey after idle.
        // Otherwise WM_PAINT has to wait behind queued shell/icon events.
        let reveal = !visible(h);
        let fonts = self.fonts.clone();
        let buffer = self.first_buffer.take();
        let mut frame = if reveal { Canvas::hidden(h, self.dpi, &fonts, buffer) } else { None };
        if let Some(c) = frame.as_mut() {
            let mut hits = std::mem::take(&mut self.hits[PANEL]);
            hits.clear();
            self.panel(c, &mut hits);
            self.hits[PANEL] = hits;
            self.reveal = c.finish_hidden_frame(self.cold_reveal());
        }
        #[cfg(native_test)]
        if reveal {
            check::PANEL_PREPARED.set(Some(Instant::now()));
        }
        // At creation USER has already placed the panel. Keep its size and
        // Z order, skip WM_WINDOWPOSCHANGING and avoid synchronous repaints of
        // other windows. Request foreground only after the frame is committed.
        const SHOW: u32 = 0x01 | 0x02 | 0x10 | 0x40;
        const REVEAL: u32 = SHOW | 0x08 | 0x100 | 0x400 | 0x2000;
        let flags = if frame.is_none() {
            SHOW
        } else if just_laid_out {
            REVEAL | 0x04 // SWP_NOZORDER
        } else {
            REVEAL // A hotkey may need to raise a login-started window.
        };
        if reveal && unsafe { SetWindowPos(h, 0, 0, 0, 0, 0, flags) } == 0 {
            show(h, false);
        }
        #[cfg(native_test)]
        if reveal {
            check::PANEL_SHOWN.set(Some(Instant::now()));
        }
        self.idle.presented = visible(h);
        if frame.is_some() && self.idle.presented {
            unsafe {
                ValidateRect(h, 0);
            }
            drop(frame);
        } else {
            redraw(h);
        }
        if self.reveal.is_some() {
            // Queue the normal paint now instead of waiting up to one timer
            // period for the first independent EDIT repaint.
            redraw(h);
        }
        if !self.testing {
            unsafe {
                SetForegroundWindow(h);
                SetFocus(self.controls[0]);
            }
        }
    }
    fn hide_panel(&mut self) {
        self.reset_panel_view();
        self.release_list_icons();
        withdraw(self.windows[PANEL]);
        self.reveal = None;
        self.hidden_at = Some(Instant::now());
        self.idle.arm(Instant::now());
    }
    // Windows can prefetch previous sessions' optional resources even on
    // login. Keep mapped code, heap, fonts and the selected background hot.
    fn release_cold_assets(&self) {
        extern "system" {
            fn VirtualUnlock(address: *const u8, len: usize) -> i32;
        }
        let release = |asset| {
            let pages = asset_pages(asset);
            if !pages.is_empty() {
                // Unlocked pages are removed with ERROR_NOT_LOCKED. They
                // stay mapped, so future use needs no reload or allocation.
                unsafe { VirtualUnlock(pages.start as *const u8, pages.len()); }
            }
        };
        let active = self.root.cfg().get("Appearance").text("WallpaperId");
        for &(_, id, data) in &WALLS[1..] {
            if id != active {
                release(data);
            }
        }
        release(cursors::archive());
        if !self.phone_active() {
            release(phone::archive());
        }
    }
    // Launcher.ReleasePanel: one release per hide. Keep the message HWND for
    // hotkeys and the tray, but drop the hidden views' disposable storage.
    fn release_idle_panel(&mut self, now: Instant) {
        use std::time::Duration;
        extern "system" {
            fn GetCapture() -> H;
            fn GetProcessHeap() -> H;
            fn HeapSetInformation(heap: H, class: u32, data: *mut u32, len: usize) -> i32;
        }
        let release = self.idle.release_at.is_some_and(|due| now >= due);
        if !release && !self.idle.trim_at.is_some_and(|due| now >= due) {
            return;
        }
        if visible(self.windows[PANEL]) || self.backup.is_some() {
            self.idle.cancel();
            return;
        }
        let busy = self.drag.is_some()
            || self.expanded
            || self.scanning
            || self.library_busy()
            || self.animation.active()
            || self.worker.launching()
            || self.updates.busy()
            || self.write_history.borrow().is_some()
            || unsafe { GetCapture() != 0 }
            || self
                .windows
                .iter()
                .enumerate()
                .any(|(i, &h)| !matches!(i, DOCK | BAR | ISLAND | CARDS) && visible(h))
            || [DOCK, BAR, ISLAND].iter().any(|&i| self.hover[i] != A::None);
        self.idle.cancel();
        if busy {
            self.idle.arm(now);
            return;
        }
        if release {
            self.wall.clear();
            self.gallery.clear();
            self.release_list_icons();
            self.worker.release_idle();
            for i in [PANEL, PREFS, ENTRY] {
                self.hits[i] = Vec::new();
            }
            if self.query.is_empty() {
                self.query = String::new();
            }
            if self.status.is_empty() {
                self.status = String::new();
            }
            if self.index.items.is_empty() {
                self.index.items = Vec::new();
            }
            if self
                .idle
                .last_trim
                .is_none_or(|last| now.saturating_duration_since(last) >= Duration::from_secs(60))
            {
                self.idle.trim_at = Some(now + Duration::from_millis(1200));
            }
        } else {
            // Release empty heap segments only, keeping DLLs, mapped images
            // and hot UI pages resident for the next Dock or hotkey request.
            // HEAP_OPTIMIZE_RESOURCES_INFORMATION { Version: 1, Flags: 0 }.
            self.idle.last_trim = Some(now);
            self.worker.release_idle();
            self.release_cold_assets();
            let mut info = [1u32, 0];
            unsafe {
                HeapSetInformation(GetProcessHeap(), 3, info.as_mut_ptr(), std::mem::size_of_val(&info));
            }
        }
    }
    fn release_list_icons(&mut self) {
        self.worker.clear_images();
        Self::retain_desktop_icons(&mut self.worker, &self.root, &self.tasks, &[]);
    }
    fn retain_desktop_icons(worker: &mut Worker, root: &Value, tasks: &[Task], rows: &[Option<&str>]) {
        let pins = root.pins();
        if pins.len() + tasks.len() > 24 && worker.icon_count() > 12 {
            let keep: HashSet<_> = pins.iter().map(Value::string)
                .chain(tasks.iter().map(|t| t.path.as_str()))
                .chain(rows.iter().flatten().copied())
                .collect();
            worker.retain_icons(|path| keep.contains(path));
        } else {
            worker.retain_icons(|path| {
                rows.contains(&Some(path)) || pins.iter().any(|p| p.string() == path)
                    || tasks.iter().any(|t| t.path == path)
            });
        }
    }
    fn reset_panel_view(&mut self) {
        self.end_frame_drag();
        self.tile_surface = None;
        self.stop_panel_effects();
        self.hover[PANEL] = A::None;
        self.wall.clear();
        self.scope = None;
        self.composing = false;
        self.browsing = false;
        self.set_search_visible(false);
        if !self.query.is_empty()
            || !self.index.items.is_empty()
            || !self.index.note.is_empty()
            || !self.unfiltered && self.group == 0 && self.letter == 0
        {
            set_text(self.controls[0], "");
            self.query.clear();
            self.filter();
        }
    }
    fn toggle_panel(&mut self) {
        if self.entry_modal() {
            return;
        }
        if visible(self.windows[PANEL]) {
            self.hide_panel();
        } else {
            self.show_panel();
        }
    }
    fn settings(&mut self, page: usize) {
        self.pref_focus = A::None;
        if self.entry_modal() {
            return;
        }
        let replace_panel = self.backup.is_none() && visible(self.windows[PANEL]);
        let tools = self.windows[TOOLS];
        let replace_tools = tools != 0 && visible(tools);
        self.idle.cancel();
        if self.backup.is_none() {
            // Clear the panel filter once, before building the settings view.
            let reset = self.group != 0 || self.letter != 0;
            let searching = !self.query.is_empty();
            self.group = 0;
            self.letter = 0;
            if replace_panel || searching {
                self.reset_panel_view();
            }
            self.backup = Some(self.root.clone());
            if reset && !searching && !self.unfiltered {
                self.filter();
            }
            self.offset = 0;
            self.focus = 0;
            self.selected = None;
            self.status.clear();
            // Keep only the rows that are also visible in the default
            // settings page. Avoid decoding these icons twice on transition.
            let apps = self.root.apps();
            let rows: [Option<&str>; 5] = std::array::from_fn(|row| {
                if page != 0 {
                    return None;
                }
                self.view.get(row).and_then(|&id| apps.get(id)).map(|app| app.text("Target"))
            });
            self.worker.retain_images(|path| rows.contains(&Some(path)));
            Self::retain_desktop_icons(&mut self.worker, &self.root, &self.tasks, &rows);
        }
        if self.page == 2 && page != 2 {
            self.discard_pet_preview();
        }
        if self.page == 5 && page != 5 {
            self.cursor_close();
        }
        if self.page == 3 && page != 3 {
            self.dock_editor_leave();
        }
        self.launch.listening = false;
        self.history = Default::default();
        self.sections = Default::default();
        if self.page != page || page == 3 {
            self.input_scale.set(0.);
        }
        self.page = page;
        if page == 1 {
            self.read_login();
        }
        if page == 3 {
            self.dock_editor_enter();
        }
        self.prompt = A::None;
        self.inputs();
        let prefs = self.windows[PREFS];
        let panel = self.windows[PANEL];
        // Build the default page in its normal single-use buffer while
        // the previous view is still intact. Do not retain a screenshot
        // of the library or block its first paint on foreground activation.
        let fonts = self.fonts.clone();
        // Keep any direct panel frame until the panel has actually been
        // withdrawn, including an immediate Settings click after wake.
        let panel_frame = if replace_panel { self.reveal.take() } else { None };
        let mut frame = if matches!(page, 0 | 3) && !visible(prefs) {
            Canvas::hidden(prefs, self.dpi, &fonts, None)
        } else {
            None
        };
        if let Some(c) = frame.as_mut() {
            let mut hits = std::mem::take(&mut self.hits[PREFS]);
            hits.clear();
            self.preferences(c, &mut hits);
            self.hits[PREFS] = hits;
            let cold = self.cold_reveal();
            if cold {
                // The parent is still hidden, so IsWindowVisible(child) is
                // always false. Use the current edit layout for this frame.
                for (n, b) in self.input_rects().into_iter().enumerate().skip(1) {
                    if self.input_visible.get() & (1 << n) != 0 {
                        c.draw_editor(self.controls[n], b);
                    }
                }
            }
            self.reveal = c.finish_hidden_frame(cold);
        }
        // Hiding the sole visible app window first can block in USER32 for
        // hundreds of milliseconds. Publish both visibility changes together.
        #[cfg(native_test)]
        check::PREFS_PREPARED.set(Some(Instant::now()));
        let previous = if replace_panel { panel } else if replace_tools { tools } else { 0 };
        if previous == 0 || !swap_windows(previous, prefs) {
            const SHOW: u32 = 0x01 | 0x02 | 0x10 | 0x40 | 0x100 | 0x400 | 0x2000;
            if frame.is_none() || unsafe { SetWindowPos(prefs, 0, 0, 0, 0, 0, SHOW) } == 0 {
                show(prefs, false);
            }
            if replace_panel && visible(prefs) {
                withdraw(panel);
            }
        }
        #[cfg(native_test)]
        check::PREFS_SHOWN.set(Some(Instant::now()));
        if frame.is_some() && visible(prefs) {
            unsafe { ValidateRect(prefs, 0); }
            drop(frame);
        } else {
            redraw(prefs);
        }
        drop(panel_frame);
        if self.reveal.is_some() {
            redraw(prefs);
        }
        if replace_tools {
            self.tools_close();
        }
        if !self.testing {
            unsafe {
                SetForegroundWindow(prefs);
                SetFocus(prefs);
            }
        }
    }
    fn finish(&mut self, save: bool) {
        if self.entry_modal() {
            return;
        }
        if save && (self.library_busy() || self.appearance_busy()) {
            self.status = "正在处理图片，请稍后保存。".into();
            redraw(self.windows[PREFS]);
            return;
        }
        let refresh_order = self
            .backup
            .as_ref()
            .is_some_and(|b| b.cfg().flag("CustomTileOrder") != self.root.cfg().flag("CustomTileOrder"));
        if save {
            if self.backup.as_ref().is_some_and(|b| {
                launch_options::shortcut(b.cfg()) != launch_options::shortcut(self.root.cfg())
            }) && !self.hotkey()
            {
                self.status = "快捷键已被占用，请在「面板与启动」中更换。".into();
                redraw(self.windows[PREFS]);
                return;
            }
            if !self.apply_login(false) {
                return;
            }
            if !self.persist() {
                self.apply_login(true);
                return;
            }
        }
        self.launch = Default::default();
        self.scope = None;
        self.finder_clear();
        self.history = Default::default();
        self.reset_widget();
        self.appearance_reset();
        self.gallery.clear();
        self.discard_pet_preview();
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
        if self.page == 3 {
            self.dock_editor_leave();
        }
        self.library_reset();
        self.scanning = false;
        self.hotkey();
        withdraw(self.windows[PREFS]);
        self.reveal = None;
        self.hidden_at = Some(Instant::now());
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
        } else if filtered || refresh_order || !self.unfiltered {
            if refresh_order {
                self.all_apps = None;
            }
            self.filter();
        } else {
            self.focus = 0;
            self.offset = 0;
        }

        let default_group = self.root.default_group(&self.groups);
        if default_group != 0 {
            self.group = default_group;
            self.filter();
        }
        self.layout();
        self.taskbar_tick();
        self.release_list_icons();
        self.idle.arm(Instant::now());
    }
    fn complete_history(&self) -> bool {
        self.write_history.borrow_mut().take().is_none_or(HistoryWrite::finish)
    }
    fn history_error(&mut self) {
        self.status = "无法保存打开记录。".into();
        redraw(self.windows[PREFS]);
    }
    fn record_open(&mut self, path: &str) {
        let ticks = 621355968000000000i64
            + (std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap_or_default()
                .as_nanos()
                / 100) as i64;
        let mark = |root: &mut Value| {
            let i = root.apps().iter().position(|a| a.text("Target").eq_ignore_ascii_case(path))?;
            let row = &mut root.entries()[i];
            row.set("LastOpenedUtcTicks", Value::Int(ticks));
            Some(row.remove_key("IsNew"))
        };
        let changed = mark(&mut self.root);
        let saved = match self.backup.as_mut() {
            Some(backup) => mark(backup).is_some(),
            None => changed.is_some(),
        };
        if changed == Some(true) {
            self.all_apps = None;
            if self.backup.is_some() {
                // A launch can finish while the user edits another entry.
                // Invalidate ordering without clearing their selection or draft.
                self.unfiltered = false;
            } else if self.unfiltered {
                self.filter();
            }
        }
        if !saved {
            return;
        }
        // Each snapshot contains all previous launches, never the live
        // preferences draft. Only explicit saves and shutdown need to wait.
        let mut library = self.backup.as_ref().unwrap_or(&self.root).clone();
        if let Some(job) = self.write_history.get_mut() {
            match job.offer(library) {
                Ok(()) => return,
                Err(latest) => library = latest,
            }
        }
        let store = self.store.clone();
        match HistoryWrite::start(library, move |snapshot| store.save(snapshot)) {
            Ok(job) => *self.write_history.get_mut() = Some(job),
            Err(_) => self.history_error(),
        }
    }
    fn persist(&self) -> bool {
        self.complete_history();
        if let Err(e) = self.store.save(&self.root) {
            if !self.testing {
                tip(self.windows[self.backup.is_some() as usize], &format!("无法保存收纳库\n{e}"));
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
    fn full_search(&self) -> bool {
        self.scope.unwrap_or_else(|| self.root.cfg().flag("SearchEntireIndex"))
    }
    fn filter(&mut self) {
        let global =
            self.backup.is_none() && self.full_search() && (self.searching || !self.query.is_empty());
        self.index.reset(global && !self.query.trim().is_empty());
        let group = if self.group == 0 { None } else { self.groups.get(self.group - 1).map(String::as_str) };
        let all = !global && group.is_none() && self.letter == 0 && self.query.trim().is_empty();
        if all {
            self.view =
                self.all_apps.take().unwrap_or_else(|| self.root.matches("", None, 0, &self.initials));
        } else {
            if self.all_apps.is_none() && self.unfiltered {
                self.all_apps = Some(std::mem::take(&mut self.view));
            }
            if global {
                self.view.clear();
            } else {
                self.view = self.root.matches(&self.query, group, 0, &self.initials);
            }
        }
        self.unfiltered = all;
        self.refresh_panel_letters();
        self.offset = 0;
        self.focus = 0;
        self.selected = None;
        self.library_reset();
        redraw(self.windows[self.backup.is_some() as usize]);
    }
    fn refresh_panel_letters(&mut self) {
        self.alphabet.fill(false);
        let initial = |id: usize| {
            self.initials
                .get(id)
                .map(|&v| v as usize)
                .or_else(|| {
                    self.index
                        .items
                        .get(id.checked_sub(self.initials.len())?)
                        .map(|a| crate::data::initial(a.text("Name")) as usize)
                })
                .unwrap_or(0)
        };
        for &i in &self.view {
            self.alphabet[initial(i)] = true;
        }
        if self.letter > 0 {
            self.view.retain(|&i| initial(i) == self.letter as usize);
        }
    }
    fn rebuild(&mut self) {
        self.unfiltered = false;
        self.all_apps = None;
        self.view.clear();
        self.effects.reset_icons();
        index_initials(&self.root, &mut self.initials);
        (self.groups, self.group_counts) = self.root.groups_with_counts();
        self.group_scroll = 0;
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
        let visible = if self.controls[1] == 0 {
            1
        } else {
            3 | if self.page == 0 || self.dock_editor_search() { 4 } else { 0 }
                | if !matches!(self.prompt, A::None | A::EditSoftware) { 8 } else { 0 }
        };
        let changed = self.input_visible.replace(visible) ^ visible;
        if !resized && changed == 0 {
            return;
        }
        let edits = self.input_rects();
        for (i, r) in edits.into_iter().enumerate() {
            let h = self.controls[i];
            if h == 0 {
                continue;
            }
            let b = r.scaled(zoom);
            unsafe {
                if resized {
                    let font = self.fonts.get(scale(if i == 1 { 13 } else { 14 }, zoom), 400);
                    if SendMessageW(h, 0x31, 0, 0) != font {
                        SendMessageW(h, 0x30, font as usize, 0);
                    }
                    SetWindowPos(h, 0, b.x, b.y, b.w(), b.h(), 0x14);
                }
                if changed & (1 << i) != 0 {
                    ShowWindow(h, if visible & (1 << i) != 0 { 4 } else { 0 });
                }
            }
        }
    }
    fn input_rects(&self) -> [Rect; 4] {
        [
            self.search_edit(),
            rect(42, 67, 111, 22),
            if self.page == 3 { rect(385, 259 - self.sections.y, 469, 22) } else { rect(252, 207, 398, 22) },
            rect(243, 561, 424, 25),
        ]
    }
    fn ensure_window(&mut self, i: usize) -> bool {
        if self.windows[i] == 0 {
            self.windows[i] = unsafe {
                CreateWindowExW(
                    if matches!(i, BAR | CARDS) {
                        0x08080088
                    } else if matches!(i, PET | TOOLS | PREVIEW) {
                        0x08000088
                    } else if matches!(i, STATUS | WIFI_LIST) {
                        0x88
                    } else {
                        0x40000
                    },
                    wide("Qige.Rust.Desktop").as_ptr(),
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
        position(self.windows[STATUS], self.bar_status_bounds(), scale(19, self.dpi), true);
    }
    fn layout(&mut self) {
        self.layout_primary();
        self.layout_desktop();
        for i in [PANEL, PREFS, PHONE, INBOX, WIDGETS] {
            if visible(self.windows[i]) {
                redraw(self.windows[i]);
            }
        }
    }
    fn layout_primary(&mut self) {
        self.network_close();
        if self.root.cfg().flag("ShowTopBar") {
            self.ensure_window(BAR);
        }
        self.bar_reserve();
        let area = workarea();
        self.screen = area;
        self.dpi = Self::layout_dpi(area);
        self.layout_frame();
        self.inputs();
    }
    fn layout_desktop(&mut self) {
        if self.windows[PREFS] == 0 {
            return;
        }
        if self.root.cfg().flag("RustPet") {
            self.ensure_window(PET);
        }
        let area = self.screen;
        let zoom = self.dpi;
        let px = |n| scale(n, zoom);
        let center =
            |w, h| rect(area.x + (area.w() - px(w)) / 2, area.y + (area.h() - px(h)) / 2, px(w), px(h));
        position(self.windows[PREFS], center(974, 674), px(16), false);
        position(self.windows[PHONE], center(620, 586), px(16), false);
        position(self.windows[INBOX], center(490, 608), px(20), false);
        position(self.windows[WIDGETS], center(540, 590), px(20), false);
        let mut dock_area = self.layout_dock_workarea(area);
        if dock_area == area {
            dock_area = self.bar_avoid(dock_area);
        }
        let dock_width = self.dock_width(scale(dock_area.w(), 1. / zoom));
        let dock_height =
            scale(if self.animation.scroll.visible() { 98 } else { 96 }, self.dock_scale() as f32 / 100.);
        let dock = self.dock_bounds(dock_area, px(dock_width), px(dock_height));
        let cfg = self.root.cfg();
        let top = cfg.flag("ShowTopBar");
        let bar = self.bar_bounds(area);
        for (index, b, r, on) in
            [(DOCK, dock, 0, !cfg.flag("HideDock") && self.animation.slots > 0), (BAR, bar, 0, top)]
        {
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
        self.sync_dock_plate();
        self.place_tools();
        if visible(self.windows[STATUS]) {
            if top {
                self.place_status();
            } else {
                hide(self.windows[STATUS]);
            }
        }
        self.arrange_island();
        self.sync_animation();
    }
    pub(crate) fn paint(&mut self, i: usize) {
        let h = self.windows[i];
        if !visible(h) {
            return;
        }
        let fonts = self.fonts.clone();
        let layered = matches!(i, PET | ISLAND | DOCK | CARDS)
            || (i == BAR && self.animation.bar_colors.is_none())
            || (i == TOOLS && self.running_layer());
        // Prepare the next complete frame before restoring the normal
        // window DC. This also restores independent painting of EDIT children.
        let resume = self.reveal.as_ref().is_some_and(|layer| layer.window() == h);
        let canvas = if resume {
            Canvas::hidden(h, self.dpi, &fonts, None)
        } else {
            Canvas::create(h, self.dpi, &fonts, layered)
        };
        let Some(c) = canvas else {
            if resume {
                self.reveal = None;
                redraw(h);
            }
            return;
        };
        let mut hits = std::mem::take(&mut self.hits[i]);
        hits.clear();
        match i {
            CARDS => self.cards_view(&c, &mut hits),
            ENTRY => self.entry_edit_view(&c, &mut hits),
            PANEL => self.panel(&c, &mut hits),
            PREFS => {
                self.preferences(&c, &mut hits);
                if self.page == 2 {
                    self.schedule();
                }
            }
            DOCK => self.dock(&c, &mut hits),
            ISLAND => self.island(&c, &mut hits),
            BAR => self.bar(&c, &mut hits),
            STATUS => self.status_view(&c, &mut hits),
            PREVIEW => self.preview_view(&c, &mut hits),
            WIFI_LIST => self.network_view(&c, &mut hits),
            TOOLS => self.tools_view(&c, &mut hits),
            INBOX => self.inbox_view(&c, &mut hits),
            PHONE => self.phone_view(&c, &mut hits),
            WIDGETS => self.widget_view(&c, &mut hits),
            PET => self.pet_view(&c, &mut hits),
            _ => {}
        }
        // Child EDIT windows paint independently. Include their own WM_PRINTCLIENT
        // output in isolated captures, just as the desktop compositor does.
        #[cfg(native_test)]
        if i == PREFS && check::capturing() {
            for (n, b) in self.input_rects().into_iter().enumerate().skip(1) {
                if visible(self.controls[n]) {
                    c.draw_editor(self.controls[n], b);
                }
            }
        }
        self.hits[i] = hits;
        if resume {
            self.reveal = None;
            drop(c);
            for &edit in &self.controls {
                if visible(edit) {
                    redraw(edit);
                }
            }
        }
    }
    fn results(&mut self) {
        self.worker.start_icons();
        self.wall.start_pending();
        self.tools_tick();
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
                ResultItem::Tiles(done) => {
                    if self.worker.accept_tiles(done) {
                        icons = true;
                        list_icons = true;
                    }
                }
                ResultItem::Loaded(path, icon, link) => {
                    let pinned = link.is_some() && self.pin(&path);
                    if !list_icons && self.backup.is_some() && self.page == 0 {
                        let apps = self.root.apps();
                        list_icons = self
                            .view
                            .iter()
                            .skip(self.offset)
                            .take(5)
                            .any(|&i| apps.get(i).is_some_and(|a| a.text("Target") == path.as_ref()));
                    }
                    if !self.worker.accept(path, icon, link) {
                        continue;
                    }
                    icons = true;
                    pins_changed |= pinned;
                }
                ResultItem::Scanned(id, items) if id == self.generation => {
                    self.scanning = false;
                    let n = self.root.add(items);
                    self.status = format!("新增 {n} 项");
                    self.changed();
                }
                ResultItem::Opened(path) => self.record_open(&path),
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
            if visible(self.windows[TOOLS]) && self.tools_need_icons() {
                redraw(self.windows[TOOLS]);
            }
            if self.prompt == A::EditSoftware {
                redraw(self.windows[ENTRY]);
            }
            if self.expanded && self.has_inline_notices() {
                redraw(self.windows[ISLAND]);
            }
            // E.g. an icon from the previously visible panel should not
            // repaint a preferences form or restart the island renderer.
            for index in [DOCK, BAR, INBOX, PANEL, PREVIEW, CARDS] {
                let h = self.windows[index];
                if visible(h) {
                    redraw(h);
                }
            }
            if list_icons || (self.backup.is_some() && self.page == 3) {
                redraw(self.windows[PREFS]);
            }
        }
    }
    fn expand(&mut self, inside: bool) {
        let inside = inside || self.island_editing() || self.pet.pressed() || self.drive_pending();
        if inside {
            self.last_inside = Instant::now();
        }
        let target = inside || self.expanded && self.last_inside.elapsed().as_millis() < 230;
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
            if self.expanded {
                self.arrange_island();
            }
            redraw(self.windows[INBOX]);
            redraw(self.windows[ISLAND]);
            redraw(self.windows[PREFS]);
        } else if self.updates.percent().is_some() {
            if visible(self.windows[PREFS]) && self.page == 6 {
                redraw(self.windows[PREFS]);
            }
            if self.expanded && self.has_inline_notices() {
                redraw(self.windows[ISLAND]);
            }
        }
    }
    fn start_update(&mut self) {
        if self.testing || self.updates.busy() {
            return;
        }
        if self.updates.ready() {
            if self.phone_active()
                || self.scanning
                || self.drive_pending()
                || self.island_editing()
                || self.library_busy()
                || self.appearance_busy()
            {
                self.status = "请先结束投屏、扫描、文件传输或待办编辑，再安装更新。".into();
                redraw(self.windows[PREFS]);
                return;
            }
            if !self.hotkey() || !self.apply_login(false) {
                return;
            }
            if !self.persist() {
                self.apply_login(true);
                return;
            }
            self.launch = Default::default();
            self.backup = Some(self.root.clone());
        }
        self.status.clear();
        self.updates.begin(self.store.directory(), self.root.cfg().num("RustUpdateSource", 0), false);
        redraw(self.windows[PREFS]);
    }
    fn timer(&mut self) {
        // Usually the first icon or input already requested a paint. Otherwise
        // return the one-shot surface on the existing 200ms UI timer.
        if let Some(layer) = &self.reveal {
            if visible(layer.window()) {
                redraw(layer.window());
            } else {
                self.reveal = None;
            }
        }
        self.release_idle_panel(Instant::now());
        self.wall.start_pending();
        // Keep Explorer IPC, composition setup and Task Scheduler off the
        // initial window creation path. Also runs on a login without a panel.
        if !self.shell_ready && !self.testing {
            self.shell_ready = true;
            self.tray = unsafe { tray::qige_tray_open(self.windows[PANEL]) };
            self.sync_dock_plate();
            self.repair_login_on_startup();
        }
        let finished = self.write_history.borrow().as_ref().is_some_and(|job| job.is_finished());
        if finished && !self.complete_history() {
            self.history_error();
        }
        self.library_tick();
        self.appearance_tick();
        self.finder_tick();
        self.preview_tick();
        self.bar_drag_tick();
        self.tools_tick();
        self.phone_tick();
        self.media_tick();
        self.indicator_tick();

        self.drive_tick();
        let had_notices = self.has_inline_notices();
        self.inbox_tick();
        self.cards_tick(Instant::now());
        if self.expanded && had_notices != self.has_inline_notices() {
            self.arrange_island();
        }
        self.widget_tick();
        self.update_tick();
        if self.gallery.collect() {
            redraw(self.windows[PREFS]);
        }
        if self.prompt != A::EditSoftware {
            self.index_tick();
        }
        if self.wall.finished() {
            redraw(self.windows[PANEL]);
        }
        let p = cursor();
        for (i, &h) in self.windows.iter().enumerate() {
            if !matches!(i, TOOLS | CARDS) && self.hover[i] != A::None && !bounds(h).inside(p) {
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
        if self.prompt == A::EditSoftware {
            if m.id == 0x233 {
                let _ = drop_paths(m.w as H);
                return;
            }
            if i == ENTRY && m.id == 0x111 {
                redraw(m.hwnd);
                return;
            }
            if i != ENTRY && matches!(m.id, 0x10 | 0x201..=0x209 | 0x20a | 0x312 | 0x8119 | 0x111) {
                return;
            }
        }
        if i == PANEL && !self.updates.installing() && self.frame_event(&m, p) {
            return;
        }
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
        if !self.updates.installing() {
            if self.preview_pointer(i, &m, p) {
                return;
            }
            if i == WIFI_LIST && self.network_pointer(&m, p) {
                return;
            }
            if i == BAR && self.bar_pointer(m.id, p) {
                return;
            }
        }
        if self.animate_event(i, &m, p) {
            return;
        }
        if self.updates.installing() && !matches!(m.id, 0x0f | 0x113 | work::READY) {
            return;
        }

        if i == PREFS
            && (matches!(m.id, 0x201 | 0x204 | 0x207) || m.id == 0x111 && m.w >> 16 == 0x100)
            && self.pref_focus != A::None
        {
            self.pref_focus = A::None;
            redraw(m.hwnd);
        }
        if i == PREFS && (self.library_rail(&m, p) || self.section_event(&m, p)) {
            return;
        }
        if i == PREFS && self.dock_editor_event(&m, p) {
            return;
        }
        if i == PREFS && self.appearance_pointer(&m, p) {
            return;
        }
        if i == PANEL && self.panel_rail(&m, p) {
            return;
        }
        if i == ENTRY && self.entry_rail(&m, p) {
            return;
        }
        if i == TOOLS && self.tools_pointer(&m, p) {
            return;
        }
        if m.id == 0x201 && i != TOOLS && i != DOCK && visible(self.windows[TOOLS]) {
            self.tools_close();
        }
        match m.id {
            0x80af if i == BAR && m.w == 1 => self.layout(),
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
            // Launcher.CreatePanel: system close exits. The toolbar × only hides.
            0x10 if i == PANEL => {
                self.hide_panel();
                self.running = false;
            }
            0x10 => self.action(i, A::Close),
            0x7e => self.layout(),
            0x113 if i == TOOLS && m.w == 2 => self.tool_frame(),
            0x113 if i == PREFS && m.w == 9 => self.finder_tick(),
            0x113 if i == PANEL && m.w == 1 => self.timer(),
            0x113 if (i == TOOLS && m.w == 1) || (i == DOCK && m.w == 3) => self.tools_tick(),
            0x113 if i == ISLAND && m.w == 3 => {
                unsafe {
                    KillTimer(m.hwnd, 3);
                }
                if self.animation.finish_island_leave() && visible(m.hwnd) {
                    self.expand(self.island_contains(cursor()));
                }
            }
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
                if self.prompt == A::EditSoftware {
                    return;
                }
                if m.l == self.controls[1] && self.backup.is_some() {
                    self.find_setting(&title(m.l));
                } else if (m.l == self.controls[0] && self.backup.is_none())
                    || (m.l == self.controls[2] && self.backup.is_some())
                {
                    let q = title(m.l);
                    if q != self.query {
                        self.query = q;
                        if i == PANEL {
                            self.letter = 0;
                            self.browsing = false;
                            self.set_search_visible(self.composing || !self.query.is_empty());
                        }
                        self.filter();
                    }
                }
            }
            0x233 if i == ISLAND => self.drive_drop(drop_paths(m.w as H)),
            0x233 => {
                let paths: Vec<_> = drop_paths(m.w as H).into_iter().map(PathBuf::from).collect();
                if i != PREFS
                    || self.prompt == A::None && !self.drop_pet_gif(&paths) && !self.drop_wallpaper(&paths)
                {
                    self.scan(paths, false);
                }
            }
            0x200 => {
                let a = self.hit(i, p);
                if self.hover[i] != a {
                    if i == DOCK {
                        self.running_hover(a);
                    }
                    if i == PANEL {
                        self.animate_letter(a);
                        if let A::Entry(id) = a {
                            let cap = self.grid();
                            if let Some(n) =
                                self.view.iter().skip(self.offset).take(cap.0 * cap.1).position(|v| *v == id)
                            {
                                self.focus = self.offset + n;
                            }
                            self.leave_query_editor();
                        }
                    }
                    if i == TOOLS {
                        self.tool_hover(a);
                    }
                    if i == CARDS {
                        self.card_leave(a);
                    }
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
                if matches!(i, PREFS | ENTRY | DOCK) {
                    redraw(m.hwnd);
                }
                if !self.testing {
                    unsafe {
                        SetCapture(m.hwnd);
                    }
                }
            }
            0x215 if matches!(i, PREFS | ENTRY | DOCK) && self.drag.is_some_and(|d| d.0 == i) => {
                self.drag = None;
                redraw(m.hwnd);
            }
            0x202 => {
                if matches!(i, PREFS | ENTRY | DOCK) {
                    redraw(m.hwnd);
                }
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
            // TopBarMenus opens on press before the strip can become click-through.
            0x204 if i == BAR && self.drag.is_none() => {
                self.bar_click = None;
                self.bar_middle = None;
                self.context(i, self.hit(i, p));
            }
            0x205 if i != BAR => self.context(i, self.hit(i, p)),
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
            0x20a if i == ENTRY => self.entry_wheel((m.w >> 16) as i16 > 0),
            0x20a if i == ISLAND => self.island_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == INBOX => self.inbox_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == STATUS => self.calendar_wheel(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == WIDGETS => self.widget_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 }),
            0x20a if i == PREFS && self.page == 6 => {
                self.history_scroll(if (m.w >> 16) as i16 > 0 { -1 } else { 1 });
            }
            0x20a if i == PREFS && self.page == 5 => {
                self.cursor_action(if (m.w >> 16) as i16 > 0 { 1 } else { 2 })
            }
            0x20a if i <= PREFS => {
                let direction = if (m.w >> 16) as i16 > 0 { -1 } else { 1 };
                if i == PANEL && matches!(self.hover[PANEL], A::Group(_) | A::ScrollGroups(_)) {
                    self.action(i, A::ScrollGroups(direction * 120));
                    return;
                }
                if i == PREFS && self.page == 0 && self.library_scroll(direction) {
                    return;
                }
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
    fn pump(&mut self, startup: bool) -> Result<(), String> {
        if !startup {
            self.present_panel(true);
            self.start_desktop()?;
        }
        self.start_events()?;
        let mut m = Msg::default();
        let mut hints = hints::Hints::default();
        while self.running {
            match next_input(self.wake, &mut m)? {
                Input::Quit => break,
                Input::Wake => {
                    self.toggle_panel();
                    self.drain();
                    continue;
                }
                Input::Pending => {
                    self.drain();
                    continue;
                }
                Input::Message => {}
            }
            if self.prompt == A::EditSoftware && m.id == 0x20a {
                self.entry_wheel((m.w >> 16) as i16 > 0);
                continue;
            }
            if self.prompt == A::EditSoftware && matches!(m.id, 0x100 | 0x104) {
                if !self.entry_key(&m) {
                    unsafe {
                        TranslateMessage(&m);
                        DispatchMessageW(&m);
                    }
                }
                self.drain();
                continue;
            }
            hints.relay(self, &m);
            if m.id == 0x100 && m.hwnd != 0 && m.hwnd == self.windows[STATUS] && self.calendar_key(m.w) {
                continue;
            }
            if m.id == 0x100 && m.w == 27 && m.hwnd == self.windows[STATUS] && m.hwnd != 0 {
                hide(m.hwnd);
                continue;
            }
            if m.id == 0x100 && m.w == 27 && m.hwnd != 0 && m.hwnd == self.windows[WIFI_LIST] {
                self.network_escape();
                continue;
            }
            if m.hwnd == self.controls[0] && matches!(m.id, 0x10d | 0x10e | 0x10f) {
                self.composing = m.id != 0x10e;
                self.set_search_visible(self.composing || !self.query.is_empty());
            }
            if m.id == 0x100
                && matches!(m.w, 116 | 70 | 79)
                && m.l & (1 << 30) != 0
                && (m.w == 116 || unsafe { GetKeyState(17) } < 0)
            {
                continue;
            }
            if matches!(m.id, 0x100 | 0x104) && self.launch.listening && self.launch_key(m.w as i32) {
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
            // Typing while browsing results transfers focus back to EDIT.
            // TranslateMessage would post the first character to the old grid.
            if m.id == 0x100 && m.hwnd == self.windows[PANEL] && self.searching && !self.browsing {
                extern "system" {
                    fn GetFocus() -> H;
                }
                if unsafe { GetFocus() } == self.controls[0] {
                    m.hwnd = self.controls[0];
                }
            }
            unsafe {
                TranslateMessage(&m);
                DispatchMessageW(&m);
            }
            self.drain();
        }
        Ok(())
    }
}
// Cache the small, frequent ASCII and CJK initials on the stack. Collisions
// only replace the last character in a slot, never its conversion result.
fn index_initials(root: &Value, initials: &mut Vec<u8>) {
    initials.clear();
    initials.reserve(root.apps().len());
    let mut cache = [None; 256];
    for row in root.apps() {
        let name = row.text("Name");
        let Some(first) = name.trim_start().chars().next() else {
            initials.push(27);
            continue;
        };
        let slot = &mut cache[first as usize & 255];
        let letter = match *slot {
            Some((ch, letter)) if ch == first => letter,
            _ => {
                let n = crate::data::initial(name) as u8;
                *slot = Some((first, n));
                n
            }
        };
        initials.push(letter);
    }
}
// Do not let USER take a full-size transition snapshot of a large popup.
// Shrink its backing surface without painting, then withdraw and restore its
// exact physical size while hidden. Combining the first two calls still
// captures the original size on Windows. No focus or Z-order changes here.
fn withdraw(h: H) {
    const STILL: u32 = 0x02 | 0x04 | 0x10; // NOMOVE | NOZORDER | NOACTIVATE
    const RESIZE: u32 = STILL | 0x08 | 0x100; // NOREDRAW | NOCOPYBITS
    if !visible(h) {
        return;
    }
    let b = bounds(h);
    unsafe {
        let shrunk = b.w() > 1 && b.h() > 1 && SetWindowPos(h, 0, 0, 0, 1, 1, RESIZE) != 0;
        if SetWindowPos(h, 0, 0, 0, 0, 0, STILL | 0x01 | 0x80) == 0 {
            hide(h);
        }
        if shrunk && SetWindowPos(h, 0, 0, 0, b.w(), b.h(), RESIZE) == 0 {
            SetWindowPos(h, 0, 0, 0, b.w(), b.h(), STILL);
        }
    }
}
fn swap_windows(previous: H, prefs: H) -> bool {
    extern "system" {
        fn BeginDeferWindowPos(n: i32) -> H;
        fn DeferWindowPos(batch: H, window: H, after: H, x: i32, y: i32, w: i32, h: i32, flags: u32) -> H;
        fn EndDeferWindowPos(batch: H) -> i32;
    }
    const STILL: u32 = 0x01 | 0x02 | 0x10; // NOSIZE | NOMOVE | NOACTIVATE
    unsafe {
        let mut batch = BeginDeferWindowPos(2);
        for (window, flags) in [(prefs, STILL | 0x40), (previous, STILL | 0x04 | 0x80)] {
            if batch == 0 {
                return false;
            }
            batch = DeferWindowPos(batch, window, 0, 0, 0, 0, 0, flags);
        }
        batch != 0 && EndDeferWindowPos(batch) != 0 && visible(prefs) && !visible(previous)
    }
}
impl Drop for App {
    fn drop(&mut self) {
        if self.prompt == A::EditSoftware {
            self.entry_edit_action(A::Cancel);
        }
        self.reveal = None;
        self.taskbar.release();
        self.complete_history();
        self.cancel_island_editor();
        self.stop_animation();
        self.preview_close();
        self.network_close();
        self.tools_close();
        self.bar_release();
        if !self.testing && !self.alongside {
            self.taskbar.shutdown(self.store.directory());
        }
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
        let startup = std::env::args_os().nth(1).as_deref() == Some(std::ffi::OsStr::new("--startup"));
        match launcher::qige_start(
            wide("Local\\Qige.Launcher.Show.15B62A").as_ptr(),
            startup as i32,
            &mut wake,
        ) {
            0 => return 0,
            1 => {}
            _ => return 1,
        }
        let result = (|| {
            let base = std::env::var_os("LOCALAPPDATA").ok_or("缺少本地应用数据目录")?;
            let (_graphics, mut app) = App::open(Path::new(&base), wake as H, false, startup)?;
            app.pump(startup)
        })();
        if let Err(e) = &result {
            tip(0, e);
        }
        CloseHandle(wake as H);
        result.is_err() as i32
    }
}
