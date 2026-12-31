//! Optional island music card. Activating the card only subscribes to the
//! chosen Windows transport session. Launch and transport require a click.
use super::*;
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc,
    },
    thread,
    time::Duration,
};
#[path = "media_session.rs"]
mod session;

const TARGET: &str = "IslandMusicTarget";
const WINDOWS: &str = "mswindowsmusic:";
const APPS: &str = "shell:AppsFolder\\";
const SHOW: usize = 1;
const PREVIOUS: usize = 2;
const PLAY: usize = 3;
const NEXT: usize = 4;
const SELECT: usize = 5;
const BROWSE: usize = 6;
const UNAVAILABLE: &str = "暂时无法读取 Windows 媒体控件。";
const NOT_FOUND: &str = "未找到播放器，请在灵动岛设置中重新选择。";
const REJECTED: &str = "播放器未接受操作，请重试。";

fn packaged(path: &str) -> Option<&str> {
    if !path.get(..APPS.len())?.eq_ignore_ascii_case(APPS) {
        return None;
    }
    let id = &path[APPS.len()..];
    (id.len() <= 512 && id.contains('!') && id.chars().all(|c| c.is_alphanumeric() || "_.-!".contains(c)))
        .then_some(id)
}
fn local(path: &str, extension: &str) -> bool {
    let b = path.as_bytes();
    b.len() > 3
        && b[0].is_ascii_alphabetic()
        && b[1] == b':'
        && matches!(b[2], b'\\' | b'/')
        && !path[2..].contains(['\0', '"', ':', '\r', '\n'])
        && Path::new(path).is_absolute()
        && Path::new(path).extension().is_some_and(|s| s.eq_ignore_ascii_case(extension))
}
fn player_target(path: &str) -> bool {
    packaged(path).is_some() || local(path, "exe") || local(path, "lnk")
}
fn player_key(target: &str) -> String {
    if target.trim().is_empty() {
        return "cloudmusic".into();
    }
    if target == WINDOWS {
        return target.into();
    }
    if let Some(id) = packaged(target) {
        return id.into();
    }
    Path::new(target).file_stem().and_then(|s| s.to_str()).unwrap_or_default().to_owned()
}
fn matches_player(key: &str, id: &str) -> bool {
    if key.is_empty() || id.is_empty() {
        return false;
    }
    if id.eq_ignore_ascii_case(key) {
        return true;
    }
    let source = id.to_ascii_lowercase();
    if key == WINDOWS {
        return source.starts_with("microsoft.zunemusic_8wekyb3d8bbwe!")
            || source.starts_with("microsoft.windowsmediaplayer_8wekyb3d8bbwe!");
    }
    let leaf = source.rsplit(['\\', '/']).next().unwrap_or_default();
    let leaf = leaf.strip_suffix(".exe").unwrap_or(leaf);
    if leaf.eq_ignore_ascii_case(key)
        || leaf.rsplit_once('!').is_some_and(|(_, tail)| tail.eq_ignore_ascii_case(key))
    {
        return true;
    }
    key.eq_ignore_ascii_case("cloudmusic")
        && (matches!(
            leaf,
            "netease.cloudmusic"
                | "com.netease.cloudmusic"
                | "neteasemusic"
                | "neteasecloudmusic"
                | "网易云音乐"
        ) || leaf.starts_with("netease.cloudmusic_"))
}
fn display(target: &str) -> String {
    if target.is_empty() {
        "网易云音乐（默认）".into()
    } else if target == WINDOWS {
        "Windows 音乐".into()
    } else {
        player_key(target)
    }
}
fn netease(item: &Value) -> bool {
    let path = item.text("Target");
    item.text("Name") == "网易云音乐" || matches_player("cloudmusic", &player_key(path))
}
fn options(apps: &[Value], target: &str) -> Vec<(String, String)> {
    let mut list = vec![(String::new(), display("")), (WINDOWS.to_string(), display(WINDOWS))];
    let mut known = HashSet::new();
    for item in apps {
        let name = item.text("Name");
        let path = item.text("Target");
        if !player_target(path) {
            continue;
        }
        let name = if name.is_empty() { player_key(path) } else { name.into() };
        let haystack = format!("{name} {}", player_key(path)).to_ascii_lowercase();
        let selected = path.eq_ignore_ascii_case(target);
        if !selected
            && (netease(item)
                || ![
                    "音乐",
                    "酷狗",
                    "酷我",
                    "qqmusic",
                    "musicfree",
                    "spotify",
                    "aimp",
                    "foobar2000",
                    "apple music",
                    "cloudmusic",
                ]
                .iter()
                .any(|k| haystack.contains(k)))
        {
            continue;
        }
        if known.insert(path.to_ascii_lowercase()) {
            list.push((path.to_owned(), name));
        }
    }
    if !target.is_empty()
        && target != WINDOWS
        && player_target(target)
        && !known.contains(&target.to_ascii_lowercase())
    {
        list.push((target.into(), display(target)));
    }
    list
}
extern "system" {
    fn RegGetValueW(
        key: H,
        sub: *const u16,
        name: *const u16,
        flags: u32,
        kind: *mut u32,
        data: *mut u32,
        n: *mut u32,
    ) -> i32;
}
fn registered() -> Option<String> {
    let key = wide(r"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\cloudmusic.exe");
    for hive in [-2147483647, -2147483646] {
        for view in [0x10000, 0x20000] {
            let mut data = vec![0u16; 32768];
            let mut len = 65536;
            if unsafe {
                RegGetValueW(
                    hive,
                    key.as_ptr(),
                    std::ptr::null(),
                    view | 6,
                    std::ptr::null_mut(),
                    data.as_mut_ptr().cast(),
                    &mut len,
                )
            } == 0
            {
                let path = string(&data).trim().trim_matches('"').to_string();
                if local(&path, "exe")
                    && player_key(&path).eq_ignore_ascii_case("cloudmusic")
                    && Path::new(&path).is_file()
                {
                    return Some(path);
                }
            }
        }
    }
    None
}
fn resolved_link(path: &str) -> Option<String> {
    if !local(path, "lnk") {
        return None;
    }
    let mut data = vec![0u16; 69632];
    if unsafe { crate::shortcut::qige_shortcut_read(wide(path).as_ptr(), data.as_mut_ptr(), 69632) } != 1
        || data[0] == 0
    {
        return None;
    }
    let target = string(&data);
    local(&target, "exe").then_some(target)
}
// Only resolve a player after an explicit launch gesture. A shortcut may
// contribute its executable, but cannot inject arguments or a script target.
fn resolve(target: String, defaults: Vec<String>) -> Option<String> {
    if target == WINDOWS {
        return Some(target);
    }
    let com = unsafe { CoInitializeEx(0, 2) >= 0 };
    let executable = |path: String| {
        if packaged(&path).is_some() {
            return Some(path);
        }
        let path = if local(&path, "exe") { path } else { resolved_link(&path)? };
        Path::new(&path).is_file().then_some(path)
    };
    let result = if target.is_empty() {
        defaults.into_iter().find_map(executable).or_else(registered)
    } else {
        executable(target)
    };
    if com {
        unsafe {
            CoUninitialize();
        }
    }
    result
}

