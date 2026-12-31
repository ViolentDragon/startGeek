//! Activated solely for the Dock's quick settings popup. An unopened
//! popup owns no threads, timers, COM objects or hardware handles.
use super::*;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    Arc,
};
#[path = "dock_brightness.rs"]
mod brightness;
#[path = "dock_inputs.rs"]
mod inputs;
pub(super) fn active_input_settings() -> &'static str {
    inputs::settings(&AtomicBool::new(false)).unwrap_or(inputs::TYPING)
}
#[path = "dock_radio.rs"]
mod radio;

extern "system" {
    fn RoInitialize(mode: u32) -> i32;
    fn RoUninitialize();
    fn SysFreeString(s: H);
    fn SysStringLen(s: H) -> u32;
}
fn bstr(s: H) -> Option<String> {
    if s == 0 {
        return None;
    }
    let n = unsafe { SysStringLen(s) } as usize;
    if n > 2048 {
        return None;
    }
    Some(String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(s as *const u16, n) }))
}
struct Apartment;
impl Apartment {
    fn enter(mode: u32) -> Option<Self> {
        (unsafe { RoInitialize(mode) } >= 0).then(|| Self)
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe {
            RoUninitialize();
        }
    }
}

struct Request<T> {
    rx: mpsc::Receiver<Option<T>>,
    cancel: Arc<AtomicBool>,
}
impl<T: Send + 'static> Request<T> {
    fn start(h: H, work: impl FnOnce(&AtomicBool) -> Option<T> + Send + 'static) -> Self {
        let (tx, rx) = mpsc::sync_channel(1);
        let cancel = Arc::new(AtomicBool::new(false));
        let stop = cancel.clone();
        let _ = thread::Builder::new().name("Dock device".into()).spawn(move || {
            let _com = Apartment::enter(1);
            if stop.load(Ordering::Acquire) {
                return;
            }
            let value = _com.as_ref().and_then(|_| work(&stop));
            if tx.send(value).is_ok() && !stop.load(Ordering::Acquire) {
                unsafe {
                    PostMessageW(h, work::READY, 0, 0);
                }
            }
        });
        Self { rx, cancel }
    }
    fn poll(job: &mut Option<Self>) -> Option<Option<T>> {
        let result = match job.as_ref()?.rx.try_recv() {
            Ok(value) => value,
            Err(mpsc::TryRecvError::Empty) => return None,
            Err(_) => None,
        };
        *job = None;
        Some(result)
    }
}
impl<T> Drop for Request<T> {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
    }
}

const WIFI_BUTTON: usize = 0;
const BLUETOOTH: usize = 1;
const INPUTS: usize = 2;
const DISPLAY_PRESETS: usize = 3;
const SOUND_PRESETS: usize = 4;
const DIM: usize = 5;
const BRIGHTEN: usize = 6;
const SILENCE: usize = 7;
const LOUDER: usize = 8;
const DISPLAY_SLIDER: usize = 9;
const SOUND_SLIDER: usize = 10;
const WIRELESS_PAGE: usize = 11;
const BLUETOOTH_PAGE: usize = 12;
const INPUT_PAGE: usize = 13;
const AUDIO_PAGE: usize = 14;
const PREVIOUS: usize = 15;
const NEXT_PAGE: usize = 16;
const LEVELS: usize = 20;
const KEYBOARD: usize = 100;
const INPUT_ROWS: usize = 6;

