//! UIAutomationClient.h ABI. This module is called only in the time-limited
//! worker. Never search descendants of a chat cell or read the message pane.
use super::{Session, Window, ROW_CLASS};
use crate::shortcut::Guid;
use std::{
    collections::VecDeque,
    ffi::c_void,
    mem, ptr, slice,
    time::{Duration, Instant},
};

type Raw = *mut c_void;
const CLSID: Guid = Guid(0xff48dba4, 0x60ef, 0x4201, [0xaa, 0x87, 0x54, 0x10, 0x3e, 0xef, 0x59, 0x4e]);
const AUTOMATION: Guid = Guid(0x30cbe57d, 0xd9d0, 0x452a, [0xab, 0x13, 0x7a, 0xc5, 0xac, 0x48, 0x25, 0xee]);
const SELECTION: Guid = Guid(0xa8efa66a, 0x0fda, 0x421a, [0x91, 0x94, 0x38, 0x02, 0x1f, 0x35, 0x78, 0xea]);
const INVOKE: Guid = Guid(0xfb377fbe, 0x8ea6, 0x46d5, [0x9c, 0x73, 0x64, 0x99, 0x64, 0x2d, 0x30, 0x59]);

extern "system" {
    fn CoCreateInstance(class: &Guid, outer: Raw, ctx: u32, iid: &Guid, out: &mut Raw) -> i32;
    fn SysFreeString(s: *mut u16);
    fn SysStringLen(s: *const u16) -> u32;
    fn SafeArrayDestroy(sa: Raw) -> i32;
    fn SafeArrayGetDim(sa: Raw) -> u32;
    fn SafeArrayGetElemsize(sa: Raw) -> u32;
    fn SafeArrayGetLBound(sa: Raw, dim: u32, at: &mut i32) -> i32;
    fn SafeArrayGetUBound(sa: Raw, dim: u32, at: &mut i32) -> i32;
    fn SafeArrayGetElement(sa: Raw, at: &i32, out: &mut i32) -> i32;
}

