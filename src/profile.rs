//! UTF-8 JSON for the desktop profile. The OS handle belongs to the host.
//! Callbacks borrow a single scalar, never the entire document. No thread
//! shares parser state with the background history writer.
use core::{slice,ptr};
type Handle=usize;
extern "system" {
    fn ReadFile(file:Handle,buf:*mut u8,size:u32,read:&mut u32,overlapped:usize)->i32;
    fn WriteFile(file:Handle,buf:*const u8,size:u32,written:&mut u32,overlapped:usize)->i32;
    fn GetProcessHeap()->Handle;
    fn HeapAlloc(heap:Handle,flags:u32,size:usize)->*mut u8;
    fn HeapFree(heap:Handle,flags:u32,ptr:*mut u8)->i32;
    fn VirtualAlloc(addr:*mut u8,size:usize,flags:u32,protect:u32)->*mut u8;
    fn VirtualFree(p:*mut u8,len:usize,flags:u32)->i32;
    fn MultiByteToWideChar(cp:u32,flags:u32,src:*const u8,len:i32,dest:*mut u16,size:i32)->i32;
    fn MoveFileW(src:*const u16,dst:*const u16)->i32;
    fn ReplaceFileW(target:*const u16,package:*const u16,backup:*const u16,flags:u32,exclude:usize,reserved:usize)->i32;
    fn GetLastError()->u32;
}

struct Buffer(*mut u8, bool);
impl Buffer {
    fn input(size:usize)->Option<Self> {
        // Large transient input must not pin a heap segment next to
        // long-lived rows. Release the complete region after parsing.
        if size>128*1024 {
            const RESERVE_COMMIT:u32=0x2000|0x1000;
            const READ_WRITE:u32=4;
            let p=unsafe{VirtualAlloc(ptr::null_mut(),size,RESERVE_COMMIT,READ_WRITE)};
            if !p.is_null() {return Some(Self(p,true));}
        }
        Self::alloc(size)
    }
    fn alloc(size:usize)->Option<Self> {
        let p=unsafe{HeapAlloc(GetProcessHeap(),0,size)};
        (!p.is_null()).then(||Self(p,false))
    }
}
impl Drop for Buffer {
    fn drop(&mut self){
        unsafe {
            if self.1 { VirtualFree(self.0,0,0x8000); }
            else { HeapFree(GetProcessHeap(),0,self.0); }
        }
    }
}

const END:i32=0;
const OBJECT:i32=1;
const ARRAY:i32=2;
const TEXT:i32=3;
const INT:i32=4;
const BOOL:i32=5;
const NIL:i32=6;
const REAL:i32=7;
const IMAGE:i32=8;
const LIMIT:usize=32;
const B64:&[u8;64]=b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

// Decode over the input. The caller retries from the original file if it
// contains an unsupported or malformed value, including legacy image strings.
fn decode(bytes:&mut [u8])->Option<usize> {
    if bytes.len()%4!=0 {return None;}
    const DECODE:[u8;256]={
        let mut table=[u8::MAX;256];
        let mut i=0;
        while i<B64.len() {
            table[B64[i] as usize]=i as u8;
            i+=1;
        }
        table
    };
    if bytes.is_empty(){return Some(0);}
    let mut n=0;
    // Validate each quartet before writing. Only the last one may carry
    // padding, and its unused bits must be zero.
    let padded=bytes.last()==Some(&b'=');
    let tail=if padded {bytes.len()-4} else {bytes.len()};
    for pos in (0..tail).step_by(4) {
        let a=DECODE[bytes[pos] as usize];
        let b=DECODE[bytes[pos+1] as usize];
        let c=DECODE[bytes[pos+2] as usize];
        let d=DECODE[bytes[pos+3] as usize];
        if (a|b|c|d)>63 {return None;}
        bytes[n]=(a<<2)|(b>>4);
        bytes[n+1]=(b<<4)|(c>>2);
        bytes[n+2]=(c<<6)|d;
        n+=3;
    }
    if padded {
        let a=DECODE[bytes[tail] as usize];
        let b=DECODE[bytes[tail+1] as usize];
        let one=bytes[tail+2]==b'=';
        let c=if one {0} else {DECODE[bytes[tail+2] as usize]};
        if (a|b|c)>63 || (one && b&15!=0) || c&3!=0 {return None;}
        bytes[n]=(a<<2)|(b>>4);
        n+=1;
        if !one {
            bytes[n]=(b<<4)|(c>>2);
            n+=1;
        }
    }
    Some(n)
}

