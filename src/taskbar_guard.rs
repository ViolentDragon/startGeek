//! Independent watchdog. Do not load CLR or WPF in the second process.
//! Persist the same recovery record that TaskbarState.Load can read after a crash.
#![cfg_attr(guard_fixture,allow(dead_code))]
use std::fs::{self, File};
use std::io::{self, BufRead, Write};
use std::path::PathBuf;
use std::sync::mpsc;
use std::time::Duration;

type Window = isize;
type Rect = [i32;4];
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

// Keep the test helper entirely disconnected from the shell and the real
// display settings. All coordinates below are physical virtual-screen pixels.
#[cfg(not(guard_fixture))]
mod desktop {
    use super::{Window,Rect};
    #[repr(C)]
    #[derive(Default)]
    struct Info { size:u32, screen:Rect, work:Rect, flags:u32 }
    extern "system" {
        pub fn SetThreadDpiAwarenessContext(context:isize)->isize;
        fn MonitorFromWindow(window:Window,flags:u32)->Window;
        fn GetMonitorInfoW(monitor:Window,info:*mut Info)->i32;
        fn GetWindowRect(window:Window,rect:*mut Rect)->i32;
        fn SystemParametersInfoW(action:u32,param:u32,area:*const Rect,flags:u32)->i32;
        fn EnumWindows(callback:extern "system" fn(Window,isize)->i32,param:isize)->i32;
        fn IsWindowVisible(window:Window)->i32;
        fn IsIconic(window:Window)->i32;
        fn IsZoomed(window:Window)->i32;
        fn SendMessageTimeoutW(window:Window,msg:u32,wp:usize,lp:isize,flags:u32,timeout:u32,result:usize)->isize;
    }
    pub fn locate(window:Window)->Option<(Window,Rect)> {
        let mut rect=[0;4];
        let monitor=unsafe { MonitorFromWindow(window,0) };
        (monitor!=0 && unsafe { GetWindowRect(window,&mut rect) }!=0).then_some((monitor,rect))
    }
    pub fn display(monitor:Window)->Option<(Rect,Rect)> {
        let mut info=Info {size:std::mem::size_of::<Info>() as u32,..Info::default()};
        (unsafe { GetMonitorInfoW(monitor,&mut info) }!=0).then_some((info.screen,info.work))
    }
    const SET_WORK_AREA:u32=0x2f;
    extern "system" fn notify(window:Window,monitor:isize)->i32 {
        unsafe {
            if IsWindowVisible(window)!=0 && IsZoomed(window)!=0 && IsIconic(window)==0 &&
                MonitorFromWindow(window,0)==monitor {
                // WM_SETTINGCHANGE can carry a pointer. Use a bounded synchronous
                // notification and skip hung applications (SMTO_ABORTIFHUNG).
                SendMessageTimeoutW(window,0x1a,SET_WORK_AREA as usize,0,2,20,0);
            }
        }
        1
    }
    pub fn set_area(monitor:Window,area:Rect)->bool {
        // No profile update or global broadcast. Existing maximized windows
        // need a single notification, new ones read rcWork from the start.
        unsafe {
            if SystemParametersInfoW(SET_WORK_AREA,0,&area,0)==0 { return false; }
            EnumWindows(notify,monitor);
        }
        true
    }
}
#[cfg(not(guard_fixture))]
use desktop::{locate,display,set_area};

fn transparent(window:Window)->bool {
    let (mut key,mut alpha,mut flags)=(0,255,0);
    unsafe { GetLayeredWindowAttributes(window,&mut key,&mut alpha,&mut flags)!=0 && flags&ALPHA!=0 && alpha==0 }
}

fn valid(r:Rect)->bool { r[0]<r[2] && r[1]<r[3] }

// Edge indices follow ABE_LEFT, ABE_TOP, ABE_RIGHT, ABE_BOTTOM.
fn reserved_edge(screen:Rect,work:Rect,bar:Rect)->Option<usize> {
    if !valid(work) || !valid(bar) || work[0]<screen[0] || work[1]<screen[1] ||
        work[2]>screen[2] || work[3]>screen[3] { return None; }
    if bar[0]<=work[0] && bar[2]>=work[2] {
        if bar[1]==work[3] && bar[3]>=screen[3] { return Some(3); }
        if bar[3]==work[1] && bar[1]<=screen[1] { return Some(1); }
    }
    if bar[1]<=work[1] && bar[3]>=work[3] {
        if bar[0]==work[2] && bar[2]>=screen[2] { return Some(2); }
        if bar[2]==work[0] && bar[0]<=screen[0] { return Some(0); }
    }
    None
}

#[derive(Clone,Copy,PartialEq)]
struct WorkArea {
    monitor:Window, screen:Rect, work:Rect, edge:usize,
    window:Window, owner:(u32,u32), bar:Rect,
}

