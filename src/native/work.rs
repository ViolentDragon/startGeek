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
    collections::{HashMap, VecDeque},
    env, fs,
    os::windows::fs::MetadataExt,
    path::{Path, PathBuf},
    sync::{
        mpsc::{self, Receiver, Sender},
        Arc, Mutex, Weak,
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
    path: Arc<str>,
    bytes: Weak<[u8]>,
}
struct Image {
    ticket: Arc<Ticket>,
    pending: bool,
    tile: Option<TilePicture>,
    used: u64,
    grid: Option<u64>,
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
    request: mpsc::SyncSender<()>,
    initial_requests: Option<Receiver<()>>,
    parked: Arc<std::sync::atomic::AtomicBool>,
    queue: Arc<Mutex<VecDeque<Weak<str>>>>,
    launches: Arc<()>,
    panel: H,
    // Some(epoch) is requested only by the grid. None also serves another
    // visible surface, e.g. a pinned shortcut in the Dock.
    pending: HashMap<Arc<str>, Option<u64>>,
    grid: Option<u64>,
    cache: HashMap<Arc<str>, CachedIcon>,
    icon_limit: usize,
    clock: u64,
    images: HashMap<Arc<str>, Image>,
    decoding: bool,
    tile_queued: bool,
    grid_size: usize,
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
        let (request, requests) = mpsc::sync_channel(1);
        Self {
            tx,
            rx,
            request,
            initial_requests: Some(requests),
            parked: Default::default(),
            queue: Default::default(),
            launches: Arc::new(()),
            panel,
            pending: HashMap::new(),
            grid: None,
            cache: HashMap::new(),
            icon_limit: 128,
            clock: 0,
            images: HashMap::new(),
            decoding: false,
            tile_queued: false,
            grid_size: 0,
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
        let queue = self.queue.clone();
        let parked = self.parked.clone();
        let sender = self.tx.clone();
        let panel = self.panel;
        thread::spawn(move || unsafe {
            background_priority();
            let init = CoInitializeEx(0, 2) >= 0;
            // The channel carries one wake-up, never a backlog of paths.
            // Drop the lock before any potentially slow Shell or COM call.
            loop {
                let job = queue.lock().unwrap().pop_front();
                let Some(job) = job else {
                    parked.store(true, std::sync::atomic::Ordering::Release);
                    let signal = requests.recv();
                    parked.store(false, std::sync::atomic::Ordering::Release);
                    if signal.is_err() {
                        break;
                    }
                    continue;
                };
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
                if Arc::strong_count(&path) == 1 {
                    continue;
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
                let mut icon = Icon(icon as H, false, std::time::Instant::now());
                if Arc::strong_count(&path) > 1 {
                    icon.1 = light_icon(icon.0);
                    deliver(panel, &sender, ResultItem::Loaded(path, icon, link));
                }
            }
            if init {
                CoUninitialize();
            }
        });
    }
    pub fn accept(&mut self, path: Arc<str>, icon: Icon, link: Option<String>) -> bool {
        if !self.pending.get_key_value(&path).is_some_and(|(current, _)| Arc::ptr_eq(current, &path)) {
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
    fn retain_pending(&mut self, keep: impl Fn(&str, Option<u64>) -> bool) {
        let before = self.pending.len();
        self.pending.retain(|path, scope| keep(path, *scope));
        if self.pending.len() < before {
            // Weak<str> still owns its allocation until the last weak copy
            // drops. Prune immediately even if the Shell thread is blocked.
            self.queue.lock().unwrap().retain(|job| job.strong_count() != 0);
        }
    }
    pub fn icon_count(&self) -> usize {
        self.cache.len() + self.pending.len()
    }
    pub fn retain_icons(&mut self, keep: impl Fn(&str) -> bool) {
        self.retain_pending(|path, _| keep(path));
        for scope in self.pending.values_mut() {
            *scope = None;
        }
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
        if self.images.get(path).is_some_and(|im| im.pending) {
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
        if let Some(scope) = self.pending.get_mut(path) {
            if self.grid.is_none() {
                *scope = None;
            }
        } else if self.pending.len() < 96 {
            let key: Arc<str> = Arc::from(path);
            // A single notification covers a whole batch. The reader
            // checks the same queue under the same lock before parking.
            let wake = {
                let mut queue = self.queue.lock().unwrap();
                let empty = queue.is_empty();
                queue.push_back(Arc::downgrade(&key));
                empty
            };
            self.pending.insert(key, self.grid);
            if wake {
                let _ = self.request.try_send(());
            }
            if self.initial_requests.is_some() && self.pending.len() == 1 {
                if unsafe { PostMessageW(self.panel, READY, 0, 0) } == 0 {
                    self.start_icons();
                }
            }
        }
        (0, false)
    }
    pub fn begin_grid<'a>(&mut self, visible: usize, targets: impl Iterator<Item = &'a str>) {
        self.clock += 1;
        self.grid = Some(self.clock);
        if self.pending.is_empty() && self.cache.is_empty() && visible > 8 {
            self.pending.reserve(visible.min(96));
        }
        if !self.pending.is_empty() || self.decoding || self.tile_queued {
            // Mark overlapping rows before dropping outdated work. This frees
            // slots for a new page even when all 96 requests were occupied.
            let epoch = self.grid;
            for path in targets {
                if let Some(stamp @ Some(_)) = self.pending.get_mut(path) {
                    *stamp = epoch;
                }
                if let Some(im) = self.images.get_mut(path) {
                    if im.grid.is_some() {
                        im.grid = epoch;
                    }
                }
            }
            self.retain_pending(|_, scope| scope.is_none() || scope == epoch);
            self.images.retain(|_, im| !im.pending || im.grid.is_none() || im.grid == epoch);
        }
        self.tile_limit(visible);
    }
    pub fn end_grid(&mut self) {
        self.grid = None;
        self.trim_images();
    }
    fn tile_limit(&mut self, visible: usize) {
        // Leave room for Dock and top bar icons even on a maximized grid.
        // A smaller cache than a single page causes endless load/paint cycles.
        self.icon_limit = (visible + 64).max(128);
        self.trim_icons();
        self.grid_size = visible;
    }
    fn trim_images(&mut self) {
        let baseline = (self.grid_size + 12).max(48);
        if self.images.len() <= baseline {
            return;
        }
        // More than twelve custom Dock pins must not repeatedly displace
        // visible grid tiles. Grow only for actual shared images, not paths.
        let shared = self.images.values().filter(|im| im.grid.is_none()).take(64).count();
        let limit = baseline.max(self.grid_size + shared);
        if self.images.len() <= limit {
            return;
        }
        // Trim once after drawing all visible rows. Scrolling backwards
        // must not evict an overlapping row before its first cache hit.
        let mut ages: Vec<_> = self.images.values().map(|im| im.used).collect();
        let stale = self.images.len() - limit;
        let cutoff = *ages.select_nth_unstable(stale).1;
        self.images.retain(|_, im| im.used >= cutoff);
    }
    pub fn image(&mut self, path: &str, bytes: &Arc<[u8]>) -> Option<&TilePicture> {
        self.clock += 1;
        if let Some(im) = self.images.get_mut(path) {
            if std::ptr::eq(im.ticket.bytes.as_ptr(), Arc::as_ptr(bytes)) {
                im.used = self.clock;
                if self.grid.is_none() {
                    im.grid = None;
                }
                return self.images.get(path)?.tile.as_ref();
            }
        }
        let path: Arc<str> = Arc::from(path);
        self.images.insert(
            path.clone(),
            Image {
                ticket: Arc::new(Ticket { path, bytes: Arc::downgrade(bytes) }),
                pending: true,
                tile: None,
                used: self.clock,
                grid: self.grid,
            },
        );
        if self.grid.is_none() {
            self.trim_images();
        }
        // Post once, so the first frame finishes before decoding begins.
        if !self.decoding && !self.tile_queued {
            self.tile_queued = true;
            if unsafe { PostMessageW(self.panel, READY, 0, 0) } == 0 {
                self.start_tiles();
            }
        }
        None
    }
    fn start_tiles(&mut self) {
        if self.decoding || !std::mem::take(&mut self.tile_queued) || self.images.is_empty() {
            return;
        }
        let mut waiting: Vec<_> = self.images.values().filter(|im| im.pending).collect();
        if waiting.is_empty() {
            return;
        }
        if waiting.len() > 12 {
            waiting.select_nth_unstable_by_key(12, |im| im.used);
            waiting.truncate(12);
        }
        waiting.sort_unstable_by_key(|im| im.used);
        let jobs: Vec<_> = waiting.into_iter().map(|im| Arc::downgrade(&im.ticket)).collect();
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
            for im in self.images.values_mut() {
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
            if let Some(im) = self.images.get_mut(&job.path).filter(|im| Arc::ptr_eq(&im.ticket, &job)) {
                im.pending = false;
                im.tile = pixels.and_then(TilePixels::attach);
                changed = true;
            }
        }
        self.tile_queued = true;
        self.start_tiles();
        changed
    }
    #[cfg(native_test)]
    pub fn decoding(&self) -> bool {
        self.decoding || self.images.values().any(|im| im.pending)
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
            w.pending.insert(key.clone(), None);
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

        // Leave the worker stopped to model an unavailable shell extension.
        // A full queue must still admit newly visible rows immediately.
        let mut w = Worker::new(panel);
        let page = |first| paths[first..first + 96].iter().map(|key| key.as_ref());
        w.begin_grid(96, page(0));
        for key in page(0) {
            w.icon(key);
        }
        w.end_grid();
        w.icon(&paths[0]); // shared with a Dock pin
        let queued = |w: &Worker, i: usize| Arc::downgrade(w.pending.get_key_value(&paths[i]).unwrap().0);
        let old = queued(&w, 1);
        let overlap = queued(&w, 95);
        for first in [90, 0, 90, 0, 90] {
            w.begin_grid(96, page(first));
            for key in page(first) {
                w.icon(key);
            }
            w.end_grid();
            assert_eq!(w.pending.len(), 96);
            assert_eq!(w.queue.lock().unwrap().len(), 96);
            assert!(w.pending.contains_key(&paths[0]));
            assert!(w.pending.contains_key(&paths[first + 40]));
            assert!(overlap.ptr_eq(&queued(&w, 95)));
            assert!(old.upgrade().is_none());
        }
        w.retain_icons(|_| false);
        assert!(w.queue.lock().unwrap().is_empty());

        // A grid with many pinned custom icons must settle without
        // alternating evictions. An obsolete job must not keep its bytes.
        let bytes: Arc<[u8]> = Arc::from([1, 2, 3]);
        for key in &paths[160..180] {
            w.image(key, &bytes);
        }
        w.begin_grid(96, page(0));
        for key in page(0) {
            w.image(key, &bytes);
            w.icon(key);
        }
        w.end_grid();
        assert_eq!(w.cached(), (0, 0, 116));
        let stale = Arc::downgrade(&w.images[&paths[1]].ticket);
        let kept = Arc::downgrade(&w.images[&paths[95]].ticket);
        w.begin_grid(96, page(50));
        w.end_grid();
        assert_eq!(w.images.len(), 46 + 20);
        assert!(stale.upgrade().is_none() && kept.upgrade().is_some());
        w.clear_images();
        assert_eq!(Arc::weak_count(&bytes), 0);
        assert!(kept.upgrade().is_none() && !w.decoding());
    }
    pub fn clear_images(&mut self) {
        self.images = HashMap::new();
        self.tile_queued = false;
    }
    pub fn release_idle(&mut self) {
        // Retire only a waiting decoder. Never join a Shell call or leave
        // a blocked network lookup behind on each hide/reopen cycle.
        if self.pending.is_empty() {
            self.pending = HashMap::new();
            if self.initial_requests.is_none()
                && self.parked.load(std::sync::atomic::Ordering::Acquire)
            {
                let (tx, rx) = mpsc::sync_channel(1);
                self.queue = Default::default();
                self.parked = Default::default();
                self.initial_requests = Some(rx);
                self.request = tx; // disconnect the old waiting receiver
            }
        }
        self.cache.shrink_to_fit();
    }
    #[cfg(native_test)]
    pub fn icons_sleeping(&self) -> bool {
        self.initial_requests.is_some()
    }
    pub fn launching(&self) -> bool {
        Arc::strong_count(&self.launches) > 1
    }
    pub fn retain_images(&mut self, keep: impl Fn(&str) -> bool) {
        self.images.retain(|path, _| keep(path));
        if self.images.capacity() > 128 {
            self.images.shrink_to_fit();
        }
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
