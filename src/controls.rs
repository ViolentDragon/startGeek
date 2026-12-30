//! State and input for repeated UI controls. The host owns the drawing
//! resources. No managed pointer is held across a control update.
#[repr(C)]
pub struct Alphabet {enabled:u32, selected:i32, columns:i32, dirty:u32}
const LETTERS:u32=(1<<26)-1;
pub const COLORS:[u32;26]=[
    0xe51b58,0xe6223c,0xdf3618,0xce5000,0xb76700,0x968000,0x638900,0x328e16,0x039044,
    0x008d61,0x008878,0x008494,0x007eb4,0x0075d5,0x1464ed,0x3151f5,0x5142f0,0x6937e8,
    0x852be0,0x9b23d5,0xb11dc6,0xc416b0,0xd21099,0xdc0f83,0xe01470,0xe51863,
];

#[no_mangle]
pub extern "system" fn qige_alphabet(bar:&mut Alphabet,filter:i32,event:i32,value:u32,height:f64)->i32 {
    match event {
        0=>{ // list replaced: update only controls whose availability changed
            bar.dirty=bar.enabled^(value&LETTERS);
            bar.enabled=value&LETTERS;
        }
        1=>bar.columns=if filter==0 && height<240. {3} else if height<390. {2} else {1},
        2 if value<=26=>bar.selected=value as i32,
        3 if (1..=26).contains(&value) && bar.enabled&(1<<(value-1))!=0=>{
            // Selecting the current filter a second time clears it. Jump mode
            // never toggles, even for repeated clicks on the same letter.
            return if filter!=0 && bar.selected==value as i32 {0} else {value as i32};
        }
        4 if value<26=>return COLORS[value as usize] as i32,
        _=>return -1,
    }
    0
}

// Pins are identified by their original index. The three optional end
// controls follow in tray / quick settings / running-app order.
#[no_mangle]
pub unsafe extern "system" fn qige_dock_nodes(pins:i32,hidden:u32,out:*mut i32,capacity:i32)->i32 {
    if pins<0 || pins>i32::MAX-3 || capacity<pins+3 || out.is_null(){return -1;}
    for i in 0..pins {out.add(i as usize).write(i);}
    let mut used=pins;
    for i in 0..3 {
        if hidden&(1<<i)==0 {out.add(used as usize).write(-1-i);used+=1;}
    }
    used
}

// Bit 3 invokes the action. The low three bits close other popups before
// invoking it. Preserve the anchor's own popup for its toggle handler.
#[no_mangle]
pub extern "system" fn qige_dock_click(dragging:i32,open:u32,anchor:u32)->u32 {
    if dragging!=0 {0} else {8|(open & !anchor & 7)}
}

#[repr(C)]
pub struct Island {attached:i32,header:i32,rotation:i32,radius:i32,parked:i32,shoulders:i32}
#[no_mangle]
pub extern "system" fn qige_island_controls(output:&mut Island,at_edge:i32,expanded:i32,anchor:i32) {
    let open=expanded!=0;
    let side=if (0..=3).contains(&anchor){anchor}else{1};
    let parked=at_edge!=0 && !open;
    let attached=!parked && (at_edge!=0 || anchor>=0);
    output.parked=parked as i32;
    output.attached=if attached {side} else {-1};
    output.header=if side==3 {3} else {1};
    output.rotation=match side {0=>-90,2=>90,3=>180,_=>0};
    output.radius=if !open {24} else if attached {28} else {30};
    output.shoulders=(open && attached && (side==1 || side==3)) as i32;
}

// The expansion transition is idempotent, but a collapse request must
// always cancel any pending pet drag.
#[no_mangle]
pub extern "system" fn qige_island_expand(current:i32,expand:i32,usb:i32)->u32 {
    if expand==current {return if expand==0 {1} else {0};}
    if expand!=0 {2|4|(2<<8)} else {1|2|8|(if usb!=0 {16} else {0})|(6<<8)}
}

// Only named controls in the window's own name scope enter this router.
// A disabled or stale command must not perform a library edit.
#[no_mangle]
pub unsafe extern "system" fn qige_button(surface:i32,name:*const u16,len:i32,selected:i32)->i32 {
    if name.is_null() || !(1..=24).contains(&len) {return 0;}
    let mut key=[0;24];
    for i in 0..len as usize {
        let ch=*name.add(i);
        if ch>127 {return 0;}
        key[i]=ch as u8;
    }
    match (surface,&key[..len as usize]) {
        (0,b"SettingsButton")=>1, (0,b"CloseButton")=>2,
        (0,b"PrevPage")=>3, (0,b"NextPage")=>4,
        (0,b"EmptyAction")=>5, (0,b"ClearButton")=>6,
        (1,b"ClearFilter")=>7, (1,b"SelectEntries")=>8,
        (1,b"ManageGroups")=>9, (1,b"EditEntry") if selected==1=>10,
        (1,b"MoveEntries") if selected>0=>11,
        (1,b"RemoveEntry") if selected>0=>12,
        (1,b"ScanFolder")=>13, (1,b"AddFile")=>14, (1,b"ImportMenu")=>15,
        (2,b"IslandToggle")=>16, (2,b"NotificationAccess")=>17,
        (2,b"ClearNotices")=>18, (2,b"OpenPhone")=>19,
        (2,b"SystemNotifications")=>20, (2,b"OpenIslandPrompt")=>21,
        _=>0,
    }
}

// Navigation is measured even when hidden in search mode. Keep the rail
// available after filtering down to a single page so the filter can be reset.
#[no_mangle]
pub extern "system" fn qige_panel_controls(top:i32,last:i32,search:i32,filtered:i32)->u32 {
    let overflow=last>0;
    let mut flags=0;
    if overflow || filtered!=0 {flags|=1;}
    if search!=0 {flags|=if overflow {2} else {4};}
    if top>0 {flags|=8;}
    if top<last {flags|=16;}
    flags
}
