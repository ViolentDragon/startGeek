//! Android pairing and mirror lifecycle. The launch paths share one state
//! machine with the synthetic backend used by the isolated test harness.
use super::{link, tools};
use std::{
    fs,
    io::{Read, Write},
    net::SocketAddr,
    os::windows::{io::AsRawHandle, process::CommandExt},
    process::{Command, Stdio},
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc,
    },
    thread,
    time::Duration,
};

type Answer<T> = Result<T, &'static str>;
const ENDPOINT: &str = "请输入手机的 IP 和端口，例如 192.168.1.20:37845。";
const CODE: &str = "请输入手机显示的六位配对码。";
const USB_MULTIPLE: &str = "检测到多部 USB 手机，请只保留要投屏的一部。";
const MANY: &str = "发现多部手机，请在「更多选项」中指定目标地址。";
const CONNECT_SUFFIX: &str = "._adb-tls-connect._tcp";
const STOPPED: &str = "操作已结束。";
pub(super) const PAIRED: &str = "配对成功，请填写无线调试主页的连接信息。";
pub(super) const NO_PAIR: &str = "未找到已授权的无线手机，请输入手机显示的六位配对码。";
const TOOL_ERROR: &str = "投屏组件运行失败，请检查本地应用目录。";
const LIMIT: usize = 65536;

#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub(super) enum Mode {
    #[default]
    Usb,
    Lan,
    Pan,
}
pub(super) enum Request {
    Usb(bool),
    Quick(String),
    ManualPair(String, String, bool),
    Address(String, bool),
}
impl Request {
    pub fn validate(&self) -> Answer<()> {
        match self {
            Self::Usb(_) => {}
            Self::Quick(code) if !code.is_empty() => valid_code(code)?,
            Self::Quick(_) => {}
            Self::ManualPair(addr, code, pan) => {
                valid_code(code)?;
                parse(addr, *pan)?;
            }
            Self::Address(addr, pan) => {
                parse(addr, *pan)?;
            }
        }
        Ok(())
    }
}
fn valid_code(s: &str) -> Answer<()> {
    if s.len() == 6 && s.bytes().all(|b| b.is_ascii_digit()) {
        Ok(())
    } else {
        Err(CODE)
    }
}
fn parse(s: &str, pan: bool) -> Answer<SocketAddr> {
    let trimmed = s.trim();
    let normalized;
    let text = if pan && !trimmed.contains(':') {
        normalized = format!("0.0.0.0:{trimmed}");
        &normalized
    } else {
        trimmed
    };
    let p = text.rsplit_once(':').map(|(_, p)| p).unwrap_or("");
    let err = if pan { "请填写有效端口，或粘贴完整的 IP 和端口。" } else { ENDPOINT };
    if p.len() > 5 || !p.bytes().all(|n| n.is_ascii_digit()) {
        return Err(err);
    }
    text.parse::<SocketAddr>().ok().filter(|a| a.port() != 0).ok_or(err)
}
fn device_id(s: &str) -> bool {
    s.strip_prefix("adb-").is_some_and(|v| {
        (1..=100).contains(&v.len())
            && v.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'_'))
    })
}
fn instance(serial: &str) -> Option<&str> {
    serial.trim_end_matches('.').strip_suffix(CONNECT_SUFFIX).filter(|s| device_id(s))
}
fn devices(s: &str) -> Vec<String> {
    let mut found = Vec::new();
    for line in s.lines() {
        let mut parts = line.split_whitespace();
        let Some(first) = parts.next() else { continue };
        if parts.next() != Some("device") || parts.next().is_some() {
            continue;
        }
        let serial = if instance(first).is_some() {
            first.to_owned()
        } else if let Ok(addr) = parse(first, false) {
            addr.to_string()
        } else {
            continue;
        };
        if !found.contains(&serial) {
            found.push(serial);
        }
    }
    found
}
fn services(s: &str, pair: bool, host: Option<SocketAddr>, id: Option<&str>) -> Vec<(String, SocketAddr)> {
    let kind = if pair { "_adb-tls-pairing._tcp" } else { "_adb-tls-connect._tcp" };
    let mut found = Vec::new();
    for line in s.lines() {
        let mut parts = line.split_whitespace();
        let (Some(key), Some(service), Some(addr), None) =
            (parts.next(), parts.next(), parts.next(), parts.next())
        else {
            continue;
        };
        if !device_id(key)
            || id.is_some_and(|match_id| key != match_id)
            || kind != service.trim_end_matches('.')
        {
            continue;
        }
        let Ok(endpoint) = parse(addr, false) else { continue };
        if host.is_some_and(|mut h| {
            h.set_port(endpoint.port());
            h != endpoint
        }) {
            continue;
        }
        if !found.iter().any(|(_, a)| *a == endpoint) {
            found.push((key.into(), endpoint));
        }
    }
    found
}