impl WorkArea {
    fn current(&self,bars:&[Window])->bool {
        bars.contains(&self.window) && owner(self.window)==self.owner &&
            locate(self.window).map(|(m,_)|m)==Some(self.monitor) &&
            display(self.monitor).map(|(screen,_)|screen)==Some(self.screen)
    }
    fn restore(&self)->bool {
        let Some((screen,mut work))=display(self.monitor) else { return true; };
        if screen!=self.screen || work[self.edge]!=screen[self.edge] { return true; }
        // Preserve any top bar, Dock or other independently changed edges.
        work[self.edge]=self.work[self.edge];
        !valid(work) || set_area(self.monitor,work)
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
    path: PathBuf, saved: Vec<Saved>, bars: Vec<Window>, restore_auto_hide: bool, undo_auto_hide: bool,
    initialized: bool,
    areas: Vec<WorkArea>, rejected: Vec<WorkArea>,
}

impl Mask {
    fn persist(&self) -> io::Result<()> {
        if self.saved.is_empty() && !self.restore_auto_hide && !self.undo_auto_hide && self.areas.is_empty() {
            return match fs::remove_file(&self.path) {
                Err(e) if e.kind()==io::ErrorKind::NotFound => Ok(()), other=>other,
            };
        }
        let temp=self.path.with_extension("json.tmp");
        #[cfg(not(native_desktop))]
        let mut file=File::create(&temp)?;
        #[cfg(native_desktop)]
        let mut file=recovery::new_temp(&temp)?;
        write!(file,r#"{{"UndoAutoHide":{},"RestoreAutoHide":{},"WorkAreas":["#,
            self.undo_auto_hide,self.restore_auto_hide)?;
        for (index,a) in self.areas.iter().enumerate() {
            if index!=0 { file.write_all(b",")?; }
            let [left,top,right,bottom]=a.screen;
            write!(file,r#"{{"Handle":{},"Left":{},"Top":{},"Right":{},"Bottom":{},"Edge":{},"Before":{}}}"#,
                a.monitor,left,top,right,bottom,a.edge,a.work[a.edge])?;
        }
        file.write_all(b"],\"Windows\":[")?;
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
        let count=self.areas.len();
        self.areas.retain(|a| a.current(bars) || !a.restore());
        self.rejected.retain(|a| a.current(bars));
        self.saved.retain(|s| if bars.contains(&s.handle) { s.owns() } else { !s.restore() });
        if count!=self.areas.len() { self.persist()?; }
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
        if !self.initialized && !self.bars.is_empty() && transparent(self.bars[0]) {
            let w=self.bars[0];
            self.initialized=true;
            let state=shell(w,None);
            if state&1!=0 {
                self.restore_auto_hide=true;
                self.persist()?;
                shell(w,Some(state&!1));
            }
        }
        for &window in &self.bars {
            if !transparent(window) { continue; }
            let Some((monitor,bar))=locate(window) else { continue; };
            let Some((screen,work))=display(monitor) else { continue; };
            let Some(edge)=reserved_edge(screen,work,bar) else { continue; };
            if work[edge]==screen[edge] { continue; }
            let request=WorkArea {monitor,screen,work,edge,window,owner:owner(window),bar};
            // Never fight another appbar over the same reservation. A new
            // Explorer instance or a changed layout is a different request.
            if self.areas.contains(&request) || self.rejected.contains(&request) { continue; }
            self.areas.retain(|a| a.monitor!=monitor);
            self.rejected.retain(|a| a.monitor!=monitor);
            self.areas.push(request);
            self.persist()?;
            let mut target=work;
            target[edge]=screen[edge];
            if !set_area(monitor,target) {
                self.areas.pop();
                self.rejected.push(request);
                self.persist()?;
            }
        }
        Ok(())
    }

    fn restore(&mut self, shell: impl Fn(Window,Option<u32>)->u32) -> io::Result<()> {
        // Restore Explorer first. A blocked SHAppBarMessage or work area
        // change must never leave an otherwise visible tray at alpha zero.
        self.saved.retain(|s| !s.restore());
        self.areas.retain(|a| !a.restore());
        if (self.restore_auto_hide || self.undo_auto_hide) && !self.bars.is_empty() {
            let w=self.bars[0];
            let state=shell(w,None);
            // Older guards enabled auto-hide. Preserve unrelated shell bits
            // and keep the outstanding request until Explorer confirms it.
            let original=if self.restore_auto_hide { state|1 } else { state&!1 };
            if original!=state { shell(w,Some(original)); }
            if shell(w,None)&1==original&1 {
                self.restore_auto_hide=false;
                self.undo_auto_hide=false;
            }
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
        if desktop::SetThreadDpiAwarenessContext(-4)==0 { desktop::SetThreadDpiAwarenessContext(-3); }
        if SHGetFolderPathW(0,28,0,0,folder.as_mut_ptr())!=0 ||
            ProcessIdToSessionId(std::process::id(),&mut session)==0 { return Err(io::Error::last_os_error()); }
    }
    let end=folder.iter().position(|&v| v==0).unwrap_or(folder.len());
    let base=PathBuf::from(std::ffi::OsString::from_wide(&folder[..end]));
    #[cfg(native_desktop)]
    return recovery::session(base,session);
    #[cfg(not(native_desktop))]
    legacy_session(base.join("QigeLauncher"),session)
}

#[cfg(not(any(guard_fixture,native_desktop)))]
fn legacy_session(dir:PathBuf,session:u32) -> io::Result<()> {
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

#[cfg(native_desktop)]
#[path="native/recovery.rs"]
pub(crate) mod recovery;

#[cfg_attr(not(native_desktop),no_mangle)]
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
