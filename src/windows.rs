//! Shell and Dock discovery. Windows are enumerated in z-order without managed
//! callbacks. All process handles are short-lived, including on access denial.
use core::slice;
type Hwnd=isize;
extern "system" {
    fn EnumWindows(callback:unsafe extern "system" fn(Hwnd,*mut Snapshot)->i32, data:*mut Snapshot)->i32;
    fn IsWindowVisible(w:Hwnd)->i32;
    fn GetWindowTextLengthW(w:Hwnd)->i32;
    fn GetShellWindow()->Hwnd;
    fn GetForegroundWindow()->Hwnd;
    fn GetWindowThreadProcessId(w:Hwnd,pid:*mut u32)->u32;
    fn GetClassNameA(w:Hwnd,name:*mut u8,capacity:i32)->i32;
    fn GetWindowLongW(w:Hwnd,index:i32)->i32;
    fn GetWindow(w:Hwnd,which:u32)->Hwnd;
    fn FindWindowExA(w:Hwnd,after:Hwnd,class:*const u8,title:*const u8)->Hwnd;
    fn DwmGetWindowAttribute(w:Hwnd,code:u32,value:*mut i32,size:u32)->i32;
    fn OpenProcess(access:u32,inherit:i32,pid:u32)->usize;
    fn CloseHandle(handle:*mut core::ffi::c_void)->i32;
    fn GetProcessTimes(process:usize,created:*mut i64,exit:*mut i64,kernel:*mut i64,user:*mut i64)->i32;
    fn GetApplicationUserModelId(process:usize,count:*mut u32,name:*mut u16)->i32;
    fn QueryFullProcessImageNameW(process:usize,flags:u32,name:*mut u16,count:*mut u32)->i32;
    fn GetLastError()->u32;
}

#[repr(C)]
#[derive(Clone,Copy)]
pub struct Item { pub handle:Hwnd, pub owner:u32, pub content:u32, pub visible:i32, pub check_owner:i32 }

#[repr(C)]
struct Snapshot {
    shell:Hwnd, recent:Hwnd, own:u32, background:bool,
    items:*mut Item, capacity:usize, used:usize,
}

unsafe extern "system" fn visit(window:Hwnd,context:*mut Snapshot)->i32 {
    let state=&mut *context;
    let mut owner=0;
    GetWindowThreadProcessId(window,&mut owner);
    // GetWindowTextLength can send synchronous messages to our own UI thread.
    if owner==0 || owner==state.own {return 1;}
    let visible=IsWindowVisible(window)!=0;
    if (!visible && !state.background) || window==state.shell || GetWindowTextLengthW(window)==0 {return 1;}
    let mut content=owner;
    let mut check_owner=0;
    if visible {
        let style=GetWindowLongW(window,-20);
        if style&0x40000==0 && (style&0x80!=0 || GetWindow(window,4)!=0) {return 1;}
        let mut cloaked=0;
        if DwmGetWindowAttribute(window,14,&mut cloaked,4)==0 && cloaked!=0 {
            if cloaked!=1 {return 1;}
            if window!=GetForegroundWindow() {
                if window!=state.recent {return 1;}
                check_owner=1;
            }
        }
        let mut class=[0u8;64];
        let len=GetClassNameA(window,class.as_mut_ptr(),64);
        if len==22 && &class[..22]==b"ApplicationFrameWindow" {
            let child=FindWindowExA(window,0,b"Windows.UI.Core.CoreWindow\0".as_ptr(),core::ptr::null());
            let mut pid=0;
            if child!=0 && GetWindowThreadProcessId(child,&mut pid)!=0 && pid!=0 {content=pid;}
            if content==state.own {return 1;}
        }
    }
    if state.used<state.capacity {
        state.items.add(state.used).write(Item{handle:window,owner,content,visible:visible as i32,check_owner});
    }
    state.used+=1;
    1
}

#[no_mangle]
pub unsafe extern "system" fn qige_windows(own:u32,recent:Hwnd,background:i32,items:*mut Item,capacity:i32)->i32 {
    if items.is_null() || capacity<=0 { return -1; }
    let mut s=Snapshot{shell:GetShellWindow(),own,recent,background:background!=0,
        items,capacity:capacity as usize,used:0};
    if EnumWindows(visit,&mut s)==0 { -1 } else { s.used as i32 }
}

struct Process(usize);
impl Drop for Process { fn drop(&mut self) { unsafe { CloseHandle(self.0 as *mut _); } } }

// The first 256 UTF-16 units hold a package id. For a known process lifetime,
// no strings are fetched. A package-only miss never needs to query the path.
#[no_mangle]
pub unsafe extern "system" fn qige_identity(pid:u32,cached:i64,package_only:i32,created:&mut i64,
    buffer:*mut u16,capacity:i32,package_size:&mut i32)->i32 {
    if capacity<=256 || buffer.is_null() { return -1; }
    let handle=OpenProcess(0x1000,0,pid);
    if handle==0 {return -1;}
    let process=Process(handle);
    let (mut exit,mut kernel,mut user)=(0,0,0);
    if GetProcessTimes(process.0,created,&mut exit,&mut kernel,&mut user)==0 {return -1;}
    *package_size=0;
    if cached!=0 && cached==*created {return 0;}
    let buf=slice::from_raw_parts_mut(buffer,capacity as usize);
    let mut n=256u32;
    if GetApplicationUserModelId(process.0,&mut n,buf.as_mut_ptr())==0 && n>1 && n<=256 {
        *package_size=(n-1) as i32;
    } else if package_only!=0 {return -1;}
    let mut size=capacity as u32-256;
    if QueryFullProcessImageNameW(process.0,0,buf.as_mut_ptr().add(256),&mut size)==0 {
        return if GetLastError()==122 { -2 } else { -1 };
    }
    if size==0 || size>capacity as u32-256 {return -1;}
    size as i32
}
