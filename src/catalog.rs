//! Stable six-bucket ranking. The catalog is a flat UTF-16 string with three
//! spans per record (display name, filename and optional shortcut destination).
use core::slice;

extern "system" {
    fn FindStringOrdinal(flags:u32,source:*const u16,n:i32,value:*const u16,m:i32,ignore:i32)->i32;
    fn CompareStringEx(locale:*const u16,flags:u32,a:*const u16,n:i32,b:*const u16,m:i32,
        version:usize,reserved:usize,param:isize)->i32;
    fn FindNLSStringEx(locale:*const u16,flags:u32,a:*const u16,n:i32,b:*const u16,m:i32,
        found:usize,version:usize,reserved:usize,param:isize)->i32;
}

const IGNORE_CASE:u32=1;
const STARTS:u32=0x00100000;
const CONTAINS:u32=0x00400000;
const MISS:u8=255;
struct Search<'a> {
    locale:*const u16,
    query:&'a [u16],
    words:&'a [u32],
    simple:bool,
}

// Use a direct comparison for unaccented English and basic Chinese. Defer
// combining sequences, other scripts and culture-specific casing to NLS.
fn basic(text:&[u16])->bool {
    text.iter().all(|&v| (32..=126).contains(&v) || (0x4e00..=0x9fff).contains(&v) || v==10)
}

fn same(a:u16,b:u16)->bool {
    a==b || (a<128 && b<128 && (a as u8).eq_ignore_ascii_case(&(b as u8)))
}
fn prefix(text:&[u16],value:&[u16])->bool {
    text.len()>=value.len() && value.iter().zip(text).all(|(&a,&b)|same(a,b))
}

impl Search<'_> {
    fn ordinal(&self,text:&[u16],needle:&[u16])->bool {
        if text.len()<needle.len() { return false; }
        if self.simple && basic(text) {
            return text.windows(needle.len()).any(|s| same(s[0],needle[0]) && prefix(s,needle));
        }
        unsafe {FindStringOrdinal(CONTAINS,text.as_ptr(),text.len() as i32,needle.as_ptr(),needle.len() as i32,1)>=0}
    }

    fn setting(&self,title:&[u16],keywords:&[u16])->u8 {
        if !self.words.chunks_exact(2).all(|range|
            self.ordinal(keywords,&self.query[range[0] as usize..range[1] as usize])) {return MISS;}
        if !self.ordinal(title,self.query) {2}
        else if title.len()==self.query.len() {0}
        else {1}
    }

    fn equal(&self,text:&[u16])->bool {
        if text==self.query {return true;}
        if text.is_empty() {return false;}
        if self.simple && basic(text) {return text.len()==self.query.len() && prefix(text,self.query);}
        unsafe { CompareStringEx(self.locale,IGNORE_CASE,text.as_ptr(),text.len() as i32,
            self.query.as_ptr(),self.query.len() as i32,0,0,0)==2 }
    }

    fn contains(&self,text:&[u16],value:&[u16],mode:u32)->bool {
        if text.is_empty() {return false;}
        if text.starts_with(value) {return true;}
        if self.simple && basic(text) {
            if mode==STARTS {return prefix(text,value);}
            return text.windows(value.len()).any(|s| same(s[0],value[0]) && prefix(s,value));
        }
        unsafe { FindNLSStringEx(self.locale,IGNORE_CASE|mode,text.as_ptr(),text.len() as i32,
            value.as_ptr(),value.len() as i32,0,0,0,0)>=0 }
    }

    fn all(&self,text:&[u16])->bool {
        self.words.chunks_exact(2).all(|pair| {
            self.contains(text,&self.query[pair[0] as usize..pair[1] as usize],CONTAINS)
        })
    }

    fn rank(&self,text:&[u16],file:bool)->u8 {
        if text.is_empty() {return MISS;}
        if self.equal(text) {return 0;}
        if self.contains(text,self.query,STARTS) {
            if file {
                if let Some(i)=text.iter().rposition(|&c|c==46) {
                    if self.equal(&text[..i]) {return 0;}
                }
            }
            return 1;
        }
        if self.all(text) {2} else {MISS}
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_search(locale:*const u16,query:*const u16,len:i32,
    words:*const u32,terms:i32,data:*const u16,size:i32,offsets:*const u32,count:i32,
    mode:i32,scratch:*mut u8,result:*mut i32)->i32 {
    if query.is_null() || data.is_null() || locale.is_null() || offsets.is_null() || words.is_null()
        || scratch.is_null() || result.is_null() || terms<=0 || count<=0 || len<=0 || size<0 {return -1;}
    let words=slice::from_raw_parts(words,2*terms as usize);
    if words.chunks_exact(2).any(|w| w[0]>=w[1] || w[1]>len as u32) {return -1;}
    if CompareStringEx(locale,IGNORE_CASE,query,len,query,len,0,0,0)!=2 {return -1;}
    let query=slice::from_raw_parts(query,len as usize);
    let simple=basic(query) && ((*locale==122 && *locale.add(1)==104) ||
        (*locale==101 && *locale.add(1)==110));
    let search=Search{locale,query,words,simple};
    let input=slice::from_raw_parts(data,size as usize);
    let bounds=slice::from_raw_parts(offsets,3*count as usize+1);
    let ranks=slice::from_raw_parts_mut(scratch,count as usize);
    let indices=slice::from_raw_parts_mut(result,count as usize);
    let mut next=[0usize;6];
    for (i,rank) in ranks.iter_mut().enumerate() {
        let at=i*3;
        let (a,b,c,d)=(bounds[at] as usize,bounds[at+1] as usize,bounds[at+2] as usize,bounds[at+3] as usize);
        if a>b || b>c || c>d || d>input.len() { return -1; }
        let name=&input[a..b];
        *rank=if mode==3 {
            search.setting(name,&input[b..d])
        } else if mode!=0 {
            if !search.all(&input[a..d]) {MISS}
            else if mode==2 && !search.contains(name,search.query,STARTS) {1}
            else {0}
        } else {
            let r=search.rank(name,false);
            if r!=MISS {r} else {
                let f=search.rank(&input[b..c],true).min(search.rank(&input[c..d],true));
                if f!=MISS {f+3} else {MISS}
            }
        };
        if *rank!=MISS { next[*rank as usize]+=1; }
    }
    let mut total=0;
    for pos in &mut next { let n=*pos; *pos=total; total+=n; }
    for (i,&rank) in ranks.iter().enumerate() {
        if rank!=MISS {
            let pos=&mut next[rank as usize];
            indices[*pos]=i as i32;
            *pos+=1;
        }
    }
    total as i32
}
