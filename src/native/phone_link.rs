//! Windows-only discovery: listen for the ADB device interface. PAN traffic
//! must actually route through a Bluetooth adapter even if a Wi-Fi IP is pasted.
use crate::win::{string, wide, H};
use std::{
    collections::HashSet,
    ffi::CStr,
    net::Ipv4Addr,
    sync::mpsc::{self, Receiver},
    thread,
    time::Instant,
};

#[repr(C)]
struct Adapter {
    length: u32,
    index: u32,
    next: *const Adapter,
    id: *const i8,
    addresses: [usize; 5],
    description: *const u16,
    friendly: *const u16,
    mac: [u8; 8],
    mac_length: u32,
    flags: u32,
    mtu: u32,
    kind: u32,
    status: u32,
    ipv6: u32,
    zone: [u32; 16],
    prefix: usize,
    tx: u64,
    rx: u64,
    wins: usize,
    gateway: *const Gateway,
}
#[repr(C)]
struct Gateway {
    align: u64,
    next: *const Gateway,
    address: *const u8,
    length: i32,
}
#[repr(C)]
struct Filter {
    size: u32,
    kind: u32,
    reserved: u32,
    guid: [u8; 16],
    name: u16,
}
// F72FE0D4-CBCB-407D-8814-9ED673D0DD6B in GUID memory order.
const ANDROID: [u8; 16] =
    [0xd4, 0xe0, 0x2f, 0xf7, 0xcb, 0xcb, 0x7d, 0x40, 0x88, 0x14, 0x9e, 0xd6, 0x73, 0xd0, 0xdd, 0x6b];

thread_local! {
    static UNPLUGGED:std::cell::RefCell<Option<HashSet<String>>>=const{std::cell::RefCell::new(None)};
}

fn removal(data: &[u8]) -> Option<String> {
    if data.get(4..8)? != 5u32.to_le_bytes() || data.get(12..28)? != ANDROID {
        return None;
    }
    let name: Vec<u16> = data
        .get(28..)?
        .chunks_exact(2)
        .map(|b| u16::from_le_bytes([b[0], b[1]]))
        .take_while(|c| *c != 0)
        .collect();
    (!name.is_empty()).then(|| string(&name).to_ascii_lowercase())
}

// Capture only removals from the registration on this UI thread. An entire
// unplug/replug cycle may happen between timer ticks, with an identical path.
pub(super) unsafe fn removed(param: H) {
    UNPLUGGED.with(|q| {
        let mut q = q.borrow_mut();
        let Some(paths) = q.as_mut() else { return };
        if paths.len() >= 64 {
            return;
        }
        let len = (param as *const u32).read_unaligned() as usize;
        if !(30..=65536).contains(&len) {
            return;
        }
        if let Some(path) = removal(std::slice::from_raw_parts(param as *const u8, len)) {
            paths.insert(path);
        }
    });
}

extern "system" {
    fn GetAdaptersAddresses(family: u32, flags: u32, reserved: H, data: *mut Adapter, size: &mut u32) -> u32;
    fn GetBestInterface(dst: u32, index: &mut u32) -> u32;
    fn RegGetValueW(
        key: H,
        path: *const u16,
        value: *const u16,
        flags: u32,
        ty: *mut u32,
        buf: *mut u32,
        len: *mut u32,
    ) -> i32;
    fn RegisterDeviceNotificationW(hwnd: H, filter: &Filter, flags: u32) -> H;
    fn UnregisterDeviceNotification(handle: H) -> i32;
    fn CM_Get_Device_Interface_List_SizeW(len: &mut u32, guid: *const u8, device: H, flags: u32) -> u32;
    fn CM_Get_Device_Interface_ListW(guid: *const u8, device: H, list: *mut u16, n: u32, flags: u32) -> u32;
}