type Visit=extern "system" fn(*const u8,i32,i32,*const u8,i32,i64)->i32;
struct Parser<'a> {
    bytes:&'a mut [u8], at:usize, visit:Visit, text:[u16;512], native:bool,
    hinted:bool,
}
fn emit(visit:Visit,key:&[u8],kind:i32,data:*const u8,len:usize,value:i64)->Option<()> {
    // Negative keys intern the hot row members without allocating a managed
    // property name for every value of every entry.
    let id=match key {
        b"Target"=>-1,b"Name"=>-2,b"Category"=>-3,b"IconPng"=>-4,
        b"KeepOnPanel"=>-5,b"IsNew"=>-6,b"AllOnly"=>-7,b"LastOpenedUtcTicks"=>-8,
        _=>key.len() as i32,
    };
    (visit(key.as_ptr(),id,kind,data,len as i32,value)!=0).then_some(())
}

impl Parser<'_> {
    fn skip(&mut self){
        while matches!(self.bytes.get(self.at),Some(b' '|b'\r'|b'\n'|b'\t')) {self.at+=1;}
    }
    fn byte(&mut self)->Option<u8>{
        let b=*self.bytes.get(self.at)?;
        self.at+=1;
        Some(b)
    }
    fn hex(&mut self)->Option<u32>{
        let mut n=0;
        for _ in 0..4 {n=n*16+(self.byte()? as char).to_digit(16)?;}
        Some(n)
    }
    // Find the next byte requiring JSON processing. Never read beyond the
    // caller's slice, even on a short or unterminated final string.
    #[inline]
    fn plain_len(input:&[u8])->usize {
        let mut pos=0;
        #[cfg(target_arch="x86_64")]
        while let Some(block)=input.get(pos..pos+16) {
            use core::arch::x86_64::*;
            // SAFETY: SSE2 is guaranteed on x86-64. The load is unaligned
            // and the bounds check above guarantees 16 initialized bytes.
            let mask=unsafe{
                let s=_mm_loadu_si128(block.as_ptr().cast());
                let quote=_mm_cmpeq_epi8(s,_mm_set1_epi8(b'"' as i8));
                let escape=_mm_cmpeq_epi8(s,_mm_set1_epi8(b'\\' as i8));
                let ctl=_mm_cmpeq_epi8(_mm_min_epu8(s,_mm_set1_epi8(31)),s);
                _mm_movemask_epi8(_mm_or_si128(ctl,_mm_or_si128(quote,escape)))
            };
            if mask!=0 {return pos+mask.trailing_zeros() as usize;}
            pos+=16;
        }
        while matches!(input.get(pos),Some(b) if *b>=32 && *b!=b'"' && *b!=b'\\') {pos+=1;}
        pos
    }
    // Only the already consumed prefix may be overwritten.
    fn string(&mut self)->Option<core::ops::Range<usize>>{
        if self.byte()?!=b'"' {return None;}
        let start=self.at;
        let mut dest=start;
        loop {
            let n=Self::plain_len(&self.bytes[self.at..]);
            if n!=0 {
                let end=self.at+n;
                if dest!=self.at {self.bytes.copy_within(self.at..end,dest);}
                dest+=n;
                self.at=end;
            }
            let mut b=self.byte()?;
            match b {
                b'"'=>return Some(start..dest),
                0..=31=>return None,
                b'\\'=>{
                    b=match self.byte()? {
                        c@(b'"'|b'/'|b'\\')=>c,b'n'=>10,b'r'=>13,b't'=>9,b'b'=>8,b'f'=>12,
                        b'u'=>{
                            let mut cp=self.hex()?;
                            if (0xd800..=0xdbff).contains(&cp){
                                if self.byte()?!=b'\\' || self.byte()?!=b'u'{return None;}
                                let low=self.hex()?;
                                if !(0xdc00..=0xdfff).contains(&low){return None;}
                                cp=0x10000+((cp-0xd800)<<10)+(low-0xdc00);
                            }
                            dest+=char::from_u32(cp)?.encode_utf8(&mut self.bytes[dest..self.at]).len();
                            continue;
                        }
                        _=>return None
                    };
                }
                _=>{}
            }
            if dest+1!=self.at {self.bytes[dest]=b;}
            dest+=1;
        }
    }
    fn literal(&mut self,token:&[u8])->Option<()> {
        if self.bytes.get(self.at..self.at+token.len())?!=token {return None;}
        self.at+=token.len();
        Some(())
    }
    // A decoded field name precedes its value. Nested parsing only writes
    // forward of it, so store the range instead of copying a key per token.
    fn value(&mut self,key:core::ops::Range<usize>,depth:usize)->Option<()> {
        if depth>=LIMIT {return None;}
        self.skip();
        let visit=self.visit;
        let plain=|input:&[u8],kind,num|emit(visit,&input[key.clone()],kind,ptr::null(),0,num);
        let first=*self.bytes.get(self.at)?;
        match first {
            b'{'|b'['=>{
                let obj=first==b'{';
                let close=if obj {b'}'} else {b']'};
                // The native callback can reserve its row vector before it
                // interleaves page allocations. Count braces only as a hint.
                // Strings and nested fields may contain more, so bound both
                // the scan and the allocation and do it just once per file.
                let mut hint=0;
                if !obj && self.native && depth==1 && !self.hinted
                    && self.bytes.len()-self.at>=65536 && &self.bytes[key.clone()]==b"Entries" {
                    self.hinted=true;
                    let remaining=&self.bytes[self.at..];
                    let sample=&remaining[..remaining.len().min(2*1024*1024)];
                    let count=sample.iter().map(|&b|u32::from(b==b'{')).sum::<u32>();
                    let rows=(count as u64*remaining.len() as u64).div_ceil(sample.len() as u64);
                    hint=rows.min((sample.len()/32) as u64).min(32768) as i64;
                }
                plain(self.bytes,if obj {OBJECT} else {ARRAY},hint)?;
                self.at+=1;
                self.skip();
                if self.bytes.get(self.at)==Some(&close) {self.at+=1;}
                else {
                    loop {
                        let mut field=0..0;
                        if obj {
                            self.skip();
                            let name=self.string()?;
                            let n=name.len();
                            if n==0 || n>96 || !self.bytes[name.clone()].is_ascii() {return None;}
                            field=name;
                            self.skip();
                            if self.byte()?!=b':' {return None;}
                        }
                        self.value(field,depth+1)?;
                        self.skip();
                        match self.byte()? {b','=>{},b if b==close=>break,_=>return None}
                    }
                }
                plain(self.bytes,END,0)
            }
            b'"'=>{
                let range=self.string()?;
                let (prefix,value)=self.bytes.split_at_mut(range.start);
                let key=&prefix[key];
                let v=&mut value[..range.len()];
                if key==b"BackgroundPng" || key==b"IconPng" {
                    let n=decode(v)?;
                    return emit(visit,key,IMAGE,v.as_ptr(),n,0);
                }
                // The Rust consumer copies UTF-8 before returning. Keep the
                // exported JSON reader's UTF-16 callback contract unchanged.
                if self.native {
                    core::str::from_utf8(v).ok()?;
                    return emit(visit,key,TEXT,v.as_ptr(),v.len(),0);
                }
                let large=if v.len()>self.text.len() {Some(Buffer::alloc(2*v.len())?)} else {None};
                let dst=large.as_ref().map_or(self.text.as_mut_ptr(),|b|b.0.cast::<u16>());
                let n=unsafe{MultiByteToWideChar(65001,8,v.as_ptr(),v.len() as i32,dst,v.len() as i32)};
                if n<=0 && !v.is_empty() {return None;}
                emit(visit,key,TEXT,dst.cast(),n as usize,0)
            }
            b't'=>{self.literal(b"true")?;plain(self.bytes,BOOL,1)}
            b'f'=>{self.literal(b"false")?;plain(self.bytes,BOOL,0)}
            b'n'=>{self.literal(b"null")?;plain(self.bytes,NIL,0)}
            b'-'|b'0'..=b'9'=>{
                let start=self.at;
                let (n,real)=number(&self.bytes[start..])?;
                self.at+=n;
                let s=&self.bytes[start..self.at];
                if real {emit(visit,&self.bytes[key],REAL,s.as_ptr(),s.len(),0)}
                else {plain(self.bytes,INT,core::str::from_utf8(s).ok()?.parse::<i64>().ok()?)}
            }
            _=>None
        }
    }
}

