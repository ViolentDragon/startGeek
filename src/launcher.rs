//! Entry coordination and the launcher's navigation/drag policy. The WPF host
//! owns the wait handle and translates results into controls on the dispatcher.
use core::ffi::c_void;
extern "system" {
    fn CreateEventW(attrs:usize,manual:i32,initial:i32,name:*const u16)->*mut c_void;
    fn SetEvent(event:*mut c_void)->i32;
    fn GetLastError()->u32;
    fn CloseHandle(handle:*mut c_void)->i32;
}

#[no_mangle]
pub unsafe extern "system" fn qige_start(name:*const u16,startup:i32,handle:&mut *mut c_void)->i32 {
    let wake=CreateEventW(0,0,0,name);
    if wake.is_null() { return -1; }
    if GetLastError()==183 {
        // Duplicate login tasks must not steal focus. A shortcut click toggles.
        if startup==0 { SetEvent(wake); }
        CloseHandle(wake);
        return 0;
    }
    *handle=wake;
    1
}

#[no_mangle]
pub extern "system" fn qige_shortcut(modifiers:u32,key:u32)->i32 {
    // Reserve F12 globally and unmodified F5 for settings.
    (modifiers<=15 && (1..255).contains(&key) && key!=0x7b &&
        (modifiers!=0 || ((0x70..=0x87).contains(&key) && key!=0x74))) as i32
}

#[repr(C)]
pub struct Grid {
    count:i32, columns:i32, rows:i32, top:i32, selection:i32,
}

#[no_mangle]
pub extern "system" fn qige_navigate(grid:&mut Grid,action:i32,step:i32) {
    if grid.columns<=0 || grid.rows<=0 || grid.count<=0 {
        grid.top=0;
        grid.selection=0;
        return;
    }
    let last=((grid.count-1)/grid.columns+1-grid.rows).max(0);
    match action {
        0=>grid.top=(grid.selection/grid.columns).clamp(0,last),
        1=>{
            grid.selection=grid.selection.saturating_add(step).clamp(0,grid.count-1);
            let line=grid.selection/grid.columns;
            grid.top=grid.top.clamp((line-grid.rows+1).max(0),line.min(last));
        }
        _=>{
            let page=if step>0 {grid.top/grid.rows+1} else {(grid.top-1)/grid.rows};
            grid.top=(page*grid.rows).clamp(0,last);
            grid.selection=grid.top*grid.columns;
        }
    }
}

#[repr(C)]
pub struct Tile {x:f64,y:f64,width:f64,height:f64}

#[no_mangle]
pub unsafe extern "system" fn qige_drop(tiles:*const Tile,count:i32,x:f64,y:f64,after:&mut i32)->i32 {
    if tiles.is_null() || count<=0 {return -1;}
    let mut target=-1;
    for (i,tile) in core::slice::from_raw_parts(tiles,count as usize).iter().enumerate() {
        if tile.width<0. {continue;}
        target=i as i32;
        *after=1;
        if y>=tile.y+tile.height {continue;}
        if y<tile.y || x<tile.x+tile.width*0.5 { *after=0;break; }
        if x<=tile.x+tile.width {break;}
    }
    target
}

#[no_mangle]
pub extern "system" fn qige_scroll(x:f64,y:f64,width:f64,height:f64)->i32 {
    if x<0. || y<0. || x>width || y>height {0}
    else if y<20. {-1} else if y>height-20. {1} else {0}
}
