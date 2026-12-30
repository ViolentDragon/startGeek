//! Launcher UI policy. WPF supplies logical dimensions, focus and key state.
//! No heap allocations or host object references cross a frame.
use core::slice;
extern "C" { fn floor(x:f64)->f64; }

// Login has no foreground work unless the early hotkey was pressed. During
// interactive startup the first frame gets its own dispatcher turn. Keep shell
// recovery and reserved work areas ahead of the panel when they affect bounds.
#[no_mangle]
pub extern "system" fn qige_startup(visible:i32, work_area:i32, phase:i32)->i32 {
    const SHOW:i32=1;
    const DOCK:i32=2;
    const ISLAND:i32=3;
    const UPDATE:i32=4;
    const RESERVE:i32=5;
    let plan=if visible==0 {[ISLAND,DOCK,UPDATE,0,0]}
        else if work_area!=0 {[RESERVE,SHOW,ISLAND,DOCK,UPDATE]}
        else {[SHOW,ISLAND,DOCK,UPDATE,0]};
    plan.get(phase as usize).copied().unwrap_or(0)
}

#[repr(C)]
#[derive(Default)]
pub struct Panel {
    pub mode:i32, pub flags:i32, pub group_row:i32, pub search_row:i32, pub group_inset:i32,
    pub search_start:i32, pub search_end:i32, pub status_end:i32, pub visible:i32,
}
#[no_mangle]
pub extern "system" fn qige_panel(p:&mut Panel) {
    let top=p.mode==1;
    let side=p.mode==2;
    let tabs=p.flags&1!=0;
    let auto=p.flags&2!=0;
    let global=p.flags&4!=0;
    let search=p.flags&8!=0;
    let gear=p.flags&16!=0;
    p.visible=(tabs && !global && p.mode!=3 && (p.mode!=0 || auto)) as i32;
    let pager=if gear {194} else {150};
    p.group_row=if top {0} else if side {1} else {2};
    p.search_row=if top && tabs {2} else {0};
    p.group_inset=if side {0} else if search && !top {pager} else {48};
    p.search_start=if p.search_row==2 {96} else {52};
    p.search_end=if p.search_row==2 {pager} else {52};
    p.status_end=if gear {54} else {14};
}

#[repr(C)]
#[derive(Default)]
pub struct Viewport {
    pub width:f64, pub height:f64, pub row_height:f64,
    pub count:i32, pub top:i32, pub columns:i32, pub rows:i32, pub last:i32,
    pub page:i32, pub pages:i32, pub first:i32, pub visible:i32,
}
#[no_mangle]
pub extern "system" fn qige_viewport(v:&mut Viewport) {
    if v.width>0. && v.height>0. && v.row_height>0. {
        v.columns=((v.width/132.) as i32).max(1);
        v.rows=(((v.height-2.)/v.row_height) as i32).max(1);
    }
    let (columns,rows,count)=(v.columns.max(1),v.rows.max(1),v.count.max(0));
    v.last=if count==0 {0} else {((count-1)/columns+1-rows).max(0)};
    v.top=v.top.clamp(0,v.last);
    let capacity=columns.saturating_mul(rows);
    v.pages=(count-1).max(0)/capacity+1;
    v.page=if v.top==v.last {v.pages} else {v.top/rows+1};
    v.first=v.top*columns;
    v.visible=(count-v.first).min(capacity);
}

// Keep the complete selection path in one place, including empty pages,
// editing shortcuts, composition and keyboard activation of real buttons.
// Input keys use Win32 VK values. Modifier bits match WPF ModifierKeys.
#[no_mangle]
pub extern "system" fn qige_key(key:i32,modifiers:i32,flags:i32)->i32 {
    let grid=flags&1!=0;
    let editing=flags&2!=0;
    let results=flags&4!=0;
    let button=flags&8!=0;
    let query=flags&16!=0;
    let search=flags&32!=0;
    let filtered=flags&64!=0;
    let empty=flags&128!=0;
    let repeated=flags&256!=0;
    if flags&512!=0 {return if key==27 {2} else {1};} // drag
    if key==116 && modifiers==0 {return if repeated {1} else {3};}
    if flags&1024!=0 {return 0;} // IME
    if grid {
        match (key,modifiers) {
            (8,0)=>return 4, (46,0)=>return 5,
            (86,2)|(45,4)=>return 6, _=>()
        }
    }
    match key {
        27=>return if filtered {7} else if search {8} else {9},
        70|79 if modifiers==2=>return if repeated {1} else if key==79 {10} else {11},
        13 if grid || editing || (results && !button)=>return 12,
        38|40 if modifiers==0 && editing && query && search=>return 13,
        _=>()
    }
    if empty || !(grid || editing || results) {return 0;}
    match key {
        34=>14,33=>15,37|39 if editing && query=>0,37=>16,39=>17,38=>18,40=>19,_=>0
    }
}

extern "system" {
    fn WideCharToMultiByte(page:u32,flags:u32,input:*const u16,count:i32,
        output:*mut u8,size:i32,default_char:usize,used_default:usize)->i32;
}

