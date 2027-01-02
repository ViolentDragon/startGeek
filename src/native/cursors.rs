//! Native cursor gallery. Unpack only visible tiles and the six trial roles.
//! The original scheme uses the same raw HKCU values as the stable release.
use super::*;
use std::{
    fs,
    io::{Read, Write},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc,
    },
    thread,
};

#[cfg(packed_cursors)]
include!(env!("QIGE_CURSOR_INDEX"));
#[cfg(not(packed_cursors))]
static ARCHIVE: &[u8] = include_bytes!("../CursorThemes.zip");
#[cfg(not(packed_cursors))]
fn packaged_name(name: &str) -> &str {
    name
}
pub(super) fn archive() -> &'static [u8] {
    ARCHIVE
}
const ROLES: [&str; 17] = [
    "Arrow",
    "Help",
    "AppStarting",
    "Wait",
    "Crosshair",
    "IBeam",
    "NWPen",
    "No",
    "SizeNS",
    "SizeWE",
    "SizeNWSE",
    "SizeNESW",
    "SizeAll",
    "UpArrow",
    "Hand",
    "Pin",
    "Person",
];
const SAMPLES: [(usize, &str); 6] =
    [(0, "常规"), (14, "链接"), (5, "文本"), (3, "忙碌"), (12, "移动"), (10, "缩放")];
const FILTER: [&str; 7] = ["全部", "新增", "简约", "醒目", "萌宠", "趣味", "导入"];
const PAGE: usize = 12;
const LIMIT: usize = 4 * 1024 * 1024;
const PREV: usize = 1;
const NEXT: usize = 2;
const APPLY: usize = 3;
const RESTORE: usize = 4;
const IMPORT: usize = 5;
const CATEGORY: usize = 10;
const SAMPLE: usize = 20;
const TILE: usize = 30;
type Answer<T> = Result<T, &'static str>;
const FOLDER_ERROR: &str = "无法写入本地光标目录，请检查磁盘空间及权限。";
const BAD_FILE: &str = "光标文件缺失或损坏，请确认提供 Arrow、Help 等 15 种标准角色的 .cur 或 .ani 文件。";
const NO_BACKUP: &str = "未找到原始方案，请在 Windows 中重新选择指针方案。";
const REG_ERROR: &str = "无法更新当前用户的指针方案，请检查系统权限。";

extern "system" {
    fn LoadImageW(module: H, name: *const u16, kind: u32, x: i32, y: i32, flags: u32) -> H;
    fn DestroyCursor(cursor: H) -> i32;
    fn RegOpenKeyExW(parent: H, path: *const u16, opt: u32, access: u32, out: &mut H) -> i32;
    fn RegCreateKeyExW(
        parent: H,
        path: *const u16,
        reserved: u32,
        class: H,
        opt: u32,
        access: u32,
        attrs: H,
        out: &mut H,
        disposition: H,
    ) -> i32;
    fn RegQueryValueExW(
        key: H,
        name: *const u16,
        reserved: H,
        kind: &mut u32,
        data: *mut u8,
        len: &mut u32,
    ) -> i32;
    fn RegSetValueExW(key: H, name: *const u16, reserved: u32, kind: u32, data: *const u8, len: u32) -> i32;
    fn RegDeleteValueW(key: H, name: *const u16) -> i32;
    fn RegCloseKey(key: H) -> i32;
    fn SystemParametersInfoW(action: u32, param: u32, value: *const u16, flags: u32) -> i32;
}

