//! Short-lived WebView2 STA. Login and quota handling remain on the original
//! site. The app never reads credentials, cookies, or preview image URLs.
use super::com::*;
use super::*;
#[cfg(native_test)]
#[path = "wallpaper_callback_test.rs"]
mod callback_test;
use std::{
    cell::{Cell, RefCell},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    rc::Rc,
    sync::atomic::AtomicU32,
};
#[link_section = ".qige$51"]
static LOADER: [u8; include_bytes!(env!("QIGE_WEBVIEW_LOADER")).len()] = *include_bytes!(env!("QIGE_WEBVIEW_LOADER"));
#[link_section = ".qige$52"]
static TERMS: [u8; include_bytes!(env!("QIGE_WEBVIEW_LICENSE")).len()] = *include_bytes!(env!("QIGE_WEBVIEW_LICENSE"));
const SDK: &[u8] = &LOADER;
const LICENSE: &[u8] = &TERMS;
const INTERFACES: [Id; 18] = [
    iid(0x4e8a3389c9d84bd2b6b5124fee6cc14d), // ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
    iid(0x6c4819f3c9b742608127c9f5bde7f68c), // ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
    iid(0x49511172cc674bca9923137112f4c4cc), // ICoreWebView2ExecuteScriptCompletedHandler
    iid(0x9adbe429f36d432b9ddcf8881fbd76e3), // ICoreWebView2NavigationStartingEventHandler
    iid(0x15e1c6a3c72a4df391d7d097fbec6bfd), // ICoreWebView2PermissionRequestedEventHandler
    iid(0x79e0aea4990b42d9aa1d0fcc2e5bc7f1), // ICoreWebView2ProcessFailedEventHandler
    iid(0xd4c185fec81c498997af2d3fa7ab5651), // ICoreWebView2NewWindowRequestedEventHandler
    iid(0xefedc989c39641ca83f707f845a55724), // ICoreWebView2DownloadStartingEventHandler
    iid(0x828e8ab6d94c42649cef5217170d6251), // ICoreWebView2BytesReceivedChangedEventHandler
    iid(0xe9710a061d1d49b28234226f35846ae5), // ICoreWebView2ClearBrowsingDataCompletedHandler
    iid(0x20d02d596df242dcbd06f98a694b1302), // ICoreWebView2_4
    iid(0xf75f09a8667e498388d6c8773f315e84), // ICoreWebView2_13
    iid(0xcb56846c41684d53b04f03b6d6796ff2), // ICoreWebView2Settings4
    iid(0xfa740d4b5eae4344a8ad74be31925397), // ICoreWebView2Profile2
    iid(0x7a62601728be49b2b8653ba2b3522d90), // ICoreWebView2_18
    iid(0x74f712e0816543a9a13f0cce597e75df), // ICoreWebView2LaunchingExternalUriSchemeEventHandler
    iid(0x58b4d6c218d4497eb39b9a96533fa278), // ICoreWebView2BasicAuthenticationRequestedEventHandler
    iid(0xd33a35bf1c494f9893ab006e0533fe1c), // ICoreWebView2NavigationCompletedEventHandler
];
const UNKNOWN: Id = iid(0x0000000000000000c000000000000046);
const CHECK: &str = r#"(()=>{if(document.readyState!=='complete')return 'loading';if(document.querySelector('.tr-capsule__ava.is-login'))return 'guest';return document.querySelector('.DownButtom')?'ready':'loading';})()"#;
const LOGIN: &str = "document.querySelector('.tr-capsule__ava.is-login')?.click()";
const REQUEST: &str = "document.querySelector('.DownButtom')?.click()";
extern "system" {
    fn CoTaskMemFree(ptr: *mut core::ffi::c_void);
    fn LoadLibraryExW(name: *const u16, file: H, flags: u32) -> H;
    fn GetProcAddress(module: H, name: *const u8) -> H;
    fn PeekMessageW(msg: &mut Msg, h: H, lo: u32, hi: u32, mode: u32) -> i32;
    fn MsgWaitForMultipleObjectsEx(count: u32, handles: H, timeout: u32, mask: u32, flags: u32) -> u32;
}
pub(super) struct Apartment;
impl Apartment {
    pub(super) fn open() -> Result<Self> {
        if unsafe { CoInitializeEx(0, 2) } < 0 {
            Err(WEB)
        } else {
            Ok(Self)
        }
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe {
            CoUninitialize();
        }
    }
}
fn trusted(uri: &str) -> bool {
    let url = uri.strip_prefix("blob:").unwrap_or(uri);
    let Some(rest) = url.strip_prefix("https://") else {
        return false;
    };
    if uri.len() > 8192 || uri.contains('\\') || uri.chars().any(|c| c.is_control() || c.is_whitespace()) {
        return false;
    }
    let host = rest.split(['/', '?', '#']).next().unwrap_or_default();
    let host = host.strip_suffix(":443").unwrap_or(host).to_ascii_lowercase();
    host.split('.')
        .all(|part| !part.is_empty() && part.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-'))
        && (host == "haowallpaper.com" || host.ends_with(".haowallpaper.com"))
}
fn verified_resource(file: &Path, source: &[u8]) -> Result<File> {
    if !file.is_absolute() {
        return Err(WEB);
    }
    if !file.exists() {
        let tmp = Temp(file.with_extension(format!("{}.tmp", random())));
        File::create_new(&tmp.0).and_then(|mut f| f.write_all(source)).map_err(|_| WEB)?;
        fs::rename(&tmp.0, file).map_err(|_| WEB)?;
    }
    let m = file.symlink_metadata().map_err(|_| WEB)?;
    if !m.is_file() || m.file_attributes() & 0x400 != 0 || m.len() != source.len() as u64 {
        return Err(WEB);
    }
    let mut lock = File::options().read(true).share_mode(1).open(file).map_err(|_| WEB)?;
    let mut data = vec![0; source.len()];
    lock.read_exact(&mut data).map_err(|_| WEB)?;
    if data != source {
        return Err(WEB);
    }
    Ok(lock)
}
fn loader(cache: &Path) -> Result<H> {
    static START: std::sync::OnceLock<H> = std::sync::OnceLock::new();
    if let Some(f) = START.get() {
        return Ok(*f);
    }
    let folder = cache.join("WebView2-1.0.2903.40");
    directory(&folder)?;
    let file = folder.join("WebView2Loader.dll");
    let _license = verified_resource(&folder.join("WebView2.LICENSE.txt"), LICENSE)?;
    let _loader = verified_resource(&file, SDK)?;
    let h = unsafe { LoadLibraryExW(wide(file.to_str().ok_or(WEB)?).as_ptr(), 0, 0x900) };
    if h == 0 {
        return Err(WEB);
    }
    let ptr = unsafe { GetProcAddress(h, b"CreateCoreWebView2EnvironmentWithOptions\0".as_ptr()) };
    if ptr == 0 {
        return Err(WEB);
    }
    let _ = START.set(ptr);
    Ok(ptr)
}
fn text(p: H) -> Option<String> {
    if p == 0 {
        return None;
    }
    let p = p as *const u16;
    unsafe {
        for i in 0..8193 {
            if *p.add(i) == 0 {
                return String::from_utf16(std::slice::from_raw_parts(p, i)).ok();
            }
        }
    }
    None
}
fn get(o: H, slot: usize) -> Option<String> {
    let mut p = 0;
    if method!(o,slot,*mut H=>&mut p) < 0 {
        return None;
    }
    let result = text(p);
    unsafe {
        CoTaskMemFree(p as *mut core::ffi::c_void);
    }
    result
}
fn number(o: H, slot: usize) -> Option<i64> {
    let mut n = 0i64;
    (method!(o,slot,*mut i64=>&mut n) >= 0).then_some(n)
}
fn ok(result: i32) -> Result<()> {
    if result < 0 {
        Err(WEB)
    } else {
        Ok(())
    }
}

// WebView2 invokes all handlers on its owning STA. Hold a COM reference until
// the caller and WebView have each released theirs.
#[repr(C)]
struct Table<F> {
    query: unsafe extern "system" fn(H, &Id, &mut H) -> i32,
    add: unsafe extern "system" fn(H) -> u32,
    release: unsafe extern "system" fn(H) -> u32,
    invoke: F,
}
#[repr(C)]
struct Handler {
    table: *const (),
    count: AtomicU32,
    kind: usize,
    call: Box<dyn Fn(H, H)>,
}
unsafe extern "system" fn query(this: H, id: &Id, out: &mut H) -> i32 {
    *out = 0;
    if *id != UNKNOWN && *id != INTERFACES[(*(this as *const Handler)).kind] {
        return 0x80004002u32 as i32;
    }
    *out = this;
    add(this);
    0
}
unsafe extern "system" fn add(this: H) -> u32 {
    (*(this as *const Handler)).count.fetch_add(1, Ordering::Relaxed) + 1
}
unsafe extern "system" fn release(this: H) -> u32 {
    let left = (*(this as *const Handler)).count.fetch_sub(1, Ordering::AcqRel) - 1;
    if left == 0 {
        drop(Box::from_raw(this as *mut Handler));
    }
    left
}
unsafe extern "system" fn invoke(this: H, sender: H, args: H) -> i32 {
    ((*(this as *const Handler)).call)(sender, args);
    0
}
unsafe extern "system" fn complete(this: H, status: i32, args: H) -> i32 {
    invoke(this, status as H, args)
}
unsafe extern "system" fn cleared(this: H, status: i32) -> i32 {
    invoke(this, status as H, 0)
}
static EVENT: Table<unsafe extern "system" fn(H, H, H) -> i32> = Table { query, add, release, invoke };
static DONE: Table<unsafe extern "system" fn(H, i32, H) -> i32> =
    Table { query, add, release, invoke: complete };
static CLEAR: Table<unsafe extern "system" fn(H, i32) -> i32> =
    Table { query, add, release, invoke: cleared };
fn handler(kind: usize, call: impl Fn(H, H) + 'static) -> Com {
    let table = match kind {
        0..=2 => (&DONE as *const Table<_>).cast(),
        9 => (&CLEAR as *const Table<_>).cast(),
        _ => (&EVENT as *const Table<_>).cast(),
    };
    Com(Box::into_raw(Box::new(Handler { table, kind, count: AtomicU32::new(1), call: Box::new(call) })) as H)
}
fn listen(obj: &Com, slot: usize, kind: usize, call: impl Fn(H, H) + 'static) -> Result<()> {
    let cb = handler(kind, call);
    ok(method!(obj.0,slot,H=>cb.0,*mut i64=>&mut 0))
}
struct Host(H);
impl Drop for Host {
    fn drop(&mut self) {
        unsafe {
            if IsWindow(self.0) != 0 {
                DestroyWindow(self.0);
            }
        }
    }
}
struct Controller(Com);
impl Drop for Controller {
    fn drop(&mut self) {
        method!(self.0 .0, 24);
    }
}
struct Loop<'a> {
    hwnd: H,
    cancel: &'a AtomicBool,
    until: Instant,
    bounds: Rect,
}
impl Loop<'_> {
    fn pump(&self) -> Result<()> {
        running(self.cancel)?;
        if Instant::now() > self.until {
            return Err(TEMP);
        }
        unsafe {
            let mut m = Msg::default();
            for _ in 0..128 {
                if PeekMessageW(&mut m, 0, 0, 0, 1) == 0 {
                    break;
                }
                if m.id == 0x12 {
                    return Err(STOP);
                }
                TranslateMessage(&m);
                DispatchMessageW(&m);
            }
            if IsWindow(self.hwnd) == 0 {
                return Err(STOP);
            }
            MsgWaitForMultipleObjectsEx(0, 0, 50, 0x04ff, 4);
        }
        running(self.cancel)
    }
    fn create(&self, kind: usize, start: impl FnOnce(H) -> i32) -> Result<Com> {
        let reply = Rc::new(Cell::new(None));
        let out = reply.clone();
        let cb = handler(kind, move |status, p| {
            if status >= 0 && p != 0 {
                out.set(Some(Ok(Com::retain(p))));
            } else {
                out.set(Some(Err(WEB)));
            }
        });
        ok(start(cb.0))?;
        loop {
            if let Some(result) = reply.take() {
                return result;
            }
            self.pump()?;
        }
    }
    fn resize(&mut self, controller: &Controller) -> Result<()> {
        let b = client(self.hwnd);
        if b.w() > 0 && b.h() > 0 && b != self.bounds {
            ok(method!(controller.0.0,6,Rect=>b))?;
            self.bounds = b;
        }
        Ok(())
    }
}
#[derive(Default)]
struct State {
    started: Cell<bool>,
    failed: Cell<bool>,
    cancelled: Cell<bool>,
    next: RefCell<Option<String>>,
    operation: RefCell<Option<Com>>,
}
fn bind(web: &Com, detail: String, file: Vec<u16>) -> Result<Rc<State>> {
    let settings = Com::out(|p| method!(web.0,3,*mut H=>p)).ok_or(WEB)?;
    let opts = settings.query(&INTERFACES[12]).ok_or(WEB)?;
    // No web messages, dialogs, devtools, host objects, password storage or autofill.
    for slot in [6, 8, 10, 12, 14, 16, 24, 26, 28] {
        ok(method!(opts.0,slot,i32=>0))?;
    }
    let state = Rc::new(State::default());
    let s = state.clone();
    listen(web, 7, 3, move |_, e| {
        let allowed = get(e, 3).is_some_and(|url| url == detail || s.started.get() && trusted(&url));
        if !allowed {
            method!(e,8,i32=>1);
        }
    })?;
    listen(web, 23, 4, |_, e| {
        method!(e,7,i32=>2);
    })?;
    // Block launching external handlers and native authentication prompts.
    let secure = web.query(&INTERFACES[14]).ok_or(WEB)?;
    for (slot, kind) in [(117, 15), (97, 16)] {
        listen(&secure, slot, kind, |_, e| {
            method!(e,7,i32=>1);
        })?;
    }
    let s = state.clone();
    listen(web, 15, 17, move |_, e| {
        let mut success = 0;
        if !s.started.get() && (method!(e,3,*mut i32=>&mut success) < 0 || success == 0) {
            s.failed.set(true);
        }
    })?;
    let s = state.clone();
    listen(web, 25, 5, move |_, _| s.failed.set(true))?;
    let s = state.clone();
    listen(web, 44, 6, move |_, e| {
        method!(e,6,i32=>1);
        if s.started.get() && s.operation.borrow().is_none() {
            if let Some(uri) = get(e, 3).filter(|uri| trusted(uri)) {
                s.next.replace(Some(uri));
            }
        }
    })?;
    let downloads = web.query(&INTERFACES[10]).ok_or(WEB)?;
    let callback = download_handler(state.clone(), file);
    ok(method!(downloads.0,75,H=>callback.0,*mut i64=>&mut 0))?;
    Ok(state)
}
fn download_handler(s: Rc<State>, file: Vec<u16>) -> Com {
    handler(7, move |_, e| {
        if e == 0 {
            s.failed.set(true);
            return;
        }
        let start = || -> Option<Com> {
            if method!(e,9,i32=>1) < 0 || !s.started.get() || s.failed.get() || s.operation.borrow().is_some()
            {
                return None;
            }
            let op = Com::out(|p| method!(e,3,*mut H=>p))?;
            if !trusted(&get(op.0, 9)?) || !(-1..=LIMIT as i64).contains(&number(op.0, 12)?) {
                return None;
            }
            let current = Rc::downgrade(&s);
            listen(&op, 3, 8, move |sender, _| {
                let Some(state) = current.upgrade() else { return };
                if !state.started.get() || state.cancelled.get() {
                    return;
                }
                if sender == 0 || !number(sender, 13).is_some_and(|n| (0..=LIMIT as i64).contains(&n)) {
                    state.failed.set(true);
                    if sender != 0 && !state.cancelled.replace(true) {
                        method!(sender, 18);
                    }
                }
            })
            .ok()?;
            if method!(e,7,*const u16=>file.as_ptr()) < 0 {
                return None;
            }
            Some(op)
        };
        if let Some(op) = start() {
            s.operation.replace(Some(op));
        } else {
            method!(e,5,i32=>1);
            if s.operation.borrow().is_none() {
                s.failed.set(true);
            }
        }
    })
}
fn finish(state: &State, cancel: bool) {
    // Disable callbacks before cancelling a live operation. Cancellation can
    // synchronously re-enter WebView2 and deliver another event.
    state.started.set(false);
    state.next.take();
    if let Some(op) = state.operation.take() {
        if cancel && !state.cancelled.replace(true) {
            method!(op.0, 18);
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Progress {
    Waiting,
    Receiving,
    Complete,
}
fn progress(state: &State, path: &Path, cancel: &AtomicBool) -> Result<Progress> {
    running(cancel)?;
    if state.failed.get() {
        return Err(MISS);
    }
    let current = state.operation.borrow();
    let Some(op) = current.as_ref() else { return Ok(Progress::Waiting) };
    let mut status = 0;
    ok(method!(op.0,16,*mut i32=>&mut status))?;
    match status {
        0 => return Ok(Progress::Receiving),
        2 => {}
        _ => return Err(MISS),
    }
    if !get(op.0, 9).is_some_and(|uri| trusted(&uri)) {
        return Err(MISS);
    }
    let size = number(op.0, 13).filter(|n| (24..=LIMIT as i64).contains(n)).ok_or(INVALID)?;
    let total = number(op.0, 12).ok_or(INVALID)?;
    // Unknown Content-Length may be 0 or -1. A known size must be exact.
    if total < -1 || total > 0 && total != size {
        return Err(INVALID);
    }
    let actual = get(op.0, 15).ok_or(WRITE)?;
    let normalize = |s: &str| s.strip_prefix(r"\\?\").unwrap_or(s).to_owned();
    let expected = path.to_str().ok_or(WRITE)?;
    if !path.is_absolute() || !normalize(&actual).eq_ignore_ascii_case(&normalize(expected)) {
        return Err(WRITE);
    }
    let info = path.symlink_metadata().map_err(|_| WRITE)?;
    if !info.is_file() || info.file_attributes() & 0x400 != 0 || info.len() != size as u64 {
        return Err(INVALID);
    }
    running(cancel)?;
    Ok(Progress::Complete)
}
fn clear(web: &Com, pump: &Loop) {
    let Some(web13) = web.query(&INTERFACES[11]) else { return };
    let Some(profile) = Com::out(|p| method!(web13.0,105,*mut H=>p)) else { return };
    let Some(profile2) = profile.query(&INTERFACES[13]) else { return };
    let done = Rc::new(Cell::new(false));
    let reply = done.clone();
    let cb = handler(9, move |_, _| reply.set(true));
    // Disk cache and download history only. The user keeps the site login.
    if method!(profile2.0,10,u32=>0x300,H=>cb.0) >= 0 {
        let begin = Instant::now();
        while !done.get() && begin.elapsed() < Duration::from_secs(1) && pump.pump().is_ok() {}
    }
}
fn script(web: &Com, code: &str, callback: H) -> Result<()> {
    let js = wide(code);
    ok(method!(web.0,29,*const u16=>js.as_ptr(),H=>callback))
}
fn navigate(web: &Com, url: &str) -> Result<()> {
    let value = wide(url);
    ok(method!(web.0,5,*const u16=>value.as_ptr()))
}
fn original(
    web: &Com,
    controller: &Controller,
    pump: &mut Loop,
    state: &State,
    link: &str,
    file: &Path,
) -> Result<()> {
    navigate(web, link)?;
    let reply = Rc::new(Cell::new(None));
    let slot = reply.clone();
    let callback = handler(2, move |hr, p| {
        let result = if hr >= 0 { text(p).unwrap_or_default() } else { String::new() };
        slot.set(Some(result));
    });
    let mut guest = None;
    let mut requested = None;
    let mut shown = false;
    let mut poll = Some(Instant::now());
    loop {
        pump.pump()?;
        pump.resize(controller)?;
        match progress(state, file, pump.cancel)? {
            Progress::Complete => return Ok(()),
            Progress::Receiving => continue,
            Progress::Waiting => {}
        }
        if let Some(next) = state.next.take() {
            navigate(web, &next)?;
        }
        let now = Instant::now();
        if let Some(start) = requested {
            if !shown
                && now.duration_since(start) > Duration::from_secs(12)
                && get(web.0, 4).as_deref() == Some(link)
            {
                set_text(pump.hwnd, "哲风壁纸 · 请确认官网下载提示");
                unsafe {
                    ShowWindow(pump.hwnd, 5);
                }
                shown = true;
            }
            continue;
        }
        if let Some(value) = reply.take() {
            poll = Some(now + Duration::from_millis(400));
            if get(web.0, 4).as_deref() != Some(link) {
                continue;
            }
            match value.as_str() {
                "\"guest\"" if !shown => {
                    if now.duration_since(*guest.get_or_insert(now)) >= Duration::from_millis(800) {
                        pump.until = now + Duration::from_secs(240);
                        unsafe {
                            ShowWindow(pump.hwnd, 5);
                        }
                        shown = true;
                        script(web, LOGIN, 0)?;
                    }
                }
                "\"ready\"" => {
                    requested = Some(now);
                    pump.until = now + Duration::from_secs(90);
                    if shown {
                        set_text(pump.hwnd, "哲风壁纸 · 下载原图后自动更换");
                    }
                    state.started.set(true);
                    script(web, REQUEST, 0)?;
                }
                _ => guest = None,
            }
        }
        if poll.is_some_and(|at| now >= at) && get(web.0, 4).as_deref() == Some(link) {
            script(web, CHECK, callback.0)?;
            poll = None;
        }
    }
}
pub(super) fn download(cache: &Path, link: &str, file: &Path, cancel: &AtomicBool) -> Result<()> {
    running(cancel)?;
    if !file.is_absolute() || file.try_exists().map_err(|_| WRITE)? {
        return Err(WRITE);
    }
    let ptr = loader(cache)?;
    let profile = cache.join("Site");
    directory(&profile)?;
    let folder = wide(profile.to_str().ok_or(WRITE)?);
    let start: unsafe extern "system" fn(H, *const u16, H, H) -> i32 = unsafe { std::mem::transmute(ptr) };
    let (sw, sh) = unsafe { (GetSystemMetrics(0), GetSystemMetrics(1)) };
    let (w, h) = (1000.min(sw - 24), 720.min(sh - 36));
    let host = Host(unsafe {
        CreateWindowExW(
            0,
            wide("STATIC").as_ptr(),
            wide("哲风壁纸 · 登录后继续换壁纸").as_ptr(),
            0x02cf0000,
            (sw - w) / 2,
            (sh - h) / 2,
            w,
            h,
            0,
            0,
            GetModuleHandleW(std::ptr::null()),
            0,
        )
    });
    if host.0 == 0 {
        return Err(WEB);
    }
    let mut pump = Loop {
        hwnd: host.0,
        cancel,
        until: Instant::now() + Duration::from_secs(55),
        bounds: Rect::default(),
    };
    let env = pump.create(0, |handler| unsafe { start(0, folder.as_ptr(), 0, handler) })?;
    let controller = Controller(pump.create(1, |handler| method!(env.0,3,H=>host.0,H=>handler))?);
    pump.resize(&controller)?;
    ok(method!(controller.0.0,4,i32=>1))?;
    let web = Com::out(|p| method!(controller.0.0,25,*mut H=>p)).ok_or(WEB)?;
    let state = bind(&web, link.into(), wide(file.to_str().ok_or(WRITE)?))?;
    let result = original(&web, &controller, &mut pump, &state, link, file);
    finish(&state, result.is_err());
    clear(&web, &pump);
    result
}
#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    callback_test::run(base);
    let file = base.canonicalize().unwrap().join("hao-license-test.txt");
    assert!(!LICENSE.is_empty());
    drop(verified_resource(&file, LICENSE).unwrap());
    assert_eq!(fs::read(&file).unwrap(), LICENSE);
    assert!(verified_resource(&file, b"invalid").is_err());
    fs::remove_file(file).unwrap();
    assert!(trusted("blob:https://haowallpaper.com/123"));
    assert!(trusted("https://cdn.haowallpaper.com:443/a.png"));
    for url in [
        "file:///x",
        "https://haowallpaper.com.other.test/a",
        "https://user@haowallpaper.com/a",
        "https://haowallpaper.com:444/a",
        "http://haowallpaper.com/a",
        "https://bad.test\\@haowallpaper.com/a",
    ] {
        assert!(!trusted(url));
    }
    let cb = handler(2, |_, _| {});
    assert!(cb.query(&UNKNOWN).is_some());
    assert!(cb.query(&INTERFACES[2]).is_some());
    assert!(cb.query(&INTERFACES[3]).is_none());
}
