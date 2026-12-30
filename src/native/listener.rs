//! Minimal Windows Runtime ABI for Windows.UI.Notifications.Management.
//! Apartment and interface lifetimes stay on the creating thread. Only owned
//! display strings, IDs and timestamps cross to the window thread.
use super::{Access, Entry, Stamp, H};
use std::{
    ffi::c_void,
    mem, ptr, slice, thread,
    time::{Duration, Instant},
};

#[repr(C)]
struct Guid(u32, u16, u16, [u8; 8]);
const STATICS: Guid = Guid(0xff6123cf, 0x4386, 0x4aa3, [0xb7, 0x3d, 0xb8, 0x04, 0xe5, 0xb6, 0x3b, 0x23]);
const ASYNC_INFO: Guid = Guid(0x36, 0, 0, [0xc0, 0, 0, 0, 0, 0, 0, 0x46]);
type Raw = *mut c_void;
extern "system" {
    fn RoInitialize(mode: u32) -> i32;
    fn RoUninitialize();
    fn RoGetActivationFactory(name: H, id: &Guid, obj: &mut Raw) -> i32;
    fn WindowsCreateString(s: *const u16, len: u32, value: &mut H) -> i32;
    fn WindowsGetStringRawBuffer(value: H, len: &mut u32) -> *const u16;
    fn WindowsDeleteString(value: H) -> i32;
}