fn valid_id(s: &str) -> bool {
    (1..=80).contains(&s.len())
        && s.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
}
fn read_small(path: &Path, max: usize) -> Option<Vec<u8>> {
    let meta = path.symlink_metadata().ok()?;
    if !meta.is_file() || meta.len() > max as u64 {
        return None;
    }
    let mut bytes = Vec::with_capacity(meta.len() as usize);
    fs::File::open(path).ok()?.take(max as u64 + 1).read_to_end(&mut bytes).ok()?;
    (bytes.len() <= max).then_some(bytes)
}
fn write_new(path: &Path, data: &[u8]) -> Answer<()> {
    let mut f = fs::File::create_new(path).map_err(|_| FOLDER_ERROR)?;
    if f.write_all(data).is_err() {
        drop(f);
        let _ = fs::remove_file(path);
        return Err(FOLDER_ERROR);
    }
    Ok(())
}
fn folder_ready(dir: &Path) -> Answer<()> {
    fs::create_dir_all(dir).map_err(|_| FOLDER_ERROR)?;
    if !dir.symlink_metadata().is_ok_and(|m| m.is_dir()) {
        return Err(FOLDER_ERROR);
    }
    Ok(())
}
fn role_file(dir: &Path, role: usize) -> Option<PathBuf> {
    ["cur", "ani"]
        .into_iter()
        .map(|ext| dir.join(format!("{}.{ext}", ROLES[role])))
        .find(|p| p.symlink_metadata().is_ok_and(|m| m.is_file() && m.len() <= LIMIT as u64))
}
fn signature(ext: &str, b: &[u8]) -> bool {
    match ext {
        "cur" => b.starts_with(&[0, 0, 2, 0]) && b.len() >= 22 && (b[4] != 0 || b[5] != 0),
        "ani" => b.starts_with(b"RIFF") && b.get(8..12) == Some(b"ACON"),
        _ => false,
    }
}
#[derive(Clone)]
struct Theme {
    id: String,
    label: String,
    author: String,
    group: String,
    new: bool,
}
impl Theme {
    fn builtin(line: &str) -> Option<Self> {
        let mut fields = line.split('\t');
        let id = fields.next()?;
        if !valid_id(id) {
            return None;
        }
        let label = fields.next()?.into();
        let credit = fields.next()?;
        let link = fields.next()?;
        let site = if link.starts_with("https://www.rw-designer.com/") {
            "RealWorld"
        } else if link.starts_with("https://kenney.nl/") {
            "Kenney.nl"
        } else if link.starts_with("https://gitlab.com/") {
            "GitLab"
        } else {
            "GitHub"
        };
        let group = fields.next()?.into();
        Some(Self {
            id: id.into(),
            label,
            author: format!("{credit}  ·  {site}"),
            group,
            new: fields.next() == Some("new"),
        })
    }
    fn custom(id: String, label: String) -> Self {
        Self { id, label, author: "本地文件夹".into(), group: FILTER[6].into(), new: false }
    }
    fn listed(&self, category: usize) -> bool {
        category == 0 || (category == 1 && self.new) || FILTER[category] == self.group
    }
    fn file(&self, base: &Path, role: usize, cancel: &AtomicBool) -> Answer<Option<PathBuf>> {
        let dir = base.join(&self.id);
        if self.id.starts_with("import-") {
            return Ok(role_file(&dir, role));
        }
        for ext in ["cur", "ani"] {
            let name = format!("{}.{ext}", ROLES[role]);
            let key = format!("{}/{name}", self.id);
            let Some(entry) = deflate::entry(ARCHIVE, packaged_name(&key)) else { continue };
            let bytes = entry.unpack(LIMIT, cancel).ok_or(BAD_FILE)?;
            if !signature(ext, &bytes) {
                return Err(BAD_FILE);
            }
            folder_ready(&dir)?;
            let path = dir.join(name);
            if read_small(&path, bytes.len()).as_deref() != Some(&bytes) {
                let tmp = dir.join(format!(".{}-{}-{role}.tmp", std::process::id(), nonce()));
                write_new(&tmp, &bytes)?;
                if fs::rename(&tmp, &path).is_err() {
                    let _ = fs::remove_file(tmp);
                    return Err(FOLDER_ERROR);
                }
            }
            return Ok(Some(path));
        }
        Ok(None)
    }
    fn prepare(&self, base: &Path) -> Answer<Vec<(usize, PathBuf)>> {
        let mut files = Vec::new();
        for role in 0..ROLES.len() {
            match self.file(base, role, &AtomicBool::new(false))? {
                Some(path) => {
                    Pointer::open(&path)?;
                    files.push((role, path));
                }
                None if role < 15 => return Err(BAD_FILE),
                None => {}
            }
        }
        Ok(files)
    }
}
fn catalog(base: &Path) -> Answer<Vec<Theme>> {
    let bytes = deflate::entry(ARCHIVE, packaged_name("catalog.tsv"))
        .and_then(|e| e.unpack(65536, &AtomicBool::new(false)))
        .ok_or(BAD_FILE)?;
    let text = std::str::from_utf8(&bytes).map_err(|_| BAD_FILE)?.trim_start_matches('\u{feff}');
    let mut themes: Vec<_> = text.lines().map(Theme::builtin).collect::<Option<_>>().ok_or(BAD_FILE)?;
    if themes.is_empty() {
        return Err(BAD_FILE);
    }
    if let Ok(dirs) = base.read_dir() {
        for d in dirs.flatten() {
            let id = d.file_name().to_string_lossy().into_owned();
            if !id.starts_with("import-") || !valid_id(&id) || !d.file_type().is_ok_and(|t| t.is_dir()) {
                continue;
            }
            if let Some(label) =
                read_small(&d.path().join("label.txt"), 256).and_then(|b| String::from_utf8(b).ok())
            {
                themes.push(Theme::custom(id, label));
            }
        }
    }
    Ok(themes)
}
fn nonce() -> u128 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_nanos()
}
// Import never executes a setup script. Accept only known role basenames with
// supported cursor extensions and publish the label only after all have loaded.
fn import(base: &Path, source: &Path) -> Answer<Theme> {
    folder_ready(base)?;
    let label: String =
        source.file_name().and_then(|s| s.to_str()).unwrap_or("本地方案").chars().take(24).collect();
    let theme = Theme::custom(format!("import-{}", nonce()), label);
    let dest = base.join(&theme.id);
    fs::create_dir(&dest).map_err(|_| FOLDER_ERROR)?;
    let mut files = Vec::new();
    let result = (|| {
        for role in 0..ROLES.len() {
            let Some(file) = role_file(source, role) else {
                if role < 15 {
                    return Err(BAD_FILE);
                }
                continue;
            };
            let ext = file.extension().and_then(|s| s.to_str()).ok_or(BAD_FILE)?;
            let bytes = read_small(&file, LIMIT).filter(|b| signature(ext, b)).ok_or(BAD_FILE)?;
            let to = dest.join(format!("{}.{ext}", ROLES[role]));
            write_new(&to, &bytes)?;
            files.push(to);
            Pointer::open(files.last().unwrap())?;
        }
        write_new(&dest.join("label.txt"), theme.label.as_bytes())?;
        Ok(theme)
    })();
    if result.is_err() {
        for f in files {
            let _ = fs::remove_file(f);
        }
        let _ = fs::remove_dir(dest);
    }
    result
}

