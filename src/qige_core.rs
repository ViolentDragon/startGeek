//! The Windows host supplies WPF objects and keeps all buffers pinned for the
//! duration of each call. The message-only window retains only a static
//! dispatch entry point until the handle is destroyed.
#![no_std]
mod process_scan;
mod motion;
mod visual;
mod surface;
mod catalog;
mod desktop;
mod windows;
mod launcher;
mod message_window;
mod tray;
mod backdrop;
mod appbar;
mod everything;
mod icons;
mod system_ui;
mod automation;
mod controls;
mod panel;
mod profile;
mod settings;
mod notice;
mod upgrade;
mod outline;
mod shortcut;

extern "C" { fn abort() -> !; }
#[panic_handler]
fn panic(_: &core::panic::PanicInfo<'_>) -> ! { unsafe { abort() } }

#[no_mangle]
pub extern "system" fn qige_abi() -> i32 { 1 }
