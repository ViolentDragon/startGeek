//! Shell work-area reservation for the top bar, in physical desktop pixels.
//! Calls can synchronously deliver further window messages. Do not borrow
//! state across a call to Explorer, and invalidate ownership before removal.
use core::mem;
type H=isize;
type Send=unsafe extern "system" fn(u32,*mut Data)->usize;
const CALLBACK:u32=0x8000+175;

#[derive(Clone,Copy,Default,PartialEq)]
#[repr(C)]
pub struct Rect {left:i32,top:i32,right:i32,bottom:i32}
impl Rect {
    fn valid(self,edge:u32,t:i32)->bool {
        let width=self.right as i64-self.left as i64;
        let height=self.bottom as i64-self.top as i64;
        width>0 && height>0 && (if edge&1==0 {width} else {height})>t as i64
    }
}
#[repr(C)]
#[derive(Default)]
pub struct State {owner:H,requested:Rect,allocated:Rect}
#[repr(C)]
pub struct Data {size:u32,window:H,callback:u32,edge:u32,bounds:Rect,param:H}
extern "system" {fn SHAppBarMessage(op:u32,data:*mut Data)->usize;}

fn message(window:H,edge:u32)->Data {
    Data{size:mem::size_of::<Data>() as u32,window,callback:CALLBACK,edge,
        bounds:Rect::default(),param:0}
}
unsafe fn release(state:*mut State,send:Send,edge:u32) {
    let owner=(*state).owner;
    if owner!=0 {
        state.write(State::default());
        send(1,&mut message(owner,edge));
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_appbar_reserve(state:*mut State,shell:Option<Send>,
        window:H,edge:u32,screen:&Rect,thickness:i32)->i32 {
    let send=shell.unwrap_or(SHAppBarMessage);
    if (*state).owner!=window {release(state,send,edge);}
    if window==0 || edge>3 || thickness<=0 || !screen.valid(edge,thickness) {
        release(state,send,edge);
        return 0;
    }
    let mut info=message(window,edge);
    if (*state).owner==0 {
        if send(0,&mut info)==0 {return 0;}
        (*state).owner=window;
    }
    // Query with the monitor, not the work area containing our own reservation.
    info.bounds=*screen;
    if send(2,&mut info)!=0 && (*state).owner==window && info.bounds.valid(edge,thickness) {
        let r=&mut info.bounds;
        match edge {
            0=>r.right=r.left+thickness,
            1=>r.bottom=r.top+thickness,
            2=>r.left=r.right-thickness,
            _=>r.top=r.bottom-thickness
        }
        let next=*r;
        if next==(*state).requested {return 1;}
        if send(3,&mut info)!=0 && (*state).owner==window && info.bounds.valid(edge,0) {
            (*state).requested=next;
            (*state).allocated=info.bounds;
            return 1;
        }
    }
    if (*state).owner==window {release(state,send,edge);}
    0
}

#[no_mangle]
pub unsafe extern "system" fn qige_appbar_event(state:*mut State,shell:Option<Send>,
        edge:u32,msg:u32,param:H,created:u32)->i32 {
    if created!=0 && msg==created {
        // After Explorer restarts there is no registration to release.
        state.write(State::default());
        return 1;
    }
    if msg==0x7e {(*state).requested=Rect::default();return 1;}
    let owner=(*state).owner;
    if owner==0 {return 0;}
    match msg {
        CALLBACK=>return (param==1) as i32,
        6 | 0x47=>{
            let send=shell.unwrap_or(SHAppBarMessage);
            send(if msg==6 {6} else {9},&mut message(owner,edge));
        }
        _=>{}
    }
    0
}
