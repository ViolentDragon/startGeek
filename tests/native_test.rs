//! Self-contained tests. The parent has no UI. Only a verified private desktop
//! may construct test windows. Never register shortcuts or a notification icon.
use super::*;
use std::{env, fs, io::Write, mem, ptr, thread, time::Duration};

#[repr(C)]
struct Startup {
    size: u32,
    reserved: H,
    desktop: *const u16,
    title: H,
    dimensions: [u32; 8],
    show: u16,
    extra: u16,
    bytes: H,
    input: H,
    output: H,
    error: H,
}
#[repr(C)]
#[derive(Default)]
struct ProcessInfo {
    process: H,
    thread: H,
    pid: u32,
    tid: u32,
}
extern "system" {
    fn CreateDesktopW(name: *const u16, device: H, mode: H, flags: u32, access: u32, attrs: H) -> H;
    fn CloseDesktop(h: H) -> i32;
    fn CreateProcessW(
        app: *const u16,
        args: *mut u16,
        pa: H,
        ta: H,
        inherit: i32,
        flags: u32,
        env: H,
        dir: H,
        info: &Startup,
        process: &mut ProcessInfo,
    ) -> i32;
    fn GetThreadDesktop(id: u32) -> H;
    fn GetCurrentThreadId() -> u32;
    fn GetUserObjectInformationW(h: H, kind: i32, out: *mut u16, len: u32, need: &mut u32) -> i32;
    fn GetExitCodeProcess(proc: H, code: &mut u32) -> i32;
    fn SetErrorMode(mode: u32) -> u32;
    fn GetGuiResources(process: H, kind: u32) -> u32;
    fn K32GetProcessMemoryInfo(proc: H, counters: *mut usize, n: u32) -> i32;
    fn PeekMessageW(m: &mut Msg, h: H, min: u32, max: u32, flags: u32) -> i32;
    fn GdipCreateBitmapFromHBITMAP(bitmap: H, palette: H, image: &mut H) -> i32;
    fn GdipSaveImageToFile(image: H, name: *const u16, encoder: *const u8, params: H) -> i32;
    fn GdipDisposeImage(image: H) -> i32;
}
thread_local! {static SHOT:RefCell<Option<PathBuf>>=const{RefCell::new(None)};}
thread_local! {pub(super) static PANEL_SHOWN:Cell<Option<Instant>>=const{Cell::new(None)};}
thread_local! {pub(super) static PANEL_PREPARED:Cell<Option<Instant>>=const{Cell::new(None)};}
thread_local! {pub(super) static PREFS_PREPARED:Cell<Option<Instant>>=const{Cell::new(None)};}
thread_local! {pub(super) static PREFS_SHOWN:Cell<Option<Instant>>=const{Cell::new(None)};}
// One fresh private-desktop process per sample. These are completion
// timestamps of overlapping jobs relative to the same scope start.
static OPEN_US: [std::sync::atomic::AtomicU64; 4] = [const { std::sync::atomic::AtomicU64::new(0) }; 4];
pub(super) fn open_phase(index: usize, start: Instant) {
    OPEN_US[index].store(start.elapsed().as_micros() as u64, std::sync::atomic::Ordering::Relaxed);
}
pub(crate) unsafe fn snapshot(bmp: H) {
    let Some(path) = SHOT.with(|slot| slot.borrow_mut().take()) else { return };
    let png = 0x2ef31ef80000739a11d31a04557cf406u128.to_le_bytes();
    let mut image = 0;
    assert_eq!(GdipCreateBitmapFromHBITMAP(bmp, 0, &mut image), 0);
    assert_eq!(GdipSaveImageToFile(image, wide(path.to_str().unwrap()).as_ptr(), png.as_ptr(), 0), 0);
    GdipDisposeImage(image);
}
pub(super) fn capturing() -> bool {
    SHOT.with(|s| s.borrow().is_some())
}
pub(super) fn capture(app: &mut App, base: &Path, i: usize, file: &str) {
    let path = base.join(format!("{file}.png"));
    SHOT.with(|slot| *slot.borrow_mut() = Some(path.clone()));
    app.paint(i);
    assert!(path.is_file());
}
fn wait_wall(app: &mut App) {
    for _ in 0..250 {
        flush(app);
        if app.wall.ready() {
            return;
        }
        thread::sleep(Duration::from_millis(10));
    }
    panic!("wallpaper did not finish");
}
fn flush(app: &mut App) {
    let mut msg = Msg::default();
    for _ in 0..512 {
        if unsafe { PeekMessageW(&mut msg, 0, 0, 0, 1) } == 0 {
            break;
        }
        unsafe {
            DispatchMessageW(&msg);
        }
        app.drain();
    }
    app.results();
    app.drain();
}
fn click(app: &mut App, i: usize, a: Action) {
    app.paint(i);
    let b = app.hits[i].iter().find(|(_, item)| *item == a).unwrap_or_else(|| panic!("missing {a:?}")).0;
    let (x, y) = (scale(b.x + b.w() / 2, app.dpi), scale(b.y + b.h() / 2, app.dpi));
    let p = Point { x: scale(x, 1. / app.dpi), y: scale(y, 1. / app.dpi) };
    assert_eq!(app.hit(i, p), a);
    for id in [0x201, 0x202] {
        app.dispatch(Msg { hwnd: app.windows[i], id, l: ((y << 16) | x) as H, ..Msg::default() });
    }
}
fn memory_counters() -> [usize; 10] {
    let mut v = [0usize; 10];
    v[0] = 80;
    assert_ne!(unsafe { K32GetProcessMemoryInfo(-1, v.as_mut_ptr(), 80) }, 0);
    v
}
fn memory() -> String {
    let v = memory_counters();
    format!("working_set={} KiB private_commit={} KiB GDI={}", v[2] / 1024, v[9] / 1024, unsafe {
        GetGuiResources(-1, 0)
    })
}
// Attribute mapped resource pages without including the measurement buffer
// in private commit samples. Querying residency must never read the bytes.
fn resident_kib(asset: &'static [u8]) -> usize {
    extern "system" {
        fn K32QueryWorkingSetEx(process: H, pages: *mut [usize; 2], bytes: u32) -> i32;
    }
    let mut query = [[0usize; 2]; 256];
    let mut pages = asset_pages(asset).step_by(4096);
    let mut count = 0;
    while pages.len() != 0 {
        let len = pages.len().min(query.len());
        for entry in &mut query[..len] {
            *entry = [pages.next().unwrap(), 0];
        }
        let size = std::mem::size_of_val(&query[..len]) as u32;
        assert_ne!(unsafe { K32QueryWorkingSetEx(-1, query.as_mut_ptr(), size) }, 0);
        count += query[..len].iter().filter(|p| p[1] & 1 != 0).count();
    }
    count * 4
}
fn assets_kib() -> usize {
    WALLS.iter().map(|w| resident_kib(w.2)).sum::<usize>()
        + resident_kib(phone::archive()) + resident_kib(cursors::archive())
}
fn check_asset_release(app: &mut App, log: &impl Fn(&str)) {
    // Recreate optional data prefetched after a previous gallery session.
    // Touch only two wallpapers, never the rest of the ZIPs just to test.
    let selected = WALLS[1];
    let unused = WALLS[2].2;
    let original = app.root.clone();
    app.root.options().field("Appearance").set("WallpaperId", selected.1);
    let touch = |asset: &[u8]| asset.iter().step_by(4096).fold(0u8, |sum, byte| sum ^ byte);
    let checksum = std::hint::black_box(touch(unused));
    std::hint::black_box(touch(selected.2));
    let before = resident_kib(unused);
    let active = resident_kib(selected.2);
    let start = Instant::now();
    app.release_cold_assets();
    let elapsed = start.elapsed();
    let after = resident_kib(unused);
    let kept = resident_kib(selected.2);
    log(&format!("resources KiB unused={before}->{after} selected={active}->{kept} elapsed={elapsed:?}"));
    assert!(before > 0 && after < before && kept != 0);
    assert_eq!(checksum, touch(unused));
    app.root = original;
    log("PASS cold resource residency, selected wallpaper and read after release");
}
// An anonymous event models a second shortcut launch; it cannot signal an
// installed instance. A queued marker makes a lost signal fail without hanging.
unsafe fn check_wake(app: &mut App) {
    extern "system" {
        fn CreateEventW(attr: H, manual: i32, initial: i32, name: H) -> H;
        fn SetEvent(event: H) -> i32;
    }
    let event = CreateEventW(0, 0, 0, 0);
    assert_ne!(event, 0);
    let mut msg = Msg::default();
    app.drain();
    for n in 1..=32 {
        assert_ne!(PostMessageW(0, 0x8160, n, 0), 0);
        // A sent notification bypasses the Win32 queue. It must not be
        // stranded when the auto-reset event wins the same iteration.
        SendMessageW(app.windows[PANEL], work::READY, 0, 0);
        assert_ne!(SetEvent(event), 0);
        assert!(matches!(next_input(event, &mut msg).unwrap(), Input::Wake));
        assert_eq!(WaitForSingleObject(event, 0), 258);
        assert!(matches!(next_input(event, &mut msg).unwrap(), Input::Pending));
        app.drain();
        loop {
            match next_input(event, &mut msg).unwrap() {
                Input::Pending => {
                    app.drain();
                    continue;
                }
                Input::Message => {}
                _ => panic!("lost wake test marker"),
            }
            if msg.hwnd == 0 && msg.id == 0x8160 {
                assert_eq!(msg.w, n);
                break;
            }
            DispatchMessageW(&msg);
        }
    }
    CloseHandle(event);
}
fn check_tile_queue(app: &mut App) {
    use std::sync::Arc;
    let original: Arc<[u8]> = Arc::from(WALLS[0].2);
    let edited: Arc<[u8]> = Arc::from(WALLS[2].2);
    let path = "X:\\CustomIcon.exe";
    let wait = |app: &mut App| {
        for _ in 0..500 {
            flush(app);
            if !app.worker.decoding() {
                return;
            }
            thread::sleep(Duration::from_millis(10));
        }
        panic!("custom icons timed out");
    };
    app.worker.clear_images();
    assert!(app.worker.image(path, &original).is_none());
    app.worker.start_icons();
    assert!(app.worker.image(path, &edited).is_none());
    wait(app);
    assert!(app.worker.image(path, &edited).is_some());
    for i in 0..16 {
        assert!(app.worker.image(&format!("icon-{i}"), &original).is_none());
    }
    app.worker.start_icons();
    app.worker.clear_images();
    wait(app);
    assert_eq!(app.worker.cached().2, 0);
    let bad: Arc<[u8]> = Arc::from([1, 2, 3]);
    assert!(app.worker.image(path, &bad).is_none());
    wait(app);
    assert!(app.worker.image(path, &bad).is_none() && !app.worker.decoding());
    app.worker.clear_images();
}
fn check_withdraw(app: &mut App, cycle: usize, log: &impl Fn(&str)) {
    let h = app.windows[PANEL];
    let b = bounds(h);
    assert!(visible(h));
    let before = memory_counters()[9] as i64;
    let start = Instant::now();
    app.hide_panel();
    let elapsed = start.elapsed();
    let change = (memory_counters()[9] as i64 - before) / 1024;
    assert!(app.tile_surface.is_none());
    assert!(!visible(h));
    assert_eq!(bounds(h), b);
    assert_eq!(app.worker.cached().2, 0);
    log(&format!("withdraw cycle={cycle} elapsed={elapsed:?} delta={change} KiB"));
}
extern "system" {
    fn DwmFlush() -> i32;
}
fn first_dock(app: &mut App, total: usize, scenario: &str, log: &impl Fn(&str)) {
    // Login directly to the Dock. Do not touch the panel or preferences to
    // warm up fonts, controls, data or surfaces before the first action.
    assert!(!visible(app.windows[PANEL]) && !visible(app.windows[PREFS]));
    let seconds: u64 = env::var("QIGE_NATIVE_IDLE_SECONDS").unwrap().parse().unwrap();
    assert!((10..=120).contains(&seconds));
    let deadline = Instant::now() + Duration::from_secs(seconds);
    while Instant::now() < deadline {
        flush(app);
        app.release_idle_panel(Instant::now());
        thread::sleep(deadline.saturating_duration_since(Instant::now()).min(Duration::from_millis(200)));
    }
    assert!(app.hits[PANEL].is_empty() && app.hits[PREFS].is_empty());
    let start = Instant::now();
    let prefs = app.windows[PREFS];
    if scenario == "gear" {
        click(app, DOCK, A::DockTray);
        click(app, TOOLS, A::Page(3));
        assert!(!visible(app.windows[TOOLS]) && app.page == 3);
    } else {
        assert_eq!(scenario, "settings");
        app.action(DOCK, A::Settings);
        assert_eq!(app.page, 0);
    }
    let shown = start.elapsed();
    assert!(visible(prefs) && !visible(app.windows[PANEL]));
    assert_eq!(app.reveal.as_ref().unwrap().window(), prefs);
    let prepared = PREFS_PREPARED.get().unwrap().duration_since(start);
    let displayed = PREFS_SHOWN.get().unwrap().duration_since(start);
    // Exercise the real queued WM_PAINT without calling paint() or timer().
    flush(app);
    assert!(app.reveal.is_none() && visible(app.controls[1]));
    assert_eq!(unsafe { DwmFlush() }, 0);
    let restored = start.elapsed();
    set_text(app.controls[1], "图标");
    flush(app);
    assert_eq!(title(app.controls[1]), "图标");
    app.finish(false);
    flush(app);
    assert!(!visible(prefs) && !visible(app.windows[PANEL]));
    log(&format!("first-dock {scenario} n={total} idle={seconds}s prepare={prepared:?} show={:?} submit={:?} total={shown:?} restored={restored:?} {}",
        displayed - prepared, shown - displayed, memory()));
    log("PASS login directly to Dock, queued repaint and editor input");
}
fn resident(app: &mut App, total: usize, log: &impl Fn(&str)) {
    let Some(seconds) = env::var("QIGE_NATIVE_IDLE_SECONDS").ok()
        .and_then(|s| s.parse::<u64>().ok()).filter(|&s| (1..=120).contains(&s)) else { return };
    let order = app.view.as_ptr();
    let panel = app.windows[PANEL];
    let prefs = app.windows[PREFS];
    app.finish(false);
    for scenario in ["panel", "settings", "gear"] {
        let gear = scenario == "gear";
        if gear {
            app.paint(DOCK);
            assert!(app.hits[DOCK].iter().any(|(_, a)| *a == A::DockTray));
            app.action(DOCK, A::DockTray);
            app.paint(TOOLS);
            assert!(visible(app.windows[TOOLS]));
            assert!(app.hits[TOOLS].iter().any(|(_, a)| *a == A::Page(3)));
        }
        let deadline = Instant::now() + Duration::from_secs(seconds);
        while Instant::now() < deadline {
            flush(app);
            app.release_idle_panel(Instant::now());
            thread::sleep(deadline.saturating_duration_since(Instant::now()).min(Duration::from_millis(200)));
        }
        assert!(!visible(panel) && !visible(prefs));
        log(&format!("resident n={total} hidden {scenario} {} assets_KiB={}", memory(), assets_kib()));
        assert!(app.reveal.is_none());
        let start = Instant::now();
        if scenario == "panel" {
            app.toggle_panel();
        } else if gear {
            app.action(TOOLS, A::Page(3));
        } else {
            app.action(DOCK, A::Settings);
        }
        let presented = start.elapsed();
        // Test-only. Do not make a production event handler wait for vsync.
        let hr = unsafe { DwmFlush() };
        let composite = start.elapsed();
        let target = if scenario == "panel" { PANEL } else { PREFS };
        let staged = app.reveal.is_some();
        assert_eq!(staged, seconds >= 10 && (target != PANEL || app.glass_opacity().is_none()));
        if staged {
            assert_eq!(app.reveal.as_ref().unwrap().window(), app.windows[target]);
            app.paint(target);
            assert!(app.reveal.is_none());
            unsafe { DwmFlush(); }
        }
        let handoff = start.elapsed();
        let (prepared, shown) = if scenario == "panel" {
            (PANEL_PREPARED.get(), PANEL_SHOWN.get())
        } else {
            (PREFS_PREPARED.get(), PREFS_SHOWN.get())
        };
        let draw = prepared.unwrap().checked_duration_since(start).unwrap();
        let visible_at = shown.unwrap().checked_duration_since(start).unwrap();
        log(&format!(
            "resident {scenario} n={total} idle={seconds}s total={presented:?} draw={draw:?} show={:?} submit={:?} flush={:?} composite={composite:?} staged={staged} handoff={handoff:?} hr={hr}",
            visible_at - draw, presented - visible_at, composite - presented
        ));
        if scenario == "panel" {
            assert!(visible(panel) && !app.hits[PANEL].is_empty());
            app.hide_panel();
        } else {
            assert!(visible(prefs) && !app.hits[PREFS].is_empty());
            if gear {
                assert!(!visible(app.windows[TOOLS]) && app.hits[TOOLS].is_empty());
                assert_eq!(app.page, 3);
                assert!(app.hits[PREFS].iter().any(|(_, a)| *a == A::Toggle("HideDock")));
            } else {
                assert_eq!(app.page, 0);
            }
            app.finish(false);
        }
        assert_eq!(app.view.as_ptr(), order);
        assert_eq!(app.view.len(), total);
    }
    log("PASS resident wake and Dock settings after real idle");
}
fn check_frame(app: &mut App, base: &Path) {
    app.show_panel();
    app.paint(PANEL);
    let h = app.windows[PANEL];
    let b = bounds(h);
    let dpi = app.dpi;
    let px = |n| scale(n, dpi);
    let send = |app: &mut App, id, x: i32, y: i32| {
        app.dispatch(Msg { hwnd: h, id, l: ((y as u16 as H) << 16) | x as u16 as H, ..Default::default() })
    };
    let caption = |a: &App| px((24..500).find(|&x| a.hit(PANEL, Point { x, y: 16 }) == A::None).unwrap());
    let x = caption(app);
    send(app, 0x201, x, px(16));
    send(app, 0x200, x + 5, px(16) + 5);
    send(app, 0x202, x, px(16));
    assert_eq!(bounds(h), rect(b.x + 5, b.y + 5, b.w(), b.h()));
    app.set_search_visible(true);
    send(app, 0x201, b.w() - px(3), b.h() / 2);
    send(app, 0x200, px(600), b.h() / 2);
    send(app, 0x202, px(600), b.h() / 2);
    assert_eq!(bounds(h).w(), px(720));
    send(app, 0x201, px(300), b.h() - px(3));
    send(app, 0x200, px(300), px(400));
    send(app, 0x202, px(300), px(400));
    let resized = bounds(h);
    assert_eq!(resized.h(), px(510));
    assert_eq!(client(app.controls[0]).w(), app.search_edit().scaled(dpi).w());
    capture(app, base, PANEL, "panel-resized");
    app.hide_panel();
    app.show_panel();
    app.paint(PANEL);
    assert_eq!(bounds(h), resized);
    send(app, 0x203, caption(app), px(16));
    assert_eq!(bounds(h), app.screen);
    app.paint(PANEL);
    send(app, 0x203, caption(app), px(16));
    assert_eq!(bounds(h), resized);
    app.frame = Default::default();
    app.layout_frame();
    assert_eq!(bounds(h), b);
    app.hide_panel();
}
fn check_direct_search(app: &mut App, base: &Path) {
    // Use only the private test window's edit control, never global input
    // or the clipboard. Check the EN_CHANGE event and the grid together.
    let edit = app.controls[0];
    let previous_scope = app.full_search();
    app.root.options().set("SearchEntireIndex", false);
    let typing = |app: &mut App, ch: char| {
        unsafe { SendMessageW(edit, 0x102, ch as usize, 1); }
        app.drain();
    };
    app.paint(PANEL);
    assert!(!app.searching && app.search_edit().right <= 0);
    assert_eq!(app.hit(PANEL, Point { x: 24, y: 20 }), A::None);
    assert!(!app.panel_key(229, 0));
    assert!(app.searching);
    typing(app, '测');
    typing(app, '试');
    assert_eq!(app.query, "测试");
    assert!(!app.view.is_empty());
    assert!(app.panel_key(40, 0) && app.browsing);
    assert!(!app.panel_key(49, 0));
    assert!(!app.browsing);
    typing(app, '1');
    assert_eq!(app.query, "测试1");
    capture(app, base, PANEL, "panel-keyboard");
    assert!(app.panel_key(27, 0));
    assert!(!app.searching && app.query.is_empty());
    assert!(!app.panel_key(65, 0));
    typing(app, 'a');
    assert!(app.searching && app.query == "a");
    typing(app, '\u{8}');
    assert!(!app.searching && app.query.is_empty());
    assert!(!app.panel_key(86, 2) && app.searching);
    app.reset_search();
    app.root.options().set("SearchEntireIndex", previous_scope);
}
unsafe fn suite(base: &Path, total: usize) {
    for dll in [
        "clr.dll",
        "coreclr.dll",
        "mscoree.dll",
        "hostfxr.dll",
        "PresentationFramework.dll",
        "wpfgfx_cor3.dll",
    ] {
        assert_eq!(GetModuleHandleW(wide(dll).as_ptr()), 0, "{dll}");
    }
    let log = |s: &str| {
        let mut f = fs::OpenOptions::new().create(true).append(true).open(base.join("results.txt")).unwrap();
        writeln!(&mut f, "{s}").unwrap();
    };
    log("desktop verified");
    search::test_decode();
    let old = base.join("QigeLauncher-Rust/library.json");
    fs::create_dir(old.parent().unwrap()).unwrap();
    let windows = env::var("SystemRoot").unwrap().replace('\\', "\\\\");
    let mut json = format!(
        r#"{{"Settings":{{"Appearance":{{"DarkSettings":true}},"DockPins":["{windows}\\explorer.exe","{windows}\\System32\\notepad.exe"],"Unknown":[null,1.25,true]}},"Entries":["#
    );
    for i in 0..total {
        if i > 0 {
            json.push(',');
        }
        let path = match i {
            0 => format!("{windows}\\\\explorer.exe"),
            1 => format!("{windows}\\\\System32\\\\notepad.exe"),
            _ => format!("X:\\\\Qige-Test\\\\App{i}.exe"),
        };
        json.push_str(&format!(r#"{{"Name":"测试软件 {i}","Target":"{path}","Category":"工具"}}"#));
    }
    json.push_str("]}");
    fs::write(&old, &json).unwrap();
    let original_calendar = base.join("QigeLauncher-Rust/calendar.json");
    fs::write(&original_calendar, b"[]").unwrap();
    // Isolate an empty first run and already-installed profiles from the
    // migration fixture. Each sample starts in its own verified child process.
    if benchmark() {
        let login = env::var_os("QIGE_NATIVE_LOGIN").is_some();
        let glass = env::var_os("QIGE_NATIVE_GLASS").is_some();
        fs::remove_file(&old).unwrap();
        fs::remove_file(&original_calendar).unwrap();
        if total != 0 {
            fs::create_dir(base.join("QigeLauncher")).unwrap();
            fs::write(base.join("QigeLauncher/library.json"), &json).unwrap();
        }
        let measure_assets = env::var_os("QIGE_NATIVE_ASSETS").is_some() && total != 0;
        if measure_assets {
            log(&format!("before-open n={total} {} assets_KiB={}", memory(), assets_kib()));
        }
        let start = Instant::now();
        SetProcessDpiAwarenessContext(-4);
        let (engine, mut app) = App::open(base, 0, true, login).unwrap();
        assert!(engine._apartment.0);
        if login {
            assert!(app.first_buffer.is_none());
        }
        if glass {
            app.root.options().field("Appearance").set("DesktopTransparency", 38);
        }
        assert!(!visible(app.windows[PANEL]) && !app.idle.presented);
        let init = start.elapsed();
        if let Ok(scenario) = env::var("QIGE_NATIVE_FIRST_DOCK") {
            assert!(login);
            if total != 0 {
                if measure_assets {
                    log(&format!("login n={total} {} assets_KiB={}", memory(), assets_kib()));
                }
                first_dock(&mut app, total, &scenario, &log);
            }
            drop(app);
            drop(engine);
            return;
        }
        if login {
            app.show_panel();
        } else {
            app.present_panel(true);
        }
        let panel = start.elapsed();
        assert!(app.first_buffer.is_none());
        assert!(app.idle.presented && visible(app.windows[PANEL]) && app.root.apps().len() == total);
        assert!(!app.hits[PANEL].is_empty());
        assert_eq!(app.glass_opacity().is_some(), glass);
        if !login {
            app.start_desktop().unwrap();
        }
        let ready = start.elapsed();
        let dock = Instant::now();
        app.action(DOCK, A::Settings);
        let settings = dock.elapsed();
        let show = PREFS_SHOWN.get().unwrap().duration_since(dock);
        let prefs = PREFS_PREPARED.get().unwrap().duration_since(dock);
        let [library, raster, windows, joined] = OPEN_US.each_ref().map(|v| v.load(std::sync::atomic::Ordering::Relaxed));
        assert!(prefs <= show && show <= settings && joined >= library.max(raster).max(windows));
        assert!(!app.hits[PREFS].is_empty());
        assert!(visible(app.windows[PREFS]) && !visible(app.windows[PANEL]));
        log(&format!(
            "bench n={total} init_us={} panel_us={} ready_us={} show_us={} settings_us={} {} visible_us={} prepared_us={} login={login} glass={glass} library_us={library} raster_us={raster} windows_us={windows} joined_us={joined} prefs_us={}",
            init.as_micros(), panel.as_micros(), ready.as_micros(), show.as_micros(),
            settings.as_micros(), memory(), PANEL_SHOWN.get().unwrap().duration_since(start).as_micros(),
            PANEL_PREPARED.get().unwrap().duration_since(start).as_micros(), prefs.as_micros()
        ));
        if total != 0 {
            if measure_assets {
                log(&format!("after-settings n={total} {} assets_KiB={}", memory(), assets_kib()));
            }
            resident(&mut app, total, &log);
        }
        drop(app);
        drop(engine);
        return;
    }
    let then = Instant::now();
    SetProcessDpiAwarenessContext(-4);
    let (engine, mut app) = App::open(base, 0, true, false).unwrap();
    assert!(engine._apartment.0);
    assert_eq!(fs::read(app.store.directory().join("calendar.json")).unwrap(), b"[]");
    let open = then.elapsed();
    assert!(app.first_buffer.is_some());
    assert!(app.tile_surface.is_some());
    assert_eq!(app.root.apps().len(), total);
    assert!([INBOX, PHONE, WIDGETS, BAR, PET].iter().all(|&i| app.windows[i] == 0));
    assert_eq!(app.initials.len(), total);
    assert!(app.alphabet[crate::data::initial("测试") as usize]);
    app.present_panel(true);
    assert!(app.first_buffer.is_none());
    let panel = then.elapsed();
    assert!([PREFS, DOCK, ISLAND].iter().all(|&i| app.windows[i] == 0));
    let prefetched = assets_kib();
    let start = Instant::now();
    app.start_desktop().unwrap();
    let desktop = start.elapsed();
    log(&format!("startup n={total} assets_KiB={prefetched}->{} desktop={desktop:?}", assets_kib()));
    assert!(app.controls.iter().all(|&h| h != 0));
    let desktop_ready = then.elapsed();
    log(&format!("count={total} init={open:?} panel={panel:?} {}", memory()));
    let shown = PANEL_SHOWN.get().unwrap().duration_since(then);
    let prepared = PANEL_PREPARED.get().unwrap().duration_since(then);
    log(&format!("first_draw={:?} window_show={:?} present={:?}", prepared - open, shown - prepared, panel - shown));
    log(&format!("desktop_ready={desktop_ready:?}"));
    assert!(app.hits[PANEL].iter().any(|(_, a)| *a == A::Entry(0)));
    assert_eq!(app.root.groups(), vec!["工具"]);
    let settings_start = Instant::now();
    app.action(DOCK, A::Settings);
    let settings_visible = PREFS_SHOWN.get().unwrap().duration_since(settings_start);
    assert!(!app.hits[PREFS].is_empty());
    log(&format!("dock_settings={:?} {}", settings_start.elapsed(), memory()));
    log(&format!("dock_show={settings_visible:?}"));
    assert_eq!(fs::read_to_string(app.store.directory().join("library.json")).unwrap(), json);
    assert!(!visible(app.windows[PANEL]) && visible(app.windows[PREFS]));
    app.dispatch(Msg { hwnd: app.windows[ISLAND], id: 0x200, ..Msg::default() });
    assert!(app.expanded && visible(app.windows[PREFS]));
    flush(&mut app);
    if env::var_os("QIGE_NATIVE_SOAK").as_deref() == Some(std::ffi::OsStr::new("1")) {
        app.finish(false);
        // Exercise the resident first frame, immediate hide, direct input,
        // first repaint and control restoration without sleeping in the soak.
        for i in 0..12 {
            app.hidden_at = Some(Instant::now() - Duration::from_secs(51));
            if i % 2 == 0 {
                app.toggle_panel();
                assert!(app.reveal.is_some() && visible(app.windows[PANEL]));
                if i % 4 == 0 {
                    flush(&mut app);
                    assert!(app.reveal.is_none() && !app.hits[PANEL].is_empty());
                }
                app.hide_panel();
            } else {
                if i == 1 {
                    SHOT.with(|slot| *slot.borrow_mut() = Some(base.join("wake-first.png")));
                }
                app.action(DOCK, A::Settings);
                assert!(app.reveal.is_some() && visible(app.windows[PREFS]));
                if i % 4 == 1 {
                    if i == 1 {
                        capture(&mut app, base, PREFS, "wake-restored");
                    } else {
                        flush(&mut app);
                    }
                    assert!(app.reveal.is_none() && visible(app.controls[1]));
                    assert!(!app.hits[PREFS].is_empty());
                }
                app.finish(false);
            }
            assert!(app.reveal.is_none());
            flush(&mut app);
        }
        app.hidden_at = Some(Instant::now() - Duration::from_secs(51));
        app.toggle_panel();
        assert!(app.reveal.is_some());
        app.action(PANEL, A::Settings);
        assert!(app.reveal.is_none() && visible(app.windows[PREFS]) && !visible(app.windows[PANEL]));
        app.finish(false);
        flush(&mut app);
        log("PASS 12 resident first frames, immediate hide, normal repaint and direct settings switch");
        let mut warm = 0;
        let mut settings = Vec::new();
        for cycle in 1..=60 {
            app.show_panel();
            assert!(!app.hits[PANEL].is_empty());
            if cycle % 10 == 0 {
                wait_wall(&mut app);
            }
            app.paint(DOCK);
            let start = Instant::now();
            app.action(DOCK, A::Settings);
            settings.push(start.elapsed());
            assert!(PREFS_SHOWN.get().unwrap() >= start && !app.hits[PREFS].is_empty());
            assert!(visible(app.windows[PREFS]));
            app.expand(true);
            app.paint(ISLAND);
            app.action(ISLAND, A::NewTodo);
            app.paint(ISLAND);
            app.action(ISLAND, A::Island(8));
            app.last_inside = Instant::now() - Duration::from_secs(1);
            app.expand(false);
            app.paint(ISLAND);
            app.finish(false);
            flush(&mut app);
            if cycle % 10 == 0 {
                assert!(!app.wall.ready() && !app.island_editing() && !app.expanded);
                assert!(!visible(app.windows[PANEL]) && !visible(app.windows[PREFS]));
                if cycle == 10 {
                    warm = GetGuiResources(-1, 0);
                }
                log(&format!("soak count={total} cycle={cycle} {}", memory()));
                assert!(GetGuiResources(-1, 0) <= warm + 10);
            }
        }
        settings.sort();
        log(&format!(
            "PASS 60 panel, Dock, island and editor cycles. Settings median={:?}, p95={:?}",
            settings[29], settings[56]
        ));
        app.settings(0);
        app.expand(true);
    }
    if total > 100 {
        app.finish(false);
        app.show_panel();
        Worker::check_large_grid(app.windows[PANEL]);
        check_wake(&mut app);
        log("PASS 32 immediate shortcut wakes interleaved with sent and queued input");
        capture(&mut app, base, PANEL, "panel-pages");
        click(&mut app, PANEL, A::Turn(1));
        let page_offset = app.offset;
        assert!(page_offset > 0);
        let order = app.view.as_ptr();
        assert!(!app.hits[PANEL].iter().any(|(_, a)| *a == A::Find));
        assert!(app.panel_key(70, 2)); // Ctrl+F stays available without a toolbar button.
        assert!(app.searching && app.offset == page_offset && app.view.as_ptr() == order);
        assert!(!app.panel_key(35, 0)); // EDIT owns End while typing.
        click(&mut app, PANEL, A::Clear);
        assert_eq!(app.offset, page_offset);
        assert!(!app.searching && app.panel_key(35, 0));
        assert_eq!(app.focus, total - 1);
        assert_eq!(app.measure_tiles().top, app.measure_tiles().last);
        assert!(app.panel_key(36, 0));
        assert_eq!((app.offset, app.focus), (0, 0));
        app.scroll(PANEL, 13);
        app.paint(PANEL);
        let rail = app.hits[PANEL].iter().find(|(_, a)| *a == A::Rail).unwrap().0;
        let (y, _) = panel_view::thumb(rail, &app.measure_tiles());
        let original = app.offset;
        for id in [0x201, 0x202] {
            let p = Point { x: rail.x + 4, y: y + 2 };
            assert!(app.panel_rail(&Msg { id, ..Default::default() }, p));
            assert_eq!(app.offset, original);
        }
        log("PASS 200-icon cache, expiry, Home/End, pager and stable thumb grab");
        set_text(app.controls[0], "测试软件");
        app.drain();
        app.paint(PANEL);
        click(&mut app, PANEL, A::Turn(1));
        let (cols, rows) = app.grid();
        assert_eq!(app.offset, cols * rows);
        let rail = app.hits[PANEL].iter().find(|(_, a)| *a == A::Rail).unwrap().0;
        for (id, y) in [(0x201, rail.y), (0x200, rail.bottom), (0x202, rail.bottom)] {
            app.dispatch(Msg {
                hwnd: app.windows[PANEL],
                id,
                l: (scale(rail.x + 5, app.dpi) | (scale(y, app.dpi) << 16)) as H,
                ..Msg::default()
            });
        }
        assert_eq!(app.offset, (total.div_ceil(cols) - rows) * cols);
        capture(&mut app, base, PANEL, "panel-last");
        app.action(PANEL, A::Clear);
        log("PASS search pager, scrollbar capture and final row");
        for _ in 0..40 {
            app.scroll(PANEL, 1);
            app.paint(PANEL);
        }
        app.hide_panel();
        log(&format!("large library after scroll + hide {}", memory()));
        let (pending, cached, tiles) = app.worker.cached();
        assert!(pending + cached <= app.root.pins().len() + app.tasks.len());
        assert_eq!(tiles, 0);
        let order = app.view.clone();
        app.query = "测试软件 9".into();
        app.filter();
        assert!(app.view.len() < total);
        app.action(DOCK, A::Settings);
        assert_eq!(app.view, order);
        assert!(app.all_apps.is_none());
        app.finish(false);
        if env::var_os("QIGE_NATIVE_SOAK").is_some() {
            for cycle in 1..=20 {
                app.show_panel();
                app.offset = cycle * 400;
                app.paint(PANEL);
                check_withdraw(&mut app, cycle, &log);
                flush(&mut app);
                assert!(!app.wall.ready());
                if cycle % 5 == 0 {
                    log(&format!("hidden cycle={cycle} {}", memory()));
                }
            }
            // Fast hide can precede the last cooperative WIC cancellation.
            // Measure again with the same message pump after the worker settles.
            for _ in 0..50 {
                thread::sleep(Duration::from_millis(10));
                flush(&mut app);
            }
            assert!(!app.wall.ready() && !visible(app.windows[PANEL]));
            let (pending, cached, tiles) = app.worker.cached();
            assert_eq!(tiles, 0);
            assert!(pending + cached <= app.root.pins().len() + app.tasks.len());
            log(&format!("hidden idle {}", memory()));
            // Compare private commit before and after the actual heap
            // reclamation. Never manufacture a low result by paging out UI.
            let due = app.idle.release_at.unwrap();
            app.expanded = true;
            app.release_idle_panel(due);
            assert!(app.idle.trim_at.is_none() && app.idle.release_at.is_some());
            app.expanded = false;
            app.hover.fill(A::None);
            let release = app.idle.release_at.unwrap();
            app.release_idle_panel(release - Duration::from_millis(1));
            assert!(app.idle.trim_at.is_none());
            app.release_idle_panel(release);
            assert_eq!(app.idle.trim_at, Some(release + Duration::from_millis(1200)));
            assert_eq!(app.hits[PANEL].capacity(), 0);
            app.show_panel();
            assert!(app.idle.trim_at.is_none());
            app.hide_panel();
            let due = app.idle.release_at.unwrap();
            app.release_idle_panel(due);
            let trim = app.idle.trim_at.unwrap();
            log(&format!("before reclaim {} assets_KiB={}", memory(), assets_kib()));
            app.release_idle_panel(trim);
            assert_eq!(app.idle.last_trim, Some(trim));
            log(&format!("heap reclaim {} assets_KiB={}", memory(), assets_kib()));
            assert!(app.worker.icons_sleeping() || app.worker.cached().0 != 0);
            for cycle in 1..=5 {
                app.show_panel();
                app.paint(PANEL);
                assert!(!app.hits[PANEL].is_empty());
                app.action(DOCK, A::Settings);
                assert!(!app.hits[PREFS].is_empty());
                assert!(visible(app.windows[PREFS]));
                app.finish(false);
                flush(&mut app);
                assert!(app.worker.cached().2 == 0 && !app.wall.ready());
                log(&format!("reopen after reclaim cycle={cycle} {}", memory()));
            }
            app.idle.arm(trim);
            app.release_idle_panel(trim + Duration::from_secs(30));
            assert!(app.idle.trim_at.is_none());
            assert_eq!(app.root.apps().len(), total);
            log(&format!("PASS idle release, cancellation, cooldown {}", memory()));
            check_asset_release(&mut app, &log);
        }
    } else {
        capture(&mut app, base, PREFS, "library");
        app.library_editor_check(base);
        app.appearance_check(base);
        app.launch_check();
        app.finder_check(base);
        app.history_check(base);
        app.preview_check(base);
        log("PASS appearance, input, login preferences, settings search and thumbnail fixtures");
        app.settings(0);
        click(&mut app, PREFS, A::DefaultGroup);
        let prior = app.view.clone();
        app.action(PREFS, A::Select("DisplayCategory", 1));
        assert_eq!(app.view, prior);
        assert_eq!(app.group, 0);
        assert_eq!(app.root.default_group(&app.groups), 1);
        click(&mut app, PREFS, A::DefaultGroup);
        app.action(PREFS, A::Select("DisplayCategory", 0));
        assert_eq!(app.root.default_group(&app.groups), 0);
        app.dock_editor_check(base);
        for page in 1..=4 {
            app.settings(page);
            let mut last = -1;
            for section in 0..4 {
                click(&mut app, PREFS, A::Section(section));
                assert!(app.sections.y > last, "section {section} on page {page}");
                last = app.sections.y;
            }
            app.paint(PREFS);
            app.pref_focus = A::Section(3);
            assert!(app.preference_key(39));
            assert_eq!(app.sections.y, 0);
            assert!(app.preference_key(37));
            assert_eq!(app.sections.y, last);
        }
        app.settings(0);
        log("PASS distinct section shortcuts and keyboard navigation on four settings pages");
        app.tray_check(base);
        app.quick_check(base);
        log("PASS library editing, groups, icon round trips, Dock pins, quick settings and tray");
        crate::taskbar_guard::recovery::check(base);
        taskbar::check();
        app.settings(1);
        click(&mut app, PREFS, A::Section(1));
        click(&mut app, PREFS, A::Toggle("HideWindowsTaskbar"));
        app.settings(3);
        assert!(app.root.cfg().flag("HideWindowsTaskbar") && !app.root.cfg().flag("HideDock"));
        click(&mut app, PREFS, A::Toggle("HideDock"));
        assert!(!app.root.cfg().flag("HideWindowsTaskbar") && app.root.cfg().flag("HideDock"));
        app.settings(1);
        click(&mut app, PREFS, A::Section(1));
        click(&mut app, PREFS, A::Toggle("HideWindowsTaskbar"));
        assert!(visible(app.windows[DOCK]));
        app.finish(false);
        assert!(!app.root.cfg().flag("HideWindowsTaskbar"));
        assert!(!app.root.cfg().flag("HideDock"));
        app.settings(0);
        log("PASS simulated dual-monitor taskbar, recovery, malformed journal and cancelled draft");
        app.settings(2);
        click(&mut app, PREFS, A::Section(1));
        for id in [17, 18, 8] {
            if id == 8 {
                click(&mut app, PREFS, A::Section(3));
            }
            app.paint(PREFS);
            click(&mut app, PREFS, A::Pet(id));
            assert_eq!(pet::wall_source(app.root.cfg()), id as u32);
        }
        app.settings(0);
        Picture::tile_check();
        check_tile_queue(&mut app);
        log("PASS asynchronous custom icons, stale result rejection, cancellation and invalid data");
        app.inbox_check();
        app.phone_check();
        capture(&mut app, base, PHONE, "phone");
        app.action(PHONE, A::Close);
        app.test_animation(base);
        app.cursor_check();
        app.widget_check();
        effects::check();
        app.media_check();
        app.island_check(base);
        app.drive_check(base);

        crate::data::check_search();
        log("PASS island editor, removable volume transfer, controls, media selection and alert animation");
        for i in [INBOX, PHONE, WIDGETS] {
            assert_ne!(app.windows[i], 0);
        }
        app.settings(2);
        click(&mut app, PREFS, A::Section(1));
        capture(&mut app, base, PREFS, "pet-settings");
        click(&mut app, PREFS, A::Section(0));
        capture(&mut app, base, PREFS, "island-settings");
        log("PASS inbox, Android fixtures, animations, pet, cursor themes, weather, news and calendar");
        if let Some(path) = env::var_os("QIGE_VERIFY_PREVIEW") {
            crate::update::test(base, Path::new(&path));
            log("PASS native update validation, resume and atomic replacement");
        }
        app.settings(0);
        app.action(PREFS, A::Clear);
        click(&mut app, PREFS, A::Entry(0));
        app.paint(PREFS);
        assert!(app.hits[PREFS].iter().any(|(_, a)| *a == A::EditSoftware));
        assert!(app.library_key(PREFS, 113));
        set_text(app.controls[3], "新名称");
        click(&mut app, PREFS, A::Submit);
        assert_eq!(app.root.apps()[0].text("Name"), "新名称");
        click(&mut app, PREFS, A::Close);
        assert_eq!(app.root.apps()[0].text("Name"), "测试软件 0");
        app.show_panel();
        app.paint(PANEL);
        wait_wall(&mut app);
        capture(&mut app, base, PANEL, "panel");
        assert!(app.key(116) && app.backup.is_some());
        assert!(app.key(116) && app.backup.is_none());
        // Launcher.Edit persists a single row without accepting pending preferences.
        app.show_panel();
        app.open_entry(0, PANEL);
        assert!(visible(app.windows[ENTRY]) && !visible(app.windows[PREFS]));
        let fields = app.entry_fields();
        set_text(fields[0], "取消此项");
        assert!(app.entry_key(&Msg { hwnd: fields[0], id: 0x100, w: 27, ..Msg::default() }));
        assert!(visible(app.windows[PANEL]) && app.windows[ENTRY] == 0);
        assert_eq!(app.root.apps()[0].text("Name"), "测试软件 0");
        app.open_entry(0, PANEL);
        let fields = app.entry_fields();
        set_text(fields[0], "独立保存");
        assert!(app.entry_key(&Msg { hwnd: fields[0], id: 0x100, w: 13, ..Msg::default() }));
        assert_eq!(app.root.apps()[0].text("Name"), "独立保存");
        app.settings(0);
        app.root.options().set("DraftOnly", true);
        app.library_select(0);
        app.action(PREFS, A::EditSoftware);
        set_text(app.entry_fields()[0], "测试软件 0");
        app.action(ENTRY, A::Submit);
        assert!(app.root.cfg().flag("DraftOnly"));
        app.finish(false);
        assert_eq!(app.root.apps()[0].text("Name"), "测试软件 0");
        let disk = fs::read_to_string(app.store.directory().join("library.json")).unwrap();
        assert!(!disk.contains("DraftOnly") && !disk.contains("独立保存"));
        log("PASS owned entry editor, cancel, direct persistence and independent preference draft");
        check_frame(&mut app, base);
        if env::var_os("QIGE_NATIVE_SOAK").is_some() {
            for cycle in 1..=20 {
                app.show_panel();
                app.paint(PANEL);
                check_withdraw(&mut app, cycle, &log);
                flush(&mut app);
            }
        }
        log("PASS panel chrome and restored bounds");
        let area = app.screen;
        let path = app.root.apps()[0].text("Target").to_owned();
        let long_path = format!("X:\\{}\\Editor.exe", "很长的应用文件夹\\".repeat(12));
        app.root.entries()[0].set("Target", long_path.clone());
        app.show_panel();
        app.screen.bottom = app.screen.y + scale(465, app.dpi);
        app.open_entry(0, PANEL);
        assert_eq!(app.entry_note(), Some(long_path.as_str()));
        let window = app.windows[ENTRY];
        assert!(bounds(window).h() <= app.screen.h() - scale(12, app.dpi));
        for _ in 0..10 {
            app.entry_wheel(false);
        }
        capture(&mut app, base, ENTRY, "entry-small-screen");
        assert!(app.hits[ENTRY].iter().any(|(b, a)| *a == A::Submit && b.h() > 0));
        assert!(!visible(app.entry_fields()[0]));
        let track = app.hits[ENTRY].iter().find(|(_, a)| *a == A::Rail).unwrap().0;
        for (id, y) in [(0x201, track.bottom - 5), (0x200, track.y), (0x202, track.y)] {
            let l = (scale(y, app.dpi) << 16) | scale(track.x + 4, app.dpi);
            app.dispatch(Msg { hwnd: window, id, l: l as H, ..Default::default() });
        }
        assert!(visible(app.entry_fields()[0]) && app.drag.is_none());
        app.entry_wheel(false);
        for _ in 0..10 {
            app.entry_wheel(true);
        }
        assert!(visible(app.entry_fields()[0]));
        app.action(ENTRY, A::Cancel);
        app.screen = area;
        app.root.entries()[0].set("Target", path);
        log("PASS scrollable entry fields, wrapped detail and persistent footer");
        let saved = app.root.clone();
        let long = "这是一个超过一行宽度的软件名称";
        assert_eq!(
            app.root.add(vec![
                Value::app(long, "X:\\New.exe", "工具"),
                Value::app("第二个", "X:\\New2.exe", "工具")
            ]),
            2
        );
        app.root.options().field("Appearance").set("DesktopTransparency", 42);
        app.rebuild();
        app.show_panel();
        assert!(app.glass_opacity().is_some());
        assert_eq!(app.view[..2], [21, 20]);
        capture(&mut app, base, PANEL, "panel-new");
        check_withdraw(&mut app, 0, &log);
        app.show_panel();
        app.paint(PANEL);
        assert_eq!(app.glass_opacity(), Some(255));
        // The first write cannot finish until after Dock settings has opened.
        // A synchronous join in record_open would time out this gate.
        assert!(app.complete_history());
        let (release, wait) = std::sync::mpsc::channel();
        let (wrote, writes) = std::sync::mpsc::channel();
        let mut gate = Some(wait);
        let store = app.store.clone();
        *app.write_history.get_mut() = Some(HistoryWrite::start(app.root.clone(), move |snapshot| {
            if let Some(wait) = gate.take() {
                wait.recv_timeout(Duration::from_secs(10)).expect("history blocked the UI");
            }
            store.save(snapshot)?;
            wrote.send(()).unwrap();
            Ok(())
        }).unwrap());
        app.record_open("X:\\NEW2.exe");
        assert_eq!(app.view[0], 20);
        assert!(!app.root.apps()[21].flag("IsNew"));
        assert!(matches!(app.root.apps()[21].get("LastOpenedUtcTicks"),Value::Int(n) if *n>0));
        app.action(DOCK, A::Settings);
        assert!(visible(app.windows[PREFS]) && app.page == 0);
        app.root.options().set("DraftOnly", true);
        app.selected = Some(3);
        app.record_open("X:\\New.exe");
        assert_eq!(app.selected, Some(3));
        assert!(writes.try_recv().is_err());
        release.send(()).unwrap();
        assert!(app.complete_history());
        assert_eq!(writes.try_iter().count(), 2);
        let disk = Store::open(base).unwrap().1;
        assert!(!disk.cfg().flag("DraftOnly"));
        for i in [20, 21] {
            assert!(!disk.apps()[i].flag("IsNew"));
            assert!(matches!(disk.apps()[i].get("LastOpenedUtcTicks"), Value::Int(n) if *n > 0));
        }
        app.record_open("X:\\New.exe");
        assert!(app.complete_history());
        assert!(!Store::open(base).unwrap().1.cfg().flag("DraftOnly"));
        log("PASS Dock settings during blocked history write, latest snapshot and draft isolation");
        app.finish(false);
        assert!(!app.root.apps()[20].flag("IsNew"));
        app.root = saved;
        app.rebuild();
        app.show_panel();
        assert!(app.glass_opacity().is_none());
        fs::write(app.store.directory().join("library.json"), &json).unwrap();
        log("PASS F5, panel transparency, new item order, successful launch and draft-safe persistence");
        set_text(app.controls[0], "软件 19");
        app.drain();
        assert_eq!(app.view, vec![19]);
        assert!(app.key(27));
        assert_eq!(app.view.len(), 20);
        app.root.options().set("SearchEntireIndex", true);
        app.query = "demo".into();
        app.filter();
        app.index_reply(0x8152, u32::MAX);
        assert!(app.index.note.contains("正在查询"));
        app.check_index_results();
        app.action(PANEL, A::Clear);
        assert!(app.index.note.is_empty());
        app.key(39);
        assert_eq!(app.focus, 1);
        app.paint(PANEL);
        assert!(!app.searching && !app.hits[PANEL].iter().any(|(_, a)| matches!(a, A::SearchScope(_))));
        let original_grid = app.grid();
        for mode in 0..=4 {
            app.root.options().set("TabMode", mode);
            app.paint(PANEL);
            assert_eq!(app.grid(), original_grid);
            let tab = app.hits[PANEL].iter().find(|(_, a)| *a == A::Group(1));
            assert_eq!(tab.is_none(), mode == 3);
            if let Some((r, _)) = tab {
                if mode == 1 {
                    assert!(r.bottom <= 45);
                }
                if mode == 2 {
                    assert!(r.right <= 45);
                }
                if mode == 4 {
                    assert!(r.y >= 630);
                }
                click(&mut app, PANEL, A::Group(1));
                assert_eq!(app.group, 1);
                click(&mut app, PANEL, A::Group(1));
                assert_eq!(app.group, 0);
            }
        }
        app.root.options().remove_key("TabMode");
        check_direct_search(&mut app, base);
        log("PASS direct typing, composed characters, resume from results, backspace, Escape and Ctrl+V routing");
        assert!(app.panel_key(70, 2));
        assert!(app.searching);
        capture(&mut app, base, PANEL, "panel-search");
        click(&mut app, PANEL, A::SearchScope(true));
        assert!(app.full_search());
        app.paint(PANEL);
        assert!(!app.hits[PANEL].iter().any(|(_, a)| matches!(a, A::Group(_))));
        click(&mut app, PANEL, A::SearchScope(false));
        assert!(!app.full_search());
        assert!(app.panel_key(70, 2));
        assert!(!app.searching);
        log("PASS Main.xaml search toggle, group rail, five tab layouts and stable tile grid");
        click(&mut app, PANEL, A::Settings);
        app.paint(PREFS);
        app.pref_focus = A::Page(0);
        assert!(app.key(38));
        assert_eq!(app.page, 6);
        capture(&mut app, base, PREFS, "settings-focus");
        assert!(app.key(40));
        assert_eq!(app.page, 0);
        app.paint(PREFS);
        assert!(app.key(9));
        assert_eq!(app.pref_focus, A::Hide);
        for page in 1..7 {
            click(&mut app, PREFS, A::Page(page));
            if page == 4 {
                app.paint(PREFS);
                // The scene and swatches complete independently. A scene reply
                // must not consume one of the nine expected thumbnail slots.
                let deadline = Instant::now() + Duration::from_secs(14);
                while app.gallery.loaded() < WALLS.len() && Instant::now() < deadline {
                    if app.gallery.collect() {
                        app.paint(PREFS);
                    } else {
                        thread::sleep(Duration::from_millis(5));
                    }
                }
                assert_eq!(app.gallery.loaded(), WALLS.len());
            }
            capture(&mut app, base, PREFS, &format!("page-{page}"));
        }
        click(&mut app, PREFS, A::Page(1));
        click(&mut app, PREFS, A::Toggle("ShowTopBar"));
        click(&mut app, PREFS, A::Toggle("TopBarRunningApps"));
        assert!(app.on_bar());
        app.tasks = (0..6).map(|i| Task { path: format!("pid:{i}"), windows: vec![0] }).collect();
        app.reorder(BAR, A::Task(0), A::None, Point { x: 4000, y: 12 });
        assert_eq!(app.ordering()[1], vec!["pid:0"]);
        capture(&mut app, base, BAR, "bar");
        click(&mut app, PREFS, A::Section(0));
        actions::tile_menu_check();
        hints::check(&app);
        app.indicator_check();
        app.network_check(base);
        app.bar_layout_check(base);
        log("PASS four bar edges, vertical drag, overflow and reservation lifecycle");
        app.reveal_setting(A::BarItem(256));
        let orig = app.bar_flags();
        for flag in [256, 512, 1024, 2048] {
            click(&mut app, PREFS, A::BarItem(flag));
        }
        assert_eq!(app.bar_flags(), orig ^ 3840);
        capture(&mut app, base, PREFS, "bar-options");
        for clock in [1, 2, 0] {
            click(&mut app, PREFS, A::Select("TopBarClock", clock));
            app.paint(BAR);
            let targets = &app.hits[BAR];
            assert!(targets.iter().any(|(_, a)| *a == A::Indicator(256)));
            assert!(targets.iter().any(|(_, a)| *a == A::Widget(1)));
            assert!(targets.iter().all(|(_, a)| *a != A::Settings));
            let mut boxes = targets.iter().map(|p| p.0).collect::<Vec<_>>();
            boxes.sort_unstable_by_key(|b| b.x);
            assert!(boxes.windows(2).all(|pair| pair[0].right <= pair[1].x));
        }
        capture(&mut app, base, BAR, "bar-all");
        let targets = app.hits[BAR].clone();
        app.animation.bar_colors = Some((0xffffff, 0));
        capture(&mut app, base, BAR, "bar-contrast");
        assert_eq!(app.hits[BAR], targets);
        app.animation.bar_colors = None;
        for flag in [1, 2, 4, 8, 16, 32, 64, 256, 512, 1024, 2048] {
            if app.bar_flags() & flag != 0 {
                click(&mut app, PREFS, A::BarItem(flag));
            }
        }
        app.paint(BAR);
        assert!(app.hits[BAR].iter().all(|(_, a)| matches!(a, A::Task(_))));
        app.root.options().set("TopBarItems", orig);
        click(&mut app, PREFS, A::Page(1));
        click(&mut app, PREFS, A::Toggle("TopBarSplitApps"));
        let [running, pins] = app.bar_items();
        assert_eq!(running.len(), 6);
        assert_eq!(pins, vec![A::Pin(0), A::Pin(1)]);
        assert!(running.iter().all(|a| matches!(a, A::Task(_))));
        let pin = app.root.pins()[0].string().to_uppercase();
        app.tasks.push(Task { path: pin, windows: vec![0] });
        assert_eq!(app.bar_items(), [running, pins]);
        assert_eq!(app.bar_app(A::Pin(0)).unwrap().1, Some(6));
        assert_eq!(app.bar_app(A::Pin(1)).unwrap().1, None);
        for action in [A::Pin(0), A::Pin(1), A::Task(6)] {
            let (path, _) = app.bar_app(action).unwrap();
            assert_eq!(
                actions::bar_launch_items(path, app.worker.target(path)),
                vec![(1, "打开新窗口".into()), (2, "打开文件所在位置".into())]
            );
        }
        assert!(actions::bar_launch_items("pid:0", "pid:0").is_empty());
        app.tasks.pop();
        assert_eq!(app.bar_app(A::Pin(0)).unwrap().1, None);
        assert_eq!(actions::next_window(&[35, 20, 10], 20), Some(35));
        assert_eq!(actions::next_window(&[35, 10, 20], 35), Some(10));
        assert_eq!(actions::next_window(&[10, 35, 20], 10), Some(20));
        assert_eq!(actions::next_window(&[20, 10], 0), Some(20));
        assert_eq!(actions::next_window(&[], 0), None);
        assert!(work::WindowKey::resolve(0, "pid:1").is_none());
        assert!(work::WindowKey::resolve(app.windows[PANEL], app.root.pins()[0].string()).is_none());
        for action in [A::Pin(0), A::Task(1)] {
            click(&mut app, BAR, action);
            assert_eq!(app.bar_click, app.bar_click_key(action));
            let (b, _) = *app.hits[BAR].iter().find(|(_, a)| *a == action).unwrap();
            let x = scale(b.x + b.w() / 2, app.dpi);
            let y = scale(b.y + b.h() / 2, app.dpi);
            let msg = Msg { hwnd: app.windows[BAR], l: (x | (y << 16)) as H, ..Msg::default() };
            app.dispatch(Msg { id: 0x203, ..msg });
            assert!(app.bar_click.is_none() && app.drag.is_none());
            for w in [4, 8] {
                app.dispatch(Msg { id: 0x201, w, ..msg });
                app.dispatch(Msg { id: 0x202, w, ..msg });
                assert!(app.bar_click.is_none());
            }
            app.dispatch(Msg { id: 0x207, ..msg });
            assert_eq!(app.bar_middle, app.bar_click_key(action));
            app.dispatch(Msg { id: 0x208, ..msg });
            assert!(app.bar_middle.is_none());
        }
        log("PASS split bar deduplication, gestures, cycle and close safeguards");
        app.reorder(BAR, A::Task(1), A::None, Point { x: 4000, y: 12 });
        capture(&mut app, base, BAR, "split-bar");
        assert!(app.hits[BAR].iter().any(|(_, a)| *a == A::Pin(1)));
        click(&mut app, PREFS, A::Toggle("TopBarSplitApps"));
        assert_eq!(app.ordering()[1], vec!["pid:0"]);
        assert!(app.bar_items()[1] == vec![A::Task(0)]);
        app.tasks = (0..38).map(|i| Task { path: format!("pid:{i}"), windows: vec![0] }).collect();
        app.paint(BAR);
        let boxes: Vec<_> = app.hits[BAR].iter().filter(|(_, a)| matches!(a, A::Task(_))).collect();
        assert!(boxes.len() >= 16);
        assert!(boxes.windows(2).all(|pair| pair[0].0.right <= pair[1].0.x));
        capture(&mut app, base, BAR, "bar-crowded");
        app.reorder(DOCK, A::Pin(0), A::Pin(1), Point::default());
        assert!(app.root.pins()[0].string().ends_with("notepad.exe"));
        capture(&mut app, base, DOCK, "dock");
        let original = app.root.cfg().get("DockPins").clone();
        let pins = (0..128).map(|n| Value::from(format!("X:\\Qige-Test\\pin{n}.exe"))).collect();
        app.root.field("Settings").set("DockPins", Value::list(pins));
        app.layout();
        app.paint(DOCK);
        assert!(app.animation.scroll.visible());
        assert_eq!(app.hits[DOCK][0].1, A::Pin(0));
        for _ in 0..3 {
            app.dispatch(Msg {
                hwnd: app.windows[DOCK],
                id: 0x20a,
                w: (-120i32 as u32 as usize) << 16,
                ..Msg::default()
            });
        }
        assert_eq!(app.hits[DOCK][0].1, A::Pin(2));
        let (slot, item) = app.hits[DOCK][1];
        assert_eq!(app.hit(DOCK, Point { x: slot.x + slot.w() / 2, y: slot.y + slot.h() / 2 }), item);
        capture(&mut app, base, DOCK, "dock-scroll");
        app.root.field("Settings").set("DockPins", original);
        app.layout();
        assert!(!app.animation.scroll.visible());
        log("PASS Dock scroll overflow, hit testing and restoration");
        click(&mut app, PREFS, A::Page(2));
        click(&mut app, PREFS, A::Section(3));
        click(&mut app, PREFS, A::NewTodo);
        set_text(app.controls[3], "整理收纳库");
        click(&mut app, PREFS, A::Submit);
        app.expand(true);
        click(&mut app, ISLAND, A::Todo(0));
        assert!(app.root.cfg().get("IslandTodos").array()[0].flag("Done"));
        capture(&mut app, base, ISLAND, "island");
        click(&mut app, PREFS, A::Page(4));
        click(&mut app, PREFS, A::Section(2));
        click(&mut app, PREFS, A::Wallpaper(1));
        click(&mut app, PREFS, A::Section(0));
        click(&mut app, PREFS, A::Select("SettingsTheme", 1));
        app.action(PREFS, A::Select("LabelMode", 2));
        app.action(PREFS, A::Select("TabMode", 1));
        app.settings(2);
        app.action(PREFS, A::IslandCity);
        set_text(app.controls[3], "上海");
        app.action(PREFS, A::Submit);
        app.root.options().set("TopBarCity", "成都");
        click(&mut app, PREFS, A::Save);
        let (_, stored) = Store::open(base).unwrap();
        assert_eq!(stored, app.root);
        assert_eq!(stored.cfg().text("IslandCity"), "上海");
        assert_eq!(stored.cfg().text("TopBarCity"), "成都");
        assert_eq!(stored.cfg().get("Appearance").text("LabelColor"), "#FFFFFF");
        assert_eq!(app.panel_layout().group_row, 0);
        log("PASS saved and reopened separate weather cities, tab placement and name color");
        assert!(!app.dark_mode());
        assert_eq!(fs::read_to_string(&old).unwrap(), json);
        let files = base.join("scan");
        fs::create_dir(&files).unwrap();
        fs::write(files.join("Sample.exe"), []).unwrap();
        fs::write(files.join("Skip.txt"), []).unwrap();
        app.scan(vec![files.clone()], false);
        for _ in 0..100 {
            thread::sleep(Duration::from_millis(10));
            flush(&mut app);
            if !app.scanning {
                break;
            }
        }
        assert_eq!(app.root.apps().len(), 21);
        assert_eq!(app.root.add(work::scan(vec![files], "")), 0);
        app.show_panel();
        app.paint(PANEL);
        wait_wall(&mut app);
        capture(&mut app, base, PANEL, "wallpaper");
        let before = GetGuiResources(-1, 0);
        let start = Instant::now();
        for _ in 0..30 {
            app.paint(PANEL);
        }
        log(&format!("30 repaints {:?} {}", start.elapsed(), memory()));
        assert!(GetGuiResources(-1, 0) <= before + 20);
        app.hide_panel();
        assert!(!app.wall.ready());
        app.alongside = true;
        let prior = bounds(app.windows[DOCK]);
        app.layout();
        assert!(bounds(app.windows[DOCK]).bottom < prior.bottom);
        assert!(bounds(app.windows[ISLAND]).y >= bounds(app.windows[BAR]).bottom);
        // Dispatch a normal close through the real message pump and then exit.
        assert_ne!(PostMessageW(app.windows[PANEL], 0x10, 0, 0), 0);
        assert_ne!(PostMessageW(0, 0x12, 0, 0), 0);
        app.pump(false).unwrap();
        assert!(!app.running);
        assert!(!visible(app.windows[PANEL]));
    }
    for dll in [
        "clr.dll",
        "coreclr.dll",
        "mscoree.dll",
        "hostfxr.dll",
        "PresentationFramework.dll",
        "wpfgfx_cor3.dll",
    ] {
        assert_eq!(GetModuleHandleW(wide(dll).as_ptr()), 0, "{dll}");
    }
    drop(app);
    assert_eq!(fs::read(original_calendar).unwrap(), b"[]");
    drop(engine);
    if let Some(path) = env::var_os("QIGE_VERIFY_IMPORT") {
        let imported = crate::data::read(Path::new(&path)).unwrap();
        log(&format!("read-only import: {} items, {} pins", imported.apps().len(), imported.pins().len()));
    }
    let bad = base.join("QigeLauncher/library.json");
    fs::write(&bad, "{").unwrap();
    assert!(Store::open(base).is_err());
    assert_eq!(fs::read_to_string(&bad).unwrap(), "{");
    let backup = bad.with_file_name("library.json.bak");
    fs::write(&backup, br#"{"Entries":[{"Name":"B","Target":"b.exe"}]}"#).unwrap();
    {
        use std::os::windows::fs::OpenOptionsExt;
        let _locked = fs::OpenOptions::new().read(true).share_mode(0).open(&bad).unwrap();
        assert!(Store::open(base).is_err(), "locked library must not revert to an older backup");
    }
    assert_eq!(Store::open(base).unwrap().1.apps()[0].text("Target"), "b.exe");
    assert_eq!(fs::read_to_string(&bad).unwrap(), "{");
    fs::remove_file(&bad).unwrap();
    assert_eq!(Store::open(base).unwrap().1.apps().len(), 1);
    assert!(!bad.exists());
    fs::write(&bad, br#"{"Entries":[{"Name":"A","Target":"a.exe"}]}"#).unwrap();
    assert_eq!(Store::open(base).unwrap().1.apps()[0].text("Target"), "a.exe");
    log("PASS installed profile precedence, existing backup recovery, non-destructive open");
    assert_eq!(fs::read_to_string(&old).unwrap(), json);
    log("PASS isolated Rust UI and data");
}

fn benchmark() -> bool {
    env::var_os("QIGE_NATIVE_BENCH").as_deref() == Some(std::ffi::OsStr::new("1"))
}
pub fn run() -> i32 {
    unsafe {
        SetErrorMode(0x8003);
        let exe = env::current_exe().unwrap();
        let args: Vec<_> = env::args().collect();
        if args.len() == 2 && args[1] == "--wechat-compat-counts" {
            return App::wechat_probe();
        }
        if args.len() == 2 && args[1] == "--wechat-verify-transfer" {
            return App::wechat_transfer_check();
        }
        if args.len() == 3 && args[1] == "--verify-published" {
            return match crate::update::verify_published(exe.parent().unwrap(), Path::new(&args[2])) {
                Ok(()) => 0,
                Err(e) => {
                    eprintln!("{e}");
                    1
                }
            };
        }
        if args.len() == 4 {
            let (mut name, mut n) = ([0u16; 256], 0);
            let desktop = GetThreadDesktop(GetCurrentThreadId());
            if GetUserObjectInformationW(desktop, 2, name.as_mut_ptr(), 512, &mut n) == 0
                || string(&name) != args[1]
                || !args[1].starts_with("QigePrivateTest-")
            {
                return 3;
            }
            let total = match args[2].as_str() {
                "0" if benchmark() => 0,
                "20" => 20,
                "10000" => 10000,
                _ => return 4,
            };
            let Ok(id) = args[3].parse::<u128>() else {
                return 3;
            };
            let base = exe.parent().unwrap().join(format!("case-{id}-{total}"));
            fs::create_dir(&base).unwrap();
            let report = base.join("results.txt");
            std::panic::set_hook(Box::new(move |info| {
                if let Ok(mut file) = fs::OpenOptions::new().create(true).append(true).open(&report) {
                    let _ = writeln!(file, "{info}");
                }
            }));
            suite(&base, total);
            return 0;
        }
        // PIDs are quickly reused on Windows. Never read a prior run's report
        // or open an old library when repeating the isolated startup tests.
        let id = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let name = format!("QigePrivateTest-{}", std::process::id());
        let desktop_name = wide(&name);
        let desk = CreateDesktopW(desktop_name.as_ptr(), 0, 0, 0, 0x000f01ff, 0);
        if desk == 0 {
            eprintln!("CreateDesktop {:?}", std::io::Error::last_os_error());
            return 5;
        }
        let mut startup: Startup = mem::zeroed();
        startup.size = mem::size_of::<Startup>() as u32;
        startup.desktop = desktop_name.as_ptr();
        let mut exit = 0;
        let sizes: &[usize] = if benchmark() { &[0, 20, 10000] } else { &[20, 10000] };
        for &count in sizes {
            let mut pi = ProcessInfo::default();
            let mut command = wide(&format!("\"{}\" {name} {count} {id}", exe.display()));
            if CreateProcessW(ptr::null(), command.as_mut_ptr(), 0, 0, 0, 0x08000000, 0, 0, &startup, &mut pi)
                == 0
            {
                eprintln!("CreateProcess {:?}", std::io::Error::last_os_error());
                exit = 6;
                break;
            }
            CloseHandle(pi.thread);
            let wait = WaitForSingleObject(pi.process, if env::var_os("QIGE_NATIVE_IDLE_SECONDS").is_some() {
                480000
            } else {
                60000
            });
            let mut code = 1;
            GetExitCodeProcess(pi.process, &mut code);
            CloseHandle(pi.process);
            let report = exe.parent().unwrap().join(format!("case-{id}-{count}/results.txt"));
            println!("{report:?} exit={code:#x}\n{}", fs::read_to_string(&report).unwrap_or_default());
            if wait != 0 || code != 0 {
                exit = 7;
                break;
            }
        }
        CloseDesktop(desk);
        exit
    }
}
