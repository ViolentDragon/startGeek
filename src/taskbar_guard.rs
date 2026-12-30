//! Independent watchdog. Do not load CLR or WPF in the second process.
//! Persist the same recovery record that TaskbarState.Load can read after a crash.
#![cfg_attr(guard_fixture,allow(dead_code))]
use std::fs::{self, File};
use std::io::{self, BufRead, Write};
use std::path::PathBuf;
use std::sync::mpsc;
use std::time::Duration;

type Window = isize;
const LAYERED: i32 = 0x80000;
const ALPHA: u32 = 2;
const STYLE: i32 = -20;

#[repr(C)]
#[derive(Default)]
struct BarData {
    size: u32, window: Window, callback: u32, edge: u32, rect: [i32; 4], param: isize,
}

extern "system" {
    fn GetShellWindow() -> Window;
    fn FindWindowExA(parent: Window, after: Window, class: *const u8, title: *const u8) -> Window;
    fn GetWindowThreadProcessId(w: Window, pid: *mut u32) -> u32;
    fn GetWindowLongW(w: Window, field: i32) -> i32;
    fn SetWindowLongW(w: Window, field: i32, value: i32) -> i32;
    fn GetLayeredWindowAttributes(w: Window, key: *mut u32, alpha: *mut u8, flags: *mut u32) -> i32;
    fn SetLayeredWindowAttributes(w: Window, key: u32, alpha: u8, flags: u32) -> i32;
    fn RedrawWindow(w: Window, rect: usize, region: usize, flags: u32) -> i32;
    fn SHAppBarMessage(op: u32, data: *mut BarData) -> usize;
    fn SHGetFolderPathW(w: Window, id: i32, token: usize, flags: u32, path: *mut u16) -> i32;
    fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
    fn CreateMutexA(attr: usize, owned: i32, name: *const u8) -> usize;
    fn WaitForSingleObject(handle: usize, timeout: u32) -> u32;
    fn ReleaseMutex(handle: usize) -> i32;
    fn CloseHandle(handle: usize) -> i32;
    fn GetStdHandle(id: i32) -> usize;
    fn GetFileType(handle: usize) -> u32;
}

fn owner(w: Window) -> (u32,u32) {
    let mut process=0;
    let thread=unsafe { GetWindowThreadProcessId(w,&mut process) };
    (process,thread)
}

#[cfg(not(guard_fixture))]
fn appbar(w: Window, state: Option<u32>) -> u32 {
    let mut data=BarData { size:std::mem::size_of::<BarData>() as u32, window:w,
        param:state.unwrap_or(0) as isize, ..BarData::default() };
    unsafe { SHAppBarMessage(if state.is_some() {10} else {4}, &mut data) as u32 }
}

// Reject other windows even if their class happens to match.
#[cfg(not(guard_fixture))]
fn enumerate(bars: &mut Vec<Window>) {
    bars.clear();
    let shell=owner(unsafe { GetShellWindow() }).0;
    if shell==0 { return; }
    let first=unsafe { FindWindowExA(0,0,b"Shell_TrayWnd\0".as_ptr(),std::ptr::null()) };
    if first==0 || owner(first).0!=shell { return; }
    bars.push(first);
    let mut next=0;
    loop {
        next=unsafe { FindWindowExA(0,next,b"Shell_SecondaryTrayWnd\0".as_ptr(),std::ptr::null()) };
        if next==0 { break; }
        if owner(next).0==shell { bars.push(next); }
    }
}

#[derive(Clone,Copy)]
struct Saved {
    handle: Window, pid: u32, tid: u32, layered: bool, key: u32, alpha: u8, flags: u32,
}

impl Saved {
    fn owns(self) -> bool { owner(self.handle)==(self.pid,self.tid) }
    fn restore(self) -> bool {
        let w=self.handle;
        if !self.owns() { return true; }
        unsafe {
            if GetWindowLongW(w,STYLE)&LAYERED==0 { return true; }
            if self.layered {
                if SetLayeredWindowAttributes(w,self.key,self.alpha,self.flags)==0 { return false; }
            } else {
                SetLayeredWindowAttributes(w,0,255,ALPHA);
                SetWindowLongW(w,STYLE,GetWindowLongW(w,STYLE)&!LAYERED);
                if GetWindowLongW(w,STYLE)&LAYERED!=0 { return false; }
            }
            RedrawWindow(w,0,0,0x0481);
        }
        true
    }
}

#[derive(Default)]
struct Mask {
    path: PathBuf, saved: Vec<Saved>, bars: Vec<Window>, undo: bool, initialized: bool,
}

