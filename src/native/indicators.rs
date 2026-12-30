//! Top-bar device and performance status. Nothing on the paint path opens
//! a device or enters COM. A single worker exists only for a visible bar.
use super::*;
#[path = "dock_quick.rs"]
pub(super) mod dock_quick;
#[path = "wifi_list.rs"]
mod wifi_list;
use crate::com::*;
use std::{net::Ipv4Addr, sync::mpsc, thread, time::Duration};

const INPUT: i32 = 8;
const NETWORK: i32 = 16;
const VOLUME: i32 = 32;
const BATTERY: i32 = 64;
const CPU: i32 = 256;
const MEMORY: i32 = 512;
const ALL: i32 = INPUT | NETWORK | VOLUME | BATTERY | CPU | MEMORY;
const ORDER: [i32; 6] = [BATTERY, VOLUME, NETWORK, INPUT, MEMORY, CPU];

const DISMISS: i32 = -1;
const MUTE: i32 = -2;
const SLIDER: i32 = -3;
const SETTINGS: i32 = -4;
const MIXER: i32 = -5;
const AVAILABLE: i32 = -6;
const WIFI: i32 = -7;
const MONITOR: i32 = -8;
const POWER: i32 = -9;
const START: i32 = 67;
const END: i32 = 300;

#[repr(C)]
#[derive(Default)]
struct Power {
    ac: u8,
    flags: u8,
    percent: u8,
    saver: u8,
    left: u32,
    full: u32,
}
#[repr(C)]
struct Adapter {
    length: u32,
    index: u32,
    next: *const Adapter,
    name: H,
    first: *const Address,
    unused: [H; 5],
    friendly: *const u16,
    physical: [u8; 8],
    mac_len: u32,
    flags: u32,
    mtu: u32,
    kind: u32,
    status: u32,
    ipv6: u32,
    zone: [u32; 16],
    prefix: H,
    tx: u64,
    rx: u64,
    wins: H,
    gateway: H,
}
#[repr(C)]
struct Address {
    head: u64,
    next: *const Address,
    addr: *const u8,
    len: i32,
}
extern "system" {
    fn GetCapture() -> H;
    fn qige_performance(flags: i32, idle: &mut i64, total: &mut i64, cpu: &mut i32, memory: &mut i32);
    fn qige_power_status(value: &mut Power) -> i32;
    fn GetAdaptersAddresses(family: u32, flags: u32, reserved: H, out: *mut Adapter, size: &mut u32) -> u32;
    fn CoCreateInstance(clsid: &Id, outer: H, context: u32, id: &Id, object: &mut H) -> i32;
    fn GetSystemDirectoryW(name: *mut u16, size: u32) -> u32;
    fn GetWindowThreadProcessId(hwnd: H, pid: &mut u32) -> u32;
    fn GetKeyboardLayout(tid: u32) -> H;
    fn GetKeyboardLayoutList(n: i32, layouts: *mut H) -> i32;
    fn GetLocaleInfoW(locale: u32, ty: u32, value: *mut u16, n: i32) -> i32;
}
#[derive(Clone, Debug, PartialEq, Default)]
struct Network {
    connected: bool,
    wifi: bool,
    name: String,
    address: Option<Ipv4Addr>,
    speed: u64,
}
impl Network {
    // Only a local adapter snapshot is used. Never make a connectivity probe.
    fn read() -> Self {
        let mut size = 16 * 1024;
        let mut best = Self::default();
        for _ in 0..3 {
            if size == 0 || size > 4 * 1024 * 1024 {
                break;
            }
            let mut buf = vec![0u64; (size as usize).div_ceil(8)];
            let mut at = buf.as_mut_ptr().cast::<Adapter>();
            // Include gateways, skip anycast, multicast and DNS servers.
            let result = unsafe { GetAdaptersAddresses(0, 0x8e, 0, at, &mut size) };
            if result == 111 {
                continue;
            }
            if result != 0 {
                break;
            }
            unsafe {
                while let Some(row) = at.as_ref() {
                    at = row.next.cast_mut();
                    if row.length < std::mem::size_of::<Adapter>() as u32
                        || row.status != 1
                        || matches!(row.kind, 24 | 131)
                    {
                        continue;
                    }
                    if best.connected && row.gateway == 0 {
                        continue;
                    }
                    let mut link = Self { connected: true, wifi: row.kind == 71, ..Self::default() };
                    if !row.friendly.is_null() {
                        let mut n = 0;
                        while n < 256 && *row.friendly.add(n) != 0 {
                            n += 1;
                        }
                        link.name = String::from_utf16_lossy(std::slice::from_raw_parts(row.friendly, n));
                    }
                    let mut item = row.first;
                    while let Some(a) = item.as_ref() {
                        item = a.next;
                        if a.len >= 16 && !a.addr.is_null() && a.addr.cast::<u16>().read_unaligned() == 2 {
                            link.address =
                                Some(Ipv4Addr::from(a.addr.add(4).cast::<[u8; 4]>().read_unaligned()));
                            break;
                        }
                    }
                    if row.rx != u64::MAX {
                        link.speed = row.rx / 1_000_000;
                    }
                    best = link;
                    if row.gateway != 0 {
                        break;
                    }
                }
            }
            break;
        }
        best
    }
}

