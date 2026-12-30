//! Standalone Win32 process. All modules are linked statically. The preview
//! has its own wake event, taskbar icon and writable settings directory.
#![allow(clashing_extern_declarations)]
#[path = "../automation.rs"]
mod automation;
#[path = "../controls.rs"]
mod controls;
#[path = "../everything.rs"]
mod everything;
#[path = "../icons.rs"]
mod icons;
#[path = "../launcher.rs"]
mod launcher;
#[path = "../motion.rs"]
mod motion;
#[path = "../notice.rs"]
mod notice;
#[path = "../panel.rs"]
mod panel;
#[path = "../profile.rs"]
mod profile;
#[path = "../settings.rs"]
mod settings;
#[path = "../shortcut.rs"]
mod shortcut;
#[path = "../system_ui.rs"]
mod system_ui;
#[path = "../taskbar_guard.rs"]
mod taskbar_guard;
#[path = "../tray.rs"]
mod tray;
#[path = "../upgrade.rs"]
mod upgrade;
#[path = "../windows.rs"]
mod windows;

mod app;
mod com;
mod data;
mod draw;
mod update;
mod win;
mod work;

#[no_mangle]
pub extern "C" fn main() -> i32 {
    if std::env::args_os().nth(1).as_deref() == Some(std::ffi::OsStr::new("--taskbar-guard")) {
        if !taskbar_guard::recovery::trusted_parent() {
            return 1;
        }
        #[cfg(native_test)]
        return taskbar_guard::recovery::pipe_fixture();
        #[cfg(not(native_test))]
        return taskbar_guard::main();
    }
    #[cfg(native_test)]
    {
        app::check::run()
    }
    #[cfg(not(native_test))]
    {
        app::App::notice_worker().or_else(update::installer).unwrap_or_else(app::run)
    }
}
