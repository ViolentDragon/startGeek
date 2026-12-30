//! Geometry is in WPF device independent units except the physical taskbar gap.
use core::slice;
extern "C" { fn floor(x:f64)->f64; fn ceil(x:f64)->f64; fn nearbyint(x:f64)->f64; }

#[no_mangle]
pub extern "system" fn qige_edge(left:f64,top:f64,right:f64,bottom:f64) -> i32 {
    if left.min(right)<top.min(bottom) { if left<right {0} else {2} }
    else if top<bottom {1} else {3}
}

#[no_mangle]
pub extern "system" fn qige_anchor(edge:i32, along:f64, dx:f64, dy:f64, x:&mut f64, y:&mut f64) {
    *x=dx.max(0.)*match edge { 0=>0., 2=>1., _=>along };
    *y=dy.max(0.)*match edge { 1=>0., 3=>1., _=>along };
}

#[repr(C)]
#[derive(PartialEq,Clone,Copy)]
pub struct Rect { x:i32, y:i32, w:i32, h:i32 }

#[no_mangle]
pub extern "system" fn qige_gap(screen:Rect,work:Rect,bar:Rect,mut client:Rect,flags:i32) -> i32 {
    let bottom=screen.y+screen.h;
    if work.y+work.h!=bottom || bar.x>screen.x || bar.x+bar.w<screen.x+screen.w ||
        bar.y<screen.y+screen.h/2 || bar.y>bottom || bar.y+bar.h<bottom { return 0; }
    let gap=bottom-client.y-client.h;
    if !(1..=2).contains(&gap) || client.h<=0 { return 0; }
    client.h+=gap;
    if flags&1!=0 && client==work || flags&2!=0 && client==screen { gap } else { 0 }
}

#[repr(C)]
#[derive(Clone,Copy,Default)]
pub struct Span { start:f64,end:f64 }

// Insertion sort is linear for an already ordered strip. Write packed positions
// directly to the host's scratch buffer, then right-align if both groups fit.
#[no_mangle]
pub unsafe extern "system" fn qige_layout(blocks:*mut Span,n:i32,length:f64,slot:f64,
    left:i32,right:i32,positions:*mut f64,limits:&mut Span,packed:&mut i32) -> i32 {
    if blocks.is_null() || positions.is_null() || n<0 || left<0 || right<0 ||
        slot<=0. || !length.is_finite() { return -1; }
    let spans=slice::from_raw_parts_mut(blocks,n as usize);
    let output=slice::from_raw_parts_mut(positions,left as usize+right as usize);
    for i in 1..spans.len() {
        let block=spans[i];
        let mut p=i;
        while p>0 && spans[p-1].start>block.start { spans[p]=spans[p-1]; p-=1; }
        spans[p]=block;
    }
    let (mut first,mut last)=(Span::default(),Span::default());
    let mut used=0;
    let mut start:f64=8.;
    for i in 0..=spans.len() {
        let end=if i==spans.len() { length-8. } else { (length-8.).min(floor(spans[i].start)) };
        if end-start>=slot {
            last=Span{start,end};
            if used==0 { first=last; }
            let count=(((end-start)/slot) as usize).min(output.len()-used);
            for j in 0..count { output[used+j]=start+j as f64*slot; }
            used+=count;
        }
        if i<spans.len() { start=start.max(ceil(spans[i].end)); }
    }
    *limits=Span{start:first.start,end:last.end};
    *packed=(used<output.len() ||
        left>0 && first.start+left as f64*slot>first.end.min(length/2.) ||
        right>0 && last.end-right as f64*slot<last.start.max(length/2.)) as i32;
    if *packed==0 {
        for i in 0..right as usize { output[left as usize+i]=last.end-(right as usize-i) as f64*slot; }
    }
    used as i32
}

#[repr(C)]
struct Memory { size:u32,load:u32,values:[u64;7] }
extern "system" {
    fn GlobalMemoryStatusEx(status:*mut Memory)->i32;
    fn GetSystemTimes(idle:*mut i64,kernel:*mut i64,user:*mut i64)->i32;
}

#[no_mangle]
pub unsafe extern "system" fn qige_performance(flags:i32,last_idle:&mut i64,last_total:&mut i64,
    cpu:&mut i32,ram:&mut i32) {
    let (mut idle,mut kernel,mut user)=(0,0,0);
    if flags&1!=0 && GetSystemTimes(&mut idle,&mut kernel,&mut user)!=0 {
        let total=kernel+user;
        if *last_total==0 || total<*last_total { *cpu=-1; }
        else if total>*last_total {
            let usage=1.-(idle-*last_idle) as f64/(total-*last_total) as f64;
            *cpu=nearbyint(100.*usage.clamp(0.,1.)) as i32;
        }
        *last_idle=idle;
        *last_total=total;
    } else { *last_total=0; *cpu=-1; }
    let mut status=Memory{size:core::mem::size_of::<Memory>() as u32, load:0,values:[0;7]};
    *ram=if flags&2!=0 && GlobalMemoryStatusEx(&mut status)!=0 { status.load as i32 } else { -1 };
}
