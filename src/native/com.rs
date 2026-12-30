//! Minimal x64 COM ABI for WIC and the installed WebView2 runtime. Slots
//! follow the Windows SDK and the pinned native WebView2 1.0.2903.40 SDK.
use crate::win::H;
#[repr(C, align(4))]
#[derive(PartialEq, Eq)]
pub(super) struct Id([u8; 16]);
pub(super) const fn iid(n: u128) -> Id {
    let b = n.to_be_bytes();
    Id([b[3], b[2], b[1], b[0], b[5], b[4], b[7], b[6], b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]])
}
pub(super) struct Com(pub H);
impl Com {
    pub fn out(f: impl FnOnce(&mut H) -> i32) -> Option<Self> {
        let mut h = 0;
        if f(&mut h) < 0 || h == 0 {
            None
        } else {
            Some(Self(h))
        }
    }
    pub fn query(&self, id: &Id) -> Option<Self> {
        Self::out(|out| method!(self.0,0,*const Id=>id,*mut H=>out))
    }
    pub fn retain(ptr: H) -> Self {
        let value = Self(ptr);
        value.reference(1);
        value
    }
    fn reference(&self, slot: usize) {
        unsafe {
            let f: unsafe extern "system" fn(H) -> u32 =
                std::mem::transmute(*(*(self.0 as *const *const H)).add(slot));
            f(self.0);
        }
    }
}
impl Drop for Com {
    fn drop(&mut self) {
        self.reference(2);
    }
}
macro_rules! method {
    ($obj:expr,$slot:expr $(,$arg:ty => $val:expr)* $(,)?) => {{
        let handle=$obj;
        let invoke:unsafe extern "system" fn(isize,$($arg),*)->i32=unsafe{
            std::mem::transmute(*(*(handle as *const *const isize)).add($slot))
        };
        unsafe{invoke(handle,$($val),*)}
    }}
}
pub(super) use method;
