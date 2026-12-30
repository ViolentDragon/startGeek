//! Notification area icon and menu. The HWND is a hidden top-level tool
//! window so the shell's TaskbarCreated broadcast reaches it after a restart.
use core::{mem, ptr};
type H = isize;
type Proc = unsafe extern "system" fn(H,u32,usize,H,usize,usize)->H;
const CALLBACK:u32=0x8012;
const COMMAND:u32=0x8119;
const RETRY:usize=77;
const STATIC:[u16;7]=[83,84,65,84,73,67,0];

#[repr(C)]
struct Icon {
    size:u32, hwnd:H, id:u32, flags:u32, message:u32, image:H, tip:[u16;128],
    state:u32, mask:u32, info:[u16;256], timeout:u32, title:[u16;64],
    kind:u32, guid:[u8;16], balloon:H,
}
#[repr(C)]
struct Point { x:i32, y:i32 }
#[repr(C)]
struct Rect { left:i32, top:i32, right:i32, bottom:i32 }
#[repr(C)]
struct Measure { kind:u32, ctrl:u32, item:u32, width:u32, height:u32, data:usize }
#[repr(C)]
struct Draw {kind:u32,ctrl:u32,item:u32,action:u32,state:u32,window:H,dc:H,rect:Rect,data:usize}
#[repr(C)]
struct Contrast {size:u32, flags:u32, scheme:H}
#[repr(C)]
struct MenuItem {
    size:u32, mask:u32, kind:u32, state:u32, id:u32, submenu:H,
    checked:H,unchecked:H,data:usize,name:H,len:u32,bitmap:H
}
extern "system" {
    fn CreateWindowExW(ex:u32,class:*const u16,title:*const u16,style:u32,x:i32,y:i32,w:i32,h:i32,
        parent:H,menu:H,instance:H,param:*mut core::ffi::c_void)->H;
    fn DestroyWindow(hwnd:H)->i32;
    fn DefSubclassProc(hwnd:H,msg:u32,w:usize,l:H)->H;
    fn SetWindowSubclass(hwnd:H,proc:Proc,id:usize,data:usize)->i32;
    fn RemoveWindowSubclass(hwnd:H,proc:Proc,id:usize)->i32;
    fn RegisterWindowMessageW(name:*const u16)->u32;
    fn GetModuleHandleW(name:*const u16)->H;
    fn Shell_NotifyIconW(action:u32,data:&Icon)->i32;
    fn LoadImageW(module:H,name:usize,kind:u32,cx:i32,cy:i32,flags:u32)->H;
    fn GetSystemMetrics(id:i32)->i32;
    fn PostMessageW(hwnd:H,msg:u32,w:usize,l:H)->i32;
    fn SetForegroundWindow(hwnd:H)->i32;
    fn SetTimer(hwnd:H,id:usize,ms:u32,proc:H)->usize;
    fn KillTimer(hwnd:H,id:usize)->i32;
    fn GetCursorPos(point:&mut Point)->i32;
    fn CreatePopupMenu()->H;
    fn AppendMenuW(menu:H,flags:u32,id:usize,text:*const u16)->i32;
    fn SetMenuItemInfoW(menu:H,item:u32,by_index:i32,data:&MenuItem)->i32;
    fn DestroyMenu(menu:H)->i32;
    fn TrackPopupMenuEx(menu:H,flags:u32,x:i32,y:i32,owner:H,params:H)->u32;
    fn SystemParametersInfoW(action:u32,param:u32,result:&mut Contrast,flags:u32)->i32;
    fn GetDeviceCaps(dc:H,index:i32)->i32;
    fn GetDC(hwnd:usize)->usize;
    fn ReleaseDC(hwnd:usize,dc:usize)->i32;
    fn GetStockObject(kind:i32)->H;
    fn SelectObject(dc:usize,obj:usize)->usize;
    fn DeleteObject(obj:usize)->i32;
    fn SetDCBrushColor(dc:H,color:u32)->u32;
    fn SetTextColor(dc:H,color:u32)->u32;
    fn SetBkMode(dc:H,mode:i32)->i32;
    fn SaveDC(dc:H)->i32;
    fn RestoreDC(dc:H,state:i32)->i32;
    fn FillRect(dc:H,r:&Rect,brush:H)->i32;
    fn RoundRect(dc:H,l:i32,t:i32,r:i32,b:i32,w:i32,h:i32)->i32;
    fn CreateFontW(h:i32,w:i32,escape:i32,angle:i32,weight:i32,italic:u32,under:u32,strike:u32,
        charset:u32,out:u32,clip:u32,quality:u32,pitch:u32,name:*const u16)->H;
    fn DrawTextW(dc:H,text:*const u16,n:i32,r:&mut Rect,flags:u32)->i32;
}
fn wide<const N:usize>(s:&str)->[u16;N] {
    let mut text=[0;N];
    for (dest,ch) in text.iter_mut().take(N-1).zip(s.encode_utf16()) {*dest=ch;}
    text
}
const LABELS:[&str;3]=["打开启格","设置","退出"];
const GLYPHS:[u16;3]=[0xe71d,0xe713,0xe7e8];

