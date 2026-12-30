//! Real OS UI Automation transport, with a synthetic, same-process provider.
//! Only the private-desktop suite can register this class or create its HWNDs.
use super::*;
use crate::com::{iid, Id};
use std::sync::{
    atomic::{AtomicU32, Ordering},
    OnceLock,
};

const UNKNOWN: Id = iid(0x0000000000000000c000000000000046);
const SIMPLE: Id = iid(0xd6dd68d186fd433286669abedea2d24c);
const ITEM: Id = iid(0x2acad808b2d4452da40791ff1ad167b2);
static SELECTS: AtomicU32 = AtomicU32::new(0);
static NAMES: AtomicU32 = AtomicU32::new(0);
static MODE: AtomicU32 = AtomicU32::new(0);
static ROOT: OnceLock<unsafe extern "system" fn(H, usize, H, H) -> H> = OnceLock::new();
static HOST: OnceLock<unsafe extern "system" fn(H, &mut H) -> i32> = OnceLock::new();
extern "system" {
    fn GetThreadDesktop(id: u32) -> H;
    fn GetCurrentThreadId() -> u32;
    fn GetUserObjectInformationW(handle: H, index: i32, buf: *mut u16, size: u32, needed: &mut u32) -> i32;
    fn LoadLibraryExW(file: *const u16, handle: H, flags: u32) -> H;
    fn GetProcAddress(lib: H, name: *const u8) -> H;
    fn PeekMessageW(msg: &mut Msg, hwnd: H, a: u32, b: u32, mode: u32) -> i32;
    fn UnregisterClassW(name: *const u16, module: H) -> i32;
    fn SysAllocString(s: *const u16) -> H;
}
fn private() -> bool {
    let mut name = [0u16; 256];
    unsafe {
        let desk = GetThreadDesktop(GetCurrentThreadId());
        desk != 0
            && GetUserObjectInformationW(desk, 2, name.as_mut_ptr(), 512, &mut 0) != 0
            && string(&name).strip_prefix("QigePrivateTest-").is_some_and(|p| p.parse::<u32>().is_ok())
    }
}
#[repr(C)]
struct Server {
    table: *const H,
    refs: AtomicU32,
    hwnd: H,
    pattern: bool,
}
fn server(hwnd: H, pattern: bool) -> H {
    static PROVIDER: OnceLock<[H; 7]> = OnceLock::new();
    static SELECTION: OnceLock<[H; 8]> = OnceLock::new();
    let table = if pattern {
        SELECTION
            .get_or_init(|| {
                [
                    query as H,
                    add as H,
                    release as H,
                    select as H,
                    deny as H,
                    deny as H,
                    selected as H,
                    empty as H,
                ]
            })
            .as_ptr()
    } else {
        PROVIDER
            .get_or_init(|| {
                [query as H, add as H, release as H, options as H, pattern_for as H, property as H, host as H]
            })
            .as_ptr()
    };
    Box::into_raw(Box::new(Server { table, refs: AtomicU32::new(1), hwnd, pattern })) as H
}
unsafe extern "system" fn query(this: H, id: &Id, out: &mut H) -> i32 {
    let is_pattern = (*(this as *const Server)).pattern;
    if *id == UNKNOWN || is_pattern && *id == ITEM || !is_pattern && *id == SIMPLE {
        add(this);
        *out = this;
        0
    } else {
        *out = 0;
        0x80004002u32 as i32
    }
}
unsafe extern "system" fn add(this: H) -> u32 {
    (*(this as *const Server)).refs.fetch_add(1, Ordering::Relaxed) + 1
}
unsafe extern "system" fn release(this: H) -> u32 {
    let n = (*(this as *const Server)).refs.fetch_sub(1, Ordering::AcqRel) - 1;
    if n == 0 {
        drop(Box::from_raw(this as *mut Server));
    }
    n
}
unsafe extern "system" fn select(_: H) -> i32 {
    SELECTS.fetch_add(1, Ordering::SeqCst);
    0
}
unsafe extern "system" fn deny(_: H) -> i32 {
    0x80004001u32 as i32
}
unsafe extern "system" fn selected(_: H, flag: &mut i32) -> i32 {
    *flag = (SELECTS.load(Ordering::SeqCst) != 0) as i32;
    0
}
unsafe extern "system" fn empty(_: H, out: &mut H) -> i32 {
    *out = 0;
    0
}
unsafe extern "system" fn options(_: H, out: &mut i32) -> i32 {
    *out = 2;
    0
}
unsafe extern "system" fn pattern_for(this: H, kind: i32, out: &mut H) -> i32 {
    *out = if kind == 10010 { server((*(this as *const Server)).hwnd, true) } else { 0 };
    0
}
unsafe extern "system" fn property(_: H, kind: i32, v: &mut [u64; 3]) -> i32 {
    let text = |s: &str| [8, SysAllocString(wide(s).as_ptr()) as u64, 0];
    *v = match kind {
        30003 => [3, 50007, 0],
        30005 => {
            NAMES.fetch_add(1, Ordering::Relaxed);
            text(match MODE.load(Ordering::SeqCst) {
                1 => "文件传输助手（群）",
                2 => "文件传输助手",
                _ => "合成测试会话 已置顶 [3条]",
            })
        }
        30022 => [11, 0, 0],
        30010 | 30016 | 30017 | 30036 => [11, 65535, 0],
        30011 => text("qige-test-row"),
        30012 => text(ROW_CLASS),
        _ => [0; 3],
    };
    0
}
unsafe extern "system" fn host(this: H, out: &mut H) -> i32 {
    HOST.get().unwrap()((*(this as *const Server)).hwnd, out)
}
unsafe extern "system" fn proc(hwnd: H, msg: u32, w: usize, l: H) -> H {
    if msg == 0x3d && l as i32 == -25 {
        let provider = server(hwnd, false);
        let value = ROOT.get().unwrap()(hwnd, w, l, provider);
        release(provider);
        return value;
    }
    DefWindowProcW(hwnd, msg, w, l)
}
pub(super) fn check(anchor: H) {
    if anchor == 0 {
        return;
    } // inert, model-only unit test
    assert!(private());
    let mut pid = 0;
    unsafe {
        GetWindowThreadProcessId(anchor, &mut pid);
    }
    assert_eq!(pid, std::process::id());
    let result = thread::spawn(|| unsafe {
        assert!(private());
        assert!(CoInitializeEx(0, 2) >= 0);
        let lib = LoadLibraryExW(wide("UIAutomationCore.dll").as_ptr(), 0, 0x800);
        assert_ne!(lib, 0);
        let root = GetProcAddress(lib, b"UiaReturnRawElementProvider\0".as_ptr());
        let host = GetProcAddress(lib, b"UiaHostProviderFromHwnd\0".as_ptr());
        assert!(root != 0 && host != 0);
        ROOT.get_or_init(|| std::mem::transmute(root));
        HOST.get_or_init(|| std::mem::transmute(host));
        let module = GetModuleHandleW(ptr::null());
        let class = wide(ROW_CLASS);
        let atom = RegisterClassW(&Class {
            style: 0,
            proc,
            class_bytes: 0,
            window_bytes: 0,
            instance: module,
            icon: 0,
            cursor: 0,
            background: 0,
            menu: ptr::null(),
            name: class.as_ptr(),
        });
        assert_ne!(atom, 0);
        let base = CreateWindowExW(
            0x08000080,
            wide("STATIC").as_ptr(),
            wide("Qige test").as_ptr(),
            0x82000000,
            20,
            20,
            360,
            104,
            0,
            0,
            module,
            0,
        );
        assert_ne!(base, 0);
        let child = CreateWindowExW(
            0,
            class.as_ptr(),
            wide("UIA fixture").as_ptr(),
            0x50000000,
            10,
            10,
            320,
            50,
            base,
            100,
            module,
            0,
        );
        assert_ne!(child, 0);
        ShowWindow(base, 4);
        SELECTS.store(0, Ordering::SeqCst);
        NAMES.store(0, Ordering::SeqCst);
        MODE.store(0, Ordering::SeqCst);
        let task = thread::spawn(move || {
            assert!(private());
            let win = Window { hwnd: base, pid: std::process::id(), birth: 1, path: String::new() };
            let own = || {
                let mut pid = 0;
                GetWindowThreadProcessId(base, &mut pid) != 0 && pid == win.pid && IsWindow(child) != 0
            };
            assert!(own());
            let counts = uia::counts(&win).expect("UIA structure");
            assert_eq!(counts[0], 1);
            assert_eq!(SELECTS.load(Ordering::SeqCst), 0);
            assert_eq!(NAMES.load(Ordering::SeqCst), 0);
            let sessions = uia::act(&win, None, own).expect("UIA read");
            assert_eq!(sessions.len(), 1);
            assert_eq!(sessions[0].name, "合成测试会话");
            let mut stale = sessions[0].clone();
            stale.id.push(5);
            assert!(uia::act(&win, Some(&stale), own).is_none());
            assert_eq!(SELECTS.load(Ordering::SeqCst), 0);
            assert!(uia::act(&win, Some(&sessions[0]), own).is_some());
            assert_eq!(SELECTS.load(Ordering::SeqCst), 1);
            assert!(uia::act(&win, Some(&sessions[0]), own).is_some());
            assert_eq!(SELECTS.load(Ordering::SeqCst), 1);
            // Exercise the stricter transfer diagnostic on the same synthetic
            // control. No process discovery, activation or external clients.
            SELECTS.store(0, Ordering::SeqCst);
            MODE.store(1, Ordering::SeqCst);
            assert_eq!(uia::transfer(&win, None, own, false), Err(8));
            MODE.store(2, Ordering::SeqCst);
            assert_eq!(uia::transfer(&win, None, own, true), Err(9));
            let (id, selected) = uia::transfer(&win, None, own, false).expect("UIA preflight");
            assert!(!selected);
            let mut wrong = id.clone();
            wrong.push(42);
            assert_eq!(uia::transfer(&win, Some(&wrong), own, true), Err(9));
            assert_eq!(uia::transfer(&win, Some(&id), || false, true), Err(6));
            MODE.store(1, Ordering::SeqCst);
            assert_eq!(uia::transfer(&win, Some(&id), own, true), Err(8));
            assert_eq!(SELECTS.load(Ordering::SeqCst), 0);
            MODE.store(2, Ordering::SeqCst);
            assert_eq!(uia::transfer(&win, Some(&id), own, true), Ok((id.clone(), true)));
            assert_eq!(uia::transfer(&win, Some(&id), own, true), Ok((id.clone(), false)));
            assert_eq!(SELECTS.load(Ordering::SeqCst), 1);
        });
        let until = Instant::now() + Duration::from_secs(8);
        while !task.is_finished() && Instant::now() < until {
            let mut m = Msg::default();
            while PeekMessageW(&mut m, 0, 0, 0, 1) != 0 {
                DispatchMessageW(&m);
            }
            thread::sleep(Duration::from_millis(2));
        }
        let done = task.is_finished() && task.join().is_ok();
        DestroyWindow(base);
        UnregisterClassW(class.as_ptr(), module);
        CoUninitialize();
        done
    })
    .join()
    .unwrap();
    assert!(result, "private UIA provider timeout");
}
