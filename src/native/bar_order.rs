// Stable chat keys from the original profile survive a new installation
// path. Keep closed entries for future placements, without cloning all of
// them every time the status meters repaint.
use std::collections::HashMap;

#[derive(Clone, Copy)]
struct Key<'a>(&'a str);
impl PartialEq for Key<'_> {
    fn eq(&self, other: &Self) -> bool {
        self.0.eq_ignore_ascii_case(other.0)
    }
}
impl Eq for Key<'_> {}
impl std::hash::Hash for Key<'_> {
    fn hash<S: std::hash::Hasher>(&self, s: &mut S) {
        s.write_usize(self.0.len());
        for b in self.0.bytes() {
            s.write_u8(b.to_ascii_lowercase());
        }
    }
}
fn chat_key(path: &str) -> Option<&'static str> {
    const CHAT: [&str; 11] = [
        "chat:微信",
        "chat:QQ",
        "chat:TIM",
        "chat:企业微信",
        "chat:飞书",
        "chat:钉钉",
        "chat:Teams",
        "chat:Telegram",
        "chat:Slack",
        "chat:Discord",
        "chat:WhatsApp",
    ];
    let name = path.rsplit(['\\', '/']).next()?;
    if name.len() > 64 || name.is_empty() {
        return None;
    }
    let mut units = [0u16; 64];
    let mut n = 0;
    for unit in name.encode_utf16() {
        units[n] = unit;
        n += 1;
    }
    let id = unsafe { crate::notice::qige_sender(units.as_ptr(), n as i32) };
    CHAT.get((id - 1) as usize).copied()
}
struct Active<'a>(HashMap<Key<'a>, usize>);
impl<'a> Active<'a> {
    fn index(tasks: &'a [Task]) -> Self {
        let mut map = HashMap::with_capacity(tasks.len());
        for (i, t) in tasks.iter().enumerate() {
            map.entry(Key(&t.path)).or_insert(i);
            if let Some(alias) = chat_key(&t.path) {
                map.entry(Key(alias)).or_insert(i);
            }
        }
        Self(map)
    }
    fn get(&self, key: &str) -> Option<usize> {
        self.0.get(&Key(key)).copied()
    }
    fn save(&self, path: String) -> Value {
        if let Some(alias) = chat_key(&path) {
            // If two distinct executables represent the same chat client,
            // only the first one owns its alias. The other keeps its path.
            if self.get(&path).is_some_and(|i| self.get(alias) == Some(i)) {
                return Value::from(alias.to_owned());
            }
        }
        Value::from(path)
    }
}
fn visit_order<'a>(tasks: &'a [Task], order: &'a Value, mut emit: impl FnMut(usize, &'a str, Option<usize>)) {
    let lists = [order.get("Left").array(), order.get("Right").array()];
    if lists.iter().all(|s| s.is_empty()) {
        for (i, t) in tasks.iter().enumerate() {
            emit(0, &t.path, Some(i));
        }
        return;
    }
    let active = Active::index(tasks);
    let mut used = vec![false; tasks.len()];
    for (side, list) in lists.into_iter().enumerate() {
        for value in list {
            let key = value.string();
            if key.trim().is_empty() {
                continue;
            }
            if let Some(i) = active.get(key) {
                if !std::mem::replace(&mut used[i], true) {
                    emit(side, &tasks[i].path, Some(i));
                }
            } else {
                emit(side, key, None);
            }
        }
    }
    for (i, t) in tasks.iter().enumerate() {
        if !used[i] {
            emit(0, &t.path, Some(i));
        }
    }
}
pub(super) fn saved_order(tasks: &[Task], order: &Value) -> [Vec<String>; 2] {
    let mut result: [Vec<String>; 2] = Default::default();
    let mut seen = HashSet::new();
    visit_order(tasks, order, |side, path, _| {
        if seen.insert(Key(path)) {
            result[side].push(path.into());
        }
    });
    result
}
pub(super) fn active_order(app: &App) -> [Vec<Action>; 2] {
    if !app.on_bar() {
        return Default::default();
    }
    let split = app.split_bar();
    let mut pins = HashSet::new();
    if split {
        for pin in app.root.pins() {
            pins.insert(Key(app.worker.target(pin.string())));
        }
    }
    let mut groups: [Vec<Action>; 2] = Default::default();
    visit_order(&app.tasks, app.root.cfg().get("TopBarOrder"), |side, path, index| {
        if let Some(i) = index {
            if !split || !pins.contains(&Key(path)) {
                groups[side].push(A::Task(i));
            }
        }
    });
    if !split {
        return groups;
    }
    let [mut first, last] = groups;
    first.extend(last);
    [first, (0..app.root.pins().len()).map(A::Pin).collect()]
}
