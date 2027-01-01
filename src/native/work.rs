//! Expensive Shell lookups and scans stay off the window thread.
use crate::{
    automation,
    data::Value,
    draw::{light_icon, TilePicture, TilePixels},
    icons,
    win::*,
    windows,
};
use std::{
    collections::{HashMap, HashSet, VecDeque},
    env, fs,
    os::windows::fs::MetadataExt,
    path::{Path, PathBuf},
    sync::{
        mpsc::{self, Receiver, Sender},
        Arc, Weak,
    },
    thread,
};

pub const READY: u32 = 0x8142;
pub struct Icon(pub H, bool, std::time::Instant);
struct CachedIcon {
    icon: Icon,
    target: Option<String>,
    used: u64,
}
pub struct Ticket {
    bytes: Weak<[u8]>,
}
struct Image {
    path: String,
    ticket: Arc<Ticket>,
    pending: bool,
    tile: Option<TilePicture>,
}
impl Drop for Icon {
    fn drop(&mut self) {
        unsafe {
            icons::qige_icon_release(self.0 as usize, 0);
        }
    }
}
pub enum ResultItem {
    Tiles(Vec<(Weak<Ticket>, Option<TilePixels>)>),
    Loaded(Arc<str>, Icon, Option<String>),
    Scanned(u64, Vec<Value>),
    Failed(String),
    Opened(String),
    Running(Vec<Task>),
}
#[derive(Default, PartialEq, Debug)]
pub struct Task {
    pub path: String,
    pub windows: Vec<H>,
}
extern "system" {
    fn GetWindowThreadProcessId(hwnd: H, pid: *mut u32) -> u32;
}