struct Pointer(H);
impl Pointer {
    fn open(path: &Path) -> Answer<Self> {
        // LR_LOADFROMFILE | LR_DEFAULTSIZE, intentionally not LR_SHARED.
        let handle = unsafe { LoadImageW(0, wide(path.to_str().ok_or(BAD_FILE)?).as_ptr(), 2, 0, 0, 0x50) };
        if handle == 0 {
            Err(BAD_FILE)
        } else {
            Ok(Self(handle))
        }
    }
}
impl Drop for Pointer {
    fn drop(&mut self) {
        unsafe {
            DestroyCursor(self.0);
        }
    }
}

mod system {
    use super::*;
    const CURRENT: &str = r"Control Panel\Cursors";
    const BACKUP: &str = r"Software\QigeLauncher\OriginalCursors";
    const NAME: usize = ROLES.len();
    const SOURCE: usize = NAME + 1;
    const SIZE: usize = SOURCE + 1;
    fn name(i: usize) -> &'static str {
        match i {
            NAME => "",
            SOURCE => "Scheme Source",
            _ => ROLES[i],
        }
    }
    #[derive(Clone, PartialEq)]
    pub(super) struct Raw {
        kind: u32,
        bytes: Vec<u8>,
    }
    impl Raw {
        pub fn text(s: &str) -> Self {
            Self { kind: 1, bytes: wide(s).iter().flat_map(|w| w.to_le_bytes()).collect() }
        }
        fn dword(n: u32) -> Self {
            Self { kind: 4, bytes: n.to_le_bytes().to_vec() }
        }
        fn path(&self) -> Option<PathBuf> {
            if !matches!(self.kind, 1 | 2) || self.bytes.len() % 2 != 0 {
                return None;
            }
            let words: Vec<_> =
                self.bytes.chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]])).collect();
            Some(PathBuf::from(string(&words)))
        }
    }
    #[derive(Clone, Default, PartialEq)]
    pub(super) struct Scheme([Option<Raw>; SIZE]);
    impl Scheme {
        pub fn managed(&self, base: &Path) -> Option<String> {
            let arrow = self.0[0].as_ref()?.path()?;
            let dir = arrow.parent()?;
            if !dir.parent()?.to_str()?.eq_ignore_ascii_case(base.to_str()?) {
                return None;
            }
            let id = dir.file_name()?.to_str()?;
            valid_id(id).then(|| id.into())
        }
        fn for_theme(&self, label: &str, files: &[(usize, PathBuf)]) -> Answer<Self> {
            let mut next = self.clone();
            for (role, path) in files {
                next.0[*role] = Some(Raw::text(path.to_str().ok_or(BAD_FILE)?));
            }
            next.0[NAME] = Some(Raw::text(&format!("启格 · {label}")));
            next.0[SOURCE] = Some(Raw::dword(1));
            Ok(next)
        }
    }
    struct Key(H);
    impl Drop for Key {
        fn drop(&mut self) {
            unsafe {
                RegCloseKey(self.0);
            }
        }
    }
    impl Key {
        fn open(path: &str, modify: bool) -> Answer<Self> {
            const HKCU: H = 0x80000001u32 as i32 as H;
            let mut h = 0;
            let result = unsafe {
                if modify {
                    RegCreateKeyExW(HKCU, wide(path).as_ptr(), 0, 0, 0, 3, 0, &mut h, 0)
                } else {
                    RegOpenKeyExW(HKCU, wide(path).as_ptr(), 0, 1, &mut h)
                }
            };
            if result == 0 {
                Ok(Self(h))
            } else {
                Err(REG_ERROR)
            }
        }
        fn get(&self, key: &str) -> Answer<Option<Raw>> {
            let k = wide(key);
            let (mut kind, mut n) = (0, 0);
            let ret =
                unsafe { RegQueryValueExW(self.0, k.as_ptr(), 0, &mut kind, std::ptr::null_mut(), &mut n) };
            if ret == 2 {
                return Ok(None);
            }
            if ret != 0 || n > 65536 {
                return Err(REG_ERROR);
            }
            let mut bytes = vec![0u8; n as usize];
            if unsafe { RegQueryValueExW(self.0, k.as_ptr(), 0, &mut kind, bytes.as_mut_ptr(), &mut n) } != 0
            {
                return Err(REG_ERROR);
            }
            bytes.truncate(n as usize);
            Ok(Some(Raw { kind, bytes }))
        }
        fn set(&self, key: &str, v: Option<&Raw>) -> Answer<()> {
            let k = wide(key);
            let result = unsafe {
                if let Some(raw) = v {
                    RegSetValueExW(
                        self.0,
                        k.as_ptr(),
                        0,
                        raw.kind,
                        raw.bytes.as_ptr(),
                        raw.bytes.len() as u32,
                    )
                } else {
                    RegDeleteValueW(self.0, k.as_ptr())
                }
            };
            if result == 0 || (result == 2 && v.is_none()) {
                Ok(())
            } else {
                Err(REG_ERROR)
            }
        }
        fn read(&self) -> Answer<Scheme> {
            let mut scheme = Scheme::default();
            for i in 0..SIZE {
                scheme.0[i] = self.get(name(i))?;
            }
            Ok(scheme)
        }
        fn original() -> Answer<Scheme> {
            let saved = Self::open(BACKUP, false).map_err(|_| NO_BACKUP)?;
            if saved.get("Ready")? != Some(Raw::dword(1)) {
                return Err(NO_BACKUP);
            }
            saved.read()
        }
    }
    trait Sink {
        fn write(&mut self, value: &Scheme) -> Answer<()>;
        fn reload(&mut self) -> bool;
    }
    impl Sink for Key {
        fn write(&mut self, value: &Scheme) -> Answer<()> {
            // Finish every role on rollback even if one update fails.
            let mut ok = true;
            for i in 0..SIZE {
                ok &= self.set(name(i), value.0[i].as_ref()).is_ok();
            }
            if ok {
                Ok(())
            } else {
                Err(REG_ERROR)
            }
        }
        fn reload(&mut self) -> bool {
            unsafe { SystemParametersInfoW(0x57, 0, std::ptr::null(), 0) != 0 }
        }
    }
    fn commit(store: &mut impl Sink, before: &Scheme, after: &Scheme) -> Answer<()> {
        if store.write(after).is_ok() && store.reload() {
            return Ok(());
        }
        if store.write(before).is_err() {
            return Err("回退失败，请在 Windows 中重新选择指针方案。");
        }
        if !store.reload() {
            return Err("已回退配置，请重新登录以刷新光标。");
        }
        Err("指针切换失败，已恢复原方案。")
    }
    pub(super) fn snapshot(base: &Path) -> (Option<String>, bool) {
        let active = Key::open(CURRENT, false).and_then(|k| k.read()).ok().and_then(|s| s.managed(base));
        let ready = active.is_some() && Key::original().is_ok();
        (active, ready)
    }
    pub(super) fn change(base: &Path, theme: Option<&Theme>, expected: &Option<String>) -> Answer<()> {
        let prepared = theme.map(|t| t.prepare(base)).transpose()?;
        let mut current = Key::open(CURRENT, true)?;
        let before = current.read()?;
        let managed = before.managed(base);
        if &managed != expected {
            return Err("系统指针方案已改变，请重新确认。");
        }
        let next = if let (Some(t), Some(files)) = (theme, prepared) {
            if managed.is_none() {
                let mut saved = Key::open(BACKUP, true)?;
                saved.set("Ready", None)?;
                saved.write(&before)?;
                saved.set("Ready", Some(&Raw::dword(1)))?;
            }
            Key::original()?.for_theme(&t.label, &files)?
        } else {
            if managed.is_none() {
                return Err(NO_BACKUP);
            }
            Key::original()?
        };
        commit(&mut current, &before, &next)
    }
    #[cfg(native_test)]
    pub(super) fn check() {
        struct Fake(Scheme, usize);
        impl Sink for Fake {
            fn write(&mut self, s: &Scheme) -> Answer<()> {
                self.0 = s.clone();
                Ok(())
            }
            fn reload(&mut self) -> bool {
                self.1 += 1;
                self.1 > 1
            }
        }
        let base = Path::new(r"C:\test\Cursors");
        let mut original = Scheme::default();
        original.0[15] = Some(Raw::text(r"%SystemRoot%\Cursors\pin.cur"));
        original.0[15].as_mut().unwrap().kind = 2;
        let next = original.for_theme("测试", &[(0, base.join(r"test\Arrow.cur"))]).unwrap();
        assert_eq!(next.managed(base).as_deref(), Some("test"));
        assert!(next.0[15] == original.0[15] && next.0[16].is_none());
        let mut fake = Fake(original.clone(), 0);
        assert!(commit(&mut fake, &original, &next).is_err() && fake.0 == original);
        commit(&mut fake, &original, &next).unwrap();
        assert!(fake.0 == next);
        commit(&mut fake, &next, &original).unwrap();
        assert!(fake.0 == original);
    }
}