struct Array(Raw);
impl Drop for Array {
    fn drop(&mut self) {
        unsafe {
            SafeArrayDestroy(self.0);
        }
    }
}
struct Com(Raw);
impl Drop for Com {
    fn drop(&mut self) {
        unsafe {
            let release: unsafe extern "system" fn(Raw) -> u32 = mem::transmute(self.slot(2));
            release(self.0);
        }
    }
}
impl Com {
    fn out(f: impl FnOnce(&mut Raw) -> i32) -> Option<Self> {
        let mut raw = ptr::null_mut();
        if f(&mut raw) < 0 || raw.is_null() {
            None
        } else {
            Some(Self(raw))
        }
    }
    unsafe fn slot(&self, n: usize) -> Raw {
        *(*(self.0 as *const *const Raw)).add(n)
    }
    unsafe fn get<T: Copy>(&self, n: usize, mut value: T) -> Option<T> {
        let call: unsafe extern "system" fn(Raw, &mut T) -> i32 = mem::transmute(self.slot(n));
        (call(self.0, &mut value) >= 0).then_some(value)
    }
    unsafe fn text(&self, n: usize) -> Option<String> {
        let ptr = self.get(n, ptr::null_mut::<u16>())?;
        if ptr.is_null() {
            return Some(String::new());
        }
        let length = SysStringLen(ptr) as usize;
        let text =
            if length <= 4096 { String::from_utf16(slice::from_raw_parts(ptr, length)).ok() } else { None };
        SysFreeString(ptr);
        text
    }
    fn id(&self) -> Option<Vec<i32>> {
        unsafe {
            let raw = self.get(4, ptr::null_mut::<c_void>())?;
            if raw.is_null() {
                return None;
            }
            let _array = Array(raw);
            let (mut low, mut high) = (0, 0);
            if SafeArrayGetDim(raw) != 1
                || SafeArrayGetElemsize(raw) != 4
                || SafeArrayGetLBound(raw, 1, &mut low) < 0
                || SafeArrayGetUBound(raw, 1, &mut high) < 0
                || !(0..32).contains(&high.checked_sub(low)?)
            {
                return None;
            }
            (low..=high)
                .map(|i| {
                    let mut x = 0;
                    (SafeArrayGetElement(raw, &i, &mut x) >= 0).then_some(x)
                })
                .collect()
        }
    }
    fn belongs(&self, win: &Window) -> bool {
        unsafe { self.get(20, 0i32) == Some(win.pid as i32) }
    }
    // A null sibling ends a list. A failed call invalidates the entire scan:
    // a partial list cannot establish that a display name is unique.
    unsafe fn walk(&self, slot: usize, element: &Com, cache: &Com) -> Option<Option<Com>> {
        let call: unsafe extern "system" fn(Raw, Raw, Raw, &mut Raw) -> i32 = mem::transmute(self.slot(slot));
        let mut item = ptr::null_mut();
        if call(self.0, element.0, cache.0, &mut item) < 0 {
            return None;
        }
        Some((!item.is_null()).then(|| Com(item)))
    }
    fn pattern(&self, kind: i32, iid: &Guid) -> Result<Option<Com>, ()> {
        unsafe {
            let call: unsafe extern "system" fn(Raw, i32, &Guid, &mut Raw) -> i32 =
                mem::transmute(self.slot(14));
            let mut result = ptr::null_mut();
            let hr = call(self.0, kind, iid, &mut result);
            if hr < 0 && !matches!(hr as u32, 0x80040204 | 0x80004002) {
                return Err(());
            }
            Ok((hr >= 0 && !result.is_null()).then(|| Com(result)))
        }
    }
    fn select(&self, win: &Window, expected: &Session, ready: impl Fn() -> bool) -> bool {
        let Ok(selection) = self.pattern(10010, &SELECTION) else { return false };
        let (pattern, selected) = if let Some(p) = selection {
            let Some(selected) = (unsafe { p.get(6, 0i32) }) else { return false };
            (p, selected != 0)
        } else if let Ok(Some(p)) = self.pattern(10000, &INVOKE) {
            (p, false)
        } else {
            return false;
        };
        // Patterns may block or cause virtualization. Re-read this exact
        // element immediately before use. Do not try another action on failure.
        unsafe {
            if !self.belongs(win)
                || self.text(30).as_deref() != Some(ROW_CLASS)
                || self.get(28, 0i32) != Some(1)
                || self.id().as_ref() != Some(&expected.id)
                || self
                    .text(23)
                    .as_deref()
                    .and_then(super::parse_label)
                    .is_none_or(|(n, _)| n != expected.name)
                || !ready()
            {
                return false;
            }
            if selected {
                return true;
            }
            let call: unsafe extern "system" fn(Raw) -> i32 = mem::transmute(pattern.slot(3));
            call(pattern.0) >= 0
        }
    }
}

// Keep discovery separate from reading names. The opt-in compatibility
// probe ends at this boundary and requests only boolean pattern flags.
fn cells(win: &Window, start: Instant) -> Option<Vec<Com>> {
    unsafe {
        let client = Com::out(|out| CoCreateInstance(&CLSID, ptr::null_mut(), 1, &AUTOMATION, out))?;
        let from_handle: unsafe extern "system" fn(Raw, isize, &mut Raw) -> i32 =
            mem::transmute(client.slot(6));
        let root = Com::out(|out| from_handle(client.0, win.hwnd, out))?;
        if !root.belongs(win) {
            return None;
        }
        let object = |slot| {
            let call: unsafe extern "system" fn(Raw, &mut Raw) -> i32 = mem::transmute(client.slot(slot));
            Com::out(|out| call(client.0, out))
        };
        let walker = object(16)?;
        let cache = object(20)?;
        let add: unsafe extern "system" fn(Raw, i32) -> i32 = mem::transmute(cache.slot(3));
        if add(cache.0, 30003) < 0 || add(cache.0, 30012) < 0 {
            return None;
        }
        let mut queue = VecDeque::from([root]);
        let mut remaining = 180usize;
        while let Some(parent) = queue.pop_front() {
            let mut cells = Vec::new();
            let mut cursor = walker.walk(10, &parent, &cache)?;
            while let Some(child) = cursor {
                remaining = remaining.checked_sub(1)?;
                if start.elapsed() > Duration::from_millis(1500) {
                    return None;
                }
                cursor = walker.walk(12, &child, &cache)?;
                if child.text(62)? == ROW_CLASS {
                    cells.push(child);
                } else if cells.is_empty()
                    && matches!(child.get(53, 0i32)?, 50008 | 50018 | 50019 | 50025 | 50026 | 50032 | 50033)
                {
                    queue.push_back(child);
                }
            }
            if cells.is_empty() {
                continue;
            }
            return Some(cells);
        }
    }
    Some(Vec::new())
}

