//! A Native Wi-Fi handle exists only for one user-requested operation.
//! No profile contents, keys, network traffic, or background discovery.
use super::*;
use std::ptr::null;

#[repr(C)]
struct Adapter {
    id: Guid,
    description: [u16; 256],
    state: u32,
}
#[repr(C)]
struct Ssid {
    size: u32,
    octets: [u8; 32],
}
#[repr(C)]
struct Available {
    profile: [u16; 256],
    ssid: Ssid,
    bss: u32,
    aps: u32,
    possible: i32,
    reason: u32,
    count: u32,
    phy: [u32; 8],
    more: i32,
    quality: u32,
    secure: i32,
    auth: u32,
    cipher: u32,
    flags: u32,
    reserved: u32,
}
#[repr(C)]
struct Parameters {
    mode: u32,
    profile: *const u16,
    ssid: *const Ssid,
    bssids: H,
    bss: u32,
    flags: u32,
}
extern "system" {
    fn LoadLibraryExW(name: *const u16, file: H, flags: u32) -> H;
    fn GetProcAddress(module: H, name: *const u8) -> H;
    fn FreeLibrary(module: H) -> i32;
    fn MultiByteToWideChar(page: u32, flags: u32, src: *const u8, n: i32, out: *mut u16, cap: i32) -> i32;
}

type Outcome<T> = Result<T, &'static str>;
const UNAVAILABLE: &str = "无线网络服务不可用";
const STALE: &str = "网络状态已变化，请刷新后重新选择";
const FAILED: &str = "操作未完成，请在 Windows 网络面板检查";
fn check(code: u32) -> Outcome<()> {
    match code {
        0 => Ok(()),
        5 => Err("访问受限，请检查 Windows 位置权限"),
        1062 | 1060 => Err(UNAVAILABLE),
        1168 => Err(STALE),
        0x80342002 => Err("请先打开 Wi-Fi"),
        _ => Err(FAILED),
    }
}
fn decode(ssid: &[u8]) -> String {
    let text = if let Ok(s) = std::str::from_utf8(ssid) {
        s.to_owned()
    } else {
        let mut buf = [0u16; 64];
        let n = unsafe { MultiByteToWideChar(0, 0, ssid.as_ptr(), ssid.len() as i32, buf.as_mut_ptr(), 64) };
        if n > 0 {
            String::from_utf16_lossy(&buf[..n as usize])
        } else {
            String::from_utf8_lossy(ssid).into_owned()
        }
    };
    let clean:String=text.chars().map(|ch|if ch.is_control() || matches!(ch,'\u{061c}'|'\u{200e}'|'\u{200f}'|'\u{2028}'..='\u{202e}'|'\u{2066}'..='\u{2069}'){'\u{fffd}'}else{ch}).collect();
    if clean.trim().is_empty() {
        "未命名网络".into()
    } else {
        clean
    }
}
impl Available {
    fn convert(&self, adapter: Guid) -> Option<Row> {
        let connected = self.flags & 1 != 0;
        if self.bss != 1 || self.ssid.size == 0 || self.ssid.size > 32 {
            return None;
        }
        let ssid = &self.ssid.octets[..self.ssid.size as usize];
        let end = self.profile.iter().position(|&v| v == 0)?;
        Some(Row {
            adapter,
            name: decode(ssid),
            ssid: ssid.to_vec(),
            profile: self.profile[..end].to_vec(),
            connected,
            usable: self.possible != 0,
            secure: self.secure != 0,
            quality: self.quality.min(100),
            auth: self.auth,
            cipher: self.cipher,
        })
    }
}