fn icon(hwnd:H)->Icon {
    let mut data:Icon=unsafe{mem::zeroed()};
    data.size=mem::size_of::<Icon>() as u32;
    data.hwnd=hwnd;
    data.id=1;
    data
}
unsafe fn register(hwnd:H) {
    let mut data=icon(hwnd);
    // The compiler embeds /win32icon in group 32512. LR_SHARED keeps the
    // image valid until process shutdown even if Explorer is recreated.
    data.image=LoadImageW(GetModuleHandleW(ptr::null()),32512,1,GetSystemMetrics(49),GetSystemMetrics(50),0x8000);
    if data.image==0 {data.image=LoadImageW(0,32512,1,0,0,0x8040);}
    data.tip=wide("启格 · 软件收纳");
    data.flags=7;
    data.message=CALLBACK;
    if Shell_NotifyIconW(0,&data)!=0 || Shell_NotifyIconW(1,&data)!=0 {
        KillTimer(hwnd,RETRY);
    } else {
        SetTimer(hwnd,RETRY,5000,0);
    }
}
unsafe fn dpi(hwnd:H)->i32 {
    let dc=GetDC(hwnd as usize);
    if dc==0 {return 96;}
    let scale=GetDeviceCaps(dc as H,90);
    ReleaseDC(hwnd as usize,dc);
    scale.clamp(96,768)
}
unsafe fn text(dc:H,label:*const u16,r:&Rect,x:i32,size:i32,face:&str,color:u32) {
    let font=CreateFontW(-size,0,0,0,400,0,0,0,1,0,0,5,0,wide::<32>(face).as_ptr());
    if font==0 {return;}
    let old=SelectObject(dc as usize,font as usize);
    let mut bounds=Rect{left:r.left+x,top:r.top,right:r.right,bottom:r.bottom};
    SetTextColor(dc,color);
    DrawTextW(dc,label,-1,&mut bounds,0x824);
    SelectObject(dc as usize,old);
    DeleteObject(font as usize);
}
unsafe fn draw(item:&Draw) {
    let i=(item.item-1) as usize;
    let dc=item.dc;
    let rect=&item.rect;
    let saved=SaveDC(dc);
    if saved==0 {return;}
    let scale=GetDeviceCaps(dc,90).clamp(96,768);
    let step=((rect.bottom-rect.top)/8).max(4);
    let selected=item.state&1!=0;
    let brush=GetStockObject(18);
    SetDCBrushColor(dc,0xffffff);
    FillRect(dc,rect,brush);
    if selected {
        SelectObject(dc as usize,brush as usize);
        SelectObject(dc as usize,GetStockObject(8) as usize);
        SetDCBrushColor(dc,0xfff2ea);
        RoundRect(dc,rect.left+step,rect.top+1,rect.right-step,rect.bottom-1,step*3,step*3);
    }
    SetBkMode(dc,1);
    text(dc,[GLYPHS[i],0].as_ptr(),rect,step*4,(scale*11+36)/72,"Segoe MDL2 Assets",0xd25f1d);
    text(dc,wide::<16>(LABELS[i]).as_ptr(),rect,step*10,(scale*14+48)/96,"Microsoft YaHei UI",
        if selected {0xd25f1d} else {0x492c16});
    RestoreDC(dc,saved);
}