#[derive(Clone, Copy, PartialEq, Debug)]
struct Sound {
    level: i32,
    muted: bool,
}
#[derive(Clone, Copy, PartialEq, Debug)]
enum Command {
    Read,
    Level(i32),
    Mute(bool),
}
fn audio(action: Command) -> Option<Sound> {
    const CLASS: Id = iid(0xbcde0395_e52f_467c_8e3d_c4579291692e);
    const ENUM: Id = iid(0xa95664d2_9614_4f35_a746_de8db63617e6);
    const ENDPOINT: Id = iid(0x5cdf2c82_841e_4546_9722_0cf74078229a);
    let devices = Com::out(|out| unsafe { CoCreateInstance(&CLASS, 0, 1, &ENUM, out) })?;
    // eRender / eMultimedia. Reopen for each sample to follow device changes.
    let device = Com::out(|out| method!(devices.0,4,i32=>0,i32=>1,*mut H=>out))?;
    let volume = Com::out(|out| method!(device.0,3,*const Id=>&ENDPOINT,u32=>23,H=>0,*mut H=>out))?;
    let mut v = 0f32;
    let mut mute = 0;
    let status = match action {
        Command::Read => 0,
        Command::Level(n) => {
            if method!(volume.0,7,f32=>n.clamp(0,100) as f32/100.,H=>0) < 0 {
                return None;
            }
            method!(volume.0,14,i32=>0,H=>0)
        }
        Command::Mute(on) => method!(volume.0,14,i32=>i32::from(on),H=>0),
    };
    if status < 0
        || method!(volume.0,9,*mut f32=>&mut v) < 0
        || method!(volume.0,15,*mut i32=>&mut mute) < 0
        || !v.is_finite()
    {
        None
    } else {
        Some(Sound { level: (v.clamp(0., 1.) * 100.).round() as i32, muted: mute != 0 })
    }
}
fn locale(hkl: H, kind: u32) -> String {
    let mut name = [0u16; 128];
    if unsafe { GetLocaleInfoW(hkl as u16 as u32, kind, name.as_mut_ptr(), 128) } > 0 {
        string(&name)
    } else {
        String::new()
    }
}
fn short(code: &str) -> String {
    match code {
        "zh" => "中".into(),
        "" => "—".into(),
        _ => code.to_ascii_uppercase(),
    }
}
fn layouts() -> Vec<(H, String)> {
    let mut keys = [0; 128];
    let n = unsafe { GetKeyboardLayoutList(128, keys.as_mut_ptr()) }.clamp(0, 128) as usize;
    keys[..n]
        .iter()
        .copied()
        .filter(|&h| h != 0)
        .map(|h| {
            let mut name = [0; 256];
            let title = if unsafe { crate::system_ui::qige_keyboard_name(h, name.as_mut_ptr(), 256) } == 1 {
                string(&name)
            } else {
                locale(h, 2)
            };
            let title = if title.is_empty() { format!("键盘 {:04X}", h as u16) } else { title };
            (h, title)
        })
        .collect()
}

