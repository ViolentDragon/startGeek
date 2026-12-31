//! The island, Dock and top bar share a single daily view of Windows notifications.
//! Only numeric toast IDs and timestamps enter the private read-history file.
use super::*;
use crate::notice;
use std::{fs, thread, time::Duration};
#[path = "message_cards.rs"]
mod cards;
#[path = "listener.rs"]
mod listener;
#[path = "notice_prompt.rs"]
mod prompts;
#[path = "wechat.rs"]
mod wechat;

const LIMIT: usize = 256;
const PAGE: usize = 6;
const UTC_EPOCH: i64 = 504_911_232_000_000_000; // 0001-01-01 to FILETIME epoch
const ALL: usize = 1;
const CLEAR: usize = 2;
const PROMPT: usize = 3;
const REFRESH: usize = 4;
const PREVIOUS: usize = 5;
const NEXT: usize = 6;
const SYSTEM: usize = 7;
const UPDATE: usize = 8;
const CATEGORY: usize = 10;
const ROW: usize = 512;
const ACTION_MASK: usize = (1 << 24) - 1;
pub(super) fn system_bell(id: usize) -> bool {
    id & ACTION_MASK == prompts::SYSTEM_NOTICES
}
const CALENDAR_KEY: u64 = 1 << 33;

extern "system" {
    fn GetSystemTimeAsFileTime(file: &mut i64);
    fn FileTimeToSystemTime(file: &i64, utc: &mut Time) -> i32;
    fn SystemTimeToTzSpecificLocalTime(zone: H, utc: &Time, local: &mut Time) -> i32;
    fn GetWindowThreadProcessId(hwnd: H, pid: &mut u32) -> u32;
}

#[derive(Default, Clone, Copy, PartialEq, Eq, Debug)]
enum Access {
    #[default]
    Checking,
    Unspecified,
    Allowed,
    Denied,
    Failed,
    Unavailable,
    Requesting,
}

#[derive(Copy, Clone, Debug, PartialEq, Eq)]
struct Stamp {
    utc: i64,
    day: u32,
    minute: u16,
}
fn day(time: &Time) -> u32 {
    (time.year as u32) * 10000 + (time.month as u32) * 100 + time.day as u32
}
impl Stamp {
    fn from_utc(utc: i64) -> Option<Self> {
        let mut t = Time::default();
        let mut local = Time::default();
        unsafe {
            if FileTimeToSystemTime(&utc, &mut t) == 0
                || SystemTimeToTzSpecificLocalTime(0, &t, &mut local) == 0
            {
                return None;
            }
        }
        Some(Self { utc, day: day(&local), minute: local.hour * 60 + local.minute })
    }
    fn utc_now() -> i64 {
        let mut file = 0;
        unsafe {
            GetSystemTimeAsFileTime(&mut file);
        }
        file
    }
    fn now() -> Option<Self> {
        Self::from_utc(Self::utc_now())
    }
}

fn basename(path: &str) -> &str {
    let name = path.trim().rsplit(['\\', '/']).next().unwrap_or_default();
    if name.as_bytes().last_chunk::<4>().is_some_and(|s| s.eq_ignore_ascii_case(b".exe")) {
        &name[..name.len() - 4]
    } else {
        name
    }
}
fn sender(name: &str) -> i32 {
    // Task badges run on the animation path. The usual short process names
    // fit on the stack, even with non-ASCII display names.
    let name = name.trim();
    let mut short = [0u16; 64];
    if name.len() <= short.len() {
        let mut count = 0;
        for code in name.encode_utf16() {
            short[count] = code;
            count += 1;
        }
        return unsafe { notice::qige_sender(short.as_ptr(), count as i32) };
    }
    let raw = wide(name);
    unsafe { notice::qige_sender(raw.as_ptr(), raw.len() as i32 - 1) }
}
fn known(name: &str) -> Option<&'static str> {
    ["微信", "QQ", "TIM", "企业微信", "飞书", "钉钉", "Teams", "Telegram", "Slack", "Discord", "WhatsApp"]
        .get((sender(name) - 1) as usize)
        .copied()
}
fn filtered(source: &str, app_id: &str) -> bool {
    let is_browser = |name: &str| {
        matches!(
            name,
            "chrome"
                | "chrome_proxy"
                | "google chrome"
                | "google.chrome"
                | "google chrome 浏览器"
                | "谷歌浏览器"
                | "chromium"
                | "msedge"
                | "msedge_proxy"
                | "edge"
                | "microsoft edge"
                | "microsoftedge"
                | "microsoft.microsoftedge"
                | "iexplore"
                | "internet explorer"
                | "firefox"
                | "mozilla firefox"
                | "mozilla.firefox"
                | "firefox 隐私浏览"
                | "火狐浏览器"
                | "waterfox"
                | "librewolf"
                | "brave"
                | "bravebrowser"
                | "brave browser"
                | "opera"
                | "opera gx"
                | "opera internet browser"
                | "vivaldi"
                | "arc"
                | "qqbrowser"
                | "qq浏览器"
                | "360se"
                | "360安全浏览器"
                | "360chrome"
                | "360chromex"
                | "360极速浏览器"
                | "360极速浏览器x"
                | "sogouexplorer"
                | "搜狗高速浏览器"
                | "搜狗浏览器"
                | "ucbrowser"
                | "uc浏览器"
                | "maxthon"
                | "傲游浏览器"
                | "quark"
                | "夸克浏览器"
                | "baidubrowser"
                | "百度浏览器"
                | "2345explorer"
                | "2345加速浏览器"
                | "qige-rust"
                | "启格 · rust 预览版"
        )
    };
    if [source, app_id].iter().any(|n| sender(n) == 12 || is_browser(&basename(n).to_lowercase())) {
        return true;
    }
    let id = app_id.to_ascii_lowercase();
    [
        "chrome.",
        "google.chrome.",
        "chromium.",
        "msedge.",
        "microsoft.microsoftedge_",
        "microsoft.microsoftedge.stable_",
        "firefoxtoast-",
        "firefoxportabletoast-",
        "mozilla.firefox_",
        "mozilla.firefox.",
        "brave.",
        "bravebrowser.",
        "opera.",
        "vivaldi.",
        "qqbrowser.",
        "360chrome.",
        "360se.",
    ]
    .iter()
    .any(|prefix| id.starts_with(prefix))
}
fn registered(id: &str) -> bool {
    !id.is_empty()
        && id.len() <= 256
        && id.bytes().all(|b| b.is_ascii_alphanumeric() || b"_.!-{}".contains(&b))
}

