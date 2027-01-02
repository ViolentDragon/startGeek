//! Dock flyout. Explorer accessibility objects never cross the worker apartment.
//! Only enumerate existing shell providers. Never expand the Windows overflow UI.
use super::preferences::dock_editor::plate as dock_plate;
use super::*;
use crate::com::*;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use std::time::Duration;
extern "system" {
    fn GetWindowLongW(h: H, index: i32) -> i32;
    fn SetWindowLongW(h: H, index: i32, value: i32) -> i32;
    fn GetAsyncKeyState(key: i32) -> i16;
    fn GetCapture() -> H;
    fn FindWindowExW(parent: H, after: H, class: *const u16, title: *const u16) -> H;
    fn GetShellWindow() -> H;
    fn GetWindowThreadProcessId(hwnd: H, pid: &mut u32) -> u32;
    fn CoCreateInstance(class: &Id, outer: H, context: u32, id: &Id, out: &mut H) -> i32;
    fn SysStringLen(s: *const u16) -> u32;
    fn SysFreeString(s: *mut u16);
}

const UIA: Id = iid(0xff48dba4_60ef_4201_aa87_54103eef594e);
const CLIENT: Id = iid(0x30cbe57d_d9d0_452a_ab13_7ac5ac4825ee);
const INVOKE: Id = iid(0xfb377fbe_8ea6_46d5_9c73_6499642d3059);
fn property(element: &Com, slot: usize) -> String {
    let mut s = std::ptr::null_mut();
    if method!(element.0,slot,*mut *mut u16=>&mut s) < 0 || s.is_null() {
        return String::new();
    }
    unsafe {
        let n = SysStringLen(s).min(1024) as usize;
        let name = String::from_utf16_lossy(std::slice::from_raw_parts(s, n));
        SysFreeString(s);
        name.trim().to_owned()
    }
}
fn app_button(class: &str, id: &str, name: &str, legacy: bool) -> bool {
    if name.is_empty()
        || matches!(
            class,
            "SystemTray.ChevronIconView"
                | "SystemTray.OmniButton"
                | "SystemTray.ShowDesktopButton"
                | "SystemTray.AccentButton"
                | "SystemTray.OmniButtonCenter"
        )
    {
        return false;
    }
    if class == "SystemTray.NotifyIconView" {
        return true;
    }
    if name.eq_ignore_ascii_case("Show hidden icons")
        || ["显示隐藏", "顯示隱藏", "任务栏输入指示", "工作列輸入指示", "Taskbar input indicator"]
            .iter()
            .any(|s| name.starts_with(s))
    {
        return false;
    }
    legacy || id == "SystemTrayIcon"
}
fn pid(h: H) -> u32 {
    let mut n = 0;
    unsafe {
        GetWindowThreadProcessId(h, &mut n);
    }
    n
}
fn find(parent: H, class: &str) -> H {
    unsafe { FindWindowExW(parent, 0, wide(class).as_ptr(), std::ptr::null()) }
}
fn providers() -> Option<Vec<(String, Com)>> {
    let explorer = pid(unsafe { GetShellWindow() });
    if explorer == 0 {
        return None;
    }
    let taskbar = find(0, "Shell_TrayWnd");
    let client = Com::out(|p| unsafe { CoCreateInstance(&UIA, 0, 1, &CLIENT, p) })?;
    let condition = Com::out(|p| method!(client.0,21,*mut H=>p))?;
    let cache = Com::out(|p| method!(client.0,20,*mut H=>p))?;
    for prop in [30003, 30005, 30011, 30012] {
        if method!(cache.0,3,i32=>prop) < 0 {
            return None;
        }
    }
    let mut out = vec![];
    for (h, legacy) in [
        (taskbar, false),
        (find(0, "TopLevelWindowForOverflowXamlIsland"), false),
        (find(0, "NotifyIconOverflowWindow"), true),
        (if taskbar != 0 { find(taskbar, "TrayNotifyWnd") } else { 0 }, true),
    ] {
        if h == 0 || pid(h) != explorer {
            continue;
        }
        let Some(root) = Com::out(|p| method!(client.0,6,H=>h,*mut H=>p)) else {
            continue;
        };
        let Some(list) = Com::out(|p| method!(root.0,8,i32=>4,H=>condition.0,H=>cache.0,*mut H=>p)) else {
            continue;
        };
        let mut n = 0;
        if method!(list.0,3,*mut i32=>&mut n) < 0 {
            continue;
        }
        for i in 0..n.min(2048) {
            let Some(item) = Com::out(|p| method!(list.0,4,i32=>i,*mut H=>p)) else {
                continue;
            };
            let mut ty = 0;
            if method!(item.0,53,*mut i32=>&mut ty) < 0 || ty != 50000 {
                continue;
            }
            let name = property(&item, 55);
            if app_button(&property(&item, 62), &property(&item, 61), &name, legacy)
                && !out.iter().any(|(text, _)| text == &name)
            {
                out.push((name, item));
            }
        }
    }
    Some(out)
}
struct Session {
    read: mpsc::Receiver<Vec<String>>,
    select: mpsc::Sender<usize>,
}
impl Session {
    fn start(panel: H) -> Self {
        let (send, read) = mpsc::channel();
        let (select, click) = mpsc::channel::<usize>();
        // Limit concurrent discovery even when an Explorer provider hangs.
        static BUSY: AtomicBool = AtomicBool::new(false);
        if !BUSY.swap(true, Ordering::AcqRel) {
            let spawned = std::thread::Builder::new().name("tray".into()).spawn(move || {
                if unsafe { CoInitializeEx(0, 0) } >= 0 {
                    {
                        let items = providers().unwrap_or_default();
                        BUSY.store(false, Ordering::Release);
                        if send.send(items.iter().map(|(s, _)| s.clone()).collect()).is_ok() {
                            unsafe {
                                PostMessageW(panel, work::READY, 0, 0);
                            }
                            if let Ok(index) = click.recv() {
                                if let Some((name, item)) = items.get(index) {
                                    // Never invoke a replacement button after Explorer restarts.
                                    if property(item, 23) == *name {
                                        if let Some(call) = Com::out(
                                            |p| method!(item.0,14,i32=>10000,*const Id=>&INVOKE,*mut H=>p),
                                        ) {
                                            method!(call.0, 3);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    unsafe {
                        CoUninitialize();
                    }
                } else {
                    BUSY.store(false, Ordering::Release);
                }
            });
            if spawned.is_err() {
                BUSY.store(false, Ordering::Release);
            }
        }
        Self { read, select }
    }
}
// DockRunningGrid and DockTrayPanel both use a 130 ms QuadraticEaseOut.
struct HoverZoom {
    action: A,
    from: f32,
    to: f32,
    start: Instant,
}
impl HoverZoom {
    fn value(&self, now: Instant) -> f32 {
        let t = (now.saturating_duration_since(self.start).as_secs_f32() / 0.130).min(1.);
        self.to + (self.from - self.to) * (1. - t).powi(2)
    }
    fn moving(&self, now: Instant) -> bool {
        now.saturating_duration_since(self.start) < Duration::from_millis(130)
    }
}
const REFRESH: usize = usize::MAX - 1;
const RISE: f64 = 16.;
#[derive(Default)]
struct Reveal {
    lift: crate::motion::Spring,
    last: Option<Instant>,
    anchor: i32,
}
impl Reveal {
    fn target(&mut self, open: bool, instant: bool, now: Instant) {
        if instant {
            self.lift = Default::default();
            self.lift.value = if open { RISE } else { 0. };
            self.last = None;
        } else {
            self.last = Some(now);
        }
    }
    fn step(&mut self, open: bool, now: Instant) {
        let Some(last) = self.last else { return };
        let dt = now.saturating_duration_since(last).as_secs_f64();
        let target = if open { RISE } else { 0. };
        self.last =
            (crate::motion::qige_spring(&mut self.lift, target, dt, 32., 0.84, 0.02) != 0).then_some(now);
    }
    fn ratio(&self) -> f32 {
        (self.lift.value / RISE).clamp(0., 1.) as f32
    }
    fn card(&self, w: i32, h: i32, glass: bool) -> Rect {
        let z = if glass { 1. } else { 0.56 + 0.44 * self.ratio() };
        let anchor = self.anchor.clamp(0, w);
        rect(scale(anchor, 1. - z), scale(h, 1. - z), scale(w, z), scale(h, z))
    }
}
#[derive(Default)]
struct RunningGrid {
    apps: Vec<usize>,
    columns: usize,
    rows: usize,
    visible: usize,
    cell: i32,
}
#[derive(Clone, Copy)]
struct ScrollBar {
    track: Rect,
    thumb: Rect,
    page: usize,
    limit: usize,
}
#[derive(Default)]
pub(super) struct Tools {
    mode: Action,
    session: Option<Session>,
    names: Option<Vec<String>>,
    offset: usize,
    grid: RunningGrid,
    bar: Option<ScrollBar>,
    opened: Option<Instant>,
    hover: Option<Instant>,
    leave: Option<Instant>,
    zoom: Vec<HoverZoom>,
    reveal: Reveal,
    glass: dock_plate::Backdrop,
    layered: bool,
}
impl App {
    pub(super) fn tools_need_icons(&self) -> bool {
        matches!(self.tools.mode, A::DockRunning | A::DockTray)
    }
    pub(super) fn running_layer(&self) -> bool {
        self.tools.layered
    }
    pub(super) fn running_lift(&self) -> f32 {
        self.tools.reveal.ratio() * RISE as f32
    }
    fn animate_running(&mut self, open: bool) {
        self.tools.reveal.target(open, self.animation.reduced || self.testing, Instant::now());
        if self.tools.reveal.last.is_some() && unsafe { SetTimer(self.windows[TOOLS], 2, 16, 0) } == 0 {
            self.tools.reveal.target(open, true, Instant::now());
        }
        redraw(self.windows[DOCK]);
    }
    pub(super) fn tray_hint(&self, i: usize) -> Option<&str> {
        if i == REFRESH {
            return Some("刷新");
        }
        self.tools.names.as_ref()?.get(i).map(String::as_str)
    }
    pub(super) fn tool_hover(&mut self, next: A) {
        let now = Instant::now();
        if self.animation.reduced
            || self.tools.mode == A::DockQuick
            || (self.tools.mode == A::DockRunning && self.root.cfg().get("Dock").flag("DisableMagnification"))
        {
            self.tools.zoom.clear();
            return;
        }
        for z in &mut self.tools.zoom {
            let target = if next == z.action { 1. } else { 0. };
            if z.to != target {
                z.from = z.value(now);
                z.to = target;
                z.start = now;
            }
        }
        if matches!(next, A::Task(_) | A::TrayItem(_))
            && next != A::TrayItem(REFRESH)
            && !self.tools.zoom.iter().any(|z| z.action == next)
        {
            self.tools.zoom.push(HoverZoom { action: next, from: 0., to: 1., start: now });
        }
        if !self.testing && !self.tools.zoom.is_empty() {
            unsafe {
                SetTimer(self.windows[TOOLS], 2, 16, 0);
            }
        }
    }
    pub(super) fn tool_frame(&mut self) {
        let now = Instant::now();
        self.tools.zoom.retain(|z| z.to > 0. || z.moving(now));
        if self.tools.reveal.last.is_some() {
            self.tools.reveal.step(self.tools.mode == A::DockRunning, now);
            redraw(self.windows[DOCK]);
        }
        if self.tools.reveal.last.is_none() && !self.tools.zoom.iter().any(|z| z.moving(now)) {
            unsafe {
                KillTimer(self.windows[TOOLS], 2);
            }
        }
        redraw(self.windows[TOOLS]);
    }
    fn tool_scale(&self, a: A, amount: f32) -> f32 {
        self.tools.zoom.iter().find(|z| z.action == a).map_or(1., |z| 1. + amount * z.value(Instant::now()))
    }
    // DockRunningGrid.Render uses the anchor monitor and the current Dock scale.
    fn running_grid(&self, area: Rect, dock: Rect) -> RunningGrid {
        let apps = self.running_apps();
        let count = apps.len();
        let factor = self.dock_scale() as f32 / 100.;
        let cell = scale(56, factor);
        let fit = ((scale(area.w(), 1. / self.dpi) - scale(64, factor)) / cell).clamp(1, 9) as usize;
        let rows = count.div_ceil(fit).max(1);
        let columns = count.div_ceil(rows).max(1);
        let top = scale(dock.y - area.y, 1. / self.dpi) + scale(23, factor);
        let visible = ((top - scale(24, factor)) / cell).clamp(1, 4) as usize;
        RunningGrid { apps, columns, rows, visible, cell }
    }
    pub(super) fn running_hover(&mut self, a: Action) {
        if a == A::DockRunning && self.tools.mode == A::None {
            if self.tools.hover.is_none() {
                self.tools.hover = Some(Instant::now());
                if !self.testing {
                    unsafe {
                        SetTimer(self.windows[DOCK], 3, 200, 0);
                    }
                }
            }
        } else if self.tools.hover.take().is_some() && !self.testing {
            unsafe {
                KillTimer(self.windows[DOCK], 3);
            }
        }
    }
    pub(super) fn toggle_tools(&mut self, mode: Action) {
        let same = self.tools.mode == mode;
        self.tools_close();
        if same || !visible(self.windows[DOCK]) || !self.ensure_window(TOOLS) {
            return;
        }
        self.tools.mode = mode;
        self.tools.opened = Some(Instant::now());
        if mode == A::DockRunning {
            let h = self.windows[TOOLS];
            unsafe {
                SetWindowLongW(h, -20, GetWindowLongW(h, -20) | 0x80000);
                self.tools.layered = GetWindowLongW(h, -20) & 0x80000 != 0;
            }
            self.animate_running(true);
        }
        self.place_tools();
        show(self.windows[TOOLS], false);
        if !self.testing {
            unsafe {
                SetTimer(self.windows[TOOLS], 1, 32, 0);
            }
        }
        if mode == A::DockQuick {
            self.quick_open();
        } else if mode == A::DockTray && !self.testing {
            self.tools.session = Some(Session::start(self.windows[PANEL]));
        }
    }
    pub(super) fn tools_close(&mut self) {
        self.running_hover(A::None);
        if self.tools.mode == A::None {
            return;
        }
        if self.tools.mode == A::DockQuick {
            self.quick_close();
        }
        self.end_tool_scroll(true);
        if !self.testing {
            unsafe {
                KillTimer(self.windows[TOOLS], 1);
                KillTimer(self.windows[TOOLS], 2);
            }
        }
        let running = self.tools.mode == A::DockRunning;
        if visible(self.windows[TOOLS]) {
            hide(self.windows[TOOLS]);
        }
        if self.tools.layered {
            let h = self.windows[TOOLS];
            unsafe {
                SetWindowLongW(h, -20, GetWindowLongW(h, -20) & !0x80000);
            }
        }
        let reveal = std::mem::take(&mut self.tools.reveal);
        self.tools = Tools { reveal, ..Default::default() };
        if running {
            self.preview_close();
        }
        if running || self.tools.reveal.last.is_some() {
            self.animate_running(false);
        }
        self.hits[TOOLS].clear();
        self.hover[TOOLS] = A::None;
    }
    pub(super) fn place_tools(&mut self) {
        if self.tools.mode == A::None {
            return;
        }
        if !visible(self.windows[DOCK]) || !self.dock_actions().contains(&self.tools.mode) {
            self.tools_close();
            return;
        }
        let dock = bounds(self.windows[DOCK]);
        let area = self.dock_workarea(self.screen);
        self.tools.bar = None;
        let px = |n| scale(n, self.dpi);
        let center = self.hits[DOCK]
            .iter()
            .find(|(_, a)| *a == self.tools.mode)
            .map_or(dock.right, |(r, _)| dock.x + px(r.x + r.w() / 2));
        if self.tools.mode == A::DockRunning {
            // Task, pin, shortcut-resolution and monitor changes all trigger
            // layout. Avoid re-enumerating monitors and matching every pin
            // against every task on each spring/hover frame.
            self.tools.grid = self.running_grid(area, dock);
            let RunningGrid { ref apps, columns, rows, visible, cell } = self.tools.grid;
            let count = apps.len();
            self.tools.offset = self.tools.offset.min(rows.saturating_sub(visible));
            let factor = self.dock_scale() as f32 / 100.;
            let unit = |n| scale(n, factor);
            let border = if dock_plate::material(self.root.cfg().get("Dock")) == 2 { 3 } else { 2 };
            let w = px(border
                + if count == 0 {
                    unit(183)
                } else {
                    columns as i32 * cell + unit(14 + if rows > visible { 17 } else { 0 })
                });
            let h = px(rows.min(visible) as i32 * cell + unit(2) + border);
            let x = (center + px(self.pitch() / 2 + unit(8)) - w).clamp(area.x, (area.right - w).max(area.x));
            let card = rect(x, (dock.y + px(unit(23 - 18)) - h).max(area.y), w, h);
            self.tools.reveal.anchor = scale(center - x, 1. / self.dpi);
            let radius = px(unit(if rows == 1 { 30 } else { 23 }));
            position(self.windows[TOOLS], card, radius, true);
            if self.tools.layered {
                // The card shrinks inside a fixed transparent popup. A full-size
                // region would clip its upper edge when the anchor is off-centre.
                unsafe {
                    SetWindowRgn(self.windows[TOOLS], 0, 1);
                }
            }
            let glass = self.tools.layered
                && self.shell_ready
                && !self.testing
                && dock_plate::material(self.root.cfg().get("Dock")) == 0;
            self.tools.glass.popup(self.windows[TOOLS], card, radius, glass);
            self.hits[TOOLS].clear();
            redraw(self.windows[TOOLS]);
            return;
        }
        if self.tools.mode == A::DockTray {
            let count = self.tools.names.as_ref().map_or(0, Vec::len);
            self.tools.offset = self.tools.offset.min(count.div_ceil(5).saturating_sub(4));
            let w = px(294);
            let h = px(75 + if count == 0 { 40 } else { count.div_ceil(5).min(4) as i32 * 52 });
            let x = (center - w / 2).clamp(area.x, (area.right - w).max(area.x));
            position(self.windows[TOOLS], rect(x, (dock.y - h - px(8)).max(area.y), w, h), px(22), true);
            return;
        }
        let w = px(330);
        let h = px(380);
        let x = (center - w / 2).clamp(area.x, (area.right - w).max(area.x));
        position(self.windows[TOOLS], rect(x, (dock.y - h - px(8)).max(area.y), w, h), px(16), true);
    }
    pub(super) fn tools_tick(&mut self) {
        if self.tools.mode == A::None {
            if self.tools.hover.is_some_and(|start| start.elapsed() >= Duration::from_millis(200)) {
                self.running_hover(A::None);
                if self.hover[DOCK] == A::DockRunning
                    && self.drag.is_none()
                    && (self.testing || bounds(self.windows[DOCK]).inside(cursor()))
                {
                    self.toggle_tools(A::DockRunning);
                }
            }
            return;
        }
        if self.hover[TOOLS] != A::None && !self.testing && !bounds(self.windows[TOOLS]).inside(cursor()) {
            self.tool_hover(A::None);
            self.hover[TOOLS] = A::None;
            redraw(self.windows[TOOLS]);
        }
        if !self.testing {
            let outside = unsafe { GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 };
            let p = cursor();
            if self.tools.mode == A::DockRunning {
                let inside = bounds(self.windows[TOOLS]).inside(p)
                    || bounds(self.windows[DOCK]).inside(p)
                    || (visible(self.windows[PREVIEW]) && bounds(self.windows[PREVIEW]).inside(p));
                if inside || unsafe { GetCapture() == self.windows[TOOLS] } {
                    self.tools.leave = None;
                } else if self.tools.leave.get_or_insert_with(Instant::now).elapsed()
                    >= Duration::from_millis(170)
                {
                    self.tools_close();
                    return;
                }
            }
            if unsafe { GetAsyncKeyState(27) < 0 }
                || outside
                    && unsafe { GetCapture() != self.windows[TOOLS] }
                    && !bounds(self.windows[TOOLS]).inside(p)
                    && !bounds(self.windows[DOCK]).inside(p)
            {
                self.tools_close();
                return;
            }
        }
        if self.tools.mode == A::DockQuick {
            self.quick_tick();
            return;
        }
        if self.tools.mode == A::DockRunning {
            return;
        }
        if self.tools.names.is_none() {
            if let Some(session) = &self.tools.session {
                let slow = self.tools.opened.is_some_and(|t| t.elapsed() > Duration::from_secs(4));
                self.tools.names = match session.read.try_recv() {
                    Ok(names) => Some(names),
                    Err(mpsc::TryRecvError::Empty) if !slow => None,
                    _ => Some(vec![]),
                };
                if self.tools.names.is_some() {
                    self.place_tools();
                    redraw(self.windows[TOOLS]);
                }
            }
        }
    }
    fn draw_tool_bar(&mut self, c: &Canvas, hits: &mut Hits, track: Rect, rows: usize, page: usize) {
        if rows <= page || track.h() < 2 {
            self.tools.bar = None;
            return;
        }
        let limit = rows - page;
        let min = if self.tools.mode == A::DockTray { 18 } else { 12 };
        let height = (track.h() * page as i32 / rows as i32).max(min).min(track.h() - 1);
        let top = ((track.h() - height) as usize * self.tools.offset + limit / 2) / limit;
        let thumb = rect(track.x, track.y + top as i32, track.w(), height);
        let held = matches!(self.drag, Some((TOOLS, A::Rail, _)));
        let active = held || self.hover[TOOLS] == A::Rail;
        let w = if active { track.w() / 2 } else { (track.w() * 4 + 7) / 14 }.max(2);
        let mark = rect(thumb.x + (thumb.w() - w) / 2, thumb.y, w, thumb.h());
        if active {
            c.tint(rect(mark.x, track.y, w, track.h()), w / 2, 0x10233e, 85);
        }
        c.fill(mark, w / 2, if held { 0x84e9c2 } else if active { 0xecf5ff } else { 0x98aecc });
        self.tools.bar = Some(ScrollBar { track, thumb, page, limit });
        hits.push((track, A::Rail));
    }
    fn end_tool_scroll(&mut self, release: bool) {
        if matches!(self.drag, Some((TOOLS, A::Rail, _))) {
            self.drag = None;
            if release && !self.testing && unsafe { GetCapture() } == self.windows[TOOLS] {
                unsafe {
                    ReleaseCapture();
                }
            }
            redraw(self.windows[TOOLS]);
        }
    }
    pub(super) fn tools_pointer(&mut self, m: &Msg, p: Point) -> bool {
        if self.tools.mode == A::DockQuick {
            return self.quick_pointer(m, p);
        }
        let grab = self.drag.filter(|&(i, a, _)| i == TOOLS && a == A::Rail);
        if grab.is_some() && matches!(m.id, 0x215 | 0x1f) {
            self.end_tool_scroll(m.id != 0x215);
            return true;
        }
        let Some(bar) = self.tools.bar else {
            if grab.is_some() && m.id == 0x202 {
                self.end_tool_scroll(true);
                return true;
            }
            return m.id == 0x20a;
        };
        let current = self.tools.offset;
        let next = match m.id {
            0x201 if bar.track.inside(p) => {
                if bar.thumb.inside(p) {
                    let origin = Point { x: current as i32, y: p.y };
                    self.drag = Some((TOOLS, A::Rail, origin));
                    if !self.testing {
                        unsafe {
                            SetCapture(m.hwnd);
                        }
                    }
                    redraw(m.hwnd);
                    return true;
                }
                if p.y < bar.thumb.y {
                    current.saturating_sub(bar.page)
                } else {
                    current + bar.page
                }
            }
            0x200 | 0x202 => {
                let Some((_, _, origin)) = grab else { return false };
                if m.id == 0x202 {
                    self.end_tool_scroll(true);
                    self.hover[TOOLS] = self.hit(TOOLS, p);
                }
                // Measure displacement from the original row, so a click
                // without movement preserves the exact index on long lists.
                let travel = i64::from(bar.track.h() - bar.thumb.h());
                let delta = (i64::from(p.y - origin.y) * bar.limit as i64 + travel / 2).div_euclid(travel);
                (i64::from(origin.x) + delta).max(0) as usize
            }
            0x20a if grab.is_some() => return true,
            0x20a => current.saturating_add_signed(-((m.w >> 16) as i16).signum() as isize),
            _ => return false,
        }
        .min(bar.limit);
        if next != current {
            self.preview_close();
            self.tools.offset = next;
            self.tools.zoom.clear();
            self.hover[TOOLS] = A::None;
            // Suppress stale icon actions until the next WM_PAINT.
            self.hits[TOOLS].retain(|(_, a)| {
                !matches!(a, A::Task(_)) && !matches!(a, A::TrayItem(i) if *i != REFRESH)
            });
            redraw(self.windows[TOOLS]);
        }
        true
    }
    pub(super) fn tray_item(&mut self, id: usize) {
        if self.tools.mode != A::DockTray {
            return;
        }
        if id == REFRESH {
            if !self.testing {
                self.tools.session = Some(Session::start(self.windows[PANEL]));
                self.tools.opened = Some(Instant::now());
                self.tools.names = None;
                self.tools.offset = 0;
                self.tools.zoom.clear();
                self.hits[TOOLS].clear();
                self.place_tools();
                redraw(self.windows[TOOLS]);
            }
            return;
        }
        if id == usize::MAX {
            if !self.testing {
                self.worker.launch("ms-settings:taskbar".into());
            }
        } else if let Some(session) = &self.tools.session {
            let _ = session.select.send(id);
        }
        self.tools_close();
    }
    pub(super) fn tools_view(&mut self, c: &Canvas, hits: &mut Hits) {
        if self.tools.mode == A::DockRunning {
            let RunningGrid { ref apps, columns: cols, rows, visible, cell } = self.tools.grid;
            let material = dock_plate::material(self.root.cfg().get("Dock"));
            let s = self.dock_scale() as f32 / 100.;
            let card = self.tools.reveal.card(c.w, c.h, material == 0);
            let zoom = card.w() as f32 / c.w.max(1) as f32;
            let transform = |b: Rect| {
                let b = b.scaled(zoom);
                rect(card.x + b.x, card.y + b.y, b.w(), b.h())
            };
            let radius = scale(if rows == 1 { 30 } else { 23 }, s * zoom);
            if self.tools.layered {
                if material != 0 && self.tools.reveal.last.is_some() {
                    let t = self.tools.opened.map_or(1., |t| t.elapsed().as_secs_f32() / 0.15);
                    c.layer_opacity((t.min(1.) * 255.) as u8);
                }
            } else {
                c.background(None, 0x192638);
            }
            let finish = if material == 0 && !self.tools.glass.ready() { 1 } else { material };
            dock_plate::card(c, card, finish, radius);
            let left = (c.w - cols as i32 * cell - if rows > visible { scale(17, s) } else { 0 }) / 2;
            let top = (c.h - rows.min(visible) as i32 * cell) / 2;
            if apps.is_empty() {
                c.center(card, "暂无其他运行中的软件", scale(13, s * zoom), 0xffffff);
            }
            for (k, &id) in apps.iter().skip(self.tools.offset * cols).take(cols * visible).enumerate() {
                let r = rect(left + (k % cols) as i32 * cell, top + (k / cols) as i32 * cell, cell, cell);
                let a = A::Task(id);
                let Some(task) = self.tasks.get(id) else { continue };
                let path = &task.path;
                let size = scale(40, s * self.tool_scale(a, 0.20));
                let tile = rect(r.x + (cell - size) / 2, r.y + (cell - size) / 2, size, size);
                let entry = self.effects.icon(self.root.apps(), path);
                surfaces::dock_icon(c, &mut self.worker, transform(tile), path, entry);
                if !self.on_bar() && self.task_unread(id) {
                    c.fill(transform(rect(tile.right - 7, tile.y, 9, 9)), 5, 0xff605f);
                }
                hits.push((transform(r), a));
            }
            let track = rect(c.w - scale(22, s), top, scale(14, s), c.h - 2 * top);
            self.draw_tool_bar(c, hits, transform(track), rows, visible);
            return;
        }
        if self.tools.mode == A::DockQuick {
            self.quick_view(c, hits);
            return;
        }
        c.background(None, 0x192638);
        let list = self.tools.names.as_deref().unwrap_or_default();
        let label = |s: &str| s.lines().next().unwrap_or("").trim().to_owned();
        let title = if let A::TrayItem(i) = self.hover[TOOLS] { list.get(i).map(|s| label(s)) } else { None };
        let caption = title.as_deref().filter(|s| !s.is_empty()).unwrap_or("系统托盘");
        let cw = c.text_width(caption, 14).min(155);
        c.text(rect(22, 13, cw + 1, 30), caption, 14, 0xf6faff);
        if self.tools.names.is_some() {
            c.text(rect(31 + cw, 13, 216 - 31 - cw, 30), &list.len().to_string(), 12, 0xaac7eb);
        }
        for (x, a, g, n) in [(217, A::TrayItem(REFRESH), 0xe72c, 14), (247, A::Page(3), 0xe713, 16)] {
            let b = rect(x, 13, 30, 30);
            if self.hover[TOOLS] == a {
                c.tint(b, 12, 0xcfeaff, 48);
            }
            c.glyph(b, g, n, 0xeaf4ff);
            hits.push((b, a));
        }
        c.tint(rect(21, 51, 252, 1), 0, 0xd3e5ff, 37);
        if list.is_empty() {
            c.center(
                rect(17, 60, 260, 40),
                if self.tools.names.is_some() { "暂无托盘应用" } else { "正在读取托盘图标…" },
                12,
                0xf6faff,
            );
        }
        for (slot, (i, s)) in list.iter().enumerate().skip(self.tools.offset * 5).take(20).enumerate() {
            let b = rect(19 + slot as i32 % 5 * 52, 61 + slot as i32 / 5 * 52, 48, 48);
            let a = A::TrayItem(i);
            if self.hover[TOOLS] == a {
                c.tint(b, 12, 0xcfeaff, 48);
                c.outline(b.inset(1), 12, 1, 0xe3f2ff, 64);
            }
            let zoom = self.tool_scale(a, 0.13);
            let text = s.lines().next().unwrap_or("").trim();
            let text = if text.is_empty() { "托盘应用" } else { text };
            let path = self.tasks.iter().map(|t| &t.path).find(|path| {
                Path::new(path)
                    .file_stem()
                    .and_then(|f| f.to_str())
                    .is_some_and(|f| f.eq_ignore_ascii_case(text))
            });
            let art = b.inset(24 - scale(if path.is_some() { 14 } else { 15 }, zoom));
            if let Some(path) = path {
                surfaces::icon(c, &mut self.worker, art, path, None);
            } else {
                c.fill(art, scale(9, zoom), 0x436291);
                c.center(
                    art,
                    text.chars().next().unwrap().encode_utf8(&mut [0; 4]),
                    scale(15, zoom),
                    0xffffff,
                );
            }
            hits.push((b, a));
        }
        self.draw_tool_bar(c, hits, rect(277, 59, 14, 208), list.len().div_ceil(5), 4);
    }
    #[cfg(native_test)]
    fn check_tool_bar(&mut self) {
        assert!(self.testing && self.tools_need_icons() && self.tools.offset == 0);
        let bar = self.tools.bar.unwrap();
        let x = bar.track.x + bar.track.w() / 2;
        let send = |app: &mut App, id, y| {
            app.dispatch(Msg {
                hwnd: app.windows[TOOLS],
                id,
                l: (scale(x, app.dpi) | (scale(y, app.dpi) << 16)) as H,
                ..Msg::default()
            });
        };
        let start = bar.thumb.y + 3;
        send(self, 0x201, start);
        assert!(matches!(self.drag, Some((TOOLS, A::Rail, _))));
        send(self, 0x200, bar.track.bottom + 24);
        assert_eq!(self.tools.offset, bar.limit);
        self.paint(TOOLS);
        send(self, 0x202, bar.track.bottom + 24);
        assert!(self.drag.is_none());
        let bottom = self.tools.bar.unwrap();
        assert_eq!(bottom.thumb.bottom, bar.track.bottom);
        send(self, 0x201, bottom.thumb.y + 2);
        send(self, 0x215, bottom.thumb.y + 2);
        assert!(self.drag.is_none());
        assert_eq!(self.tools.offset, bar.limit);
        send(self, 0x201, start);
        send(self, 0x202, start);
        assert_eq!(self.tools.offset, bar.limit.saturating_sub(bar.page));
        self.paint(TOOLS);
        let grab = self.tools.bar.unwrap().thumb.y + 2;
        send(self, 0x201, grab);
        send(self, 0x202, bar.track.y - 24);
        assert_eq!(self.tools.offset, 0);
        assert!(self.drag.is_none());
        self.hover[TOOLS] = A::None;
        self.paint(TOOLS);
    }
    #[cfg(native_test)]
    pub(super) fn tray_check(&mut self, base: &Path) {
        assert!(self.testing);
        assert!(app_button("SystemTray.NotifyIconView", "", "工具", false));
        assert!(!app_button("SystemTray.ChevronIconView", "SystemTrayIcon", "更多", true));
        assert!(!app_button("SystemTray.OmniButton", "SystemTrayIcon", "音量", true));
        self.paint(DOCK);
        assert!(self.hits[DOCK].iter().any(|(_, a)| *a == A::DockTray));
        self.action(DOCK, A::DockTray);
        assert!(self.tools.session.is_none());
        self.tools.names = Some((1..=27).map(|n| format!("运行软件 {n}")).collect());
        self.place_tools();
        self.paint(TOOLS);
        assert_eq!(
            self.hits[TOOLS].iter().filter(|(_, a)| matches!(a,A::TrayItem(id) if *id!=REFRESH)).count(),
            20
        );
        self.check_tool_bar();
        let start = Instant::now();
        let zoom = HoverZoom { action: A::Task(0), from: 0., to: 1., start };
        assert_eq!(zoom.value(start + Duration::from_millis(65)), 0.75);
        assert_eq!(zoom.value(start + Duration::from_millis(130)), 1.);
        self.tools_pointer(&Msg { id: 0x20a, w: 120usize << 16, ..Msg::default() }, Point::default());
        assert_eq!(self.tools.offset, 0);
        self.tools_pointer(&Msg { id: 0x20a, w: 0xff88usize << 16, ..Msg::default() }, Point::default());
        assert_eq!(self.tools.offset, 1);
        check::capture(self, base, TOOLS, "dock-tray");
        self.tools.names.as_mut().unwrap().truncate(2);
        self.place_tools();
        self.paint(TOOLS);
        assert_eq!(self.tools.offset, 0);
        assert!(self.tools.bar.is_none());
        self.action(DOCK, A::DockTray);
        assert!(!visible(self.windows[TOOLS]));
    }
    #[cfg(native_test)]
    pub(super) fn check_reveal(&mut self, base: &Path) {
        let now = Instant::now();
        let mut reveal = Reveal::default();
        reveal.anchor = 180;
        reveal.target(true, false, now);
        assert_eq!(reveal.card(200, 100, true), rect(0, 0, 200, 100));
        assert_eq!(reveal.card(200, 100, false), rect(79, 44, 112, 56));
        reveal.step(true, now + Duration::from_millis(48));
        assert!(reveal.ratio() > 0. && reveal.ratio() < 1.);
        let partial = reveal.card(200, 100, false);
        assert_eq!(partial.bottom, 100);
        assert!((partial.x + scale(180, partial.w() as f32 / 200.) - 180).abs() <= 1);
        let previous = std::mem::replace(&mut self.tools.reveal, reveal);
        let opened = self.tools.opened.replace(Instant::now() - Duration::from_millis(48));
        crate::app::check::capture(self, base, DOCK, "dock-running-rise");
        crate::app::check::capture(self, base, TOOLS, "dock-running-reveal");
        self.tools.opened = opened;
        let mut reveal = std::mem::replace(&mut self.tools.reveal, previous);
        reveal.target(false, false, now + Duration::from_millis(48));
        reveal.step(false, now + Duration::from_secs(1));
        assert_eq!(reveal.ratio(), 0.);
        assert!(reveal.last.is_none());
        let count = self.tasks.len();
        self.tasks.extend((0..96).map(|n| Task { path: format!("pid:scroll-{n}"), windows: vec![] }));
        self.place_tools();
        self.paint(TOOLS);
        self.check_tool_bar();
        self.tasks.truncate(count);
        self.place_tools();
        self.paint(TOOLS);
        assert!(self.tools.bar.is_none());
        assert_eq!(self.tools.grid.apps, [0]);
    }
}