fn number(s:&[u8])->Option<(usize,bool)> {
    let mut i=(s.first()==Some(&b'-')) as usize;
    let digits=|i:&mut usize|{
        let start=*i;
        while matches!(s.get(*i),Some(b'0'..=b'9')) {*i+=1;}
        (*i>start).then_some(())
    };
    if s.get(i)==Some(&b'0') {i+=1;} else {digits(&mut i)?;}
    let mut real=false;
    if s.get(i)==Some(&b'.') {real=true;i+=1;digits(&mut i)?;}
    if matches!(s.get(i),Some(b'e'|b'E')){
        real=true;i+=1;
        if matches!(s.get(i),Some(b'+'|b'-')) {i+=1;}
        digits(&mut i)?;
    }
    Some((i,real))
}

#[no_mangle]
pub unsafe extern "system" fn qige_json_read(file:Handle,len:i64,visit:Visit)->i32 {
    if !(1..=64*1024*1024).contains(&len) {return 0;}
    read_profile(file,len as u64,visit,false).unwrap_or(0)
}

// Read failures are transient. Only malformed files warrant trying a backup.
pub const MAX_PROFILE:u64=256*1024*1024;
pub(crate) unsafe fn read_profile(file:Handle,len:u64,visit:Visit,native:bool)->Option<i32> {
    if len==0 {return Some(0);}
    if len>MAX_PROFILE {return None;}
    let input=Buffer::input(len as usize)?;
    let mut read=0;
    if ReadFile(file,input.0,len as u32,&mut read,0)==0 || read!=len as u32 {return None;}
    let bytes=slice::from_raw_parts_mut(input.0,len as usize);
    Some(parse_in_place(bytes,visit,native))
}

