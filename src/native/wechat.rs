//! WeChat reminders. Only the user's click may activate a client and only an
//! exact, still-unread, unambiguous UI Automation row can be selected. No
//! clipboard, keyboard, simulated clicks, chat text, or persistent contact data.
// A native_test process cannot be used as an automation worker.
#![cfg_attr(native_test, allow(dead_code))]
use super::*;
use std::{
    io::{Read, Write},
    os::windows::{io::AsRawHandle, process::CommandExt},
    process::{Child, Command, Stdio},
    ptr,
};
#[cfg(native_test)]
#[path = "wechat_fixture.rs"]
mod fixture;
#[cfg(native_test)]
#[path = "wechat_probe.rs"]
mod probe;
#[path = "wechat_uia.rs"]
mod uia;
const ARG: &str = "--qige-wechat-notice";
const ROW_CLASS: &str = "mmui::ChatSessionCell";
const TIMEOUT: Duration = Duration::from_secs(3);
const MAX_REPLY: usize = 16384;

#[derive(Clone, PartialEq, Eq, Debug)]
struct Session {
    name: String,
    badge: String,
    id: Vec<i32>,
}
#[derive(Clone, PartialEq, Eq, Debug)]
pub(super) struct Target {
    window: Window,
    row: Session,
}

fn badge(s: &str) -> bool {
    let n = s.strip_suffix('+').unwrap_or(s);
    (1..=5).contains(&n.len()) && !n.starts_with('0') && n.bytes().all(|b| b.is_ascii_digit())
}
fn name_ok(s: &str) -> bool {
    !s.is_empty()
        && s.trim() == s
        && s.encode_utf16().count() <= 160
        && !s.chars().any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn parse_label(label: &str) -> Option<(&str, &str)> {
    let line = label.split(['\n', '\r']).next()?;
    for (i, c) in line.match_indices(['[', '(', '（']) {
        let prefix = &line[..i];
        if !prefix.ends_with(char::is_whitespace) {
            continue;
        }
        let rest = &line[i + c.len()..];
        let n = rest.bytes().take_while(|b| b.is_ascii_digit() || *b == b'+').count();
        let count = &rest[..n];
        if !badge(count) {
            continue;
        }
        let tail = rest[n..].trim_start();
        if !tail.starts_with(match c {
            "[" => "条]",
            "(" => "条新消息)",
            _ => "条新消息）",
        }) {
            continue;
        }
        let mut name = prefix.trim();
        if let Some(left) = name.strip_suffix("已置顶").filter(|v| v.ends_with(char::is_whitespace)) {
            name = left.trim_end();
        }
        return name_ok(name).then_some((name, count));
    }
    None
}
fn unique<'a, T>(rows: &'a [(Session, T)], wanted: &Session) -> Option<&'a T> {
    let mut matching = rows.iter().filter(|(c, _)| c.name == wanted.name || c.id == wanted.id);
    let (actual, row) = matching.next()?;
    (actual.name == wanted.name && actual.id == wanted.id && matching.next().is_none()).then_some(row)
}
fn client(path: &str) -> bool {
    let exe = path.rsplit(['\\', '/']).next().unwrap_or_default();
    exe.eq_ignore_ascii_case("Weixin.exe") || exe.eq_ignore_ascii_case("WeChat.exe")
}
fn sender_id(id: &str) -> bool {
    ["Weixin", "WeChat", "Tencent.WeChat", "Tencent.Weixin", "Tencent.WeChat.Desktop"]
        .iter()
        .any(|name| name.eq_ignore_ascii_case(id))
}

