//! Updater shared by the launcher, its staged worker and the repair tool.
//! HTTPS, origin policy and cancellation stay with the transport. Read a
//! locked file handle, never reopen by name between chunks of a digest.
use core::slice;
type Handle=usize;
extern "system" {
    fn ReadFile(file:Handle,bytes:*mut u8,size:u32,read:&mut u32,overlapped:usize)->i32;
    fn BCryptOpenAlgorithmProvider(out:&mut Handle,name:*const u16,provider:usize,flags:u32)->i32;
    fn BCryptCloseAlgorithmProvider(provider:Handle,flags:u32)->i32;
    fn BCryptCreateHash(provider:Handle,hash:&mut Handle,object:usize,bytes:u32,key:usize,key_len:u32,flags:u32)->i32;
    fn BCryptHashData(hash:Handle,data:*const u8,len:u32,flags:u32)->i32;
    fn BCryptFinishHash(hash:Handle,digest:*mut u8,len:u32,flags:u32)->i32;
    fn BCryptDestroyHash(hash:Handle)->i32;
    fn ReplaceFileW(target:*const u16,package:*const u16,backup:*const u16,flags:u32,exclude:usize,reserved:usize)->i32;
    fn MoveFileW(src:*const u16,dst:*const u16)->i32;
    fn GetFileAttributesW(path:*const u16)->u32;
    fn GetLastError()->u32;
}

#[no_mangle]
pub unsafe extern "system" fn qige_version(s:*const u16,len:i32,version:&mut [i32;3])->i32 {
    if s.is_null() || !(6..=33).contains(&len) {return 0;}
    let tag=slice::from_raw_parts(s,len as usize);
    if tag[0]!=118 {return 0;}
    let mut parts=tag[1..].split(|&v| v==46);
    for number in version {
        let Some(digits)=parts.next() else {return 0;};
        if digits.is_empty() || (digits.len()>1 && digits[0]==48) {return 0;}
        let mut value=0i64;
        for &digit in digits {
            if !(48..=57).contains(&digit) {return 0;}
            value=value*10+(digit-48) as i64;
            if value>i32::MAX as i64 {return 0;}
        }
        *number=value as i32;
    }
    parts.next().is_none() as i32
}

#[no_mangle]
pub extern "system" fn qige_update_slow(bytes:i64,elapsed:f64,remaining:i64)->i32 {
    if elapsed<8. {return 0;}
    let rate=bytes as f64/elapsed;
    (rate<262144. && remaining as f64>rate*5.) as i32
}

// -1 abort, -2 retry same host from zero, >=0 next origin and byte offset.
#[no_mangle]
pub extern "system" fn qige_resume(offset:i64,downloaded:i64,size:i64,flags:u32)->i64 {
    let invalid=flags&1!=0;
    if invalid && offset>0 {return -2;}
    if flags&2!=0 {return -1;}
    if flags&4!=0 && !invalid && downloaded>0 && downloaded<size {downloaded} else {0}
}

struct Digest { algorithm:Handle, hash:Handle }
impl Drop for Digest {
    fn drop(&mut self) {
        unsafe {
            if self.hash!=0 {BCryptDestroyHash(self.hash);}
            if self.algorithm!=0 {BCryptCloseAlgorithmProvider(self.algorithm,0);}
        }
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_digest(file:Handle,out:*mut u8,capacity:i32)->i32 {
    if file==0 || file==Handle::MAX || out.is_null() || capacity<32 {return 0;}
    let mut d=Digest{algorithm:0,hash:0};
    let name:[u16;7]=[83,72,65,50,53,54,0]; // SHA256
    if BCryptOpenAlgorithmProvider(&mut d.algorithm,name.as_ptr(),0,0)<0 ||
        BCryptCreateHash(d.algorithm,&mut d.hash,0,0,0,0,0)<0 {return 0;}
    let mut buffer=[0u8;32768];
    let mut read=0;
    loop {
        if ReadFile(file,buffer.as_mut_ptr(),buffer.len() as u32,&mut read,0)==0 {return 0;}
        if read==0 {break;}
        if BCryptHashData(d.hash,buffer.as_ptr(),read,0)<0 {return 0;}
    }
    (BCryptFinishHash(d.hash,out,32,0)>=0) as i32
}

// The host validates package identity, paths and ownership before reaching
// this point. The stage is a sibling of the target. Never overwrite a file
// that appeared after the first rename. Leave a failed rollback recoverable.
#[no_mangle]
pub unsafe extern "system" fn qige_replace(package:*const u16,target:*const u16,backup:*const u16)->u32 {
    if package.is_null() || target.is_null() || backup.is_null() {return 87;}
    if GetFileAttributesW(backup)!=u32::MAX {return 80;}
    if ReplaceFileW(target,package,backup,0,0,0)!=0 {return 0;}
    let error=GetLastError();
    if error!=5 || GetFileAttributesW(backup)!=u32::MAX ||
        GetFileAttributesW(package)==u32::MAX || GetFileAttributesW(target)==u32::MAX {return error.max(1);}
    if MoveFileW(target,backup)==0 {return GetLastError().max(1);}
    if MoveFileW(package,target)!=0 {return 0;}
    let install_error=GetLastError();
    if MoveFileW(backup,target)==0 {return GetLastError().max(1);}
    install_error.max(1)
}
