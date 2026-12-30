//! Explicit, read-only compatibility command for the native test binary.
//! No library, listener, launcher windows, command runner, titles, or names.
use super::*;

#[repr(C)]
struct Process {
    size: u32,
    usage: u32,
    pid: u32,
    heap: usize,
    module: u32,
    threads: u32,
    parent: u32,
    priority: i32,
    flags: u32,
    exe: [u16; 260],
}
extern "system" {
    fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> H;
    fn Process32FirstW(snapshot: H, item: &mut Process) -> i32;
    fn Process32NextW(snapshot: H, item: &mut Process) -> i32;
    fn EnumWindows(callback: unsafe extern "system" fn(H, H) -> i32, data: H) -> i32;
}
struct Candidates {
    clients: HashSet<u32>,
    windows: Vec<H>,
}
unsafe extern "system" fn collect(hwnd: H, data: H) -> i32 {
    let list = &mut *(data as *mut Candidates);
    let mut pid = 0;
    if GetWindowThreadProcessId(hwnd, &mut pid) != 0 && list.clients.contains(&pid) {
        list.windows.push(hwnd);
    }
    1
}
fn candidates() -> Option<Candidates> {
    let mut list = Candidates { clients: HashSet::new(), windows: vec![] };
    unsafe {
        let handle = CreateToolhelp32Snapshot(2, 0);
        if handle == -1 {
            return None;
        }
        let mut p: Process = std::mem::zeroed();
        p.size = std::mem::size_of::<Process>() as u32;
        let mut ok = Process32FirstW(handle, &mut p);
        while ok != 0 {
            if client(&string(&p.exe)) {
                list.clients.insert(p.pid);
            }
            ok = Process32NextW(handle, &mut p);
        }
        CloseHandle(handle);
        if !list.clients.is_empty() && EnumWindows(collect, std::ptr::addr_of_mut!(list) as H) == 0 {
            return None;
        }
    }
    Some(list)
}
fn inspect() -> Option<[usize; 7]> {
    let list = candidates()?;
    let mut stats = [list.clients.len(), list.windows.len(), 0, 0, 0, 0, 0];
    for hwnd in list.windows {
        if !visible(hwnd) || unsafe { IsIconic(hwnd) } != 0 {
            continue;
        }
        let Some(w) = Window::resolve(hwnd) else { continue };
        if !list.clients.contains(&w.pid) || !client(&w.path) || !available(&w) {
            continue;
        }
        stats[2] += 1;
        if let Some(values) = uia::counts(&w) {
            stats[3] += 1;
            for i in 0..3 {
                stats[i + 4] += values[i];
            }
        }
    }
    Some(stats)
}
impl App {
    // Never called from the normal suite. The parent test command must
    // explicitly select this mode before any desktop or App is initialized.
    pub(crate) fn wechat_probe() -> i32 {
        unsafe {
            SetErrorMode(0x8003);
        }
        let (tx, rx) = std::sync::mpsc::channel();
        let _ = thread::Builder::new().name("wechat-structure-only".into()).spawn(move || {
            let _ = tx.send(inspect());
        });
        let result = rx.recv_timeout(Duration::from_secs(5));
        let timed_out = matches!(result, Err(std::sync::mpsc::RecvTimeoutError::Timeout));
        let stats = result.ok().flatten();
        let [processes, windows, visible, scanned, rows, selection, invoke] = stats.unwrap_or_default();
        println!("processes={processes} windows={windows} visible={visible} scanned={scanned} cells={rows} selection={selection} invoke={invoke} timeout={} failed={}",timed_out as u8,stats.is_none()as u8);
        if stats.is_some() {
            0
        } else {
            2
        }
    }
}

// Offline Authenticode trust and the verified leaf's organization. Paths,
// certificates and process identities stay local and are never logged.
fn vendor(path: &str) -> bool {
    use crate::shortcut::Guid;
    use std::os::windows::{fs::OpenOptionsExt, io::AsRawHandle};
    #[repr(C)]
    struct FileInfo {
        size: u32,
        path: *const u16,
        handle: H,
        subject: H,
    }
    #[repr(C)]
    struct Trust {
        size: u32,
        policy: H,
        sip: H,
        ui: u32,
        revoke: u32,
        choice: u32,
        file: *const FileInfo,
        action: u32,
        state: H,
        url: H,
        flags: u32,
        context: u32,
        settings: H,
    }
    extern "system" {
        fn WinVerifyTrust(parent: H, action: &Guid, trust: &mut Trust) -> i32;
        fn WTHelperProvDataFromStateData(state: H) -> H;
        fn WTHelperGetProvSignerFromChain(data: H, index: u32, counter: i32, sub: u32) -> H;
        fn WTHelperGetProvCertFromChain(signer: H, index: u32) -> *const usize;
        fn CertGetNameStringW(
            cert: H,
            kind: u32,
            flags: u32,
            param: *const u8,
            out: *mut u16,
            len: u32,
        ) -> u32;
    }
    let Ok(file) = fs::OpenOptions::new().read(true).share_mode(1).open(path) else { return false };
    let name = wide(path);
    let info = FileInfo {
        size: std::mem::size_of::<FileInfo>() as u32,
        path: name.as_ptr(),
        handle: file.as_raw_handle() as H,
        subject: 0,
    };
    let mut trust = Trust {
        size: std::mem::size_of::<Trust>() as u32,
        policy: 0,
        sip: 0,
        ui: 2,
        revoke: 0,
        choice: 1,
        file: &info,
        action: 1,
        state: 0,
        url: 0,
        flags: 0x1000,
        context: 0,
        settings: 0,
    };
    let verify = Guid(0x00aac56b, 0xcd44, 0x11d0, [0x8c, 0xc2, 0, 0xc0, 0x4f, 0xc2, 0x95, 0xee]);
    unsafe {
        let ok = WinVerifyTrust(-1, &verify, &mut trust) == 0;
        let trusted = ok
            && trust.state != 0
            && (|| {
                let data = WTHelperProvDataFromStateData(trust.state);
                if data == 0 {
                    return false;
                }
                let signer = WTHelperGetProvSignerFromChain(data, 0, 0, 0);
                if signer == 0 {
                    return false;
                }
                let cert = WTHelperGetProvCertFromChain(signer, 0);
                if cert.is_null() || *cert.add(1) == 0 {
                    return false;
                }
                let mut out = [0u16; 192];
                let n = CertGetNameStringW(
                    *cert.add(1) as H,
                    3,
                    0,
                    b"2.5.4.10\0".as_ptr(),
                    out.as_mut_ptr(),
                    192,
                );
                if !(2..192).contains(&n) {
                    return false;
                }
                let name = string(&out);
                [
                    "Tencent Technology (Shenzhen) Company Limited",
                    "Shenzhen Tencent Computer Systems Company Limited",
                    "腾讯科技（深圳）有限公司",
                    "深圳市腾讯计算机系统有限公司",
                ]
                .iter()
                .any(|s| s.eq_ignore_ascii_case(&name))
            })();
        trust.action = 2;
        WinVerifyTrust(-1, &verify, &mut trust);
        trusted
    }
}