// GB2312 level 1 is ordered by pinyin. Keep the conversion buffers local:
// importing thousands of apps must not create two heap arrays per name.
#[no_mangle]
pub extern "system" fn qige_pinyin(first:u16)->i32 {
    const LOWER:[u16;23]=[
        0xb0a1,0xb0c4,0xb2c0,0xb4ed,0xb6e9,0xb7a1,0xb8c0,0xb9fd,0xbbf6,0xbfa5,0xc0ab,0xc2e7,
        0xc4c2,0xc5b5,0xc5bd,0xc6d9,0xc8ba,0xc8f5,0xcbf9,0xcdd9,0xcef3,0xd1b8,0xd4d0,
    ];
    const LETTERS:&[u8;23]=b"ABCDEFGHJKLMNOPQRSTWXYZ";
    if !(0x4e00..=0x9fff).contains(&first) {return 0;}
    let mut bytes=[0u8;2];
    let len=unsafe {WideCharToMultiByte(936,0,&first,1,bytes.as_mut_ptr(),2,0,0)};
    if len==0 {return -1;}
    let code=u16::from_be_bytes(bytes);
    if len!=2 || bytes[1]<0xa1 || !(LOWER[0]..=0xd7f9).contains(&code) {return 0;}
    let at=LOWER.partition_point(|&b| b<=code)-1;
    (LETTERS[at]-b'A'+1) as i32
}

// Common first-letter filter and keyboard availability; ordinal positions
// preserve the current result order, including fresh items and custom pins.
#[no_mangle]
pub unsafe extern "system" fn qige_initials(initials:*const u8,count:i32,selected:i32,
    output:*mut i32,available:&mut u32)->i32 {
    if count<0 || !(0..=26).contains(&selected) || (count>0 && initials.is_null()) {return -1;}
    *available=0;
    if count==0 {return 0;}
    if selected!=0 && output.is_null() {return -1;}
    let mut n=0;
    for (i,&c) in slice::from_raw_parts(initials,count as usize).iter().enumerate() {
        if (1..=26).contains(&c) {*available|=1_u32<<(c-1);}
        if selected==0 {n+=1;}
        else if c==selected as u8 { *output.add(n)=i as i32; n+=1; }
    }
    n as i32
}

// Project the measured controls onto the horizontal or vertical information
// bar. Negative extents mean that a component is disabled by the user.
#[repr(C)]
pub struct Bar {
    length:f64, app:f64, status:f64, input:f64, performance:f64, alerts:f64, clock:f64,
    time:f64, running:f64, weather:f64, news:f64, near:f64, far:f64,
    vertical:i32, align:i32, date:i32, show_performance:i32, show_clock:i32,
    slot:f64, status_at:f64, input_at:f64, counters_at:f64, alert_at:f64,
    clock_at:f64, weather_at:f64, news_at:f64, date_space:f64, weather_space:f64, news_space:f64,
}
fn reminders(b:&Bar,end:f64,min:f64)->f64 {
    if b.alerts<=0. {return end;}
    let mut start=end-b.alerts;
    if b.near<end && b.far>start && b.near-b.alerts-5.>=min {start=b.near-b.alerts-5.;}
    start.max(min)
}
#[no_mangle]
pub unsafe extern "system" fn qige_bar(b:&mut Bar) {
    let mut left=8.;
    let right=b.length-8.;
    b.status_at=right-b.status.max(0.);
    b.input_at=b.status_at-b.input.max(0.);
    let bottom=b.align==2;
    if b.vertical!=0 {
        let slot=floor((b.length-72.-b.alerts-b.running)/10.).clamp(20.,36.);
        b.slot=slot;
        if b.app>=0. {left+=slot;}
        b.weather_at=left;
        if b.weather>=0. {left+=slot;}
        b.news_at=left;
        if b.news>=0. {left+=slot;}
        b.counters_at=b.input_at-b.performance.max(0.);
        let clock=b.clock.max(0.);
        let end=b.counters_at-if bottom {clock} else {0.};
        b.alert_at=reminders(b,end,left+if bottom {0.} else {clock});
        b.clock_at=left.max(if bottom {end} else if b.align==1 {left}
            else {((b.length-clock)/2.).min(b.alert_at-clock)});
        return;
    }
    left+=b.app.max(0.);
    let required=b.time+b.alerts+b.running+if b.date!=0 {78.} else {0.};
    let fits=b.performance>=0. && b.input_at-left>=b.performance+required;
    b.show_performance=fits as i32;
    let perf=if fits {b.performance} else {0.};
    let room=b.input_at-perf-left;
    b.date_space=floor(room-b.time-b.alerts-b.running);
    b.show_clock=(b.clock>=0. && room>=b.clock+b.alerts) as i32;
    let clock=if b.show_clock!=0 {b.clock} else {0.};
    let end=b.input_at-if bottom {clock} else {0.};
    b.alert_at=reminders(b,end,left+perf+if bottom {0.} else {clock});
    b.counters_at=b.alert_at-perf;
    let mut right=b.counters_at;
    if clock>0. {
        if b.align==1 { b.clock_at=left;left+=clock; }
        else if bottom {b.clock_at=end;}
        else {
            right=left.max((left+b.running).max((b.length-clock)/2.).min(right-clock));
            b.clock_at=right;
        }
    }
    right-=b.running;
    b.weather_at=left;
    b.weather_space=right-left-if b.news>=0. && right-left>=88. {44.} else {0.};
    if b.weather>=0. && b.weather_space>=40. { left+=b.weather; }
    b.news_at=left;
    b.news_space=right-left;
}