#[derive(Clone, PartialEq, Eq, Debug)]
struct Window {
    hwnd: H,
    pid: u32,
    birth: i64,
    path: String,
}
impl Window {
    fn resolve(hwnd: H) -> Option<Self> {
        if hwnd == 0 {
            return None;
        }
        let mut pid = 0;
        if unsafe { GetWindowThreadProcessId(hwnd, &mut pid) } == 0 || pid == 0 || pid == std::process::id() {
            return None;
        }
        let mut buf = [0u16; 4096];
        let mut birth = 0;
        let n =
            unsafe { crate::windows::qige_identity(pid, 0, 0, &mut birth, buf.as_mut_ptr(), 4096, &mut 0) };
        if n <= 0 {
            return None;
        }
        Some(Self { hwnd, pid, birth, path: string(&buf[256..256 + n as usize]) })
    }
}

#[derive(Clone, PartialEq, Eq, Debug)]
struct Entry {
    stamp: Stamp,
    schedule: Option<i32>,
    id: u32,
    app_id: String,
    source: String,
    title: String,
    exact_title: bool,
    message: String,
    window: Option<Window>,
    chat: Option<Box<wechat::Target>>,
    done: bool,
}
impl Entry {
    fn toast(id: u32, stamp: Stamp, source: &str, app_id: &str) -> Option<Self> {
        if filtered(source, app_id) {
            return None;
        }
        let source = known(source).or_else(|| known(app_id)).unwrap_or(if source.is_empty() {
            "Windows 通知"
        } else {
            source
        });
        Some(Self {
            stamp,
            schedule: None,
            id,
            app_id: app_id.to_owned(),
            source: source.to_owned(),
            title: String::new(),
            exact_title: false,
            message: String::new(),
            window: None,
            chat: None,
            done: false,
        })
    }
    fn key(&self) -> (u64, i64) {
        let mask = if self.schedule.is_some() { CALENDAR_KEY } else { 0 };
        (mask | self.id as u64, self.stamp.utc)
    }
    fn matches(&self, path: &str) -> bool {
        let alias =
            if self.window.is_some() || self.schedule.is_some() { None } else { known(basename(path)) };
        self.matches_alias(path, alias)
    }
    fn matches_alias(&self, path: &str, alias: Option<&str>) -> bool {
        if self.schedule.is_some() {
            return false;
        }
        if let Some(w) = &self.window {
            return w.path.eq_ignore_ascii_case(path);
        }
        let id = path.strip_prefix("shell:AppsFolder\\").unwrap_or(path);
        let name = basename(id);
        !id.is_empty()
            && (self.app_id.eq_ignore_ascii_case(id)
                || self.source.eq_ignore_ascii_case(name)
                || alias.is_some_and(|v| v == self.source))
    }
    fn summary(&self) -> (&str, String) {
        if let Some(preview) = self.chat_summary() {
            return preview;
        }
        if !self.title.is_empty() && self.title != self.source {
            if self.message.is_empty() {
                (&self.source, self.title.clone())
            } else {
                (&self.title, format!("{} · {}", self.source, self.message))
            }
        } else {
            (&self.source, self.message.clone())
        }
    }
    // Preserve clears imported from the full release, including older WeChat
    // and Codex keys. New read markers belong exclusively to this preview.
    fn cleared(&self, cfg: &Value) -> bool {
        let ticks = |v: &Value| match v {
            Value::Int(i) => *i,
            _ => 0,
        };
        let mut limit = ticks(cfg.get("IslandClearedThroughUtcTicks"));
        let table = cfg.get("IslandSourceClearedThroughUtcTicks");
        if !matches!(table, Value::Nil) {
            let key = if self.schedule.is_some() {
                "qige:calendar".to_owned()
            } else if self.app_id.is_empty() {
                format!("name:{}", self.source.to_uppercase())
            } else {
                format!("app:{}", self.app_id.to_uppercase())
            };
            let task = format!("taskbar:{}", self.source.to_uppercase());
            for id in [&key, &task] {
                limit = limit.max(ticks(table.get(id)));
                for pair in table.array().iter().filter(|v| v.text("Key") == id) {
                    limit = limit.max(ticks(pair.get("Value")));
                }
            }
        }
        if self.source == "微信" {
            limit = limit.max(ticks(cfg.get("IslandWeChatClearedThroughUtcTicks")));
        }
        if self.source.eq_ignore_ascii_case("Codex")
            || self.app_id.to_ascii_lowercase().starts_with("openai.codex")
        {
            limit = limit.max(ticks(cfg.get("IslandCodexClearedThroughUtcTicks")));
        }
        self.stamp.utc.saturating_add(UTC_EPOCH) <= limit
    }
}

