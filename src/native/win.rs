//! Win32 ABI for the UI thread. Handles are pointer-sized even on 64-bit Windows.
use std::{mem, ptr};
pub type H = isize;
// Keep expensive decoding and Shell extraction behind interactive UI work.
// Only call from the dedicated workers, never the owning window thread.
pub fn background_priority() {
    extern "system" {
        fn GetCurrentThread() -> H;
        fn SetThreadPriority(thread: H, priority: i32) -> i32;
    }
    unsafe {
        SetThreadPriority(GetCurrentThread(), -1);
    }
}
pub fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}
pub fn string(s: &[u16]) -> String {
    String::from_utf16_lossy(s.split(|&c| c == 0).next().unwrap_or_default())
}

#[repr(C)]
#[derive(Copy, Clone, Default, PartialEq, Debug)]
pub struct Point {
    pub x: i32,
    pub y: i32,
}
#[repr(C)]
#[derive(Copy, Clone, Default, PartialEq, Debug)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub right: i32,
    pub bottom: i32,
}
pub fn rect(x: i32, y: i32, w: i32, h: i32) -> Rect {
    Rect { x, y, right: x + w, bottom: y + h }
}
impl Rect {
    pub fn w(self) -> i32 {
        self.right - self.x
    }
    pub fn h(self) -> i32 {
        self.bottom - self.y
    }
    pub fn inside(self, p: Point) -> bool {
        p.x >= self.x && p.y >= self.y && p.x < self.right && p.y < self.bottom
    }
    pub fn inset(self, n: i32) -> Self {
        rect(self.x + n, self.y + n, self.w() - 2 * n, self.h() - 2 * n)
    }
    pub fn scaled(self, s: f32) -> Self {
        Rect {
            x: scale(self.x, s),
            y: scale(self.y, s),
            right: scale(self.right, s),
            bottom: scale(self.bottom, s),
        }
    }
}
pub fn scale(v: i32, s: f32) -> i32 {
    (v as f32 * s).round() as i32
}
#[repr(C)]
#[derive(Default, Clone, Copy)]
pub struct Msg {
    pub hwnd: H,
    pub id: u32,
    pub w: usize,
    pub l: H,
    pub time: u32,
    pub point: Point,
    pub extra: u32,
}
#[repr(C)]
pub struct Class {
    pub style: u32,
    pub proc: unsafe extern "system" fn(H, u32, usize, H) -> H,
    pub class_bytes: i32,
    pub window_bytes: i32,
    pub instance: H,
    pub icon: H,
    pub cursor: H,
    pub background: H,
    pub menu: *const u16,
    pub name: *const u16,
}
#[repr(C)]
#[derive(Default)]
pub struct Time {
    pub year: u16,
    pub month: u16,
    pub weekday: u16,
    pub day: u16,
    pub hour: u16,
    pub minute: u16,
    pub second: u16,
    pub ms: u16,
}
#[repr(C)]
struct OpenFile {
    size: u32,
    owner: H,
    instance: H,
    filter: *const u16,
    custom: H,
    custom_len: u32,
    index: u32,
    path: *mut u16,
    max: u32,
    title: H,
    title_len: u32,
    initial: H,
    caption: H,
    flags: u32,
    offset: u16,
    extension: u16,
    default_ext: H,
    custom_data: H,
    hook: H,
    template: H,
    reserved: H,
    flag: u32,
    extra: u32,
}
extern "system" {
    pub fn GetModuleHandleW(name: *const u16) -> H;
    pub fn RegisterClassW(class: &Class) -> u16;
    pub fn CreateWindowExW(
        ex: u32,
        class: *const u16,
        text: *const u16,
        style: u32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        parent: H,
        menu: H,
        module: H,
        param: H,
    ) -> H;
    pub fn DefWindowProcW(hwnd: H, id: u32, w: usize, l: H) -> H;
    pub fn GetMessageW(msg: &mut Msg, window: H, first: u32, last: u32) -> i32;
    pub fn TranslateMessage(msg: &Msg) -> i32;
    pub fn DispatchMessageW(msg: &Msg) -> H;
    pub fn ShowWindow(hwnd: H, show: i32) -> i32;
    pub fn DestroyWindow(hwnd: H) -> i32;
    pub fn GetDC(hwnd: H) -> H;
    pub fn ReleaseDC(hwnd: H, dc: H) -> i32;
    pub fn ValidateRect(hwnd: H, rect: H) -> i32;
    pub fn InvalidateRect(hwnd: H, rect: H, erase: i32) -> i32;
    pub fn SetWindowRgn(hwnd: H, r: H, redraw: i32) -> i32;
    pub fn SetWindowPos(hwnd: H, after: H, x: i32, y: i32, w: i32, h: i32, flags: u32) -> i32;
    pub fn GetWindowRect(hwnd: H, rect: &mut Rect) -> i32;
    pub fn GetClientRect(hwnd: H, rect: &mut Rect) -> i32;
    pub fn GetCursorPos(p: &mut Point) -> i32;
    pub fn GetDpiForSystem() -> u32;
    pub fn SetProcessDpiAwarenessContext(value: H) -> i32;
    pub fn GetForegroundWindow() -> H;
    pub fn SetForegroundWindow(hwnd: H) -> i32;
    pub fn SetFocus(hwnd: H) -> H;
    pub fn SetCapture(hwnd: H) -> H;
    pub fn ReleaseCapture() -> i32;
    pub fn IsIconic(hwnd: H) -> i32;
    pub fn IsWindowVisible(hwnd: H) -> i32;
    pub fn IsWindow(hwnd: H) -> i32;
    pub fn LoadIconW(inst: H, name: usize) -> H;
    pub fn LoadCursorW(inst: H, name: usize) -> H;
    pub fn SetCursor(cur: H) -> H;
    pub fn RegisterHotKey(hwnd: H, id: i32, modifiers: u32, key: u32) -> i32;
    pub fn UnregisterHotKey(hwnd: H, id: i32) -> i32;
    pub fn RegisterWindowMessageW(name: *const u16) -> u32;
    pub fn RegisterShellHookWindow(hwnd: H) -> i32;
    pub fn DeregisterShellHookWindow(hwnd: H) -> i32;
    pub fn GetWindowTextW(hwnd: H, text: *mut u16, len: i32) -> i32;
    pub fn SetWindowTextW(hwnd: H, s: *const u16) -> i32;
    pub fn SendMessageW(hwnd: H, msg: u32, w: usize, l: H) -> H;
    pub fn PostMessageW(hwnd: H, msg: u32, w: usize, l: H) -> i32;
    pub fn GetKeyState(key: i32) -> i16;
    pub fn SetTimer(hwnd: H, id: usize, ms: u32, proc: H) -> usize;
    pub fn KillTimer(hwnd: H, id: usize) -> i32;
    pub fn GetLocalTime(out: &mut Time);
    pub fn WaitForSingleObject(event: H, ms: u32) -> u32;
    pub fn CloseHandle(handle: H) -> i32;
    pub fn CoInitializeEx(reserved: H, mode: u32) -> i32;
    pub fn CoUninitialize();
    pub fn CreatePopupMenu() -> H;
    pub fn AppendMenuW(menu: H, flags: u32, id: usize, text: *const u16) -> i32;
    pub fn TrackPopupMenuEx(menu: H, flags: u32, x: i32, y: i32, owner: H, params: H) -> i32;
    pub fn DestroyMenu(menu: H) -> i32;
    pub fn MessageBoxW(hwnd: H, text: *const u16, title: *const u16, mode: u32) -> i32;
    pub fn DragAcceptFiles(hwnd: H, allow: i32);
    pub fn DragQueryFileW(data: H, id: u32, buf: *mut u16, n: u32) -> u32;
    pub fn DragFinish(data: H);
    fn GetOpenFileNameW(ofn: &mut OpenFile) -> i32;
    pub fn CreateRoundRectRgn(x: i32, y: i32, r: i32, b: i32, ew: i32, eh: i32) -> H;
    pub fn DeleteObject(obj: H) -> i32;
    pub fn SelectObject(dc: H, obj: H) -> H;
    pub fn CreateFontW(
        height: i32,
        width: i32,
        esc: i32,
        orientation: i32,
        weight: i32,
        it: u32,
        ul: u32,
        strike: u32,
        charset: u32,
        precision: u32,
        clip: u32,
        quality: u32,
        family: u32,
        face: *const u16,
    ) -> H;
    pub fn SetTextColor(dc: H, color: u32) -> u32;
    pub fn SetBkColor(dc: H, color: u32) -> u32;
    pub fn GetStockObject(index: i32) -> H;
    pub fn SetDCBrushColor(dc: H, color: u32) -> u32;
    fn OpenEventW(access: u32, inherit: i32, name: *const u16) -> H;
    fn SystemParametersInfoW(action: u32, arg: u32, rect: &mut Rect, flags: u32) -> i32;
    fn SHBrowseForFolderW(info: *const H) -> H;
    fn SHGetPathFromIDListW(id: H, path: *mut u16) -> i32;
    fn CoTaskMemFree(id: H);
}
pub fn alongside() -> bool {
    // Query the parallel launcher's event without signalling it.
    let event = unsafe { OpenEventW(0x100000, 0, wide("Local\\Qige.Rust.Preview.v1").as_ptr()) };
    if event == 0 {
        return false;
    }
    unsafe {
        CloseHandle(event);
    }
    true
}
pub fn workarea() -> Rect {
    let mut r = desktop();
    unsafe {
        SystemParametersInfoW(48, 0, &mut r, 0);
    }
    r
}
pub fn folder(owner: H) -> Option<String> {
    let mut buf = [0; 260];
    let prompt = wide("选择要扫描的软件文件夹");
    let info = [owner, 0, buf.as_mut_ptr() as H, prompt.as_ptr() as H, 0x51, 0, 0, 0];
    unsafe {
        let id = SHBrowseForFolderW(info.as_ptr());
        if id == 0 {
            return None;
        }
        let ok = SHGetPathFromIDListW(id, buf.as_mut_ptr());
        CoTaskMemFree(id);
        (ok != 0).then(|| string(&buf))
    }
}
pub fn title(hwnd: H) -> String {
    let mut text = [0; 2048];
    unsafe {
        GetWindowTextW(hwnd, text.as_mut_ptr(), 2048);
    }
    string(&text)
}
pub fn cursor() -> Point {
    let mut p = Point::default();
    unsafe {
        GetCursorPos(&mut p);
    }
    p
}
pub fn client(hwnd: H) -> Rect {
    let mut r = Rect::default();
    unsafe {
        GetClientRect(hwnd, &mut r);
    }
    r
}
pub fn bounds(hwnd: H) -> Rect {
    let mut r = Rect::default();
    unsafe {
        GetWindowRect(hwnd, &mut r);
    }
    r
}
pub fn desktop() -> Rect {
    let [x, y, r, b] = unsafe { crate::system_ui::window_bounds(0) }.unwrap_or([0, 0, 1920, 1080]);
    rect(x, y, r - x, b - y)
}
pub fn visible(h: H) -> bool {
    h != 0 && unsafe { IsWindowVisible(h) != 0 }
}
pub fn set_text(h: H, s: &str) {
    unsafe {
        SetWindowTextW(h, wide(s).as_ptr());
    }
}
pub fn redraw(h: H) {
    if h == 0 {
        return;
    }
    unsafe {
        InvalidateRect(h, 0, 0);
    }
}
pub fn show(h: H, active: bool) {
    unsafe {
        ShowWindow(h, if active { 5 } else { 4 });
        if active {
            SetForegroundWindow(h);
            SetFocus(h);
        }
        redraw(h);
    }
}
pub fn hide(h: H) {
    unsafe {
        ShowWindow(h, 0);
    }
}
pub fn position(h: H, b: Rect, radius: i32, top: bool) {
    if h == 0 || bounds(h) == b {
        return;
    }
    unsafe {
        SetWindowPos(h, if top { -1 } else { 0 }, b.x, b.y, b.w(), b.h(), if top { 16 } else { 20 });
        let r = CreateRoundRectRgn(0, 0, b.w() + 1, b.h() + 1, 2 * radius, 2 * radius);
        if r != 0 && SetWindowRgn(h, r, 1) == 0 {
            DeleteObject(r);
        }
    }
}
pub fn tip(h: H, s: &str) {
    unsafe {
        MessageBoxW(h, wide(s).as_ptr(), wide("启格 · 软件收纳").as_ptr(), 0x30);
    }
}
pub fn menu(h: H, items: &[(u32, String)]) -> u32 {
    unsafe {
        let m = CreatePopupMenu();
        if m == 0 {
            return 0;
        }
        for (id, label) in items {
            AppendMenuW(
                m,
                if *id == 0 { 0x800 } else { 0 },
                *id as usize,
                wide(&label.replace('&', "&&")).as_ptr(),
            );
        }
        let p = cursor();
        let id = TrackPopupMenuEx(m, 0x182, p.x, p.y, h, 0);
        DestroyMenu(m);
        id as u32
    }
}
pub fn select_files(owner: H) -> Vec<String> {
    pick(owner, "软件和快捷方式\0*.exe;*.lnk;*.url;*.cmd;*.bat;*.msc;*.appref-ms\0所有文件\0*.*\0", true)
}
pub fn select_gif(owner: H) -> Option<String> {
    pick(owner, "GIF 动画\0*.gif\0", false).into_iter().next()
}
pub fn select_player(owner: H) -> Option<String> {
    pick(owner, "音乐播放器\0*.exe;*.lnk\0", false).into_iter().next()
}
pub(crate) fn pick(owner: H, filters: &str, multi: bool) -> Vec<String> {
    let mut names = vec![0u16; 65536];
    let filter = wide(filters);
    let mut ofn: OpenFile = unsafe { mem::zeroed() };
    ofn.size = mem::size_of::<OpenFile>() as u32;
    ofn.owner = owner;
    ofn.filter = filter.as_ptr();
    ofn.path = names.as_mut_ptr();
    ofn.max = names.len() as u32;
    ofn.flags = 0x80000 | 0x1000 | 8 | 4 | if multi { 0x200 } else { 0 };
    if unsafe { GetOpenFileNameW(&mut ofn) } == 0 {
        return vec![];
    }
    let names: Vec<_> = names.split(|&v| v == 0).take_while(|x| !x.is_empty()).map(string).collect();
    if names.len() <= 1 {
        return names;
    }
    names.iter().skip(1).map(|name| format!("{}\\{}", names[0], name)).collect()
}
pub fn drop_paths(h: H) -> Vec<String> {
    let mut paths = Vec::new();
    unsafe {
        for i in 0..DragQueryFileW(h, u32::MAX, ptr::null_mut(), 0).min(20000) {
            let n = DragQueryFileW(h, i, ptr::null_mut(), 0);
            if n == 0 || n > 32767 {
                continue;
            }
            let mut data = vec![0; n as usize + 1];
            if DragQueryFileW(h, i, data.as_mut_ptr(), n + 1) > 0 {
                paths.push(string(&data));
            }
        }
        DragFinish(h);
    }
    paths
}
