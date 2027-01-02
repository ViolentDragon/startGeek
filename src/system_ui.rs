//! Shared Win32 adapters for the panel, settings and desktop surfaces.
//! Coordinates stay in physical pixels until the window converts to its DPI.
use core::{ffi::c_void,mem};
type H=isize;
#[repr(C)]
#[derive(Clone,Copy)]
struct Point {x:i32,y:i32}
#[repr(C)]
pub struct Monitor {
    size:u32, bounds:[i32;4],work:[i32;4],flags:u32,name:[u16;32],
}
#[repr(C)]
pub struct Power {
    source:u8,flags:u8,percent:u8,saver:u8,remaining:u32,full:u32,
}
#[repr(C)]
struct Browse {
    owner:H,root:H,display:*mut u16,title:*const u16,flags:u32,callback:H,param:H,image:i32,
}
#[repr(C)]
struct Choose {
    size:u32,owner:H,instance:H,color:u32,custom:*mut u32,flags:u32,param:H,hook:H,template:H,
}
extern "system" {
    fn MonitorFromWindow(window:H,mode:u32)->H;
    fn MonitorFromPoint(point:Point,mode:u32)->H;
    fn GetMonitorInfoW(monitor:H,info:&mut Monitor)->i32;
    fn EnumDisplayMonitors(dc:H,clip:H,callback:unsafe extern "system" fn(H,H,H,H)->i32,state:H)->i32;
    fn GetSystemPowerStatus(data:&mut Power)->i32;
    fn GetKeyboardLayoutList(n:i32,layouts:*mut H)->i32;
    fn RegGetValueW(key:H,sub:*const u16,value:*const u16,flags:u32,kind:*mut u32,data:*mut u32,len:*mut u32)->i32;
    fn SHLoadIndirectString(input:*const u16,name:*mut u16,capacity:u32,reserved:H)->i32;
    fn GetCursorPos(p:&mut Point)->i32;
    fn SetSuspendState(hibernate:u8,force:u8,disable_wake:u8)->u8;
    fn ChooseColorW(info:&mut Choose)->i32;
    fn SHBrowseForFolderW(info:&mut Browse)->H;
    fn SHGetPathFromIDListW(id:H,path:*mut u16)->i32;
    fn CoTaskMemFree(item:*mut c_void);
}
struct List {items:*mut Monitor,limit:usize,len:usize}
pub unsafe fn window_bounds(window:H)->Option<[i32;4]> {
    let mut m:Monitor=mem::zeroed();
    m.size=mem::size_of::<Monitor>() as u32;
    (GetMonitorInfoW(MonitorFromWindow(window,2),&mut m)!=0).then_some(m.bounds)
}
unsafe extern "system" fn collect(h:H,_:H,_:H,state:H)->i32 {
    let list=&mut *(state as *mut List);
    if list.len<list.limit {
        let item=&mut *list.items.add(list.len);
        item.size=mem::size_of::<Monitor>() as u32;
        if GetMonitorInfoW(h,item)==0 {return 1;}
    }
    list.len+=1;
    1
}

// mode 0 selects the primary display, 1 the nearest window, 2 a point,
// 3 enumerates. If the output was too small the caller retries with the count.
#[no_mangle]
pub unsafe extern "system" fn qige_displays(mode:i32,window:H,x:i32,y:i32,out:*mut Monitor,capacity:i32)->i32 {
    if out.is_null() || capacity<=0 {return 0;}
    let mut list=List{items:out,limit:capacity as usize,len:0};
    let state=&mut list as *mut List as H;
    if mode==3 {
        if EnumDisplayMonitors(0,0,collect,state)==0 {return 0;}
    } else {
        let h=match mode {
            0=>MonitorFromPoint(Point{x:0,y:0},1),
            1=>MonitorFromWindow(window,2),
            2=>MonitorFromPoint(Point{x,y},2),
            _=>return 0,
        };
        if h!=0 {collect(h,0,0,state);}
    }
    list.len as i32
}