#[derive(Clone, Debug, PartialEq)]
struct State {
    cpu: i32,
    memory: i32,
    network: Network,
    sound: Option<Sound>,
    battery: Option<(u8, bool)>,
    language: String,
    layout: H,
    keys: Vec<(H, String)>,
}
impl Default for State {
    fn default() -> Self {
        Self {
            cpu: -1,
            memory: -1,
            network: Network::default(),
            sound: None,
            battery: None,
            language: "—".into(),
            layout: 0,
            keys: vec![],
        }
    }
}
fn battery(status: &Power) -> Option<(u8, bool)> {
    (status.flags & 128 == 0 && status.percent <= 100).then_some((status.percent, status.flags & 8 != 0))
}
fn sample(flags: i32, rx: mpsc::Receiver<Command>, tx: mpsc::SyncSender<State>) {
    let mut idle = 0;
    let mut total = 0;
    let mut previous = None;
    let mut state = State::default();
    let mut count = 0u32;
    let mut command = Command::Read;
    let com = flags & VOLUME != 0 && unsafe { CoInitializeEx(0, 0) >= 0 };
    loop {
        if command == Command::Read && flags & INPUT != 0 {
            let mut pid = 0;
            let tid = unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut pid) };
            if tid != 0 && pid != std::process::id() {
                let layout = unsafe { GetKeyboardLayout(tid) };
                if layout != 0 && layout != state.layout {
                    state.layout = layout;
                    state.language = short(&locale(layout, 0x59));
                }
            }
            if command == Command::Read && count % 12 == 0 {
                state.keys = layouts();
            }
        }
        if command == Command::Read && count % 2 == 0 && flags & (CPU | MEMORY) != 0 {
            unsafe {
                qige_performance(flags >> 8 & 3, &mut idle, &mut total, &mut state.cpu, &mut state.memory);
            }
        }
        if command == Command::Read && count % 4 == 0 && flags & NETWORK != 0 {
            state.network = Network::read();
        }
        if command == Command::Read && count % 6 == 0 && flags & BATTERY != 0 {
            let mut power = Power::default();
            state.battery =
                if unsafe { qige_power_status(&mut power) } != 0 { battery(&power) } else { None };
        }
        if com && (count % 2 == 0 || command != Command::Read) {
            state.sound = audio(command);
        }
        if previous.as_ref() != Some(&state) {
            match tx.try_send(state.clone()) {
                Ok(()) => previous = Some(state.clone()),
                Err(mpsc::TrySendError::Disconnected(_)) => break,
                Err(mpsc::TrySendError::Full(_)) => previous = None,
            }
        }
        let interval = if flags & INPUT != 0 {
            500
        } else if flags & (CPU | MEMORY | VOLUME) != 0 {
            1000
        } else {
            2000
        };
        command = match rx.recv_timeout(Duration::from_millis(interval)) {
            Ok(action) => action,
            Err(mpsc::RecvTimeoutError::Timeout) => Command::Read,
            Err(mpsc::RecvTimeoutError::Disconnected) => break,
        };
        if command == Command::Read {
            count = count.wrapping_add((interval / 500) as u32);
        }
    }
    if com {
        unsafe {
            CoUninitialize();
        }
    }
}
struct Reader {
    flags: i32,
    rx: mpsc::Receiver<State>,
    cmd: mpsc::SyncSender<Command>,
}
impl Reader {
    fn new(flags: i32) -> Self {
        let (cmd, inbox) = mpsc::sync_channel(2);
        let (tx, rx) = mpsc::sync_channel(1);
        thread::spawn(move || sample(flags, inbox, tx));
        Self { flags, rx, cmd }
    }
}
#[derive(Default)]
pub(super) struct Indicators {
    wifi: Option<Box<wifi_list::List>>,
    reader: Option<Reader>,
    state: State,
    popup: i32,
    dragging: bool,
    desired: Option<(Sound, Instant)>,
    pending: Option<Command>,
}
fn percent(n: i32) -> String {
    if (0..=100).contains(&n) {
        format!("{n}%")
    } else {
        "—".into()
    }
}
fn width(id: i32, compact: bool) -> i32 {
    match (id, compact) {
        (INPUT, false) => 61,
        (INPUT, true) => 34,
        (CPU | MEMORY, false) => 88,
        (CPU | MEMORY, true) => 44,
        (BATTERY, false) => 71,
        (BATTERY, true) => 43,
        (_, false) => 35,
        _ => 29,
    }
}
fn glyph(sound: Option<Sound>) -> u32 {
    match sound {
        Some(Sound { level: 1..=33, muted: false }) => 0xe993,
        Some(Sound { level: 34..=66, muted: false }) => 0xe994,
        Some(Sound { level: 67..=100, muted: false }) => 0xe995,
        _ => 0xe74f,
    }
}
fn cell(p: u8, charging: bool) -> u32 {
    if p == 100 {
        if charging {
            0xea93
        } else {
            0xe83f
        }
    } else {
        (if charging { 0xe85a } else { 0xe850 }) + (p / 10) as u32
    }
}
fn slider_value(x: i32) -> i32 {
    ((x.clamp(START, END) - START) * 100 + (END - START) / 2) / (END - START)
}
fn knob(level: i32) -> i32 {
    START + ((END - START) * level.clamp(0, 100) + 50) / 100
}
impl Indicators {
    fn sound(&self) -> Option<Sound> {
        self.desired.map(|(s, _)| s).or(self.state.sound)
    }
    fn queue(&mut self, command: Command) {
        let Some(sound) = self.sound() else { return };
        let next = match command {
            Command::Level(level) => Sound { level, muted: false },
            Command::Mute(muted) => Sound { muted, ..sound },
            Command::Read => return,
        };
        if next == sound {
            return;
        }
        self.desired = Some((next, Instant::now()));
        self.pending = Some(command);
        self.flush();
    }
    fn flush(&mut self) {
        if let (Some(reader), Some(command)) = (&self.reader, self.pending) {
            if reader.cmd.try_send(command).is_ok() {
                self.pending = None;
            }
        }
    }
    fn items(&self, flags: i32, compact: bool) -> impl Iterator<Item = (i32, i32)> {
        let present = self.state.battery.is_some();
        ORDER
            .into_iter()
            .filter(move |&id| flags & id != 0 && (id != BATTERY || present))
            .map(move |id| (id, width(id, compact)))
    }
}
impl App {
    pub(super) fn indicator_tick(&mut self) {
        if self.testing {
            return;
        }
        let flags = self.bar_flags() & ALL;
        let shown = visible(self.windows[BAR]);
        self.network_tick(shown && flags & NETWORK != 0);
        let popup = self.windows[STATUS];
        if self.indicators.popup != 0
            && (!shown
                || self.indicators.popup & flags == 0
                || !visible(popup)
                || unsafe { GetForegroundWindow() } != popup)
        {
            self.close_status();
        }
        let view = &mut self.indicators;
        if flags == 0 || !shown {
            if view.reader.is_some() {
                *view = Indicators::default();
            }
            return;
        }
        if view.reader.as_ref().is_none_or(|r| r.flags != flags) {
            view.reader = Some(Reader::new(flags));
        }
        view.flush();
        let mut dirty = false;
        if let Some(reader) = &view.reader {
            while let Ok(status) = reader.rx.try_recv() {
                if status != view.state {
                    view.state = status;
                    dirty = true;
                }
            }
        }

        if !view.dragging
            && view.desired.is_some_and(|(s, t)| {
                view.state.sound == Some(s) || t.elapsed() > Duration::from_millis(1500)
            })
        {
            view.desired = None;
            dirty = true;
        }
        if dirty {
            redraw(self.windows[BAR]);
            if view.popup != 0 {
                redraw(popup);
            }
        }
    }
    pub(super) fn indicator_width(&self, flags: i32, compact: bool) -> i32 {
        self.indicators.items(flags, compact).map(|(_, w)| w).sum()
    }
    pub(super) fn rail_count(&self, flags: i32) -> i32 {
        self.indicators.items(flags, false).count() as i32
    }
    pub(super) fn status_anchor(&self) -> Action {
        A::Indicator(self.indicators.popup)
    }
    pub(super) fn indicators(
        &self,
        c: &Canvas,
        hits: &mut Hits,
        flags: i32,
        mut end: i32,
        compact: bool,
        rail_step: i32,
    ) -> i32 {
        let state = &self.indicators.state;
        const FG: u32 = 0xffffff;
        const DIM: u32 = 0xc1d0e0;
        let clear = self.root.cfg().flag("ClearTopBar");
        let shadow = |b: Rect| rect(b.x + 1, b.y + 1, b.w(), b.h());
        let label = |b: Rect, s: &str, size: i32, color: u32| {
            if clear {
                c.center(shadow(b), s, size, 0x1e2c40);
            }
            c.center(b, s, size, color);
        };
        let symbol = |b: Rect, icon: u32, size: i32, color: u32| {
            if clear {
                c.glyph(shadow(b), icon, size, 0x1e2c40);
            }
            c.glyph(b, icon, size, color);
        };
        let side = rail_step > 0;
        let compact = compact && !side;
        for (id, width) in self.indicators.items(flags, compact) {
            end -= if side { rail_step } else { width };
            let b = if side { rect(0, end, c.w, rail_step) } else { rect(end, 0, width, c.h) };
            let x = b.x + (b.w() - width) / 2;
            let a = A::Indicator(id);
            if self.hover[BAR] == a
                || id == self.indicators.popup
                || id == NETWORK && self.indicators.wifi.is_some()
            {
                c.tint(b.inset(1), 8, 0xffffff, 48);
            }
            hits.push((b, a));
            match id {
                INPUT => {
                    if compact {
                        label(b, &state.language, 13, FG)
                    } else {
                        symbol(rect(x + 2, b.y, 25, b.h()), 0xe765, 16, FG);
                        label(rect(x + 25, b.y, width - 25, b.h()), &state.language, 13, FG);
                    }
                }
                NETWORK => {
                    let n = &state.network;
                    symbol(b, if n.wifi { 0xe701 } else { 0xe774 }, 17, if n.connected { FG } else { DIM });
                    if !n.connected {
                        symbol(b, 0xe711, 14, FG);
                    }
                }
                VOLUME => symbol(
                    b,
                    glyph(self.indicators.sound()),
                    17,
                    if self.indicators.sound().is_none() { DIM } else { FG },
                ),
                BATTERY => {
                    let (n, charging) = state.battery.unwrap_or_default();
                    let text = percent(n as i32);
                    if compact {
                        symbol(rect(end, 0, width, 17), cell(n, charging), 15, FG);
                        label(rect(end, 15, width, 18), &text, 11, FG);
                    } else {
                        symbol(rect(x, b.y, 26, b.h()), cell(n, charging), 17, FG);
                        label(rect(x + 25, b.y, width - 25, b.h()), &text, 13, FG);
                    }
                }
                _ => {
                    let (name, value) = if id == CPU { ("CPU", state.cpu) } else { ("内存", state.memory) };
                    if compact {
                        label(rect(end, 0, width, 17), name, 11, DIM);
                        label(rect(end, 15, width, 18), &percent(value), 11, FG);
                    } else {
                        label(b, &format!("{name}  {}", percent(value)), 13, FG);
                    }
                }
            }
        }
        end
    }