type Image = (usize, usize, Pointer);
struct Preview {
    cancel: Arc<AtomicBool>,
    rx: mpsc::Receiver<Answer<Vec<Image>>>,
}
impl Drop for Preview {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
    }
}
struct Gallery {
    base: PathBuf,
    themes: Vec<Theme>,
    shown: Vec<usize>,
    category: usize,
    page: usize,
    selected: usize,
    active: Option<String>,
    restore: bool,
    images: Vec<Image>,
    task: Option<Preview>,
    note: &'static str,
    error: bool,
}
impl Gallery {
    fn open(base: PathBuf, testing: bool) -> Answer<Self> {
        let (active, restore) = if testing { (None, false) } else { system::snapshot(&base) };
        let themes = catalog(&base)?;
        let selected = active.as_ref().and_then(|id| themes.iter().position(|t| &t.id == id)).unwrap_or(0);
        let shown = (0..themes.len()).collect();
        Ok(Self {
            base,
            themes,
            shown,
            category: 0,
            page: selected / PAGE,
            selected,
            active,
            restore,
            images: vec![],
            task: None,
            note: "",
            error: false,
        })
    }
    fn visible(&self) -> &[usize] {
        let off = self.page * PAGE;
        &self.shown[off..self.shown.len().min(off + PAGE)]
    }
    fn filter(&mut self, id: usize) {
        self.category = id;
        self.shown = self.themes.iter().enumerate().filter_map(|(i, t)| t.listed(id).then_some(i)).collect();
        self.page = self.shown.iter().position(|i| *i == self.selected).unwrap_or(0) / PAGE;
        if !self.shown.contains(&self.selected) {
            self.selected = self.shown[0];
        }
    }
    fn select(&mut self, id: usize) -> bool {
        match id {
            PREV if self.page > 0 => self.page -= 1,
            NEXT if (self.page + 1) * PAGE < self.shown.len() => self.page += 1,
            n if (CATEGORY..CATEGORY + FILTER.len()).contains(&n) => {
                let category = n - CATEGORY;
                if category == self.category || !self.themes.iter().any(|t| t.listed(category)) {
                    return false;
                }
                self.filter(category);
            }
            n if n >= TILE && n != TILE + self.selected && self.visible().contains(&(n - TILE)) => {
                self.selected = n - TILE
            }
            _ => return false,
        }
        true
    }
    fn handle(&self, theme: usize, role: usize) -> H {
        self.images.iter().find(|(i, r, _)| (*i, *r) == (theme, role)).map_or(0, |(_, _, p)| p.0)
    }
    fn preview(&mut self, hwnd: H, testing: bool) {
        self.task = None;
        let mut wanted: Vec<_> = self.visible().iter().map(|&i| (i, 0)).collect();
        for (role, _) in SAMPLES {
            if !wanted.contains(&(self.selected, role)) {
                wanted.push((self.selected, role));
            }
        }
        self.images.retain(|(i, r, _)| wanted.contains(&(*i, *r)));
        let jobs: Vec<_> = wanted
            .into_iter()
            .filter(|(i, r)| self.handle(*i, *r) == 0)
            .map(|(i, r)| (self.themes[i].clone(), i, r))
            .collect();
        let base = self.base.clone();
        let load = move |cancel: &AtomicBool| -> Answer<Vec<Image>> {
            let mut icons = Vec::new();
            for (theme, i, role) in jobs {
                if cancel.load(Ordering::Relaxed) {
                    return Err(BAD_FILE);
                }
                let path = theme.file(&base, role, cancel)?.ok_or(BAD_FILE)?;
                icons.push((i, role, Pointer::open(&path)?));
            }
            Ok(icons)
        };
        let cancel = Arc::new(AtomicBool::new(false));
        if testing {
            self.loaded(load(&cancel));
            return;
        }
        self.note = "正在加载光标预览…";
        self.error = false;
        let signal = cancel.clone();
        let (tx, rx) = mpsc::channel();
        self.task = Some(Preview { cancel, rx });
        thread::spawn(move || {
            let images = load(&signal);
            if !signal.load(Ordering::Acquire) && tx.send(images).is_ok() {
                redraw(hwnd);
            }
        });
    }
    fn loaded(&mut self, result: Answer<Vec<Image>>) {
        self.task = None;
        self.error = result.is_err();
        self.note = match result {
            Ok(mut icons) => {
                self.images.append(&mut icons);
                "移入上方区域试用指针。应用后对当前 Windows 用户生效，随时可恢复。"
            }
            Err(e) => e,
        };
    }
    fn ready(&self) -> bool {
        self.task.is_none()
            && self.active.as_deref() != Some(&self.themes[self.selected].id)
            && SAMPLES.iter().all(|(role, _)| self.handle(self.selected, *role) != 0)
    }
    fn apply(&mut self, hwnd: H, restore: bool) {
        if !(if restore { self.restore } else { self.ready() }) {
            return;
        }
        let theme = &self.themes[self.selected];
        let msg = if restore {
            "恢复使用启格前的 Windows 指针方案？".to_string()
        } else {
            format!(
                "将「{}」应用到当前 Windows 用户？\n关闭启格后依然生效，可在此处恢复原方案。",
                theme.label
            )
        };
        if unsafe { MessageBoxW(hwnd, wide(&msg).as_ptr(), wide("鼠标美化").as_ptr(), 0x124) } != 6 {
            return;
        }
        let result = system::change(&self.base, (!restore).then_some(theme), &self.active);
        self.error = result.is_err();
        self.note = result.err().unwrap_or(if restore {
            "已恢复使用启格前的 Windows 指针方案。"
        } else {
            "已应用指针方案，关闭启格后依然生效。"
        });
        (self.active, self.restore) = system::snapshot(&self.base);
    }
    fn add(&mut self, hwnd: H) {
        let mut path = [0u16; 260];
        let title = wide("选择可信光标文件夹，需含 Arrow、Help 等标准 Windows 角色文件（.cur 或 .ani）");
        if unsafe { crate::system_ui::qige_folder_dialog(hwnd, title.as_ptr(), path.as_mut_ptr(), 260) } == 0
        {
            return;
        }
        match import(&self.base, Path::new(&string(&path))) {
            Ok(theme) => {
                self.themes.push(theme);
                self.selected = self.themes.len() - 1;
                self.filter(6);
                self.preview(hwnd, false);
            }
            Err(e) => {
                self.error = true;
                self.note = e;
            }
        }
    }
}
#[derive(Default)]
pub(super) struct Cursors {
    gallery: Option<Gallery>,
    error: Option<&'static str>,
    #[cfg(native_test)]
    fixture: Option<Fixture>,
}
#[cfg(native_test)]
struct Fixture(PathBuf);
#[cfg(native_test)]
impl Drop for Fixture {
    fn drop(&mut self) {
        let base = &self.0;
        for t in catalog(&base).unwrap() {
            let dir = base.join(t.id);
            if !dir.is_dir() {
                continue;
            }
            for role in 0..ROLES.len() {
                if let Some(f) = role_file(&dir, role) {
                    fs::remove_file(f).unwrap();
                }
            }
            let label = dir.join("label.txt");
            if label.exists() {
                fs::remove_file(label).unwrap();
            }
            fs::remove_dir(dir).unwrap();
        }
        fs::remove_dir(base).unwrap();
    }
}
impl App {
    pub(super) fn cursor_preview(&self) -> H {
        if self.testing {
            return 0;
        }
        let Some(g) = &self.cursors.gallery else { return 0 };
        match self.hover[PREFS] {
            A::Cursor(n) if (SAMPLE..SAMPLE + SAMPLES.len()).contains(&n) => {
                g.handle(g.selected, SAMPLES[n - SAMPLE].0)
            }
            A::Cursor(n) if n >= TILE => g.handle(n - TILE, 0),
            _ => 0,
        }
    }
    pub(super) fn cursor_close(&mut self) {
        self.cursors = Cursors::default();
    }
    pub(super) fn cursor_action(&mut self, id: usize) {
        let h = self.windows[PREFS];
        let Some(g) = &mut self.cursors.gallery else { return };
        if g.select(id) {
            g.preview(h, self.testing);
        } else if !self.testing {
            match id {
                APPLY | RESTORE => g.apply(h, id == RESTORE),
                IMPORT => g.add(h),
                _ => return,
            }
        }
        if !self.testing {
            redraw(h);
        }
    }
    fn cursor_open(&mut self, base: PathBuf) {
        match Gallery::open(base, self.testing) {
            Ok(mut g) => {
                g.preview(self.windows[PREFS], self.testing);
                self.cursors.gallery = Some(g);
            }
            Err(e) => self.cursors.error = Some(e),
        }
    }

