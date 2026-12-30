//! The Windows host supplies WPF objects and keeps all buffers pinned for the
//! duration of each call. No managed or native pointers survive a call.
#![no_std]
mod process_scan;
mod motion;
mod visual;
mod catalog;
mod desktop;
mod windows;
mod launcher;

extern "C" { fn abort() -> !; }
#[panic_handler]
fn panic(_: &core::panic::PanicInfo<'_>) -> ! { unsafe { abort() } }

#[no_mangle]
pub extern "system" fn qige_abi() -> i32 { 1 }