#[derive(Default)]
pub(crate) struct Quick(Option<Box<Popup>>);
#[derive(Default)]
struct Popup {
    audio: Indicators,
    sampled: bool,
    monitor: Option<brightness::Target>,
    level: Option<i32>,
    display: Option<Request<(brightness::Target, i32)>>,
    requested: Option<i32>,
    point: Point,
    permission: Option<radio::Permission>,
    radios: Option<Request<([radio::State; 2], bool)>>,
    radio_state: [radio::State; 2],
    switching: Option<usize>,
    refreshed: Option<Instant>,
    keyboard: Option<Request<Vec<inputs::Choice>>>,
    input_settings: Option<Request<&'static str>>,
    selected_input: Option<Request<bool>>,
    inputs: Vec<inputs::Choice>,
    input_list: bool,
    offset: usize,
    slider: Option<usize>,
    presets: [bool; 2],
    message: Option<(&'static str, Instant)>,
}
impl Popup {
    fn note(&mut self, text: &'static str) {
        self.message = Some((text, Instant::now()));
    }
    fn sound(&mut self, cmd: Command, testing: bool) {
        self.audio.queue(cmd);
        if testing {
            self.audio.state.sound = self.audio.sound();
            self.audio.desired = None;
            self.audio.pending = None;
        }
    }
    fn brightness(&mut self, h: H, value: i32, testing: bool) {
        if self.level.is_none() {
            return;
        }
        let v = value.clamp(0, 100);
        if self.level == Some(v) {
            return;
        }
        self.level = Some(v);
        if !testing {
            self.requested = Some(v);
            self.flush_display(h);
        }
    }
    fn flush_display(&mut self, h: H) {
        if self.display.is_some() {
            return;
        }
        if let Some(value) = self.requested.take() {
            let (monitor, p) = (self.monitor, self.point);
            self.display =
                Some(Request::start(h, move |stop| brightness::adjust(p, monitor, Some(value), stop)));
        }
    }
    fn radio(&mut self, i: usize, testing: bool) {
        if self.switching.is_some() {
            return;
        }
        let Some(enable) = self.radio_state[i].toggle() else {
            return;
        };
        if testing {
            self.radio_state[i] = if enable { radio::State::On } else { radio::State::Off };
            return;
        }
        self.message = None;
        self.permission = radio::Permission::request((i, enable));
        if self.permission.is_some() {
            self.switching = Some(i);
        } else {
            self.note("系统未允许切换，请检查设备权限。");
        }
    }
    fn poll(&mut self, h: H) -> bool {
        let mut dirty = false;
        if self.message.is_some_and(|(_, t)| t.elapsed() > Duration::from_secs(4)) {
            self.message = None;
            dirty = true;
        }
        self.audio.flush();
        if let Some(reader) = &self.audio.reader {
            while let Ok(value) = reader.rx.try_recv() {
                self.audio.state = value;
                self.sampled = true;
                dirty = true;
            }
        }
        if self.slider != Some(SOUND_SLIDER)
            && self.audio.desired.is_some_and(|(sound, t)| {
                self.audio.state.sound == Some(sound) || t.elapsed() > Duration::from_millis(1500)
            })
        {
            if self.audio.desired.map(|(s, _)| s) != self.audio.state.sound {
                self.note("无法调整音量，请检查音频输出。");
            }
            self.audio.desired = None;
            dirty = true;
        }
        if let Some(value) = Request::poll(&mut self.display) {
            if let Some((monitor, n)) = value {
                self.monitor = Some(monitor);
                if self.requested.is_none() {
                    self.level = Some(n);
                }
            } else {
                if self.level.is_some() {
                    self.note("亮度调整失败，请重新打开快捷设置。");
                }
                self.level = None;
                self.requested = None;
                self.presets[0] = false;
            }
            dirty = true;
        }
        self.flush_display(h);
        if let Some(allowed) = self.permission.as_ref().and_then(|p| p.poll()) {
            let target = self.permission.take().unwrap().target;
            if allowed {
                self.radios = Some(Request::start(h, move |stop| radio::update(Some(target), stop)));
            } else {
                self.switching = None;
                self.note("系统未允许切换，请检查设备权限。");
            }
            dirty = true;
        }
        if let Some(response) = Request::poll(&mut self.radios) {
            let (state, ok) = response.unwrap_or(([radio::State::Unavailable; 2], false));
            let finished = self.permission.is_none() && self.switching.take().is_some();
            if finished && !ok {
                self.note("切换失败，请检查设备权限。");
            }
            dirty |= finished || state != self.radio_state;
            self.radio_state = state;
            self.refreshed = Some(Instant::now());
        }
        if self.switching.is_none()
            && self.radios.is_none()
            && self.refreshed.is_none_or(|t| t.elapsed() >= Duration::from_secs(2))
        {
            self.radios = Some(Request::start(h, |stop| radio::update(None, stop)));
        }
        if let Some(input) = Request::poll(&mut self.keyboard) {
            self.inputs = input.unwrap_or_default();
            self.offset = self.offset.min(self.inputs.len().saturating_sub(INPUT_ROWS));
            dirty = true;
        }
        if let Some(ok) = Request::poll(&mut self.selected_input) {
            if ok == Some(true) {
                self.input_list = false;
                self.note("输入法已切换");
            } else {
                self.note("切换失败，请确认目标窗口仍在前台。");
            }
            dirty = true;
        }
        dirty
    }
}
fn value_at(x: i32) -> i32 {
    ((x.clamp(62, 268) - 62) * 100 + 103) / 206
}
fn value_x(n: i32) -> i32 {
    62 + (n.clamp(0, 100) * 206 + 50) / 100
}

impl App {
    pub(crate) fn quick_open(&mut self) {
        self.quick_close();
        let b = bounds(self.windows[DOCK]);
        let mut q = Box::<Popup>::default();
        q.point = Point { x: b.x + b.w() / 2, y: b.y + b.h() / 2 };
        if !self.testing {
            let panel = self.windows[PANEL];
            let p = q.point;
            q.audio.reader = Some(Reader::new(VOLUME | INPUT | NETWORK));
            q.display = Some(Request::start(panel, move |stop| brightness::adjust(p, None, None, stop)));
            q.radios = Some(Request::start(panel, |stop| radio::update(None, stop)));
        }
        self.quick.0 = Some(q);
        redraw(self.windows[TOOLS]);
    }
    pub(crate) fn quick_close(&mut self) {
        if self.quick.0.take().is_some_and(|q| q.slider.is_some())
            && !self.testing
            && unsafe { GetCapture() } == self.windows[TOOLS]
        {
            unsafe {
                ReleaseCapture();
            }
        }
    }
    pub(crate) fn quick_tick(&mut self) {
        if self.testing {
            return;
        }
        if let Some(q) = &mut self.quick.0 {
            if let Some(uri) = Request::poll(&mut q.input_settings) {
                self.tools_close();
                self.worker.launch(uri.unwrap_or(inputs::TYPING).into());
                return;
            }
            if q.poll(self.windows[PANEL]) {
                redraw(self.windows[TOOLS]);
            }
        }
    }
    pub(crate) fn quick_pointer(&mut self, m: &Msg, p: Point) -> bool {
        let Some(state) = self.quick.0.as_ref() else {
            return false;
        };
        let h = self.windows[TOOLS];
        if m.id == 0x205 {
            match self.hit(TOOLS, p) {
                A::DockTool(INPUTS) => self.quick_action(INPUT_PAGE),
                A::DockTool(id) if id >= KEYBOARD && state.input_list => {
                    if let Some(choice) = state.inputs.get(id - KEYBOARD) {
                        let uri = choice.profile.settings();
                        if !self.testing {
                            self.tools_close();
                            self.worker.launch(uri.into());
                        }
                    }
                }
                _ => return false,
            }
            return true;
        }
        if m.id == 0x20a && state.input_list {
            self.quick_action(if (m.w >> 16) as i16 > 0 { PREVIOUS } else { NEXT_PAGE });
            return true;
        }
        let id = match m.id {
            0x201 => {
                let A::DockTool(id @ (DISPLAY_SLIDER | SOUND_SLIDER)) = self.hit(TOOLS, p) else {
                    return false;
                };
                self.quick.0.as_mut().unwrap().slider = Some(id);
                if !self.testing {
                    unsafe {
                        SetCapture(h);
                    }
                }
                id
            }
            0x200 | 0x202 if state.slider.is_some() => state.slider.unwrap(),
            0x215 => {
                self.quick.0.as_mut().unwrap().slider = None;
                return true;
            }
            _ => return false,
        };
        let q = self.quick.0.as_mut().unwrap();
        let level = value_at(p.x);
        if id == DISPLAY_SLIDER {
            q.brightness(self.windows[PANEL], level, self.testing);
        } else {
            q.sound(Command::Level(level), self.testing);
        }
        if m.id == 0x202 {
            q.slider = None;
            if !self.testing && unsafe { GetCapture() } == h {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
        redraw(h);
        true
    }
    pub(crate) fn quick_action(&mut self, id: usize) {
        let Some(q) = self.quick.0.as_mut() else {
            return;
        };
        let h = self.windows[PANEL];
        match id {
            WIFI_BUTTON | BLUETOOTH => q.radio(id, self.testing),
            INPUTS => {
                q.input_list = !q.input_list;
                q.offset = 0;
                q.message = None;
                if !q.input_list {
                    q.keyboard = None;
                    q.selected_input = None;
                }
                if q.input_list && !self.testing {
                    q.keyboard = Some(Request::start(h, inputs::choices));
                }
            }
            DISPLAY_PRESETS if q.level.is_some() => q.presets[0] ^= true,
            SOUND_PRESETS if q.audio.sound().is_some() => q.presets[1] ^= true,
            DIM | BRIGHTEN => {
                if let Some(value) = q.level {
                    q.brightness(h, value + if id == DIM { -10 } else { 10 }, self.testing);
                }
            }
            SILENCE | LOUDER => {
                if let Some(value) = q.audio.sound() {
                    q.sound(
                        if id == SILENCE {
                            Command::Mute(!value.muted)
                        } else {
                            Command::Level((value.level + 10).min(100))
                        },
                        self.testing,
                    );
                }
            }
            LEVELS..=27 => {
                let row = (id - LEVELS) / 4;
                let n = 25 * (1 + (id - LEVELS) % 4) as i32;
                if row == 0 {
                    q.brightness(h, n, self.testing);
                } else {
                    q.sound(Command::Level(n), self.testing);
                }
                q.presets[row] = false;
            }
            WIRELESS_PAGE..=AUDIO_PAGE if !self.testing => {
                if id == INPUT_PAGE {
                    if q.input_settings.is_none() {
                        q.input_settings = Some(Request::start(h, inputs::settings));
                    }
                    return;
                }
                let uri = match id {
                    WIRELESS_PAGE => "ms-settings:network-wifi",
                    BLUETOOTH_PAGE => "ms-settings:bluetooth",
                    _ => "ms-settings:sound",
                };
                self.tools_close();
                self.worker.launch(uri.into());
            }
            PREVIOUS | NEXT_PAGE => {
                q.offset = q
                    .offset
                    .saturating_add_signed(if id == PREVIOUS { -1 } else { 1 })
                    .min(q.inputs.len().saturating_sub(INPUT_ROWS));
            }
            id if id >= KEYBOARD && q.input_list && q.selected_input.is_none() => {
                if let Some(choice) = q.inputs.get(id - KEYBOARD) {
                    q.message = None;
                    if self.testing || choice.current {
                        q.input_list = false;
                    } else {
                        let foreground = unsafe { GetForegroundWindow() };
                        let profile = choice.profile;
                        q.selected_input =
                            Some(Request::start(h, move |stop| inputs::activate(foreground, profile, stop)));
                    }
                }
            }
            _ => return,
        }
        redraw(self.windows[TOOLS]);
    }
    pub(crate) fn quick_view(&mut self, c: &Canvas, hits: &mut Hits) {
        c.background(None, 0x192638);
        let Some(q) = self.quick.0.as_ref() else {
            return;
        };
        let hot = self.hover[TOOLS];
        c.bold(rect(19, 9, 235, 36), "快捷设置", 16, 0xffffff);
        c.glyph(rect(282, 9, 33, 36), 0xe711, 13, 0xeaf1ff);
        hits.push((rect(282, 9, 33, 36), A::Close));
        for (i, label, icon, x) in [(WIFI_BUTTON, "Wi-Fi", 0xe701, 13), (BLUETOOTH, "蓝牙", 0xe702, 129)] {
            let state = q.radio_state[i];
            let active = state == radio::State::On;
            let b = rect(x, 48, 111, 65);
            if state.toggle().is_some() && q.switching.is_none() {
                button(c, hits, hot, b, i, if active { 0x305e94 } else { 0x293d56 });
            } else {
                c.fill(b, 11, 0x25364c);
            }
            let circle = rect(x + 8, 64, 33, 33);
            c.fill(circle, 17, if active { 0xf0f6ff } else { 0x405572 });
            c.glyph(circle, icon, 17, if active { 0x325d91 } else { 0xd5e6ff });
            c.bold(rect(x + 47, 57, 62, 23), label, 14, 0xffffff);
            let status = if q.switching == Some(i) { "切换中…" } else { state.label() };
            c.text(rect(x + 47, 80, 62, 20), status, 12, 0xc9dcf6);
        }
        button(c, hits, hot, rect(245, 48, 71, 65), INPUTS, if q.input_list { 0x305e94 } else { 0x293d56 });
        let language = &q.audio.state.language;
        if language.is_empty() || language == "—" {
            c.glyph(rect(245, 55, 71, 27), 0xe765, 17, 0xffffff);
        } else {
            c.center(rect(245, 55, 71, 27), language, 16, 0xffffff);
        }
        c.center(rect(245, 82, 71, 20), "输入法", 12, 0xc9dcf6);
        if q.input_list {
            q.input_view(c, hits, hot);
            return;
        }
        q.level_view(c, hits, hot, 0, 123);
        q.level_view(c, hits, hot, 1, 216);
        let network = &q.audio.state.network;
        let line = rect(14, 304, 302, 29);
        if let Some((note, _)) = q.message {
            c.center(line, note, 12, 0xffdfba);
        } else if network.connected {
            c.glyph(rect(20, 304, 23, 29), if network.wifi { 0xe701 } else { 0xe839 }, 14, 0xaecbf2);
            c.text(rect(48, 304, 120, 29), &network.name, 12, 0xc9dcf6);
            if let Some(ip) = network.address {
                c.center(rect(172, 304, 143, 29), &ip.to_string(), 12, 0xc9dcf6);
            }
        } else if q.sampled {
            c.center(line, "网络未连接", 12, 0xc9dcf6);
        }
        for (index, title) in ["网络", "蓝牙", "输入", "声音"].iter().enumerate() {
            let b = rect(13 + 77 * index as i32, 336, 72, 32);
            button(c, hits, hot, b, WIRELESS_PAGE + index, 0x25364c);
            c.text(rect(b.x + 10, b.y, 39, 32), title, 13, 0xbfd9ff);
            c.glyph(rect(b.x + 46, b.y, 17, 32), 0xe8a7, 11, 0xbfd9ff);
        }
    }
    #[cfg(native_test)]
    pub(crate) fn quick_check(&mut self, base: &Path) {
        assert!(self.testing);
        brightness::check();
        radio::check();
        inputs::check();
        for n in 0..=100 {
            assert_eq!(value_at(value_x(n)), n);
        }
        self.paint(DOCK);
        assert!(self.hits[DOCK].iter().any(|(_, a)| *a == A::DockQuick));
        self.action(DOCK, A::DockQuick);
        self.paint(TOOLS);
        let q = self.quick.0.as_mut().unwrap();
        assert!(q.audio.reader.is_none() && q.display.is_none() && q.radios.is_none());
        assert!(!self.hits[TOOLS]
            .iter()
            .any(|(_, a)| matches!(a, A::DockTool(DISPLAY_SLIDER | SOUND_SLIDER))));
        q.sampled = true;
        q.level = Some(65);
        q.audio.state.sound = Some(Sound { level: 40, muted: false });
        q.audio.state.language = "中".into();
        q.audio.state.network = Network {
            connected: true,
            wifi: true,
            name: "Wi-Fi".into(),
            address: Some(Ipv4Addr::new(192, 0, 2, 1)),
            speed: 100,
        };
        q.radio_state = [radio::State::On, radio::State::Off];
        check::capture(self, base, TOOLS, "dock-quick");
        self.quick_action(WIFI_BUTTON);
        self.quick_action(BLUETOOTH);
        assert_eq!(self.quick.0.as_ref().unwrap().radio_state, [radio::State::Off, radio::State::On]);
        self.quick_action(SILENCE);
        assert!(self.quick.0.as_ref().unwrap().audio.sound().unwrap().muted);
        self.quick_action(LOUDER);
        assert_eq!(self.quick.0.as_ref().unwrap().audio.sound(), Some(Sound { level: 50, muted: false }));
        self.quick_action(DISPLAY_PRESETS);
        self.quick_action(SOUND_PRESETS);
        self.paint(TOOLS);
        for id in LEVELS..=27 {
            assert!(self.hits[TOOLS].iter().any(|(_, a)| *a == A::DockTool(id)));
        }
        self.quick_action(LEVELS + 2);
        self.quick_action(LEVELS + 4);
        let q = self.quick.0.as_ref().unwrap();
        assert_eq!(q.level, Some(75));
        assert_eq!(q.audio.sound().unwrap().level, 25);
        self.paint(TOOLS);
        for slider in [DISPLAY_SLIDER, SOUND_SLIDER] {
            let r = self.hits[TOOLS].iter().find(|(_, a)| *a == A::DockTool(slider)).unwrap().0;
            for (id, x) in [(0x201, 120), (0x200, -20), (0x202, 390)] {
                assert!(self.quick_pointer(&Msg { id, ..Msg::default() }, Point { x, y: r.y + 8 }));
            }
        }
        let q = self.quick.0.as_mut().unwrap();
        assert_eq!(q.level, Some(100));
        assert_eq!(q.audio.sound().unwrap().level, 100);
        assert!(q.slider.is_none());
        self.quick_action(INPUTS);
        self.paint(TOOLS);
        assert!(self.hits[TOOLS].iter().any(|(_, a)| *a == A::DockTool(INPUT_PAGE)));
        assert!(!self.hits[TOOLS].iter().any(|(_, a)| matches!(*a,A::DockTool(id) if id>=KEYBOARD)));
        self.quick_action(INPUTS);
        let q = self.quick.0.as_mut().unwrap();
        q.inputs = (0..8)
            .map(|n| inputs::Choice {
                profile: Default::default(),
                title: format!("键盘 {}", n + 1),
                current: n == 0,
            })
            .collect();
        self.quick_action(INPUTS);
        self.quick_action(NEXT_PAGE);
        self.paint(TOOLS);
        assert!(self.hits[TOOLS].iter().any(|(_, a)| *a == A::DockTool(KEYBOARD + 6)));
        self.quick_action(KEYBOARD + 6);
        assert!(!self.quick.0.as_ref().unwrap().input_list);
        self.action(TOOLS, A::Close);
        assert!(self.quick.0.is_none());
        assert!(!visible(self.windows[TOOLS]));
    }
}
fn button(c: &Canvas, hits: &mut Hits, hot: Action, r: Rect, id: usize, color: u32) {
    let a = A::DockTool(id);
    c.fill(r, 11.min(r.h() / 2), if hot == a { 0x476487 } else { color });
    hits.push((r, a));
}
impl Popup {
    fn input_view(&self, c: &Canvas, hits: &mut Hits, hot: Action) {
        if self.keyboard.is_some() || self.inputs.is_empty() {
            c.center(
                rect(15, 165, 300, 52),
                if self.keyboard.is_some() { "正在读取输入法…" } else { "未找到可用输入法" },
                14,
                0xc9dcf6,
            );
        } else {
            for (row, (index, choice)) in
                self.inputs.iter().enumerate().skip(self.offset).take(INPUT_ROWS).enumerate()
            {
                let b = rect(13, 122 + 34 * row as i32, 303, 31);
                button(c, hits, hot, b, KEYBOARD + index, if choice.current { 0x305e94 } else { 0x293d56 });
                if choice.current {
                    c.glyph(rect(18, b.y, 26, 31), 0xe73e, 13, 0xe1eeff);
                }
                c.text(rect(47, b.y, 254, 31), &choice.title, 13, 0xffffff);
            }
        }
        let mut b = rect(13, 336, 94, 32);
        button(c, hits, hot, b, INPUT_PAGE, 0x25364c);
        c.center(b, "输入设置", 13, 0xbfd9ff);
        if self.selected_input.is_some() || self.message.is_some() {
            let message = self.message.map_or("切换中…", |(msg, _)| msg);
            c.center(rect(111, 335, 204, 33), message, 12, 0xffdfba);
        } else if self.inputs.len() > INPUT_ROWS {
            c.center(
                rect(110, 335, 98, 33),
                &format!("{}–{} / {}", self.offset + 1, self.offset + INPUT_ROWS, self.inputs.len()),
                12,
                0xc9dcf6,
            );
            for (id, icon, x) in [(PREVIOUS, 0xe70e, 214), (NEXT_PAGE, 0xe70d, 270)] {
                b = rect(x, 336, 46, 32);
                button(c, hits, hot, b, id, 0x293d56);
                c.glyph(b, icon, 13, 0xc9dcf6);
            }
        }
    }
    fn level_view(&self, c: &Canvas, hits: &mut Hits, hot: Action, row: usize, y: i32) {
        let display = row == 0;
        let volume = self.audio.sound();
        let muted = !display && volume.is_some_and(|v| v.muted);
        let value = if display { self.level } else { volume.map(|v| v.level) };
        let active = value.is_some();
        let presets = active && self.presets[row];
        let accent = if muted { 0x8193a8 } else { 0x8bc2ff };
        c.fill(rect(13, y, 303, 84), 14, 0x293d56);
        let head = rect(19, y + 4, 291, 31);
        if active {
            button(c, hits, hot, head, DISPLAY_PRESETS + row, 0x293d56);
            c.glyph(rect(282, y + 4, 24, 31), if presets { 0xe70e } else { 0xe70d }, 12, 0xbad5f5);
        }
        c.bold(rect(29, y + 4, 94, 31), if display { "显示器" } else { "声音" }, 14, 0xffffff);
        let status = match value {
            Some(n) if muted => format!("已静音  {n}%"),
            Some(n) => percent(n),
            None if display && self.display.is_some() || !display && !self.sampled => "读取中…".into(),
            None if display => "不支持调节".into(),
            None => "无输出".into(),
        };
        c.center(rect(174, y + 4, 108, 31), &status, 13, 0xc9dcf6);
        if presets {
            for n in 0..4 {
                let b = rect(25 + 71 * n as i32, y + 39, 65, 33);
                let level = 25 * (n as i32 + 1);
                button(
                    c,
                    hits,
                    hot,
                    b,
                    LEVELS + 4 * row + n,
                    if value == Some(level) { 0x305e94 } else { 0x405572 },
                );
                c.center(b, &percent(level), 13, 0xffffff);
            }
            return;
        }
        let first = if display { DIM } else { SILENCE };
        for (offset, x, icon) in [(0, 20, if display { 0xe706 } else { glyph(volume) }), (1, 277, 0xe710)] {
            let b = rect(x, y + 39, 32, 33);
            if active {
                button(c, hits, hot, b, first + offset, 0x293d56);
            }
            c.glyph(b, icon, 17, if active { 0xeaf1ff } else { 0x899bb2 });
        }
        let slider = DISPLAY_SLIDER + row;
        let mid = y + 56;
        c.fill(rect(62, mid - 2, 206, 4), 2, 0x546984);
        if let Some(level) = value {
            let x = value_x(level);
            if x > 62 {
                c.fill(rect(62, mid - 2, x - 62, 4), 2, accent);
            }
            let a = A::DockTool(slider);
            let radius = if self.slider == Some(slider) || hot == a { 9 } else { 7 };
            c.fill(rect(x - radius, mid - radius, radius * 2, radius * 2), radius, 0xf1f6ff);
            hits.push((rect(53, y + 38, 223, 36), a));
        }
    }
}
