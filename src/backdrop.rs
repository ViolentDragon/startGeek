//! One Windows.UI.Composition compositor per dispatcher thread. A backdrop is
//! an independent Win32 popup below the foreground surface, with its own clip.
//! WinRT interface IDs and slots follow Windows.UI.winmd and Windows.System.winmd.
use core::{ffi::c_void,mem,ptr};
type H=isize;
type Proc=unsafe extern "system" fn(H,u32,usize,H,usize,usize)->H;
#[repr(C)]
struct Guid(u32,u16,u16,[u8;8]);
const COMPOSITOR:Guid=Guid(0xb403ca50,0x7f8c,0x4e83,[0x98,0x5f,0xcc,0x45,0x06,0x00,0x36,0xd8]);
const COMPOSITOR3:Guid=Guid(0xc9dd8ef0,0x6eb1,0x4e3c,[0xa6,0x58,0x67,0x5d,0x9c,0x64,0xd4,0xab]);
const COMPOSITOR5:Guid=Guid(0x48ea31ad,0x7fcd,0x4076,[0xa7,0x9c,0x90,0xcc,0x4b,0x85,0x2c,0x9b]);
const COMPOSITOR6:Guid=Guid(0x7a38b2bd,0xcec8,0x4eeb,[0x83,0x0f,0xd8,0xd0,0x7a,0xed,0xeb,0xc3]);
const INTEROP:Guid=Guid(0x29e691fa,0x4567,0x4dca,[0xb3,0x19,0xd0,0xf2,0x07,0xeb,0x68,0x07]);
const BRUSH:Guid=Guid(0xab0d7608,0x30c0,0x40e9,[0xb5,0x68,0xb6,0x0a,0x6b,0xd1,0xfb,0x46]);
const CLIP:Guid=Guid(0x1ccd2a52,0xcfc7,0x4ace,[0x99,0x83,0x14,0x6b,0xb8,0xeb,0x6a,0x3c]);
const GEOMETRY:Guid=Guid(0xe985217c,0x6a17,0x4207,[0xab,0xd8,0x5f,0xd3,0xdd,0x61,0x2a,0x9d]);
const ROUND:Guid=Guid(0x8770c822,0x1d50,0x4b8b,[0xb0,0x13,0x7c,0x9a,0x0e,0x46,0x93,0x5f]);
const TARGET:Guid=Guid(0xa1bea8ba,0xd726,0x4663,[0x81,0x29,0x6b,0x5e,0x79,0x27,0xff,0xa6]);
const SPRITE:Guid=Guid(0x08e05581,0x1ad1,0x4f97,[0x97,0x57,0x40,0x2d,0x76,0xe4,0x23,0x3b]);
const VISUAL:Guid=Guid(0x117e202d,0xa859,0x4c89,[0x87,0x3b,0xc2,0xaa,0x56,0x67,0x88,0xe3]);
const QUEUE:Guid=Guid(0xa96d83d7,0x9371,0x4517,[0x92,0x45,0xd0,0x82,0x4a,0xc1,0x2c,0x74]);
const CLOSABLE:Guid=Guid(0x30d5a829,0x7fa4,0x4026,[0x83,0xbb,0xd7,0x5b,0xae,0x4e,0xa9,0x9e]);

extern "system" {
    fn WindowsCreateString(value:*const u16,len:u32,s:*mut H)->i32;
    fn WindowsDeleteString(s:H)->i32;
    fn RoGetActivationFactory(name:H,id:&Guid,out:*mut H)->i32;
    fn RoActivateInstance(name:H,out:*mut H)->i32;
    fn LoadLibraryExW(name:*const u16,file:H,flags:u32)->H;
    fn GetProcAddress(module:H,name:*const u8)->*const c_void;
    fn FreeLibrary(module:H)->i32;
    fn CreateWindowExW(ex:u32,class:*const u16,title:*const u16,style:u32,x:i32,y:i32,w:i32,h:i32,
        parent:H,menu:H,instance:H,param:*mut c_void)->H;
    fn SetWindowSubclass(hwnd:H,proc:Proc,id:usize,data:usize)->i32;
    fn RemoveWindowSubclass(hwnd:H,proc:Proc,id:usize)->i32;
    fn DefSubclassProc(hwnd:H,msg:u32,w:usize,l:H)->H;
    fn GetWindowLongW(w:H,index:i32)->i32;
    fn GetWindow(w:H,which:u32)->H;
    fn DwmSetWindowAttribute(hwnd:usize,attr:u32,value:&i32,bytes:u32)->i32;
    fn SetWindowPos(hwnd:H,after:H,x:i32,y:i32,width:i32,height:i32,flags:u32)->i32;
    fn ShowWindow(hwnd:H,cmd:i32)->i32;
    fn DestroyWindow(hwnd:H)->i32;
}