    fn stop_slider(&mut self) {
        if self.indicators.dragging {
            self.indicators.dragging = false;
            if !self.testing && unsafe { GetCapture() } == self.windows[STATUS] {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
    }
    fn close_status(&mut self) {
        self.stop_slider();
        self.indicators.popup = 0;
        if visible(self.windows[STATUS]) {
            hide(self.windows[STATUS]);
        }
        self.hits[STATUS].clear();
        self.hover[STATUS] = A::None;
        redraw(self.windows[BAR]);
    }
    fn show_status(&mut self, id: i32) {
        if self.indicators.popup == id && visible(self.windows[STATUS]) {
            self.close_status();
            return;
        }
        self.stop_slider();
        self.indicators.popup = id;
        self.hits[STATUS].clear();
        self.hover[STATUS] = A::None;
        if !self.open_auxiliary(STATUS) {
            self.indicators.popup = 0;
        }
        redraw(self.windows[BAR]);
    }
    fn adjust_sound(&mut self, cmd: Command) {
        if self.indicators.popup != VOLUME {
            return;
        }
        if !self.testing && (self.indicators.reader.is_none() || !visible(self.windows[STATUS])) {
            return;
        }
        self.indicators.queue(cmd);
        redraw(self.windows[STATUS]);
        redraw(self.windows[BAR]);
    }
    pub(super) fn status_pointer(&mut self, i: usize, id: u32, p: Point) -> bool {
        if i != STATUS || self.indicators.popup != VOLUME {
            return false;
        }
        match id {
            0x201 if self.hit(i, p) == A::Indicator(SLIDER) && self.indicators.sound().is_some() => {
                if !self.testing {
                    unsafe {
                        SetCapture(self.windows[STATUS]);
                    }
                }
                self.indicators.dragging = true;
                self.adjust_sound(Command::Level(slider_value(p.x)));
            }
            0x200 | 0x202 if self.indicators.dragging => {
                self.adjust_sound(Command::Level(slider_value(p.x)));
                if id == 0x202 {
                    self.stop_slider();
                }
            }
            0x215 if self.indicators.dragging => self.stop_slider(),
            _ => return false,
        }
        true
    }
    fn status_action(&mut self, id: i32) {
        let kind = self.indicators.popup;
        if kind == 0 || !visible(self.windows[STATUS]) {
            return;
        }
        match (kind, id) {
            (_, DISMISS) => self.close_status(),
            (NETWORK, AVAILABLE) if !self.testing => self.network_open(),
            (VOLUME, MUTE) => {
                if let Some(s) = self.indicators.sound() {
                    self.adjust_sound(Command::Mute(!s.muted));
                }
            }
            (CPU | MEMORY, SETTINGS | MONITOR) if !self.testing => {
                self.close_status();
                let mut dir = [0u16; 32768];
                let n = unsafe { GetSystemDirectoryW(dir.as_mut_ptr(), 32768) };
                if (1..32768).contains(&n) {
                    let name = if id == MONITOR { "resmon.exe" } else { "Taskmgr.exe" };
                    self.worker.launch(format!("{}\\{name}", string(&dir)));
                }
            }
            _ if !self.testing => {
                if let Some(uri) = page(kind, id) {
                    self.close_status();
                    self.worker.launch(uri.into());
                }
            }
            _ => {}
        }
    }
    pub(super) fn status_view(&mut self, c: &Canvas, hits: &mut Hits) {
        const FG: u32 = 0xffffff;
        const SOFT: u32 = 0xdbe7f7;
        const ACTIVE: u32 = 0x84e9c2;
        let view = &self.indicators;
        let s = &view.state;
        let hot = self.hover[STATUS];
        let kind = view.popup;
        let mut progress = None;
        let (name, icon, value) = match kind {
            VOLUME => {
                let text = match view.sound() {
                    Some(v) if v.muted => format!("已静音   {}%", v.level),
                    Some(v) => percent(v.level),
                    None => "无音频输出".into(),
                };
                ("音量", 0xe767, text)
            }
            NETWORK => (
                "网络",
                if s.network.wifi { 0xe701 } else { 0xe774 },
                if s.network.connected { "已连接".into() } else { "未连接".into() },
            ),
            CPU | MEMORY => {
                let (label, n) = if kind == CPU { ("CPU 占用", s.cpu) } else { ("内存占用", s.memory) };
                progress = Some(n);
                (label, 0xe9d9, if n < 0 { "读取中…".into() } else { percent(n) })
            }
            BATTERY => {
                let (n, charging) = s.battery.unwrap_or_default();
                progress = Some(n as i32);
                ("电池电量", cell(n, charging), format!("{}{n}%", if charging { "充电中   " } else { "" }))
            }
            _ => return,
        };
        c.box_at(rect(0, 0, c.w, c.h), 16, 0x344862, 0x637993);
        c.glyph(rect(12, 10, 29, 30), icon, 18, FG);
        c.bold(rect(47, 10, 112, 30), name, 15, FG);
        c.center(
            rect(161, 10, 119, 30),
            &value,
            14,
            if kind == NETWORK && s.network.connected { ACTIVE } else { SOFT },
        );
        let close = rect(285, 9, 32, 32);
        if hot == A::Indicator(DISMISS) {
            c.fill(close, 10, 0x526984);
        }
        c.glyph(close, 0xe711, 12, FG);
        hits.push((close, A::Indicator(DISMISS)));
        if kind == VOLUME {
            if let Some(sound) = view.sound() {
                let mute = rect(14, 51, 37, 37);
                c.fill(mute, 12, if hot == A::Indicator(MUTE) { 0x657d99 } else { 0x475e79 });
                c.glyph(mute, glyph(Some(sound)), 18, FG);
                hits.push((mute, A::Indicator(MUTE)));
                let x = knob(sound.level);
                let accent = if sound.muted { 0xa8b9cc } else { 0x9ed7ff };
                c.fill(rect(START, 67, END - START, 6), 3, 0x70849c);
                if x > START {
                    c.fill(rect(START, 67, x - START, 6), 3, accent);
                }
                let r = if view.dragging || hot == A::Indicator(SLIDER) { 10 } else { 8 };
                c.fill(rect(x - r, 70 - r, r * 2, r * 2), r, FG);
                c.fill(rect(x - 4, 66, 8, 8), 4, 0x3674ba);
                hits.push((rect(55, 50, 258, 40), A::Indicator(SLIDER)));
            } else {
                c.text(rect(19, 49, 292, 40), "请在声音设置中选择输出设备", 13, SOFT);
            }
        } else if kind == NETWORK {
            let n = &s.network;
            if n.connected {
                c.bold(rect(19, 46, 292, 22), if n.name.is_empty() { "当前网络" } else { &n.name }, 14, FG);
                let mut info = n.address.map(|v| v.to_string()).unwrap_or_default();
                if n.speed > 0 {
                    if !info.is_empty() {
                        info.push_str("   ·   ");
                    }
                    info.push_str(&format!("{} Mbps", n.speed));
                }
                c.text(rect(19, 68, 292, 22), &info, 13, SOFT);
            } else {
                c.text(rect(19, 50, 292, 36), "打开可用网络，选择要连接的网络", 13, SOFT);
            }
        } else if let Some(n) = progress {
            c.fill(rect(20, 66, 290, 7), 4, 0x6d839b);
            if n > 0 {
                c.fill(rect(20, 66, 290 * n.min(100) / 100, 7), 4, 0x9ed7ff);
            }
        }
        c.fill(rect(17, 96, 296, 1), 0, 0x566b85);
        let options: &[(i32, u32, &str)] = match kind {
            VOLUME => &[(SETTINGS, 0xe713, "声音设置"), (MIXER, 0xe9e9, "音量合成器")],
            NETWORK => &[
                (AVAILABLE, 0xe774, "可用网络"),
                (WIFI, 0xe701, "Wi-Fi 设置"),
                (SETTINGS, 0xe713, "网络设置"),
            ],
            CPU | MEMORY => &[(SETTINGS, 0xe9d9, "任务管理器"), (MONITOR, 0xe9f9, "资源监视器")],
            _ => &[(SETTINGS, 0xe713, "电源和电池"), (POWER, 0xe945, "节电设置")],
        };
        let w = 308 / options.len() as i32;
        for (j, &(id, icon, text)) in options.iter().enumerate() {
            let b = rect(11 + j as i32 * w, 105, w - 3, 39);
            let a = A::Indicator(id);
            c.fill(b, 10, if hot == a { 0x577493 } else { 0x405671 });
            c.glyph(rect(b.x + 3, b.y, 28, b.h()), icon, 15, SOFT);
            c.text(rect(b.x + 32, b.y, b.w() - 35, b.h()), text, 13, FG);
            hits.push((b, a));
        }
    }
    pub(super) fn indicator_action(&mut self, id: i32) {
        if id < 0 {
            self.status_action(id);
            return;
        }
        if self.testing || !ORDER.contains(&id) || self.bar_flags() & id == 0 {
            return;
        }
        self.network_close();
        if id != INPUT {
            self.show_status(id);
            return;
        }
        if self.indicators.popup != 0 {
            self.close_status();
        }
        let foreground = unsafe { GetForegroundWindow() };
        let s = &self.indicators.state;
        let mut rows = Vec::new();
        for (i, (layout, name)) in s.keys.iter().enumerate() {
            rows.push((100 + i as u32, format!("{}  {name}", if s.layout == *layout { "✓" } else { " " })));
        }
        if !rows.is_empty() {
            rows.push((0, String::new()));
        }
        rows.push((1, "输入设置".into()));
        let selection = menu(self.windows[BAR], &rows);
        if selection == 1 {
            self.worker.launch("ms-settings:typing".into());
            return;
        }
        let Some(layout) = selection.checked_sub(100).and_then(|n| s.keys.get(n as usize)) else { return };
        let mut pid = 0;
        unsafe {
            if foreground != 0
                && GetWindowThreadProcessId(foreground, &mut pid) != 0
                && pid != std::process::id()
                && GetForegroundWindow() == foreground
            {
                PostMessageW(foreground, 0x50, 0, layout.0);
            }
        }
    }
    #[cfg(native_test)]
    pub(super) fn indicator_check(&mut self) {
        assert!(self.testing);
        check();
        let old = std::mem::take(&mut self.indicators);
        self.indicators.state.battery = Some((83, true));
        assert_eq!(self.indicator_width(ALL | 128, false), 378);
        assert_eq!(self.indicator_width(ALL, true), 223);
        for id in ORDER {
            self.indicator_action(id);
        }
        self.indicator_tick();
        assert!(self.indicators.reader.is_none());
        // The harness owns an isolated desktop. Seed the popup directly,
        // never starting the reader or changing the machine's mixer.
        self.indicators.state.sound = Some(Sound { level: 30, muted: true });
        self.show_status(VOLUME);
        self.paint(STATUS);
        assert!(self.status_pointer(STATUS, 0x201, Point { x: START, y: 70 }));
        assert!(self.status_pointer(STATUS, 0x200, Point { x: knob(60), y: 70 }));
        assert_eq!(self.indicators.sound(), Some(Sound { level: 60, muted: false }));
        assert!(self.status_pointer(STATUS, 0x202, Point { x: END + 15, y: 82 }));
        self.indicator_action(MUTE);
        assert_eq!(self.indicators.sound(), Some(Sound { level: 100, muted: true }));
        assert!(!self.indicators.dragging && self.indicators.reader.is_none());
        self.show_status(NETWORK);
        self.paint(STATUS);
        for id in [AVAILABLE, WIFI, SETTINGS] {
            assert!(self.hits[STATUS].iter().any(|(_, a)| *a == A::Indicator(id)));
            self.indicator_action(id);
        }
        self.indicator_action(DISMISS);
        assert!(!visible(self.windows[STATUS]));
        self.indicators = old;
    }
}
fn page(id: i32, n: i32) -> Option<&'static str> {
    match (id, n) {
        (NETWORK, SETTINGS) => Some("ms-settings:network-status"),
        (NETWORK, AVAILABLE) => Some("ms-availablenetworks:"),
        (NETWORK, WIFI) => Some("ms-settings:network-wifi"),
        (VOLUME, SETTINGS) => Some("ms-settings:sound"),
        (VOLUME, MIXER) => Some("ms-settings:apps-volume"),
        (BATTERY, SETTINGS) => Some("ms-settings:powersleep"),
        (BATTERY, POWER) => Some("ms-settings:batterysaver"),
        _ => None,
    }
}
#[cfg(native_test)]
pub(super) fn check() {
    let mut v = Indicators::default();
    assert_eq!(v.items(ALL, false).count(), 5);
    assert_eq!(v.items(128, false).count(), 0);
    assert_eq!(v.items(127, false).map(|(i, _)| i).collect::<Vec<_>>(), [VOLUME, NETWORK, INPUT]);
    assert_eq!(battery(&Power { flags: 128, ..Default::default() }), None);
    assert_eq!(battery(&Power { percent: 255, ..Default::default() }), None);
    v.state.battery = battery(&Power { percent: 83, flags: 8, ..Default::default() });
    assert_eq!(v.state.battery, Some((83, true)));
    assert_eq!(cell(100, true), 0xea93);
    assert_eq!(v.items(ALL, false).map(|(i, _)| i).collect::<Vec<_>>(), ORDER);
    let sound = Sound { level: 98, muted: false };
    assert_eq!(glyph(Some(sound)), 0xe995);
    v.state.sound = Some(sound);
    for n in 0..=100 {
        assert_eq!(slider_value(knob(n)), n);
    }
    assert_eq!(slider_value(i32::MIN), 0);
    assert_eq!(slider_value(i32::MAX), 100);
    v.queue(Command::Mute(true));
    assert!(v.sound().unwrap().muted);
    v.queue(Command::Level(23));
    assert_eq!(v.sound(), Some(Sound { level: 23, muted: false }));
    assert_eq!(page(VOLUME, MIXER), Some("ms-settings:apps-volume"));
    assert_eq!(page(VOLUME, AVAILABLE), None);
    assert_eq!(short("zh"), "中");
    assert_eq!(short("en"), "EN");
    assert_eq!(percent(-1), "—");
    assert_eq!(page(NETWORK, WIFI), Some("ms-settings:network-wifi"));
    assert_eq!(page(128, 1), None);
    for compact in [false, true] {
        assert_eq!(v.items(ALL, compact).map(|(_, w)| w).sum::<i32>(), if compact { 223 } else { 378 });
    }
}
