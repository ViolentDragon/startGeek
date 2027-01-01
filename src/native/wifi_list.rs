//! The network flyout opens only through “可用网络”. A pending confirmation
//! keeps the exact adapter, raw SSID and profile selected by the user.
use super::*;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    Arc,
};
#[path = "wifi_native.rs"]
mod native;

type Guid = [u32; 4];
#[derive(Clone, Default, Eq, PartialEq)]
struct Row {
    adapter: Guid,
    name: String,
    ssid: Vec<u8>,
    profile: Vec<u16>,
    connected: bool,
    usable: bool,
    secure: bool,
    quality: u32,
    auth: u32,
    cipher: u32,
}
impl Row {
    fn saved(&self) -> bool {
        !self.profile.is_empty()
    }
    fn same(&self, r: &Self) -> bool {
        self.adapter == r.adapter
            && self.ssid == r.ssid
            && self.auth == r.auth
            && self.cipher == r.cipher
            && self.secure == r.secure
    }
    fn needs_windows(&self) -> bool {
        !self.saved() && (self.secure || self.auth != 1 || self.cipher != 0)
    }
    fn description(&self) -> String {
        let title = if self.connected {
            "已连接"
        } else if self.saved() {
            "已保存"
        } else if !self.secure {
            "开放"
        } else {
            match self.auth {
                7 => "WPA2",
                9 => "WPA3",
                _ => "已加密",
            }
        };
        format!("{title}  ·  {}%", self.quality)
    }
}
fn sorted(mut rows: Vec<Row>) -> Vec<Row> {
    rows.sort_by_key(|r| (!r.connected, !r.saved(), std::cmp::Reverse(r.quality)));
    let mut seen = std::collections::HashSet::new();
    rows.retain(|r| seen.insert((r.ssid.clone(), r.auth, r.cipher, r.secure)));
    rows.sort_by(|l, r| {
        r.connected.cmp(&l.connected).then(r.quality.cmp(&l.quality)).then(l.name.cmp(&r.name))
    });
    rows
}
#[derive(Clone, Copy, PartialEq)]
enum Kind {
    List,
    Refresh,
    Connect,
    Disconnect,
    Forget,
}
impl Kind {
    fn label(self) -> &'static str {
        match self {
            Self::List => "正在读取 Wi-Fi…",
            Self::Refresh => "正在搜索 Wi-Fi…",
            Self::Connect => "正在连接…",
            Self::Disconnect => "正在断开…",
            Self::Forget => "正在忘记网络…",
        }
    }
}
fn can_change(kind: Kind, target: &Row, rows: &[Row]) -> bool {
    let mut found = false;
    for r in rows.iter().filter(|r| r.adapter == target.adapter && r.profile == target.profile) {
        if !target.same(r) {
            if target.saved() {
                return false;
            }
            continue;
        }
        if r.connected != target.connected {
            return false;
        }
        found |= match kind {
            Kind::Forget => target.saved() && !r.connected,
            Kind::Connect => !r.connected && r.usable && !target.needs_windows(),
            Kind::Disconnect => r.connected,
            _ => false,
        };
    }
    found
}

const BACK: usize = 0;
const REFRESH: usize = 1;
const WINDOW: usize = 2;
const PREV: usize = 3;
const NEXT: usize = 4;
const JOIN: usize = 5;
const LEAVE: usize = 6;
const FORGET: usize = 7;
const CANCEL: usize = 8;
const CONFIRM: usize = 9;
const ROW: usize = 20;
const LIMIT: usize = 6;