struct Apartment;
impl Apartment {
    fn enter(mode: u32) -> Option<Self> {
        if unsafe { RoInitialize(mode) } >= 0 {
            Some(Self)
        } else {
            None
        }
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}

struct Text(H);
impl Text {
    // A normalized or truncated title can look identical to another contact.
    // Only a complete, verbatim first line can participate in chat matching.
    fn unchanged(&self, text: &str) -> bool {
        let mut n = 0;
        let p = unsafe { WindowsGetStringRawBuffer(self.0, &mut n) };
        if p.is_null() || n == 0 || n > 160 {
            return false;
        }
        unsafe { slice::from_raw_parts(p, n as usize) }.iter().copied().eq(text.encode_utf16())
    }
    fn new(s: &str) -> Option<Self> {
        let units: Vec<_> = s.encode_utf16().collect();
        let mut raw = 0;
        (unsafe { WindowsCreateString(units.as_ptr(), units.len() as u32, &mut raw) } >= 0).then(|| Self(raw))
    }
    fn display(&self, limit: usize) -> String {
        let mut n = 0;
        let p = unsafe { WindowsGetStringRawBuffer(self.0, &mut n) };
        if p.is_null() {
            return String::new();
        }
        let units = unsafe { slice::from_raw_parts(p, (n as usize).min(limit)) };
        String::from_utf16_lossy(units).split_whitespace().collect::<Vec<_>>().join(" ")
    }
}
impl Drop for Text {
    fn drop(&mut self) {
        unsafe {
            WindowsDeleteString(self.0);
        }
    }
}

// The slots below come from Windows.UI.winmd and Windows.Foundation.winmd.
// Object never represents a null interface. The generic getter is private,
// and its type must match the associated property in the WinRT metadata.
struct Object(Raw);
impl Drop for Object {
    fn drop(&mut self) {
        unsafe {
            let release: unsafe extern "system" fn(Raw) -> u32 = mem::transmute(self.slot(2));
            release(self.0);
        }
    }
}
impl Object {
    fn wrap(raw: Raw) -> Option<Self> {
        (!raw.is_null()).then(|| Self(raw))
    }
    unsafe fn slot(&self, n: usize) -> Raw {
        *(*(self.0 as *const *const Raw)).add(n)
    }
    unsafe fn get<T: Default>(&self, n: usize) -> Option<T> {
        let mut value = T::default();
        let func: unsafe extern "system" fn(Raw, &mut T) -> i32 = mem::transmute(self.slot(n));
        (func(self.0, &mut value) >= 0).then_some(value)
    }
    unsafe fn object(&self, n: usize) -> Option<Self> {
        let func: unsafe extern "system" fn(Raw, &mut Raw) -> i32 = mem::transmute(self.slot(n));
        let mut value = ptr::null_mut();
        if func(self.0, &mut value) < 0 {
            return None;
        }
        Self::wrap(value)
    }
    unsafe fn argument<T>(&self, n: usize, param: T) -> Option<Self> {
        let func: unsafe extern "system" fn(Raw, T, &mut Raw) -> i32 = mem::transmute(self.slot(n));
        let mut value = ptr::null_mut();
        if func(self.0, param, &mut value) < 0 {
            return None;
        }
        Self::wrap(value)
    }
    unsafe fn text(&self, n: usize, limit: usize) -> String {
        self.get::<H>(n).map(|s| Text(s).display(limit)).unwrap_or_default()
    }
    fn current() -> Option<Self> {
        let name = Text::new("Windows.UI.Notifications.Management.UserNotificationListener")?;
        unsafe {
            let mut raw = ptr::null_mut();
            if RoGetActivationFactory(name.0, &STATICS, &mut raw) < 0 {
                return None;
            }
            Self::wrap(raw)?.object(6) // IUserNotificationListenerStatics.Current
        }
    }
}

struct Operation {
    result: Object,
    info: Object,
}
impl Operation {
    fn new(result: Object) -> Option<Self> {
        let info = unsafe { result.argument(0, &ASYNC_INFO as *const Guid)? };
        Some(Self { result, info })
    }
    fn status(&self) -> u32 {
        unsafe { self.info.get::<u32>(7).unwrap_or(3) }
    }
}
impl Drop for Operation {
    fn drop(&mut self) {
        if self.status() == 0 {
            unsafe {
                let cancel: unsafe extern "system" fn(Raw) -> i32 = mem::transmute(self.info.slot(9));
                cancel(self.info.0);
            }
        }
    }
}

// RequestAccessAsync must originate on the UI thread. Its dialog is solely
// user initiated and turning an island setting on never calls this method.
pub(super) struct Permission {
    operation: Operation,
    _apartment: Apartment,
}
impl Permission {
    pub(super) fn start() -> Option<Self> {
        let apartment = Apartment::enter(0)?;
        let listener = Object::current()?;
        let operation = Operation::new(unsafe { listener.object(6)? })?;
        Some(Self { operation, _apartment: apartment })
    }
    pub(super) fn poll(&self) -> Option<Access> {
        match self.operation.status() {
            0 => None,
            1 => Some(access(unsafe { self.operation.result.get(8) })),
            _ => Some(Access::Unavailable),
        }
    }
}

fn access(value: Option<u32>) -> Access {
    match value {
        Some(0) => Access::Unspecified,
        Some(1) => Access::Allowed,
        Some(2) => Access::Denied,
        _ => Access::Unavailable,
    }
}

unsafe fn record(value: &Object, body: bool, id: u32, stamp: Stamp) -> Option<Entry> {
    let app = value.object(7)?;
    let app_id = app.text(7, 512);
    let source = app.object(8).map(|info| info.text(6, 128)).unwrap_or_default();
    // Filter browsers and our own notifications before accessing message text.
    let mut entry = Entry::toast(id, stamp, &source, &app_id)?;
    if !body {
        return Some(entry);
    }
    let Some(binding) = Text::new("ToastGeneric") else { return Some(entry) };
    let text = value
        .object(6)
        .and_then(|n| n.object(8))
        .and_then(|visual| visual.argument(9, binding.0))
        .and_then(|binding| binding.object(11));
    if let Some(lines) = text {
        let count = lines.get::<u32>(7).unwrap_or(0);
        let mut values = (0..count.min(8)).filter_map(|i| {
            let line = Text(lines.argument(6, i)?.get::<H>(6)?);
            let text = line.display(280);
            if text.is_empty() {
                return None;
            }
            let exact = i == 0 && line.unchanged(&text);
            Some((text, exact))
        });
        (entry.title, entry.exact_title) = values.next().unwrap_or_default();
        entry.message =
            values.take(3).map(|(line, _)| line).collect::<Vec<_>>().join(" ").chars().take(280).collect();
    }
    Some(entry)
}

fn after_access<T>(status: Access, read: impl FnOnce() -> Result<T, Access>) -> Result<T, Access> {
    if status == Access::Allowed {
        read()
    } else {
        Err(status)
    }
}
pub(super) fn snapshot(body: bool, today: u32) -> Result<Vec<Entry>, Access> {
    let _apartment = Apartment::enter(1).ok_or(Access::Unavailable)?;
    let listener = Object::current().ok_or(Access::Unavailable)?;
    let granted = access(unsafe { listener.get(7) });
    after_access(granted, || read_notifications(&listener, body, today))
}
fn read_notifications(listener: &Object, body: bool, today: u32) -> Result<Vec<Entry>, Access> {
    let result = unsafe { listener.argument(10, 1u32) }.ok_or(Access::Failed)?;
    let op = Operation::new(result).ok_or(Access::Failed)?;
    let began = Instant::now();
    loop {
        match op.status() {
            0 if began.elapsed() < Duration::from_secs(4) => thread::sleep(Duration::from_millis(32)),
            1 => break,
            _ => return Err(Access::Failed),
        }
    }
    let view = unsafe { op.result.object(8) }.ok_or(Access::Failed)?;
    let count = unsafe { view.get::<u32>(7) }.ok_or(Access::Failed)?;
    // Sort cheap metadata first. A large Windows history must not cause us
    // to read or retain message text outside the visible history budget.
    let mut recent = Vec::new();
    for i in 0..count.min(4096) {
        let Some(value) = (unsafe { view.argument(6, i) }) else { continue };
        let Some(stamp) = unsafe { value.get::<i64>(9) }.and_then(Stamp::from_utc) else { continue };
        if stamp.day != today {
            continue;
        }
        let Some(id) = (unsafe { value.get::<u32>(8) }) else { continue };
        recent.push((stamp, id, i));
    }
    recent.sort_unstable_by_key(|(stamp, id, _)| std::cmp::Reverse((stamp.utc, *id)));
    recent.dedup_by_key(|(stamp, id, _)| (stamp.utc, *id));
    let mut records = Vec::with_capacity(recent.len().min(super::LIMIT));
    for (stamp, id, i) in recent {
        if let Some(row) = unsafe { view.argument(6, i).and_then(|v| record(&v, body, id, stamp)) } {
            records.push(row);
            if records.len() == super::LIMIT {
                break;
            }
        }
    }
    Ok(records)
}

#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(access(Some(0)), Access::Unspecified);
    assert_eq!(access(Some(1)), Access::Allowed);
    assert_eq!(access(Some(2)), Access::Denied);
    assert_eq!(access(None), Access::Unavailable);
    for denied in [Access::Unspecified, Access::Denied, Access::Unavailable, Access::Failed] {
        assert_eq!(after_access::<()>(denied, || panic!("notification read without consent")), Err(denied));
    }
    assert_eq!(after_access(Access::Allowed, || Ok(7)), Ok(7));
    // Exercise only the WinRT string ABI, without acquiring a notification listener.
    let value = Text::new("  会议提醒  \n 测试  ").unwrap();
    assert_eq!(value.display(64), "会议提醒 测试");
    assert_eq!(value.display(4), "会议");
    assert!(!value.unchanged(&value.display(64)));
    let title = Text::new("合成测试群").unwrap();
    assert!(title.unchanged("合成测试群"));
    assert!(!title.unchanged("合成测试"));
}