#[derive(Default)]
pub(super) struct Inbox {
    banner: prompts::Banner,
    cards: cards::Cards,
    inline_offset: usize,
    inline_filter: Option<String>,
    inline_category_start: usize,
    seen: HashSet<prompts::Mark>,
    chats: wechat::Chats,
    entries: Vec<Entry>,
    history: HashSet<(u64, i64)>,
    loaded: bool,
    categories: Vec<String>,
    filter: Option<String>,
    offset: usize,
    generation: usize,
    day: u32,
    quiet: bool,
    open: bool,
    request: Option<listener::Permission>,
    access: Access,
    status: &'static str,
    job: Option<thread::JoinHandle<Result<Vec<Entry>, Access>>>,
    next: Option<Instant>,
    force: bool,
}
impl Inbox {
    fn remember(&mut self, directory: &Path) {
        if self.loaded {
            return;
        }
        self.loaded = true;
        let path = directory.join("island-read.txt");
        if !path.metadata().is_ok_and(|m| m.len() <= 1024 * 1024) {
            return;
        }
        if let Ok(data) = fs::read_to_string(path) {
            for line in data.lines() {
                if let Some((id, utc)) = line.split_once('/') {
                    if let (Ok(id), Ok(tick)) = (id.parse::<u64>(), utc.parse::<i64>()) {
                        if let Some(t) = tick.checked_sub(UTC_EPOCH) {
                            self.history.insert((id, t));
                        }
                    }
                }
            }
        }
    }
    fn save(&self, directory: &Path) -> bool {
        let mut body = String::new();
        for (id, time) in &self.history {
            body.push_str(&format!("{id}/{}\n", time.saturating_add(UTC_EPOCH)));
        }
        let path = directory.join("island-read.txt");
        let tmp = directory.join(format!(".read-{}.tmp", std::process::id()));
        let Ok(file) = fs::File::create_new(&tmp) else { return false };
        let result = (|| {
            use std::io::Write;
            let mut f = file;
            f.write_all(body.as_bytes()).ok()?;
            drop(f);
            let from = wide(tmp.to_str()?);
            let to = wide(path.to_str()?);
            let err =
                unsafe { crate::profile::qige_commit_file(from.as_ptr(), to.as_ptr(), std::ptr::null()) };
            (err == 0).then_some(())
        })();
        if result.is_none() {
            let _ = fs::remove_file(tmp);
        }
        result.is_some()
    }
    fn recalc(&mut self) {
        self.prune_seen();
        self.generation = self.generation.wrapping_add(ACTION_MASK + 1);
        self.entries.sort_unstable_by_key(|v| std::cmp::Reverse(v.stamp.utc));
        self.categories.clear();
        let mut seen = HashSet::new();
        for e in &self.entries {
            if !e.done && seen.insert(&e.source) {
                self.categories.push(e.source.clone());
            }
        }
        if self.filter.as_ref().is_some_and(|f| !self.categories.contains(f)) {
            self.filter = None;
        }
        self.categories.sort_unstable();
        if self.inline_filter.as_ref().is_some_and(|f| !self.categories.contains(f)) {
            self.inline_filter = None;
            self.inline_offset = 0;
        }
        self.inline_category_start = self.inline_category_start.min(self.categories.len().saturating_sub(1));
        self.offset = self.offset.min(self.selected().count().saturating_sub(PAGE));
    }
    fn selected(&self) -> impl Iterator<Item = (usize, &Entry)> {
        self.entries
            .iter()
            .enumerate()
            .filter(|(_, e)| !e.done && self.filter.as_ref().is_none_or(|f| f == &e.source))
    }
    fn rollover(&mut self, today: u32) -> bool {
        if self.day == today {
            return false;
        }
        self.day = today;
        self.entries.retain(|v| v.stamp.day == today);
        self.recalc();
        self.force = true;
        true
    }
    fn flash(&mut self, w: Window, stamp: Stamp, cfg: &Value) -> bool {
        let Some(mut entry) = Entry::toast(0, stamp, basename(&w.path), "") else { return false };
        if entry.cleared(cfg) {
            return false;
        }
        for v in self.entries.iter().filter(|v| v.source == entry.source && v.stamp.day == stamp.day) {
            let fresh = notice::qige_arrival(stamp.utc, v.stamp.utc, 1, (v.window.is_none()) as i32);
            if (v.window.is_some() && fresh == 0) || (v.window.is_none() && fresh != 0) {
                return false;
            }
        }
        self.entries.retain(|v| v.window.is_none() || v.source != entry.source);
        if let Some((i, _)) = self.entries.iter().enumerate().filter(|(_, v)| v.window.is_some()).nth(47) {
            self.entries.remove(i);
        }
        entry.window = Some(w);
        entry.message = "有新消息，点击查看".into();
        self.entries.push(entry);
        self.recalc();
        true
    }
    fn install(&mut self, report: Result<Vec<Entry>, Access>, cfg: &Value) -> bool {
        let before = self.access;
        let success = report.is_ok();
        let mut next = match report {
            Ok(result) => {
                self.access = Access::Allowed;
                result
            }
            Err(reason) => {
                self.access = reason;
                Vec::new()
            }
        };
        next.extend(self.entries.iter().filter(|v| v.schedule.is_some()).cloned());
        next.retain(|v| v.stamp.day == self.day && !v.cleared(cfg));
        if success {
            let keys: HashSet<_> = next.iter().map(Entry::key).collect();
            self.history.retain(|key| keys.contains(key));
        }
        for item in &mut next {
            item.done = self.history.contains(&item.key());
            if self.open && !item.done {
                item.recover_chat(&self.entries);
            }
            if !self.open && item.schedule.is_none() {
                item.title = String::new();
                item.exact_title = false;
                item.message = String::new();
            }
        }
        for e in self.entries.iter().filter(|e| e.window.is_some()) {
            if !next.iter().any(|v| {
                v.source == e.source
                    && v.window.is_none()
                    && notice::qige_arrival(e.stamp.utc, v.stamp.utc, 1, 1) != 0
            }) {
                next.push(e.clone());
            }
        }
        next.sort_unstable_by_key(|v| std::cmp::Reverse(v.stamp.utc));
        if self.entries == next {
            return before != self.access;
        }
        self.entries = next;
        self.recalc();
        true
    }
    fn read(&mut self, dir: &Path, predicate: impl Fn(&Entry) -> bool) -> bool {
        let mut dirty = false;
        let mut changed = false;
        for e in &mut self.entries {
            if !e.done && predicate(e) {
                e.done = true;
                if e.window.is_none() {
                    dirty |= self.history.insert(e.key());
                }
                changed = true;
            }
        }
        if dirty && !self.save(dir) {
            self.status = "已标为已读，暂时无法保存到磁盘。";
        }
        if changed {
            self.recalc();
        }
        changed
    }
}