extern "system" {
    fn GetClassNameW(hwnd: H, buf: *mut u16, size: i32) -> i32;
    fn IsWindowEnabled(hwnd: H) -> i32;
    fn AllowSetForegroundWindow(pid: u32) -> i32;
    fn GetGUIThreadInfo(tid: u32, info: &mut GuiThreadInfo) -> i32;
    fn SendMessageTimeoutW(
        hwnd: H,
        msg: u32,
        w: usize,
        l: H,
        flags: u32,
        timeout: u32,
        result: &mut usize,
    ) -> H;
    fn AssocQueryStringW(
        flags: u32,
        key: u32,
        scheme: *const u16,
        verb: *const u16,
        buf: *mut u16,
        n: &mut u32,
    ) -> i32;
    fn ShellExecuteW(
        owner: H,
        verb: *const u16,
        file: *const u16,
        args: *const u16,
        dir: *const u16,
        show: i32,
    ) -> H;
    fn GetStdHandle(key: u32) -> H;
    fn GetFileType(handle: H) -> u32;
    fn GetNamedPipeServerProcessId(pipe: H, pid: &mut u32) -> i32;
    fn PeekNamedPipe(
        pipe: H,
        buf: *mut u8,
        len: u32,
        read: *mut u32,
        available: &mut u32,
        left: *mut u32,
    ) -> i32;
    fn SetErrorMode(flags: u32) -> u32;
    fn TerminateProcess(process: H, code: u32) -> i32;
    fn GetLastInputInfo(info: &mut [u32; 2]) -> i32;
}
fn activity_stamp() -> Option<u32> {
    let mut info = [8, 0];
    (unsafe { GetLastInputInfo(&mut info) } != 0).then_some(info[1])
}
#[repr(C)]
#[derive(Default)]
struct GuiThreadInfo {
    size: u32,
    flags: u32,
    active: H,
    focus: H,
    capture: H,
    menu: H,
    move_size: H,
    caret: H,
    rectangle: [i32; 4],
}