// A menu can outlive its target. A reused handle or PID must never inherit
// the close command for a window that disappeared while the menu was open.
#[derive(PartialEq)]
pub struct WindowKey {
    pub hwnd: H,
    pid: u32,
    birth: i64,
}
impl WindowKey {
    pub fn resolve(hwnd: H, path: &str) -> Option<Self> {
        let mut pid = 0;
        if hwnd == 0
            || unsafe { GetWindowThreadProcessId(hwnd, &mut pid) } == 0
            || pid == 0
            || pid == std::process::id()
            || path.starts_with("pid:")
        {
            return None;
        }
        let mut buf = [0u16; 4096];
        let (mut birth, mut pkg) = (0, 0);
        let len = unsafe { windows::qige_identity(pid, 0, 0, &mut birth, buf.as_mut_ptr(), 4096, &mut pkg) };
        let actual = if pkg > 0 {
            format!("shell:AppsFolder\\{}", string(&buf[..pkg as usize]))
        } else if len > 0 {
            string(&buf[256..256 + len as usize])
        } else {
            return None;
        };
        (birth != 0 && path.eq_ignore_ascii_case(&actual)).then_some(Self { hwnd, pid, birth })
    }
    pub fn request_close(&self, path: &str) {
        if Self::resolve(self.hwnd, path).as_ref() == Some(self) {
            unsafe {
                PostMessageW(self.hwnd, 0x10, 0, 0);
            } // WM_CLOSE lets the application prompt to save.
        }
    }
}
pub struct Worker {
    pub rx: Receiver<ResultItem>,
    tx: Sender<ResultItem>,
    request: Sender<Weak<str>>,
    initial_requests: Option<Receiver<Weak<str>>>,
    launches: Arc<()>,
    panel: H,
    pending: HashSet<Arc<str>>,
    cache: HashMap<Arc<str>, CachedIcon>,
    icon_limit: usize,
    clock: u64,
    images: VecDeque<Image>,
    decoding: bool,
    tile_limit: usize,
}
fn deliver(panel: H, tx: &Sender<ResultItem>, result: ResultItem) {
    if tx.send(result).is_ok() {
        unsafe {
            PostMessageW(panel, READY, 0, 0);
        }
    }
}
impl Worker {
    pub fn new(panel: H) -> Self {
        let (tx, rx) = mpsc::channel();
        let (request, requests) = mpsc::channel::<Weak<str>>();
        Self {
            tx,
            rx,
            request,
            initial_requests: Some(requests),
            launches: Arc::new(()),
            panel,
            pending: HashSet::new(),
            cache: HashMap::new(),
            icon_limit: 128,
            clock: 0,
            images: VecDeque::new(),
            decoding: false,
            tile_limit: 48,
        }
    }
    // Launch after the frame which first requested an icon. A launcher
    // with only embedded icons needs no idle COM thread.
    pub fn start_icons(&mut self) {
        self.start_tiles();
        if self.pending.is_empty() {
            return;
        }
        let Some(requests) = self.initial_requests.take() else { return };
        let sender = self.tx.clone();
        let panel = self.panel;
        thread::spawn(move || unsafe {
            background_priority();
            let init = CoInitializeEx(0, 2) >= 0;
            // A hidden panel drops pending keys. Skip the obsolete backlog
            // before entering Shell, especially for unavailable network paths.
            for job in requests {
                let Some(path) = job.upgrade() else {
                    continue;
                };
                let name = wide(&path);
                let mut link = None;
                let suffix = path.get(path.len().saturating_sub(4)..).unwrap_or("");
                if suffix.eq_ignore_ascii_case(".lnk") {
                    let mut buf = vec![0u16; 69632];
                    if crate::shortcut::qige_shortcut_read(name.as_ptr(), buf.as_mut_ptr(), 69632) == 1
                        && buf[0] != 0
                    {
                        link = Some(string(&buf));
                    }
                }
                let mut icon = if let Some(target) = &link {
                    icons::qige_icon_read(wide(target).as_ptr(), 0, 0)
                } else {
                    icons::qige_icon_read(name.as_ptr(), 0, 0)
                };
                // Do not load shell extensions for a missing executable. Keep
                // Shell fallback for existing files, namespaces and aliases.
                if icon == 0
                    && Arc::strong_count(&path) > 1
                    && !(suffix.eq_ignore_ascii_case(".exe")
                        && std::path::Path::new(path.as_ref()).is_absolute()
                        && std::fs::metadata(path.as_ref())
                            .is_err_and(|e| matches!(e.raw_os_error(), Some(2 | 3 | 15 | 21))))
                {
                    icon = icons::qige_icon_read(name.as_ptr(), 0, 2);
                }
                let icon = Icon(icon as H, light_icon(icon as H), std::time::Instant::now());
                if Arc::strong_count(&path) > 1 {
                    deliver(panel, &sender, ResultItem::Loaded(path, icon, link));
                }
            }
            if init {
                CoUninitialize();
            }
        });
    }
    pub fn accept(&mut self, path: Arc<str>, icon: Icon, link: Option<String>) -> bool {
        if !self.pending.get(&path).is_some_and(|current| Arc::ptr_eq(current, &path)) {
            return false;
        }
        self.pending.remove(&path);
        self.clock += 1;
        self.cache.insert(path, CachedIcon { icon, target: link, used: self.clock });
        self.trim_icons();
        true
    }
    fn trim_icons(&mut self) {
        // Only misses and viewport changes need eviction. A frame of hits
        // performs one keyed lookup per icon, without rotating the cache.
        while self.cache.len() > self.icon_limit {
            let Some((key, _)) = self.cache.iter().min_by_key(|(_, v)| v.used) else { break };
            let stale = key.clone();
            self.cache.remove(&stale);
        }
    }
    pub fn retain_icons(&mut self, keep: impl Fn(&str) -> bool) {
        self.pending.retain(|path| keep(path));
        self.cache.retain(|path, _| keep(path));
        self.tile_limit(0);
        if self.cache.capacity() > 256 {
            self.cache.shrink_to_fit();
        }
    }
    pub fn target<'a>(&'a self, path: &'a str) -> &'a str {
        self.cache.get(path).and_then(|item| item.target.as_deref()).unwrap_or(path)
    }
    pub fn icon(&mut self, path: &str) -> H {
        self.icon_info(path).0
    }
    pub fn icon_info(&mut self, path: &str) -> (H, bool) {
        if self.images.iter().any(|im| im.pending && im.path == path) {
            return (0, false);
        }
        if let Some(item) = self.cache.get_mut(path) {
            if item.icon.0 != 0 || item.icon.2.elapsed().as_secs() < 10 {
                self.clock += 1;
                item.used = self.clock;
                return (item.icon.0, item.icon.1);
            }
            // The shortcut target expires with its negative cache entry.
            self.cache.remove(path);
        }
        if self.pending.len() < 96 && !self.pending.contains(path) {
            let key: Arc<str> = Arc::from(path);
            if self.request.send(Arc::downgrade(&key)).is_ok() {
                self.pending.insert(key);
                if self.initial_requests.is_some() && self.pending.len() == 1 {
                    if unsafe { PostMessageW(self.panel, READY, 0, 0) } == 0 {
                        self.start_icons();
                    }
                }
            }
        }
        (0, false)
    }
    pub fn tile_limit(&mut self, visible: usize) {
        // Leave room for Dock and top bar icons even on a maximized grid.
        // A smaller cache than a single page causes endless load/paint cycles.
        self.icon_limit = (visible + 64).max(128);
        self.trim_icons();
        self.tile_limit = (visible + 12).max(48);
        while self.images.len() > self.tile_limit {
            self.images.pop_front();
        }
    }
    pub fn image(&mut self, path: &str, bytes: &Arc<[u8]>) -> Option<&TilePicture> {
        if let Some(i) = self.images.iter().position(|im| im.path == path) {
            let im = self.images.remove(i).unwrap();
            if im.ticket.bytes.ptr_eq(&Arc::downgrade(bytes)) {
                self.images.push_back(im);
                return self.images.back()?.tile.as_ref();
            }
        }
        if self.images.len() >= self.tile_limit {
            self.images.pop_front();
        }
        self.images.push_back(Image {
            path: path.into(),
            ticket: Arc::new(Ticket { bytes: Arc::downgrade(bytes) }),
            pending: true,
            tile: None,
        });
        // Post once, so the first frame finishes before decoding begins.
        if !self.decoding && self.images.iter().filter(|im| im.pending).take(2).count() == 1 {
            if unsafe { PostMessageW(self.panel, READY, 0, 0) } == 0 {
                self.start_tiles();
            }
        }
        None
    }
    fn start_tiles(&mut self) {
        if self.decoding || self.images.is_empty() {
            return;
        }
        let jobs: Vec<_> = self
            .images
            .iter()
            .filter(|im| im.pending)
            .take(12)
            .map(|im| Arc::downgrade(&im.ticket))
            .collect();
        if jobs.is_empty() {
            return;
        }
        let sender = self.tx.clone();
        let panel = self.panel;
        // Never serialize custom images behind an offline Shell path. This
        // short-lived worker owns no HWND, stream or UI graphics object.
        self.decoding = thread::Builder::new()
            .name("tile-decode".into())
            .spawn(move || {
                background_priority();
                let init = unsafe { CoInitializeEx(0, 0) } >= 0;
                let mut done = Vec::new();
                for key in jobs {
                    let Some(job) = key.upgrade() else { continue };
                    let pixels = if init {
                        job.bytes.upgrade().and_then(|bytes| TilePixels::decode(&bytes))
                    } else {
                        None
                    };
                    if Arc::strong_count(&job) > 1 {
                        done.push((key, pixels));
                    }
                }
                if init {
                    unsafe {
                        CoUninitialize();
                    }
                }
                deliver(panel, &sender, ResultItem::Tiles(done));
            })
            .is_ok();
        if !self.decoding {
            for im in &mut self.images {
                im.pending = false;
            }
            redraw(self.panel);
        }
    }
    pub fn accept_tiles(&mut self, done: Vec<(Weak<Ticket>, Option<TilePixels>)>) -> bool {
        self.decoding = false;
        let mut changed = false;
        for (key, pixels) in done {
            let Some(job) = key.upgrade() else { continue };
            if let Some(im) = self.images.iter_mut().find(|im| Arc::ptr_eq(&im.ticket, &job)) {
                im.pending = false;
                im.tile = pixels.and_then(TilePixels::attach);
                changed = true;
            }
        }
        self.start_tiles();
        changed
    }
    #[cfg(native_test)]
    pub fn decoding(&self) -> bool {
        self.decoding || self.images.iter().any(|im| im.pending)
    }
    #[cfg(native_test)]
    pub fn cached(&self) -> (usize, usize, usize) {
        (self.pending.len(), self.cache.len(), self.images.len())
    }
    #[cfg(native_test)]
    pub fn check_large_grid(panel: H) {
        let mut w = Worker::new(panel);
        w.tile_limit(200);
        let paths: Vec<Arc<str>> = (0..200).map(|i| Arc::from(format!("test-{i}.lnk"))).collect();
        for key in &paths {
            w.pending.insert(key.clone());
            assert!(w.accept(key.clone(), Icon(0, false, std::time::Instant::now()), Some("app.exe".into())));
        }
        for _ in 0..3 {
            for key in &paths {
                assert_eq!(w.icon(key), 0);
                assert_eq!(w.target(key), "app.exe");
            }
            assert_eq!(w.cached(), (0, 200, 0));
        }
        w.cache.get_mut(&paths[0]).unwrap().icon.2 -= std::time::Duration::from_secs(11);
        w.icon(&paths[0]);
        assert_eq!(w.target(&paths[0]), paths[0].as_ref());
        assert_eq!(w.cached(), (1, 199, 0));
        w.retain_icons(|path| path == paths[1].as_ref());
        assert_eq!(w.cached(), (0, 1, 0));
        assert_eq!(w.icon_limit, 128);
        assert!(!w.accept(paths[0].clone(), Icon(0, false, std::time::Instant::now()), None));
    }
    pub fn clear_images(&mut self) {
        self.images = VecDeque::new();
    }
    pub fn launching(&self) -> bool {
        Arc::strong_count(&self.launches) > 1
    }
    pub fn retain_images(&mut self, keep: impl Fn(&str) -> bool) {
        self.images.retain(|im| keep(&im.path));
    }
    pub fn scan(&self, id: u64, paths: Vec<PathBuf>, group: String, start: bool) {
        let (panel, tx) = (self.panel, self.tx.clone());
        thread::spawn(move || {
            let mut items = scan(paths, &group);
            if start {
                unsafe {
                    automation::qige_registered_apps(registered);
                }
                REGISTERED.with(|v| items.append(&mut *v.borrow_mut()));
            }
            deliver(panel, &tx, ResultItem::Scanned(id, items));
        });
    }
    pub fn refresh(&self) {
        let (panel, tx) = (self.panel, self.tx.clone());
        thread::spawn(move || deliver(panel, &tx, ResultItem::Running(snapshot())));
    }
    pub fn reveal(&self, path: &str) {
        if !Path::new(path).is_absolute() || path.contains('"') {
            return;
        }
        let Some(root) = env::var_os("SystemRoot") else { return };
        let explorer = Path::new(&root).join("explorer.exe");
        self.execute(explorer.to_string_lossy().into_owned(), format!("/select,\"{path}\""));
    }
    pub fn launch(&self, path: String) {
        self.execute(path, String::new());
    }
    pub(crate) fn execute(&self, path: String, args: String) {
        let (panel, tx) = (self.panel, self.tx.clone());
        let ticket = self.launches.clone();
        thread::spawn(move || {
            let _ticket = ticket;
            let (cmd, target) = match path.strip_prefix("shell:AppsFolder\\") {
                Some(id) => (3, id),
                None => (0, path.as_str()),
            };
            let dir = Path::new(target).parent().and_then(Path::to_str).unwrap_or_default();
            if unsafe {
                automation::qige_explorer(
                    cmd,
                    wide(target).as_ptr(),
                    wide(&args).as_ptr(),
                    wide(dir).as_ptr(),
                    1,
                )
            } != 1
            {
                deliver(panel, &tx, ResultItem::Failed(path));
            } else if args.is_empty() {
                deliver(panel, &tx, ResultItem::Opened(path));
            }
        });
    }
}