#[derive(Debug)]
pub(super) enum Event {
    Hint(&'static str),
    Connected,
    Done(Answer<&'static str>),
}
struct Reply {
    ok: bool,
    output: String,
    error: String,
}
trait Backend {
    fn adb(&mut self, args: &[&str], input: Option<&str>, timeout: u64) -> Answer<Reply>;
    fn mirror(&mut self, args: &[&str]) -> Answer<()>;
    fn notify(&self, event: Event);
    fn wait(&self, ms: u64) -> Answer<()>;
    fn saved(&self) -> Option<String>;
    fn remember(&mut self, id: &str);
    fn endpoint(&self, address: &str, pan: bool) -> Answer<SocketAddr> {
        let addr = parse(address, pan)?;
        if pan {
            Ok(SocketAddr::new(link::gateway()?.into(), addr.port()))
        } else {
            Ok(addr)
        }
    }
    fn start(&mut self, device: &str, pan: bool) -> Answer<()> {
        let mut args = vec![device, "--window-title=启格 · 手机投屏"];
        if pan {
            args.extend(["--max-size=640", "--max-fps=15", "--video-bit-rate=500K", "--no-audio"]);
        }
        self.notify(Event::Connected);
        self.mirror(&args)
    }
    fn usb(&mut self, auto: bool) -> Answer<()> {
        if auto {
            self.notify(Event::Hint("正在等待手机授权…"));
            if !self.adb(&["-d", "wait-for-device"], None, 0)?.ok {
                return Err("无法等待 USB 手机就绪，请重新插入数据线。");
            }
        }
        let mut last = "";
        let started = std::time::Instant::now();
        loop {
            let result = self.adb(&["-d", "get-state"], None, 8000)?;
            if result.ok && result.output.trim() == "device" {
                return self.start("--select-usb", false);
            }
            let s = format!("{} {}", result.output, result.error).to_ascii_lowercase();
            let hint = if s.contains("more than one") || s.contains("multiple devices") {
                return Err(USB_MULTIPLE);
            } else if s.contains("unauthorized") || s.contains("authorizing") {
                "请解锁手机并允许 USB 调试，启格会自动继续。"
            } else if s.contains("offline") || s.contains("no device") || s.contains("not found") {
                "请用数据线连接手机并开启 USB 调试。"
            } else {
                return Err("无法连接手机，请检查数据线及 USB 驱动。");
            };
            if started.elapsed().as_secs() >= 60 {
                return Err("等待 USB 授权超时，请检查数据线和 USB 调试。");
            }
            if hint != last {
                last = hint;
                self.notify(Event::Hint(hint));
            }
            self.wait(900)?;
        }
    }
    fn pair(&mut self, addr: SocketAddr, code: &str) -> Answer<()> {
        valid_code(code)?;
        self.notify(Event::Hint("正在配对…"));
        let answer = self.adb(&["pair", &addr.to_string()], Some(code), 30000)?;
        if !answer.ok || !answer.output.to_ascii_lowercase().contains("successfully paired") {
            return Err("配对失败，请重新打开手机的配对弹窗并核对配对端口和新配对码。");
        }
        Ok(())
    }
    fn network(&mut self, addr: SocketAddr, pan: bool, remember: Option<&str>) -> Answer<()> {
        let serial = addr.to_string();
        self.notify(Event::Hint("正在连接手机…"));
        let reply = self.adb(&["connect", &serial], None, 20000)?;
        let output = reply.output.to_ascii_lowercase();
        let connected = format!("connected to {serial}");
        let existing = format!("already {connected}");
        let own = output.lines().any(|line| line.trim() == connected);
        if !reply.ok || !(own || output.lines().any(|line| line.trim() == existing)) {
            return Err(if pan {
                "蓝牙连接失败，请检查个人区域网、配对和调试端口。"
            } else {
                "连接失败，请确认在同一局域网，已配对且连接端口正确。"
            });
        }
        let result = (|| {
            let state = self.adb(&["-s", &serial, "get-state"], None, 8000)?;
            if !state.ok || state.output.trim() != "device" {
                return Err("手机未就绪，请在手机上允许调试或重新配对。");
            }
            if let Some(id) = remember {
                self.remember(id);
            }
            self.start(&format!("--serial={serial}"), pan)
        })();
        // ADB's daemon can be shared with another instance or IDE. Disconnect
        // only the exact endpoint we opened, never a pre-existing transport.
        if own {
            let _ = self.adb(&["disconnect", &serial], None, 3000);
        }
        result
    }
    fn discover(
        &mut self,
        pair: bool,
        host: Option<SocketAddr>,
        id: Option<&str>,
    ) -> Answer<Vec<(String, SocketAddr)>> {
        let reply = self.adb(&["mdns", "services"], None, 8000)?;
        if !reply.ok || reply.output.len() >= LIMIT {
            return Ok(vec![]);
        }
        Ok(services(&reply.output, pair, host, id))
    }
    fn find(&mut self, pair: bool, host: Option<SocketAddr>) -> Answer<(String, SocketAddr)> {
        let now = std::time::Instant::now();
        for _ in 0..16 {
            let mut found = self.discover(pair, host, None)?;
            if found.len() > 1 {
                return Err(MANY);
            }
            if let Some(a) = found.pop() {
                return Ok(a);
            }
            if now.elapsed().as_secs() >= 7 {
                break;
            }
            self.wait(450)?;
        }
        Err(if pair {
            "未发现配对中的手机，请保持配对弹窗打开，或使用手动配对。"
        } else {
            "已配对，请在更多选项中输入无线调试主页的连接地址。"
        })
    }
    fn reconnect(&mut self) -> Answer<()> {
        let last = self.saved();
        let started = std::time::Instant::now();
        for _ in 0..6 {
            let list = self.adb(&["devices"], None, 8000)?;
            if !list.ok || list.output.len() >= LIMIT {
                return Err("无法读取完整的手机列表，请在更多选项中指定手机。");
            }
            let paired = devices(&list.output);
            if let Some(id) = &last {
                if let Some(device) = paired.iter().find(|d| instance(d) == Some(id)) {
                    return self.start(&format!("--serial={device}"), false);
                }
                let matches = self.discover(false, None, Some(id))?;
                if let [(_, addr)] = matches.as_slice() {
                    return self.network(*addr, false, None);
                }
            }
            if paired.len() > 1 {
                return Err(MANY);
            }
            if let Some(device) = paired.first() {
                if let Some(id) = instance(device) {
                    self.remember(id);
                }
                return self.start(&format!("--serial={device}"), false);
            }
            if started.elapsed().as_millis() >= 2200 {
                break;
            }
            self.wait(400)?;
        }
        Err(NO_PAIR)
    }
    fn run(&mut self, request: Request) -> Answer<&'static str> {
        request.validate()?;
        match request {
            Request::Usb(auto) => self.usb(auto)?,
            Request::Quick(s) if s.is_empty() => self.reconnect()?,
            Request::Quick(s) => {
                let (_, pair) = self.find(true, None)?;
                self.pair(pair, &s)?;
                drop(s);
                let (id, addr) = self.find(false, Some(pair))?;
                self.network(addr, false, Some(&id))?;
            }
            Request::ManualPair(address, code, pan) => {
                self.pair(self.endpoint(&address, pan)?, &code)?;
                return Ok(PAIRED);
            }
            Request::Address(address, pan) => self.network(self.endpoint(&address, pan)?, pan, None)?,
        }
        Ok("投屏已结束。")
    }
}

extern "system" {
    fn PeekNamedPipe(
        handle: usize,
        buf: usize,
        capacity: u32,
        read: usize,
        available: &mut u32,
        left: usize,
    ) -> i32;
}
// Poll the two pipes without ever waiting for a stale ADB server's inherited
// handles to close, continuing to drain even after reaching the text limit.
fn drain(stream: &mut (impl Read + AsRawHandle), out: &mut Vec<u8>) {
    let mut temp = [0u8; 4096];
    for _ in 0..32 {
        let mut available = 0;
        if unsafe { PeekNamedPipe(stream.as_raw_handle() as usize, 0, 0, 0, &mut available, 0) } == 0
            || available == 0
        {
            break;
        }
        let max = (available as usize).min(temp.len());
        let Ok(n) = stream.read(&mut temp[..max]) else {
            break;
        };
        if n == 0 {
            break;
        }
        out.extend_from_slice(&temp[..n.min(LIMIT - out.len())]);
    }
}

struct Session {
    package: tools::Package,
    cancel: Arc<AtomicBool>,
    tx: mpsc::Sender<Event>,
}
impl Session {
    fn execute(&self, program: &str, args: &[&str], input: Option<&str>, timeout: u64) -> Answer<Reply> {
        let cleanup = args.first() == Some(&"disconnect");
        let canceled = || !cleanup && self.cancel.load(Ordering::Acquire);
        if canceled() {
            return Err(STOPPED);
        }
        let dir = &self.package.directory;
        let mirror = program == "scrcpy.exe";
        let pipe = || if mirror { Stdio::null() } else { Stdio::piped() };
        let mut child = Command::new(dir.join(program))
            .args(args)
            .current_dir(dir)
            .env("ADB", dir.join("adb.exe"))
            .env("SCRCPY_SERVER_PATH", dir.join("scrcpy-server"))
            .creation_flags(0x08000000)
            .stdin(if input.is_some() { Stdio::piped() } else { Stdio::null() })
            .stdout(pipe())
            .stderr(pipe())
            .spawn()
            .map_err(|_| TOOL_ERROR)?;
        let result = (|| {
            if let Some(code) = input {
                let mut stdin = child.stdin.take().ok_or(TOOL_ERROR)?;
                writeln!(stdin, "{code}").map_err(|_| TOOL_ERROR)?;
            }
            let start = std::time::Instant::now();
            let (mut out, mut err) = (Vec::new(), Vec::new());
            loop {
                if canceled() {
                    return Err(STOPPED);
                }
                if timeout != 0 && start.elapsed().as_millis() >= timeout as u128 {
                    return Err("手机响应超时，请检查连接后重试。");
                }
                let done = child.try_wait().map_err(|_| TOOL_ERROR)?;
                if let Some(s) = child.stdout.as_mut() {
                    drain(s, &mut out);
                }
                if let Some(s) = child.stderr.as_mut() {
                    drain(s, &mut err);
                }
                if let Some(exit) = done {
                    return Ok(Reply {
                        ok: exit.success(),
                        output: String::from_utf8_lossy(&out).into_owned(),
                        error: String::from_utf8_lossy(&err).into_owned(),
                    });
                }
                thread::sleep(Duration::from_millis(if timeout == 0 { 150 } else { 35 }));
            }
        })();
        if result.is_err() {
            let _ = child.kill();
            let _ = child.wait();
        }
        result
    }
    fn history(&self) -> std::path::PathBuf {
        self.package.directory.parent().unwrap().join("last-wireless-device.txt")
    }
}
fn read_history(file: &std::path::Path) -> Option<String> {
    let meta = file.symlink_metadata().ok()?;
    if !meta.is_file() || meta.len() > 128 {
        return None;
    }
    let mut text = String::new();
    fs::File::open(file).ok()?.take(129).read_to_string(&mut text).ok()?;
    let id = text.trim_start_matches('\u{feff}').trim();
    device_id(id).then(|| id.to_owned())
}
impl Backend for Session {
    fn adb(&mut self, args: &[&str], input: Option<&str>, timeout: u64) -> Answer<Reply> {
        self.execute("adb.exe", args, input, timeout)
    }
    fn mirror(&mut self, args: &[&str]) -> Answer<()> {
        if self.execute("scrcpy.exe", args, None, 0)?.ok {
            Ok(())
        } else {
            Err("投屏已中断，请检查手机连接。")
        }
    }
    fn notify(&self, event: Event) {
        let _ = self.tx.send(event);
    }
    fn wait(&self, ms: u64) -> Answer<()> {
        for _ in 0..ms.div_ceil(50) {
            if self.cancel.load(Ordering::Acquire) {
                return Err(STOPPED);
            }
            thread::sleep(Duration::from_millis(50));
        }
        Ok(())
    }
    fn saved(&self) -> Option<String> {
        let file = self.history();
        // A first explicit wireless reconnect can reuse the stable edition's
        // device id. All writes stay in the preview's independent directory.
        read_history(&file).or_else(|| {
            let local = file.parent()?.parent()?.parent()?;
            read_history(&local.join("QigeLauncher").join("PhoneTools").join(file.file_name()?))
        })
    }
    fn remember(&mut self, id: &str) {
        if !device_id(id) {
            return;
        }
        let file = self.history();
        let tmp = file.with_extension(format!("{}.tmp", std::process::id()));
        if let Ok(mut f) = fs::File::create_new(&tmp) {
            let ok = f.write_all(id.as_bytes()).is_ok();
            drop(f);
            if !ok || fs::rename(&tmp, &file).is_err() {
                let _ = fs::remove_file(tmp);
            }
        }
    }
}

pub(super) struct Job {
    pub rx: mpsc::Receiver<Event>,
    pub cable: Option<String>,
    cancel: Arc<AtomicBool>,
    thread: Option<thread::JoinHandle<()>>,
}
impl Job {
    pub fn begin(request: Request, cable: Option<String>) -> Self {
        let (tx, rx) = mpsc::channel();
        let cancel = Arc::new(AtomicBool::new(false));
        let signal = cancel.clone();
        let thread = thread::spawn(move || {
            let result = (|| {
                let base = std::path::PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(TOOL_ERROR)?)
                    .join("QigeLauncher-Rust")
                    .join("PhoneTools");
                let package = tools::Package::prepare(&base, &signal)?;
                Session { package, cancel: signal.clone(), tx: tx.clone() }.run(request)
            })();
            let _ = tx.send(Event::Done(if signal.load(Ordering::Acquire) { Ok(STOPPED) } else { result }));
        });
        Self { rx, cable, cancel, thread: Some(thread) }
    }
    pub fn cancel(&self) {
        self.cancel.store(true, Ordering::Release);
    }
    pub fn canceled(&self) -> bool {
        self.cancel.load(Ordering::Acquire)
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        self.cancel();
        if let Some(job) = self.thread.take() {
            let _ = job.join();
        }
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    use std::collections::VecDeque;
    #[derive(Default)]
    struct Fake {
        replies: VecDeque<&'static str>,
        log: Vec<String>,
        remembered: Option<String>,
        cancel: bool,
    }
    impl Backend for Fake {
        fn adb(&mut self, args: &[&str], input: Option<&str>, _: u64) -> Answer<Reply> {
            self.log.push(args.join(" "));
            assert_eq!(input, if args[0] == "pair" { Some("012345") } else { None });
            let s = self.replies.pop_front().unwrap_or("");
            Ok(Reply { ok: !s.starts_with('!'), output: s.into(), error: String::new() })
        }
        fn mirror(&mut self, args: &[&str]) -> Answer<()> {
            self.log.push(args.join(" "));
            Ok(())
        }
        fn notify(&self, _: Event) {}
        fn wait(&self, _: u64) -> Answer<()> {
            if self.cancel {
                Err(STOPPED)
            } else {
                Ok(())
            }
        }
        fn saved(&self) -> Option<String> {
            self.remembered.clone()
        }
        fn remember(&mut self, id: &str) {
            self.remembered = Some(id.into());
        }
        fn endpoint(&self, addr: &str, pan: bool) -> Answer<SocketAddr> {
            let addr = parse(addr, pan)?;
            Ok(if pan { SocketAddr::new([192, 0, 2, 5].into(), addr.port()) } else { addr })
        }
    }
    for invalid in [
        "--help",
        "192.0.2.1",
        "192.0.2.1:0",
        "192.0.2.1:65536",
        "192.0.2.1:55 -d",
        "300.0.0.1:6",
        "192.0.2.010:5555",
    ] {
        assert!(parse(invalid, false).is_err());
    }
    assert_eq!(parse(" [2001:db8::1]:5555 ", false).unwrap().to_string(), "[2001:db8::1]:5555");
    assert!(parse("65536", true).is_err());
    assert_eq!(Request::Quick("1234".into()).validate(), Err(CODE));
    let mut f = Fake::default();
    assert_eq!(f.run(Request::Quick(String::new())), Err(NO_PAIR));
    f.replies.extend(["!more than one device"]);
    assert_eq!(f.run(Request::Usb(false)), Err(USB_MULTIPLE));
    f.replies.extend(["!unauthorized"]);
    f.cancel = true;
    assert_eq!(f.run(Request::Usb(false)), Err(STOPPED));
    f.cancel = false;
    f.replies.extend(["", "!unauthorized", "device"]);
    f.run(Request::Usb(true)).unwrap();
    assert!(f.log.last().unwrap().contains("--select-usb"));
    f.log.clear();
    f.replies.extend(["!refused"]);
    assert!(f.run(Request::Address("192.0.2.1:8888".into(), false)).is_err());
    assert_eq!(f.log, ["connect 192.0.2.1:8888"]);
    f.log.clear();
    f.replies.extend(["already connected to 192.0.2.1:8888", "device"]);
    f.run(Request::Address("192.0.2.1:8888".into(), false)).unwrap();
    assert!(f.log.last().unwrap().contains("--serial=192.0.2.1:8888"));
    assert!(!f.log.iter().any(|cmd| cmd.starts_with("disconnect")));
    f.log.clear();
    f.replies.extend(["connected to 192.0.2.1:8888", "offline"]);
    assert!(f.run(Request::Address("192.0.2.1:8888".into(), false)).is_err());
    assert_eq!(f.log.len(), 3);
    f.log.clear();
    f.replies.extend([
        "adb-1 _adb-tls-pairing._tcp. 192.0.2.1:4555",
        "Successfully paired",
        "adb-2 _adb-tls-connect._tcp 192.0.2.2:8888\nadb-1 _adb-tls-connect._tcp 192.0.2.1:8888",
        "connected to 192.0.2.1:8888",
        "device",
        "",
    ]);
    f.run(Request::Quick("012345".into())).unwrap();
    assert_eq!(f.remembered.as_deref(), Some("adb-1"));
    assert!(f.log.iter().all(|s| !s.contains("012345")));
    assert_eq!(f.log.last().unwrap(), "disconnect 192.0.2.1:8888");
    f.replies.extend(["adb-2._adb-tls-connect._tcp device\nadb-1._adb-tls-connect._tcp device"]);
    f.run(Request::Quick(String::new())).unwrap();
    assert!(f.log.last().unwrap().contains("--serial=adb-1."));
    f.remembered = None;
    f.replies.extend(["192.0.2.1:1 device\n192.0.2.2:2 device"]);
    assert_eq!(f.run(Request::Quick(String::new())), Err(MANY));
    f.replies.extend(["Successfully paired", "connected to 192.0.2.5:1234", "device", ""]);
    assert_eq!(f.run(Request::ManualPair("8888".into(), "012345".into(), true)), Ok(PAIRED));
    f.run(Request::Address("192.0.2.8:1234".into(), true)).unwrap();
    let mirror = &f.log[f.log.len() - 2];
    assert!(
        mirror.contains("192.0.2.5:1234") && mirror.contains("--no-audio") && mirror.contains("--max-fps=15")
    );
}