fn available(w: &Window) -> bool {
    let mut name = [0u16; 256];
    unsafe {
        visible(w.hwnd)
            && IsWindowEnabled(w.hwnd) != 0
            && IsIconic(w.hwnd) == 0
            && GetClassNameW(w.hwnd, name.as_mut_ptr(), 256) > 0
            && !string(&name).to_ascii_lowercase().ends_with("wxtrayiconmessagewindowclass")
    }
}
fn ready(w: &Window) -> bool {
    if !available(w) || Window::resolve(w.hwnd).as_ref() != Some(w) {
        return false;
    }
    unsafe {
        let mut pid = 0;
        let tid = GetWindowThreadProcessId(w.hwnd, &mut pid);
        let mut info =
            GuiThreadInfo { size: std::mem::size_of::<GuiThreadInfo>() as u32, ..Default::default() };
        tid != 0
            && pid == w.pid
            && GetGUIThreadInfo(tid, &mut info) != 0
            && info.active == w.hwnd
            && info.focus != 0
            && info.menu == 0
            && info.capture == 0
            && info.move_size == 0
            && SendMessageTimeoutW(w.hwnd, 0, 0, 0, 0x22, 120, &mut 0) != 0
            && GetForegroundWindow() == w.hwnd
    }
}
// Tray/minimized Weixin windows need the client's own wake path. Verify that
// the registered protocol still belongs to the process that sent the alert.
fn wake(w: &Window, owner: H) -> bool {
    let mut handler = [0u16; 2048];
    let mut size = handler.len() as u32;
    unsafe {
        if AssocQueryStringW(
            0x1000,
            2,
            wide("weixin").as_ptr(),
            wide("open").as_ptr(),
            handler.as_mut_ptr(),
            &mut size,
        ) != 0
            || !string(&handler).eq_ignore_ascii_case(&w.path)
            || Window::resolve(w.hwnd).as_ref() != Some(w)
            || GetForegroundWindow() != owner
        {
            return false;
        }
        if CoInitializeEx(0, 2) < 0 {
            return false;
        }
        let opened =
            ShellExecuteW(0, wide("open").as_ptr(), wide("weixin://").as_ptr(), ptr::null(), ptr::null(), 1)
                > 32;
        CoUninitialize();
        if !opened {
            return false;
        }
        let t = Instant::now();
        while t.elapsed() < Duration::from_millis(1800) {
            if let Some(fg) = Window::resolve(GetForegroundWindow()) {
                if fg.pid == w.pid && fg.birth == w.birth && fg.path == w.path && ready(&fg) {
                    return true;
                }
            }
            thread::sleep(Duration::from_millis(35));
        }
    }
    false
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Mode {
    Read,
    Activate,
    Select,
}
struct Request {
    mode: Mode,
    owner: H,
    hwnd: H,
    pid: u32,
    birth: i64,
    row: Option<Session>,
}
impl Request {
    fn encode(&self) -> Vec<u8> {
        let mut data = vec![self.mode as u8];
        data.extend(self.owner.to_le_bytes());
        data.extend(self.hwnd.to_le_bytes());
        data.extend(self.pid.to_le_bytes());
        data.extend(self.birth.to_le_bytes());
        if let Some(s) = &self.row {
            s.put(&mut data);
        }
        data
    }
    fn decode(mut s: &[u8]) -> Option<Self> {
        let mode = match take::<1>(&mut s)?[0] {
            0 => Mode::Read,
            1 => Mode::Activate,
            2 => Mode::Select,
            _ => return None,
        };
        let owner = H::from_le_bytes(take(&mut s)?);
        let hwnd = H::from_le_bytes(take(&mut s)?);
        let pid = u32::from_le_bytes(take(&mut s)?);
        let birth = i64::from_le_bytes(take(&mut s)?);
        let row = if mode == Mode::Select { Some(Session::get(&mut s)?) } else { None };
        (s.is_empty() && owner != 0 && hwnd != 0 && pid != 0 && birth > 0).then_some(Self {
            mode,
            owner,
            hwnd,
            pid,
            birth,
            row,
        })
    }
    fn process(&self) -> Option<Vec<Session>> {
        // Both ends are private pipes to this very executable. Never accept
        // an arbitrary file path, shell target or accessibility query.
        let owner = Window::resolve(self.owner)?;
        let mut class = [0u16; 64];
        if unsafe { GetClassNameW(self.owner, class.as_mut_ptr(), 64) } <= 0
            || string(&class) != "Qige.Rust.Desktop"
        {
            return None;
        }
        let mut parent = 0;
        if unsafe { GetNamedPipeServerProcessId(GetStdHandle(-11i32 as u32), &mut parent) } == 0
            || owner.pid != parent
            || !std::env::current_exe().ok()?.to_str()?.eq_ignore_ascii_case(&owner.path)
            || unsafe { GetForegroundWindow() } != self.owner
        {
            return None;
        }
        let win = Window::resolve(self.hwnd)?;
        if win.pid != self.pid || win.birth != self.birth || !client(&win.path) {
            return None;
        }
        if self.mode == Mode::Read {
            return uia::act(&win, None, || {
                available(&win)
                    && Window::resolve(win.hwnd).as_ref() == Some(&win)
                    && unsafe { GetForegroundWindow() } == self.owner
            });
        }
        if unsafe { IsWindowEnabled(win.hwnd) } == 0 {
            return None;
        }
        if !available(&win) {
            return (self.row.is_none() && wake(&win, self.owner)).then(Vec::new);
        }
        if Window::resolve(win.hwnd).as_ref() != Some(&win)
            || unsafe { GetForegroundWindow() != self.owner || SetForegroundWindow(win.hwnd) == 0 }
        {
            return None;
        }
        let t = Instant::now();
        while !ready(&win) {
            if t.elapsed() > Duration::from_millis(350) {
                return None;
            }
            thread::sleep(Duration::from_millis(20));
        }
        let Some(wanted) = &self.row else { return Some(Vec::new()) };
        // A slow provider must not redirect later input to a different chat.
        // Compare timestamps only, without examining any keys or mouse data.
        let activity = activity_stamp()?;
        uia::act(&win, Some(wanted), || {
            visible(self.owner) && ready(&win) && activity_stamp() == Some(activity)
        })
    }
}
fn take<const N: usize>(bytes: &mut &[u8]) -> Option<[u8; N]> {
    let (a, b) = bytes.split_at_checked(N)?;
    *bytes = b;
    a.try_into().ok()
}
impl Session {
    fn put(&self, out: &mut Vec<u8>) {
        for text in [&self.name, &self.badge] {
            out.extend((text.len() as u16).to_le_bytes());
            out.extend(text.as_bytes());
        }
        out.push(self.id.len() as u8);
        for n in &self.id {
            out.extend(n.to_le_bytes());
        }
    }
    fn get(bytes: &mut &[u8]) -> Option<Self> {
        fn text(bytes: &mut &[u8]) -> Option<String> {
            let len = u16::from_le_bytes(take(bytes)?) as usize;
            let (s, next) = bytes.split_at_checked(len)?;
            *bytes = next;
            Some(std::str::from_utf8(s).ok()?.to_owned())
        }
        let name = text(bytes)?;
        let count = text(bytes)?;
        let size = take::<1>(bytes)?[0];
        if !(1..=32).contains(&size) || !badge(&count) || !name_ok(&name) {
            return None;
        }
        let id = (0..size).map(|_| Some(i32::from_le_bytes(take(bytes)?))).collect::<Option<Vec<_>>>()?;
        Some(Self { name, badge: count, id })
    }
}
fn reply(mut bytes: &[u8]) -> Option<Vec<Session>> {
    let count = take::<1>(&mut bytes)?[0];
    if count > 16 {
        return None;
    }
    let rows = (0..count).map(|_| Session::get(&mut bytes)).collect::<Option<Vec<_>>>()?;
    bytes.is_empty().then_some(rows)
}
fn serve() -> Option<()> {
    for stream in [-10i32, -11] {
        if unsafe { GetFileType(GetStdHandle(stream as u32)) } != 3 {
            return None;
        }
    }
    let mut input = Vec::new();
    std::io::stdin().take(2048).read_to_end(&mut input).ok()?;
    let rows = Request::decode(&input)?.process()?;
    let mut out = vec![rows.len() as u8];
    for row in rows {
        row.put(&mut out)
    }
    let mut writer = std::io::stdout().lock();
    writer.write_all(&out).ok()?;
    writer.flush().ok()
}
impl App {
    #[cfg(not(native_test))]
    pub(crate) fn notice_worker() -> Option<i32> {
        if std::env::args_os().nth(1).as_deref() != Some(std::ffi::OsStr::new(ARG)) {
            return None;
        }
        unsafe {
            SetErrorMode(0x8003);
        }
        // The normal parent kills the worker first. Bound its lifetime even
        // if the launcher itself exits while a provider is blocking in COM.
        let guard = thread::Builder::new().name("wechat-timeout".into()).spawn(|| {
            thread::sleep(TIMEOUT + Duration::from_millis(400));
            unsafe {
                TerminateProcess(-1, 2);
            }
        });
        Some(if guard.is_ok() && serve().is_some() { 0 } else { 1 })
    }
}

// Pump the worker pipe without a blocking read or wait on the UI thread.
// Only one request can own the foreground grant at a time.
struct Job {
    child: Child,
    start: Instant,
    mode: Mode,
    win: Window,
    origin: Entry,
    output: Vec<u8>,
}
impl Drop for Job {
    fn drop(&mut self) {
        if self.child.try_wait().ok().flatten().is_none() {
            let _ = self.child.kill();
        }
    }
}
impl Job {
    fn begin(owner: H, win: Window, origin: Entry, mode: Mode) -> Option<Self> {
        if cfg!(native_test)
            || unsafe { GetForegroundWindow() } != owner
            || !client(&win.path)
            || Window::resolve(win.hwnd).as_ref() != Some(&win)
        {
            return None;
        }
        let request = Request {
            mode,
            owner,
            hwnd: win.hwnd,
            pid: win.pid,
            birth: win.birth,
            row: origin.chat.as_ref().map(|c| c.row.clone()),
        };
        let child = Command::new(std::env::current_exe().ok()?)
            .arg(ARG)
            .creation_flags(0x08000000)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .ok()?;
        let mut job = Self { child, start: Instant::now(), mode, win, origin, output: Vec::new() };
        if mode != Mode::Read && unsafe { AllowSetForegroundWindow(job.child.id()) } == 0 {
            return None;
        }
        job.child.stdin.take()?.write_all(&request.encode()).ok()?;
        Some(job)
    }
    fn poll(&mut self) -> Option<Option<Vec<Session>>> {
        if self.start.elapsed() >= TIMEOUT {
            return Some(None);
        }
        let exit = match self.child.try_wait() {
            Ok(v) => v,
            Err(_) => return Some(None),
        };
        if let Some(out) = &mut self.child.stdout {
            let mut n = 0;
            let peek = unsafe {
                PeekNamedPipe(
                    out.as_raw_handle() as H,
                    ptr::null_mut(),
                    0,
                    ptr::null_mut(),
                    &mut n,
                    ptr::null_mut(),
                )
            };
            if peek != 0 && n > 0 {
                if self.output.len() + n as usize > MAX_REPLY {
                    return Some(None);
                }
                let begin = self.output.len();
                self.output.resize(begin + n as usize, 0);
                if out.read_exact(&mut self.output[begin..]).is_err() {
                    return Some(None);
                }
            }
        }
        Some(if exit?.success() { reply(&self.output) } else { None })
    }
}

#[derive(Default)]
pub(super) struct Chats {
    job: Option<Job>,
    probed: Option<i64>,
    // Keep anonymous read markers only for the current taskbar flash.
    stamp: i64,
    seen: HashSet<Vec<i32>>,
}
impl Entry {
    pub(super) fn chat_summary(&self) -> Option<(&str, String)> {
        if self.window.is_none() {
            return None;
        }
        let row = &self.chat.as_ref()?.row;
        Some((&row.name, format!("微信 · {} 条未读消息", row.badge)))
    }
    pub(super) fn recover_chat(&mut self, old: &[Entry]) {
        if !self.query() {
            return;
        }
        self.chat = old
            .iter()
            .find(|v| {
                v.window.is_none()
                    && v.key() == self.key()
                    && v.app_id == self.app_id
                    && v.title == self.title
                    && v.source == self.source
            })
            .and_then(|e| e.chat.clone());
    }
    fn query(&self) -> bool {
        !self.done
            && self.source == "微信"
            && self.chat.is_none()
            && (self.window.as_ref().is_some_and(|w| client(&w.path))
                || (self.exact_title
                    && sender_id(&self.app_id)
                    && self.title != self.source
                    && name_ok(&self.title)))
    }
}
impl Inbox {
    pub(super) fn chat_opening(&self) -> bool {
        self.chats.job.as_ref().is_some_and(|j| j.mode != Mode::Read)
    }
    pub(super) fn collapse_chats(&mut self) {
        self.chats.job = None;
        self.chats.probed = None;
        let mut remaining = None;
        self.entries.retain_mut(|v| {
            let Some(chat) = v.chat.take() else { return true };
            if v.window.is_none() {
                return true;
            }
            if v.done && v.stamp.utc == self.chats.stamp {
                self.chats.seen.insert(chat.row.id);
            }
            if remaining.is_none() || !v.done {
                remaining = Some(v.clone());
            }
            false
        });
        if let Some(e) = remaining {
            self.entries.push(e);
        }
        self.recalc();
    }
    fn attach(&mut self, origin: &Entry, window: &Window, rows: Vec<Session>) -> bool {
        if !self.open || rows.is_empty() {
            return false;
        }
        let Some(index) = self.entries.iter().position(|v| v == origin && !v.done) else { return false };
        if origin.window.is_some() {
            if origin.window.as_ref() != Some(window) {
                return false;
            }
            if self.chats.stamp != origin.stamp.utc {
                self.chats.stamp = origin.stamp.utc;
                self.chats.seen.clear();
            }
            self.entries.remove(index);
            for row in rows {
                let mut v = origin.clone();
                v.done = self.chats.seen.contains(&row.id);
                v.chat = Some(Box::new(Target { window: window.clone(), row }));
                self.entries.push(v);
            }
        } else {
            for item in self.entries.iter_mut().filter(|v| v.query() && v.window.is_none()) {
                if let Some(row) = rows.iter().find(|r| r.name == item.title) {
                    item.chat = Some(Box::new(Target { window: window.clone(), row: row.clone() }));
                }
            }
        }
        self.recalc();
        true
    }
}

impl App {
    fn chat_window(&self, e: &Entry) -> Option<Window> {
        if let Some(target) = &e.chat {
            return Some(target.window.clone());
        }
        if let Some(w) = &e.window {
            return client(&w.path).then(|| w.clone());
        }
        // A toast does not identify a native WeChat account. Never guess when
        // multiple windows could own a title.
        let mut matches = self
            .tasks
            .iter()
            .filter(|task| client(&task.path))
            .flat_map(|t| t.windows.iter())
            .filter_map(|h| Window::resolve(*h))
            .filter(|w| client(&w.path));
        let first = matches.next()?;
        matches.next().is_none().then_some(first)
    }
    pub(super) fn begin_chat(&mut self, e: &Entry) -> bool {
        if self.testing || e.source != "微信" {
            return false;
        }
        if self.inbox.chat_opening() {
            return true;
        }
        let Some(win) = self.chat_window(e) else {
            if e.chat.is_some() || e.window.is_some() {
                self.inbox.status = "微信窗口已变化，请刷新后重试。";
                return true;
            }
            if self.tasks.iter().any(|task| client(&task.path)) {
                self.inbox.status = "无法确定对应的微信窗口，请在微信中查看。";
                return true;
            }
            return false;
        };
        self.inbox.chats.job = None;
        let mode = if e.chat.is_some() { Mode::Select } else { Mode::Activate };
        self.inbox.chats.job = Job::begin(self.windows[INBOX], win, e.clone(), mode);
        self.inbox.status = if self.inbox.chats.job.is_some() {
            "正在打开微信…"
        } else {
            "微信窗口已变化，请刷新后重试。"
        };
        true
    }
    pub(super) fn chat_tick(&mut self) -> bool {
        if self.testing || !self.inbox.open {
            return false;
        }
        let owner = self.windows[INBOX];
        if let Some(job) = &mut self.inbox.chats.job {
            if !self.inbox.entries.contains(&job.origin) {
                self.inbox.chats.job = None;
                self.inbox.status = "";
                return true;
            }
            let Some(result) = job.poll() else { return false };
            let job = self.inbox.chats.job.take().unwrap();
            if job.mode == Mode::Read {
                return result.is_some_and(|rows| self.inbox.attach(&job.origin, &job.win, rows));
            }
            if result.is_some_and(|s| s.is_empty()) {
                self.inbox.read(self.store.directory(), |e| e == &job.origin);
                hide(owner);
                self.inbox.status = "";
            } else {
                self.inbox.status = if job.mode == Mode::Select {
                    "暂时无法安全定位该会话，请刷新或在微信中查看。"
                } else {
                    "微信未响应，请从系统托盘打开。"
                };
            }
            return true;
        }
        if unsafe { GetForegroundWindow() } != owner {
            return false;
        }
        let Some(entry) = self.inbox.entries.iter().find(|v| v.query()) else { return false };
        if self.inbox.chats.probed == Some(entry.stamp.utc) {
            return false;
        }
        if entry.window.is_none() && !self.tasks.iter().any(|t| client(&t.path)) {
            return false;
        }
        self.inbox.chats.probed = Some(entry.stamp.utc);
        let Some(win) = self.chat_window(entry) else { return false };
        if !available(&win) {
            return false;
        }
        self.inbox.chats.job = Job::begin(owner, win, entry.clone(), Mode::Read);
        false
    }
}

#[cfg(native_test)]
pub(super) fn check(app: &mut App, window: &Window, stamp: Stamp) {
    assert!(app.testing);
    fixture::check(app.windows[INBOX]);
    uia::check();
    let session = |name: &str, id| Session { name: name.into(), badge: "3".into(), id: vec![42, id] };
    assert_eq!(parse_label("设计组 已置顶 [99+条] 消息预览"), Some(("设计组", "99+")));
    assert_eq!(parse_label("测试联系人 （5 条新消息）"), Some(("测试联系人", "5")));
    assert_eq!(parse_label("小明 (1条新消息)\n消息内容"), Some(("小明", "1")));
    for s in [
        "小明 18:03 你好",
        "[3条]",
        "小明 [03条]",
        "小明 [123456条]",
        "小明\n群 [1条]",
        "小明 [2+3条]",
        "小明 [0条]",
        "小明[3条]",
    ] {
        assert!(parse_label(s).is_none(), "{s}");
    }
    assert!(!client("wxwork.exe"));
    assert!(!client("WeChat.exe.tmp"));
    assert!(client(&window.path));
    let first = session("测试联系人", 7);
    let mut second = session("项目讨论组", 8);
    second.badge = "99+".into();
    let cells = vec![(first.clone(), 1), (second.clone(), 2)];
    assert_eq!(unique(&cells, &first), Some(&1));
    assert!(unique(&cells, &session("测试联系人", 8)).is_none());
    assert!(unique(&cells, &session("同名联系人", 7)).is_none());
    for duplicate in [session("测试联系人", 9), session("另一个人", 7)] {
        let mut ambiguous = cells.clone();
        ambiguous.push((duplicate, 3));
        assert!(unique(&ambiguous, &first).is_none());
    }
    let req = Request { mode: Mode::Select, owner: 1, hwnd: 2, pid: 7, birth: 123, row: Some(first.clone()) };
    let mut bytes = req.encode();
    assert_eq!(Request::decode(&bytes).unwrap().row, req.row);
    for n in 0..bytes.len() {
        assert!(Request::decode(&bytes[..n]).is_none())
    }
    bytes.push(0);
    assert!(Request::decode(&bytes).is_none());
    let mut wire = vec![2];
    first.put(&mut wire);
    second.put(&mut wire);
    let rows = reply(&wire).unwrap();
    assert_eq!(rows, vec![first.clone(), second.clone()]);
    assert!(reply(&[17]).is_none());
    let cfg = Value::Nil;
    let mut data = Inbox::default();
    data.open = true;
    data.rollover(stamp.day);
    data.flash(window.clone(), stamp, &cfg);
    let original = data.entries[0].clone();
    let mut recycled = window.clone();
    recycled.birth += 1;
    assert!(!data.attach(&original, &recycled, rows.clone()));
    assert!(data.attach(&original, window, rows.clone()));
    assert_eq!(data.selected().count(), 2);
    assert!(!data.attach(&original, window, rows.clone()));
    data.access = Access::Allowed;
    std::mem::swap(&mut app.inbox, &mut data);
    let images = app.store.directory().parent().unwrap().to_owned();
    super::super::check::capture(app, &images, INBOX, "wechat-inbox");
    let row = app.inbox.generation + ROW;
    assert!(app.hits[INBOX].iter().any(|(_, action)| *action == A::Inbox(row)));
    app.inbox_action(row);
    assert_eq!(app.inbox.selected().count(), 2);
    assert!(app.inbox.chats.job.is_none());
    app.inbox_action(row + 1);
    assert_eq!(app.inbox.selected().count(), 1);
    app.inbox_action(REFRESH);
    std::mem::swap(&mut app.inbox, &mut data);
    assert!(data.entries[0].chat.is_none());
    assert_eq!(data.selected().count(), 1);
    let active = data.entries[0].clone();
    assert!(data.attach(&active, window, rows.clone()));
    assert_eq!(data.selected().count(), 1);
    let mut toast = Entry::toast(3, stamp, "微信", "WeChat").unwrap();
    toast.title = "测试联系人".into();
    assert!(!toast.query(), "a transformed title must not identify a conversation");
    toast.exact_title = true;
    assert!(toast.query());
    let mut unrelated = toast.clone();
    unrelated.app_id = "Other.App".into();
    assert!(!unrelated.query());
    data.install(Ok(vec![toast.clone()]), &cfg);
    assert_eq!(data.entries.len(), 1);
    assert!(data.attach(&toast, window, rows));
    assert_eq!(data.entries[0].chat.as_ref().unwrap().row, first);
    data.install(Ok(vec![toast.clone()]), &cfg);
    assert_eq!(data.entries[0].chat.as_ref().unwrap().row, first);
    toast.title = "测试".into();
    data.install(Ok(vec![toast]), &cfg);
    assert!(data.entries[0].chat.is_none());
}