impl Mask {
    fn persist(&self) -> io::Result<()> {
        if self.saved.is_empty() && !self.undo {
            return match fs::remove_file(&self.path) {
                Err(e) if e.kind()==io::ErrorKind::NotFound => Ok(()), other=>other,
            };
        }
        let temp=self.path.with_extension("json.tmp");
        let mut file=File::create(&temp)?;
        write!(file,r#"{{"UndoAutoHide":{},"Windows":["#,self.undo)?;
        for (index,s) in self.saved.iter().enumerate() {
            if index!=0 { file.write_all(b",")?; }
            write!(file,r#"{{"Key":{},"Value":{{"Flags":{},"Key":{},"Opacity":{},"Process":{},"Thread":{},"WasLayered":{}}}}}"#,
                s.handle,s.flags,s.key,s.alpha,s.pid,s.tid,s.layered)?;
        }
        file.write_all(b"]}")?;
        file.sync_all()?;
        drop(file);
        // A recovery reader may still hold the preceding file without delete sharing.
        for _ in 0..5 {
            match fs::rename(&temp,&self.path) {
                Err(e) if matches!(e.raw_os_error(),Some(5|32))=>std::thread::sleep(Duration::from_millis(15)),
                result=>return result,
            }
        }
        fs::rename(temp,&self.path)
    }

    fn cover(&mut self) -> io::Result<()> {
        let bars=&self.bars;
        self.saved.retain(|s| if bars.contains(&s.handle) { s.owns() } else { !s.restore() });
        for &w in &self.bars {
            let (pid,tid)=owner(w);
            if tid==0 { continue; }
            let style=unsafe { GetWindowLongW(w,STYLE) };
            let layered=style&LAYERED!=0;
            let (mut key,mut alpha,mut flags)=(0,255,0);
            if layered {
                if unsafe { GetLayeredWindowAttributes(w,&mut key,&mut alpha,&mut flags) }==0 {
                    return Err(io::Error::last_os_error());
                }
                if flags&ALPHA!=0 && alpha==0 { continue; }
            }
            let original=Saved { handle:w,pid,tid,layered,key,alpha,flags };
            if !self.saved.iter().any(|s| s.handle==w && s.owns()) {
                self.saved.push(original);
                self.persist()?;
            }
            if !original.owns() { continue; }
            unsafe {
                if !layered { SetWindowLongW(w,STYLE,style|LAYERED); }
                if SetLayeredWindowAttributes(w,key,0,flags|ALPHA)==0 && original.owns() {
                    return Err(io::Error::last_os_error());
                }
            }
        }
        Ok(())
    }

    fn policy(&mut self, shell: impl Fn(Window,Option<u32>)->u32) -> io::Result<()> {
        if !self.initialized && !self.bars.is_empty() {
            let w=self.bars[0];
            self.initialized=true;
            let state=shell(w,None);
            if state&1==0 {
                self.undo=true;
                self.persist()?;
                shell(w,Some(state|1));
            }
        }
        Ok(())
    }

    fn restore(&mut self, shell: impl Fn(Window,Option<u32>)->u32) -> io::Result<()> {
        self.saved.retain(|s| !s.restore());
        if self.undo && !self.bars.is_empty() {
            let w=self.bars[0];
            let state=shell(w,None);
            if state&1!=0 { shell(w,Some(state&!1)); }
            self.undo=shell(w,None)&1!=0;
        }
        self.persist()
    }

    fn watch(&mut self) -> io::Result<()> {
        let (closed,rx)=mpsc::channel();
        std::thread::Builder::new().stack_size(128*1024).spawn(move || {
            let _=io::stdin().lock().read_line(&mut String::new());
            let _=closed.send(());
        })?;
        let mut ready=false;
        loop {
            enumerate(&mut self.bars);
            self.cover()?;
            if !ready {
                io::stdout().write_all(b"ready\r\n")?;
                io::stdout().flush()?;
                ready=true;
            }
            self.policy(appbar)?;
            #[cfg(guard_fixture)]
            { io::stdout().write_all(b"armed\r\n")?; io::stdout().flush()?; }
            match rx.recv_timeout(Duration::from_secs(1)) {
                Err(mpsc::RecvTimeoutError::Timeout)=>continue,
                _=>return Ok(()),
            }
        }
    }
}

#[cfg(not(guard_fixture))]
fn session() -> io::Result<()> {
    use std::os::windows::ffi::OsStringExt;
    let mut folder=[0u16;260];
    let mut session=0;
    unsafe {
        if SHGetFolderPathW(0,28,0,0,folder.as_mut_ptr())!=0 ||
            ProcessIdToSessionId(std::process::id(),&mut session)==0 { return Err(io::Error::last_os_error()); }
    }
    let end=folder.iter().position(|&v| v==0).unwrap_or(folder.len());
    let dir=PathBuf::from(std::ffi::OsString::from_wide(&folder[..end])).join("QigeLauncher");
    fs::create_dir_all(&dir)?;
    let path=dir.join(format!("taskbar-restore-{session}.json"));
    // Leave recovery from previous builds to the compatible managed reader.
    if path.try_exists()? { return Err(io::ErrorKind::AlreadyExists.into()); }
    let mut mask=Mask { path, ..Mask::default() };
    let result=mask.watch();
    enumerate(&mut mask.bars);
    mask.restore(appbar)?;
    result
}

#[cfg(guard_fixture)]
include!("../tests/guard_fixture.rs");

#[no_mangle]
pub extern "C" fn main() -> i32 {
    let mut request=String::new();
    if std::env::args_os().nth(1).as_deref()!=Some(std::ffi::OsStr::new("--taskbar-guard")) ||
        unsafe { GetFileType(GetStdHandle(-10))!=3 || GetFileType(GetStdHandle(-11))!=3 } ||
        io::stdin().lock().read_line(&mut request).is_err() || request.trim_end()!="hide" { return 1; }
    unsafe {
        #[cfg(guard_fixture)]
        let mutex=CreateMutexA(0,0,std::ptr::null());
        #[cfg(not(guard_fixture))]
        let mutex=CreateMutexA(0,0,b"Local\\Qige.TaskbarGuard.15B62A\0".as_ptr());
        if mutex==0 { return 1; }
        let mut status=1;
        if matches!(WaitForSingleObject(mutex,1800),0|128) {
            if session().is_ok() { status=0; }
            ReleaseMutex(mutex);
        }
        CloseHandle(mutex);
        status
    }
}