impl App {
    pub(super) fn inbox_calendar(&mut self, items: impl Iterator<Item = (u32, i64, i32, String, String)>) {
        let state = &mut self.inbox;
        state.remember(self.store.directory());
        let today = day(&time());
        state.rollover(today);
        state.entries.retain(|v| v.schedule.is_none());
        for (id, utc, date, title, message) in items {
            let Some(stamp) = Stamp::from_utc(utc - UTC_EPOCH) else { continue };
            if stamp.day != today {
                continue;
            }
            let item = Entry {
                stamp,
                schedule: Some(date),
                id,
                app_id: String::new(),
                source: "日程提醒".into(),
                title,
                exact_title: false,
                message,
                window: None,
                chat: None,
                done: state.history.contains(&(CALENDAR_KEY | id as u64, stamp.utc)),
            };
            if !item.cleared(self.root.cfg()) {
                state.entries.push(item);
            }
        }
        state.recalc();
        self.redraw_inbox();
    }
    fn redraw_inbox(&mut self) {
        if self.expanded && visible(self.windows[ISLAND]) {
            self.arrange_island();
        }
        for i in [INBOX, ISLAND, DOCK, BAR] {
            if visible(self.windows[i]) {
                redraw(self.windows[i]);
            }
        }
    }
    fn muted(&self) -> bool {
        self.root.cfg().flag("DisableMessageReminders") || self.inbox.quiet
    }
    pub(super) fn unread(&self) -> usize {
        if self.inbox.entries.is_empty() || self.muted() {
            return 0;
        }
        let mut notices = self.inbox.entries.iter().filter(|e| self.inbox.unseen(e)).peekable();
        if notices.peek().is_none() {
            return 0;
        }
        if !self.on_bar() || self.tasks.is_empty() {
            return notices.count();
        }
        let targets: Vec<_> = self.tasks.iter().map(|t| (&t.path, known(basename(&t.path)))).collect();
        notices.filter(|v| !targets.iter().any(|(path, alias)| v.matches_alias(path, *alias))).count()
    }
    pub(super) fn task_unread(&self, index: usize) -> bool {
        if self.inbox.entries.is_empty() || self.muted() {
            return false;
        }
        let Some(task) = self.tasks.get(index) else { return false };
        let alias = known(basename(&task.path));
        self.inbox.entries.iter().any(|v| !v.done && v.matches_alias(&task.path, alias))
    }
    pub(super) fn inbox_flash(&mut self, hwnd: H) {
        if self.testing
            || self.root.cfg().flag("DisableMessageReminders")
                && self.root.cfg().flag("HideIsland")
                && !visible(self.windows[INBOX])
        {
            return;
        }
        let Some(window) = Window::resolve(hwnd) else {
            return;
        };
        let Some(now) = Stamp::now() else {
            return;
        };
        if self.inbox.flash(window, now, self.root.cfg()) {
            self.redraw_inbox();
        }
    }
    pub(super) fn inbox_activate(&mut self, hwnd: H) {
        if self.testing || self.inbox.entries.iter().all(|v| v.done) {
            return;
        }
        let Some(task) = self.tasks.iter().find(|t| t.windows.contains(&hwnd)) else { return };
        if self.inbox.chat_opening() {
            return;
        }
        if self.inbox.read(self.store.directory(), |e| e.chat.is_none() && e.matches(&task.path)) {
            self.redraw_inbox();
        }
    }
    pub(super) fn inbox_tick(&mut self) {
        if self.testing {
            return;
        }
        let inline = self.island_open_body() && visible(self.windows[ISLAND]);
        let open = visible(self.windows[INBOX]) || inline;
        let enabled =
            open || !self.root.cfg().flag("HideIsland") || !self.root.cfg().flag("DisableMessageReminders");
        let state = &mut self.inbox;
        if open != state.open {
            state.open = open;
            state.status = "";
            state.force = true;
            if !open {
                state.collapse_chats();
                for item in &mut state.entries {
                    if item.schedule.is_some() {
                        continue;
                    }
                    item.title = String::new();
                    item.exact_title = false;
                    if item.window.is_none() {
                        item.message = String::new();
                    }
                }
            }
        }
        let mut dirty = false;
        if let Some(status) = state.request.as_ref().and_then(listener::Permission::poll) {
            state.request = None;
            state.access = status;
            dirty = true;
            state.force = true;
        }
        if state.job.as_ref().is_some_and(|t| t.is_finished()) {
            let result = state.job.take().unwrap().join().unwrap_or(Err(Access::Failed));
            if enabled && state.request.is_none() {
                dirty |= state.install(result, self.root.cfg());
            }
        }
        if !enabled {
            if state.entries.iter().any(|v| v.schedule.is_none()) {
                state.entries.retain(|v| v.schedule.is_some());
                state.recalc();
                self.redraw_inbox();
            }
            self.prompt_tick();
            return;
        }
        if self.tick % 5 == 0 {
            let quiet = unsafe { notice::qige_quiet(GetForegroundWindow()) == 1 };
            if quiet != state.quiet {
                state.quiet = quiet;
                dirty = true;
            }
            dirty |= state.rollover(day(&time()));
        }
        if state.day != 0
            && state.request.is_none()
            && state.job.is_none()
            && (state.force || state.next.is_none_or(|v| Instant::now() >= v))
        {
            state.remember(self.store.directory());
            let today = state.day;
            state.force = false;
            let gap = if open || matches!(state.access, Access::Allowed | Access::Checking) { 6 } else { 60 };
            state.next = Some(Instant::now() + Duration::from_secs(gap));
            state.job = thread::Builder::new()
                .name("notification-poll".into())
                .spawn(move || listener::snapshot(open, today))
                .ok();
            if state.job.is_none() {
                state.access = Access::Failed;
                dirty = true;
            }
        }
        dirty |= self.chat_tick();
        self.prompt_tick();
        if dirty {
            self.redraw_inbox();
        }
    }
    pub(super) fn inbox_scroll(&mut self, step: i32) {
        let state = &mut self.inbox;
        state.offset = state
            .offset
            .saturating_add_signed(step as isize)
            .min(state.selected().count().saturating_sub(PAGE));
        redraw(self.windows[INBOX]);
    }
    fn open_notice(&mut self, e: &Entry) -> bool {
        if let Some(day) = e.schedule {
            self.action(INBOX, A::Widget(2));
            self.widget_target(day);
            return true;
        }
        if self.testing {
            return false;
        }
        // A recycled HWND must not activate a different process.
        let handle = if let Some(w) = &e.window {
            Window::resolve(w.hwnd).filter(|cur| cur == w).map(|w| w.hwnd)
        } else {
            self.tasks
                .iter()
                .filter(|task| e.matches(&task.path))
                .flat_map(|t| t.windows.iter())
                .find_map(|&hwnd| Window::resolve(hwnd).filter(|w| e.matches(&w.path)).map(|w| w.hwnd))
        };
        if let Some(hwnd) = handle {
            unsafe {
                if IsWindow(hwnd) != 0 {
                    if IsIconic(hwnd) != 0 {
                        ShowWindow(hwnd, 9);
                    }
                    return GetForegroundWindow() == hwnd || SetForegroundWindow(hwnd) != 0;
                }
            }
        }
        if registered(&e.app_id) {
            self.worker.launch(format!("shell:AppsFolder\\{}", e.app_id));
            return true;
        }
        false
    }
    pub(super) fn inbox_action(&mut self, id: usize) {
        let kind = id & ACTION_MASK;
        if kind == prompts::OPEN || kind == prompts::CLEAR_ALL || kind >= prompts::FILTER {
            self.inbox.status = "";
            self.prompt_action(id);
            return;
        }
        if kind >= CATEGORY && id & !ACTION_MASK != self.inbox.generation {
            return;
        }
        self.inbox.status = "";
        match kind {
            ALL => {
                self.inbox.filter = None;
                self.inbox.offset = 0;
            }
            CLEAR => {
                let filter = self.inbox.filter.clone();
                self.inbox.read(self.store.directory(), |e| filter.as_ref().is_none_or(|k| *k == e.source));
            }
            REFRESH => {
                self.inbox.force = true;
                if !self.inbox.chat_opening() {
                    self.inbox.collapse_chats();
                }
            }
            PROMPT
                if !self.testing
                    && self.inbox.request.is_none()
                    && self.inbox.access == Access::Unspecified =>
            {
                self.inbox.request = listener::Permission::start();
                self.inbox.access =
                    if self.inbox.request.is_some() { Access::Requesting } else { Access::Unavailable };
            }
            SYSTEM if !self.testing => self.worker.launch("ms-settings:privacy-notifications".to_owned()),
            UPDATE if self.updates.available() || self.updates.percent().is_some() => {
                hide(self.windows[INBOX]);
                self.action(INBOX, A::Page(6));
            }
            PREVIOUS => self.inbox_scroll(-(PAGE as i32)),
            NEXT => self.inbox_scroll(PAGE as i32),
            CATEGORY..ROW => {
                if let Some(s) = self.inbox.categories.get(kind - CATEGORY) {
                    self.inbox.filter = Some(s.clone());
                    self.inbox.offset = 0;
                }
            }
            ROW.. => {
                let Some(e) = self.inbox.entries.get((kind - ROW) / 2).cloned() else { return };
                if kind % 2 == 0 && self.begin_chat(&e) {
                    self.redraw_inbox();
                    return;
                }
                if kind % 2 == 0 && !self.open_notice(&e) {
                    self.inbox.status = "暂时无法打开应用，可点击右侧对勾标为已读。";
                } else {
                    self.inbox.read(self.store.directory(), |v| v == &e);
                    if kind % 2 == 0 {
                        hide(self.windows[INBOX]);
                    }
                }
            }
            _ => {}
        }
        self.redraw_inbox();
    }
    // Island.xaml rhythm: 14/13 px heading/body, 14 px hover corners and
    // one-pixel inset dividers on midnight blue, with mint selection state.
    pub(super) fn inbox_view(&mut self, c: &Canvas, hits: &mut Hits) {
        if self.inbox.seen_page() && visible(self.windows[ISLAND]) {
            redraw(self.windows[ISLAND]);
        }
        const TEXT: u32 = 0xf9fafc;
        const SIGNAL: u32 = 0x84e9c2;
        const MUTED: u32 = 0xbecadc;
        const INSET: u32 = 0x1f2d40;
        const SELECT: u32 = 0x284648;
        let state = &self.inbox;
        let hot = self.hover[INBOX];
        let count = state.selected().count();
        let button = |hits: &mut Hits, r: Rect, id: usize, label: &str, selected: bool| {
            let action = A::Inbox(id);
            c.fill(
                r,
                12,
                if selected {
                    SELECT
                } else if hot == action {
                    0x34465d
                } else {
                    INSET
                },
            );
            c.center(r, label, 13, if selected { SIGNAL } else { TEXT });
            hits.push((r, action));
        };
        c.fill(rect(0, 0, c.w + 1, c.h + 1), 0, 0x101b2c);
        c.glyph(rect(20, 14, 28, 36), 0xe7f4, 18, SIGNAL);
        c.bold(rect(55, 14, 102, 36), "通知中心", 19, TEXT);
        let badge = rect(145, 21, 45, 22);
        c.fill(badge, 11, SELECT);
        c.center(badge, &count.to_string(), 12, SIGNAL);
        button(hits, rect(272, 17, 68, 31), REFRESH, "刷新", false);
        if count > 0 {
            button(hits, rect(347, 17, 84, 31), CLEAR, "一键清除", false);
        } else {
            c.center(rect(347, 17, 84, 31), "一键清除", 13, 0x77879f);
        }
        let close = rect(440, 16, 32, 32);
        if hot == A::Close {
            c.fill(close, 16, INSET);
        }
        c.glyph(close, 0xe711, 14, TEXT);
        hits.push((close, A::Close));
        button(hits, rect(20, 62, 66, 31), ALL, "全部", state.filter.is_none());
        let selected =
            state.filter.as_ref().and_then(|s| state.categories.iter().position(|v| v == s)).unwrap_or(0);
        let many = state.categories.len() > 4;
        let capacity = if many { 3 } else { 4 };
        let start = selected.saturating_sub(1).min(state.categories.len().saturating_sub(capacity));
        for (j, source) in state.categories.iter().skip(start).take(capacity).enumerate() {
            let r = rect(93 + j as i32 * 96, 62, 90, 31);
            button(
                hits,
                r,
                state.generation + CATEGORY + start + j,
                source,
                state.filter.as_ref() == Some(source),
            );
        }
        if many {
            let next = if selected + 1 < state.categories.len() { selected + 1 } else { 0 };
            button(hits, rect(387, 62, 82, 31), state.generation + CATEGORY + next, "下一来源", false);
        }
        let note = if !state.status.is_empty() {
            state.status
        } else if state.quiet {
            "当前处于免打扰状态"
        } else if self.root.cfg().flag("DisableMessageReminders") {
            "消息提醒已关闭"
        } else {
            "今日通知"
        };
        if self.updates.available() && state.status.is_empty() {
            let r = rect(20, 98, 450, 29);
            c.fill(r, 10, SELECT);
            c.glyph(rect(24, 98, 26, 29), 0xe895, 14, SIGNAL);
            c.text(rect(53, 98, 315, 29), &self.updates.note(), 12, SIGNAL);
            c.center(rect(371, 98, 96, 29), "查看更新  ›", 13, TEXT);
            hits.push((r, A::Inbox(UPDATE)));
        } else {
            c.text(rect(23, 99, 436, 28), note, 12, MUTED);
        }
        c.fill(rect(17, 132, 456, 390), 16, INSET);
        if count == 0 {
            c.glyph(rect(175, 250, 140, 54), 0xe7f4, 32, 0x7393af);
            c.center(rect(32, 310, 426, 34), "暂无未读通知", 16, TEXT);
            c.center(rect(32, 345, 426, 28), "新消息会在这里显示", 13, MUTED);
        }
        for (j, (index, entry)) in state.selected().skip(state.offset).take(PAGE).enumerate() {
            let row = rect(20, 134 + j as i32 * 64, 444, 63);
            let id = state.generation + ROW + 2 * index;
            let check = rect(428, row.y + 15, 32, 32);
            hits.push((row, A::Inbox(id)));
            hits.push((check, A::Inbox(id + 1)));
            if hot == A::Inbox(id) {
                c.fill(row, 14, 0x2b3e55);
            }
            if j > 0 {
                c.fill(rect(76, row.y - 1, 375, 1), 0, 0x354457);
            }
            let art = rect(32, row.y + 13, 36, 36);
            let icon = entry
                .window
                .as_ref()
                .map(|w| w.path.as_str())
                .or_else(|| self.tasks.iter().find(|t| entry.matches(&t.path)).map(|t| t.path.as_str()));
            let image = if self.testing { 0 } else { icon.map(|path| self.worker.icon(path)).unwrap_or(0) };
            if image != 0 {
                c.icon(art, image);
            } else {
                c.fill(art, 11, SELECT);
                c.center(art, &entry.source.chars().take(1).collect::<String>(), 16, SIGNAL);
            }
            let (title, body) = entry.summary();
            c.bold(rect(80, row.y + 9, 277, 23), title, 14, TEXT);
            c.text(rect(80, row.y + 32, 341, 21), &body, 13, MUTED);
            let min = entry.stamp.minute;
            c.text(rect(368, row.y + 9, 54, 22), &format!("{:02}:{:02}", min / 60, min % 60), 12, MUTED);
            if hot == A::Inbox(id + 1) {
                c.fill(check, 16, SELECT);
            }
            c.glyph(check, 0xe73e, 14, SIGNAL);
        }
        if count > PAGE {
            let h = (370 * PAGE / count).max(17);
            let y = 142 + state.offset * (370 - h) / (count - PAGE);
            c.fill(rect(465, y as i32, 4, h as i32), 2, 0x697e98);
        }
        let status = match state.access {
            Access::Allowed => "清除只影响启格，Windows 通知仍会保留。",
            Access::Checking => "正在检查 Windows 通知权限…",
            Access::Requesting => "等待 Windows 通知权限确认…",
            Access::Unspecified => "授权后可查看 Windows 通知详情。",
            Access::Denied => "Windows 通知权限已关闭。",
            Access::Unavailable => "当前无法读取 Windows 通知，仍可接收任务栏提醒。",
            Access::Failed => "读取失败，稍后将自动重试。",
        };
        c.text(rect(22, 525, 348, 34), status, 12, MUTED);
        match state.access {
            Access::Unspecified => button(hits, rect(372, 528, 96, 28), PROMPT, "授权", true),
            Access::Denied => button(hits, rect(372, 528, 96, 28), SYSTEM, "系统设置", false),
            _ => {}
        }
        c.fill(rect(20, 562, 450, 1), 0, 0x2d3d52);
        c.text(rect(23, 566, 214, 32), "点击对勾标为已读", 12, MUTED);
        if count > PAGE {
            if state.offset > 0 {
                button(hits, rect(272, 568, 76, 28), PREVIOUS, "上一页", false);
            }
            if state.offset + PAGE < count {
                button(hits, rect(359, 568, 110, 28), NEXT, "下一页", false);
            }
        }
    }

