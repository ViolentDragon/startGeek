//! Shell icons. Return owned HICON/HBITMAP handles only until WPF has copied
//! the pixels. Query attributes and the cache stamp in one file-system call.
use core::{mem,ptr,ffi::c_void};
type H=usize;
#[repr(C)]
struct Attributes {
    flags:u32,created:[u32;2],accessed:[u32;2],written:[u32;2],size:[u32;2],
}
#[repr(C)]
struct FileInfo {icon:H,index:i32,attributes:u32,display:[u16;260],kind:[u16;80]}
#[repr(C)]
struct Size {width:i32,height:i32}
extern "system" {
    fn GetFileAttributesExW(path:*const u16,level:i32,out:*mut Attributes)->i32;
    fn PrivateExtractIconsW(path:*const u16,index:i32,w:i32,h:i32,icons:*mut H,ids:*mut u32,n:u32,flags:u32)->u32;
    fn SHGetFileInfoW(path:*const u16,attributes:u32,info:*mut FileInfo,len:u32,flags:u32)->usize;
    fn SHCreateItemFromParsingName(path:*const u16,bind:H,id:*const u32,out:*mut H)->i32;
    fn DestroyIcon(icon:H)->i32;
    fn DeleteObject(obj:H)->i32;
}

#[no_mangle]
pub unsafe extern "system" fn qige_icon_stamp(path:*const u16,stamp:&mut u64)->i32 {
    *stamp=0;
    let mut a:Attributes=mem::zeroed();
    if path.is_null() || GetFileAttributesExW(path,0,&mut a)==0 || a.flags&0x10!=0 {return 0;}
    *stamp=((a.written[1] as u64)<<32)|a.written[0] as u64;
    1
}

unsafe fn shell_bitmap(path:*const u16)->H {
    // IID_IShellItemImageFactory, in Windows GUID memory order.
    const IID:[u32;4]=[0xbcc18b79,0x442fba16,0x598ac480,0x3b460cc3];
    let mut factory=0;
    if SHCreateItemFromParsingName(path,0,IID.as_ptr(),&mut factory)<0 || factory==0 {return 0;}
    let table=*(factory as *const *const *const c_void);
    let get:unsafe extern "system" fn(H,Size,u32,*mut H)->i32=mem::transmute(*table.add(3));
    let release:unsafe extern "system" fn(H)->u32=mem::transmute(*table.add(2));
    let mut bitmap=0;
    let status=get(factory,Size{width:64,height:64},5,&mut bitmap);
    release(factory);
    if status>=0 {bitmap} else {
        if bitmap!=0 {DeleteObject(bitmap);}
        0
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_icon_read(path:*const u16,index:i32,source:i32)->H {
    if path.is_null(){return 0;}
    match source {
        0=>{
            let mut icon=0;
            PrivateExtractIconsW(path,index,64,64,&mut icon,ptr::null_mut(),1,0);
            icon
        }
        1=>shell_bitmap(path),
        2=>{
            let mut info:FileInfo=mem::zeroed();
            SHGetFileInfoW(path,0,&mut info,mem::size_of::<FileInfo>() as u32,0x100);
            info.icon
        }
        _=>0
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_icon_release(handle:H,bitmap:i32) {
    if handle==0 {return;}
    if bitmap!=0 {DeleteObject(handle);} else {DestroyIcon(handle);}
}