pub(crate) fn parse_in_place(bytes:&mut [u8],visit:Visit,native:bool)->i32 {
    let at=if bytes.starts_with(&[239,187,191]) {3} else {0};
    let mut p=Parser{bytes,at,visit,text:[0;512],native,hinted:false};
    if p.value(0..0,0).is_none(){return 0;}
    p.skip();
    (p.at==p.bytes.len()) as i32
}

// The output cursor lives only inside qige_json_write. Failed writes leave
// the destination untouched. FileStream.Flush(true) precedes the commit.
pub struct Writer {
    file:Handle, buffer:[u8;16384], used:usize, depth:usize,
    frames:[u8;LIMIT], first:[bool;LIMIT], root:bool, failed:bool,
}
impl Writer {
    fn flush(&mut self)->Option<()> {
        let mut n=0;
        if self.used>0 && (unsafe{WriteFile(self.file,self.buffer.as_ptr(),self.used as u32,&mut n,0)}==0 ||
            n as usize!=self.used) {return None;}
        self.used=0;
        Some(())
    }
    fn put(&mut self,b:u8)->Option<()> {
        if self.used==self.buffer.len(){self.flush()?;}
        self.buffer[self.used]=b;
        self.used+=1;
        Some(())
    }
    fn bytes(&mut self,s:&[u8])->Option<()> {
        for &b in s {self.put(b)?;}
        Some(())
    }
    fn quoted(&mut self,text:&[u16])->Option<()> {
        self.put(b'"')?;
        for c in char::decode_utf16(text.iter().copied()){
            match c.ok()? {
                c@('"'|'\\'|'/')=>{self.put(b'\\')?;self.put(c as u8)?;}
                c if c<' ' || c=='\u{2028}' || c=='\u{2029}' => {
                    self.bytes(b"\\u")?;
                    for n in [12,8,4,0] {self.put(b"0123456789abcdef"[((c as usize)>>n)&15])?;}
                }
                c if c.is_ascii()=>self.put(c as u8)?,
                c=>self.bytes(c.encode_utf8(&mut [0;4]).as_bytes())?,
            }
        }
        self.put(b'"')
    }
    fn image(&mut self,bytes:&[u8])->Option<()> {
        self.put(b'"')?;
        for chunk in bytes.chunks(3) {
            let word=((chunk[0] as usize)<<16) | ((*chunk.get(1).unwrap_or(&0) as usize)<<8) |
                (*chunk.get(2).unwrap_or(&0) as usize);
            for i in 0..4 {
                self.put(if i>chunk.len(){b'='}else{B64[(word>>(18-6*i))&63]})?;
            }
        }
        self.put(b'"')
    }
    fn integer(&mut self,num:i64)->Option<()> {
        if num<0 {self.put(b'-')?;}
        let mut digits=[0;20];
        let mut at=digits.len();
        let mut n=num.unsigned_abs();
        loop{
            at-=1;digits[at]=b'0'+(n%10) as u8;n/=10;
            if n==0 {break;}
        }
        self.bytes(&digits[at..])
    }
    fn item(&mut self,name:&[u16],kind:i32,text:&[u16],num:i64,image:&[u8])->Option<()> {
        if kind==END {
            self.depth=self.depth.checked_sub(1)?;
            return self.put(self.frames[self.depth]);
        }
        if self.depth==0 {
            if self.root || !name.is_empty(){return None;}
            self.root=true;
        } else {
            let level=self.depth-1;
            if !self.first[level]{self.put(b',')?;}
            self.first[level]=false;
            if self.frames[level]==b'}' {
                if name.is_empty() {return None;}
                self.quoted(name)?;
                self.put(b':')?;
            } else if !name.is_empty(){return None;}
        }
        match kind {
            OBJECT|ARRAY=>{
                if self.depth==LIMIT {return None;}
                self.frames[self.depth]=if kind==OBJECT{b'}'}else{b']'};
                self.first[self.depth]=true;
                self.depth+=1;
                self.put(if kind==OBJECT {b'{'} else {b'['})
            }
            TEXT=>self.quoted(text),
            INT=>self.integer(num),
            BOOL=>self.bytes(if num==0 {b"false"}else{b"true"}),
            NIL=>self.bytes(b"null"),
            REAL=>{
                let mut buf=[0;40];
                if text.len()>buf.len(){return None;}
                for (i,&u) in text.iter().enumerate() {buf[i]=u8::try_from(u).ok()?;}
                if number(&buf[..text.len()])?.0!=text.len(){return None;}
                self.bytes(&buf[..text.len()])
            }
            IMAGE=>self.image(image),
            _=>None
        }
    }
}
#[no_mangle]
pub unsafe extern "system" fn qige_json_value(w:&mut Writer,name:*const u16,n:i32,kind:i32,
        value:*const u16,len:i32,num:i64)->i32 {
    if n<0 || len<0 || (n>0 && name.is_null()) || (len>0 && value.is_null()) || w.failed {return 0;}
    let key=if n==0 {&[]}else{slice::from_raw_parts(name,n as usize)};
    let text=if len==0 || kind==IMAGE {&[]}else{slice::from_raw_parts(value,len as usize)};
    let image=if len==0 || kind!=IMAGE {&[]}else{slice::from_raw_parts(value.cast::<u8>(),len as usize)};
    w.failed=w.item(key,kind,text,num,image).is_none();
    (!w.failed) as i32
}

#[no_mangle]
pub extern "system" fn qige_json_write(file:Handle,produce:extern "system" fn(*mut Writer)->i32)->i32 {
    write_file(file,|w|produce(w)!=0) as i32
}

pub(crate) fn write_file(file:Handle,produce:impl FnOnce(&mut Writer)->bool)->bool {
    let mut w=Writer{file,buffer:[0;16384],used:0,depth:0,frames:[0;LIMIT],first:[true;LIMIT],root:false,failed:false};
    produce(&mut w) && !w.failed && w.root && w.depth==0 && w.flush().is_some()
}

#[no_mangle]
pub unsafe extern "system" fn qige_commit_file(temp:*const u16,dest:*const u16,backup:*const u16)->u32 {
    if temp.is_null() || dest.is_null(){return 87;}
    if ReplaceFileW(dest,temp,backup,0,0,0)!=0 {return 0;}
    let error=GetLastError();
    if error!=2 {return error.max(1);}
    // First save. MoveFileW never overwrites a destination appearing concurrently.
    if MoveFileW(temp,dest)!=0 {0} else {GetLastError().max(1)}
}