fn is_pan(name: &str, kind: u32, instance: &str) -> bool {
    if instance.to_ascii_uppercase().starts_with(r"BTH\MS_BTHPAN") {
        return true;
    }
    if kind == 71 {
        return false;
    }
    let lower = name.to_ascii_lowercase();
    (lower.contains("bluetooth") || lower.contains("蓝牙"))
        && ["personal area", "pan", "个人区域", "个人局域"].iter().any(|v| lower.contains(v))
}
unsafe fn bluetooth(row: &Adapter) -> bool {
    let mut instance = [0u16; 512];
    if !row.id.is_null() {
        let adapter = CStr::from_ptr(row.id).to_string_lossy();
        let key = wide(&format!(
            r"SYSTEM\CurrentControlSet\Control\Network\{{4D36E972-E325-11CE-BFC1-08002BE10318}}\{adapter}\Connection"
        ));
        if RegGetValueW(
            -2147483646,
            key.as_ptr(),
            wide("PnpInstanceID").as_ptr(),
            2,
            std::ptr::null_mut(),
            instance.as_mut_ptr().cast(),
            &mut 1024,
        ) != 0
        {
            instance[0] = 0;
        }
    }
    let mut length = 0;
    let label = if row.description.is_null() {
        String::new()
    } else {
        while length < 1024 && *row.description.add(length) != 0 {
            length += 1;
        }
        String::from_utf16_lossy(std::slice::from_raw_parts(row.description, length))
    };
    is_pan(&label, row.kind, &string(&instance))
}
pub(super) fn gateway() -> Result<Ipv4Addr, &'static str> {
    let mut size = 16 * 1024;
    let mut found = None;
    for _ in 0..3 {
        if size == 0 || size > 4 * 1024 * 1024 {
            break;
        }
        let mut storage = vec![0u64; (size as usize).div_ceil(8)];
        let mut at = storage.as_mut_ptr().cast::<Adapter>();
        // AF_INET, GAA_FLAG_INCLUDE_GATEWAYS and skip unused linked lists.
        let code = unsafe { GetAdaptersAddresses(2, 0x8f, 0, at, &mut size) };
        if code == 111 {
            continue;
        }
        if code != 0 {
            break;
        }
        // These pointers all belong to the successful adapter snapshot above.
        unsafe {
            while !at.is_null() {
                let row = &*at;
                at = row.next.cast_mut();
                if row.length < std::mem::size_of::<Adapter>() as u32 || row.status != 1 || !bluetooth(row) {
                    continue;
                }
                let mut next = row.gateway;
                while let Some(g) = next.as_ref() {
                    next = g.next;
                    if g.length < 16 || g.address.is_null() || g.address.cast::<u16>().read_unaligned() != 2 {
                        continue;
                    }
                    let addr = g.address.add(4).cast::<u32>().read_unaligned();
                    let mut route = 0;
                    if addr == 0 || GetBestInterface(addr, &mut route) != 0 || route != row.index {
                        continue;
                    }
                    let addr = Ipv4Addr::from(addr.to_ne_bytes());
                    if found.is_some_and(|previous| previous != addr) {
                        return Err("检测到多个蓝牙网络，请仅保留目标手机的个人区域网。");
                    }
                    found = Some(addr);
                }
            }
        }
        break;
    }
    found.ok_or("未找到手机蓝牙网络，请在蓝牙设置中加入手机的个人区域网。")
}

fn connected() -> Option<HashSet<String>> {
    let mut n = 0;
    unsafe {
        if CM_Get_Device_Interface_List_SizeW(&mut n, ANDROID.as_ptr(), 0, 0) != 0
            || n == 0
            || n > 1024 * 1024
        {
            return None;
        }
        let mut data = vec![0u16; n as usize];
        if CM_Get_Device_Interface_ListW(ANDROID.as_ptr(), 0, data.as_mut_ptr(), n, 0) != 0 {
            return None;
        }
        Some(
            data.split(|v| *v == 0)
                .filter(|s| !s.is_empty())
                .map(|s| string(s).to_ascii_lowercase())
                .collect(),
        )
    }
}

