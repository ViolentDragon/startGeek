//! Everything IPC_QUERY2W. All buffers are scoped to the synchronous message.
//! No pointer from WM_COPYDATA escapes into the UI queue.
use core::{ptr,slice};
const LIMIT:usize=800;
const FULL_PATH:u32=4;
const HEADER:usize=20;
const ITEM:usize=8;
type H=isize;
#[repr(C)]
struct CopyData {id:usize,size:u32,data:*mut u8}

extern "system" {
    fn FindWindowW(class:*const u16,title:*const u16)->H;
    fn SendMessageTimeoutW(hwnd:H,msg:u32,from:H,data:&CopyData,flags:u32,timeout:u32,reply:&mut H)->H;
    fn GetProcessHeap()->usize;
    fn HeapAlloc(heap:usize,flags:u32,size:usize)->*mut u8;
    fn HeapFree(heap:usize,flags:u32,buffer:*mut u8)->i32;
}

#[no_mangle]
pub unsafe extern "system" fn qige_everything_endpoint(instance:*const u16,len:usize)->H {
    let mut name=[0u16;256];
    let prefix=b"EVERYTHING_TASKBAR_NOTIFICATION";
    let n=prefix.len();
    for (dst,b) in name.iter_mut().zip(prefix) {*dst=*b as u16;}
    let suffix=if len==0 {
        let main=FindWindowW(name.as_ptr(),ptr::null());
        if main!=0 {return main;}
        &[49u16,46,53,97][..] // 1.5a
    } else {
        if instance.is_null() || len>name.len()-n-4 {return 0;}
        slice::from_raw_parts(instance,len)
    };
    name[n]=95;
    name[n+1]=40;
    name[n+2..n+2+suffix.len()].copy_from_slice(suffix);
    name[n+2+suffix.len()]=41;
    FindWindowW(name.as_ptr(),ptr::null())
}

#[no_mangle]
pub unsafe extern "system" fn qige_everything_send(target:H,receiver:H,id:u32,query:*const u16,len:usize)->i32 {
    if target==0 || receiver==0 || query.is_null() || len>(u32::MAX as usize-30)/2 {return 0;}
    let size=30+len*2;
    let heap=GetProcessHeap();
    let data=HeapAlloc(heap,0,size);
    if data.is_null() {return 0;}
    // Everything uses a 32-bit reply HWND even in its 64-bit protocol.
    let header=[receiver as u32,id,0,0,LIMIT as u32,FULL_PATH,1];
    ptr::copy_nonoverlapping(header.as_ptr(),data.cast(),7);
    let text=data.add(28).cast::<u16>();
    ptr::copy_nonoverlapping(query,text,len);
    text.add(len).write(0);
    let payload=CopyData{id:18,size:size as u32,data};
    let mut reply=0;
    let sent=SendMessageTimeoutW(target,0x4a,receiver,&payload,2,1500,&mut reply);
    HeapFree(heap,0,data);
    (sent!=0 && reply!=0) as i32
}

// Produce validated (byte offset, UTF-16 length) pairs. Some replies pack
// the length fields directly behind a string, without 32-bit alignment.
#[no_mangle]
pub unsafe extern "system" fn qige_everything_paths(data:*const u8,size:i32,out:*mut i32,capacity:usize)->i32 {
    if data.is_null() || out.is_null() || size<HEADER as i32 {return -1;}
    let size=size as usize;
    let read=|at:usize| data.add(at).cast::<u32>().read_unaligned();
    let count=read(4) as usize;
    if count>LIMIT || size<HEADER+ITEM*count || (count!=0 && read(12)&FULL_PATH==0) {return -1;}
    let mut used=0;
    for i in 0..count {
        let item=HEADER+i*ITEM;
        if read(item)&3!=0 {continue;}
        let start=read(item+4) as usize;
        if start<HEADER+count*ITEM || start>size-4 || start&1!=0 {continue;}
        let len=read(start) as usize;
        if len==0 || len>(size-start-4)/2 {continue;}
        if used+2>capacity {return -1;}
        out.add(used).write((start+4) as i32);
        out.add(used+1).write(len as i32);
        used+=2;
    }
    used as i32
}