    pub(super) fn cursor_page(&mut self, c: &Canvas, hits: &mut Hits) {
        let dark = self.dark_mode();
        let (card, fg, muted, line, soft, accent, blue) = if dark {
            (0x1c293a, 0xf2f6ff, 0xb5c5db, 0x30415a, 0x263d59, 0x89bdff, 0x2162d1)
        } else {
            (0xffffff, 0x182537, 0x536781, 0xd4dfec, 0xe1ecff, 0x2361c3, 0x205fce)
        };
        let hot = self.hover[PREFS];
        let disabled = self.root.cfg().flag("DisableHand");
        let label = rect(217, 560, 270, 42);
        c.text(label, "禁用悬停时的手形光标", 14, fg);
        c.fill(rect(386, 570, 40, 22), 11, if disabled { blue } else { 0x778aa4 });
        c.fill(rect(if disabled { 407 } else { 389 }, 573, 16, 16), 8, 0xffffff);
        hits.push((rect(217, 560, 217, 42), A::Toggle("DisableHand")));
        if self.cursors.gallery.is_none() && self.cursors.error.is_none() {
            if self.testing {
                #[cfg(native_test)]
                {
                    let base = std::env::current_exe()
                        .unwrap()
                        .parent()
                        .unwrap()
                        .join(format!("cursor-fixture-{}", nonce()));
                    fs::create_dir(&base).unwrap();
                    self.cursors.fixture = Some(Fixture(base.clone()));
                    self.cursor_open(base);
                }
            } else if let Some(local) = std::env::var_os("LOCALAPPDATA") {
                self.cursor_open(PathBuf::from(local).join("QigeLauncher").join("Cursors"));
            } else {
                self.cursors.error = Some(FOLDER_ERROR);
            }
        }
        let Some(g) = &mut self.cursors.gallery else {
            c.center(rect(217, 69, 735, 400), self.cursors.error.unwrap_or("预览尚未加载"), 14, muted);
            return;
        };
        if let Some(task) = &g.task {
            match task.rx.try_recv() {
                Ok(res) => g.loaded(res),
                Err(mpsc::TryRecvError::Disconnected) => g.loaded(Err(BAD_FILE)),
                _ => {}
            }
        }
        let theme = &g.themes[g.selected];
        let current = g
            .themes
            .iter()
            .find(|t| Some(&t.id) == g.active.as_ref())
            .map_or("系统方案", |t| t.label.as_str());
        c.box_at(rect(217, 69, 735, 158), 14, card, line);
        let width = (theme.label.chars().count() as i32 * 17 + 12).min(222);
        c.bold(rect(233, 77, width, 27), &theme.label, 17, fg);
        c.text(rect(238 + width, 77, 474 - width, 27), &theme.author, 12, muted);
        c.text(rect(721, 77, 214, 27), &format!("当前使用  ·  {current}"), 13, muted);
        for (idx, (role, text)) in SAMPLES.into_iter().enumerate() {
            let b = rect(233 + idx as i32 * 118, 110, 111, 74);
            let a = A::Cursor(SAMPLE + idx);
            c.box_at(b, 9, soft, if a == hot { accent } else { soft });
            c.icon(rect(b.x + 40, b.y + 8, 31, 31), g.handle(g.selected, role));
            c.center(rect(b.x, b.y + 43, b.w(), 25), text, 12, fg);
            hits.push((b, a));
        }
        c.text(
            rect(233, 189, 704, 30),
            g.note,
            13,
            if g.error {
                if dark {
                    0xff9898
                } else {
                    0xb33131
                }
            } else {
                muted
            },
        );
        c.fill(rect(217, 237, 451, 36), 10, soft);
        let categories = if g.themes.iter().any(|t| t.group == FILTER[6]) { 7 } else { 6 };
        for (i, category) in FILTER[..categories].iter().enumerate() {
            let w = 445 / categories as i32;
            let b = rect(220 + i as i32 * w, 240, w, 30);
            let a = A::Cursor(CATEGORY + i);
            if g.category == i || hot == a {
                c.box_at(b, 8, card, if g.category == i { accent } else { line });
            }
            c.center(b, category, 13, if g.category == i { accent } else { fg });
            hits.push((b, a));
        }
        c.center(rect(672, 237, 117, 36), &format!("{} 套主题", g.shown.len()), 13, muted);
        let pages = g.shown.len().div_ceil(PAGE);
        c.center(rect(830, 237, 82, 36), &format!("{} / {pages}", g.page + 1), 13, fg);
        for (id, x, code, enabled) in
            [(PREV, 793, 0xe76b, g.page > 0), (NEXT, 916, 0xe76c, g.page + 1 < pages)]
        {
            let a = A::Cursor(id);
            let b = rect(x, 237, 36, 36);
            c.box_at(b, 9, if enabled && hot == a { soft } else { card }, line);
            c.glyph(b, code, 13, if enabled { fg } else { line });
            if enabled {
                hits.push((b, a));
            }
        }
        for (pos, &id) in g.visible().iter().enumerate() {
            let b = rect(217 + (pos % 4) as i32 * 186, 284 + (pos / 4) as i32 * 87, 177, 79);
            let a = A::Cursor(TILE + id);
            let on = g.selected == id;
            c.box_at(
                b,
                11,
                if on || hot == a { soft } else { card },
                if on || hot == a { accent } else { line },
            );
            c.icon(rect(b.x + 73, b.y + 9, 32, 32), g.handle(id, 0));
            c.center(rect(b.x + 7, b.y + 45, 163, 26), &g.themes[id].label, 13, if on { accent } else { fg });
            if on {
                c.glyph(rect(b.x + 144, b.y + 6, 24, 24), 0xe73e, 13, accent);
            }
            hits.push((b, a));
        }
        for (id, x, caption, enabled) in [
            (IMPORT, 486, "导入文件夹", true),
            (RESTORE, 644, "恢复原方案", g.restore),
            (
                APPLY,
                802,
                if g.active.as_deref() == Some(&theme.id) { "使用中" } else { "应用方案" },
                g.ready(),
            ),
        ] {
            let a = A::Cursor(id);
            let b = rect(x, 562, 150, 38);
            let hover = enabled && a == hot;
            let color = if !enabled {
                soft
            } else if id == APPLY {
                if hover {
                    0x347be4
                } else {
                    blue
                }
            } else if hover {
                soft
            } else {
                card
            };
            c.box_at(b, 10, color, if id == APPLY && enabled { color } else { line });
            c.center(
                b,
                caption,
                14,
                if !enabled {
                    muted
                } else if id == APPLY {
                    0xffffff
                } else {
                    fg
                },
            );
            if enabled {
                hits.push((b, a));
            }
        }
    }
    #[cfg(native_test)]
    pub(super) fn cursor_check(&mut self) {
        assert!(self.testing);
        system::check();
        self.settings(5);
        self.paint(PREFS);
        let g = self.cursors.gallery.as_ref().unwrap();
        let base = g.base.clone();
        assert_eq!(g.themes.len(), 44);
        assert!(g.ready() && g.images.len() == 17);
        for category in 1..6 {
            assert!(g.themes.iter().any(|t| t.listed(category)));
        }
        let original = g.themes[0].clone();
        let files = original.prepare(&base).unwrap();
        assert_eq!(files.len(), 17);
        let local = import(&base, &base.join(&original.id)).unwrap();
        assert_eq!(local.prepare(&base).unwrap().len(), 17);
        assert!(catalog(&base).unwrap().iter().any(|t| t.id == local.id));
        assert!(import(&base, &base).is_err());
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::Toggle("DisableHand")));
        self.cursor_action(NEXT);
        assert_eq!(self.cursors.gallery.as_ref().unwrap().page, 1);
        self.cursor_action(CATEGORY + 4);
        let g = self.cursors.gallery.as_ref().unwrap();
        assert!(g.ready() && g.themes[g.selected].group == "萌宠");
        self.cursor_action(TILE + g.visible()[1]);
        self.paint(PREFS);
        assert_eq!(self.cursor_preview(), 0);
        self.cursor_action(APPLY);
        self.cursor_action(IMPORT);
        self.cursor_action(RESTORE);
        self.cursor_close();
        assert!(!base.exists());
    }
}