fn verify_transfer(active: u32, until: Instant) -> Result<bool, u8> {
    extern "system" {
        fn GetWindow(hwnd: H, relationship: u32) -> H;
        fn GetWindowLongW(hwnd: H, index: i32) -> i32;
        fn ShowWindowAsync(hwnd: H, command: i32) -> i32;
    }
    let quiet = || Instant::now() < until && activity_stamp() == Some(active);
    if !quiet() {
        return Err(6);
    }
    let list = candidates().ok_or(1u8)?;
    let Some(win) = sole_client(&list) else { return Err(2) };
    if !vendor(&win.path) {
        return Err(3);
    }
    let valid = || {
        quiet()
            && visible(win.hwnd)
            && Window::resolve(win.hwnd).as_ref() == Some(&win)
            && unsafe {
                IsWindowEnabled(win.hwnd) != 0
                    && GetWindow(win.hwnd, 4) == 0
                    && GetWindowLongW(win.hwnd, -20) & 0x80 == 0
            }
    };
    if !valid() {
        return Err(6);
    }
    let minimized = unsafe { IsIconic(win.hwnd) != 0 };
    let mut prior = None;
    if !minimized {
        if !available(&win) {
            return Err(2);
        }
        let counts = uia::counts(&win).ok_or(7u8)?;
        if counts[0] == 0 {
            return Err(7);
        }
        let (identity, selected) = uia::transfer(&win, None, valid, false)?;
        if selected {
            return Ok(false);
        }
        prior = Some(identity);
    }
    if !valid() {
        return Err(6);
    }
    if minimized && unsafe { ShowWindowAsync(win.hwnd, 9) } == 0 {
        return Err(4);
    }
    if !valid() {
        return Err(6);
    }
    if unsafe { GetForegroundWindow() != win.hwnd && SetForegroundWindow(win.hwnd) == 0 } {
        return Err(4);
    }
    let focus = Instant::now() + Duration::from_millis(700);
    while !ready(&win) {
        if !valid() || Instant::now() >= focus {
            return Err(4);
        }
        thread::sleep(Duration::from_millis(24));
    }
    let live = || valid() && ready(&win) && quiet();
    if minimized {
        let counts = uia::counts(&win).ok_or(7u8)?;
        if counts[0] == 0 {
            return Err(7);
        }
        prior = Some(uia::transfer(&win, None, live, false)?.0);
    }
    if !live() || candidates().as_ref().and_then(sole_client).as_ref() != Some(&win) {
        return Err(6);
    }
    let (_, changed) = uia::transfer(&win, prior.as_deref(), live, true)?;
    Ok(changed)
}

fn sole_client(list: &Candidates) -> Option<Window> {
    extern "system" {
        fn GetWindow(hwnd: H, relationship: u32) -> H;
        fn GetWindowLongW(hwnd: H, index: i32) -> i32;
    }
    let mut windows = list
        .windows
        .iter()
        .copied()
        .filter(|&h| {
            visible(h)
                && unsafe {
                    IsWindowEnabled(h) != 0 && GetWindow(h, 4) == 0 && GetWindowLongW(h, -20) & 0x80 == 0
                }
        })
        .filter_map(Window::resolve)
        .filter(|w| client(&w.path) && list.clients.contains(&w.pid));
    let first = windows.next()?;
    windows.next().is_none().then_some(first)
}
impl App {
    pub(crate) fn wechat_transfer_check() -> i32 {
        unsafe {
            SetErrorMode(0x8003);
        }
        let (send, receive) = std::sync::mpsc::channel();
        let until = Instant::now() + Duration::from_secs(7);
        let stamp = activity_stamp();
        let _ = thread::Builder::new().name("transfer-check".into()).spawn(move || {
            let result = stamp.ok_or(6u8).and_then(|t| verify_transfer(t, until));
            let _ = send.send(result);
        });
        let result = receive.recv_timeout(Duration::from_secs(8)).unwrap_or(Err(13));
        println!(
            "selected={} changed={} status={}",
            result.is_ok() as u8,
            (result == Ok(true)) as u8,
            result.err().unwrap_or(0)
        );
        if result.is_ok() {
            0
        } else {
            3
        }
    }
}
