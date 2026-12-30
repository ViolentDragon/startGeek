//! A message-only Win32 endpoint. No layout tree or render target is created.
//! Only the stable process-wide event trampoline remains registered during
//! the HWND lifetime. Never store an address of a managed window or control.
use core::ffi::c_void;
type H=isize;
type Dispatch=extern "system" fn(H,u32,usize,isize)->i32;
type Proc=unsafe extern "system" fn(H,u32,usize,isize,usize,usize)->isize;
extern "system" {
    fn CreateWindowExW(ex:u32,class:*const u16,title:*const u16,style:u32,x:i32,y:i32,w:i32,h:i32,
        parent:H,menu:H,instance:H,param:*mut c_void)->H;
    fn SetWindowSubclass(hwnd:H,proc:Proc,id:usize,data:usize)->i32;
    fn RemoveWindowSubclass(hwnd:H,proc:Proc,id:usize)->i32;
    fn DefSubclassProc(hwnd:H,msg:u32,w:usize,l:isize)->isize;
    fn DestroyWindow(hwnd:H)->i32;
    fn RegisterHotKey(hwnd:H,id:i32,mods:u32,key:u32)->i32;
    fn UnregisterHotKey(hwnd:H,id:i32)->i32;
    fn RegisterWindowMessageW(name:*const u16)->u32;
    fn RegisterShellHookWindow(hwnd:H)->i32;
    fn DeregisterShellHookWindow(hwnd:H)->i32;
    fn RegisterDeviceNotificationW(hwnd:H,filter:*const Filter,flags:u32)->H;
    fn UnregisterDeviceNotification(reg:H)->i32;
    fn IsWindowEnabled(hwnd:H)->i32;
    fn EnableWindow(hwnd:H,enable:i32)->i32;
    fn SetForegroundWindow(hwnd:H)->i32;
}
unsafe extern "system" fn route(hwnd:H,msg:u32,w:usize,l:isize,id:usize,data:usize)->isize {
    if msg==0x82 {RemoveWindowSubclass(hwnd,route,id);} // WM_NCDESTROY
    else if msg==0x312 || msg==0x219 || msg==0x8119 || msg==0x4a || msg>=0xc000 {
        let send:Dispatch=core::mem::transmute(data);
        if send(hwnd,msg,w,l)!=0 {return (msg==0x4a) as isize;}
    }
    DefSubclassProc(hwnd,msg,w,l)
}

#[no_mangle]
pub unsafe extern "system" fn qige_message_window(name:*const u16,dispatch:Dispatch)->H {
    const STATIC:[u16;7]=[83,84,65,84,73,67,0];
    let h=CreateWindowExW(0,STATIC.as_ptr(),name,0,0,0,0,0,-3,0,0,core::ptr::null_mut());
    if h!=0 && SetWindowSubclass(h,route,1,dispatch as usize)==0 {
        DestroyWindow(h);
        return 0;
    }
    h
}

#[no_mangle]
pub unsafe extern "system" fn qige_end_window(hwnd:H)->i32 {DestroyWindow(hwnd)}

#[no_mangle]
pub unsafe extern "system" fn qige_register_key(hwnd:H,id:i32,mods:u32,key:u32)->i32 {
    if hwnd==0 {return 0;}
    if key==0 {UnregisterHotKey(hwnd,id)}
    else if super::launcher::qige_shortcut(mods,key)!=0 {RegisterHotKey(hwnd,id,mods|0x4000,key)}
    else {0}
}

#[no_mangle]
pub unsafe extern "system" fn qige_shell_events(hwnd:H,listen:i32)->u32 {
    if listen==0 {return DeregisterShellHookWindow(hwnd) as u32;}
    let msg=RegisterWindowMessageW([83,72,69,76,76,72,79,79,75,0].as_ptr());
    if msg!=0 && RegisterShellHookWindow(hwnd)!=0 {msg} else {0}
}

#[repr(C)]
struct Filter { size:u32, kind:u32, reserved:u32, class:[u8;16], name:u16 }
#[no_mangle]
pub unsafe extern "system" fn qige_device_events(hwnd:H,registration:H,class:*const [u8;16])->H {
    if registration!=0 {return UnregisterDeviceNotification(registration) as H;}
    if hwnd==0 || class.is_null() {return 0;}
    let filter=Filter{size:core::mem::size_of::<Filter>() as u32,kind:5,reserved:0,class:*class,name:0};
    RegisterDeviceNotificationW(hwnd,&filter,0)
}

// The modal settings window may restore only live desktop widgets that
// were enabled before ShowDialog. Nested dialogs retain normal modality.
#[no_mangle]
pub unsafe extern "system" fn qige_widget(hwnd:H,action:i32)->i32 {
    if hwnd==0 {return 0;}
    match action {
        0=>IsWindowEnabled(hwnd),
        1=>EnableWindow(hwnd,1),
        2=>SetForegroundWindow(hwnd),
        _=>0
    }
}
