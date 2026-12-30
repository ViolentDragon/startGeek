//! Brightness is tied to the exact monitor containing the Dock. WMI is
//! used for internal panels; an unambiguous DDC/CI endpoint is the fallback.
use super::*;
#[repr(C)]
struct Screen {
    size: u32,
    screen: Rect,
    work: Rect,
    flags: u32,
    name: [u16; 32],
}
#[repr(C)]
struct DisplayDevice {
    size: u32,
    name: [u16; 32],
    description: [u16; 128],
    flags: u32,
    id: [u16; 128],
    key: [u16; 128],
}
#[repr(C, packed)]
struct Physical {
    handle: H,
    description: [u16; 128],
}

extern "system" {
    fn MonitorFromPoint(p: Point, flags: u32) -> H;
    fn GetMonitorInfoW(h: H, display: &mut Screen) -> i32;
    fn EnumDisplayDevicesW(name: *const u16, index: u32, info: &mut DisplayDevice, flags: u32) -> i32;
    fn LoadLibraryExW(name: *const u16, file: H, flags: u32) -> H;
    fn FreeLibrary(module: H) -> i32;
    fn GetProcAddress(module: H, name: *const u8) -> H;
    fn CoSetProxyBlanket(
        proxy: H,
        service: u32,
        auth: u32,
        name: H,
        level: u32,
        impersonation: u32,
        id: H,
        caps: u32,
    ) -> i32;
    fn SysAllocString(text: *const u16) -> H;
    fn VariantClear(value: &mut Variant) -> i32;
}

fn device_path(path: &str) -> Option<String> {
    let mut parts = path.split('#');
    let (_class, model, instance, _guid) = (parts.next()?, parts.next()?, parts.next()?, parts.next()?);
    if model.is_empty() || instance.is_empty() {
        return None;
    }
    Some(format!(r"DISPLAY\{model}\{instance}_"))
}
fn identity(h: H) -> Option<String> {
    unsafe {
        let mut screen: Screen = std::mem::zeroed();
        screen.size = std::mem::size_of::<Screen>() as u32;
        let mut device: DisplayDevice = std::mem::zeroed();
        device.size = std::mem::size_of::<DisplayDevice>() as u32;
        if GetMonitorInfoW(h, &mut screen) == 0
            || EnumDisplayDevicesW(screen.name.as_ptr(), 0, &mut device, 1) == 0
        {
            return None;
        }
        device_path(&string(&device.id))
    }
}
struct Library(H);
impl Drop for Library {
    fn drop(&mut self) {
        unsafe {
            FreeLibrary(self.0);
        }
    }
}
fn brightness_range(low: u32, current: u32, high: u32, request: Option<i32>) -> Option<(u32, i32)> {
    if high <= low || current < low || current > high {
        return None;
    }
    let range = (high - low) as u64;
    let value =
        request.map_or(current, |percent| low + ((range * percent.clamp(0, 100) as u64 + 50) / 100) as u32);
    Some((value, (((value - low) as u64 * 100 + range / 2) / range) as i32))
}
fn ddc(h: H, level: Option<i32>, cancel: &AtomicBool) -> Option<i32> {
    // System32 only. A missing DLL or missing export disables just this path.
    unsafe {
        let module = LoadLibraryExW(wide("dxva2.dll").as_ptr(), 0, 0x800);
        if module == 0 {
            return None;
        }
        let _library = Library(module);
        macro_rules! api {
            ($name:literal,$ty:ty) => {{
                let address = GetProcAddress(module, concat!($name, "\0").as_ptr());
                if address == 0 {
                    return None;
                }
                std::mem::transmute::<H, $ty>(address)
            }};
        }
        let count =
            api!("GetNumberOfPhysicalMonitorsFromHMONITOR", unsafe extern "system" fn(H, &mut u32) -> i32);
        let open =
            api!("GetPhysicalMonitorsFromHMONITOR", unsafe extern "system" fn(H, u32, &mut Physical) -> i32);
        let read =
            api!("GetMonitorBrightness", unsafe extern "system" fn(H, &mut u32, &mut u32, &mut u32) -> i32);
        let write = api!("SetMonitorBrightness", unsafe extern "system" fn(H, u32) -> i32);
        let close = api!("DestroyPhysicalMonitors", unsafe extern "system" fn(u32, &mut Physical) -> i32);
        let mut n = 0;
        let mut item: Physical = std::mem::zeroed();
        if count(h, &mut n) == 0 || n != 1 || open(h, 1, &mut item) == 0 {
            return None;
        }
        let result = (|| {
            let (mut low, mut value, mut high) = (0, 0, 0);
            if read(item.handle, &mut low, &mut value, &mut high) == 0 {
                return None;
            }
            let (raw, percent) = brightness_range(low, value, high, level)?;
            if level.is_some() && (cancel.load(Ordering::Acquire) || write(item.handle, raw) == 0) {
                return None;
            }
            Some(percent)
        })();
        close(1, &mut item);
        result
    }
}