#[derive(Clone, Copy, Default, PartialEq)]
struct Buttons {
    previous: bool,
    next: bool,
    pause: bool,
    play: bool,
    toggle: bool,
}
impl Buttons {
    // IGlobalSystemMediaTransportControlsSession methods from Windows.Media.winmd.
    fn slot(self, id: usize, playing: bool) -> Option<usize> {
        match id {
            PREVIOUS if self.previous => Some(17),
            NEXT if self.next => Some(16),
            PLAY if playing && self.pause => Some(11),
            PLAY if !playing && self.play => Some(10),
            PLAY if self.toggle => Some(20),
            _ => None,
        }
    }
}
#[derive(Default)]
struct Track {
    source: String,
    title: String,
    artist: String,
    playing: bool,
    buttons: Buttons,
    picture: Option<Arc<Picture>>,
}
impl Track {
    fn same(&self, other: &Self) -> bool {
        self.source == other.source
            && self.title == other.title
            && self.artist == other.artist
            && self.playing == other.playing
            && self.buttons == other.buttons
            && match (&self.picture, &other.picture) {
                (Some(a), Some(b)) => Arc::ptr_eq(a, b),
                (None, None) => true,
                _ => false,
            }
    }
}
struct Command {
    id: usize,
    playing: bool,
    source: String,
}
struct Reply {
    track: Result<Option<Track>, ()>,
    accepted: Option<bool>,
}
struct Watch {
    cancel: Arc<AtomicBool>,
    commands: mpsc::SyncSender<Command>,
    rx: mpsc::Receiver<Reply>,
}
impl Watch {
    fn start(target: String) -> Self {
        let cancel = Arc::new(AtomicBool::new(false));
        let stop = cancel.clone();
        let (commands, channel) = mpsc::sync_channel(1);
        let (tx, rx) = mpsc::sync_channel(1);
        thread::spawn(move || session::watch(target, stop, channel, tx));
        Self { cancel, commands, rx }
    }
}
impl Drop for Watch {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Release);
    }
}
#[derive(Default)]
pub(super) struct Media {
    open: bool,
    target: String,
    watch: Option<Watch>,
    track: Option<Track>,
    pending: bool,
    launch: Option<mpsc::Receiver<Option<String>>>,
    message: Option<(&'static str, Instant)>,
    unavailable: bool,
}
impl Media {
    fn note(&mut self, text: &'static str) {
        self.message = Some((text, Instant::now() + Duration::from_secs(4)));
    }
    fn update(&mut self, reply: Reply) -> bool {
        let unavailable = reply.track.is_err();
        let next = reply.track.ok().flatten();
        let same = match (&self.track, &next) {
            (Some(a), Some(b)) => a.same(b),
            (None, None) => true,
            _ => false,
        };
        let dirty = !same || self.unavailable != unavailable || reply.accepted.is_some();
        self.unavailable = unavailable;
        self.track = next;
        if let Some(accepted) = reply.accepted {
            self.pending = false;
            if !accepted {
                self.note(REJECTED);
            }
        }
        dirty
    }
    fn command(&mut self, id: usize) {
        if self.pending {
            return;
        }
        let (Some(watch), Some(track)) = (&self.watch, &self.track) else {
            return;
        };
        if track.buttons.slot(id, track.playing).is_none() {
            return;
        }
        let command = Command { id, playing: track.playing, source: track.source.clone() };
        if watch.commands.try_send(command).is_ok() {
            self.pending = true;
            self.message = None;
        }
    }
}

impl App {
    pub(super) fn media_height(&self) -> i32 {
        if self.media.open {
            88
        } else {
            0
        }
    }
    pub(super) fn media_tick(&mut self) {
        if self.testing || !self.media.open {
            return;
        }
        let cfg = self.root.cfg();
        if cfg.text(TARGET) != self.media.target {
            self.media = Media::default();
            self.layout();
            return;
        }
        let m = &mut self.media;
        let mut dirty = false;
        if let Some(rx) = &m.launch {
            let result = match rx.try_recv() {
                Ok(path) => Some(path),
                Err(mpsc::TryRecvError::Disconnected) => Some(None),
                _ => None,
            };
            if let Some(path) = result {
                m.launch = None;
                if let Some(path) = path {
                    self.worker.launch(path);
                } else {
                    m.note(NOT_FOUND);
                }
                dirty = true;
            }
        }
        if !self.expanded || cfg.flag("HideIsland") || !visible(self.windows[ISLAND]) {
            m.watch = None;
            m.track = None;
            m.pending = false;
            m.unavailable = false;
            return;
        }
        if m.message.is_some_and(|(_, end)| Instant::now() >= end) {
            m.message = None;
            dirty = true;
        }
        if m.watch.is_none() && !m.unavailable {
            m.watch = Some(Watch::start(m.target.clone()));
            dirty = true;
        }
        while let Some(w) = &m.watch {
            match w.rx.try_recv() {
                Ok(reply) => dirty |= m.update(reply),
                Err(mpsc::TryRecvError::Empty) => break,
                Err(mpsc::TryRecvError::Disconnected) => {
                    m.watch = None;
                    m.pending = false;
                    m.unavailable = true;
                    m.track = None;
                    dirty = true;
                }
            }
        }
        if dirty {
            redraw(self.windows[ISLAND]);
        }
    }
    pub(super) fn media_action(&mut self, id: usize) {
        let target = self.root.cfg().text(TARGET);
        match id {
            0 => {
                self.media = if self.media.open {
                    Media::default()
                } else {
                    Media { open: true, target: target.into(), ..Default::default() }
                };
                self.layout();
                self.media_tick();
            }
            SELECT | BROWSE if !self.testing => {
                let owner = self.windows[PREFS];
                let result = if id == BROWSE {
                    select_player(owner).filter(|s| player_target(s))
                } else {
                    let choices = options(self.root.apps(), target);
                    let items = choices
                        .iter()
                        .enumerate()
                        .map(|(i, (id, label))| {
                            let mark = if id.eq_ignore_ascii_case(target) { "✓  " } else { "" };
                            (i as u32 + 1, format!("{mark}{label}"))
                        })
                        .collect::<Vec<_>>();
                    menu(owner, &items)
                        .checked_sub(1)
                        .and_then(|i| choices.get(i as usize).map(|v| v.0.clone()))
                };
                if let Some(path) = result {
                    if path != target {
                        self.root.options().set(TARGET, path);
                        self.media = Media::default();
                        self.layout();
                    }
                    redraw(owner);
                }
            }
            SHOW if !self.testing && self.expanded && self.media.open && self.media.launch.is_none() => {
                let target = target.to_owned();
                let defaults = if target.is_empty() {
                    self.root
                        .apps()
                        .iter()
                        .filter(|v| netease(v))
                        .map(|v| v.text("Target").to_owned())
                        .take(16)
                        .collect()
                } else {
                    Vec::new()
                };
                let (tx, rx) = mpsc::channel();
                self.media.message = None;
                self.media.launch = Some(rx);
                thread::spawn(move || {
                    let _ = tx.send(resolve(target, defaults));
                });
            }
            PREVIOUS | PLAY | NEXT if !self.testing && self.expanded && self.media.open => {
                self.media.command(id);
            }
            _ => return,
        }
        redraw(self.windows[ISLAND]);
    }