#[derive(Default)]
pub(super) struct Watcher {
    handle: H,
    present: HashSet<String>,
    claimed: HashSet<String>,
    last: Option<Instant>,
    pending: Option<Receiver<Option<HashSet<String>>>>,
    dirty: bool,
    known: bool,
}
impl Watcher {
    pub fn refresh(&mut self) {
        self.dirty = true;
    }
    pub fn poll(&mut self, hwnd: H) {
        if self.last.is_none() {
            let filter = Filter {
                size: std::mem::size_of::<Filter>() as u32,
                kind: 5,
                reserved: 0,
                guid: ANDROID,
                name: 0,
            };
            self.handle = unsafe { RegisterDeviceNotificationW(hwnd, &filter, 0) };
            if self.handle != 0 {
                UNPLUGGED.with(|q| *q.borrow_mut() = Some(HashSet::new()));
            }
        }
        UNPLUGGED.with(|q| {
            if let Some(paths) = q.borrow_mut().as_mut() {
                for path in paths.drain() {
                    self.present.remove(&path);
                    self.claimed.remove(&path);
                    self.pending = None;
                    self.dirty = true;
                }
            }
        });
        if let Some(rx) = &self.pending {
            match rx.try_recv() {
                Ok(Some(set)) => {
                    self.apply(set);
                    self.known = true;
                }
                Err(mpsc::TryRecvError::Empty) => return,
                _ => self.known = false,
            }
            self.pending = None;
        }
        if self.last.is_none()
            || self.dirty
            || ((!self.known || self.handle == 0) && self.last.is_some_and(|t| t.elapsed().as_secs() >= 4))
        {
            let (tx, rx) = mpsc::channel();
            self.last = Some(Instant::now());
            self.dirty = false;
            self.pending = Some(rx);
            thread::spawn(move || {
                let _ = tx.send(connected());
            });
        }
    }
    fn apply(&mut self, set: HashSet<String>) {
        self.claimed.retain(|p| set.contains(p));
        self.present = set;
    }
    pub fn claim_manual(&mut self) {
        self.claimed.extend(self.present.iter().cloned());
    }
    pub fn claim(&mut self) -> Option<String> {
        if self.present.len() != 1 || self.pending.is_some() || !self.known {
            return None;
        }
        let path = self.present.iter().next()?;
        self.claimed.insert(path.clone()).then(|| path.clone())
    }
    pub fn contains(&self, id: &str) -> bool {
        self.present.contains(id)
    }
    pub fn ambiguous(&self) -> bool {
        self.present.len() > 1
    }
    pub fn release(&mut self, id: &str) {
        self.claimed.remove(id);
    }
}
impl Drop for Watcher {
    fn drop(&mut self) {
        if self.handle != 0 {
            UNPLUGGED.with(|q| *q.borrow_mut() = None);
            unsafe {
                UnregisterDeviceNotification(self.handle);
            }
        }
    }
}
#[cfg(native_test)]
pub(super) fn check() {
    let mut event = vec![0u8; 28];
    event[4] = 5;
    event[12..28].copy_from_slice(&ANDROID);
    event.extend("USB-Test\0".encode_utf16().flat_map(|w| w.to_le_bytes()));
    assert_eq!(removal(&event).as_deref(), Some("usb-test"));
    event[4] = 2;
    assert_eq!(removal(&event), None);
    assert_eq!(removal(&[]), None);
    assert!(is_pan("Bluetooth Device (Personal Area Network)", 6, ""));
    assert!(!is_pan("Bluetooth Device (Personal Area Network)", 71, ""));
    assert!(is_pan("Generic", 6, r"BTH\MS_BTHPAN\0"));
    assert_eq!(std::mem::offset_of!(Adapter, gateway), 208);
    let mut w = Watcher::default();
    w.known = true;
    w.apply(["a".into(), "b".into()].into());
    assert_eq!(w.claim(), None);
    w.apply(["a".into()].into());
    assert_eq!(w.claim().as_deref(), Some("a"));
    assert_eq!(w.claim(), None);
    w.apply(HashSet::new());
    assert!(!w.contains("a"));
    w.apply(["a".into()].into());
    w.claim_manual();
    assert_eq!(w.claim(), None);
    w.release("a");
    assert_eq!(w.claim().as_deref(), Some("a"));
}
