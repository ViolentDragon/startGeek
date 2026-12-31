//! TopBarMenus.cs. Only a menu selection from the real bar can dispatch
//! a command. The test harness uses the same rows without opening a menu.
use super::*;

#[derive(Clone, Copy, Debug, PartialEq)]
enum Link {
    Page(&'static str),
    File(&'static str),
    Feed(i32),
    Diagnostic(&'static str),
    Input,
    Explorer,
    Search,
    Terminal(bool),
    Run,
    Desktop,
    Power,
    SignOut,
    Sleep,
    Shutdown,
    Restart,
    Separator,
}
use Link::*;
type Row = (&'static str, Link);
const TASKS: Row = ("任务管理器", File("Taskmgr.exe"));
const TASKBAR: Row = ("任务栏设置", Page("ms-settings:taskbar"));
const POWER_MENU: &[Row] = &[("注销", SignOut), ("睡眠", Sleep), ("关机", Shutdown), ("重启", Restart)];
const QUICK: &[Row] = &[
    ("安装的应用", Page("ms-settings:appsfeatures")),
    ("电源选项", Page("ms-settings:powersleep")),
    ("事件查看器", File("eventvwr.msc")),
    ("系统", Page("ms-settings:about")),
    ("设备管理器", File("devmgmt.msc")),
    ("网络连接", Page("ms-settings:network-status")),
    ("磁盘管理", File("diskmgmt.msc")),
    ("计算机管理", File("compmgmt.msc")),
    ("终端", Terminal(false)),
    ("终端（管理员）", Terminal(true)),
    ("", Separator),
    TASKS,
    ("设置", Page("ms-settings:")),
    ("文件资源管理器", Explorer),
    ("搜索", Search),
    ("运行", Run),
    ("", Separator),
    ("关机或注销", Link::Power),
    ("桌面", Desktop),
];

fn rows(action: Action) -> &'static [Row] {
    match action {
        A::Panel => QUICK,
        A::Widget(2) | A::Indicator(CLOCK) => &[
            ("调整日期和时间", Page("ms-settings:dateandtime")),
            ("通知设置", Page("ms-settings:notifications")),
        ],
        A::Indicator(CPU | MEMORY) => &[TASKS, ("资源监视器", File("resmon.exe"))],
        A::Indicator(INPUT) => &[
            ("输入法设置", Input),
            ("语言和区域", Page("ms-settings:regionlanguage")),
            ("输入设置", Page("ms-settings:typing")),
        ],
        A::Indicator(NETWORK) => &[
            ("网络和 Internet 设置", Page("ms-settings:network-status")),
            ("诊断网络问题", Diagnostic("NetworkAndInternetTroubleshooter")),
        ],
        A::Indicator(VOLUME) => &[
            ("声音设置", Page("ms-settings:sound")),
            ("打开音量合成器", Page("ms-settings:apps-volume")),
            ("更多声音设置", File("mmsys.cpl")),
            ("解决声音问题", Diagnostic("AudioTroubleshooter")),
        ],
        A::Indicator(BATTERY) => {
            &[("电源和电池设置", Page("ms-settings:powersleep")), ("电源选项", File("powercfg.cpl"))]
        }
        A::Widget(0) => &[("打开天气", Feed(WEATHER)), TASKBAR],
        A::Widget(1) => &[("打开新闻", Feed(NEWS)), TASKBAR],
        _ => &[TASKS, TASKBAR],
    }
}
extern "system" {
    fn GetWindowsDirectoryW(out: *mut u16, len: u32) -> u32;
    fn ShellExecuteW(
        owner: H,
        verb: *const u16,
        file: *const u16,
        args: *const u16,
        dir: *const u16,
        show: i32,
    ) -> H;
}
pub(super) fn system_file(name: &str) -> Option<String> {
    let mut path = [0u16; 32768];
    let n = unsafe {
        if name == "explorer.exe" {
            GetWindowsDirectoryW(path.as_mut_ptr(), 32768)
        } else {
            GetSystemDirectoryW(path.as_mut_ptr(), 32768)
        }
    };
    (1..32768).contains(&n).then(|| format!("{}\\{name}", string(&path)))
}

fn make_menu(entries: &[Row], commands: &mut Vec<Link>) -> H {
    let handle = unsafe { CreatePopupMenu() };
    if handle == 0 {
        return 0;
    }
    for &(label, link) in entries {
        let (flags, id) = match link {
            Separator => (0x800, 0),
            Link::Power => {
                let sub = make_menu(POWER_MENU, commands);
                if sub == 0 {
                    continue;
                }
                (0x10, sub as usize)
            }
            _ => {
                commands.push(link);
                (0, commands.len())
            }
        };
        if unsafe { AppendMenuW(handle, flags, id, wide(label).as_ptr()) } == 0 {
            unsafe {
                if flags == 0x10 {
                    DestroyMenu(id as H);
                }
                DestroyMenu(handle);
            }
            return 0;
        }
    }
    handle
}

impl App {
    pub(crate) fn bar_menu(&mut self, action: Action) {
        if self.testing {
            return;
        }
        self.close_status();
        self.network_close();
        let mut entries = rows(action).to_vec();
        if action == A::Panel
            && self.indicators.state.battery.is_some()
            && system_file("mblctr.exe").is_some_and(|p| std::path::Path::new(&p).is_file())
        {
            entries.insert(1, ("移动中心", File("mblctr.exe")));
        }
        let mut commands = Vec::new();
        let handle = make_menu(&entries, &mut commands);
        if handle == 0 {
            return;
        }
        let p = cursor();
        let owner = self.windows[BAR];
        let result = unsafe { TrackPopupMenuEx(handle, 0x182, p.x, p.y, owner, 0) };
        unsafe {
            DestroyMenu(handle);
        }
        let Some(&link) = result.checked_sub(1).and_then(|idx| commands.get(idx as usize)) else { return };
        let path = match link {
            Page(uri) => Some(uri.to_owned()),
            File(name) => system_file(name),
            Feed(kind) => feed_page(kind),
            Input => Some(dock_quick::active_input_settings().into()),
            Search => {
                Some(system_page(&["ms-search", "ms-windows-search"]).unwrap_or_else(|| "search-ms:".into()))
            }
            Diagnostic(category) => Some(system_page(&["ms-contact-support"]).map_or_else(
                || "ms-settings:troubleshoot".into(),
                |uri| format!("{uri}//smc-to-emerald/{category}"),
            )),
            Explorer => system_file("explorer.exe"),
            Terminal(admin) => {
                let path = std::env::var_os("LOCALAPPDATA")
                    .map(|base| std::path::PathBuf::from(base).join(r"Microsoft\WindowsApps\wt.exe"))
                    .filter(|p| p.is_file())
                    .and_then(|p| p.into_os_string().into_string().ok())
                    .or_else(|| system_file(r"WindowsPowerShell\v1.0\powershell.exe"));
                if admin {
                    if let Some(path) = path {
                        unsafe {
                            ShellExecuteW(
                                owner,
                                wide("runas").as_ptr(),
                                wide(&path).as_ptr(),
                                std::ptr::null(),
                                std::ptr::null(),
                                1,
                            );
                        }
                    }
                    return;
                }
                path
            }
            Run | Desktop => {
                let cmd = if link == Run { 1 } else { 2 };
                thread::spawn(move || unsafe {
                    let empty = wide("");
                    crate::automation::qige_explorer(cmd, empty.as_ptr(), empty.as_ptr(), empty.as_ptr(), 1)
                });
                return;
            }
            Sleep => {
                if unsafe { crate::system_ui::qige_suspend() } == 0 {
                    tip(owner, "此设备当前无法进入睡眠。");
                }
                return;
            }
            SignOut | Shutdown | Restart => {
                let (action, args) = match link {
                    SignOut => ("注销", "/l"),
                    Restart => ("重启", "/r /t 0"),
                    _ => ("关机", "/s /t 0"),
                };
                let prompt = wide(&format!("确认{action}？请先保存正在编辑的文件。"));
                if unsafe { MessageBoxW(owner, prompt.as_ptr(), wide("启格").as_ptr(), 0x121) } == 1 {
                    if let Some(path) = system_file("shutdown.exe") {
                        self.worker.execute(path, args.into());
                    }
                }
                return;
            }
            Separator | Link::Power => return,
        };
        if let Some(path) = path {
            self.worker.launch(path);
        }
    }
}
pub(super) fn feed_page(kind: i32) -> Option<String> {
    match kind {
        WEATHER => system_page(&["bingweather", "ms-widgetboard", "ms-widgets"]),
        NEWS => system_page(&["bingnews", "ms-widgetboard", "ms-widgets"]),
        _ => None,
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(rows(A::None), &[TASKS, TASKBAR]);
    assert_eq!(rows(A::Widget(2)), rows(A::Indicator(CLOCK)));
    assert_eq!(rows(A::Indicator(CPU)), rows(A::Indicator(MEMORY)));
    assert_eq!(rows(A::Widget(0))[0].1, Feed(WEATHER));
    assert_eq!(rows(A::Widget(1))[0].1, Feed(NEWS));
    assert_eq!(rows(A::Indicator(INPUT))[0].1, Input);
    assert_eq!(rows(A::Indicator(NETWORK)).len(), 2);
    assert_eq!(rows(A::Indicator(BATTERY))[1].1, File("powercfg.cpl"));
    assert_eq!(rows(A::Indicator(VOLUME)).len(), 4);
    let mut commands = Vec::new();
    let menu = make_menu(rows(A::Panel), &mut commands);
    assert_ne!(menu, 0);
    unsafe {
        DestroyMenu(menu);
    }
    assert_eq!(&commands[commands.len() - 5..], &[SignOut, Sleep, Shutdown, Restart, Desktop]);
    assert_eq!(commands.iter().filter(|&&c| c == Terminal(true)).count(), 1);
}
