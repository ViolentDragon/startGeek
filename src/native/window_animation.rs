//! Observe minimize/restore signals and existing shell window-created events.
//! Windows dispatches
//! out-of-context notifications on the UI thread. Keep that callback short:
//! ordinary message dispatch validates the task and performs all DWM work.
use super::*;
use std::{ffi::c_void, mem::size_of, time::Duration};

const MINIMIZE: u32 = 0x16;
const RESTORE: u32 = 0x17;
const SKIP_OWN_PROCESS: u32 = 2;
const MAX_AGE_MS: u32 = 600;
const ECHO_MS: u32 = 800;

#[repr(C)]
#[derive(Default)]
struct Placement {
    size: u32,
    flags: u32,
    show: u32,
    min: Point,
    max: Point,
    normal: Rect,
}
#[repr(C)]
#[derive(Default)]
struct Monitor {
    size: u32,
    screen: Rect,
    work: Rect,
    flags: u32,
}
#[repr(C)]
struct HighContrast {
    size: u32,
    flags: u32,
    scheme: H,
}
#[repr(C)]
struct WindowEffects {
    size: u32,
    enabled: i32,
}

extern "system" {
    fn SetWinEventHook(
        first: u32,
        last: u32,
        library: H,
        callback: unsafe extern "system" fn(H, u32, H, i32, i32, u32, u32),
        process: u32,
        thread: u32,
        flags: u32,
    ) -> H;
    fn UnhookWinEvent(hook: H) -> i32;
    fn GetTickCount() -> u32;
    fn GetWindowPlacement(window: H, placement: &mut Placement) -> i32;
    fn GetWindowThreadProcessId(window: H, pid: &mut u32) -> u32;
    fn DwmGetWindowAttribute(window: H, property: u32, out: &mut u32, length: u32) -> i32;
    fn DwmIsCompositionEnabled(enabled: &mut i32) -> i32;
    fn MonitorFromWindow(window: H, flags: u32) -> H;
    fn GetMonitorInfoW(monitor: H, data: &mut Monitor) -> i32;
    fn SystemParametersInfoW(action: u32, length: u32, out: *mut c_void, flags: u32) -> i32;
}

/// Read only. Leave Windows' own animation and accessibility settings intact.
pub(super) fn preferences() -> (bool, bool, Option<(u32, u32)>) {
    let mut enabled = 1i32;
    let mut contrast = HighContrast { size: size_of::<HighContrast>() as u32, flags: 0, scheme: 0 };
    let mut windows = WindowEffects { size: size_of::<WindowEffects>() as u32, enabled: 1 };
    let mut composition = 0i32;
    unsafe {
        SystemParametersInfoW(0x1042, 0, (&raw mut enabled).cast(), 0);
        SystemParametersInfoW(0x42, contrast.size, (&raw mut contrast).cast(), 0);
        SystemParametersInfoW(0x48, windows.size, (&raw mut windows).cast(), 0);
        DwmIsCompositionEnabled(&mut composition);
    }
    let colors = (contrast.flags & 1 != 0).then(|| {
        extern "system" {
            fn GetSysColor(i: i32) -> u32;
        }
        let rgb = |i| unsafe { GetSysColor(i).swap_bytes() >> 8 };
        (rgb(5), rgb(8)) // COLOR_WINDOW and COLOR_WINDOWTEXT
    });
    (enabled == 0 || colors.is_some(), windows.enabled != 0 && composition != 0, colors)
}

