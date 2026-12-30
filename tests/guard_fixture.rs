// Compiled only into the test helper. It cannot enumerate or alter the shell.
extern "system" {
    fn CreateWindowExA(style:u32,class:*const u8,name:*const u8,base:u32,x:i32,y:i32,w:i32,h:i32,
        parent:Window,menu:usize,instance:usize,param:usize)->Window;
}
use std::sync::atomic::{AtomicU32,Ordering};
static FLAGS:AtomicU32=AtomicU32::new(2);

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
        if style!=0 { assert_ne!(unsafe { SetLayeredWindowAttributes(w,0,190,2) },0); }
        bars.push(w);
    }
}

fn session()->io::Result<()> {
    let path=std::env::current_exe()?.with_extension("test.json");
    if path.exists() {return Err(io::ErrorKind::AlreadyExists.into());}
    let mut mask=Mask {path,..Mask::default()};
    mask.watch()?;
    assert_eq!(appbar(0,None),3);
    assert_eq!(mask.saved.len(),2);
    assert!(mask.path.exists());
    mask.restore(appbar)?;
    assert!(!mask.path.exists());
    assert_eq!(appbar(0,None),2);
    let (mut key,mut alpha,mut flags)=(0,0,0);
    unsafe {
        assert_eq!(GetWindowLongW(mask.bars[0],STYLE)&LAYERED,0);
        assert_ne!(GetLayeredWindowAttributes(mask.bars[1],&mut key,&mut alpha,&mut flags),0);
        assert_eq!((alpha,flags),(190,ALPHA));
    }
    Ok(())
}
