//! Keep the shell lease out of the window procedure. The command pipe is
//! held only by the preview. Closing it (including on a crash) requests undo.
use super::*;
use std::{
    io::{self, Read, Write},
    os::windows::{io::AsRawHandle, process::CommandExt},
    process::{Command, Stdio},
    sync::mpsc::{self, Receiver, Sender},
    thread::{self, JoinHandle},
    time::Duration,
};
extern "system" {
    fn ProcessIdToSessionId(pid: u32, id: *mut u32) -> i32;
    fn PeekNamedPipe(handle: H, buf: H, len: u32, read: H, available: &mut u32, left: H) -> i32;
}
fn pending(dir: &Path) -> bool {
    let mut id = 0;
    (unsafe { ProcessIdToSessionId(std::process::id(), &mut id) != 0 })
        && dir.join(format!("taskbar-restore-{id}.json")).exists()
}
struct Lease {
    stop: Option<Sender<()>>,
    ready: Receiver<()>,
    worker: JoinHandle<bool>,
    recovery: bool,
    armed: bool,
}
impl Lease {
    fn wait_for_restore(self, until: Instant) -> bool {
        // Explorer can stop answering shell messages. The independent guard
        // keeps restoring after process exit when the pipe closes.
        while !self.worker.is_finished() {
            if Instant::now() >= until {
                return false;
            }
            thread::sleep(Duration::from_millis(10));
        }
        let _ = self.worker.join();
        true
    }
    fn begin(recovery: bool) -> io::Result<Self> {
        let (stop, rx) = mpsc::channel();
        let (tx, ready) = mpsc::channel();
        let worker = thread::Builder::new()
            .stack_size(192 * 1024)
            .spawn(move || supervise(rx, tx, recovery).unwrap_or(false))?;
        Ok(Self { stop: Some(stop), ready, worker, recovery, armed: false })
    }
}
fn supervise(stop: Receiver<()>, ready: Sender<()>, recovery: bool) -> io::Result<bool> {
    let mut cmd = Command::new(std::env::current_exe()?);
    cmd.arg("--taskbar-guard");
    if recovery {
        cmd.arg("recover");
    }
    let mut child = cmd
        .creation_flags(0x08000000)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()?;
    let mut input = child.stdin.take().unwrap();
    let mut output = child.stdout.take().unwrap();
    if input.write_all(b"hide\n").is_err() {
        drop(input);
        let _ = child.wait();
        return Ok(false);
    }
    let start = Instant::now();
    let mut armed = false;
    let mut failed = false;
    while stop.recv_timeout(Duration::from_millis(if armed || recovery { 250 } else { 40 }))
        == Err(mpsc::RecvTimeoutError::Timeout)
    {
        if let Some(exit) = child.try_wait()? {
            return Ok(recovery && exit.success());
        }
        if !armed && !recovery {
            let mut bytes = 0;
            if start.elapsed() > Duration::from_secs(8)
                || unsafe { PeekNamedPipe(output.as_raw_handle() as H, 0, 0, 0, &mut bytes, 0) } == 0
            {
                failed = true;
                break;
            }
            if bytes >= 7 {
                let mut ack = [0; 7];
                if output.read_exact(&mut ack).is_err() || ack != *b"ready\r\n" {
                    failed = true;
                    break;
                }
                armed = true;
                if ready.send(()).is_err() {
                    break;
                }
            }
        }
    }
    drop(input);
    // Never kill the process while it may be restoring an Explorer window.
    Ok(child.wait()?.success() && !failed)
}

#[derive(Default)]
pub(super) struct Taskbar {
    lease: Option<Lease>,
    checked: bool,
    retry: Option<Instant>,
}
impl Taskbar {
    pub(super) fn note(&self, alongside: bool) -> &'static str {
        if alongside {
            "检测到独立预览版。请先退出预览版，以免重复接管。"
        } else if self.retry.is_some() {
            "暂时无法接管或恢复，请检查资源管理器。稍后会自动重试。"
        } else if self.lease.as_ref().is_some_and(|s| s.armed && s.stop.is_some()) {
            "已接管。关闭此选项并保存，或退出启格，即可恢复。"
        } else {
            "保存后由 Dock 替代系统任务栏，退出启格时自动恢复。"
        }
    }
    pub(super) fn release(&mut self) {
        if let Some(lease) = &mut self.lease {
            lease.stop.take();
        }
    }
    pub(super) fn shutdown(&mut self, dir: &Path) {
        self.release();
        let until = Instant::now() + Duration::from_secs(3);
        if let Some(lease) = self.lease.take() {
            if !lease.wait_for_restore(until) {
                return;
            }
        }
        if pending(dir) {
            if let Ok(lease) = Lease::begin(true) {
                lease.wait_for_restore(until);
            }
        }
    }
    fn tick(&mut self, dir: &Path, wanted: bool, alongside: bool) -> bool {
        let mut changed = false;
        if let Some(lease) = &mut self.lease {
            if !wanted && !lease.recovery || alongside {
                lease.stop.take();
            }
            if !lease.armed && lease.ready.try_recv().is_ok() {
                lease.armed = true;
                changed = true;
            }
            if !lease.worker.is_finished() {
                return changed;
            }
            let lease = self.lease.take().unwrap();
            if !lease.worker.join().unwrap_or(false) {
                self.checked = false;
                self.retry = Some(Instant::now() + Duration::from_secs(10));
            }
            changed = true;
        }
        if alongside || self.retry.is_some_and(|when| Instant::now() < when) {
            return changed;
        }
        if !wanted && self.checked {
            return changed;
        }
        self.checked = true;
        self.retry = None;
        if !wanted && !pending(dir) {
            return changed;
        }
        match Lease::begin(!wanted) {
            Ok(lease) => self.lease = Some(lease),
            Err(_) => {
                self.checked = false;
                self.retry = Some(Instant::now() + Duration::from_secs(10));
            }
        }
        true
    }
}
impl Drop for Taskbar {
    fn drop(&mut self) {
        self.release();
        if let Some(lease) = self.lease.take() {
            let start = Instant::now();
            while !lease.worker.is_finished() && start.elapsed() < Duration::from_secs(2) {
                thread::sleep(Duration::from_millis(10));
            }
        }
    }
}
impl App {
    pub(super) fn taskbar_tick(&mut self) {
        if self.testing {
            return;
        }
        // A draft can turn Dock off immediately. Never hide the shell until
        // an explicit preference has been committed and Dock is visible.
        let cfg = self.backup.as_ref().unwrap_or(&self.root).cfg();
        let want = cfg.flag("HideWindowsTaskbar") && !cfg.flag("HideDock") && visible(self.windows[DOCK]);
        let changed = self.taskbar.tick(self.store.directory(), want, self.alongside);
        if changed && self.page == 3 {
            redraw(self.windows[PREFS]);
        }
        if (changed || self.taskbar.lease.is_some()) && workarea() != self.screen {
            self.layout();
        }
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    let mut lease = Lease::begin(false).unwrap();
    lease.ready.recv_timeout(Duration::from_secs(8)).expect("guard not ready");
    lease.stop.take();
    assert!(lease.worker.join().unwrap());
    let recovery = Lease::begin(true).unwrap();
    assert!(recovery.worker.join().unwrap());
}
