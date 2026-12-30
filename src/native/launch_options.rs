//! Reuse the installed launcher's per-user Task Scheduler entry. Startup may
//! repair a moved executable. Only Save can create or remove a login task.
use super::*;
#[cfg(not(native_test))]
use std::sync::atomic::{AtomicBool, Ordering};

#[cfg(not(native_test))]
static REPAIRING: AtomicBool = AtomicBool::new(false);

const DEFAULT_BINDING: i32 = (3 << 8) | 32;
fn task_name(sid: &str) -> String {
    format!("QigeLauncher_{sid}")
}
fn args(binding: i32) -> String {
    format!("--startup {} {}", binding >> 8, binding & 255)
}

#[derive(Clone, Copy, PartialEq, Debug)]
#[repr(i32)]
enum Operation {
    Read = 0,
    Remove = 1,
    Enable = 2,
    Repair = 3,
}

fn saving(original: bool, enabled: bool, old: i32, new: i32) -> Option<Operation> {
    if original != enabled {
        Some(if enabled { Operation::Enable } else { Operation::Remove })
    } else if enabled && old != new {
        // Update-only. A task disabled externally must stay disabled.
        Some(Operation::Repair)
    } else {
        None
    }
}

// Changes made in Task Scheduler while settings were open take precedence.
// Never turn Repair into a create operation, including in the rollback path.
fn commit(
    op: Operation,
    binding: i32,
    expected: bool,
    mut run: impl FnMut(Operation, i32) -> Result<bool, &'static str>,
) -> Result<bool, &'static str> {
    if run(Operation::Read, binding)? != expected {
        return Err("登录任务已被其他程序更改，请重新打开设置。");
    }
    run(op, binding)
}