fn wide(s:&str)->[u16;64] {
    let mut out=[0;64];
    for (dest,c) in out.iter_mut().zip(s.encode_utf16()) {*dest=c;}
    out
}
unsafe fn slot(this:H,index:usize)->*const c_void {
    *(*(this as *const *const *const c_void)).add(index)
}
struct Com(H);
impl Drop for Com {
    fn drop(&mut self) {
        if self.0!=0 {unsafe {
            let release:unsafe extern "system" fn(H)->u32=mem::transmute(slot(self.0,2));
            release(self.0);
        }}
    }
}
impl Com {
    fn take(self)->H {let h=self.0;mem::forget(self);h}
    fn output(f:impl FnOnce(*mut H)->i32)->Option<Self>{
        let mut result=Self(0);
        (f(&mut result.0)>=0 && result.0!=0).then_some(result)
    }
    unsafe fn query(&self,iid:&Guid)->Option<Self>{
        let query:unsafe extern "system" fn(H,&Guid,*mut H)->i32=mem::transmute(slot(self.0,0));
        Self::output(|p|query(self.0,iid,p))
    }
    unsafe fn create(&self,index:usize)->Option<Self>{
        let call:unsafe extern "system" fn(H,*mut H)->i32=mem::transmute(slot(self.0,index));
        Self::output(|p|call(self.0,p))
    }
    unsafe fn put(&self,index:usize,obj:&Self)->Option<()> {
        let call:unsafe extern "system" fn(H,H)->i32=mem::transmute(slot(self.0,index));
        (call(self.0,obj.0)>=0).then_some(())
    }
    unsafe fn close(self) {
        if self.0==0 {return;}
        if let Some(c)=self.query(&CLOSABLE){
            let close:unsafe extern "system" fn(H)->i32=mem::transmute(slot(c.0,6));
            close(c.0);
        }
    }
}
unsafe fn activate(name:&str,id:Option<&Guid>)->Option<Com>{
    let mut s=0;
    if WindowsCreateString(wide(name).as_ptr(),name.len() as u32,&mut s)<0 {return None;}
    let result=Com::output(|out|match id {
        Some(iid)=>RoGetActivationFactory(s,iid,out),
        None=>RoActivateInstance(s,out)
    });
    WindowsDeleteString(s);
    result
}
#[repr(C)]
pub struct Context { compositor:H, queue:H, module:H }
#[repr(C)]
pub struct Glass { window:H, target:H, visual:H, shape:H }
#[repr(C)]
struct Options {size:u32,thread:u32,apartment:u32}

unsafe fn setup(ctx:&mut Context)->Option<Com>{
    if ctx.compositor!=0 {
        let existing=mem::ManuallyDrop::new(Com(ctx.compositor));
        return existing.query(&COMPOSITOR);
    }
    let queues=activate("Windows.System.DispatcherQueue",Some(&QUEUE))?;
    if ctx.queue==0 && queues.create(6).is_none(){
        if ctx.module==0 {ctx.module=LoadLibraryExW(wide("CoreMessaging.dll").as_ptr(),0,0x800);}
        if ctx.module==0 {return None;}
        let p=GetProcAddress(ctx.module,b"CreateDispatcherQueueController\0".as_ptr());
        if p.is_null(){return None;}
        let create:unsafe extern "system" fn(Options,*mut H)->i32=mem::transmute(p);
        let opts=Options{size:12,thread:2,apartment:2};
        ctx.queue=Com::output(|out|create(opts,out))?.take();
    }
    let root=activate("Windows.UI.Composition.Compositor",None)?;
    let compositor=root.query(&COMPOSITOR)?;
    ctx.compositor=root.take();
    Some(compositor)
}
unsafe extern "system" fn route(hwnd:H,msg:u32,w:usize,l:H,id:usize,_:usize)->H {
    match msg {
        0x84=>return -1, // HTTRANSPARENT
        0x14=>return 1,
        0x82=>{RemoveWindowSubclass(hwnd,route,id);}
        _=>{}
    }
    DefSubclassProc(hwnd,msg,w,l)
}
unsafe fn attach(c:&Com,hwnd:H)->Option<(Com,Com,Com)> {
    let desktop=c.query(&INTEROP)?;
    let create:unsafe extern "system" fn(H,H,i32,*mut H)->i32=mem::transmute(slot(desktop.0,3));
    let target=Com::output(|out|create(desktop.0,hwnd,1,out))?.query(&TARGET)?;
    let sprite=c.create(22)?.query(&SPRITE)?;
    let visual=sprite.query(&VISUAL)?;
    let brush=c.query(&COMPOSITOR3)?.create(6)?.query(&BRUSH)?;
    sprite.put(7,&brush)?;
    let shape=c.query(&COMPOSITOR5)?.create(20)?.query(&ROUND)?;
    let geometry=shape.query(&GEOMETRY)?;
    let factory=c.query(&COMPOSITOR6)?;
    let geometric:unsafe extern "system" fn(H,H,*mut H)->i32=mem::transmute(slot(factory.0,7));
    let clip=Com::output(|out|geometric(factory.0,geometry.0,out))?.query(&CLIP)?;
    visual.put(15,&clip)?;
    target.put(7,&visual)?;
    Some((target,visual,shape))
}

