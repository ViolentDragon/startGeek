//! Standalone native upgrade assistant. No launcher state is loaded.
//! With --verify-published it can only validate both mirrors, never install.
mod data;
#[path = "../panel.rs"]
mod panel;
#[path = "../profile.rs"]
mod profile;
#[path = "../system_ui.rs"]
mod system_ui;
mod update;
#[path = "../upgrade.rs"]
mod upgrade;
mod win;

#[no_mangle]
pub extern "C" fn main() -> i32 {
    use std::{env, path::Path};
    let args = env::args_os().collect::<Vec<_>>();
    if args.len() > 1 {
        if args.len() != 3 || args[1] != "--verify-published" {
            return 2;
        }
        let path = Path::new(&args[2]);
        let Some(base) = path.parent() else {
            return 2;
        };
        return i32::from(update::verify_published(base, path).is_err());
    }
    unsafe {
        win::SetProcessDpiAwarenessContext(-4);
    }
    if let Err(e) = update::assistant() {
        win::tip(0, e);
        return 1;
    }
    0
}
