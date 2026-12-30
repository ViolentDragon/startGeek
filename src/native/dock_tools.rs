//! Dock flyout. Explorer accessibility objects never cross the worker apartment.
//! Only enumerate existing shell providers. Never expand the Windows overflow UI.
use super::*;
use crate::com::*;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use std::time::Duration;
extern "system" {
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
#[derive(Default)]
pub(super) struct Tools {
    mode: Action,
    session: Option<Session>,
    names: Option<Vec<String>>,
    offset: usize,
    opened: Option<Instant>,
    hover: Option<Instant>,
    leave: Option<Instant>,
}
impl App {
    // DockRunningGrid.Render uses the anchor monitor and the current Dock scale.
    fn running_grid(&self, count: usize) -> (usize, usize, usize, i32) {
        let area = self.dock_workarea(self.screen);
        let dock = bounds(self.windows[DOCK]);
        let cell = scale(56, self.dock_scale() as f32 / 100.);
        let fit = ((scale(area.w(), 1. / self.dpi) - scale(64, self.dock_scale() as f32 / 100.)) / cell)
            .clamp(1, 9) as usize;
        let rows = count.div_ceil(fit).max(1);
        let columns = count.div_ceil(rows).max(1);
        let visible = ((scale(dock.y - area.y, 1. / self.dpi) - 24) / cell).clamp(1, 4) as usize;
        (columns, rows, visible, cell)
    }
    pub(super) fn running_hover(&mut self, a: Action) {
        if a == A::DockRunning && self.tools.mode == A::None {
            self.tools.hover = Some(Instant::now());
        } else {
            self.tools.hover = None;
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
        self.tools.hover = None;
        if self.tools.mode == A::None {
            return;
        }
        if self.tools.mode == A::DockQuick {
            self.quick_close();
        }
        if !self.testing {
            unsafe {
                KillTimer(self.windows[TOOLS], 1);
            }
        }
        self.tools = Tools::default();
        self.hits[TOOLS].clear();
        self.hover[TOOLS] = A::None;
        hide(self.windows[TOOLS]);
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
        let px = |n| scale(n, self.dpi);
        let center = self.hits[DOCK]
            .iter()
            .find(|(_, a)| *a == self.tools.mode)
            .map_or(dock.right, |(r, _)| dock.x + px(r.x + r.w() / 2));
        if self.tools.mode == A::DockRunning {
            let count = self.running_apps().len();
            let (columns, rows, visible, cell) = self.running_grid(count);
            self.tools.offset = self.tools.offset.min(rows.saturating_sub(visible));
            let w = px(if count == 0 {
                218
            } else {
                columns as i32 * cell + 22 + if rows > visible { 17 } else { 0 }
            });
            let h = px(rows.min(visible) as i32 * cell + 18);
            let x = (center + px(self.pitch() / 2 + 10) - w).clamp(area.x, (area.right - w).max(area.x));
            position(
                self.windows[TOOLS],
                rect(x, (dock.y - h + px(12)).max(area.y), w, h),
                px(if rows == 1 { 30 } else { 23 }),
                true,
            );
            self.hits[TOOLS].clear();
            redraw(self.windows[TOOLS]);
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
                self.tools.hover = None;
                if self.hover[DOCK] == A::DockRunning
                    && self.drag.is_none()
                    && (self.testing || bounds(self.windows[DOCK]).inside(cursor()))
                {
                    self.toggle_tools(A::DockRunning);
                }
            }
            return;
        }
        if !self.testing {
            let outside = unsafe { GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 };
            let p = cursor();
            if self.tools.mode == A::DockRunning {
                let inside = bounds(self.windows[TOOLS]).inside(p)
                    || bounds(self.windows[DOCK]).inside(p)
                    || (visible(self.windows[PREVIEW]) && bounds(self.windows[PREVIEW]).inside(p));
                if inside {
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
                    redraw(self.windows[TOOLS]);
                }
            }
        }
    }
    pub(super) fn tools_pointer(&mut self, m: &Msg, p: Point) -> bool {
        if self.tools.mode == A::DockQuick {
            return self.quick_pointer(m, p);
        }
        if m.id != 0x20a {
            return false;
        }
        if self.tools.mode == A::DockRunning {
            let (_, rows, visible, _) = self.running_grid(self.running_apps().len());
            self.tools.offset = self
                .tools
                .offset
                .saturating_add_signed(if (m.w >> 16) as i16 > 0 { -1 } else { 1 })
                .min(rows.saturating_sub(visible));
            redraw(self.windows[TOOLS]);
            return true;
        }
        let count = self.tools.names.as_ref().map_or(0, Vec::len);
        self.tools.offset = self
            .tools
            .offset
            .saturating_add_signed(if (m.w >> 16) as i16 > 0 { -1 } else { 1 })
            .min(count.saturating_sub(7));
        redraw(self.windows[TOOLS]);
        true
    }
    pub(super) fn tray_item(&mut self, id: usize) {
        if self.tools.mode != A::DockTray {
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
            c.background(None, 0x192638);
            let apps = self.running_apps();
            let (cols, rows, visible, cell) = self.running_grid(apps.len());
            if apps.is_empty() {
                c.center(rect(0, 0, c.w, c.h), "暂无其他运行中的软件", 14, 0xffffff);
            }
            for (k, &id) in apps.iter().skip(self.tools.offset * cols).take(cols * visible).enumerate() {
                let r = rect(11 + (k % cols) as i32 * cell, 9 + (k / cols) as i32 * cell, cell, cell);
                let a = A::Task(id);
                if self.hover[TOOLS] == a {
                    c.fill(r, 12, 0x425b82);
                }
                let path = &self.tasks[id].path;
                let tile = r.inset(scale(8, self.dock_scale() as f32 / 100.));
                let entry = self.effects.icon(self.root.apps(), path);
                surfaces::icon(c, &mut self.worker, tile, path, entry);
                if !self.on_bar() && self.task_unread(id) {
                    c.fill(rect(tile.right - 7, tile.y, 9, 9), 5, 0xff605f);
                }
                hits.push((r, a));
            }
            if rows > visible {
                let h = ((c.h - 18) * visible as i32 / rows as i32).max(12);
                let y = (c.h - 18 - h) * self.tools.offset as i32 / (rows - visible) as i32;
                c.fill(rect(c.w - 11, y + 9, 4, h), 2, 0x98aecc);
            }
            return;
        }
        if self.tools.mode == A::DockQuick {
            self.quick_view(c, hits);
            return;
        }
        c.background(None, 0x192638);
        c.bold(rect(19, 9, 235, 36), "系统托盘", 16, 0xffffff);
        c.glyph(rect(282, 9, 33, 36), 0xe711, 13, 0xeaf1ff);
        hits.push((rect(282, 9, 33, 36), A::Close));
        if let Some(list) = &self.tools.names {
            if list.is_empty() {
                c.center(rect(15, 140, 300, 40), "当前没有可访问的托盘图标", 14, 0xb9cbe4);
            }
            for (row, (i, s)) in list.iter().enumerate().skip(self.tools.offset).take(7).enumerate() {
                let b = rect(13, 48 + row as i32 * 40, 303, 37);
                let a = A::TrayItem(i);
                c.fill(b, 9, if self.hover[TOOLS] == a { 0x476487 } else { 0x293d56 });
                let label = s.lines().next().unwrap_or("");
                c.fill(rect(21, b.y + 6, 25, 25), 7, 0x406397);
                c.center(rect(21, b.y + 6, 25, 25), &label.chars().take(1).collect::<String>(), 13, 0xffffff);
                c.text(rect(56, b.y, 244, 37), label, 14, 0xf3f6fc);
                hits.push((b, a));
            }
            if list.len() > 7 {
                let y = self.tools.offset * 244 / (list.len() - 7);
                c.fill(rect(320, 48 + y as i32, 3, 34), 2, 0x98aecc);
            }
        } else {
            c.center(rect(15, 140, 300, 40), "正在读取托盘图标…", 14, 0xb9cbe4);
        }
        for (x, w, title, a) in [
            (14, 94, "打开启格", A::Panel),
            (109, 102, "Dock 设置", A::Page(3)),
            (212, 104, "任务栏设置", A::TrayItem(usize::MAX)),
        ] {
            let r = rect(x, 335, w, 34);
            c.center(r, title, 13, 0x9fc7ff);
            hits.push((r, a));
        }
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
        self.tools.names = Some((1..=12).map(|n| format!("运行软件 {n}")).collect());
        self.paint(TOOLS);
        self.tools_pointer(&Msg { id: 0x20a, w: 120usize << 16, ..Msg::default() }, Point::default());
        assert_eq!(self.tools.offset, 0);
        self.tools_pointer(&Msg { id: 0x20a, w: 0xff88usize << 16, ..Msg::default() }, Point::default());
        assert_eq!(self.tools.offset, 1);
        check::capture(self, base, TOOLS, "dock-tray");
        self.action(DOCK, A::DockTray);
        assert!(!visible(self.windows[TOOLS]));
    }
}
