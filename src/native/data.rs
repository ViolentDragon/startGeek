//! The original profile is a read-only import source. Keep fields which this
//! preview cannot edit. A settings draft shares unmodified arrays and pictures.
use crate::profile;
use std::{
    borrow::Cow,
    cell::RefCell,
    collections::HashSet,
    fs::{self, File},
    io::{self, Seek},
    os::windows::{ffi::OsStrExt, fs::OpenOptionsExt, io::AsRawHandle},
    path::{Path, PathBuf},
    slice,
    sync::Arc,
};

#[derive(Clone, Default, Debug, PartialEq)]
pub enum Value {
    #[default]
    Nil,
    Flag(bool),
    Int(i64),
    Real(String),
    Text(String),
    Image(Arc<[u8]>),
    Obj(Vec<(Cow<'static, str>, Value)>),
    Array(Arc<Vec<Value>>),
}
static NONE: Value = Value::Nil;
impl From<bool> for Value {
    fn from(x: bool) -> Self {
        Self::Flag(x)
    }
}
impl From<i32> for Value {
    fn from(x: i32) -> Self {
        Self::Int(x as i64)
    }
}
impl From<String> for Value {
    fn from(x: String) -> Self {
        Self::Text(x)
    }
}
impl From<&str> for Value {
    fn from(x: &str) -> Self {
        Self::Text(x.to_owned())
    }
}
impl Value {
    pub fn list(v: Vec<Self>) -> Self {
        Self::Array(Arc::new(v))
    }
    pub fn get(&self, k: &str) -> &Self {
        if let Self::Obj(fields) = self {
            if let Some((_, v)) = fields.iter().find(|(n, _)| n == k) {
                return v;
            }
        }
        &NONE
    }
    pub fn field(&mut self, k: &str) -> &mut Self {
        if !matches!(self, Self::Obj(_)) {
            *self = Self::Obj(vec![]);
        }
        let Self::Obj(fields) = self else { unreachable!() };
        let i = fields.iter().position(|(s, _)| s == k).unwrap_or_else(|| {
            fields.push((Cow::Owned(k.to_owned()), Self::Nil));
            fields.len() - 1
        });
        &mut fields[i].1
    }
    pub fn set(&mut self, k: &str, v: impl Into<Self>) {
        *self.field(k) = v.into();
    }
    pub fn array(&self) -> &[Value] {
        match self {
            Self::Array(a) => a,
            _ => &[],
        }
    }
    pub fn edit(&mut self) -> &mut Vec<Value> {
        if !matches!(self, Self::Array(_)) {
            *self = Self::list(vec![]);
        }
        let Self::Array(v) = self else { unreachable!() };
        Arc::make_mut(v)
    }
    pub fn string(&self) -> &str {
        match self {
            Self::Text(s) => s,
            _ => "",
        }
    }
    pub fn text(&self, k: &str) -> &str {
        self.get(k).string()
    }
    pub fn flag(&self, k: &str) -> bool {
        matches!(self.get(k), Self::Flag(true))
    }
    pub fn num(&self, k: &str, default: i32) -> i32 {
        match self.get(k) {
            Self::Int(x) => i32::try_from(*x).unwrap_or(default),
            _ => default,
        }
    }
    pub fn app(name: &str, target: &str, category: &str) -> Self {
        let mut app = Self::Nil;
        app.set("Name", name);
        app.set("Target", target);
        app.set("Category", category);
        app.set("KeepOnPanel", true);
        app
    }
    pub fn cfg(&self) -> &Self {
        self.get("Settings")
    }
    pub fn options(&mut self) -> &mut Self {
        self.field("Settings")
    }
    pub fn apps(&self) -> &[Self] {
        self.get("Entries").array()
    }
    pub fn entries(&mut self) -> &mut Vec<Self> {
        self.field("Entries").edit()
    }
    pub fn pins(&self) -> &[Self] {
        self.cfg().get("DockPins").array()
    }
    pub fn groups(&self) -> Vec<String> {
        let mut seen = HashSet::new();
        self.get("CategoryOrder")
            .array()
            .iter()
            .map(Value::string)
            .chain(self.apps().iter().filter(|a| !a.flag("AllOnly")).map(|a| a.text("Category")))
            .filter(|s| seen.insert(*s))
            .map(str::to_owned)
            .collect()
    }
    pub fn add(&mut self, items: Vec<Self>) -> usize {
        let mut keys: HashSet<_> = self.apps().iter().map(|a| a.text("Target").to_lowercase()).collect();
        let entries = self.entries();
        let before = entries.len();
        for a in items {
            let key = a.text("Target");
            if !key.is_empty() && !key.contains('\0') && keys.insert(key.to_lowercase()) {
                entries.push(a);
            }
        }
        entries.len() - before
    }
    pub fn toggle_pin(&mut self, target: &str) {
        let v = self.options().field("DockPins").edit();
        if let Some(i) = v.iter().position(|s| s.string().eq_ignore_ascii_case(target)) {
            v.remove(i);
        } else {
            v.push(target.into());
        }
    }
    pub fn matches(&self, q: &str, group: Option<&str>, letter: i32, initials: &[u8]) -> Vec<usize> {
        let query = q.trim().to_lowercase();
        let terms: Vec<_> = query.split_whitespace().collect();
        let mut list: Vec<_> = self
            .apps()
            .iter()
            .enumerate()
            .filter(|(i, a)| {
                if let Some(g) = group {
                    if a.flag("AllOnly") || a.text("Category") != g {
                        return false;
                    }
                }
                if letter > 0 && initials.get(*i).copied() != Some(letter as u8) {
                    return false;
                }
                if terms.is_empty() {
                    return true;
                }
                let n = a.text("Name").to_lowercase();
                let path = a.text("Target").to_lowercase();
                let group = a.text("Category").to_lowercase();
                terms.iter().all(|t| n.contains(t) || path.contains(t) || group.contains(t))
            })
            .map(|(i, _)| i)
            .collect();
        if !self.cfg().flag("CustomTileOrder") || !terms.is_empty() {
            list.sort_by_cached_key(|&i| {
                let n = self.apps()[i].text("Name").to_lowercase();
                (!n.starts_with(&query), initials.get(i).copied().unwrap_or(27), n)
            });
        }
        list
    }
    fn write(&self, k: &str, w: &mut profile::Writer) -> bool {
        use Value::*;
        let key: Vec<_> = k.encode_utf16().collect();
        let mut text = Vec::new();
        let (kind, n) = match self {
            Nil => (6, 0),
            Obj(_) => (1, 0),
            Array(_) => (2, 0),
            Flag(t) => (5, *t as i64),
            Int(n) => (4, *n),
            Image(_) => (8, 0),
            Text(s) | Real(s) => {
                text.extend(s.encode_utf16());
                (if matches!(self, Text(_)) { 3 } else { 7 }, 0)
            }
        };
        let (ptr, len) = match self {
            Image(bytes) => (bytes.as_ptr().cast(), bytes.len()),
            _ => (text.as_ptr(), text.len()),
        };
        if unsafe { profile::qige_json_value(w, key.as_ptr(), key.len() as i32, kind, ptr, len as i32, n) }
            == 0
        {
            return false;
        }
        match self {
            Obj(fields) => {
                for (key, v) in fields {
                    if !v.write(key, w) {
                        return false;
                    }
                }
            }
            Array(a) => {
                for v in a.iter() {
                    if !v.write("", w) {
                        return false;
                    }
                }
            }
            _ => return true,
        }
        unsafe { profile::qige_json_value(w, std::ptr::null(), 0, 0, std::ptr::null(), 0, 0) != 0 }
    }
}
pub fn initial(name: &str) -> i32 {
    let Some(ch) = name.trim().chars().next() else { return 27 };
    if ch.is_ascii_alphabetic() {
        return (ch.to_ascii_uppercase() as i32) - 64;
    }
    let i = if ch as u32 <= 65535 { crate::panel::qige_pinyin(ch as u16) } else { 0 };
    if (1..=26).contains(&i) {
        i
    } else {
        27
    }
}
thread_local! {static STACK:RefCell<Vec<(Cow<'static, str>,Value)>>=const {RefCell::new(vec![])};}
extern "system" fn read_token(key: *const u8, n: i32, kind: i32, p: *const u8, len: i32, num: i64) -> i32 {
    // The streaming parser supplies negative codes for the common library
    // keys. Only unknown keys need storage beyond the lifetime of this call.
    let name = if n > 0 {
        Cow::Owned(
            unsafe { std::str::from_utf8_unchecked(slice::from_raw_parts(key, n as usize)) }.to_owned(),
        )
    } else {
        Cow::Borrowed(match n {
            -8 => "LastOpenedUtcTicks",
            -7 => "AllOnly",
            -6 => "IsNew",
            -5 => "KeepOnPanel",
            -4 => "IconPng",
            -3 => "Category",
            -2 => "Name",
            -1 => "Target",
            0 => "",
            _ => return 0,
        })
    };
    STACK.with(|s| {
        let mut stack = s.borrow_mut();
        let (name, val) = if kind == 0 {
            let Some(mut x) = stack.pop() else { return 0 };
            // Parsed entries are read-mostly. Release the unused growth
            // capacity of each object instead of retaining it for the session.
            if let Value::Obj(fields) = &mut x.1 {
                fields.shrink_to_fit();
            }
            x
        } else {
            let value = match kind {
                1 => Value::Obj(Vec::new()),
                2 => Value::list(vec![]),
                3 => Value::Text(String::from_utf16_lossy(unsafe {
                    slice::from_raw_parts(p.cast(), len as usize)
                })),
                4 => Value::Int(num),
                5 => Value::Flag(num != 0),
                6 => Value::Nil,
                7 => Value::Real(
                    String::from_utf8_lossy(unsafe { slice::from_raw_parts(p, len as usize) }).into_owned(),
                ),
                8 => Value::Image(Arc::from(unsafe { slice::from_raw_parts(p, len as usize) })),
                _ => return 0,
            };
            (name, value)
        };
        if kind == 1 || kind == 2 || stack.is_empty() {
            stack.push((name, val));
        } else {
            match &mut stack.last_mut().unwrap().1 {
                Value::Obj(fields) => fields.push((name, val)),
                Value::Array(items) => Arc::make_mut(items).push(val),
                _ => return 0,
            }
        }
        1
    })
}
pub fn parse(bytes: &[u8]) -> io::Result<Value> {
    if bytes.len() > 64 * 1024 * 1024 {
        return Err(io::Error::other("JSON 数据过大"));
    }
    STACK.with(|s| s.borrow_mut().clear());
    let ok = profile::parse_in_place(&mut bytes.to_vec(), read_token);
    let parsed = STACK.with(|s| std::mem::take(&mut *s.borrow_mut()).pop());
    match (ok, parsed) {
        (1, Some((_, value))) => Ok(value),
        _ => Err(io::Error::new(io::ErrorKind::InvalidData, "无法解析 JSON")),
    }
}
pub fn write(path: &Path, v: &Value) -> io::Result<()> {
    Store { path: path.to_owned() }.save(v)
}
pub fn read(path: &Path) -> io::Result<Value> {
    read_library(&File::open(path)?)
}
fn read_library(file: &File) -> io::Result<Value> {
    let size = file.metadata()?.len();
    STACK.with(|s| s.borrow_mut().clear());
    let ok = unsafe { profile::qige_json_read(file.as_raw_handle() as usize, size as i64, read_token) };
    let parsed = STACK.with(|s| std::mem::take(&mut *s.borrow_mut()).pop());
    if ok == 1 {
        if let Some((_, v)) = parsed {
            if matches!(v.get("Entries"), Value::Array(_))
                && v.apps().iter().all(|a| !a.text("Target").is_empty() && !a.text("Target").contains('\0'))
            {
                return Ok(v);
            }
        }
    }
    Err(io::Error::new(io::ErrorKind::InvalidData, "无法读取收纳库，文件已保留。"))
}

pub struct Store {
    path: PathBuf,
}
impl Store {
    fn import_calendar(&self, base: &Path) {
        let dest = self.directory().join("calendar.json");
        let source = base.join("QigeLauncher").join("calendar.json");
        if !matches!(dest.try_exists(), Ok(false))
            || !fs::metadata(&source).is_ok_and(|m| m.len() <= 8 * 1024 * 1024)
        {
            return;
        }
        if let Ok(entries @ Value::Array(_)) = fs::read(&source).and_then(|bytes| parse(&bytes)) {
            let _ = write(&dest, &entries);
        }
    }
    pub fn directory(&self) -> &Path {
        self.path.parent().unwrap()
    }
    pub fn open(base: &Path) -> io::Result<(Store, Value)> {
        let store = Store { path: base.join("QigeLauncher-Rust").join("library.json") };
        if store.path.try_exists()? {
            let data = read(&store.path)?;
            store.import_calendar(base);
            return Ok((store, data));
        }
        let old = base.join("QigeLauncher").join("library.json");
        let data = if old.try_exists()? {
            // Import the exact bytes just validated. Holding this read handle
            // allows an atomic replacement by the official launcher while
            // keeping the original snapshot stable. Avoid serializing every icon.
            let mut source = File::options().read(true).share_mode(1 | 4).open(&old)?;
            let value = read_library(&source)?;
            source.rewind()?;
            store.commit(|mut out| {
                if io::copy(&mut source, &mut out)? != source.metadata()?.len() {
                    return Err(io::Error::other("收纳库导入不完整。"));
                }
                Ok(())
            })?;
            value
        } else {
            let mut root = Value::Nil;
            root.set("Entries", Value::list(vec![]));
            store.save(&root)?;
            root
        };
        store.import_calendar(base);
        Ok((store, data))
    }
    pub fn save(&self, v: &Value) -> io::Result<()> {
        self.commit(|file| {
            if !profile::write_file(file.as_raw_handle() as usize, |w| v.write("", w)) {
                return Err(io::Error::other("收纳库写入失败。"));
            }
            Ok(())
        })
    }
    fn commit(&self, write: impl FnOnce(&File) -> io::Result<()>) -> io::Result<()> {
        let folder = self.path.parent().unwrap();
        fs::create_dir_all(folder)?;
        let tmp = folder.join(format!(
            "draft-{}-{}.tmp",
            std::process::id(),
            std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_nanos()
        ));
        let file = File::create_new(&tmp)?;
        let result = (|| {
            write(&file)?;
            if file.metadata()?.len() > 64 * 1024 * 1024 {
                return Err(io::Error::other("收纳库超出容量限制。"));
            }
            file.sync_all()?;
            drop(file);
            let wide = |p: &Path| p.as_os_str().encode_wide().chain(Some(0)).collect::<Vec<_>>();
            let err = unsafe {
                profile::qige_commit_file(wide(&tmp).as_ptr(), wide(&self.path).as_ptr(), std::ptr::null())
            };
            if err != 0 {
                return Err(io::Error::from_raw_os_error(err as i32));
            }
            Ok(())
        })();
        if result.is_err() {
            let _ = fs::remove_file(tmp);
        }
        result
    }
}
