//! Native Android control window. The main process starts no ADB daemon on
//! startup. Editors and the USB watcher are created independently, on demand.
use super::*;
#[path = "phone_link.rs"]
mod link;
#[path = "phone_session.rs"]
mod session;
#[path = "phone_tools.rs"]
mod tools;
use session::{Event, Job, Mode, Request};

pub(super) fn archive() -> &'static [u8] {
    tools::ARCHIVE
}

thread_local! {
    static DARK_PHONE: std::cell::Cell<H> = const { std::cell::Cell::new(0) };
}
pub(super) fn dark_editor(hwnd: H) -> bool {
    hwnd != 0 && DARK_PHONE.get() == hwnd
}

// Windows owns the broadcast buffer only until the window procedure returns.
// The deferred App event carries no borrowed pointer into this buffer.
pub(super) unsafe fn device_event(event: usize, param: H) {
    if event == 0x8004 && param != 0 {
        link::removed(param);
    }
}

extern "system" {
    fn GetFocus() -> H;
    fn EnableWindow(hwnd: H, enable: i32) -> i32;
}
const USB: usize = 1;
const LAN: usize = 2;
const PAN: usize = 3;
const START: usize = 4;
const STOP: usize = 5;
const MORE: usize = 6;
const PAIR: usize = 7;
const MANUAL: usize = 8;
const SYSTEM: usize = 9;

const QUICK: usize = 0;
const BT_PORT: usize = 1;
const ADDRESS: usize = 2;
const LAN_PAIR: usize = 3;
const BT_PAIR: usize = 4;
const CODE: usize = 5;
const FIELDS: usize = 6;