thread_local! {static REGISTERED:std::cell::RefCell<Vec<Value>>=const{std::cell::RefCell::new(vec![])};}
extern "system" fn registered(n: *const u16, nl: i32, id: *const u16, il: i32) -> i32 {
    let name = unsafe { string(std::slice::from_raw_parts(n, nl as usize)) };
    let id = unsafe { string(std::slice::from_raw_parts(id, il as usize)) };
    REGISTERED.with(|v| v.borrow_mut().push(Value::app(&name, &format!("shell:AppsFolder\\{id}"), "")));
    1
}
pub fn start_paths() -> Vec<PathBuf> {
    ["APPDATA", "ProgramData"]
        .iter()
        .filter_map(env::var_os)
        .map(|p| PathBuf::from(p).join(r"Microsoft\Windows\Start Menu\Programs"))
        .collect()
}
pub fn scan(paths: Vec<PathBuf>, category: &str) -> Vec<Value> {
    let mut result = Vec::new();
    let mut todo: Vec<_> = paths.into_iter().map(|p| (p, 0)).collect();
    while let Some((path, depth)) = todo.pop() {
        if result.len() >= 20000 {
            break;
        }
        let Ok(meta) = fs::symlink_metadata(&path) else { continue };
        if meta.file_attributes() & 0x400 != 0 {
            continue;
        }
        if meta.is_dir() {
            if depth < 12 {
                if let Ok(entries) = fs::read_dir(path) {
                    todo.extend(entries.flatten().map(|f| (f.path(), depth + 1)));
                }
            }
        } else if let (Some(name), Some(target)) = (path.file_stem().and_then(|s| s.to_str()), path.to_str())
        {
            let ext = path.extension().unwrap_or_default().to_string_lossy().to_ascii_lowercase();
            if depth == 0 || matches!(ext.as_str(), "exe" | "lnk" | "url" | "appref-ms" | "msc") {
                result.push(Value::app(name, target, category));
            }
        }
    }
    result
}
pub fn snapshot() -> Vec<Task> {
    let mut rows = vec![windows::Item { handle: 0, owner: 0, content: 0, visible: 0, check_owner: 0 }; 512];
    let n = unsafe { windows::qige_windows(std::process::id(), 0, 0, rows.as_mut_ptr(), rows.len() as i32) };
    let mut tasks = Vec::<Task>::new();
    let mut buf = [0u16; 4096];
    for row in rows.iter().take(n.max(0) as usize) {
        let mut pkg = 0;
        let len =
            unsafe { windows::qige_identity(row.content, 0, 0, &mut 0, buf.as_mut_ptr(), 4096, &mut pkg) };
        let path = if pkg > 0 {
            format!("shell:AppsFolder\\{}", string(&buf[..pkg as usize]))
        } else if len > 0 {
            string(&buf[256..256 + len as usize])
        } else {
            format!("pid:{}", row.content)
        };
        if let Some(t) = tasks.iter_mut().find(|t| t.path.eq_ignore_ascii_case(&path)) {
            t.windows.push(row.handle);
        } else {
            tasks.push(Task { path, windows: vec![row.handle] });
        }
    }
    tasks
}