#[cfg(not(native_test))]
fn user_sid() -> Option<String> {
    extern "system" {
        fn GetCurrentProcess() -> H;
        fn OpenProcessToken(process: H, access: u32, token: &mut H) -> i32;
        fn GetTokenInformation(token: H, class: u32, data: *mut usize, size: u32, used: &mut u32) -> i32;
        fn ConvertSidToStringSidW(sid: usize, out: &mut *mut u16) -> i32;
        fn LocalFree(ptr: H) -> H;
        fn lstrlenW(s: *const u16) -> i32;
    }
    // TOKEN_USER starts with a PSID pointing back into the returned buffer.
    // 128 bytes covers SID_AND_ATTRIBUTES and SECURITY_MAX_SID_SIZE.
    unsafe {
        let mut token = 0;
        if OpenProcessToken(GetCurrentProcess(), 8, &mut token) == 0 {
            return None;
        }
        let mut info = [0usize; 16];
        let mut used = 0;
        let ok =
            GetTokenInformation(token, 1, info.as_mut_ptr(), std::mem::size_of_val(&info) as u32, &mut used);
        CloseHandle(token);
        if ok == 0 || used < std::mem::size_of::<usize>() as u32 || info[0] == 0 {
            return None;
        }
        let mut ptr = std::ptr::null_mut();
        if ConvertSidToStringSidW(info[0], &mut ptr) == 0 || ptr.is_null() {
            return None;
        }
        let sid = String::from_utf16(std::slice::from_raw_parts(ptr, lstrlenW(ptr) as usize)).ok();
        LocalFree(ptr as H);
        sid
    }
}
#[cfg(not(native_test))]
fn login(operation: Operation, binding: i32) -> Result<bool, &'static str> {
    use std::os::windows::ffi::OsStrExt;
    let sid = user_sid().ok_or("无法读取当前用户身份。")?;
    let executable = std::env::current_exe().map_err(|_| "无法获取启格主程序路径。")?;
    let directory = executable.parent().ok_or("无法获取启格所在目录。")?;
    let path = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<u16>>();
    // The existing adapter validates RegistrationInfo.Source before any write.
    let result = unsafe {
        crate::automation::qige_login_task(
            operation as i32,
            wide(&task_name(&sid)).as_ptr(),
            wide(&sid).as_ptr(),
            path(&executable).as_ptr(),
            path(directory).as_ptr(),
            wide(&args(binding)).as_ptr(),
        )
    };
    match result {
        n if n == 0x800700b7u32 as i32 => Err("同名登录任务已被其他程序使用，未更改。"),
        n if n < 0 => Err("无法访问 Windows 任务计划程序，请检查当前用户权限。"),
        _ => Ok(result != 0),
    }
}
// A test executable must never access the user's Task Scheduler, even if
// started outside the fixture's synthetic App::testing flow.
#[cfg(native_test)]
fn login(_: Operation, _: i32) -> Result<bool, &'static str> {
    Err("测试模式下无法修改登录任务。")
}
#[derive(Default)]
pub(super) struct State {
    pub(super) listening: bool,
    original: Option<bool>,
    pub(super) enabled: bool,
    rollback: Option<Operation>,
}
pub(super) fn shortcut(cfg: &Value) -> i32 {
    let key = cfg.num("Key", -1);
    let mods = cfg.num("Modifiers", -1);
    if crate::launcher::qige_shortcut(mods as u32, key as u32) == 0 {
        return DEFAULT_BINDING;
    }
    key | (mods << 8)
}
fn label(key: i32, mods: i32) -> String {
    let mut s = String::new();
    for (bit, prefix) in [(2, "Ctrl"), (1, "Alt"), (4, "Shift"), (8, "Win")] {
        if mods & bit != 0 {
            s.push_str(prefix);
            s.push_str(" + ");
        }
    }
    match key {
        48..=57 | 65..=90 => s.push(key as u8 as char),
        112..=135 => s.push_str(&format!("F{}", key - 111)),
        32 => s.push_str("空格"),
        8 => s.push_str("Backspace"),
        9 => s.push_str("Tab"),
        13 => s.push_str("Enter"),
        27 => s.push_str("Esc"),
        33..=40 => {
            s.push_str(["Page Up", "Page Down", "End", "Home", "←", "↑", "→", "↓"][(key - 33) as usize])
        }
        45 => s.push_str("Insert"),
        46 => s.push_str("Delete"),
        96..=105 => s.push_str(&format!("小键盘 {}", key - 96)),
        _ => s.push_str(&format!("键 {key}")),
    }
    s
}
impl App {
    pub(super) fn repair_login_on_startup(&self) {
        #[cfg(not(native_test))]
        {
            if self.testing || self.alongside || REPAIRING.swap(true, Ordering::AcqRel) {
                return;
            }
            // Reserve before spawning so a settings save cannot race a worker
            // that has not started yet. Never send a borrowed draft to COM.
            let binding = shortcut(self.root.cfg());
            let job = std::thread::Builder::new().name("login-repair".into()).spawn(move || {
                background_priority();
                // Read verifies the current user's task is owned and enabled.
                // Repair checks again, skips matching definitions and updates
                // only an existing task (TASK_UPDATE, never TASK_CREATE).
                let _ = commit(Operation::Repair, binding, true, login);
                REPAIRING.store(false, Ordering::Release);
            });
            if job.is_err() {
                REPAIRING.store(false, Ordering::Release);
            }
        }
    }
    pub(super) fn shortcut_name(&self) -> String {
        let binding = shortcut(self.root.cfg());
        if self.launch.listening {
            "请按组合键，Esc 取消".into()
        } else {
            label(binding & 255, binding >> 8)
        }
    }
    pub(super) fn capture_shortcut(&mut self, key: i32, mods: i32) -> bool {
        if !self.launch.listening {
            return false;
        }
        if matches!(key,16..=18|91|92|160..=165) {
            return true;
        }
        if key == 27 && mods == 0 {
            self.launch.listening = false;
            self.status.clear();
        } else if (key == 9 && matches!(mods, 0 | 4))
            || crate::launcher::qige_shortcut(mods as u32, key as u32) == 0
        {
            self.status = "请按带修饰键的组合或功能键。F12 和单独的 F5 已保留。".into();
        } else {
            self.root.options().set("Key", key);
            self.root.options().set("Modifiers", mods);
            self.launch.listening = false;
            self.status.clear();
        }
        redraw(self.windows[PREFS]);
        true
    }
    pub(super) fn launch_key(&mut self, key: i32) -> bool {
        if !self.launch.listening {
            return false;
        }
        let down = |k| unsafe { GetKeyState(k) < 0 };
        let mods = down(18) as i32
            | (down(17) as i32) << 1
            | (down(16) as i32) << 2
            | ((down(91) || down(92)) as i32) << 3;
        self.capture_shortcut(key, mods)
    }
    pub(super) fn read_login(&mut self) {
        if self.launch.original.is_some() {
            return;
        }
        let original =
            if self.testing { Ok(false) } else { login(Operation::Read, shortcut(self.root.cfg())) };
        match original {
            Ok(on) => {
                self.launch.original = Some(on);
                self.launch.enabled = on;
            }
            Err(e) => self.status = e.into(),
        }
    }
    pub(super) fn change_login(&mut self) {
        self.read_login();
        if self.launch.original.is_some() {
            self.launch.enabled = !self.launch.enabled;
        }
        redraw(self.windows[PREFS]);
    }
    pub(super) fn apply_login(&mut self, undo: bool) -> bool {
        let Some(old) = self.launch.original else { return true };
        if self.testing {
            return true;
        }
        let binding = shortcut(self.root.cfg());
        let original = self.backup.as_ref().map_or(binding, |b| shortcut(b.cfg()));
        let action = if undo {
            self.launch.rollback.take()
        } else {
            self.launch.rollback = None;
            saving(old, self.launch.enabled, original, binding)
        };
        let Some(op) = action else {
            return true;
        };
        #[cfg(not(native_test))]
        if REPAIRING.load(Ordering::Acquire) {
            self.status = "正在检查登录任务，请稍后保存。".into();
            redraw(self.windows[PREFS]);
            return false;
        }
        let expected = if undo { self.launch.enabled } else { old };
        match commit(op, if undo { original } else { binding }, expected, login) {
            Ok(changed) => {
                // A failed library write restores the old shortcut arguments,
                // including when the user just turned self-start off.
                if !undo && (op != Operation::Repair || changed) {
                    self.launch.rollback = Some(match op {
                        Operation::Enable => Operation::Remove,
                        Operation::Remove => Operation::Enable,
                        _ => Operation::Repair,
                    });
                }
                true
            }
            Err(e) => {
                self.status = e.into();
                redraw(self.windows[PREFS]);
                false
            }
        }
    }
    pub(super) fn open_index(&mut self) {
        if self.testing {
            return;
        }
        for env in ["ProgramW6432", "ProgramFiles", "ProgramFiles(x86)"] {
            if let Some(base) = std::env::var_os(env) {
                let path = PathBuf::from(base).join("Everything").join("Everything.exe");
                if path.is_file() {
                    self.worker.launch(path.to_string_lossy().into_owned());
                    return;
                }
            }
        }
        let list = pick(self.windows[PREFS], "Everything\0Everything.exe\0", false);
        if let Some(path) = list
            .first()
            .filter(|s| s.rsplit('\\').next().is_some_and(|n| n.eq_ignore_ascii_case("Everything.exe")))
        {
            self.worker.launch(path.clone());
        }
    }
    #[cfg(native_test)]
    pub(super) fn launch_check(&mut self) {
        assert!(self.testing && self.backup.is_some());
        let old = self.root.clone();
        assert_eq!(task_name("S-1-5-21-123-456-789-1001"), "QigeLauncher_S-1-5-21-123-456-789-1001");
        assert_eq!(args(DEFAULT_BINDING), "--startup 3 32");
        let mut cfg = Value::Nil;
        assert_eq!(shortcut(&cfg), DEFAULT_BINDING);
        cfg.set("Key", 75);
        assert_eq!(shortcut(&cfg), DEFAULT_BINDING);
        cfg.set("Modifiers", 2);
        assert_eq!(args(shortcut(&cfg)), "--startup 2 75");
        cfg.set("Modifiers", 0);
        assert_eq!(shortcut(&cfg), DEFAULT_BINDING);
        cfg.set("Key", 112);
        assert_eq!(args(shortcut(&cfg)), "--startup 0 112");
        cfg.set("Key", 123);
        assert_eq!(shortcut(&cfg), DEFAULT_BINDING);
        assert_eq!(saving(false, false, 800, 112), None);
        assert_eq!(saving(true, true, 800, 800), None);
        assert_eq!(saving(true, true, 800, 112), Some(Operation::Repair));
        assert_eq!(saving(false, true, 800, 112), Some(Operation::Enable));
        assert_eq!(saving(true, false, 112, 800), Some(Operation::Remove));
        let mut calls = vec![];
        let mut fake = |op, binding| {
            calls.push((op, binding));
            Ok(false)
        };
        assert!(commit(Operation::Remove, 800, true, &mut fake).is_err());
        assert!(commit(Operation::Repair, 800, true, &mut fake).is_err());
        assert_eq!(calls, [(Operation::Read, 800), (Operation::Read, 800)]);
        self.repair_login_on_startup();
        let mut repaired = vec![];
        assert!(commit(Operation::Repair, 112, true, |op, binding| {
            repaired.push((op, binding));
            Ok(true)
        })
        .unwrap());
        assert_eq!(repaired, [(Operation::Read, 112), (Operation::Repair, 112)]);
        assert!(commit(Operation::Repair, 800, true, |op, _| {
            assert_eq!(op, Operation::Read);
            Err("unavailable")
        })
        .is_err());
        let mut actions = vec![];
        assert!(commit(Operation::Enable, 112, false, |op, _| {
            actions.push(op);
            Ok(op == Operation::Enable)
        })
        .unwrap());
        assert_eq!(actions, [Operation::Read, Operation::Enable]);
        self.settings(1);
        self.action(PREFS, A::CaptureShortcut);
        for key in [16, 65, 116, 123] {
            assert!(self.capture_shortcut(key, 0));
            assert!(self.launch.listening);
        }
        assert!(self.capture_shortcut(32, 3));
        assert_eq!(self.shortcut_name(), "Ctrl + Alt + 空格");
        self.action(PREFS, A::CaptureShortcut);
        self.capture_shortcut(27, 0);
        assert!(!self.launch.listening);
        assert_eq!(shortcut(self.root.cfg()), 800);
        self.change_login();
        assert!(self.launch.enabled && self.apply_login(false));
        self.change_login();
        assert!(!self.launch.enabled);
        self.root = old;
        self.settings(0);
    }
}
