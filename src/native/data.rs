//! Read the installed library in place. Preserve extension fields, and share
//! untouched arrays and pictures with the cancellable settings draft.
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

// The profile reader assigns the same small IDs to the eight frequent fields.
// Store them in source order, four bits per key, without per-entry key strings.
const KEYS: [&str; 8] =
    ["Target", "Name", "Category", "IconPng", "KeepOnPanel", "IsNew", "AllOnly", "LastOpenedUtcTicks"];
// Keep the compact representation in file order. Most reads use literal
// keys, so the compiler can resolve the nibble without a string scan.
fn key_id(name: &str) -> Option<u32> {
    Some(match name {
        "Target" => 1,
        "Name" => 2,
        "Category" => 3,
        "IconPng" => 4,
        "KeepOnPanel" => 5,
        "IsNew" => 6,
        "AllOnly" => 7,
        "LastOpenedUtcTicks" => 8,
        _ => return None,
    })
}
thread_local! {
    // One bounded, empty field buffer for the next sibling in this stream.
    static SCRATCH: RefCell<Vec<(Cow<'static, str>, Value)>> = const {RefCell::new(Vec::new())};
}
const SHORT: usize = 30;
// The previous end marks the start, so the sort needs only eight bytes
// per displayed row even for filtered groups with gaps in their indices.
struct SortKey {
    end: u32,
    index: u32,
}

fn sort_rows(rows: &mut [usize], apps: &[Value], initials: &[u8]) {
    if rows.len() < 2 {
        return;
    }
    let mut names = String::with_capacity(rows.len().saturating_mul(18));
    let mut keys = Vec::with_capacity(rows.len() + 1);
    keys.push(SortKey { end: 0, index: 0 });
    for &i in rows.iter() {
        append_lower(&mut names, apps[i].text("Name"));
        let (Ok(end), Ok(index)) = (u32::try_from(names.len()), u32::try_from(i)) else {
            drop(names);
            drop(keys);
            rows.sort_by_cached_key(|&j| {
                (initials.get(j).copied().unwrap_or(27), apps[j].text("Name").to_lowercase())
            });
            return;
        };
        keys.push(SortKey { end, index });
    }
    // Rows arrive in file order. A stable sort exploits already sorted
    // runs and preserves ties. Reuse the output slice for the permutation.
    let bytes = names.as_bytes();
    for (i, row) in rows.iter_mut().enumerate() {
        *row = i + 1;
    }
    let name = |i: usize| &bytes[keys[i - 1].end as usize..keys[i].end as usize];
    let initial = |i: usize| initials.get(keys[i].index as usize).copied().unwrap_or(27);
    rows.sort_by(|&a, &b| initial(a).cmp(&initial(b)).then_with(|| name(a).cmp(name(b))));
    for row in rows {
        *row = keys[*row].index as usize;
    }
}
// Only the two UTF-8 constructors below can create an inline string.
// Keep the length and payload private so reads never need to revalidate it.
#[derive(Clone, Debug)]
pub struct Inline {
    len: u8,
    bytes: [u8; SHORT],
}
impl Inline {
    fn as_str(&self) -> &str {
        let data = &self.bytes[..self.len as usize];
        debug_assert!(std::str::from_utf8(data).is_ok());
        // SAFETY: copied from &str or encoded a complete char at a time.
        unsafe { std::str::from_utf8_unchecked(data) }
    }
}

// Up to 32 rows of eight fields fit in one page. One byte per field lets
// neighbouring rows refer to the same category or flag without enlarging
// Value. Keys and slots stay in JSON order even when values are shared.
#[derive(Clone, Debug)]
pub struct Fields {
    page: Arc<[Value]>,
    slots: [u8; KEYS.len()],
}
fn field_count(keys: u32) -> usize {
    // Every used nibble is nonzero, including explicitly null fields.
    (u32::BITS - keys.leading_zeros()).div_ceil(4) as usize
}
impl Fields {
    const LINEAR: [u8; KEYS.len()] = [0, 1, 2, 3, 4, 5, 6, 7];
    fn single(page: Arc<[Value]>) -> Self {
        debug_assert!(page.len() <= KEYS.len());
        Self { page, slots: Self::LINEAR }
    }
    fn iter(&self, keys: u32) -> impl Iterator<Item = &Value> {
        self.slots[..field_count(keys)].iter().map(|&slot| &self.page[slot as usize])
    }
    fn edit(&mut self, keys: u32) -> &mut [Value] {
        // Even a uniquely owned page can contain aliases within this row.
        // Materialize just this record before exposing mutable fields.
        if field_count(keys) != self.page.len() || self.slots != Self::LINEAR {
            *self = Self::single(self.iter(keys).cloned().collect());
        }
        Arc::make_mut(&mut self.page)
    }
}
#[derive(Clone, Default, Debug)]
pub enum Value {
    #[default]
    Nil,
    Flag(bool),
    Int(i64),
    Real(String),
    Text(String),
    Short(Inline),
    Record(u32, Fields),
    Image(Arc<[u8]>),
    Obj(Vec<(Cow<'static, str>, Value)>),
    Array(Arc<Vec<Value>>),
}
static NONE: Value = Value::Nil;
fn unpack(mut keys: u32, values: &Fields) -> impl Iterator<Item = (&'static str, &Value)> {
    values.iter(keys).map(move |v| {
        let key = KEYS[((keys & 15) - 1) as usize];
        keys >>= 4;
        (key, v)
    })
}
impl PartialEq for Value {
    fn eq(&self, other: &Self) -> bool {
        use Value::*;
        match (self, other) {
            (Nil, Nil) => true,
            (Int(a), Int(b)) => a == b,
            (Real(a), Real(b)) => a == b,
            (Flag(a), Flag(b)) => a == b,
            (Text(_) | Short(..), Text(_) | Short(..)) => self.string() == other.string(),
            (Array(a), Array(b)) => a == b,
            (Obj(a), Obj(b)) => a == b,
            (Image(a), Image(b)) => a == b,
            (Record(k, a), Record(l, b)) => k == l && a.iter(*k).eq(b.iter(*l)),
            (Record(k, a), Obj(b)) | (Obj(b), Record(k, a)) => {
                field_count(*k) == b.len()
                    && unpack(*k, a).zip(b).all(|((key, a), (name, b))| key == name.as_ref() && a == b)
            }
            _ => false,
        }
    }
}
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
        if x.len() <= SHORT {
            x.as_str().into()
        } else {
            Self::Text(x)
        }
    }
}
impl From<&str> for Value {
    fn from(x: &str) -> Self {
        if x.len() > SHORT {
            return Self::Text(x.to_owned());
        }
        let mut bytes = [0; SHORT];
        bytes[..x.len()].copy_from_slice(x.as_bytes());
        Self::Short(Inline { len: x.len() as u8, bytes })
    }
}
impl Value {
    #[cfg(native_test)]
    fn from_utf16(units: &[u16]) -> Self {
        if units.len() <= SHORT {
            let mut buf = [0; SHORT];
            let mut offset = 0;
            for item in char::decode_utf16(units.iter().copied()) {
                let ch = item.unwrap_or(char::REPLACEMENT_CHARACTER);
                if offset + ch.len_utf8() > SHORT {
                    return Self::Text(String::from_utf16_lossy(units));
                }
                offset += ch.encode_utf8(&mut buf[offset..]).len();
            }
            return Self::Short(Inline { len: offset as u8, bytes: buf });
        }
        Self::Text(String::from_utf16_lossy(units))
    }
    fn compact(&mut self) {
        let Self::Obj(fields) = self else { return };
        if (1..=KEYS.len()).contains(&fields.len()) {
            let mut keys = 0;
            for (i, (name, _)) in fields.iter().enumerate() {
                let Some(id) = key_id(name) else {
                    fields.shrink_to_fit();
                    return;
                };
                keys |= id << (4 * i);
            }
            // Build the common records directly in their final Arc. Keep the
            // scratch field allocation for the next object in the stream.
            let values: Arc<[Value]> = {
                let mut items = fields.drain(..).map(|(_, v)| v);
                match items.len() {
                    3 => Arc::new(std::array::from_fn::<_, 3, _>(|_| items.next().unwrap())),
                    4 => Arc::new(std::array::from_fn::<_, 4, _>(|_| items.next().unwrap())),
                    5 => Arc::new(std::array::from_fn::<_, 5, _>(|_| items.next().unwrap())),
                    _ => items.collect(),
                }
            };
            let record = Self::Record(keys, Fields::single(values));
            if fields.capacity() <= KEYS.len() {
                SCRATCH.with(|s| {
                    s.replace(std::mem::take(fields));
                });
            }
            *self = record;
        } else {
            fields.shrink_to_fit();
        }
    }
    fn unpack_for_edit(&mut self) {
        if let Self::Record(keys, values) = self {
            *self = Self::Obj(unpack(*keys, values).map(|(k, v)| (Cow::Borrowed(k), v.clone())).collect());
        }
    }
    pub fn remove_key(&mut self, k: &str) -> bool {
        let packed = if let Self::Record(keys, values) = self {
            // Most launches have no IsNew flag. A missing key must leave
            // the shared record intact. An explicit null still counts as a key.
            if !unpack(*keys, values).any(|(name, _)| name == k) {
                return false;
            }
            self.unpack_for_edit();
            true
        } else {
            false
        };
        let Self::Obj(fields) = self else { return false };
        let n = fields.len();
        fields.retain(|(name, _)| name != k);
        let removed = n != fields.len();
        if packed {
            self.compact();
        }
        removed
    }
    pub fn list(v: Vec<Self>) -> Self {
        Self::Array(Arc::new(v))
    }
    pub fn get(&self, k: &str) -> &Self {
        if let Self::Record(keys, values) = self {
            let Some(id) = key_id(k) else { return &NONE };
            let mut codes = *keys;
            for &slot in &values.slots {
                if codes & 15 == id {
                    return &values.page[slot as usize];
                }
                codes >>= 4;
                if codes == 0 {
                    break;
                }
            }
            return &NONE;
        }
        if let Self::Obj(fields) = self {
            if let Some((_, v)) = fields.iter().find(|(n, _)| n == k) {
                return v;
            }
        }
        &NONE
    }
    pub fn field(&mut self, k: &str) -> &mut Self {
        self.unpack_for_edit();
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
        // Batch category edits and launch history touch many parsed entries.
        // Keep each row in file order and share untouched rows with the draft.
        if let Self::Record(keys, values) = self {
            if let Some(id) = key_id(k) {
                let len = field_count(*keys);
                let i = (0..len).find(|&i| (*keys >> (4 * i)) & 15 == id);
                if let Some(i) = i {
                    values.edit(*keys)[i] = v.into();
                    return;
                }
                if len < KEYS.len() {
                    let next = values.iter(*keys).cloned().chain(std::iter::once(v.into())).collect();
                    *keys |= id << (4 * len);
                    *values = Fields::single(next);
                    return;
                }
            }
        }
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
            Self::Short(s) => s.as_str(),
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
        Self::Obj(vec![
            (Cow::Borrowed("Name"), name.into()),
            (Cow::Borrowed("Target"), target.into()),
            (Cow::Borrowed("Category"), category.into()),
            (Cow::Borrowed("KeepOnPanel"), Self::Flag(true)),
        ])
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
    #[cfg(native_test)]
    pub fn groups(&self) -> Vec<String> {
        self.groups_with_counts().0
    }
    // Share the category scan with the tab counters. Cache each spelling
    // so that case variants do not trigger a linear search for every row.
    pub fn groups_with_counts(&self) -> (Vec<String>, Vec<usize>) {
        use std::collections::HashMap;
        let mut labels: Vec<String> = Vec::new();
        let mut counts = Vec::new();
        let mut lookup = None;
        let order = self.get("CategoryOrder").array();
        let small = self.apps().len() + order.len() <= 32;
        let ordered = order.iter().map(|v| (v.string(), 0));
        let apps = self.apps().iter().filter(|a| !a.flag("AllOnly")).map(|a| (a.text("Category"), 1));
        let mut previous = None;
        for (key, n) in ordered.chain(apps) {
            if let Some((last, index)) = previous {
                if last == key {
                    counts[index] += n;
                    continue;
                }
            }
            // Small profiles can scan their few labels directly. Avoid
            // seeding two maps on the loader thread and storing duplicate
            // lowercase names. Keep the indexed path for large profiles.
            let index = if small {
                labels.iter().position(|s| same_group(s, key)).unwrap_or(labels.len())
            } else {
                let (spellings, folded) = lookup.get_or_insert_with(|| (HashMap::new(), HashMap::new()));
                *spellings
                    .entry(key)
                    .or_insert_with(|| *folded.entry(key.to_lowercase()).or_insert(labels.len()))
            };
            if index == labels.len() {
                labels.push(key.to_owned());
                counts.push(0);
            }
            counts[index] += n;
            previous = Some((key, index));
        }
        (labels, counts)
    }
    pub fn default_group(&self, groups: &[String]) -> usize {
        let key = self.cfg().get("DisplayCategory");
        if matches!(key, Self::Text(_) | Self::Short(..)) {
            groups.iter().position(|g| same_group(key.string(), g)).map_or(0, |i| i + 1)
        } else {
            0
        }
    }
    pub fn add(&mut self, items: Vec<Self>) -> usize {
        let mut keys: HashSet<_> = self.apps().iter().map(|a| a.text("Target").to_lowercase()).collect();
        let entries = self.entries();
        let before = entries.len();
        for mut a in items {
            let key = a.text("Target");
            if !key.is_empty() && !key.contains('\0') && keys.insert(key.to_lowercase()) {
                a.set("IsNew", true);
                a.compact();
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
        let apps = self.apps();
        let query = q.trim().to_lowercase();
        let all = group.is_none() && letter <= 0;
        let candidates = apps.iter().enumerate().filter(|(i, a)| {
            (letter <= 0 || initials.get(*i).copied() == Some(letter as u8))
                && group.is_none_or(|g| !a.flag("AllOnly") && same_group(a.text("Category"), g))
        });
        if query.is_empty() {
            let mut list: Vec<usize> =
                if all { (0..apps.len()).collect() } else { candidates.map(|(i, _)| i).collect() };
            // Candidates are still in file order. Partition new entries
            // before sorting, so even a full import needs no name keys.
            let mut promoted = 0;
            if group.is_none() {
                if let Some(first) = list.iter().position(|&i| apps[i].flag("IsNew")) {
                    let mut recent = vec![list[first]];
                    let mut kept = first;
                    for j in first + 1..list.len() {
                        let i = list[j];
                        if apps[i].flag("IsNew") {
                            recent.push(i);
                        } else {
                            list[kept] = i;
                            kept += 1;
                        }
                    }
                    promoted = recent.len();
                    list.copy_within(..kept, promoted);
                    recent.reverse();
                    list[..promoted].copy_from_slice(&recent);
                }
            }
            if !self.cfg().flag("CustomTileOrder") {
                sort_rows(&mut list[promoted..], apps, initials);
            }
            return list;
        }

        // Fold names into one temporary buffer, once per candidate. Paths
        // and groups are needed only for terms the name did not match.
        let terms: Vec<_> = query.split_whitespace().collect();
        let mut names = String::new();
        let mut order = Vec::new();
        let mut path = String::new();
        let mut category = String::new();
        for (i, app) in candidates {
            let start = names.len();
            append_lower(&mut names, app.text("Name"));
            let name = &names[start..];
            let mut path_ready = false;
            let mut category_ready = false;
            if !terms.iter().all(|term| {
                name.contains(term)
                    || field_contains(app, "Target", term, &mut path, &mut path_ready)
                    || field_contains(app, "Category", term, &mut category, &mut category_ready)
            }) {
                names.truncate(start);
                continue;
            }
            let priority = (!name.starts_with(&query), initials.get(i).copied().unwrap_or(27));
            order.push((priority, start..names.len(), i));
        }
        // Comparing original indices last preserves stable ordering for
        // equal lowercased names without another sorting allocation.
        let names = names.as_bytes();
        order.sort_unstable_by(|(a, x, i), (b, y, j)| {
            a.cmp(b).then_with(|| names[x.clone()].cmp(&names[y.clone()])).then_with(|| i.cmp(j))
        });
        // Collect by reference: consuming the temporary records can reuse
        // their much wider allocation for the persistent index list.
        order.iter().map(|(_, _, i)| *i).collect()
    }
    fn write(&self, k: &str, w: &mut profile::Writer) -> bool {
        use Value::*;
        // A large library repeats the same short keys and path fragments.
        // The writer borrows each scalar only until qige_json_value returns.
        let mut local_key = [0u16; 32];
        let mut local_text = [0u16; 96];
        let key = utf16(k, &mut local_key);
        let (kind, n) = match self {
            Nil => (6, 0),
            Obj(_) | Record(..) => (1, 0),
            Array(_) => (2, 0),
            Flag(t) => (5, *t as i64),
            Int(n) => (4, *n),
            Image(_) => (8, 0),
            Short(..) | Text(_) => (3, 0),
            Real(_) => (7, 0),
        };
        let text = match self {
            Real(s) => utf16(s, &mut local_text),
            _ => utf16(self.string(), &mut local_text),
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
            Record(keys, values) => {
                if !unpack(*keys, values).all(|(key, v)| v.write(key, w)) {
                    return false;
                }
            }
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
fn utf16<'a>(s: &str, local: &'a mut [u16]) -> Cow<'a, [u16]> {
    if s.len() > local.len() {
        return Cow::Owned(s.encode_utf16().collect());
    }
    let mut n = 0;
    for unit in s.encode_utf16() {
        local[n] = unit;
        n += 1;
    }
    Cow::Borrowed(&local[..n])
}
pub fn same_group(a: &str, b: &str) -> bool {
    if a.eq_ignore_ascii_case(b) {
        return true;
    }
    if ascii_fold_only(a) && ascii_fold_only(b) {
        return false;
    }
    // groups_with_counts uses whole-string lowercase. A Greek capital
    // sigma in final position differs from char::to_lowercase.
    if a.contains('Σ') || b.contains('Σ') {
        return a.to_lowercase() == b.to_lowercase();
    }
    a.chars().flat_map(char::to_lowercase).eq(b.chars().flat_map(char::to_lowercase))
}
pub(crate) fn ascii_fold_only(text: &str) -> bool {
    text.is_ascii()
        || text.chars().all(|c| c.is_ascii() || matches!(c,'\u{3400}'..='\u{9fff}'|'\u{3000}'..='\u{303f}'))
}
pub(crate) fn append_lower(out: &mut String, text: &str) {
    if ascii_fold_only(text) {
        let start = out.len();
        out.push_str(text);
        out[start..].make_ascii_lowercase();
    } else {
        // Use the full string operation for contextual mappings (e.g. final
        // sigma) and characters whose lowercase expands to multiple scalars.
        out.push_str(&text.to_lowercase());
    }
}
fn field_contains(app: &Value, key: &str, term: &str, buffer: &mut String, ready: &mut bool) -> bool {
    if !*ready {
        buffer.clear();
        append_lower(buffer, app.text(key));
        *ready = true;
    }
    buffer.contains(term)
}
#[cfg(native_test)]
pub fn check_search() {
    check_paged_rows();
    assert!(same_group("ΟΔΟΣ", "οδος"));
    assert!(!same_group("ΟΔΟΣ", "οδοσ"));
    for text in ["", "测试𐐀", &"名".repeat(40)] {
        let mut short = [0; 16];
        assert_eq!(utf16(text, &mut short).as_ref(), text.encode_utf16().collect::<Vec<_>>());
    }
    let mut root = Value::Nil;
    let mut rows = vec![
        Value::app("ALPHA", "C:\\Tools\\alpha.exe", "开发"),
        Value::app("alpha", "D:\\GAME\\alpha.exe", "游戏"),
        Value::app("启格 İ", "E:\\Tools\\İ.exe", "开发"),
        Value::app("ΟΔΟΣ", "D:\\Δοκιμή", "Ελλάδα"),
        Value::app("阿尔法 alpha", "C:\\GAME", "游戏"),
        Value::app("𐐀工具 🚀", "C:\\α", "开发"),
        Value::app("aLPHA", "D:\\other", "游戏"),
    ];
    rows[4].set("AllOnly", true);
    root.set("Entries", Value::list(rows));
    for custom in [true, false] {
        root.options().set("CustomTileOrder", custom);
        for q in [
            "",
            " \t ",
            "alpha",
            " ALPHA\t游戏 ",
            "tools 开发",
            "开发",
            "İ",
            "i\u{307}",
            "οδος",
            "οσ",
            "𐐨",
            "🚀",
            "missing",
        ] {
            let query = q.trim().to_lowercase();
            for group in [None, Some("开发"), Some("游戏")] {
                for letter in [0, 1, 27] {
                    for initials in [&[1u8, 1, 17, 27, 1, 27, 1][..], &[1, 1][..]] {
                        let mut expected: Vec<_> = root
                            .apps()
                            .iter()
                            .enumerate()
                            .filter(|(i, a)| {
                                group.is_none_or(|g| !a.flag("AllOnly") && a.text("Category") == g)
                                    && (letter == 0 || initials.get(*i).copied() == Some(letter as u8))
                                    && query.split_whitespace().all(|t| {
                                        ["Name", "Target", "Category"]
                                            .iter()
                                            .any(|k| a.text(k).to_lowercase().contains(t))
                                    })
                            })
                            .map(|(i, _)| i)
                            .collect();
                        if !custom || !query.is_empty() {
                            expected.sort_by_key(|&i| {
                                let name = root.apps()[i].text("Name").to_lowercase();
                                (!name.starts_with(&query), initials.get(i).copied().unwrap_or(27), name)
                            });
                        }
                        assert_eq!(
                            root.matches(q, group, letter, initials),
                            expected,
                            "{q:?} {custom} {group:?} {letter}"
                        );
                    }
                }
            }
        }
    }
    // Exhaust all combinations of old and new rows, including equal folded
    // names, filtered views and rows intentionally excluded from groups.
    assert_eq!(std::mem::size_of::<SortKey>(), 8);
    let initials = [1, 1, 17, 27, 1, 27, 1];
    for mask in 0..1usize << initials.len() {
        for (i, row) in root.entries().iter_mut().enumerate() {
            row.set("IsNew", mask & (1 << i) != 0);
        }
        for custom in [false, true] {
            root.options().set("CustomTileOrder", custom);
            for (group, letter) in [(None, 0), (None, 1), (Some("游戏"), 0)] {
                let mut expected: Vec<_> = (0..initials.len()).filter(|&i| {
                    let row = &root.apps()[i];
                    (letter == 0 || initials[i] == letter as u8)
                        && group.is_none_or(|g| !row.flag("AllOnly") && row.text("Category") == g)
                }).collect();
                expected.sort_by_key(|&i| {
                    let row = &root.apps()[i];
                    let new = group.is_none() && row.flag("IsNew");
                    let name = if custom || new { String::new() } else { row.text("Name").to_lowercase() };
                    (!new, if new { usize::MAX - i } else { 0 }, if custom { 0 } else { initials[i] }, name)
                });
                assert_eq!(root.matches("", group, letter, &initials), expected);
            }
        }
    }
    assert!(parse(b"{\"Name\":\"\xff\"}").is_err());
    assert!(parse(br#"{"Name":"\uD802"}"#).is_err());
    assert_eq!(parse(br#"{"Name":"\u5de5\u5177\uD83D\uDCCD"}"#).unwrap().text("Name"), "工具📍");
    // A nested value must preserve the key decoded into the input prefix.
    let root = parse(br#"{"outer\u0041":{"Icon\u0050ng":"AQIDBA==","Name":"ok"},"BackgroundPng":"AQIDBAU="}"#).unwrap();
    assert_eq!(root.get("outerA").get("IconPng"), &Value::Image(Arc::from([1, 2, 3, 4])));
    assert_eq!(root.get("BackgroundPng"), &Value::Image(Arc::from([1, 2, 3, 4, 5])));
    for bad in ["AB==", "ABC=", "AQ=I", "AQ==AAAA", "AQID/B==", "AQIDAB/=", "AQ!D", "AQIDAA"] {
        assert!(parse(format!(r#"{{"IconPng":"{bad}"}}"#).as_bytes()).is_err());
    }
    // Cross every alignment of the JSON scanner, including a short tail
    // after a long overlapping copy and an unescaped control byte.
    for n in 0..=32 {
        let prefix = "a".repeat(n);
        let tail = "中文📍".repeat(4);
        let json = format!(r#""{prefix}\\{tail}\"{prefix}\uD83D\uDCCD""#);
        assert_eq!(parse(json.as_bytes()).unwrap().string(), format!("{prefix}\\{tail}\"{prefix}📍"));
        assert!(parse(&json.as_bytes()[..json.len() - 1]).is_err());
        assert!(parse(format!("\"{prefix}\x1f{tail}\"").as_bytes()).is_err());
    }
    let root = parse(br#"{"Entries":[1,2,3,4,5,6,7,8,9]}"#).unwrap();
    let mut draft = root.clone();
    draft.entries().push(Value::Int(10));
    assert_eq!(root.apps().len(), 9);
    assert_eq!(draft.apps().len(), 10);
    for s in ["", "工具📍", "𐐀".repeat(8).as_str(), "a".repeat(30).as_str(), "𐐀".repeat(20).as_str()]
    {
        assert_eq!(Value::from_utf16(&s.encode_utf16().collect::<Vec<_>>()).string(), s);
    }
    let mut row = Value::app("工具", "C:\\apps\\工具.exe", "测试");
    row.set("IsNew", true);
    row.set("AllOnly", false);
    row.set("LastOpenedUtcTicks", 123);
    row.set("IconPng", Value::Image(Arc::from([1, 2, 3])));
    let original = row.clone();
    row.compact();
    assert_eq!(row, original);
    let draft = row.clone();
    row.set("Category", "办公");
    assert_eq!(draft.text("Category"), "测试");
    let Value::Record(_, fields) = &row else { panic!("expanded row on category edit") };
    let unique = fields.page.as_ptr();
    row.set("Category", "测试");
    assert!(matches!(&row, Value::Record(_, fields) if fields.page.as_ptr() == unique));
    assert_eq!(row, draft);
    assert!(row.remove_key("IsNew"));
    let snapshot = row.clone();
    assert!(!row.remove_key("IsNew"));
    assert!(!row.remove_key("CustomField"));
    assert!(matches!((&row, &snapshot), (Value::Record(_, a), Value::Record(_, b)) if Arc::ptr_eq(&a.page, &b.page)));
    row.set("IsNew", Value::Nil);
    let mut expected = original.clone();
    expected.remove_key("IsNew");
    expected.set("IsNew", Value::Nil);
    assert_eq!(row, expected);
    assert!(matches!(&row, Value::Record(keys, _) if field_count(*keys) == KEYS.len()));
    assert!(row.remove_key("IsNew"));
    assert_eq!(row, snapshot);
    row.set("CustomField", "✨");
    row.set("LastOpenedUtcTicks", 456);
    assert_eq!(draft.get("LastOpenedUtcTicks"), &Value::Int(123));
    assert!(draft.flag("IsNew") && !row.flag("IsNew"));
    assert_eq!(row.text("CustomField"), "✨");
    assert_eq!(row.get("IconPng"), original.get("IconPng"));
    assert_eq!(row.text("Target"), original.text("Target"));
    let mut library = Value::Nil;
    library.set(
        "Entries",
        Value::list(vec![Value::app("1", "a", "dev"), Value::app("2", "b", "DEV"), Value::app("3", "c", "")]),
    );
    library.set("CategoryOrder", Value::list(vec!["Dev".into()]));
    library.options().set("DisplayCategory", "dEv");
    let groups = library.groups();
    assert_eq!(groups, ["Dev", ""]);
    assert_eq!(library.groups_with_counts().1, [2, 1]);
    assert_eq!(library.default_group(&groups), 1);
    assert_eq!(library.matches("", Some("Dev"), 0, &[]), [0, 1]);
    library.options().set("DisplayCategory", "");
    assert_eq!(library.default_group(&groups), 2);
    library.options().remove_key("DisplayCategory");
    assert_eq!(library.default_group(&groups), 0);

    // The small-list path and the indexed path must both preserve the
    // earliest spelling, explicit order, empty groups and Unicode folding.
    let names = ["开发", "Dev", "DEV", "工具A", "工具a", "ΟΔΟΣ", "οδος", "İ", "i\u{307}", ""];
    for n in [0, 1, 28, 29, 30, 31, 32, 33, 64] {
        let mut library = Value::Nil;
        let order = ["空分组", "dev", "开发"];
        library.set("CategoryOrder", Value::list(order.iter().copied().map(Value::from).collect()));
        let mut expected = order.map(String::from).to_vec();
        let mut counts = vec![0; order.len()];
        for i in 0..n {
            let key = names[i % names.len()];
            let mut app = Value::app("app", "app.exe", key);
            if i % 11 == 0 {
                app.set("AllOnly", true);
            } else {
                let id = expected.iter().position(|v| v.to_lowercase() == key.to_lowercase())
                    .unwrap_or(expected.len());
                if id == expected.len() {
                    expected.push(key.to_owned());
                    counts.push(0);
                }
                counts[id] += 1;
            }
            library.entries().push(app);
        }
        assert_eq!(library.groups_with_counts(), (expected, counts));
    }
}
#[cfg(native_test)]
fn check_paged_rows() {
    assert_eq!(std::mem::size_of::<Value>(), 32);
    // Braces inside strings and metadata are not rows. The capacity hint
    // must never replace parsing or change which entries are returned.
    let braces = "{".repeat(70_000);
    let large = format!(r#"{{"Entries":[{{"Name":"{braces}","extra":{{}}}},{{"Name":"last"}}]}}"#);
    let parsed = parse(large.as_bytes()).unwrap();
    assert_eq!(parsed.apps().len(), 2);
    assert_eq!(parsed.apps()[0].text("Name"), braces);
    assert_eq!(parsed.apps()[1].text("Name"), "last");
    assert!(parse(&large.as_bytes()[..large.len() - 1]).is_err());
    let mut rows: Vec<_> = (0..68).map(|i| {
        format!(r#"{{"Name":"测试 {i}","Target":"app{i}","Category":"工具"}}"#)
    }).collect();
    rows[33] = r#"{"Name":"image","Target":"app33","IconPng":"AQID"}"#.into();
    rows[34] = r#"{"Name":"custom","Target":"app34","extra":{"flag":true}}"#.into();
    rows[35] = r#"{"Name":"long","Target":"app35","Category":"0123456789012345678901234567890123"}"#.into();
    let json = format!(r#"{{"Entries":[{}]}}"#, rows.join(","));
    let root = parse(json.as_bytes()).unwrap();
    let page = |i: usize| {
        let Value::Record(_, f) = &root.apps()[i] else { panic!("row {i}") };
        f.page.clone()
    };
    assert!(Arc::ptr_eq(&page(0), &page(31)));
    assert_eq!(page(0).len(), 2 * PAGE_ROWS + 1);
    assert!(std::ptr::eq(root.apps()[0].get("Category"), root.apps()[31].get("Category")));
    assert!(!Arc::ptr_eq(&page(31), &page(32)));
    assert!(!Arc::ptr_eq(&page(32), &page(33)));
    assert!(Arc::ptr_eq(&page(36), &page(67)));
    assert_eq!(root.apps()[33].get("IconPng"), &Value::Image(Arc::from([1, 2, 3])));
    assert!(root.apps()[34].get("extra").flag("flag"));
    for (i, line) in rows.iter().enumerate() {
        assert_eq!(root.apps()[i], parse(line.as_bytes()).unwrap());
    }
    let mut draft = root.clone();
    draft.entries()[5].set("Name", "changed");
    draft.entries()[6].set("IsNew", true);
    assert!(draft.entries()[7].remove_key("Category"));
    assert_eq!(draft.apps()[5].text("Name"), "changed");
    assert_eq!(root.apps()[5].text("Name"), "测试 5");
    assert!(!root.apps()[6].flag("IsNew") && draft.apps()[6].flag("IsNew"));
    assert_eq!(root.apps()[7].text("Category"), "工具");
    assert_eq!(draft.apps()[8], root.apps()[8]);

    // Exercise all packed field widths across a full and a partial page.
    // Mixed arrays still need to flush the preceding run before a scalar.
    let mut lines = Vec::new();
    for i in 0..=PAGE_ROWS {
        let fields = KEYS[..1 + i % KEYS.len()].iter()
            .map(|key| format!(r#""{key}":{i}"#)).collect::<Vec<_>>();
        lines.push(format!("{{{}}}", fields.join(",")));
    }
    lines.extend(["false".to_owned(), r#"{"Name":"tail"}"#.to_owned()]);
    let json = format!(r#"{{"Entries":[{}]}}"#, lines.join(","));
    let library = parse(json.as_bytes()).unwrap();
    assert_eq!(library.apps().len(), lines.len());
    for (row, line) in library.apps().iter().zip(lines) {
        assert_eq!(*row, parse(line.as_bytes()).unwrap());
    }

    // Editing one flag must not modify another flag sharing its slot, even
    // if this is the only row and there is no outstanding draft.
    let mut one = parse(br#"{"Entries":[{"KeepOnPanel":true,"IsNew":true,"AllOnly":false}]}"#).unwrap();
    let row = &mut one.entries()[0];
    assert!(std::ptr::eq(row.get("KeepOnPanel"), row.get("IsNew")));
    row.set("IsNew", false);
    assert!(row.flag("KeepOnPanel") && !row.flag("IsNew") && !row.flag("AllOnly"));

    // Different spellings with the same cache bucket, empty text and
    // null must survive mixed key orders and copies of the library.
    let mut mixed = parse(br#"{"Entries":[
        {"Category":"A","Target":"a","IsNew":true},
        {"IsNew":true,"Target":"b","Category":"Q"},
        {"Target":"c","Category":null},
        {"Target":"d","Category":""},
        {"Target":"e","Category":"Q","KeepOnPanel":true}
    ]}"#).unwrap();
    let original = mixed.clone();
    mixed.entries()[1].set("Category", "B");
    mixed.entries()[4].set("KeepOnPanel", false);
    assert_eq!(original.apps()[0].text("Category"), "A");
    assert_eq!(original.apps()[1].text("Category"), "Q");
    assert_eq!(mixed.apps()[1].text("Category"), "B");
    assert_eq!(mixed.apps()[2].get("Category"), &Value::Nil);
    assert_eq!(mixed.apps()[3].get("Category"), &Value::from(""));
    assert_eq!(mixed.apps()[4].text("Category"), "Q");
    assert!(original.apps()[4].flag("KeepOnPanel") && mixed.apps()[0].flag("IsNew"));

    // Equal icons in separate rows can share storage, but an equal-length
    // collision (same middle byte) must never substitute a different icon.
    let mut icons = parse(br#"{"Entries":[
        {"Target":"a","IconPng":"AQID"},
        {"Target":"b","IconPng":"AQID","extra":1},
        {"Target":"c","IconPng":"AQIE"},
        {"Target":"d","IconPng":"AQIE"}
    ]}"#).unwrap();
    let image = |i: usize| {
        let Value::Image(bytes) = icons.apps()[i].get("IconPng") else { panic!("icon {i}") };
        bytes.clone()
    };
    assert!(Arc::ptr_eq(&image(0), &image(1)));
    assert!(Arc::ptr_eq(&image(2), &image(3)));
    assert_eq!(&*image(0), &[1, 2, 3]);
    assert_eq!(&*image(2), &[1, 2, 4]);
    let saved = Arc::downgrade(&image(0));
    icons.entries()[0].set("IconPng", Value::Image(Arc::from([5, 6])));
    assert_eq!(icons.apps()[1].get("IconPng"), &Value::Image(Arc::from([1, 2, 3])));
    assert!(icons.entries()[1].remove_key("IconPng"));
    assert!(saved.upgrade().is_none());

    // The final slot in a page with no sharing uses all eight index bits.
    let full = (0..=PAGE_ROWS).map(|row| {
        let fields = KEYS.iter().enumerate()
            .map(|(i, key)| format!(r#""{key}":{}"#, row * KEYS.len() + i)).collect::<Vec<_>>();
        format!("{{{}}}", fields.join(","))
    }).collect::<Vec<_>>();
    let json = format!(r#"{{"Entries":[{}]}}"#, full.join(","));
    let library = parse(json.as_bytes()).unwrap();
    assert_eq!(library.apps()[PAGE_ROWS - 1].get("LastOpenedUtcTicks"), &Value::Int(255));
    assert_eq!(library.apps()[PAGE_ROWS].get("Target"), &Value::Int(256));
    for (row, line) in library.apps().iter().zip(full) {
        assert_eq!(*row, parse(line.as_bytes()).unwrap());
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
// Pages only hold inline scalars, never images, nested objects or separately
// allocated strings. Removing one large icon must immediately release it.
const PAGE_ROWS: usize = 32;
const _: () = assert!(PAGE_ROWS * KEYS.len() <= u8::MAX as usize + 1);
#[derive(Default)]
struct RowPage {
    keys: [u32; PAGE_ROWS],
    slots: [[u8; KEYS.len()]; PAGE_ROWS],
    flags: [Option<u8>; 3],
    categories: [Option<u8>; 16],
    used: usize,
    values: Vec<Value>,
    // Exists only while parsing an Entries array with custom icons.
    // It is dropped with the parser, never copied into a shared row.
    icons: Option<Box<[Option<Arc<[u8]>>; 32]>>,
}
impl RowPage {
    fn icon(&mut self, bytes: &[u8]) -> Arc<[u8]> {
        let icons = self.icons.get_or_insert_with(Box::default);
        let mid = bytes.get(bytes.len() / 2).copied().unwrap_or_default();
        let first = (bytes.len() ^ mid as usize) % icons.len();
        // Limit probing even for libraries with thousands of unique icons.
        let mut replace = first;
        for i in first..first + 4 {
            match &icons[i % icons.len()] {
                Some(icon) if icon.as_ref() == bytes => return icon.clone(),
                Some(_) => continue,
                None => {
                    replace = i % icons.len();
                    break;
                }
            }
        }
        let icon = Arc::<[u8]>::from(bytes);
        icons[replace] = Some(icon.clone());
        icon
    }
    fn push_value(&mut self, name: &str, value: Value) -> u8 {
        let cached = match &value {
            Value::Flag(f) => Some(&mut self.flags[*f as usize]),
            Value::Nil => Some(&mut self.flags[2]),
            Value::Short(s) if name == "Category" => {
                // A collision only costs an extra slot. Never fold the
                // spelling or conflate an empty string with a null value.
                let last = s.as_str().as_bytes().last().copied().unwrap_or(0);
                Some(&mut self.categories[(last & 15) as usize])
            }
            _ => None,
        };
        let next = self.values.len() as u8;
        if let Some(slot) = cached {
            if let Some(index) = *slot {
                if self.values[index as usize] == value {
                    return index;
                }
            }
            *slot = Some(next);
        }
        self.values.push(value);
        next
    }
    fn take_row(&mut self, row: &mut Value) -> bool {
        let Value::Obj(fields) = row else { return false };
        if !(1..=KEYS.len()).contains(&fields.len()) {
            return false;
        }
        let mut keys = 0;
        for (i, (name, value)) in fields.iter().enumerate() {
            if !matches!(value, Value::Short(_) | Value::Int(_) | Value::Flag(_) | Value::Nil) {
                return false;
            }
            let Some(id) = key_id(name) else { return false };
            keys |= id << (4 * i);
        }
        self.values.reserve(fields.len());
        let mut slots = Fields::LINEAR;
        for (i, (name, value)) in fields.drain(..).enumerate() {
            slots[i] = self.push_value(&name, value);
        }
        self.keys[self.used] = keys;
        self.slots[self.used] = slots;
        self.used += 1;
        if fields.capacity() <= KEYS.len() {
            SCRATCH.with(|s| { s.replace(std::mem::take(fields)); });
        }
        true
    }
    fn flush(&mut self, rows: &mut Vec<Value>) {
        if self.used == 0 {
            return;
        }
        let page: Arc<[Value]> = self.values.drain(..).collect();
        rows.reserve(self.used);
        for i in 0..self.used {
            rows.push(Value::Record(self.keys[i], Fields { page: page.clone(), slots: self.slots[i] }));
        }
        self.flags.fill(None);
        self.categories.fill(None);
        self.used = 0;
    }
}
enum ParseFrame {
    Object(Vec<(Cow<'static, str>, Value)>),
    Array(Vec<Value>, Option<Box<RowPage>>),
    Root(Value),
}
impl ParseFrame {
    fn finish(self) -> Value {
        match self {
            Self::Array(mut rows, page) => {
                if let Some(mut page) = page {
                    page.flush(&mut rows);
                }
                rows.shrink_to_fit();
                Value::list(rows)
            }
            Self::Object(fields) => Value::Obj(fields),
            Self::Root(v) => v,
        }
    }
}
thread_local! {static STACK:RefCell<Vec<(Cow<'static, str>,ParseFrame)>>=const {RefCell::new(vec![])};}
fn take_parsed() -> Option<Value> {
    STACK.with(|s| {
        let mut frames = std::mem::take(&mut *s.borrow_mut());
        match frames.pop()? {
            (_, ParseFrame::Root(value)) if frames.is_empty() => Some(value),
            _ => None,
        }
    })
}
extern "system" fn read_token(key: *const u8, n: i32, kind: i32, p: *const u8, len: i32, num: i64) -> i32 {
    let scalar = || match kind {
        // parse_in_place validates each decoded UTF-8 slice, including
        // escaped surrogate pairs, before invoking this callback.
        3 => Value::from(unsafe {
            std::str::from_utf8_unchecked(slice::from_raw_parts(p, len as usize))
        }),
        4 => Value::Int(num),
        5 => Value::Flag(num != 0),
        6 => Value::Nil,
        _ => unreachable!(),
    };
    // Only object fields have interned names. The common scalar members
    // can go straight to their object without preparing an array or root.
    if n < 0 && matches!(kind, 3..=6) {
        let Some(&name) = KEYS.get(n.unsigned_abs() as usize - 1) else { return 0 };
        return STACK.with(|s| {
            let mut stack = s.borrow_mut();
            let Some((_, ParseFrame::Object(fields))) = stack.last_mut() else { return 0 };
            fields.push((Cow::Borrowed(name), scalar()));
            1
        });
    }
    // The streaming parser supplies negative codes for the common library
    // keys. Only unknown keys need storage beyond the lifetime of this call.
    let name = if kind == 0 || n == 0 {
        // Closing a nested value reuses its opening key from the stack.
        Cow::Borrowed("")
    } else if n > 0 {
        let key = unsafe { std::str::from_utf8_unchecked(slice::from_raw_parts(key, n as usize)) };
        match key {
            "Entries" => Cow::Borrowed("Entries"),
            "Settings" => Cow::Borrowed("Settings"),
            "Appearance" => Cow::Borrowed("Appearance"),
            "DarkSettings" => Cow::Borrowed("DarkSettings"),
            "DockPins" => Cow::Borrowed("DockPins"),
            "CategoryOrder" => Cow::Borrowed("CategoryOrder"),
            "DisplayCategory" => Cow::Borrowed("DisplayCategory"),
            "CustomTileOrder" => Cow::Borrowed("CustomTileOrder"),
            _ => Cow::Owned(key.to_owned()),
        }
    } else {
        let Some(&name) = KEYS.get(n.unsigned_abs() as usize - 1) else { return 0 };
        Cow::Borrowed(name)
    };
    STACK.with(|s| {
        let mut stack = s.borrow_mut();
        if kind == 1 || kind == 2 {
            let frame = if kind == 1 {
                ParseFrame::Object(SCRATCH.with(RefCell::take))
            } else {
                // Native parser provides a bounded capacity hint only for a
                // large root Entries array. Other arrays start empty.
                ParseFrame::Array(Vec::with_capacity(num as usize), None)
            };
            stack.push((name, frame));
            return 1;
        }
        let (name, mut val) = if kind == 0 {
            let Some((key, frame)) = stack.pop() else { return 0 };
            (key, frame.finish())
        } else {
            let value = match kind {
                3..=6 => scalar(),
                7 => Value::Real(
                    String::from_utf8_lossy(unsafe { slice::from_raw_parts(p, len as usize) }).into_owned(),
                ),
                8 => {
                    let bytes = unsafe { slice::from_raw_parts(p, len as usize) };
                    let icon = match stack.as_mut_slice() {
                        [.., (array, ParseFrame::Array(_, page)), (_, ParseFrame::Object(_))]
                            if name == "IconPng" && array == "Entries" =>
                        {
                            page.get_or_insert_with(Box::default).icon(bytes)
                        }
                        _ => Arc::from(bytes),
                    };
                    Value::Image(icon)
                }
                _ => return 0,
            };
            (name, value)
        };
        if let Some((array, ParseFrame::Array(rows, page))) = stack.last_mut() {
            // Allocate the first page only when an entry actually arrives.
            if page.is_none() && array == "Entries" && matches!(val, Value::Obj(_)) {
                *page = Some(Box::default());
            }
            if let Some(page) = page {
                if page.take_row(&mut val) {
                    if page.used == PAGE_ROWS {
                        page.flush(rows);
                    }
                    return 1;
                }
                page.flush(rows);
            }
        }
        if kind == 0 {
            val.compact();
        }
        match stack.last_mut() {
            Some((_, ParseFrame::Object(fields))) => fields.push((name, val)),
            Some((_, ParseFrame::Array(rows, _))) => rows.push(val),
            None => stack.push((name, ParseFrame::Root(val))),
            _ => return 0,
        }
        1
    })
}
pub fn parse(bytes: &[u8]) -> io::Result<Value> {
    if bytes.len() > 64 * 1024 * 1024 {
        return Err(io::Error::other("JSON 数据过大"));
    }
    STACK.with(|s| s.borrow_mut().clear());
    let ok = profile::parse_in_place(&mut bytes.to_vec(), read_token, true);
    let parsed = take_parsed();
    match (ok, parsed) {
        (1, Some(value)) => Ok(value),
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
    if size > profile::MAX_PROFILE {
        return Err(io::Error::other("收纳库超过 256 MiB，已保留原文件。"));
    }
    let ok = unsafe { profile::read_profile(file.as_raw_handle() as usize, size, read_token, true) }
        .ok_or_else(|| io::Error::other("读取收纳库失败，请重试。"))?;
    let parsed = take_parsed();
    if ok == 1 {
        if let Some(v) = parsed {
            if matches!(v.get("Entries"), Value::Array(_))
                && v.apps().iter().all(|a| {
                    let target = a.text("Target");
                    !target.is_empty() && !target.contains('\0')
                })
            {
                return Ok(v);
            }
        }
    }
    Err(io::Error::new(io::ErrorKind::InvalidData, "无法读取收纳库，文件已保留。"))
}

#[derive(Clone)]
pub struct Store {
    path: PathBuf,
}
impl Store {
    fn import_calendar(&self, base: &Path) {
        let dest = self.directory().join("calendar.json");
        let source = base.join("QigeLauncher-Rust").join("calendar.json");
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
        let store = Store { path: base.join("QigeLauncher").join("library.json") };
        // The common installed path needs only one open. Never import a
        // preview over an unreadable primary or an existing recovery file.
        match read(&store.path) {
            Ok(data) => return Ok((store, data)),
            Err(original)
                if matches!(original.kind(), io::ErrorKind::NotFound | io::ErrorKind::InvalidData) =>
            {
                let backup = store.path.with_file_name("library.json.bak");
                if original.kind() == io::ErrorKind::InvalidData || backup.try_exists()? {
                    let data = read(&backup).map_err(|_| original)?;
                    return Ok((store, data));
                }
            }
            Err(error) => return Err(error),
        }
        let old = base.join("QigeLauncher-Rust").join("library.json");
        let data = if old.try_exists()? {
            // Import the exact bytes just validated. Holding this read handle
            // allows an atomic replacement by the old preview while
            // keeping the original snapshot stable. Avoid serializing every icon.
            let mut source = File::options().read(true).share_mode(1 | 4).open(&old)?;
            let value = read_library(&source)?;
            source.rewind()?;
            store.commit(|mut out| {
                let len = source.metadata()?.len();
                let mut input = io::BufReader::with_capacity(len.min(256 * 1024) as usize, &mut source);
                if io::copy(&mut input, &mut out)? != len {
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
            if file.metadata()?.len() > profile::MAX_PROFILE {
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