#[no_mangle]
pub unsafe extern "system" fn qige_tray_menu()->H {
    let menu=CreatePopupMenu();
    if menu==0 {return 0;}
    let mut contrast=Contrast{size:mem::size_of::<Contrast>() as u32,flags:0,scheme:0};
    SystemParametersInfoW(0x42,contrast.size,&mut contrast,0);
    for (i,label) in LABELS.iter().enumerate(){
        let id=i+1;
        // Keep real menu strings for screen readers and high-contrast mode.
        if AppendMenuW(menu,0,id,wide::<16>(label).as_ptr())==0 {
            DestroyMenu(menu);
            return 0;
        }
        if contrast.flags&1==0 {
            let mut info:MenuItem=mem::zeroed();
            info.size=mem::size_of::<MenuItem>() as u32;
            info.mask=0x100;
            info.kind=0x100;
            SetMenuItemInfoW(menu,id as u32,0,&info);
        }
    }
    menu
}
unsafe fn popup(hwnd:H)->usize {
    let mut p=Point{x:0,y:0};
    if GetCursorPos(&mut p)==0 {return 0;}
    let menu=qige_tray_menu();
    if menu==0 {return 0;}
    SetForegroundWindow(hwnd);
    let command=TrackPopupMenuEx(menu,0x182,p.x,p.y,hwnd,0);
    PostMessageW(hwnd,0,0,0);
    DestroyMenu(menu);
    command as usize
}
unsafe extern "system" fn route(hwnd:H,msg:u32,w:usize,l:H,id:usize,receiver:usize)->H {
    if msg>=0xc000 && msg as usize==id {register(hwnd);return 0;}
    match msg {
        0x82=>{RemoveWindowSubclass(hwnd,route,id);}
        0x113 if w==RETRY=>{register(hwnd);return 0;}
        0x2c if l!=0=>{
            let m=&mut *(l as *mut Measure);
            if m.kind==1 && (1..=3).contains(&m.item) {
                let height=((dpi(hwnd)*19+48)/96) as u32;
                m.width=height*10;
                m.height=height*2;
                return 1;
            }
        }
        0x2b if l!=0=>{
            let item=&*(l as *const Draw);
            if item.kind==1 && (1..=3).contains(&item.item) {draw(item);return 1;}
        }
        CALLBACK if w==1=>{
            let command=match l {
                0x202=>4, // WM_LBUTTONUP toggles the panel
                0x205=>popup(hwnd),
                _=>0,
            };
            if command!=0 {PostMessageW(receiver as H,COMMAND,command,hwnd);}
            return 0;
        }
        _=>{}
    }
    DefSubclassProc(hwnd,msg,w,l)
}
#[no_mangle]
pub unsafe extern "system" fn qige_tray_open(receiver:H)->H {
    if receiver==0 {return 0;}
    let id=RegisterWindowMessageW(wide::<20>("TaskbarCreated").as_ptr()) as usize;
    if id==0 {return 0;}
    let hwnd=CreateWindowExW(0x80,STATIC.as_ptr(),ptr::null(),0x80000000,0,0,0,0,0,0,0,ptr::null_mut());
    if hwnd!=0 {
        if SetWindowSubclass(hwnd,route,id,receiver as usize)==0 {DestroyWindow(hwnd);return 0;}
        register(hwnd);
    }
    hwnd
}
#[no_mangle]
pub unsafe extern "system" fn qige_tray_close(hwnd:H) {
    if hwnd==0 {return;}
    KillTimer(hwnd,RETRY);
    Shell_NotifyIconW(2,&icon(hwnd));
    DestroyWindow(hwnd);
}
unsafe fn copy(dest:&mut [u16],src:*const u16) {
    if src.is_null(){return;}
    for i in 0..dest.len()-1 {
        let c=*src.add(i);
        if c==0 {break;}
        dest[i]=c;
    }
    let last=dest.len()-2;
    if (0xd800..=0xdbff).contains(&dest[last]) {dest[last]=0;}
}
#[no_mangle]
pub unsafe extern "system" fn qige_tray_info(hwnd:H,title:*const u16,body:*const u16,timeout:u32)->i32 {
    let mut data=icon(hwnd);
    data.flags=0x10;
    data.timeout=timeout;
    data.kind=1;
    copy(&mut data.title,title);
    copy(&mut data.info,body);
    Shell_NotifyIconW(1,&data)
}
