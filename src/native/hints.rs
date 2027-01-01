//! Only the hovered control needs a tool, even in a very large library.
//! Relay the real mouse messages so Windows owns the delay, placement and dismissal.
use super::*;
#[repr(C)]
#[derive(Default)]
struct Tool {
    size: u32,
    flags: u32,
    owner: H,
    id: usize,
    bounds: Rect,
    instance: H,
    text: H,
    data: H,
}
// TTTOOLINFOW_V2_SIZE ends at lParam. Non-themed comctl32 rejects
// the larger v6 layout including lpReserved.
extern "system" {
    fn InitCommonControlsEx(classes: *const u32) -> i32;
}
const ADD: u32 = 0x432;
const REMOVE: u32 = 0x433;
const RELAY: u32 = 0x407;
const MAX_WIDTH: u32 = 0x418;
#[derive(Default)]
pub(super) struct Hints {
    window: H,
    active: Option<(H, Action, Rect)>,
    text: Vec<u16>,
}
fn caption(app: &App, i: usize, a: Action) -> Option<&str> {
    Some(match (i, a) {
        (ENTRY, A::None) => app.entry_note()?,
        (PANEL, A::Close) => "最小化到系统托盘",
        (PANEL, A::Settings) => "设置（F5）",
        (PANEL, A::Find) => "搜索软件（Ctrl + F）",
        (PANEL, A::Turn(n)) if n < 0 => "上一页（Page Up）",
        (PANEL, A::Turn(_)) => "下一页（Page Down）",
        (PANEL, A::Clear) => "清除搜索",
        (PANEL, A::Collect(_)) => "收纳此软件",
        (PANEL | PREFS, A::Entry(n)) => {
            let rows = app.root.apps();
            let item = rows.get(n).or_else(|| app.index.items.get(n.checked_sub(rows.len())?))?;
            let path = item.text("Target");
            let prefix = r"shell:AppsFolder\";
            if path.get(..prefix.len()).is_some_and(|p| p.eq_ignore_ascii_case(prefix)) {
                "开始菜单"
            } else {
                path
            }
        }
        (PREFS, A::Save) => "保存本次调整的设置",
        (PREFS, A::Close) => "关闭并撤销未保存的设置预览",
        (PREFS, A::EditSoftware) => "修改名称、图标与分组",
        (PREFS, A::Add) => "选择软件，或从资源管理器拖入软件管理页",
        (PREFS, A::Toggle("HideIsland")) => "拖动时间或空白处可贴边，右键可复原位置",
        (PREFS, A::Toggle("HideDock")) => "在桌面显示 Dock",
        (PREFS, A::Toggle("HideOpenApps")) => {
            "点击或悬停在最右侧的叠窗图标上，展开未固定的运行软件。点击图标或外部收起。"
        }
        (PREFS, A::DockEditor(9)) => "在 Dock 显示 Wi-Fi、蓝牙、亮度和音量等快捷控制",
        (PREFS, A::DockEditor(10)) => "在 Dock 显示托盘入口，点击上箭头查看托盘程序",
        (PREFS, A::BarItem(64)) => "电池电量 · 仅在设备有电池时显示",
        (PREFS, A::Widget(0)) => "输入城市名，例如杭州",
        (PREFS, A::CaptureShortcut) => "点选后按下新的快捷键组合",
        (DOCK | PREFS, A::DockTray) => "系统托盘",
        (DOCK | PREFS, A::DockQuick) => "快捷设置",
        (DOCK | PREFS, A::DockRunning) => "运行中的软件",
        (TOOLS, A::Page(3)) => "Dock 设置",
        (TOOLS, A::TrayItem(n)) => app.tray_hint(n)?,
        (TOOLS, A::Task(n)) => Path::new(&app.tasks.get(n)?.path).file_stem()?.to_str()?,
        (DOCK, A::Pin(n)) => {
            let path = app.root.pins().get(n)?.string();
            app.root
                .apps()
                .iter()
                .find(|item| item.text("Target") == path)
                .map(|item| item.text("Name"))
                .filter(|name| !name.is_empty())
                .or_else(|| Path::new(path).file_stem()?.to_str())
                .unwrap_or(path)
        }
        (ISLAND, A::Phone(0)) => "手机投屏",
        (ISLAND, A::Media(0 | 1)) => "打开播放器",
        (ISLAND, A::Media(2)) => "上一首",
        (ISLAND, A::Media(3)) => "播放",
        (ISLAND, A::Media(4)) => "下一首",
        (ISLAND, A::Inbox(id)) if inbox::system_bell(id) => "打开 Windows 通知中心",
        (ISLAND, A::DownloadUpdate) => "在后台下载，校验完成后提醒你安装",
        (ISLAND, A::NewTodo) => "输入待办，按回车添加",
        (BAR, A::Widget(0)) => "天气",
        (BAR, A::Widget(1)) => app.top_headline(),
        _ => return None,
    })
}
impl Hints {
    fn clear(&mut self) {
        if let Some((owner, _, _)) = self.active.take() {
            let mut tool = Tool { size: std::mem::size_of::<Tool>() as u32, owner, id: 1, ..Tool::default() };
            unsafe {
                SendMessageW(self.window, REMOVE, 0, &mut tool as *mut _ as H);
            }
            self.text.clear();
        }
    }
    fn bind(&mut self, owner: H, action: Action, bounds: Rect, label: &str, dpi: f32, dock: bool) {
        self.clear();
        if label.is_empty() {
            return;
        }
        if self.window == 0 {
            self.window = unsafe {
                if InitCommonControlsEx([8, 4].as_ptr()) == 0 {
                    return;
                }
                CreateWindowExW(
                    0x08000008,
                    wide("tooltips_class32").as_ptr(),
                    std::ptr::null(),
                    0x80000003,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    GetModuleHandleW(std::ptr::null()),
                    0,
                )
            };
            if self.window == 0 {
                return;
            }
        }
        self.text.extend(label.encode_utf16().take(2048));
        self.text.push(0);
        let mut tool = Tool {
            size: std::mem::size_of::<Tool>() as u32,
            flags: 0x100,
            owner,
            id: 1,
            bounds,
            text: self.text.as_mut_ptr() as H,
            ..Tool::default()
        };
        unsafe {
            let delay = match action {
                _ if dock => 120,
                A::TrayItem(_) => 450,
                A::Task(_) => 300,
                _ => 500,
            };
            SendMessageW(self.window, 0x403, 3, delay);
            SendMessageW(self.window, 0x403, 1, if dock { 250 } else { delay / 5 });
            SendMessageW(self.window, 0x403, 2, if dock { 32767 } else { delay * 10 });
            SendMessageW(self.window, MAX_WIDTH, 0, scale(if dock { 260 } else { 440 }, dpi) as H);
            if SendMessageW(self.window, ADD, 0, &mut tool as *mut _ as H) != 0 {
                self.active = Some((owner, action, bounds));
            } else {
                self.text.clear();
            }
        }
    }
    pub(super) fn relay(&mut self, app: &App, msg: &Msg) {
        if msg.id != 0x200 || app.drag.is_some() || msg.w & 19 != 0 {
            if self.active.is_some()
                && (matches!(msg.id, 0x100 | 0x104 | 0x200..=0x20e | 0x215)
                    || msg.id == 0x2a3 && self.active.is_some_and(|v| v.0 == msg.hwnd))
            {
                self.clear();
            }
            return;
        }
        let Some(i) = app.windows.iter().position(|&h| h != 0 && h == msg.hwnd) else {
            self.clear();
            return;
        };
        let p = Point {
            x: scale(msg.l as i16 as i32, 1. / app.dpi),
            y: scale((msg.l >> 16) as i16 as i32, 1. / app.dpi),
        };
        if i == DOCK && app.running_layer() {
            self.clear();
            return;
        }
        let Some(&(b, a)) = app.hits[i].iter().rev().find(|(b, _)| b.inside(p)) else {
            self.clear();
            return;
        };
        let b = b.scaled(app.dpi);
        if self.active != Some((msg.hwnd, a, b)) {
            let Some(label) = caption(app, i, a) else {
                self.clear();
                return;
            };
            self.bind(msg.hwnd, a, b, label, app.dpi, i == DOCK);
        }
        if self.active.is_some() {
            unsafe {
                SendMessageW(self.window, RELAY, 0, msg as *const _ as H);
            }
        }
    }
}
impl Drop for Hints {
    fn drop(&mut self) {
        self.clear();
        if self.window != 0 {
            unsafe {
                DestroyWindow(self.window);
            }
        }
    }
}
#[cfg(native_test)]
pub(super) fn check(app: &App) {
    assert!(app.testing);
    let mut hints = Hints::default();
    assert_eq!(hints.window, 0);
    for (i, a) in [
        (PANEL, A::Settings),
        (PANEL, A::Turn(-1)),
        (PANEL, A::Entry(0)),
        (PREFS, A::Save),
        (ISLAND, A::DownloadUpdate),
    ] {
        let label = caption(app, i, a).unwrap();
        hints.bind(app.windows[i], a, rect(0, 0, 40, 30), label, app.dpi, i == DOCK);
        assert_ne!(hints.window, 0);
        assert_eq!(unsafe { SendMessageW(hints.window, 0x40d, 0, 0) }, 1, "hint {a:?}");
        assert_eq!(string(&hints.text), label);
    }
    hints.relay(app, &Msg { hwnd: app.windows[ISLAND], id: 0x2a3, ..Msg::default() });
    assert!(hints.active.is_none());
    assert_eq!(unsafe { SendMessageW(hints.window, 0x40d, 0, 0) }, 0);
}