struct Job {
    stop: Arc<AtomicBool>,
    rx: mpsc::Receiver<Result<Vec<Row>, &'static str>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}
#[derive(Default)]
pub(super) struct List {
    job: Option<Job>,
    rows: Vec<Row>,
    note: &'static str,
    selected: Option<usize>,
    confirm: Option<Row>,
    offset: usize,
}
impl List {
    fn range_label(&self) -> String {
        let count = self.rows.len();
        format!("{}–{}/{}", self.offset + 1, (self.offset + LIMIT).min(count), count)
    }
    fn start(&mut self, kind: Kind, target: Option<Row>, testing: bool) {
        self.confirm = None;
        self.selected = None;
        self.note = kind.label();
        if testing {
            if let Some(row) = target {
                if can_change(kind, &row, &self.rows) {
                    for item in &mut self.rows {
                        if kind == Kind::Connect && item.adapter == row.adapter {
                            item.connected = item.same(&row);
                        }
                        if item.same(&row) {
                            if kind == Kind::Forget {
                                item.profile.clear();
                            }
                            if kind == Kind::Disconnect {
                                item.connected = false;
                            }
                        }
                    }
                }
            }
            self.note = "";
            return;
        }
        let (tx, rx) = mpsc::sync_channel(1);
        let stop = Arc::new(AtomicBool::new(false));
        let cancel = stop.clone();
        let _ = thread::Builder::new().name("Wi-Fi".into()).spawn(move || {
            if !cancel.load(Ordering::Acquire) {
                let _ = tx.send(native::run(kind, target, &cancel));
            }
        });
        self.job = Some(Job { stop, rx });
    }
    fn tick(&mut self) -> bool {
        let Some(job) = &self.job else {
            return false;
        };
        let result = match job.rx.try_recv() {
            Ok(result) => result,
            Err(mpsc::TryRecvError::Empty) => return false,
            Err(_) => Err("无法启动网络服务"),
        };
        self.job = None;
        self.offset = 0;
        match result {
            Ok(rows) => {
                self.note =
                    if rows.is_empty() { "未找到 Wi-Fi，请打开无线网络后刷新" } else { "" };
                self.rows = rows;
            }
            Err(note) => {
                self.rows.clear();
                self.note = note;
            }
        }
        true
    }
}
impl App {
    pub(super) fn network_open(&mut self) {
        // The network rows have a 13 DIP gutter on both sides. Clamp this
        // flyout directly at the bar anchor, including on vertical bars.
        let b = self.bar_card_bounds(330, 474);
        self.close_status();
        if !self.ensure_window(WIFI_LIST) {
            return;
        }
        let h = self.windows[WIFI_LIST];
        position(h, b, scale(16, self.dpi), true);
        let mut list = Box::<List>::default();
        list.start(Kind::List, None, self.testing);
        self.indicators.wifi = Some(list);
        show(h, !self.testing);
        redraw(self.windows[BAR]);
    }
    pub(crate) fn network_close(&mut self) {
        if self.indicators.wifi.take().is_none() {
            return;
        }
        hide(self.windows[WIFI_LIST]);
        self.hits[WIFI_LIST].clear();
        self.hover[WIFI_LIST] = A::None;
        redraw(self.windows[BAR]);
    }
    pub(crate) fn network_escape(&mut self) {
        if self.indicators.wifi.as_ref().is_some_and(|l| l.confirm.is_some()) {
            self.network_action(CANCEL);
        } else {
            self.network_close();
        }
    }
    pub(super) fn network_tick(&mut self, enabled: bool) {
        let Some(list) = self.indicators.wifi.as_mut() else {
            return;
        };
        let h = self.windows[WIFI_LIST];
        if !enabled || !visible(h) || unsafe { GetForegroundWindow() } != h {
            self.network_close();
        } else if list.tick() {
            redraw(h);
        }
    }
    pub(crate) fn network_pointer(&mut self, m: &Msg, _: Point) -> bool {
        if m.id != 0x20a {
            return false;
        }
        self.network_action(if (m.w >> 16) as i16 > 0 { PREV } else { NEXT });
        true
    }
    pub(crate) fn network_action(&mut self, id: usize) {
        let Some(list) = self.indicators.wifi.as_mut() else {
            return;
        };
        let h = self.windows[WIFI_LIST];
        if !visible(h) || !self.testing && unsafe { GetForegroundWindow() } != h {
            return;
        }
        let target = list.selected.and_then(|i| list.rows.get(i));
        if list.confirm.is_some() {
            match id {
                CANCEL => list.confirm = None,
                CONFIRM if target == list.confirm.as_ref() => {
                    let row = list.confirm.take();
                    list.start(Kind::Forget, row, self.testing);
                }
                _ => return,
            }
        } else if id == BACK {
            self.network_close();
            self.show_status(NETWORK);
            return;
        } else if list.job.is_none() {
            match id {
                REFRESH => list.start(Kind::Refresh, None, self.testing),
                PREV | NEXT => {
                    list.offset = list
                        .offset
                        .saturating_add_signed(if id == PREV { -1 } else { 1 })
                        .min(list.rows.len().saturating_sub(LIMIT));
                    if list.selected.is_some_and(|n| n < list.offset || n >= list.offset + LIMIT) {
                        list.selected = None;
                    }
                }
                FORGET => list.confirm = target.filter(|r| r.saved() && !r.connected).cloned(),
                LEAVE if target.is_some_and(|r| r.connected) => {
                    list.start(Kind::Disconnect, target.cloned(), self.testing)
                }
                JOIN if target.is_some_and(|r| !r.connected && !r.needs_windows()) => {
                    list.start(Kind::Connect, target.cloned(), self.testing)
                }
                WINDOW => {
                    if !self.testing {
                        self.network_close();
                        self.worker.launch("ms-availablenetworks:".into());
                    }
                    return;
                }
                n if n >= ROW && n - ROW < list.rows.len() => {
                    list.selected = if list.selected == Some(n - ROW) { None } else { Some(n - ROW) };
                }
                _ => return,
            }
        }
        self.hits[WIFI_LIST].clear();
        self.hover[WIFI_LIST] = A::None;
        redraw(h);
    }
    pub(crate) fn network_view(&mut self, c: &Canvas, hits: &mut Hits) {
        c.background(None, 0x192638);
        let Some(list) = &self.indicators.wifi else {
            return;
        };
        let hot = self.hover[WIFI_LIST];
        let button = |hits: &mut Hits, r: Rect, id: usize, title: &str, color: u32| {
            let action = A::Network(id);
            c.fill(r, 9, if hot == action { 0x51739d } else { color });
            c.center(r, title, 13, 0xffffff);
            hits.push((r, action));
        };
        c.glyph(rect(10, 8, 35, 34), 0xe72b, 15, 0xffffff);
        hits.push((rect(10, 8, 35, 34), A::Network(BACK)));
        c.bold(rect(49, 8, 135, 34), "可用网络", 16, 0xffffff);
        if list.job.is_none() {
            button(hits, rect(210, 10, 62, 30), REFRESH, "刷新", 0x344e70);
        }
        c.glyph(rect(282, 8, 36, 34), 0xe711, 13, 0xffffff);
        hits.push((rect(282, 8, 36, 34), A::Close));
        for (pos, (n, r)) in list.rows.iter().enumerate().skip(list.offset).take(LIMIT).enumerate() {
            let b = rect(13, 49 + 50 * pos as i32, 304, 46);
            let a = A::Network(ROW + n);
            let fg = if r.connected { 0x84e9c2 } else { 0xe3eeff };
            c.fill(
                b,
                10,
                if list.selected == Some(n) {
                    0x325e96
                } else if hot == a {
                    0x405976
                } else {
                    0x283c54
                },
            );
            let symbol = match r.quality {
                75.. => 0xe701,
                50.. => 0xe874,
                25.. => 0xe873,
                _ => 0xe872,
            };
            c.glyph(rect(19, b.y, 34, 46), symbol, 17, fg);
            c.bold(rect(58, b.y + 2, 222, 23), &r.name, 14, 0xffffff);
            c.text(rect(58, b.y + 24, 229, 19), &r.description(), 12, fg);
            if r.connected || r.secure {
                c.glyph(rect(280, b.y, 30, 46), if r.connected { 0xe73e } else { 0xe72e }, 14, fg);
            }
            if list.job.is_none() {
                hits.push((b, a));
            }
        }
        if !list.note.is_empty() {
            c.center(
                rect(12, if list.rows.is_empty() { 160 } else { 350 }, 306, 58),
                list.note,
                13,
                0xd0e5ff,
            );
        } else if let Some(r) = list.selected.and_then(|i| list.rows.get(i)) {
            c.text(rect(19, 349, 290, 26), &r.name, 13, 0xc8dfff);
            if r.saved() && !r.connected {
                button(hits, rect(13, 377, 126, 34), FORGET, "忘记网络", 0x394e69);
            }
            let (id, title) = if r.connected {
                (LEAVE, "断开连接")
            } else if r.needs_windows() {
                (WINDOW, "在 Windows 中连接")
            } else {
                (JOIN, "连接")
            };
            button(hits, rect(153, 377, 164, 34), id, title, 0x2669bb);
        } else {
            c.center(rect(13, 350, 304, 59), "选择网络后可连接或管理", 13, 0xc8dfff);
        }
        if list.job.is_none() {
            button(hits, rect(13, 426, 142, 33), WINDOW, "Windows 网络面板", 0x304965);
            if list.rows.len() > LIMIT {
                c.center(rect(201, 426, 76, 33), &list.range_label(), 12, 0xc8dfff);
                for (x, id, label, enabled) in [
                    (160, PREV, "↑", list.offset > 0),
                    (279, NEXT, "↓", list.offset + LIMIT < list.rows.len()),
                ] {
                    let r = rect(x, 426, 38, 33);
                    if enabled {
                        button(hits, r, id, label, 0x304965);
                    } else {
                        c.fill(r, 9, 0x283c54);
                        c.center(r, label, 13, 0x889cb4);
                    }
                }
            }
        }
        if let Some(r) = &list.confirm {
            hits.clear();
            c.tint(rect(0, 0, c.w, c.h), 0, 0x051020, 174);
            c.box_at(rect(15, 140, 300, 185), 15, 0x243650, 0x536e90);
            c.bold(rect(34, 155, 265, 30), "确认忘记此网络？", 16, 0xffffff);
            c.text(rect(34, 185, 265, 29), &r.name, 14, 0xe6f1ff);
            c.text(rect(34, 215, 265, 24), "再次连接时可能需要重新输入密码。", 13, 0xc8dfff);
            button(hits, rect(33, 265, 122, 37), CANCEL, "取消", 0x395579);
            button(hits, rect(170, 265, 126, 37), CONFIRM, "确认忘记", 0xad4148);
        }
    }
}

#[cfg(native_test)]
impl App {
    pub(crate) fn network_check(&mut self, base: &Path) {
        assert!(self.testing);
        native::check_layout();
        let row = |i: u8| Row {
            adapter: [8; 4],
            name: format!("示例网络 {i}"),
            ssid: vec![i],
            profile: vec![i as u16 + 65],
            connected: i == 0,
            usable: true,
            secure: true,
            quality: 96 - i as u32 * 9,
            auth: 7,
            cipher: 4,
        };
        let mut rows: Vec<_> = (0..9).map(row).collect();
        rows[2].profile.clear();
        assert!(rows[2].needs_windows());
        assert!(!can_change(Kind::Connect, &rows[2], &rows));
        let mut stale = rows[1].clone();
        stale.ssid.push(1);
        assert!(!can_change(Kind::Forget, &stale, &rows));
        assert!(!can_change(Kind::Forget, &rows[0], &rows));
        assert!(!can_change(Kind::Disconnect, &rows[1], &rows));
        rows.push(row(0));
        let rows = sorted(rows);
        assert!(rows.len() == 9 && rows[0].connected);
        self.show_status(NETWORK);
        self.network_open();
        let list = self.indicators.wifi.as_mut().unwrap();
        assert!(list.job.is_none());
        list.rows = rows;
        list.note = "";
        self.network_action(ROW + 1);
        check::capture(self, base, WIFI_LIST, "wifi-list");
        let b = bounds(self.windows[WIFI_LIST]);
        assert_eq!(b.w(), scale(330, self.dpi));
        assert_eq!(self.indicators.wifi.as_ref().unwrap().range_label(), "1–6/9");
        assert!(!self.hits[WIFI_LIST].iter().any(|(_, a)| *a == A::Network(PREV)));
        assert!(self.hits[WIFI_LIST].iter().all(|(r, _)| r.right <= 318));
        self.network_action(CONFIRM);
        self.network_action(FORGET);
        check::capture(self, base, WIFI_LIST, "wifi-confirm");
        assert_eq!(self.hits[WIFI_LIST].len(), 2);
        self.network_action(NEXT);
        self.network_escape();
        let list = self.indicators.wifi.as_ref().unwrap();
        assert!(list.confirm.is_none() && list.rows[1].saved() && list.offset == 0);
        self.network_action(FORGET);
        self.network_action(CONFIRM);
        assert!(!self.indicators.wifi.as_ref().unwrap().rows[1].saved());
        self.network_action(ROW);
        self.network_action(LEAVE);
        assert!(!self.indicators.wifi.as_ref().unwrap().rows[0].connected);
        self.network_action(ROW + 3);
        self.network_action(JOIN);
        assert!(self.indicators.wifi.as_ref().unwrap().rows[3].connected);
        self.network_action(NEXT);
        assert_eq!(self.indicators.wifi.as_ref().unwrap().offset, 1);
        self.network_action(NEXT);
        self.network_action(NEXT);
        self.paint(WIFI_LIST);
        assert_eq!(self.indicators.wifi.as_ref().unwrap().range_label(), "4–9/9");
        assert!(!self.hits[WIFI_LIST].iter().any(|(_, a)| *a == A::Network(NEXT)));
        assert!(self.hits[WIFI_LIST].iter().any(|(_, a)| *a == A::Network(PREV)));
        self.network_close();
        assert!(self.indicators.wifi.is_none() && !visible(self.windows[WIFI_LIST]));
    }
}