    pub(super) fn media_preferences(&self, c: &Canvas, hits: &mut Hits, y: i32) {
        let (card, stroke, text, muted, soft, accent) = if self.dark_mode() {
            (0x1c2839, 0x324157, 0xf2f6ff, 0xb5c5db, 0x263d59, 0x89bdff)
        } else {
            (0xffffff, 0xd4dfec, 0x182537, 0x536781, 0xe1ecff, 0x2361c3)
        };
        let target = self.root.cfg().text(TARGET);
        c.box_at(rect(217, y, 718, 72), 14, card, stroke);
        c.bold(rect(237, y + 10, 208, 26), "音乐播放器", 15, text);
        c.text(rect(237, y + 36, 210, 23), "在灵动岛展开音乐卡片", 13, muted);
        for (id, b) in [(SELECT, rect(451, y + 17, 333, 38)), (BROWSE, rect(788, y + 17, 128, 38))] {
            let a = A::Media(id);
            let hot = self.hover[PREFS] == a;
            c.box_at(b, 9, if hot { soft } else { card }, if hot { accent } else { stroke });
            if id == SELECT {
                c.glyph(rect(b.x + 8, b.y, 25, b.h()), 0xe8d6, 15, accent);
                c.text(rect(b.x + 40, b.y, b.w() - 74, b.h()), &display(target), 14, text);
                c.glyph(rect(b.right - 30, b.y, 23, b.h()), 0xe70d, 12, muted);
            } else {
                c.center(b, "选择程序", 14, text);
            }
            hits.push((b, a));
        }
    }
    pub(super) fn media_card(&self, c: &Canvas, hits: &mut Hits, slot: Rect) {
        if !self.media.open || slot.w() < 280 || slot.h() < 64 {
            return;
        }
        let m = &self.media;
        let r = rect(slot.x + 12, slot.y + 2, slot.w() - 24, slot.h() - 6);
        let hot = self.hover[ISLAND];
        c.fill(r, 16, 0x141d2b);
        let track = m.track.as_ref();
        let playing = track.is_some_and(|t| t.playing);
        let problem = m.message.map(|(s, _)| s).or(m.unavailable.then_some(UNAVAILABLE));
        let cy = r.y + if problem.is_some() { 31 } else { r.h() / 2 };
        let cover = rect(r.x + 12, cy - 22, 44, 44);
        if hot == A::Media(SHOW) {
            c.fill(cover.inset(-4), 12, 0x2c4056);
        }
        if let Some(art) = track.and_then(|t| t.picture.as_ref()) {
            c.picture(cover, art, 1);
        } else {
            c.box_at(cover, 22, 0x162335, 0x61728b);
            c.box_at(cover.inset(6), 16, 0x142035, 0x445269);
            c.fill(cover.inset(13), 9, 0x74e8cb);
            c.fill(cover.inset(20), 2, 0x293244);
        }
        if m.launch.is_none() {
            hits.push((cover.inset(-3), A::Media(SHOW)));
        }
        let name = if m.target.is_empty() { "网易云音乐".to_string() } else { display(&m.target) };
        let title = track.map(|t| t.title.as_str()).filter(|s| !s.is_empty()).unwrap_or(&name);
        let detail = if m.launch.is_some() {
            "正在打开播放器…"
        } else if m.pending {
            "正在请求播放器…"
        } else if let Some(t) = track {
            if !t.artist.is_empty() {
                &t.artist
            } else if playing {
                "正在播放"
            } else {
                "已连接播放器"
            }
        } else if hot == A::Media(SHOW) {
            "点击封面打开播放器"
        } else {
            "暂无曲目信息"
        };
        let x = cover.right + 10;
        let right = r.right - 121;
        c.bold(rect(x, cy - 23, right - x - 4, 23), title, 14, 0xf3f7ff);
        c.text(rect(x, cy, right - x - 4, 23), detail, 12, 0xb3c3dc);
        for (i, (id, glyph)) in
            [(PREVIOUS, 0xe892), (PLAY, if playing { 0xe769 } else { 0xe768 }), (NEXT, 0xe893)]
                .into_iter()
                .enumerate()
        {
            let b = rect(right + 37 * i as i32, cy - 17, 34, 34);
            let action = A::Media(id);
            let enabled = !m.pending && track.is_some_and(|t| t.buttons.slot(id, playing).is_some());
            let hover = enabled && hot == action;
            let fg = if id == PLAY {
                c.fill(
                    b,
                    17,
                    if !enabled {
                        0x253247
                    } else if hover {
                        0xd8e6fa
                    } else {
                        0xeff7ff
                    },
                );
                if enabled {
                    0x102337
                } else {
                    0x7c8da6
                }
            } else {
                if hover {
                    c.fill(b, 12, 0x253247);
                }
                if enabled {
                    0xe7efff
                } else {
                    0x687891
                }
            };
            c.glyph(b, glyph, 14, fg);
            if enabled {
                hits.push((b, action));
            }
        }
        if let Some(text) = problem {
            c.text(rect(r.x + 12, r.bottom - 26, r.w() - 24, 22), text, 12, 0xe9be95);
        }
    }
    #[cfg(native_test)]
    pub(super) fn media_check(&mut self) {
        assert!(self.testing);
        check();
        let was_expanded = self.expanded;
        let old = std::mem::take(&mut self.media);
        self.expanded = true;
        self.media_action(0);
        assert_eq!(self.media_height(), 88);
        self.paint(ISLAND);
        let has = |app: &App, id| app.hits[ISLAND].iter().any(|(_, a)| *a == A::Media(id));
        assert!(has(self, 0) && has(self, SHOW) && !has(self, NEXT));
        self.media.track = Some(Track {
            title: "示例曲目".into(),
            artist: "测试播放器".into(),
            playing: true,
            buttons: Buttons { previous: true, next: true, pause: true, ..Default::default() },
            ..Default::default()
        });
        self.paint(ISLAND);
        for id in [PREVIOUS, PLAY, NEXT] {
            assert!(has(self, id));
            self.media_action(id);
        }
        self.media_tick();
        assert!(self.media.watch.is_none() && !self.media.pending && self.media.launch.is_none());
        self.media_action(0);
        assert_eq!(self.media_height(), 0);
        self.media = old;
        self.expanded = was_expanded;
        self.layout();
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    assert_eq!(player_key(""), "cloudmusic");
    assert_eq!(player_key(r"shell:AppsFolder\Package!App"), "Package!App");
    for source in [
        r"C:\Music\CloudMusic.exe",
        "NETEASE.CloudMusic",
        "NetEaseMusic",
        "NetEase.CloudMusic_123!CloudMusic",
    ] {
        assert!(matches_player("cloudmusic", source));
    }
    assert!(matches_player(WINDOWS, "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
    assert!(!matches_player("spotify", "OtherSpotify.exe"));
    assert!(!matches_player("cloudmusic", "CloudMusic-Other.exe"));
    assert!(!matches_player("", "app"));
    for target in [
        "",
        "cmd.exe",
        r"C:\x\song.dll",
        r"C:\music.bat",
        r"C:\music.exe --flag",
        "shell:AppsFolder\\..\\Package!app",
        "https://example.test/music.exe",
        r"\\remote\app.exe",
    ] {
        assert!(!player_target(target));
    }
    let items = [
        Value::app("网易云音乐", r"C:\Music\cloudmusic.exe", ""),
        Value::app("Spotify", r"C:\Music\Spotify.exe", ""),
        Value::app("记事本", r"C:\Apps\notepad.exe", ""),
        Value::app("音乐脚本", r"C:\fake\音乐.cmd", ""),
    ];
    assert_eq!(options(&items, "").len(), 3);
    let buttons = Buttons { previous: true, toggle: true, play: true, ..Default::default() };
    assert_eq!(buttons.slot(PLAY, false), Some(10));
    assert_eq!(buttons.slot(PLAY, true), Some(20));
    assert_eq!(buttons.slot(PREVIOUS, true), Some(17));
    assert_eq!(buttons.slot(NEXT, true), None);
    let cancel = Arc::new(AtomicBool::new(false));
    let (commands, rx) = mpsc::sync_channel(1);
    let (_, replies) = mpsc::sync_channel(1);
    let mut media =
        Media { watch: Some(Watch { cancel: cancel.clone(), commands, rx: replies }), ..Default::default() };
    let sample = || Track { source: "test".into(), buttons, ..Default::default() };
    assert!(media.update(Reply { track: Ok(Some(sample())), accepted: None }));
    assert!(!media.update(Reply { track: Ok(Some(sample())), accepted: None }));
    media.command(NEXT);
    assert!(!media.pending);
    media.command(PLAY);
    media.command(PREVIOUS);
    assert!(media.pending);
    let request = rx.try_recv().unwrap();
    assert_eq!(request.source, "test");
    assert_eq!(request.id, PLAY);
    assert!(rx.try_recv().is_err());
    media.update(Reply { track: Ok(None), accepted: Some(false) });
    assert!(media.message.is_some() && !media.pending && media.track.is_none());
    drop(media);
    assert!(cancel.load(Ordering::Acquire));
}