fn rows(win: &Window, start: Instant) -> Option<Vec<(Session, Com)>> {
    let mut result = Vec::new();
    for child in cells(win, start)? {
        if start.elapsed() > Duration::from_millis(1500) || !child.belongs(win) {
            return None;
        }
        let label = unsafe { child.text(23)? };
        if let Some((name, badge)) = super::parse_label(&label) {
            result.push((Session { name: name.to_owned(), badge: badge.to_owned(), id: child.id()? }, child));
        }
    }
    Some(result)
}

#[cfg(native_test)]
pub(super) fn counts(win: &Window) -> Option<[usize; 3]> {
    // GetCurrentPropertyValue(Is*PatternAvailable) is deliberately narrower
    // than obtaining the pattern. Never ask for Name, Value or runtime IDs.
    fn supported(cell: &Com, property: i32) -> bool {
        extern "system" {
            fn VariantClear(value: &mut [u64; 3]) -> i32;
        }
        unsafe {
            let read: unsafe extern "system" fn(Raw, i32, &mut [u64; 3]) -> i32 =
                mem::transmute(cell.slot(10));
            let mut v = [0u64; 3];
            let ok = read(cell.0, property, &mut v) >= 0 && v[0] as u16 == 11 && v[1] as u16 != 0;
            VariantClear(&mut v);
            ok
        }
    }
    if unsafe { crate::win::CoInitializeEx(0, 0) } < 0 {
        return None;
    }
    let _apartment = Apartment;
    let start = Instant::now();
    let mut counts = [0usize; 3];
    for cell in cells(win, start)? {
        if start.elapsed() > Duration::from_millis(1500) || !cell.belongs(win) {
            return None;
        }
        counts[0] += 1;
        counts[1] += supported(&cell, 30036) as usize;
        counts[2] += supported(&cell, 30031) as usize;
    }
    Some(counts)
}