pub(super) fn permits(dock: &Value, system: bool, restore: bool) -> bool {
    !dock.flag("DisableGenie")
        && !(system && dock.flag("DisableGlobalGenie"))
        && !(restore && dock.flag("DisableOpenAnimation"))
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub(super) struct Event {
    pub window: H,
    pub restore: bool,
    stamp: u32,
}
impl Event {
    pub(super) fn local(window: H, restore: bool) -> Self {
        Self { window, restore, stamp: unsafe { GetTickCount() } }
    }
    fn from_signal(id: u32, window: H, object: i32, child: i32, stamp: u32) -> Option<Self> {
        if window == 0 || object != 0 || child != 0 || !matches!(id, MINIMIZE | RESTORE) {
            return None;
        }
        Some(Self { window, restore: id == RESTORE, stamp })
    }
    fn fresh(self, last: Option<Self>, now: u32) -> bool {
        // WinEvent timestamps use a wrapping 32-bit system tick. The same
        // action can arrive twice after a click in the Dock or top bar.
        if now.wrapping_sub(self.stamp) > MAX_AGE_MS {
            return false;
        }
        if let Some(last) = last {
            let elapsed = self.stamp.wrapping_sub(last.stamp);
            if elapsed > i32::MAX as u32 {
                return false;
            }
            if last.window == self.window && last.restore == self.restore && elapsed < ECHO_MS {
                return false;
            }
        }
        true
    }
}

// Keep a bounded, allocation-free inbox. Replace a previous signal from
// the same HWND and retain the most recent distinct windows in a burst.
#[derive(Clone, Copy, Default)]
struct Batch([Option<Event>; MAX_WINDOWS]);
impl Batch {
    fn push(&mut self, event: Event) {
        let index = self.0.iter().position(|v| v.is_some_and(|e| e.window == event.window)).unwrap_or(0);
        self.0[index..].rotate_left(1);
        self.0[MAX_WINDOWS - 1] = Some(event);
    }
    fn last(self, h: H) -> Option<Event> {
        self.0.into_iter().flatten().find(|e| e.window == h)
    }
}
#[derive(Clone, Copy)]
struct Subscription {
    hook: H,
    receiver: H,
    pending: Batch,
}
thread_local! { static LISTENER:Cell<Option<Subscription>>=const{Cell::new(None)}; }

unsafe extern "system" fn receive(
    hook: H,
    id: u32,
    window: H,
    object: i32,
    child: i32,
    _thread: u32,
    stamp: u32,
) {
    let Some(event) = Event::from_signal(id, window, object, child, stamp) else {
        return;
    };
    LISTENER.with(|slot| {
        let Some(mut sub) = slot.get().filter(|s| s.hook == hook) else {
            return;
        };
        if sub.pending.0[MAX_WINDOWS - 1].is_none() && PostMessageW(sub.receiver, NOTIFY, 0, 0) == 0 {
            return;
        }
        sub.pending.push(event);
        slot.set(Some(sub));
    });
}

#[derive(Default)]
pub(super) struct Listener {
    hook: H,
    failed: Option<Instant>,
    last: Batch,
}
impl Listener {
    pub(super) fn subscribed(&self) -> bool {
        self.hook != 0
    }
    pub(super) fn enable(&mut self, receiver: H, enabled: bool) {
        if !enabled || cfg!(native_test) {
            self.stop();
            return;
        }
        if self.hook != 0 || self.failed.is_some_and(|when| when.elapsed() < Duration::from_secs(30)) {
            return;
        }
        // WINEVENT_OUTOFCONTEXT is zero. No DLL is injected into a source
        // application and our own overlays cannot produce another transition.
        let hook = unsafe { SetWinEventHook(MINIMIZE, RESTORE, 0, receive, 0, 0, SKIP_OWN_PROCESS) };
        if hook == 0 {
            self.failed = Some(Instant::now());
            return;
        }
        self.hook = hook;
        self.failed = None;
        LISTENER.with(|slot| slot.set(Some(Subscription { hook, receiver, pending: Batch::default() })));
    }
    pub(super) fn stop(&mut self) {
        if self.hook != 0 {
            LISTENER.with(|slot| slot.set(None));
            unsafe {
                UnhookWinEvent(self.hook);
            }
            self.hook = 0;
        }
        self.last = Batch::default();
        self.failed = None;
    }
    pub(super) fn take(&self) -> impl Iterator<Item = Event> {
        let pending = LISTENER
            .with(|slot| {
                if self.hook == 0 {
                    return None;
                }
                let mut s = slot.get().filter(|s| s.hook == self.hook)?;
                let pending = std::mem::take(&mut s.pending);
                slot.set(Some(s));
                Some(pending)
            })
            .unwrap_or_default();
        let last = self.last;
        pending
            .0
            .into_iter()
            .flatten()
            .filter(move |event| event.fresh(last.last(event.window), unsafe { GetTickCount() }))
    }
    pub(super) fn remember(&mut self, event: Event) {
        self.last.push(event);
    }
}
impl Drop for Listener {
    fn drop(&mut self) {
        self.stop();
    }
}

// A minimize callback often arrives after GetWindowRect has moved to
// (-32000, -32000). WINDOWPLACEMENT keeps the last non-minimized frame in
// workspace coordinates, including on displays to the left of the primary.
fn placement_bounds(current: Rect, iconic: bool, placement: &Placement, monitor: &Monitor) -> Option<Rect> {
    let valid = |r: Rect| {
        (90..=16384).contains(&r.right.saturating_sub(r.x))
            && (90..=16384).contains(&r.bottom.saturating_sub(r.y))
            && r.x < monitor.screen.right
            && r.right > monitor.screen.x
            && r.y < monitor.screen.bottom
            && r.bottom > monitor.screen.y
    };
    if !iconic && valid(current) {
        return Some(current);
    }
    if placement.flags & 2 != 0 || placement.show == 3 {
        return valid(monitor.work).then_some(monitor.work);
    }
    let b = placement.normal;
    let dx = monitor.work.x - monitor.screen.x;
    let dy = monitor.work.y - monitor.screen.y;
    let r = Rect {
        x: b.x.saturating_add(dx),
        y: b.y.saturating_add(dy),
        right: b.right.saturating_add(dx),
        bottom: b.bottom.saturating_add(dy),
    };
    valid(r).then_some(r)
}

pub(super) struct Source {
    pub frame: Rect,
    pub zoomed: bool,
    screen: Rect,
    work: Rect,
}
impl Source {
    pub(super) fn has_slot(&self, icon: Option<Rect>) -> bool {
        icon.is_some_and(|b| {
            let center = Point { x: b.x + b.w() / 2, y: b.y + b.h() / 2 };
            self.screen.inside(center) && b.w() >= BANDS && b.h() >= BANDS
        })
    }
    pub(super) fn target(&self, icon: Option<Rect>) -> Option<Rect> {
        if self.has_slot(icon) {
            return icon;
        }
        // The original player publishes a bottom-center destination on every
        // display. A window on a side monitor must not cross the desktop.
        let b = self.work;
        if b.w() < 44 || b.h() < 44 {
            return None;
        }
        Some(rect(b.x + (b.w() - 44) / 2, b.bottom - 44, 44, 44))
    }
}
extern "system" {
    fn GetWindow(window: H, which: u32) -> H;
    fn GetClassNameA(window: H, buf: *mut u8, capacity: i32) -> i32;
    fn GetWindowTextLengthW(window: H) -> i32;
    fn IsZoomed(window: H) -> i32;
    fn GetSystemTimeAsFileTime(time: &mut i64);
    fn FindWindowExA(parent: H, after: H, class: *const u8, title: *const u8) -> H;
}

fn main_window(class: &[u8], style: i32, ex: i32, owned: bool, titled: bool, b: Rect) -> bool {
    let disallowed = 0x08000000 | 0x80 | 0x8 | 0x20; // no-activate, tool, topmost, transparent
    !owned
        && !class.is_empty()
        && !matches!(
            class,
            b"#32770"
                | b"Shell_TrayWnd"
                | b"Shell_SecondaryTrayWnd"
                | b"Progman"
                | b"WorkerW"
                | b"tooltips_class32"
                | b"TaskSwitcherWnd"
                | b"NotifyIconOverflowWindow"
                | b"Windows.UI.Input.InputSite.WindowClass"
                | b"XamlExplorerHostIslandWindow"
        )
        && style & 0x40000000 == 0
        && ex & disallowed == 0
        && b.w() >= 240
        && b.h() >= 140
        && (style & 0x00c00000 == 0x00c00000 || style & 0x00040000 != 0 || ex & 0x40000 != 0 && titled)
}
fn app_image(path: &str) -> bool {
    let Some(name) = Path::new(path).file_name().and_then(|v| v.to_str()) else {
        return false;
    };
    let name = name.to_ascii_lowercase();
    name.ends_with(".exe")
        && !matches!(
            name.as_str(),
            "qige.exe"
                | "qige-rust.exe"
                | "shellhost.exe"
                | "shellexperiencehost.exe"
                | "startmenuexperiencehost.exe"
                | "searchapp.exe"
                | "searchhost.exe"
                | "textinputhost.exe"
                | "runtimebroker.exe"
                | "applicationframehost.exe"
                | "consent.exe"
                | "lockapp.exe"
                | "logonui.exe"
                | "dwm.exe"
                | "taskhostw.exe"
                | "sihost.exe"
                | "systemsettings.exe"
                | "explorer.exe"
                | "widgets.exe"
                | "widgetservice.exe"
                | "dllhost.exe"
                | "conhost.exe"
                | "splashscreen.exe"
        )
}
struct Process {
    pid: u32,
    born: i64,
    exe: String,
    app: String,
}
impl Process {
    fn matches(&self, path: &str) -> bool {
        !path.is_empty() && (self.exe.eq_ignore_ascii_case(path) || self.app.eq_ignore_ascii_case(path))
    }
}
fn identity(window: H, frame: Rect) -> Option<Process> {
    let mut class = [0u8; 128];
    let mut pid = 0;
    unsafe {
        let n = GetClassNameA(window, class.as_mut_ptr(), class.len() as i32);
        if n <= 0 {
            return None;
        }
        let class = &class[..n as usize];
        if !main_window(
            class,
            GetWindowLongW(window, -16),
            GetWindowLongW(window, -20),
            GetWindow(window, 4) != 0,
            GetWindowTextLengthW(window) > 0,
            frame,
        ) {
            return None;
        }
        let mut target = window;
        if class == b"ApplicationFrameWindow" {
            target = FindWindowExA(window, 0, b"Windows.UI.Core.CoreWindow\0".as_ptr(), std::ptr::null());
        }
        if target == 0
            || GetWindowThreadProcessId(target, &mut pid) == 0
            || pid == 0
            || pid == std::process::id()
        {
            return None;
        }
    }
    let mut buf = [0u16; 4096];
    let (mut born, mut pkg) = (0, 0);
    let n = unsafe { crate::windows::qige_identity(pid, 0, 0, &mut born, buf.as_mut_ptr(), 4096, &mut pkg) };
    if n <= 0 || born <= 0 {
        return None;
    }
    let exe = string(&buf[256..256 + n as usize]);
    if !app_image(&exe) {
        return None;
    }
    let app =
        if pkg > 0 { format!("shell:AppsFolder\\{}", string(&buf[..pkg as usize])) } else { String::new() };
    Some(Process { pid, born, exe, app })
}
pub(super) fn has_regular_owner(window: H, frame: Rect) -> bool {
    identity(window, frame).is_some()
}

fn clock() -> i64 {
    let mut now = 0;
    unsafe {
        GetSystemTimeAsFileTime(&mut now);
    }
    now
}
const SECOND: i64 = 10_000_000;
#[derive(Default)]
pub(super) struct Openings {
    requested: Option<(String, i64)>,
    pending: Option<(H, Instant)>,
    seen: VecDeque<(u32, i64)>,
}
impl Openings {
    pub(super) fn arm(&mut self, path: &str) {
        self.requested = Some((path.to_owned(), clock()));
    }
    pub(super) fn created(&mut self, window: H) {
        if window != 0 {
            self.pending = Some((window, Instant::now()));
        }
    }
    pub(super) fn next(&mut self, activated: H) -> Option<H> {
        let (window, start) = self.pending?;
        if start.elapsed() > Duration::from_millis(900) {
            self.pending = None;
            return None;
        }
        if activated != 0 && activated != window {
            return None;
        }
        if unsafe { GetForegroundWindow() } != window {
            return None;
        }
        Some(window)
    }
    fn accept(&mut self, p: &Process, allow_external: bool, now: i64) -> bool {
        let age = now.saturating_sub(p.born);
        let explicit = self.requested.as_ref().is_some_and(|(target, when)| {
            p.born >= *when && now.saturating_sub(*when) <= 45 * SECOND && p.matches(target)
        });
        if !(0..=45 * SECOND).contains(&age) || !explicit && (!allow_external || age > 10 * SECOND) {
            return false;
        }
        if self.seen.contains(&(p.pid, p.born)) {
            return false;
        }
        if explicit {
            self.requested = None;
        }
        if self.seen.len() >= 64 {
            self.seen.pop_front();
        }
        self.seen.push_back((p.pid, p.born));
        true
    }
    pub(super) fn claim(&mut self, window: H, frame: Rect, allow_external: bool) -> Option<String> {
        if unsafe { IsIconic(window) } != 0 {
            return None;
        }
        let p = identity(window, frame)?;
        self.pending = None;
        if !self.accept(&p, allow_external, clock()) {
            return None;
        }
        Some(if p.app.is_empty() { p.exe } else { p.app })
    }
}

pub(super) fn source_bounds(window: H) -> Option<Source> {
    let mut pid = 0;
    let mut cloaked = 0;
    let mut screen = Monitor { size: size_of::<Monitor>() as u32, ..Monitor::default() };
    let mut state = Placement { size: size_of::<Placement>() as u32, ..Placement::default() };
    unsafe {
        if !visible(window)
            || GetWindowThreadProcessId(window, &mut pid) == 0
            || pid == 0
            || pid == std::process::id()
            || GetWindowLongW(window, -16) & 0x40000000 != 0
            || DwmGetWindowAttribute(window, 14, &mut cloaked, 4) == 0 && cloaked != 0
        {
            return None;
        }
        if GetMonitorInfoW(MonitorFromWindow(window, 2), &mut screen) == 0 {
            return None;
        }
        let iconic = IsIconic(window) != 0;
        let current = bounds(window);
        let make = |frame, zoomed| Source { frame, zoomed, screen: screen.screen, work: screen.work };
        if !iconic {
            if let Some(frame) = placement_bounds(current, false, &state, &screen) {
                return Some(make(frame, IsZoomed(window) != 0));
            }
        }
        // The minimized style can clear before the restored frame is placed.
        if GetWindowPlacement(window, &mut state) == 0 {
            return None;
        }
        placement_bounds(current, iconic, &state, &screen)
            .map(|frame| make(frame, state.flags & 2 != 0 || state.show == 3))
    }
}

#[cfg(native_test)]
pub(super) fn check(owner: H) {
    // Synthetic delivery only. A test build cannot subscribe to other programs.
    let mut listener = Listener::default();
    listener.enable(owner, true);
    assert_eq!(listener.hook, 0);
    assert!(listener.take().next().is_none());
    assert!(source_bounds(owner).is_none());
    let mut dock = Value::Nil;
    assert!(permits(&dock, true, true) && permits(&dock, false, false));
    dock.set("DisableGlobalGenie", true);
    assert!(!permits(&dock, true, false) && permits(&dock, false, false));
    dock.set("DisableGlobalGenie", false);
    dock.set("DisableOpenAnimation", true);
    assert!(permits(&dock, true, false) && !permits(&dock, true, true));
    dock.set("DisableGenie", true);
    assert!(!permits(&dock, false, false) && !permits(&dock, true, false));
    for (id, window, obj, child) in
        [(0, 5, 0, 0), (MINIMIZE, 0, 0, 0), (MINIMIZE, 5, -4, 0), (RESTORE, 5, 0, 1)]
    {
        assert!(Event::from_signal(id, window, obj, child, 1).is_none());
    }
    let first = Event::from_signal(MINIMIZE, 5, 0, 0, 1200).unwrap();
    let echoed = Event::from_signal(MINIMIZE, 5, 0, 0, 1250).unwrap();
    let restored = Event::from_signal(RESTORE, 5, 0, 0, 1400).unwrap();
    assert!(!first.restore && restored.restore);
    assert!(!echoed.fresh(Some(first), 1252));
    assert!(!first.fresh(Some(restored), 1401));
    assert!(restored.fresh(Some(first), 1410));
    assert!(!first.fresh(None, 1901));
    assert!(Event { stamp: u32::MAX - 3, ..first }.fresh(None, 9));
    let other = Event { window: 6, ..echoed };
    assert!(other.fresh(Some(first), 1254));

    // A pending slot means this exercise performs no OS calls.
    LISTENER.with(|slot| {
        assert!(slot.get().is_none());
        let mut pending = Batch::default();
        pending.push(first);
        slot.set(Some(Subscription { hook: 9, receiver: owner, pending }));
        unsafe {
            receive(8, RESTORE, 5, 0, 0, 0, 1400);
            assert_eq!(slot.get().unwrap().pending.last(5), Some(first));
            receive(9, RESTORE, 5, 0, 0, 0, 1400);
        }
        assert_eq!(slot.get().unwrap().pending.last(5), Some(restored));
        unsafe {
            for h in [6, 7, 8, 6] {
                receive(9, MINIMIZE, h, 0, 0, 0, 1500);
            }
        }
        let pending = slot.get().unwrap().pending;
        assert_eq!(pending.0.map(|e| e.unwrap().window), [7, 8, 6]);
        assert!(pending.last(5).is_none());
        assert!(pending.last(6).is_some());
        slot.set(None);
    });

    let monitor = Monitor {
        screen: rect(-1920, 0, 1920, 1080),
        work: rect(-1880, 32, 1880, 1048),
        ..Default::default()
    };
    let minimized = rect(-32000, -32000, 160, 28);
    let source = rect(-1750, 70, 940, 678);
    let frame = Source { frame: source, screen: monitor.screen, work: monitor.work, zoomed: true };
    let same_screen = rect(-950, 1005, 46, 46);
    assert_eq!(frame.target(Some(same_screen)), Some(same_screen));
    assert_eq!(frame.target(Some(rect(840, 890, 44, 44))), Some(rect(-962, 1036, 44, 44)));
    assert_eq!(frame.target(None), Some(rect(-962, 1036, 44, 44)));
    assert!(!main_window(b"#32770", 0xc00000, 0, false, true, source));
    assert!(!main_window(b"Window", 0xc00000, 0x80, false, true, source));
    assert!(!main_window(b"Window", 0xc00000, 0, true, true, source));
    assert!(main_window(b"Window", 0xc00000, 0, false, true, source));
    assert!(!app_image(r"C:\Windows\explorer.exe"));
    let p = Process { pid: 44, born: 9 * SECOND, exe: r"C:\Tests\MyApp.exe".to_owned(), app: String::new() };
    assert!(app_image(&p.exe));
    let mut recent = Openings::default();
    assert!(!recent.accept(&p, false, 10 * SECOND));
    assert!(!recent.accept(&p, true, 20 * SECOND));
    recent.requested = Some((r"D:\Tests\MyApp.exe".to_owned(), 8 * SECOND));
    assert!(!recent.accept(&p, false, 10 * SECOND));
    recent.requested = Some((p.exe.clone(), 8 * SECOND));
    assert!(recent.accept(&p, false, 21 * SECOND));
    assert!(!recent.accept(&p, true, 21 * SECOND));
    let newer = Process { born: 21 * SECOND, ..p };
    assert!(recent.accept(&newer, true, 22 * SECOND));
    assert!(!recent.accept(&newer, true, 23 * SECOND));
    let mut place = Placement { normal: source, ..Default::default() };
    assert_eq!(placement_bounds(source, false, &place, &monitor), Some(source));
    assert_eq!(placement_bounds(minimized, true, &place, &monitor), Some(rect(-1710, 102, 940, 678)));
    place.flags = 2;
    assert_eq!(placement_bounds(minimized, true, &place, &monitor), Some(monitor.work));
    place.flags = 0;
    place.normal = rect(0, 0, 0, 0);
    assert_eq!(placement_bounds(minimized, true, &place, &monitor), None);
}
