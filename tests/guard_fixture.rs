// Compiled only into the test helper. It cannot enumerate or alter the shell.
extern "system" {
    fn CreateWindowExA(style:u32,class:*const u8,name:*const u8,base:u32,x:i32,y:i32,w:i32,h:i32,
        parent:Window,menu:usize,instance:usize,param:usize)->Window;
}
use std::sync::atomic::{AtomicIsize,AtomicU32,Ordering};
use std::sync::Mutex;
static FLAGS:AtomicU32=AtomicU32::new(3);
static PRIMARY:AtomicIsize=AtomicIsize::new(0);
const SCREEN:[Rect;2]=[[0,0,2560,1440],[-1280,0,0,1024]];
const WORK:[Rect;2]=[[0,43,2560,1380],[-1280,0,-40,1024]];
const BAR:[Rect;2]=[[0,1380,2560,1440],[-40,0,0,1024]];
static AREAS:Mutex<[Rect;2]>=Mutex::new(WORK);
static WRITES:AtomicU32=AtomicU32::new(0);

fn locate(w:Window)->Option<(Window,Rect)> {
    let index=usize::from(w!=PRIMARY.load(Ordering::SeqCst));
    Some((index as Window+1,BAR[index]))
}
fn display(monitor:Window)->Option<(Rect,Rect)> {
    let index=monitor as usize-1;
    Some((*SCREEN.get(index)?,AREAS.lock().unwrap()[index]))
}
fn set_area(monitor:Window,area:Rect)->bool {
    let mut areas=AREAS.lock().unwrap();
    let index=monitor as usize-1;
    assert_ne!(areas[index],area);
    areas[index]=area;
    WRITES.fetch_add(1,Ordering::SeqCst);
    true
}

fn appbar(_:Window,state:Option<u32>)->u32 {
    if let Some(flags)=state { FLAGS.store(flags,Ordering::SeqCst); }
    FLAGS.load(Ordering::SeqCst)
}

fn enumerate(bars:&mut Vec<Window>) {
    if !bars.is_empty() {return;}
    for style in [0,LAYERED] {
        let w=unsafe { CreateWindowExA(style as u32,b"STATIC\0".as_ptr(),std::ptr::null(),
            0x80000000,0,0,30,10,0,0,0,0) };
        assert_ne!(w,0);
        if style==0 { PRIMARY.store(w,Ordering::SeqCst); }
        if style!=0 { assert_ne!(unsafe { SetLayeredWindowAttributes(w,0,190,2) },0); }
        bars.push(w);
    }
}

fn session()->io::Result<()> {
    let path=std::env::current_exe()?.with_extension("test.json");
    if path.exists() {return Err(io::ErrorKind::AlreadyExists.into());}
    let mut mask=Mask {path,..Mask::default()};
    assert_eq!(reserved_edge(SCREEN[0],WORK[0],[0,1379,2560,1440]),None);
    assert_eq!(reserved_edge(SCREEN[0],WORK[0],[0,1380,1280,1440]),None);
    assert_eq!(reserved_edge(SCREEN[0],[50,43,2560,1440],[0,0,50,1440]),Some(0));
    assert_eq!(reserved_edge(SCREEN[0],[0,43,2560,1440],[0,0,2560,43]),Some(1));
    mask.watch()?;
    assert_eq!(appbar(0,None),2);
    assert_eq!(mask.saved.len(),2);
    assert_eq!(mask.areas.len(),2);
    assert_eq!(*AREAS.lock().unwrap(),[[0,43,2560,1440],SCREEN[1]]);
    assert_eq!(WRITES.load(Ordering::SeqCst),2);
    let json=fs::read_to_string(&mask.path)?;
    assert!(json.contains(r#""UndoAutoHide":false,"RestoreAutoHide":true"#));
    assert!(json.contains(r#""Edge":3,"Before":1380"#) && json.contains(r#""Edge":2,"Before":-40"#));
    // If Explorer repeats the same reservation, never fight it on each tick.
    AREAS.lock().unwrap()[0]=WORK[0];
    for _ in 0..10 { mask.policy(appbar)?; }
    assert_eq!(WRITES.load(Ordering::SeqCst),2);
    AREAS.lock().unwrap()[0][1]=52;
    mask.policy(appbar)?;
    assert_eq!(WRITES.load(Ordering::SeqCst),3);
    assert_eq!(display(1).unwrap().1,[0,52,2560,1440]);
    // Keep another app's new reservation, restore only our bottom edge.
    AREAS.lock().unwrap()[0][1]=61;
    AREAS.lock().unwrap()[1][2]=-100;
    mask.restore(appbar)?;
    assert!(!mask.path.exists());
    assert_eq!(appbar(0,None),3);
    assert_eq!(WRITES.load(Ordering::SeqCst),4);
    assert_eq!(*AREAS.lock().unwrap(),[[0,61,2560,1380],[-1280,0,-100,1024]]);
    let (mut key,mut alpha,mut flags)=(0,0,0);
    unsafe {
        assert_eq!(GetWindowLongW(mask.bars[0],STYLE)&LAYERED,0);
        assert_ne!(GetLayeredWindowAttributes(mask.bars[1],&mut key,&mut alpha,&mut flags),0);
        assert_eq!((alpha,flags),(190,ALPHA));
    }
    Ok(())
}
