//! Text Services Framework profiles. Keep all COM references on the worker
//! that created them. Only an explicitly selected row can request a change.
use super::*;
type Guid = [u32; 4];
const CATEGORY: Guid = [0x34745c63, 0x4784b2f0, 0x125e678b, 0x311a70c8];
const PINYIN: Guid = [0xfa550b04, 0x411f5ad7, 0x03caaca5, 0xd715c58e];
const WUBI: Guid = [0x82590c13, 0x44f4f4dd, 0x67861dba, 0x8edf6f24];
pub(super) const TYPING: &str = "ms-settings:typing";
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub(super) struct Profile {
    kind: u32,
    language: u16,
    service: Guid,
    id: Guid,
    category: Guid,
    substitute: H,
    caps: u32,
    layout: H,
    flags: u32,
}
#[repr(C)]
#[derive(Default)]
struct Gui {
    size: u32,
    flags: u32,
    active: H,
    focus: H,
    other: [H; 4],
    caret: [i32; 4],
}
extern "system" {
    fn GetGUIThreadInfo(thread: u32, info: &mut Gui) -> i32;
}
impl Profile {
    pub(super) fn settings(&self) -> &'static str {
        match self.id {
            PINYIN => "ms-settings:regionlanguage-chsime-pinyin",
            WUBI => "ms-settings:regionlanguage-chsime-wubi",
            _ => TYPING,
        }
    }
    fn same(&self, r: &Self) -> bool {
        self.kind == r.kind
            && if self.kind == 2 {
                self.layout == r.layout
            } else {
                self.language == r.language && self.service == r.service && self.id == r.id
            }
    }
    fn enabled(&self) -> bool {
        self.category == CATEGORY
            && self.flags & 6 == 2
            && (self.kind == 1 || self.kind == 2 && self.layout != 0)
    }
}
pub(super) struct Choice {
    pub(super) profile: Profile,
    pub(super) title: String,
    pub(super) current: bool,
}
fn manager() -> Option<Com> {
    const CLASS: Id = iid(0x33c53a50_f456_4884_b049_85fd643ecfed);
    const MGR: Id = iid(0x71c6e74c_0f28_11d8_a82a_00065b84435c);
    Com::out(|out| unsafe { CoCreateInstance(&CLASS, 0, 1, &MGR, out) })
}
fn current(manager: &Com) -> Option<Profile> {
    let mut row = Profile::default();
    (method!(manager.0,10,*const Guid=>&CATEGORY,*mut Profile=>&mut row) == 0).then_some(row)
}
pub(super) fn settings(stop: &AtomicBool) -> Option<&'static str> {
    if stop.load(Ordering::Acquire) {
        return None;
    }
    let thread = unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut 0) };
    let layout = unsafe { GetKeyboardLayout(thread) };
    let profile = current(&manager()?)?;
    (profile.language == layout as u16).then(|| profile.settings())
}
fn description(api: &Com, p: &Profile) -> Option<String> {
    let mut s = 0;
    let hr = method!(api.0,12,*const Guid=>&p.service,u16=>p.language,*const Guid=>&p.id,*mut H=>&mut s);
    let text = if hr == 0 { bstr(s) } else { None };
    unsafe {
        SysFreeString(s);
    }
    text.filter(|s| !s.trim().is_empty())
}
pub(super) fn choices(stop: &AtomicBool) -> Option<Vec<Choice>> {
    let mut rows = Vec::<Profile>::new();
    let manager = manager();
    let active = manager.as_ref().and_then(current);
    let names = manager.as_ref().and_then(|m| m.query(&iid(0x1f02b6c5_7842_4ee6_8a0b_9a24183a95ca)));
    if let Some(list) = manager.as_ref().and_then(|m| Com::out(|out| method!(m.0,6,u16=>0,*mut H=>out))) {
        for _ in 0..256 {
            if stop.load(Ordering::Acquire) {
                return None;
            }
            let mut row = Profile::default();
            let mut n = 0;
            if method!(list.0,4,u32=>1,*mut Profile=>&mut row,*mut u32=>&mut n) != 0 || n != 1 {
                break;
            }
            if row.enabled() && !rows.iter().any(|p| p.same(&row)) {
                rows.push(row);
            }
        }
    }
    let keys = layouts();
    for (key, _) in &keys {
        let language = *key as u16;
        if !rows.iter().any(|p| p.layout == *key || p.kind == 1 && p.language == language) {
            rows.push(Profile { kind: 2, language, layout: *key, ..Profile::default() });
        }
    }
    let thread = unsafe { GetWindowThreadProcessId(GetForegroundWindow(), &mut 0) };
    let layout = unsafe { GetKeyboardLayout(thread) };
    let mut out = Vec::new();
    for profile in &rows {
        if stop.load(Ordering::Acquire) {
            return None;
        }
        if profile.kind == 2 && rows.iter().any(|p| p.kind == 1 && p.substitute == profile.layout) {
            continue;
        }
        let title = if profile.kind == 1 {
            names.as_ref().and_then(|api| description(api, profile))
        } else {
            keys.iter().find(|(k, _)| *k == profile.layout).map(|(_, name)| name.clone())
        };
        let language = locale(profile.language as H, 2);
        let title = title.unwrap_or_else(|| match profile.id {
            PINYIN => "微软拼音".into(),
            WUBI => "微软五笔".into(),
            _ => language.clone(),
        });
        let title = if title.is_empty() { format!("键盘 {:04X}", profile.language) } else { title };
        let title = if language.is_empty() || title.contains(&language) {
            title
        } else {
            format!("{title} · {language}")
        };
        let current = active
            .filter(|a| a.language == layout as u16)
            .map_or(profile.kind == 2 && profile.layout == layout, |a| a.same(profile));
        out.push(Choice { profile: *profile, title, current });
    }
    out.sort_by_key(|choice| !choice.current);
    Some(out)
}
pub(super) fn activate(window: H, p: Profile, stop: &AtomicBool) -> Option<bool> {
    let mut pid = 0;
    let tid = unsafe { GetWindowThreadProcessId(window, &mut pid) };
    let live = || !stop.load(Ordering::Acquire) && unsafe { GetForegroundWindow() == window };
    if window == 0 || tid == 0 || pid == 0 || pid == std::process::id() || !live() {
        return None;
    }
    let mut layout = if p.kind == 2 { p.layout } else { p.substitute };
    if layout == 0 {
        layout = unsafe { crate::system_ui::qige_keyboard_layout(p.language) };
    }
    let before = unsafe { GetKeyboardLayout(tid) };
    if layout != 0 && if p.kind == 2 { layout != before } else { before as u16 != p.language } {
        let mut gui = Gui { size: std::mem::size_of::<Gui>() as u32, ..Gui::default() };
        let target = if unsafe { GetGUIThreadInfo(tid, &mut gui) } != 0 && gui.focus != 0 {
            gui.focus
        } else {
            window
        };
        if !live() || unsafe { PostMessageW(target, 0x0050, 0, layout) } == 0 {
            return None;
        }
        for _ in 0..10 {
            if !live() {
                return None;
            }
            if unsafe { GetKeyboardLayout(tid) } != before {
                break;
            }
            thread::sleep(Duration::from_millis(25));
        }
    }
    if p.kind == 2 && unsafe { GetKeyboardLayout(tid) } == layout {
        return Some(live());
    }
    let api = manager()?;
    if !live() {
        return None;
    }
    // TF_IPPMF_FORSESSION | TF_IPPMF_DONTCARECURRENTINPUTLANGUAGE.
    let hr = method!(api.0,3,u32=>p.kind,u16=>p.language,*const Guid=>&p.service,*const Guid=>&p.id,
        H=>if p.kind==2{layout}else{0},u32=>0x20000004);
    for _ in 0..10 {
        if !live() {
            return None;
        }
        if if p.kind == 2 {
            unsafe { GetKeyboardLayout(tid) == layout }
        } else {
            current(&api).is_some_and(|a| a.same(&p))
        } {
            return Some(true);
        }
        if hr != 0 {
            break;
        }
        thread::sleep(Duration::from_millis(35));
    }
    Some(false)
}
#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(std::mem::size_of::<Profile>(), 88);
    assert_eq!(std::mem::size_of::<Gui>(), 72);
    let mut p = Profile { kind: 1, category: CATEGORY, flags: 2, ..Profile::default() };
    assert_eq!(p.settings(), TYPING);
    p.id = PINYIN;
    assert_eq!(p.settings(), "ms-settings:regionlanguage-chsime-pinyin");
    p.id = WUBI;
    assert_eq!(p.settings(), "ms-settings:regionlanguage-chsime-wubi");
    assert!(p.enabled());
    let mut other = p;
    other.id[0] = 5;
    assert!(!p.same(&other));
    p.flags |= 4;
    assert!(!p.enabled());
    p.flags = 2;
    p.kind = 2;
    assert!(!p.enabled());
    p.layout = 0x804;
    assert!(p.enabled());
}