#[no_mangle]
pub unsafe extern "system" fn qige_glass_open(ctx:&mut Context,g:&mut Glass,foreground:H)->i32 {
    if g.window!=0 || foreground==0 {return 0;}
    let Some(c)=setup(ctx) else {return 0;};
    let style=0x08200080|(GetWindowLongW(foreground,-20) as u32 & 8);
    let hwnd=CreateWindowExW(style,wide("STATIC").as_ptr(),ptr::null(),0x80000000,
        0,0,1,1,0,0,0,ptr::null_mut());
    if hwnd==0 {return 0;}
    if SetWindowSubclass(hwnd,route,1,0)!=0 && DwmSetWindowAttribute(hwnd as usize,17,&1,4)>=0 {
        if let Some((target,visual,shape))=attach(&c,hwnd) {
            *g=Glass{window:hwnd,target:target.take(),visual:visual.take(),shape:shape.take()};
            return 1;
        }
    }
    DestroyWindow(hwnd);
    0
}

// Windows x64 passes a by-value 8-byte Vector2 in one integer register.
#[repr(C)]
struct Vector(f32,f32);
unsafe fn set_vector(obj:H,index:usize,x:f32,y:f32)->bool {
    let put:unsafe extern "system" fn(H,Vector)->i32=mem::transmute(slot(obj,index));
    put(obj,Vector(x,y))>=0
}
#[no_mangle]
pub unsafe extern "system" fn qige_glass_place(g:&Glass,front:H,x:i32,y:i32,w:i32,h:i32,
        radius:i32,side:i32,changed:i32)->i32 {
    if g.window==0 || front==0 || w<=0 || h<=0 {return 0;}
    if changed&1!=0 {
        let r=radius.max(0) as f32;
        let left=if side==0 {-r} else {0.};
        let top=if side==1 {-r} else {0.};
        let dw=if side==0 || side==2 {r} else {0.};
        let dh=if side==1 || side==3 {r} else {0.};
        if !set_vector(g.shape,9,left,top) || !set_vector(g.shape,11,w as f32+dw,h as f32+dh)
            || !set_vector(g.shape,7,r,r) || !set_vector(g.visual,36,w as f32,h as f32) {return 0;}
    }
    if changed==0 && GetWindow(front,2)==g.window {return 1;}
    SetWindowPos(g.window,front,x,y,w,h,0x50)
}
#[no_mangle]
pub unsafe extern "system" fn qige_glass_hide(g:&Glass) {
    if g.window!=0 {ShowWindow(g.window,0);}
}
#[no_mangle]
pub unsafe extern "system" fn qige_glass_close(g:&mut Glass) {
    if g.window==0 {return;}
    qige_glass_hide(g);
    Com(g.target).close();
    Com(g.visual).close();
    Com(g.shape).close();
    DestroyWindow(g.window);
    *g=mem::zeroed();
}
#[no_mangle]
pub unsafe extern "system" fn qige_glass_shutdown(ctx:&mut Context) {
    Com(ctx.compositor).close();
    drop(Com(ctx.queue));
    if ctx.module!=0 {FreeLibrary(ctx.module);}
    *ctx=mem::zeroed();
}