    #[cfg(native_test)]
    pub(super) fn inbox_check(&mut self) {
        assert!(self.testing);
        listener::check();
        let original = std::mem::take(&mut self.inbox);
        let saved_tasks = std::mem::take(&mut self.tasks);
        let root = self.root.clone();
        self.root.options().set("ShowTopBar", true);
        self.root.options().set("TopBarRunningApps", true);
        self.root.options().set("DisableMessageReminders", false);
        let now = Stamp::now().unwrap();
        let at = |delta: i64| Stamp { utc: now.utc + delta * 10_000_000, ..now };
        let exe = r"C:\Qige-Test\Weixin.exe";
        let mock = Window { hwnd: 100, pid: 124, birth: 23, path: exe.to_owned() };
        prompts::check(&mock, now);
        let task = Task { path: exe.to_owned(), windows: vec![mock.hwnd] };
        self.tasks.push(task);
        self.inbox.rollover(now.day);
        assert!(self.inbox.flash(mock.clone(), now, self.root.cfg()));
        assert!(!self.inbox.flash(mock.clone(), at(3), self.root.cfg()));
        assert!(self.inbox.flash(mock.clone(), at(4), self.root.cfg()));
        assert!(self.task_unread(0));
        assert_eq!(self.unread(), 0);
        self.inbox.quiet = true;
        assert!(!self.task_unread(0));
        self.inbox.quiet = false;
        assert!(Entry::toast(1, now, "Google Chrome", "Chrome.Profiles").is_none());
        assert!(Entry::toast(2, now, "启格", "qige").is_none());
        assert!(!registered("a/b"));
        assert!(registered("Vendor.App_xyz!App"));
        let mut sample = Entry::toast(3, at(1), "微信", "WeChat").unwrap();
        sample.title = "今日行程".into();
        sample.message = "明天 10 点确认设计稿，记得检查浏览器兼容性。".into();
        let mut other = Entry::toast(4, at(2), "Teams", "Teams").unwrap();
        other.message = "明天的项目会议已调整为上午 9 点。".into();
        let report = vec![sample, other];
        self.inbox.open = true;
        self.inbox.install(Ok(report.clone()), self.root.cfg());
        assert_eq!(self.inbox.entries.len(), 2);
        assert_eq!(self.unread(), 1);
        self.action(INBOX, A::Inbox(0));
        let images = self.store.directory().parent().unwrap().to_owned();
        super::check::capture(self, &images, INBOX, "inbox");
        self.cards_check(&images);
        let id = self.inbox.generation + CATEGORY;
        assert!(self.hits[INBOX].iter().any(|(_, a)| *a == A::Inbox(id)));
        self.inbox_action(id);
        assert_eq!(self.inbox.selected().count(), 1);
        self.inbox_action(CLEAR);
        assert_eq!(self.inbox.selected().count(), 1);
        self.inbox_action(id);
        assert!(self.inbox.filter.is_none(), "a stale snapshot must never reassign a category");
        let mut reloaded = Inbox::default();
        reloaded.rollover(now.day);
        reloaded.remember(self.store.directory());
        reloaded.install(Ok(report.clone()), self.root.cfg());
        assert_eq!(reloaded.selected().count(), 1);
        let raw = fs::read_to_string(self.store.directory().join("island-read.txt")).unwrap();
        assert!(raw.bytes().all(|c| c.is_ascii_digit() || matches!(c, b'/' | b'\n')));
        self.inbox_action(CLEAR);
        self.inbox.install(Ok(report), self.root.cfg());
        assert_eq!(self.unread(), 0);
        assert!(!self.task_unread(0));
        let many = (1..22).map(|i| Entry::toast(100 + i, at(i as i64), "Teams", "Teams").unwrap()).collect();
        self.inbox.install(Ok(many), self.root.cfg());
        self.inbox_scroll(999);
        assert_eq!(self.inbox.offset, 21 - PAGE);
        self.inbox_scroll(-999);
        assert_eq!(self.inbox.offset, 0);
        self.inbox.install(Err(Access::Unspecified), self.root.cfg());
        self.inbox_action(PROMPT);
        assert!(self.inbox.request.is_none());
        self.inbox.install(Err(Access::Denied), self.root.cfg());
        assert_eq!(self.inbox.access, Access::Denied);
        wechat::check(self, &mock, now);
        self.inbox.flash(mock, at(29), self.root.cfg());
        assert!(self.task_unread(0));
        self.inbox.rollover(now.day + 1);
        assert!(self.inbox.entries.is_empty());
        hide(self.windows[INBOX]);
        self.root = root;
        self.tasks = saved_tasks;
        self.inbox = original;
    }
}
