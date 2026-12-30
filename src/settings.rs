//! Settings page transitions, validation and ordered effects. No WPF objects or
//! mutable preferences cross this boundary. A failed write keeps the live state.
#[repr(C)]
pub struct Dock {
    scale:i32, material:i32, alignment:i32, offset:i32, opacity:i32,
    length:i32, hover:i32, duration:i32,
}

fn ranged(value:i32,default:i32,min:i32,max:i32)->i32 {
    if value==0 {default} else {value.clamp(min,max)}
}

#[no_mangle]
pub extern "system" fn qige_dock_settings(d:&mut Dock) {
    d.scale=ranged(d.scale,100,65,135);
    if !(0..=2).contains(&d.material) {d.material=2;}
    if !(0..=2).contains(&d.alignment) {d.alignment=0;}
    d.offset=d.offset.clamp(0,80);
    d.opacity=ranged(d.opacity,50,10,80);
    d.length=ranged(d.length,24,10,30);
    if !(0..=9).contains(&d.hover) {d.hover=0;}
    d.duration=ranged(d.duration,400,50,2000);
}

// Toggle bits in both snapshots: login, search scope, USB, taskbar.
// Event bits: any visual edit, login accessible, instance changed,
// missing mascot, changed group, invalid instance name, dock index stale.
#[repr(C)]
pub struct Draft {
    original:u32, current:u32, events:u32, old_key:u32, key:u32, old_mods:u32, mods:u32,
}
#[no_mangle]
pub extern "system" fn qige_settings(d:&Draft,page:i32)->u32 {
    let changed=d.original^d.current;
    let login=d.events&2!=0;
    let schedule=login && changed&1!=0;
    let rebind=d.old_key!=d.key || d.old_mods!=d.mods;
    let options=schedule || rebind || changed&2!=0 || d.events&4!=0;
    let pending=options || changed&12!=0 || d.events&1!=0;
    let mut result=0;
    if page<5 || pending {result|=1;} // show Apply
    if page==5 {result|=2;} // load cursors
    if page==1 {result|=4;} // check Everything
    if page==3 && d.events&64!=0 {result|=8;} // populate Dock
    if page!=2 {result|=16;} // finish island preview
    if rebind {result|=32;}
    if schedule || (login && d.current&1!=0 && rebind) {result|=64;}
    if changed&4!=0 {result|=128;} // USB watcher
    if options || d.events&16!=0 {result|=256;} // restore initial group and scope
    if d.events&8!=0 {result|=512;}
    if d.events&36==36 {result|=1024;}
    if matches!(page,1..=4|6) {result|=2048;} // shared preview artwork
    result
}

#[no_mangle]
pub extern "system" fn qige_selection(count:i32,selected:i32)->i32 {
    let mut result=0;
    if selected==1 {result|=1;}
    if selected>0 {result|=2;}
    if selected<count {result|=4;}
    result
}

// The window width gives an initial estimate until the actual content
// viewport (after DPI rounding, frame, sidebar and scrollbars) is measured.
#[no_mangle]
pub extern "system" fn qige_dock_columns(window:f64,viewport:f64)->i32 {
    let available=if viewport>0. {viewport} else {window-300.};
    (((available-18.)/84.) as i32).max(1)
}

// Page bits select visible WPF panes. Opening Dock alone does not need
// an alphabet index, login task, search controls or an Island editor.
#[no_mangle]
pub extern "system" fn qige_bind_page(page:i32,event:i32,ready:i32)->i32 {
    if !(0..=6).contains(&page) {return 0;}
    let mut bits=1<<page;
    if ready==0 {
        bits|=if page==3 && event==0 {128} else {256};
    }
    bits
}

#[no_mangle]
pub extern "system" fn qige_settings_size(width:f64,height:f64)->i32 {
    (if height<530. {31} else {40}) | if width<730. {256} else {0}
}

// Convert saved values to the ranges and option indices of the appearance
// controls. Loading a form must not rewrite the saved preferences.
#[repr(C)]
pub struct Appearance {fit:i32,opacity:i32,transparency:i32,theme:i32}
#[no_mangle]
pub extern "system" fn qige_appearance_controls(form:&mut Appearance) {
    form.fit=form.fit.clamp(0,2);
    form.opacity=form.opacity.clamp(0,100);
    form.transparency=form.transparency.clamp(0,100);
    form.theme=match form.theme {0=>1,1=>2,_=>0}; // system, light, dark
}

extern "system" {
    fn RegGetValueW(key:isize,sub:*const u16,value:*const u16,flags:u32,kind:*mut u32,
        data:*mut u32,len:*mut u32)->i32;
}
#[no_mangle]
pub unsafe extern "system" fn qige_dark_apps()->i32 {
    let mut path=[0u16;72];
    let mut name=[0u16;20];
    for (c,b) in path.iter_mut().zip(br"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize") {*c=*b as u16;}
    for (c,b) in name.iter_mut().zip(b"AppsUseLightTheme") {*c=*b as u16;}
    let mut value=1;
    let mut size=4;
    let status=RegGetValueW(-2147483647,path.as_ptr(),name.as_ptr(),0x10,core::ptr::null_mut(),&mut value,&mut size);
    (status==0 && value==0) as i32
}