struct Bstr(H);
impl Bstr {
    fn new(s: &str) -> Option<Self> {
        let h = unsafe { SysAllocString(wide(s).as_ptr()) };
        (h != 0).then_some(Self(h))
    }
}
impl Drop for Bstr {
    fn drop(&mut self) {
        unsafe {
            SysFreeString(self.0);
        }
    }
}
#[repr(C)]
#[derive(Default)]
struct Variant {
    kind: u16,
    reserved: [u16; 3],
    data: H,
    extra: H,
}
impl Drop for Variant {
    fn drop(&mut self) {
        unsafe {
            VariantClear(self);
        }
    }
}
impl Variant {
    fn get(row: &Com, key: &str) -> Option<Self> {
        let mut value = Self::default();
        let status = method!(row.0,4,*const u16=>wide(key).as_ptr(),i32=>0,*mut Self=>&mut value,H=>0,H=>0);
        (status >= 0).then_some(value)
    }
    fn text(&self) -> Option<String> {
        if self.kind != 8 || self.data == 0 {
            return None;
        }
        bstr(self.data)
    }
    fn number(&self) -> Option<i32> {
        match self.kind {
            17 => Some(self.data as u8 as i32),
            3 | 19 => Some(self.data as i32),
            _ => None,
        }
    }
}
fn wmi(device: &str, level: Option<i32>, cancel: &AtomicBool) -> Option<i32> {
    const CLASS: Id = iid(0x4590f811_1d3a_11d0_891f_00aa004b2e24);
    const LOCATOR: Id = iid(0xdc12a687_737f_11cf_884d_00aa004b2e24);
    let locator = Com::out(|out| unsafe { CoCreateInstance(&CLASS, 0, 1, &LOCATOR, out) })?;
    let ns = Bstr::new(r"ROOT\WMI")?;
    let service = Com::out(|out| method!(locator.0,3,H=>ns.0,H=>0,H=>0,H=>0,i32=>128,H=>0,H=>0,*mut H=>out))?;
    if unsafe { CoSetProxyBlanket(service.0, 10, 0, 0, 3, 3, 0, 0) } < 0 {
        return None;
    }
    let table = if level.is_none() { "WmiMonitorBrightness" } else { "WmiMonitorBrightnessMethods" };
    let language = Bstr::new("WQL")?;
    let statement = Bstr::new(&format!("SELECT * FROM {table} WHERE Active=TRUE"))?;
    let rows = Com::out(|out| method!(service.0,20,H=>language.0,H=>statement.0,i32=>0x30,H=>0,*mut H=>out))?;
    for _ in 0..32 {
        if cancel.load(Ordering::Acquire) {
            return None;
        }
        let mut count = 0;
        let row = Com::out(|out| method!(rows.0,4,i32=>600,u32=>1,*mut H=>out,*mut u32=>&mut count))?;
        let instance = Variant::get(&row, "InstanceName")?.text()?;
        if !instance.get(..device.len()).is_some_and(|v| v.eq_ignore_ascii_case(device)) {
            continue;
        }
        let Some(value) = level else {
            return Variant::get(&row, "CurrentBrightness")?.number().filter(|v| (0..=100).contains(v));
        };
        let path = Bstr::new(&Variant::get(&row, "__PATH")?.text()?)?;
        let method_name = Bstr::new("WmiSetBrightness")?;
        let class_name = Bstr::new(table)?;
        let class = Com::out(|out| method!(service.0,6,H=>class_name.0,i32=>0,H=>0,*mut H=>out,H=>0))?;
        let description = Com::out(|out| method!(class.0,19,H=>method_name.0,i32=>0,*mut H=>out,H=>0))?;
        let params = Com::out(|out| method!(description.0,15,i32=>0,*mut H=>out))?;
        for (name, kind, number) in [("Timeout", 3, 0), ("Brightness", 17, value.clamp(0, 100))] {
            let arg = Variant { kind, reserved: [0; 3], data: number as H, extra: 0 };
            if method!(params.0,5,*const u16=>wide(name).as_ptr(),i32=>0,*const Variant=>&arg,i32=>0) < 0 {
                return None;
            }
        }
        if cancel.load(Ordering::Acquire) {
            return None;
        }
        let result = Com::out(
            |out| method!(service.0,24,H=>path.0,H=>method_name.0,i32=>0,H=>0,H=>params.0,*mut H=>out,H=>0),
        )?;
        return (Variant::get(&result, "ReturnValue")?.number()? == 0).then_some(value);
    }
    None
}

#[derive(Clone, Copy, PartialEq, Debug)]
pub(super) struct Target {
    monitor: H,
    internal: bool,
}
pub(super) fn adjust(
    point: Point,
    previous: Option<Target>,
    level: Option<i32>,
    cancel: &AtomicBool,
) -> Option<(Target, i32)> {
    let h = unsafe { MonitorFromPoint(point, 0) };
    if h == 0 || previous.is_some_and(|d| d.monitor != h) || level.is_some() && previous.is_none() {
        return None;
    }
    if previous.is_none_or(|p| p.internal) {
        if let Some(value) = identity(h).and_then(|id| wmi(&id, level, cancel)) {
            return Some((Target { monitor: h, internal: true }, value));
        }
    }
    if previous.is_some_and(|p| p.internal) || cancel.load(Ordering::Acquire) {
        return None;
    }
    ddc(h, level, cancel).map(|v| (Target { monitor: h, internal: false }, v))
}
#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(device_path(r"\\?\DISPLAY#M123#ABC#{...}").as_deref(), Some(r"DISPLAY\M123\ABC_"));
    assert!(device_path("invalid").is_none());
    assert_eq!(brightness_range(50, 54, 250, Some(75)), Some((200, 75)));
    assert_eq!(brightness_range(20, 60, 100, None), Some((60, 50)));
    assert!(brightness_range(50, 20, 250, None).is_none());
    assert!(brightness_range(50, 50, 50, None).is_none());
    assert_eq!(brightness_range(0, 1, u32::MAX, Some(100)), Some((u32::MAX, 100)));
    assert_eq!(std::mem::size_of::<Variant>(), 24);
}
