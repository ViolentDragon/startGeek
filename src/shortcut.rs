//! Read a .lnk without invoking its target or asking the shell to resolve it.
//! The caller owns its COM apartment. No interface survives a read.
use core::{ffi::c_void, ptr};

#[repr(C)]
pub(crate) struct Guid(pub u32,pub u16,pub u16,pub [u8;8]);
const fn ole(id:u32)->Guid { Guid(id,0,0,[0xc0,0,0,0,0,0,0,0x46]) }
const SHELL_LINK:Guid=ole(0x21401);
const LINK_W:Guid=ole(0x214f9);
const PERSIST_FILE:Guid=ole(0x10b);

type Obj=*mut c_void;
#[repr(C)]
struct Unknown {
    query:unsafe extern "system" fn(Obj,&Guid,&mut Obj)->i32,
    add_ref:usize,
    release:unsafe extern "system" fn(Obj)->u32,
}
#[repr(C)]
struct LinkW {
    base:Unknown,
    path:unsafe extern "system" fn(Obj,*mut u16,i32,Obj,u32)->i32,
    set_path_id_and_description:[usize;4],
    directory:unsafe extern "system" fn(Obj,*mut u16,i32)->i32,
    set_directory:usize,
    arguments:unsafe extern "system" fn(Obj,*mut u16,i32)->i32,
}
#[repr(C)]
struct PersistFile {
    base:Unknown,
    get_class_id:usize,
    is_dirty:usize,
    load:unsafe extern "system" fn(Obj,*const u16,u32)->i32,
}
extern "system" {
    fn CoCreateInstance(clsid:&Guid,outer:Obj,context:u32,iid:&Guid,object:&mut Obj)->i32;
}
struct Interface(Obj);
impl Drop for Interface {
    fn drop(&mut self) {
        unsafe {
            let base=*(self.0 as *const *const Unknown);
            ((*base).release)(self.0);
        }
    }
}

// The WPF and discovery STA hosts own COM initialization. If the caller is
// on a thread without COM, request the CLR's apartment-aware fallback (-1).
#[no_mangle]
pub unsafe extern "system" fn qige_shortcut_read(path:*const u16,out:*mut u16,size:i32)->i32 {
    const PATH:i32=32768;
    const ARGS:i32=4096;
    if path.is_null() || out.is_null() || size<2*PATH+ARGS {return -1;}
    let mut raw=ptr::null_mut();
    if CoCreateInstance(&SHELL_LINK,ptr::null_mut(),1,&LINK_W,&mut raw)<0 || raw.is_null() {return -1;}
    let link=Interface(raw);
    let api=&**(link.0 as *const *const LinkW);
    let mut file=ptr::null_mut();
    if (api.base.query)(link.0,&PERSIST_FILE,&mut file)<0 || file.is_null() {return -1;}
    let persist=Interface(file);
    let stream=&**(persist.0 as *const *const PersistFile);
    if (stream.load)(persist.0,path,0)<0 {return 0;}
    let cwd=out.add(PATH as usize);
    let args=cwd.add(PATH as usize);
    *out=0;
    *cwd=0;
    *args=0;
    if (api.path)(link.0,out,PATH,ptr::null_mut(),0)<0 {*out=0;}
    if *out!=0 {
        if (api.directory)(link.0,cwd,PATH)<0 {*cwd=0;}
        if (api.arguments)(link.0,args,ARGS)<0 {*args=0;}
    }
    *out.add(PATH as usize-1)=0;
    *cwd.add(PATH as usize-1)=0;
    *args.add(ARGS as usize-1)=0;
    1
}
