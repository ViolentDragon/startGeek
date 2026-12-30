//! Sender identification and routing shared by Island, taskbar, Dock and bar.
//! The Windows listener keeps notification titles and bodies in the host.
use core::slice;
type H=isize;
#[repr(C)]
#[derive(Default)]
struct Rect { left:i32, top:i32, right:i32, bottom:i32 }
#[repr(C)]
struct Monitor { size:u32, bounds:Rect, work:Rect, flags:u32 }
extern "system" {
    fn SHQueryUserNotificationState(state:&mut u32)->i32;
    fn GetShellWindow()->H;
    fn GetClientRect(window:H,rect:&mut Rect)->i32;
    fn ClientToScreen(window:H,point:&mut [i32;2])->i32;
    fn MonitorFromWindow(window:H,mode:u32)->H;
    fn GetMonitorInfoW(monitor:H,info:&mut Monitor)->i32;
    fn GetClassNameW(window:H,buf:*mut u16,size:i32)->i32;
}
#[no_mangle]
pub unsafe extern "system" fn qige_quiet(window:H)->i32 {
    let mut state=0;
    if SHQueryUserNotificationState(&mut state)==0 && matches!(state,1|3|4) {return 1;}
    if window==0 || window==GetShellWindow() {return 0;}
    let mut rect=Rect::default();
    let mut pos=[0;2];
    if GetClientRect(window,&mut rect)==0 || ClientToScreen(window,&mut pos)==0 {return 0;}
    let mut info=Monitor{size:core::mem::size_of::<Monitor>() as u32,bounds:Rect::default(),work:Rect::default(),flags:0};
    if GetMonitorInfoW(MonitorFromWindow(window,2),&mut info)==0 {return -1;}
    let b=info.bounds;
    if pos[0]>b.left || pos[1]>b.top || pos[0].saturating_add(rect.right)<b.right ||
        pos[1].saturating_add(rect.bottom)<b.bottom {return 0;}
    let mut class=[0u16;64];
    let n=GetClassNameW(window,class.as_mut_ptr(),64) as usize;
    let name=&class[..n];
    (!name.iter().copied().eq("WorkerW".encode_utf16()) && !name.iter().copied().eq("Progman".encode_utf16())) as i32
}

fn upper(c:u16)->u16 {if (97..=122).contains(&c) {c-32} else {c}}
fn matches(s:&[u16],label:&str)->bool {
    s.iter().copied().map(upper).eq(label.encode_utf16())
}

// Negative result falls back to invariant casing in the CLR for non-ASCII
// alphabets. Match basenames, never arbitrary substrings of a message.
#[no_mangle]
pub unsafe extern "system" fn qige_sender(text:*const u16,len:i32)->i32 {
    if text.is_null() || len<=0 {return 0;}
    let mut name=slice::from_raw_parts(text,len as usize);
    if name.len()>=4 && matches(&name[name.len()-4..],".EXE") {
        name=&name[..name.len()-4];
        let start=name.iter().rposition(|&c|c==47 || c==92).map_or(0,|i|i+1);
        name=&name[start..];
    }
    if name.iter().any(|&c| c>127 && !(0x4e00..=0x9fff).contains(&c) && c!=0xb7) {return -1;}
    const GROUPS:[&[&str];12]=[
        &["微信","WEIXIN","WECHAT"], &["QQ","QQNT","腾讯QQ","TENCENT QQ"], &["TIM"],
        &["企业微信","WXWORK","WECOM","WECHAT WORK"], &["飞书","FEISHU","LARK"], &["钉钉","DINGTALK"],
        &["MICROSOFT TEAMS","MS-TEAMS","TEAMS"], &["TELEGRAM","TELEGRAM DESKTOP"],
        &["SLACK"], &["DISCORD"], &["WHATSAPP"],
        &["启格","启格 · 软件收纳","QIGE","QIGE.LAUNCHER","QIGELAUNCHER"]
    ];
    GROUPS.iter().position(|labels|labels.iter().any(|s|matches(name,s))).map_or(0,|i|i as i32+1)
}

// An OS toast supersedes a flash within six seconds. Taskbar flashes
// from a burst share one arrival unless midnight passed.
#[no_mangle]
pub extern "system" fn qige_arrival(ticks:i64,previous:i64,same_day:i32,toast:i32)->i32 {
    let delta=ticks.saturating_sub(previous);
    if toast!=0 {return (delta<=60_000_000) as i32;}
    (delta>=0 && (same_day==0 || delta>=40_000_000)) as i32
}

// Outcome: 0 stale, 1 retained in today's snapshot, 2 also visible.
#[no_mangle]
pub extern "system" fn qige_notice(created:i64,since:i64,cutoff:i64,flags:u32)->i32 {
    if flags&3!=0 || created<since {return 0;} // update or other day
    if flags&28!=0 || created<=cutoff {return 1;} // self, browser, read, cleared
    2
}

// One destination per app. A merged top bar never shows an extra card.
// Calendar entries keep their own identity, even with running apps enabled.
#[no_mangle]
pub extern "system" fn qige_route_hint(flags:u32)->u32 {
    let bar=flags&1!=0;
    let visible=flags&8!=0;
    let folded=flags&16!=0;
    if bar && flags&2!=0 && flags&4==0 {return 1;}
    let mut result=if folded {2} else {0};
    if folded && bar {result|=4;} else if !visible {result|=8;}
    if visible && flags&32!=0 {result|=16;}
    result
}