// The only real-client selection available to native_test. Let UIA apply
// exact-property predicates, without returning names or preview text to us.
#[cfg(native_test)]
pub(super) fn transfer(
    win: &Window,
    prior: Option<&[i32]>,
    live: impl Fn() -> bool,
    activate: bool,
) -> Result<(Vec<i32>, bool), u8> {
    if activate && prior.is_none() {
        return Err(9);
    }
    #[repr(C)]
    struct Variant {
        kind: u16,
        pad: [u16; 3],
        data: usize,
        extra: usize,
    }
    extern "system" {
        fn SysAllocStringLen(data: *const u16, len: u32) -> *mut u16;
    }
    fn condition(client: &Com, property: i32, text: &str) -> Option<Com> {
        let data: Vec<_> = text.encode_utf16().collect();
        unsafe {
            let s = SysAllocStringLen(data.as_ptr(), data.len() as u32);
            if s.is_null() {
                return None;
            }
            let v = Variant { kind: 8, pad: [0; 3], data: s as usize, extra: 0 };
            let create: unsafe extern "system" fn(Raw, i32, Variant, &mut Raw) -> i32 =
                mem::transmute(client.slot(23));
            let answer = Com::out(|out| create(client.0, property, v, out));
            SysFreeString(s);
            answer
        }
    }
    fn matches(row: &Com, conditions: &[Com]) -> Result<bool, u8> {
        unsafe {
            let find: unsafe extern "system" fn(Raw, i32, Raw, &mut Raw) -> i32 = mem::transmute(row.slot(5));
            for filter in conditions {
                let mut result = ptr::null_mut();
                if find(row.0, 1, filter.0, &mut result) < 0 {
                    return Err(7);
                }
                if !result.is_null() {
                    drop(Com(result));
                    return Ok(true);
                }
            }
        }
        Ok(false)
    }
    if !live() || unsafe { crate::win::CoInitializeEx(0, 0) } < 0 {
        return Err(6);
    }
    let _apt = Apartment;
    let client = Com::out(|out| unsafe { CoCreateInstance(&CLSID, ptr::null_mut(), 1, &AUTOMATION, out) })
        .ok_or(7u8)?;
    let conditions = [
        condition(&client, 30005, "文件传输助手").ok_or(7u8)?,
        condition(&client, 30011, "filehelper").ok_or(7u8)?,
        condition(&client, 30011, "session_item_filehelper").ok_or(7u8)?,
    ];
    let mut found = None;
    for row in cells(win, Instant::now()).ok_or(7u8)? {
        if !live() || !row.belongs(win) {
            return Err(6);
        }
        if matches(&row, &conditions)? {
            if found.is_some() {
                return Err(9);
            }
            found = Some(row);
        }
    }
    let row = found.ok_or(8u8)?;
    let id = row.id().ok_or(7u8)?;
    if prior.is_some_and(|v| v != id) {
        return Err(9);
    }
    let same = || {
        row.belongs(win)
            && row.id().as_ref() == Some(&id)
            && unsafe {
                row.text(30).as_deref() == Some(ROW_CLASS)
                    && row.get(28, 0i32) == Some(1)
                    && row.get(38, 1i32) == Some(0)
            }
            && matches(&row, &conditions) == Ok(true)
            && live()
    };
    let pattern = row.pattern(10010, &SELECTION).ok().flatten().ok_or(10u8)?;
    let selected = || unsafe { pattern.get(6, 0i32).map(|v| v != 0).ok_or(10u8) };
    if !same() {
        return Err(6);
    }
    let already = selected()?;
    if !activate {
        return Ok((id, already));
    }
    if !already {
        if !same() {
            return Err(6);
        }
        // SelectionItem only. No Invoke, focus setting, keyboard, mouse,
        // search field, scrolling, clipboard or protocol fallback.
        unsafe {
            let select: unsafe extern "system" fn(Raw) -> i32 = mem::transmute(pattern.slot(3));
            if select(pattern.0) < 0 {
                return Err(11);
            }
        }
    }
    let deadline = Instant::now() + Duration::from_millis(450);
    loop {
        if !live() {
            return Err(6);
        }
        if selected()? && same() {
            return Ok((id, !already));
        }
        if Instant::now() >= deadline {
            return Err(12);
        }
        std::thread::sleep(Duration::from_millis(24));
    }
}
struct Apartment;
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe {
            crate::win::CoUninitialize();
        }
    }
}

pub(super) fn act(
    win: &Window,
    expected: Option<&Session>,
    ready: impl Fn() -> bool,
) -> Option<Vec<Session>> {
    if !ready() || unsafe { crate::win::CoInitializeEx(0, 0) } < 0 {
        return None;
    }
    let _apartment = Apartment;
    let start = Instant::now();
    let rows = rows(win, start)?;
    if !ready() {
        return None;
    }
    if let Some(expected) = expected {
        let target = super::unique(&rows, expected)?;
        target
            .select(win, expected, || start.elapsed() < Duration::from_millis(2000) && ready())
            .then(Vec::new)
    } else {
        Some(
            rows.iter()
                .filter(|(chat, _)| super::unique(&rows, chat).is_some())
                .take(16)
                .map(|(s, _)| s.clone())
                .collect(),
        )
    }
}

