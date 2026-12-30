//! Windows.Devices.Radios. The access request originates on the UI thread
//! only in response to a specific toggle. Discovery and changes run on MTA.
use super::*;
const STATICS: Id = iid(0x5fb6a12e_67cb_46ae_aae9_65919f86eff4);
const ASYNC_INFO: Id = iid(0x00000036_0000_0000_c000_000000000046);

extern "system" {
    fn WindowsCreateString(value: *const u16, len: u32, out: &mut H) -> i32;
    fn WindowsDeleteString(value: H) -> i32;
    fn RoGetActivationFactory(name: H, id: &Id, out: &mut H) -> i32;
}
fn factory() -> Option<Com> {
    let class = wide("Windows.Devices.Radios.Radio");
    let mut name = 0;
    if unsafe { WindowsCreateString(class.as_ptr(), (class.len() - 1) as u32, &mut name) } < 0 {
        return None;
    }
    let result = Com::out(|out| unsafe { RoGetActivationFactory(name, &STATICS, out) });
    unsafe {
        WindowsDeleteString(name);
    }
    result
}
struct Operation {
    op: Com,
    info: Com,
}
impl Operation {
    fn new(op: Com) -> Option<Self> {
        let info = op.query(&ASYNC_INFO)?;
        Some(Self { op, info })
    }
    fn status(&self) -> u32 {
        let mut status = 0;
        if method!(self.info.0,7,*mut u32=>&mut status) < 0 {
            3
        } else {
            status
        }
    }
    fn allowed(&self) -> bool {
        let mut code = 0;
        method!(self.op.0,8,*mut i32=>&mut code) >= 0 && code == 1
    }
    fn wait(&self, cancel: &AtomicBool) -> bool {
        let start = Instant::now();
        while !cancel.load(Ordering::Acquire) && start.elapsed() < Duration::from_secs(4) {
            match self.status() {
                0 => thread::sleep(Duration::from_millis(20)),
                1 => return true,
                _ => return false,
            }
        }
        false
    }
}
impl Drop for Operation {
    fn drop(&mut self) {
        if self.status() == 0 {
            method!(self.info.0, 9);
        }
    }
}

pub(super) struct Permission {
    op: Operation,
    _apartment: Apartment,
    pub(super) target: (usize, bool),
    started: Instant,
}
impl Permission {
    pub(super) fn request(target: (usize, bool)) -> Option<Self> {
        let apartment = Apartment::enter(0)?;
        let api = factory()?;
        let op = Operation::new(Com::out(|out| method!(api.0,9,*mut H=>out))?)?;
        Some(Self { op, _apartment: apartment, target, started: Instant::now() })
    }
    pub(super) fn poll(&self) -> Option<bool> {
        match self.op.status() {
            0 if self.started.elapsed() < Duration::from_secs(45) => None,
            1 => Some(self.op.allowed()),
            _ => Some(false),
        }
    }
}
#[derive(Copy, Clone, Default, Debug, PartialEq)]
pub(super) enum State {
    #[default]
    Reading,
    Missing,
    Disabled,
    Off,
    On,
    Unavailable,
}
impl State {
    fn decode(n: i32) -> Self {
        match n {
            1 => Self::On,
            2 => Self::Off,
            3 => Self::Disabled,
            _ => Self::Unavailable,
        }
    }
    pub(super) fn label(self) -> &'static str {
        match self {
            Self::Reading => "读取中…",
            Self::On => "已开启",
            Self::Off => "已关闭",
            Self::Disabled => "已禁用",
            Self::Missing => "未检测到",
            Self::Unavailable => "暂不可用",
        }
    }
    pub(super) fn toggle(self) -> Option<bool> {
        match self {
            Self::On => Some(false),
            Self::Off => Some(true),
            _ => None,
        }
    }
}
pub(super) fn update(request: Option<(usize, bool)>, cancel: &AtomicBool) -> Option<([State; 2], bool)> {
    let api = factory()?;
    let get = Operation::new(Com::out(|out| method!(api.0,6,*mut H=>out))?)?;
    if !get.wait(cancel) {
        return None;
    }
    let radios = Com::out(|out| method!(get.op.0,8,*mut H=>out))?;
    let mut count = 0;
    if method!(radios.0,7,*mut u32=>&mut count) < 0 {
        return None;
    }
    let mut states = [State::Missing; 2];
    let mut ok = request.is_none();
    for j in 0..count.min(64) {
        let Some(row) = Com::out(|out| method!(radios.0,6,u32=>j,*mut H=>out)) else {
            continue;
        };
        let mut kind = 0;
        if method!(row.0,11,*mut i32=>&mut kind) < 0 {
            continue;
        }
        let id = match kind {
            1 => 0,
            3 => 1,
            _ => continue,
        };
        if states[id] != State::Missing {
            continue;
        }
        let read = || {
            let mut n = 0;
            if method!(row.0,9,*mut i32=>&mut n) < 0 {
                State::Unavailable
            } else {
                State::decode(n)
            }
        };
        states[id] = read();
        if let Some((_, enable)) = request.filter(|(index, _)| *index == id) {
            let Some(next) = states[id].toggle() else {
                continue;
            };
            if next != enable {
                ok = true;
                continue;
            }
            if cancel.load(Ordering::Acquire) {
                return None;
            }
            let set = Operation::new(Com::out(|out| method!(row.0,6,i32=>if enable{1}else{2},*mut H=>out))?)?;
            ok = set.wait(cancel) && set.allowed();
            states[id] = read();
        }
    }
    Some((states, ok))
}
#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(State::decode(1).toggle(), Some(false));
    assert_eq!(State::decode(2).toggle(), Some(true));
    assert_eq!(State::decode(3).toggle(), None);
    assert_eq!(State::decode(7), State::Unavailable);
}