#[derive(Default)]
pub(super) struct Phone {
    mode: Mode,
    more: bool,
    edits: [H; FIELDS],
    zoom: f32,
    message: &'static str,
    error: bool,
    connected: bool,
    watcher: Option<link::Watcher>,
    job: Option<Job>,
}
impl Phone {
    fn status(&mut self, message: &'static str, error: bool) {
        self.message = message;
        self.error = error;
    }
    fn cancel(&mut self) {
        if let Some(job) = &self.job {
            job.cancel();
            self.status("正在结束操作…", false);
        }
    }
    fn clear_codes(&self) {
        for i in [QUICK, CODE] {
            if self.edits[i] != 0 {
                set_text(self.edits[i], "");
                unsafe {
                    SendMessageW(self.edits[i], 0xcd, 0, 0);
                } // EM_EMPTYUNDOBUFFER
            }
        }
    }
    fn field(&self, i: usize) -> Option<Rect> {
        match (self.mode, i) {
            (Mode::Lan, QUICK) | (Mode::Pan, BT_PORT) => Some(rect(43, 201, 233, 38)),
            (Mode::Lan, ADDRESS) if self.more => Some(rect(43, 307, 379, 38)),
            (Mode::Lan, LAN_PAIR) | (Mode::Pan, BT_PAIR) if self.more => Some(rect(43, 393, 249, 38)),
            (Mode::Lan | Mode::Pan, CODE) if self.more => Some(rect(307, 393, 115, 38)),
            _ => None,
        }
    }
    fn layout(&mut self, hwnd: H, dpi: f32, fonts: &Fonts) {
        self.zoom = dpi;
        for i in 0..FIELDS {
            let Some(b) = self.field(i) else {
                if self.edits[i] != 0 {
                    hide(self.edits[i]);
                }
                continue;
            };
            let secret = i == QUICK || i == CODE;
            let h = &mut self.edits[i];
            unsafe {
                if *h == 0 {
                    // Native EDIT gives keyboard navigation and password masking.
                    let module = GetModuleHandleW(std::ptr::null());
                    let style = 0x40010080 | if secret { 0x2020 } else { 0 };
                    *h = CreateWindowExW(
                        0,
                        wide("EDIT").as_ptr(),
                        wide("").as_ptr(),
                        style,
                        0,
                        0,
                        1,
                        1,
                        hwnd,
                        (710 + i) as H,
                        module,
                        0,
                    );
                    if *h == 0 {
                        self.status("输入框创建失败，请重新打开手机投屏。", true);
                        return;
                    }
                    SendMessageW(*h, 0xc5, if secret { 6 } else { 72 }, 0);
                }
                let b = b.inset(9).scaled(dpi);
                SendMessageW(*h, 0x30, fonts.get(scale(14, dpi), 400) as usize, 1);
                SetWindowPos(*h, 0, b.x, b.y, b.w(), b.h(), 0x14);
                EnableWindow(*h, self.job.is_none() as i32);
                ShowWindow(*h, 4);
            }
        }
        redraw(hwnd);
    }
    fn request(&self, id: usize) -> Option<Request> {
        let pan = self.mode == Mode::Pan;
        match (id, self.mode) {
            (START, Mode::Usb) => Some(Request::Usb(false)),
            (START, Mode::Lan) => Some(Request::Quick(title(self.edits[QUICK]))),
            (START, Mode::Pan) => Some(Request::Address(title(self.edits[BT_PORT]), true)),
            (MANUAL, Mode::Lan) if self.more => Some(Request::Address(title(self.edits[ADDRESS]), false)),
            (PAIR, Mode::Lan | Mode::Pan) if self.more => Some(Request::ManualPair(
                title(self.edits[if pan { BT_PAIR } else { LAN_PAIR }]),
                title(self.edits[CODE]),
                pan,
            )),
            _ => None,
        }
    }
    fn start(&mut self, request: Request, cable: Option<String>, testing: bool) {
        self.clear_codes();
        if let Err(err) = request.validate() {
            self.status(err, true);
            return;
        }
        if testing {
            return;
        }
        self.connected = false;
        self.status(
            if matches!(request, Request::Quick(_)) {
                "正在查找手机…"
            } else {
                "正在连接手机…"
            },
            false,
        );
        self.job = Some(Job::begin(request, cable));
    }
    fn drain(&mut self) -> bool {
        let mut changed = false;
        while let Some(job) = &self.job {
            let Ok(event) = job.rx.try_recv() else { break };
            changed = true;
            match event {
                Event::Done(answer) => {
                    self.job = None;
                    self.connected = false;
                    match answer {
                        Ok(text) => self.status(text, false),
                        Err(err) => self.status(err, true),
                    }
                }
                _ if job.canceled() => {}
                Event::Connected => {
                    self.connected = true;
                    self.status("手机已就绪，正在打开投屏窗口。", false);
                }
                Event::Hint(text) => self.status(text, false),
            }
        }
        changed
    }
    fn usb(&mut self, hwnd: H, enabled: bool) -> bool {
        if !enabled {
            if self.watcher.take().is_some() && self.job.as_ref().is_some_and(|j| j.cable.is_some()) {
                self.cancel();
                return true;
            }
            return false;
        }
        let watcher = self.watcher.get_or_insert_with(Default::default);
        watcher.poll(hwnd);
        if let Some(job) = &self.job {
            if let Some(cable) = job.cable.as_deref() {
                let ambiguous = watcher.ambiguous() && !self.connected;
                if ambiguous {
                    watcher.release(cable);
                }
                if !watcher.contains(cable) || ambiguous {
                    job.cancel();
                }
            } else if self.mode == Mode::Usb {
                watcher.claim_manual();
            }
            return false;
        }
        if let Some(cable) = watcher.claim() {
            self.mode = Mode::Usb;
            self.more = false;
            self.start(Request::Usb(true), Some(cable), false);
            return true;
        }
        false
    }
}
impl App {
    pub(super) fn phone_active(&self) -> bool {
        self.phone.job.is_some()
    }
    pub(super) fn phone_tick(&mut self) {
        if self.testing {
            return;
        }
        let automatic = self.phone.job.as_ref().is_some_and(|j| j.cable.is_some());
        let mut changed = self.phone.drain();
        let h = self.windows[PHONE];
        if changed && self.phone.job.is_none() {
            if automatic && self.phone.error && self.tray != 0 && !visible(h) {
                unsafe {
                    tray::qige_tray_info(
                        self.tray,
                        wide("USB 手机投屏").as_ptr(),
                        wide(self.phone.message).as_ptr(),
                        4000,
                    );
                }
            }
            if self.phone.message == session::PAIRED && self.phone.mode == Mode::Pan {
                self.phone.more = false;
            }
        }
        // A settings draft does not opt the user into automatic device access.
        let enabled =
            !self.alongside && !self.backup.as_ref().unwrap_or(&self.root).cfg().flag("DisableAutoUsbMirror");
        changed |= self.phone.usb(self.windows[PANEL], enabled);
        if changed && visible(h) {
            self.phone.layout(h, self.dpi, &self.fonts);
            if self.phone.job.is_none() && unsafe { GetForegroundWindow() } == h {
                let field = match self.phone.message {
                    session::PAIRED if self.phone.mode == Mode::Pan => BT_PORT,
                    session::PAIRED => ADDRESS,
                    session::NO_PAIR => QUICK,
                    _ => return,
                };
                let edit = self.phone.edits[field];
                if edit != 0 && visible(edit) {
                    unsafe {
                        SetFocus(edit);
                    }
                }
            }
        }
    }
    pub(super) fn phone_device_change(&mut self, event: usize) {
        if matches!(event, 0x8000 | 0x8004 | 7) {
            if let Some(w) = &mut self.phone.watcher {
                w.refresh();
            }
        }
    }
    pub(super) fn phone_key(&mut self, key: i32) -> bool {
        let focused = unsafe { GetFocus() };
        let field = self.phone.edits.iter().position(|&h| h == focused && h != 0);
        match key {
            27 => self.action(PHONE, A::Close),
            13 => self.phone_action(match field {
                Some(LAN_PAIR | BT_PAIR | CODE) => PAIR,
                Some(ADDRESS) => MANUAL,
                _ => START,
            }),
            9 => {
                let edits: Vec<_> =
                    self.phone.edits.iter().copied().filter(|&h| h != 0 && visible(h)).collect();
                if !edits.is_empty() && !self.testing && self.phone.job.is_none() {
                    let reverse = unsafe { GetKeyState(16) } < 0;
                    let next = edits.iter().position(|&h| h == focused).map_or(0, |i| {
                        if reverse {
                            (i + edits.len() - 1) % edits.len()
                        } else {
                            (i + 1) % edits.len()
                        }
                    });
                    unsafe {
                        SetFocus(edits[next]);
                    }
                }
            }
            _ => return false,
        }
        true
    }
    pub(super) fn phone_close(&mut self) {
        self.phone.clear_codes();
        self.phone.cancel();
        DARK_PHONE.set(0);
    }
    pub(super) fn phone_action(&mut self, id: usize) {
        let h = self.windows[PHONE];
        DARK_PHONE.set(if self.dark_mode() { h } else { 0 });
        let p = &mut self.phone;
        match id {
            0 => {}
            STOP => p.cancel(),
            _ if p.job.is_some() => return,
            USB | LAN | PAN => {
                p.mode = match id {
                    USB => Mode::Usb,
                    LAN => Mode::Lan,
                    _ => Mode::Pan,
                };
                p.more = false;
                p.clear_codes();
                p.status("", false);
            }
            MORE if p.mode != Mode::Usb => {
                p.more = !p.more;
                p.clear_codes();
            }
            SYSTEM if p.mode == Mode::Pan && p.more && !self.testing => {
                self.worker.launch("ms-settings:bluetooth".into())
            }
            _ => {
                if let Some(request) = p.request(id) {
                    if matches!(request, Request::Usb(_)) {
                        if let Some(w) = &mut p.watcher {
                            w.claim_manual();
                        }
                    }
                    p.start(request, None, self.testing);
                }
            }
        }
        p.layout(h, self.dpi, &self.fonts);
        if !self.testing && matches!(id, LAN | PAN) {
            unsafe {
                SetFocus(p.edits[if id == LAN { QUICK } else { BT_PORT }]);
            }
        }
    }
    pub(super) fn phone_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let dark = self.dark_mode();
        let editor = if dark { self.windows[PHONE] } else { 0 };
        if DARK_PHONE.replace(editor) != editor {
            for h in self.phone.edits {
                if h != 0 {
                    redraw(h);
                }
            }
        }
        let auto =
            !self.alongside && !self.backup.as_ref().unwrap_or(&self.root).cfg().flag("DisableAutoUsbMirror");
        let p = &mut self.phone;
        if p.zoom != self.dpi {
            p.layout(self.windows[PHONE], self.dpi, &self.fonts);
        }
        let hot = self.hover[PHONE];
        // Match the existing settings pages: a 22 px title, 14 px labels,
        // 13 px secondary copy, 24 px margins and a single connection card.
        let (bg, card, fg, hint, line, soft, accent) = if dark {
            (0x111a27, 0x1c293a, 0xf2f6ff, 0xb5c5db, 0x30415a, 0x263d59, 0x89bdff)
        } else {
            (0xf3f6fb, 0xffffff, 0x162c49, 0x405875, 0xcedaeb, 0xeaf0f9, 0x1455bf)
        };
        c.fill(rect(0, 0, c.w, c.h), 0, bg);
        c.fill(rect(24, 20, 44, 44), 11, soft);
        c.glyph(rect(24, 20, 44, 44), 0xe8ea, 23, accent);
        c.bold(rect(80, 12, 352, 32), "手机投屏", 22, fg);
        c.text(rect(80, 44, 450, 22), "使用电脑的鼠标和键盘操作手机", 13, hint);
        let close = rect(c.w - 52, 18, 34, 34);
        if hot == A::Close {
            c.fill(close, 10, soft);
        }
        c.glyph(close, 0xe711, 14, fg);
        hits.push((close, A::Close));
        c.box_at(rect(24, 83, c.w - 48, 478), 15, card, line);
        let busy = p.job.is_some();
        c.fill(rect(42, 100, 536, 42), 9, soft);
        for (i, (id, mode, caption)) in
            [(USB, Mode::Usb, "USB 数据线"), (LAN, Mode::Lan, "局域网"), (PAN, Mode::Pan, "蓝牙")]
                .into_iter()
                .enumerate()
        {
            let b = rect(45 + i as i32 * 177, 103, 176, 36);
            let active = p.mode == mode;
            if active || hot == A::Phone(id) && !busy {
                c.box_at(b, 7, card, line);
            }
            c.center(b, caption, 14, if active { accent } else { hint });
            if !busy {
                hits.push((b, A::Phone(id)));
            }
        }
        let mut button = |b: Rect, id: usize, label: &str, primary: bool| {
            let enabled = if id == STOP { p.job.as_ref().is_some_and(|j| !j.canceled()) } else { !busy };
            let hover = enabled && hot == A::Phone(id);
            let color = if !enabled {
                soft
            } else if primary {
                if hover {
                    0x367bea
                } else {
                    0x1d5fd2
                }
            } else if hover {
                soft
            } else {
                card
            };
            c.box_at(b, 9, color, if primary && enabled { color } else { line });
            c.center(
                b,
                label,
                14,
                if !enabled {
                    hint
                } else if primary {
                    0xffffff
                } else {
                    accent
                },
            );
            if enabled {
                hits.push((b, A::Phone(id)));
            }
        };
        if p.mode == Mode::Usb {
            for (i, (caption, detail)) in [
                ("连接 Android 手机", "用支持数据传输的 USB 线连接一部手机。"),
                ("开启 USB 调试", "在手机的开发者选项里开启 USB 调试。"),
                ("确认连接", "首次连接请解锁手机，确认电脑身份并点「允许」。"),
            ]
            .into_iter()
            .enumerate()
            {
                let y = 166 + i as i32 * 72;
                let num = rect(44, y + 3, 31, 31);
                c.fill(num, 16, soft);
                c.center(num, &(i + 1).to_string(), 14, accent);
                c.bold(rect(91, y, 470, 23), caption, 15, fg);
                c.text(rect(91, y + 26, 466, 23), detail, 13, hint);
            }
            button(
                rect(44, 392, 158, 39),
                if busy { STOP } else { START },
                if busy {
                    if p.connected {
                        "停止投屏"
                    } else {
                        "取消"
                    }
                } else {
                    "开始投屏"
                },
                !busy,
            );
            c.text(
                rect(218, 392, 344, 39),
                if auto {
                    "已开启插入 USB 时自动投屏"
                } else {
                    "可在灵动岛设置中开启 USB 自动投屏"
                },
                13,
                hint,
            );
        } else {
            let lan = p.mode == Mode::Lan;
            c.text(
                rect(43, 146, 534, 26),
                if lan {
                    "手机和电脑连接同一局域网，在手机的无线调试中打开配对码弹窗。"
                } else {
                    "先加入手机的蓝牙个人区域网，再开启手机的无线调试。"
                },
                13,
                hint,
            );
            c.text(
                rect(43, 174, 480, 25),
                if lan {
                    "六位配对码（已配对可留空）"
                } else {
                    "无线调试主页的连接端口"
                },
                14,
                fg,
            );
            button(
                rect(288, 201, 133, 38),
                if busy { STOP } else { START },
                if busy {
                    if p.connected {
                        "停止投屏"
                    } else {
                        "取消"
                    }
                } else {
                    "开始投屏"
                },
                !busy,
            );
            button(rect(433, 201, 143, 38), MORE, if p.more { "收起选项" } else { "更多选项" }, false);
            c.fill(rect(43, 260, 534, 1), 0, line);
            if p.more {
                if lan {
                    c.text(rect(43, 274, 532, 26), "连接 IP 和端口（填写无线调试主页的地址）", 14, fg);
                    button(rect(433, 307, 143, 38), MANUAL, "按地址投屏", false);
                } else {
                    c.text(
                        rect(43, 273, 532, 26),
                        "开启手机蓝牙网络共享，再从 Windows 加入个人区域网（接入点）。",
                        13,
                        hint,
                    );
                    button(rect(43, 307, 224, 38), SYSTEM, "打开 Windows 蓝牙设置", false);
                }
                c.text(
                    rect(43, 362, 256, 26),
                    if lan { "手动配对 IP 和端口" } else { "配对弹窗中的端口" },
                    14,
                    fg,
                );
                c.text(rect(307, 362, 119, 26), "六位配对码", 14, fg);
                button(rect(433, 393, 143, 38), PAIR, "配对此手机", false);
                c.text(
                    rect(43, 438, 533, 22),
                    "配对时请保持手机的配对弹窗打开，完成后返回无线调试主页。",
                    13,
                    hint,
                );
            } else {
                c.bold(
                    rect(43, 286, 530, 30),
                    if lan { "已经配对过的手机" } else { "首次使用蓝牙投屏" },
                    16,
                    fg,
                );
                c.text(
                    rect(43, 322, 532, 24),
                    if lan {
                        "配对码留空即可重连。发现多部手机时，可在更多选项中指定地址。"
                    } else {
                        "从更多选项打开蓝牙设置，加入网络后再进行手动配对。"
                    },
                    13,
                    hint,
                );
                c.bold(rect(43, 365, 532, 30), if lan { "连接不上手机" } else { "适合低带宽的连接" }, 16, fg);
                c.text(
                    rect(43, 401, 532, 24),
                    if lan {
                        "展开更多选项，分别填写手机显示的配对端口和连接端口。"
                    } else {
                        "画面限制为 640 像素、15 帧每秒，声音仍在手机上播放。"
                    },
                    13,
                    hint,
                );
            }
            for i in 0..FIELDS {
                if let Some(b) = p.field(i) {
                    c.box_at(
                        b,
                        8,
                        if busy { 0xf0f0f0 } else { card },
                        if unsafe { GetFocus() } == p.edits[i] { 0x387ae2 } else { line },
                    );
                }
            }
        }
        c.fill(rect(43, 478, 534, 1), 0, line);
        let msg =
            if p.message.is_empty() { "连接前请确认手机已授权此电脑。" } else { p.message };
        let color = if p.error {
            if dark {
                0xff9898
            } else {
                0xb33131
            }
        } else if busy {
            accent
        } else {
            hint
        };
        let y = if msg.chars().count() > 35 { 489 } else { 502 };
        let first = msg.chars().take(35).collect::<String>();
        c.text(rect(43, y, 534, 24), &first, 13, color);
        if first.len() < msg.len() {
            c.text(rect(43, y + 24, 534, 24), &msg[first.len()..], 13, color);
        }
    }
    #[cfg(native_test)]
    pub(super) fn phone_check(&mut self) {
        assert!(self.testing);
        tools::check();
        link::check();
        session::check();
        self.action(PHONE, A::Phone(0));
        self.paint(PHONE);
        assert!(!self.phone_active() && self.phone.watcher.is_none());
        assert!(!self.hits[PHONE].iter().any(|(_, a)| *a == A::Phone(MORE)));
        self.action(PHONE, A::Phone(LAN));
        self.paint(PHONE);
        assert!(visible(self.phone.edits[QUICK]));
        set_text(self.phone.edits[QUICK], "1");
        self.action(PHONE, A::Phone(START));
        assert!(
            self.phone.error
                && self.phone.message.contains("六位")
                && title(self.phone.edits[QUICK]).is_empty()
        );
        self.action(PHONE, A::Phone(MORE));
        self.paint(PHONE);
        assert!(visible(self.phone.edits[ADDRESS]) && visible(self.phone.edits[LAN_PAIR]));
        set_text(self.phone.edits[ADDRESS], "192.0.2.3:4455");
        set_text(self.phone.edits[CODE], "012345");
        self.action(PHONE, A::Phone(PAN));
        self.action(PHONE, A::Phone(MORE));
        self.paint(PHONE);
        assert!(visible(self.phone.edits[BT_PAIR]) && !visible(self.phone.edits[ADDRESS]));
        assert!(title(self.phone.edits[CODE]).is_empty());
        self.action(PHONE, A::Phone(LAN));
        self.action(PHONE, A::Phone(MORE));
        assert_eq!(title(self.phone.edits[ADDRESS]), "192.0.2.3:4455");
        set_text(self.phone.edits[ADDRESS], "");
        self.paint(PHONE);
    }
}