// A local COM fixture drives the actual pattern-selection ABI. The fixture
// supplies its own BSTR and SAFEARRAY values. No HWND or provider is queried.
#[cfg(native_test)]
pub(super) fn check() {
    extern "system" {
        fn SafeArrayCreateVector(kind: u16, low: i32, count: u32) -> Raw;
        fn SafeArrayPutElement(sa: Raw, index: &i32, value: &i32) -> i32;
        fn SysAllocStringLen(data: *const u16, length: u32) -> *mut u16;
    }
    #[repr(C)]
    struct Mock {
        vtable: *const Raw,
        enabled: i32,
        selected: i32,
        action_count: u32,
        invocations: u32,
        support: i32,
        label: &'static str,
    }
    unsafe extern "system" fn release(_: Raw) -> u32 {
        1
    }
    unsafe extern "system" fn act(obj: Raw) -> i32 {
        (*(obj as *mut Mock)).action_count += 1;
        0
    }
    unsafe extern "system" fn id(_: Raw, out: &mut Raw) -> i32 {
        *out = SafeArrayCreateVector(3, 0, 2);
        if out.is_null() {
            return -1;
        }
        SafeArrayPutElement(*out, &0, &42);
        SafeArrayPutElement(*out, &1, &7)
    }
    unsafe extern "system" fn selected(obj: Raw, out: &mut i32) -> i32 {
        *out = (*(obj as *mut Mock)).selected;
        0
    }
    unsafe extern "system" fn enabled(obj: Raw, out: &mut i32) -> i32 {
        *out = (*(obj as *mut Mock)).enabled;
        0
    }
    unsafe extern "system" fn pid(_: Raw, out: &mut i32) -> i32 {
        *out = 124;
        0
    }
    unsafe extern "system" fn pattern(obj: Raw, kind: i32, _: &Guid, out: &mut Raw) -> i32 {
        let mock = &mut *(obj as *mut Mock);
        if kind == 10010 && mock.support != 0 {
            return mock.support;
        }
        if kind == 10000 {
            mock.invocations += 1;
        }
        *out = obj;
        0
    }
    fn text(s: &str) -> *mut u16 {
        let raw: Vec<_> = s.encode_utf16().collect();
        unsafe { SysAllocStringLen(raw.as_ptr(), raw.len() as u32) }
    }
    unsafe extern "system" fn class(_: Raw, out: &mut *mut u16) -> i32 {
        *out = text(ROW_CLASS);
        0
    }
    unsafe extern "system" fn name(obj: Raw, out: &mut *mut u16) -> i32 {
        *out = text((*(obj as *mut Mock)).label);
        0
    }
    let mut table = [ptr::null_mut(); 31];
    table[2] = release as Raw;
    table[3] = act as Raw;
    table[4] = id as Raw;
    table[6] = selected as Raw;
    table[14] = pattern as Raw;
    table[20] = pid as Raw;
    table[23] = name as Raw;
    table[28] = enabled as Raw;
    table[30] = class as Raw;
    let mut mock = Mock {
        vtable: table.as_ptr(),
        enabled: 1,
        selected: 0,
        action_count: 0,
        invocations: 0,
        support: 0,
        label: "测试联系人 已置顶 [4条] 测试预览",
    };
    let row = Com(ptr::addr_of_mut!(mock).cast());
    let mut win = Window { hwnd: 0, pid: 124, birth: 1, path: "Weixin.exe".into() };
    let mut chat = Session { name: "测试联系人".into(), badge: "3".into(), id: vec![42, 7] };
    assert!(row.select(&win, &chat, || true));
    mock.selected = 1;
    assert!(row.select(&win, &chat, || true));
    assert_eq!(mock.action_count, 1);
    mock.selected = 0;
    mock.support = 0x80040201u32 as i32; // stale provider, do not fall back to Invoke
    assert!(!row.select(&win, &chat, || true));
    assert_eq!(mock.invocations, 0);
    mock.support = 0x80040204u32 as i32; // SelectionItem absent
    assert!(row.select(&win, &chat, || true));
    assert_eq!(mock.invocations, 1);
    mock.support = 0;
    assert!(!row.select(&win, &chat, || false));
    mock.enabled = 0;
    assert!(!row.select(&win, &chat, || true));
    mock.enabled = 1;
    win.pid = 125;
    assert!(!row.select(&win, &chat, || true));
    win.pid = 124;
    chat.id[1] = 8;
    assert!(!row.select(&win, &chat, || true));
    chat.id[1] = 7;
    mock.label = "另一个人 [4条]";
    assert!(!row.select(&win, &chat, || true));
    mock.label = "测试联系人 18:00";
    assert!(!row.select(&win, &chat, || true));
    assert_eq!(mock.action_count, 2);
}