struct Module(H);
impl Drop for Module {
    fn drop(&mut self) {
        unsafe {
            FreeLibrary(self.0);
        }
    }
}
struct Client {
    _module: Module,
    h: H,
    close: unsafe extern "system" fn(H, H) -> u32,
    free: unsafe extern "system" fn(H),
    interfaces: unsafe extern "system" fn(H, H, &mut H) -> u32,
    networks: unsafe extern "system" fn(H, &Guid, u32, H, &mut H) -> u32,
    scan: unsafe extern "system" fn(H, &Guid, H, H, H) -> u32,
    connect: unsafe extern "system" fn(H, &Guid, &Parameters, H) -> u32,
    disconnect: unsafe extern "system" fn(H, &Guid, H) -> u32,
    delete: unsafe extern "system" fn(H, &Guid, *const u16, H) -> u32,
}
impl Drop for Client {
    fn drop(&mut self) {
        if self.h != 0 {
            unsafe {
                (self.close)(self.h, 0);
            }
        }
    }
}
impl Client {
    fn open() -> Outcome<Self> {
        let module = unsafe { LoadLibraryExW(wide("wlanapi.dll").as_ptr(), 0, 0x800) };
        if module == 0 {
            return Err(UNAVAILABLE);
        }
        let library = Module(module);
        macro_rules! api {
            ($name:literal) => {{
                let address = unsafe { GetProcAddress(module, concat!($name, "\0").as_ptr()) };
                if address == 0 {
                    return Err(UNAVAILABLE);
                }
                unsafe { std::mem::transmute(address) }
            }};
        }
        let open: unsafe extern "system" fn(u32, H, &mut u32, &mut H) -> u32 = api!("WlanOpenHandle");
        let mut client = Self {
            _module: library,
            h: 0,
            close: api!("WlanCloseHandle"),
            free: api!("WlanFreeMemory"),
            interfaces: api!("WlanEnumInterfaces"),
            networks: api!("WlanGetAvailableNetworkList"),
            scan: api!("WlanScan"),
            connect: api!("WlanConnect"),
            disconnect: api!("WlanDisconnect"),
            delete: api!("WlanDeleteProfile"),
        };
        check(unsafe { open(2, 0, &mut 0, &mut client.h) })?;
        Ok(client)
    }
    // Native lists start with two DWORDs followed by aligned inline records.
    unsafe fn list<T, R>(&self, ptr: H, map: impl FnOnce(&[T]) -> R) -> Outcome<R> {
        if ptr == 0 {
            return Err(UNAVAILABLE);
        }
        let n = *(ptr as *const u32) as usize;
        let result = if n > 4096 {
            Err(UNAVAILABLE)
        } else {
            Ok(map(std::slice::from_raw_parts((ptr as *const u8).add(8).cast::<T>(), n)))
        };
        (self.free)(ptr);
        result
    }
    fn adapters(&self) -> Outcome<Vec<Guid>> {
        let mut ptr = 0;
        let adapters: Vec<Guid> = unsafe {
            check((self.interfaces)(self.h, 0, &mut ptr))?;
            self.list(ptr, |data: &[Adapter]| data.iter().map(|r| r.id).collect())?
        };
        if adapters.is_empty() {
            return Err("未检测到无线网卡");
        }
        Ok(adapters)
    }
    fn read(&self, id: &Guid) -> Outcome<Vec<Row>> {
        let mut ptr = 0;
        unsafe {
            check((self.networks)(self.h, id, 0, 0, &mut ptr))?;
            self.list(ptr, |data: &[Available]| data.iter().filter_map(|r| r.convert(*id)).collect())
        }
    }
    fn change(&self, kind: Kind, row: &Row, stop: &AtomicBool) -> Outcome<()> {
        let id = &row.adapter;
        let mut name = row.profile.clone();
        name.push(0);
        let rows = self.read(id)?;
        if !can_change(kind, row, &rows) {
            return Err(STALE);
        }
        if stop.load(Ordering::Acquire) {
            return Err(STALE);
        }
        // Revalidate against the unfiltered adapter list before each write.
        match kind {
            Kind::Forget => return check(unsafe { (self.delete)(self.h, id, name.as_ptr(), 0) }),
            Kind::Disconnect => check(unsafe { (self.disconnect)(self.h, id, 0) })?,
            Kind::Connect => {
                let mut ssid = Ssid { size: row.ssid.len() as u32, octets: [0; 32] };
                ssid.octets[..row.ssid.len()].copy_from_slice(&row.ssid);
                let params = Parameters {
                    mode: if row.saved() { 0 } else { 3 },
                    profile: if row.saved() { name.as_ptr() } else { null() },
                    ssid: if row.saved() { null() } else { &ssid },
                    bssids: 0,
                    bss: 1,
                    flags: 0,
                };
                check(unsafe { (self.connect)(self.h, id, &params, 0) })?;
            }
            _ => return Err(STALE),
        }
        let joining = kind == Kind::Connect;
        for _ in 0..if joining { 48 } else { 20 } {
            wait(stop, 5)?;
            let connected = self
                .read(id)?
                .iter()
                .any(|r| r.connected && r.same(row) && (!row.saved() || row.profile == r.profile));
            if joining == connected {
                return Ok(());
            }
        }
        Err(FAILED)
    }
}
fn wait(stop: &AtomicBool, cycles: usize) -> Outcome<()> {
    for _ in 0..cycles {
        if stop.load(Ordering::Acquire) {
            return Err(STALE);
        }
        thread::sleep(Duration::from_millis(50));
    }
    Ok(())
}
pub(super) fn run(kind: Kind, target: Option<Row>, stop: &AtomicBool) -> Outcome<Vec<Row>> {
    let client = Client::open()?;
    let ids = client.adapters()?;
    if stop.load(Ordering::Acquire) {
        return Err(STALE);
    }
    if kind == Kind::Refresh {
        // Windows updates its cache asynchronously. Scan all adapters in parallel
        // only after the user requests refresh. No timer or subscription survives.
        let mut started = false;
        let mut error = UNAVAILABLE;
        for id in &ids {
            if stop.load(Ordering::Acquire) {
                return Err(STALE);
            }
            match check(unsafe { (client.scan)(client.h, id, 0, 0, 0) }) {
                Ok(()) => started = true,
                Err(e) => error = e,
            }
        }
        if !started {
            return Err(error);
        }
        wait(stop, 75)?;
    } else if kind != Kind::List {
        client.change(kind, &target.ok_or(STALE)?, stop)?;
    }
    let mut result = Vec::new();
    let mut failure = None;
    for id in ids {
        if stop.load(Ordering::Acquire) {
            return Err(STALE);
        }
        match client.read(&id) {
            Ok(rows) => result.extend(rows.into_iter().filter(|r| r.usable || r.connected)),
            Err(e) => failure = Some(e),
        }
    }
    if result.is_empty() {
        if let Some(e) = failure {
            return Err(e);
        }
    }
    Ok(sorted(result))
}
#[cfg(native_test)]
pub(super) fn check_layout() {
    assert_eq!(std::mem::size_of::<Adapter>(), 532);
    assert_eq!(std::mem::size_of::<Available>(), 628);
    assert_eq!(std::mem::size_of::<Parameters>(), 40);
    assert_eq!(decode(b"home\x00wifi"), "home�wifi");
    assert_eq!(decode("a\u{202e}b".as_bytes()), "a�b");
    let mut row: Available = unsafe { std::mem::zeroed() };
    row.bss = 1;
    row.ssid.size = 33;
    assert!(row.convert([0; 4]).is_none());
    row.ssid.size = 4;
    row.quality = 500;
    row.ssid.octets[..4].copy_from_slice(b"demo");
    assert_eq!(row.convert([0; 4]).unwrap().quality, 100);
}