#[no_mangle]
pub unsafe extern "system" fn qige_power_status(value:&mut Power)->i32 {GetSystemPowerStatus(value)}
#[no_mangle]
pub unsafe extern "system" fn qige_suspend()->i32 {SetSuspendState(0,0,0) as i32}
#[no_mangle]
pub unsafe extern "system" fn qige_pointer(x:&mut i32,y:&mut i32)->i32 {
    let mut p=Point{x:0,y:0};
    if GetCursorPos(&mut p)==0 {return 0;}
    *x=p.x;*y=p.y;1
}
#[no_mangle]
pub unsafe extern "system" fn qige_keyboard_layout(language:u16)->H {
    let mut layouts=[0;256];
    let n=GetKeyboardLayoutList(layouts.len() as i32,layouts.as_mut_ptr()).max(0) as usize;
    layouts.iter().take(n).find(|&&k|k as u16==language).copied().unwrap_or(0)
}

// The high word can select a different keyboard from the input language.
// Leave Fxxx aliases to the resolver that looks up their registered Layout Id.
#[no_mangle]
pub unsafe extern "system" fn qige_keyboard_name(hkl:H,out:*mut u16,capacity:i32)->i32 {
    if hkl==0 || out.is_null() || !(2..=512).contains(&capacity) {return 0;}
    let hkl=hkl as u32;
    let device=hkl>>16;
    let key=match device {
        0=>hkl&65535,
        0xf000..=0xffff=>return 0,
        0xe000..=0xefff=>hkl,
        _=>device
    };
    let mut path=[0u16;80];
    let base=br"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\";
    for (c,b) in path.iter_mut().zip(base){*c=*b as u16;}
    for i in 0..8 {
        path[base.len()+7-i]=b"0123456789ABCDEF"[((key>>(4*i))&15) as usize] as u16;
    }
    let mut resource=[0u16;512];
    for (index,field) in ["Layout Display Name","Layout Text"].iter().enumerate() {
        let mut name=[0u16;24];
        for (c,b) in name.iter_mut().zip(field.bytes()){*c=b as u16;}
        let mut bytes=capacity as u32*2;
        let target=if index==0 {resource.as_mut_ptr()} else {out};
        if RegGetValueW(-2147483646,path.as_ptr(),name.as_ptr(),6,core::ptr::null_mut(),target.cast(),&mut bytes)!=0
            || bytes<4 || *target==0 {continue;}
        if index==1 || (SHLoadIndirectString(target,out,capacity as u32,0)==0 && *out!=0) {return 1;}
    }
    0
}

// These modal dialogs run only in response to their respective user commands.
// Keep dialog-owned memory on the same STA and return only copied data.
#[no_mangle]
pub unsafe extern "system" fn qige_color_dialog(owner:H,color:&mut u32)->i32 {
    let mut custom=[0xffffff;16];
    let mut dialog=Choose{size:mem::size_of::<Choose>() as u32,owner,instance:0,
        color:*color,custom:custom.as_mut_ptr(),flags:3,param:0,hook:0,template:0};
    if ChooseColorW(&mut dialog)==0 {return 0;}
    *color=dialog.color;
    1
}
#[no_mangle]
pub unsafe extern "system" fn qige_folder_dialog(owner:H,title:*const u16,path:*mut u16,n:i32)->i32 {
    browse_folder(owner,title,path,n,0x241)
}
pub(crate) unsafe fn browse_folder(owner:H,title:*const u16,path:*mut u16,n:i32,flags:u32)->i32 {
    if path.is_null() || n<260 || title.is_null() {return 0;}
    let mut display=[0u16;260];
    let mut info=Browse{owner,root:0,display:display.as_mut_ptr(),title,flags,callback:0,param:0,image:0};
    let id=SHBrowseForFolderW(&mut info);
    if id==0 {return 0;}
    let ok=SHGetPathFromIDListW(id,path);
    CoTaskMemFree(id as *mut c_void);
    ok
}
