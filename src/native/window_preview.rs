//! A non-activating, opaque host lets DWM project the current page directly.
//! The application never acquires, stores or polls source-window pixels.
use super::*;
use std::time::Duration;

const PREVIOUS: usize = 0;
const NEXT: usize = 1;
const ARROW: i32 = 34;
const PAD: i32 = 6;
const HEIGHT: i32 = 164;
const DELAY: Duration = Duration::from_millis(420);
const LEAVE: Duration = Duration::from_millis(260);
fn select(i: usize) -> usize {
    2 + 2 * i
}
fn close(i: usize) -> usize {
    select(i) + 1
}

// dwmapi.h applies pshpack1 to DWM_THUMBNAIL_PROPERTIES.
#[repr(C, packed)]
struct Projection {
    flags: u32,
    dest: Rect,
    source: Rect,
    opacity: u8,
    visible: i32,
    client_only: i32,
}
const _: () = assert!(std::mem::size_of::<Projection>() == 45);
extern "system" {
    fn DwmRegisterThumbnail(dst: H, src: H, id: &mut H) -> i32;
    fn DwmQueryThumbnailSourceSize(id: H, size: &mut Point) -> i32;
    fn DwmUpdateThumbnailProperties(id: H, data: &Projection) -> i32;
    fn DwmUnregisterThumbnail(id: H) -> i32;
    fn DwmGetWindowAttribute(w: H, code: u32, value: *mut i32, size: u32) -> i32;
    fn WindowFromPoint(point: Point) -> H;
    fn IsWindowEnabled(window: H) -> i32;
    fn GetLastActivePopup(window: H) -> H;
    fn GetWindowLongW(window: H, id: i32) -> i32;
    fn GetWindow(window: H, id: u32) -> H;
    fn GetAsyncKeyState(key: i32) -> i16;
    fn GetCapture() -> H;
    fn GetClassNameA(hwnd: H, s: *mut u8, len: i32) -> i32;
    fn FindWindowExA(parent: H, after: H, class: *const u8, text: *const u8) -> H;
    fn GetWindowThreadProcessId(hwnd: H, pid: *mut u32) -> u32;
}
fn fit(slot: Rect, size: Point) -> Option<Rect> {
    if size.x <= 0 || size.y <= 0 || slot.w() <= 0 || slot.h() <= 0 {
        return None;
    }
    let zoom = (slot.w() as f64 / size.x as f64).min(slot.h() as f64 / size.y as f64);
    let (w, h) =
        (((size.x as f64 * zoom).round() as i32).max(1), ((size.y as f64 * zoom).round() as i32).max(1));
    Some(rect(slot.x + (slot.w() - w) / 2, slot.y + (slot.h() - h) / 2, w, h))
}
struct Thumbnail(H);
impl Drop for Thumbnail {
    fn drop(&mut self) {
        unsafe {
            DwmUnregisterThumbnail(self.0);
        }
    }
}
impl Thumbnail {
    fn attach(host: H, window: H, slot: Rect) -> Option<Self> {
        let mut id = 0;
        let mut size = Point::default();
        unsafe {
            if DwmRegisterThumbnail(host, window, &mut id) < 0 || id == 0 {
                return None;
            }
            let thumbnail = Self(id);
            if DwmQueryThumbnailSourceSize(id, &mut size) < 0 {
                return None;
            }
            let projection = Projection {
                flags: 1 | 4 | 8,
                dest: fit(slot, size)?,
                source: Rect::default(),
                opacity: 255,
                visible: 1,
                client_only: 0,
            };
            (DwmUpdateThumbnailProperties(id, &projection) >= 0).then_some(thumbnail)
        }
    }
}
fn eligible(hwnd: H) -> bool {
    if !visible(hwnd) {
        return false;
    }
    unsafe {
        let ex = GetWindowLongW(hwnd, -20);
        let mut cloaked = 0;
        (ex & 0x40000 != 0 || ex & 0x80 == 0 && GetWindow(hwnd, 4) == 0)
            && (DwmGetWindowAttribute(hwnd, 14, &mut cloaked, 4) != 0 || cloaked == 0)
    }
}
#[derive(PartialEq)]
struct Owner {
    process: u32,
    identity: work::WindowKey,
}
impl Owner {
    fn resolve(hwnd: H, path: &str) -> Option<Self> {
        if !eligible(hwnd) {
            return None;
        }
        let mut process = 0;
        if unsafe { GetWindowThreadProcessId(hwnd, &mut process) } == 0
            || process == 0
            || process == std::process::id()
        {
            return None;
        }
        // Match the task enumeration's separation of a UWP application
        // from its outer ApplicationFrameHost process.
        let mut class = [0u8; 64];
        let len = unsafe { GetClassNameA(hwnd, class.as_mut_ptr(), 64) };
        let mut content = hwnd;
        if len == 22 && &class[..22] == b"ApplicationFrameWindow" {
            let child =
                unsafe { FindWindowExA(hwnd, 0, b"Windows.UI.Core.CoreWindow\0".as_ptr(), std::ptr::null()) };
            if child != 0 {
                content = child;
            }
        }
        Some(Self { process, identity: work::WindowKey::resolve(content, path)? })
    }
}

#[derive(Copy, Clone)]
struct Layout {
    bounds: Rect,
    step: i32,
    count: usize,
    paged: bool,
}
impl Layout {
    fn new(area: Rect, host: Rect, anchor: Rect, edge: i32, dock: bool, dpi: f32, n: usize) -> Option<Self> {
        if n == 0 {
            return None;
        }
        let px = |v| scale(v, dpi);
        let mut room = area.inset(px(4));
        let gap = px(if dock { 12 } else { 4 });
        match edge {
            0 => room.x = room.x.max(host.right + gap),
            2 => room.right = room.right.min(host.x - gap),
            3 => room.bottom = room.bottom.min(host.y - gap),
            _ => room.y = room.y.max(host.bottom + gap),
        }
        let width = scale(room.w(), 1. / dpi);
        let step = if dock { 218 } else { 200 };
        let count = n.min(((width - 112) / step).clamp(1, 5) as usize);
        let paged = count < n;
        let extra = 2 * PAD + if paged { 2 * ARROW } else { 0 };
        let step = step.min((width - extra - 1) / count as i32);
        if step < 112 || room.h() < px(HEIGHT) {
            return None;
        }
        let (w, h) = (px(step * count as i32 + extra), px(HEIGHT));
        if w > room.w() {
            return None;
        }
        let cx = anchor.x + (anchor.w() - w) / 2;
        let cy = anchor.y + (anchor.h() - h) / 2;
        let x = match edge {
            0 => room.x,
            2 => room.right - w,
            _ => cx.clamp(room.x, room.right - w),
        };
        let y = match edge {
            1 => room.y,
            3 => room.bottom - h,
            _ => cy.clamp(room.y, room.bottom - h),
        };
        Some(Self { bounds: rect(x, y, w, h), step, count, paged })
    }
    fn tile(self, column: usize) -> Rect {
        let start = PAD + if self.paged { ARROW } else { 0 };
        rect(start + column as i32 * self.step, PAD, self.step, HEIGHT - 2 * PAD)
    }
    fn slot(self, column: usize) -> Rect {
        let b = self.tile(column);
        rect(b.x + 8, b.y + 34, b.w() - 16, b.h() - 42)
    }
    fn start(self, page: usize, n: usize) -> usize {
        (page * self.count).min(n - self.count)
    }
}
struct Card {
    caption: String,
    owner: Option<Owner>,
    image: Option<Thumbnail>,
}
struct Session {
    from: usize,
    action: Action,
    anchor: Rect,
    path: String,
    icon: String,
    handles: Vec<H>,
    page: usize,
    layout: Layout,
    cards: Vec<Card>,
    left: Option<Instant>,
    dpi: f32,
}
impl Session {
    fn start(&self) -> usize {
        self.layout.start(self.page, self.handles.len())
    }
    fn turn(&mut self, next: bool) {
        let pages = self.handles.len().div_ceil(self.layout.count);
        self.page = (self.page + if next { 1 } else { pages - 1 }) % pages;
    }
    fn index(&self, id: usize) -> Option<usize> {
        let i = id.checked_sub(2)? / 2;
        (i >= self.start() && i < self.start() + self.layout.count).then_some(i)
    }
    fn page(&mut self, host: H, testing: bool) {
        self.cards.clear();
        let start = self.start();
        for col in 0..self.layout.count {
            let pos = start + col;
            let hwnd = self.handles[pos];
            let owner = if testing { None } else { Owner::resolve(hwnd, &self.path) };
            let caption = if testing {
                format!("文档 {} · 启格预览", pos + 1)
            } else if owner.is_some() {
                title(hwnd)
            } else {
                String::new()
            };
            let caption = if caption.trim().is_empty() { format!("窗口 {}", pos + 1) } else { caption };
            let image = owner
                .as_ref()
                .and_then(|_| Thumbnail::attach(host, hwnd, self.layout.slot(col).scaled(self.dpi)));
            self.cards.push(Card { caption, image, owner });
        }
    }
}
#[derive(Default)]
pub(super) struct Preview {
    pending: Option<(usize, Action, Instant)>,
    active: Option<Box<Session>>,
    middle: Option<usize>,
}
impl App {
    pub(super) fn preview_close(&mut self) {
        self.preview.pending = None;
        self.preview.middle = None;
        if self.preview.active.take().is_none() {
            return;
        }
        let h = self.windows[PREVIEW];
        if matches!(self.drag, Some((PREVIEW, _, _))) {
            self.drag = None;
            if !self.testing && unsafe { GetCapture() } == h {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
        self.hits[PREVIEW].clear();
        self.hover[PREVIEW] = A::None;
        hide(h);
    }
    fn preview_anchor(&self, i: usize, a: Action) -> Option<Rect> {
        let host = bounds(self.windows[i]);
        let hit = self.hits[i].iter().find(|(_, target)| *target == a)?.0.scaled(self.dpi);
        Some(rect(host.x + hit.x, host.y + hit.y, hit.w(), hit.h()))
    }
    pub(super) fn preview_group(&mut self, from: usize, action: Action) -> bool {
        self.open_preview(from, action, true)
    }
    fn open_preview(&mut self, from: usize, action: Action, multiple: bool) -> bool {
        self.preview_close();
        if !matches!(from, DOCK | BAR | TOOLS) || !visible(self.windows[from]) || self.updates.installing() {
            return false;
        }
        let Some((icon, Some(idx))) = self.bar_app(action) else { return false };
        let task = &self.tasks[idx];
        if task.windows.len() < if multiple { 2 } else { 1 } {
            return false;
        }
        let Some(anchor) = self.preview_anchor(from, action) else { return false };
        let mut area = self.screen;
        let dock = matches!(from, DOCK | TOOLS);
        if dock {
            area = self.dock_workarea(area);
            if area == self.screen {
                area = self.bar_avoid(area);
            }
        }
        let edge = if dock { 3 } else { self.bar_edge() };
        let host = bounds(self.windows[from]);
        let Some(layout) = Layout::new(area, host, anchor, edge, dock, self.dpi, task.windows.len()) else {
            return false;
        };
        let mut session = Box::new(Session {
            from,
            action,
            anchor,
            path: task.path.clone(),
            icon: icon.into(),
            handles: task.windows.clone(),
            page: 0,
            layout,
            cards: Vec::new(),
            left: None,
            dpi: self.dpi,
        });
        if !self.ensure_window(PREVIEW) {
            return false;
        }
        let window = self.windows[PREVIEW];
        position(window, layout.bounds, scale(12, self.dpi), true);
        session.page(window, self.testing);
        if !self.testing && session.cards.iter().all(|card| card.owner.is_none()) {
            return false;
        }
        self.preview.active = Some(session);
        show(window, false);
        self.paint(PREVIEW);
        true
    }
    fn preview_task(&self, session: &Session) -> Option<usize> {
        let (_, idx) = self.bar_app(session.action)?;
        let idx = idx?;
        let task = self.tasks.get(idx)?;
        (task.path.eq_ignore_ascii_case(&session.path) && task.windows == session.handles).then_some(idx)
    }
    pub(super) fn preview_action(&mut self, id: usize) {
        let Some(session) = self.preview.active.as_ref() else { return };
        if self.updates.installing() {
            return self.preview_close();
        }
        let Some(idx) = self.preview_task(session) else { return self.preview_close() };
        if id <= NEXT {
            if !session.layout.paged {
                return;
            }
            let session = self.preview.active.as_mut().unwrap();
            session.turn(id == NEXT);
            session.page(self.windows[PREVIEW], self.testing);
            self.hover[PREVIEW] = A::None;
            self.preview.middle = None;
            self.paint(PREVIEW);
            return;
        }
        let Some(pos) = session.index(id) else { return };
        let session = self.preview.active.as_mut().unwrap();
        let hwnd = session.handles[pos];
        let current = pos - session.start();
        let owner = session.cards[current].owner.take();
        self.preview_close();
        if self.testing {
            return;
        }
        let Some(owner) = owner else { return };
        let path = &self.tasks[idx].path;
        if Owner::resolve(hwnd, path).as_ref() != Some(&owner) {
            return;
        }
        if id == close(pos) {
            // Do not close a disabled parent behind an application modal.
            let popup = unsafe { GetLastActivePopup(hwnd) };
            if unsafe { IsWindowEnabled(hwnd) } == 0 || (popup != hwnd && visible(popup)) {
                return;
            }
            if owner.identity.hwnd == hwnd {
                owner.identity.request_close(path);
            } else if Owner::resolve(hwnd, path) == Some(owner) {
                unsafe {
                    PostMessageW(hwnd, 0x10, 0, 0);
                }
            }
            self.tasks_dirty = true;
        } else {
            self.activate_task_window(idx, hwnd, false);
        }
    }
    pub(super) fn preview_pointer(&mut self, i: usize, m: &Msg, p: Point) -> bool {
        if i != PREVIEW {
            if matches!(m.id, 0x201 | 0x204 | 0x205 | 0x207 | 0x209 | 0x312 | 0x8119 | 0x7e) {
                self.preview_close();
            } else if m.id == 0x200 && matches!(i, BAR | DOCK | TOOLS) && self.drag.is_none() && m.w & 19 == 0
            {
                let a = self.hit(i, p);
                if !matches!(a, A::Pin(_) | A::Task(_)) {
                    self.preview.pending = None;
                } else if !self.preview.active.as_ref().is_some_and(|s| s.from == i && s.action == a)
                    && !self.preview.pending.is_some_and(|(w, b, _)| w == i && b == a)
                {
                    self.preview_close();
                    self.preview.pending = Some((i, a, Instant::now()));
                }
            }
            return false;
        }
        match m.id {
            0x20a => {
                if self.drag.is_none() {
                    self.preview_action(if (m.w >> 16) as i16 > 0 { PREVIOUS } else { NEXT });
                }
                true
            }
            0x205 | 0x207 | 0x208 | 0x209 => {
                let target = if let A::Preview(id) = self.hit(i, p) {
                    self.preview.active.as_ref().and_then(|s| s.index(id))
                } else {
                    None
                };
                match m.id {
                    0x207 => self.preview.middle = target,
                    0x208 => {
                        if let Some(n) = self.preview.middle.take().filter(|v| Some(*v) == target) {
                            self.preview_action(close(n));
                        }
                    }
                    0x205 if !self.testing => {
                        if let Some(n) = target {
                            match menu(
                                self.windows[PREVIEW],
                                &[(1, "切换到窗口".into()), (2, "关闭当前窗口".into())],
                            ) {
                                1 => self.preview_action(select(n)),
                                2 => self.preview_action(close(n)),
                                _ => {}
                            }
                        }
                    }
                    _ => {}
                }
                true
            }
            0x200 => {
                if let Some(s) = self.preview.active.as_mut() {
                    s.left = None;
                }
                false
            }
            _ => false,
        }
    }
    pub(super) fn preview_tick(&mut self) {
        if self.testing || self.preview.active.is_none() && self.preview.pending.is_none() {
            return;
        }
        if self.updates.installing()
            || self.drag.is_some_and(|(i, _, _)| i != PREVIEW)
            || visible(self.windows[TOOLS])
            || visible(self.windows[STATUS])
            || unsafe { GetAsyncKeyState(27) } < 0
        {
            return self.preview_close();
        }
        let p = cursor();
        let owner = unsafe { WindowFromPoint(p) };
        let pressed =
            unsafe { GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0 };
        if let Some((i, a, since)) = self.preview.pending {
            if pressed || owner != self.windows[i] || !self.preview_anchor(i, a).is_some_and(|b| b.inside(p))
            {
                self.preview.pending = None;
            } else if since.elapsed() >= DELAY {
                self.open_preview(i, a, false);
            }
            return;
        }
        let Some(s) = self.preview.active.as_ref() else { return };
        if !visible(self.windows[s.from])
            || s.dpi != self.dpi
            || self.preview_task(s).is_none()
            || self.preview_anchor(s.from, s.action) != Some(s.anchor)
        {
            return self.preview_close();
        }
        let inside = owner == self.windows[PREVIEW] || owner == self.windows[s.from] && s.anchor.inside(p);
        let s = self.preview.active.as_mut().unwrap();
        if inside {
            s.left = None;
        } else if pressed || s.left.get_or_insert_with(Instant::now).elapsed() >= LEAVE {
            self.preview_close();
        }
    }
    pub(super) fn preview_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let Some(s) = self.preview.active.as_ref() else { return };
        let bar = s.from == BAR;
        c.background(None, if bar { 0x262831 } else { 0x22324a });
        let l = s.layout;
        if l.paged {
            for (id, x, glyph) in [(PREVIOUS, PAD, 0xe76b), (NEXT, c.w - PAD - ARROW, 0xe76c)] {
                let b = rect(x, PAD, ARROW, HEIGHT - 2 * PAD);
                let a = A::Preview(id);
                if self.hover[PREVIEW] == a {
                    c.fill(b.inset(2), 8, 0x465b78);
                }
                c.glyph(b, glyph, 16, 0xffffff);
                hits.push((b, a));
            }
        }
        for (col, card) in s.cards.iter().enumerate() {
            let pos = s.start() + col;
            let activate = A::Preview(select(pos));
            let dismiss = A::Preview(close(pos));
            let hot = self.hover[PREVIEW];
            let hovered = hot == dismiss || hot == activate;
            let b = l.tile(col);
            if hovered {
                c.box_at(b.inset(1), 10, 0x344964, 0x749bc3);
            }
            let icon = rect(b.x + 9, b.y + 9, 16, 16);
            surfaces::icon(c, &mut self.worker, icon, &s.icon, None);
            c.text(
                rect(b.x + 32, b.y + 3, b.w() - 69, 28),
                &card.caption,
                if bar { 14 } else { 12 },
                0xffffff,
            );
            let slot = l.slot(col);
            c.fill(slot, 5, if bar { 0x1e2028 } else { 0x111d2e });
            if card.image.is_none() {
                surfaces::icon(
                    c,
                    &mut self.worker,
                    rect(slot.x + (slot.w() - 40) / 2, slot.y + (slot.h() - 40) / 2, 40, 40),
                    &s.icon,
                    None,
                );
            }
            if self.testing || card.owner.is_some() {
                let x = rect(b.right - 33, b.y + 6, 24, 22);
                hits.push((b, activate));
                if hovered {
                    c.fill(x, 5, if hot == dismiss { 0xd93848 } else { 0x526780 });
                    c.glyph(x, 0xe711, 11, 0xffffff);
                }
                hits.push((x, dismiss));
            }
        }
    }
}

#[cfg(native_test)]
impl App {
    pub(super) fn preview_check(&mut self, base: &Path) {
        assert!(self.testing);
        let area = rect(-1900, -240, 1600, 900);
        for edge in 0..4 {
            for dpi in [0.75, 1., 1.25, 1.5, 2.] {
                let host = match edge {
                    0 => rect(area.x, area.y, 84, area.h()),
                    1 => rect(area.x, area.y, area.w(), 34),
                    2 => rect(area.right - 84, area.y, 84, area.h()),
                    _ => rect(area.x, area.bottom - 74, area.w(), 74),
                };
                for n in [1, 2, 5, 6, 19, 512] {
                    for anchor in
                        [rect(host.x, host.y, 26, 26), rect(host.right - 26, host.bottom - 26, 26, 26)]
                    {
                        let l = Layout::new(area, host, anchor, edge, edge == 3, dpi, n).unwrap();
                        let b = l.bounds;
                        assert!(
                            b.x >= area.x
                                && b.y >= area.y
                                && b.bottom <= area.bottom
                                && b.right <= area.right
                        );
                        assert!(
                            b.right <= host.x
                                || b.x >= host.right
                                || b.bottom <= host.y
                                || b.y >= host.bottom
                        );
                        assert!(l.count <= 5 && l.count <= n);
                        assert_eq!(l.start(n.div_ceil(l.count) - 1, n) + l.count, n);
                        let r = l.slot(l.count - 1).scaled(dpi);
                        assert!(r.right <= b.w() && r.bottom <= b.h());
                        assert!(fit(r, Point::default()).is_none());
                        for source in [Point { x: 1920, y: 1080 }, Point { x: 720, y: 2560 }] {
                            let d = fit(r, source).unwrap();
                            assert!(d.x >= r.x && d.y >= r.y && d.right <= r.right && d.bottom <= r.bottom);
                        }
                    }
                }
            }
        }
        let root = self.root.clone();
        let tasks = std::mem::take(&mut self.tasks);
        self.root.options().set("ShowTopBar", false);
        self.root.options().set("TopBarRunningApps", false);
        self.root.options().set("HideDock", false);
        self.root.options().field("Dock").set("HideOpenApps", false);
        self.tasks = vec![Task { path: "pid:sample".into(), windows: (1..=8).collect() }];
        self.layout();
        self.paint(DOCK);
        assert!(self.hits[DOCK].iter().any(|(_, a)| *a == A::DockRunning));
        assert!(!self.hits[DOCK].iter().any(|(_, a)| matches!(a, A::Task(_) | A::Panel | A::Settings)));
        self.action(DOCK, A::DockRunning);
        crate::app::check::capture(self, base, TOOLS, "dock-running");
        assert_eq!(self.running_lift(), 16.);
        crate::app::check::capture(self, base, DOCK, "dock-running-open");
        self.check_reveal(base);
        assert!(self.preview_group(TOOLS, A::Task(0)));
        let s = self.preview.active.as_ref().unwrap();
        assert!(s.cards.iter().all(|card| card.owner.is_none() && card.image.is_none()));
        let first = s.layout.bounds;
        self.hover[PREVIEW] = A::Preview(close(0));
        crate::app::check::capture(self, base, PREVIEW, "preview-dock");
        let next = Msg { id: 0x20a, w: 0xff88usize << 16, ..Msg::default() };
        assert!(self.preview_pointer(PREVIEW, &next, Point::default()));
        let s = self.preview.active.as_ref().unwrap();
        assert_eq!(s.page, 1);
        assert_eq!(s.layout.bounds, first);
        assert!(s.index(close(0)).is_none());
        self.preview_action(PREVIOUS);
        self.preview_action(close(0));
        assert!(self.preview.active.is_none() && !visible(self.windows[PREVIEW]));
        assert!(self.preview_group(TOOLS, A::Task(0)));
        self.tasks[0].windows.swap(0, 1);
        self.preview_action(select(0));
        assert!(self.preview.active.is_none());
        self.tasks[0].windows.truncate(1);
        assert!(!self.preview_group(TOOLS, A::Task(0)));
        self.action(DOCK, A::DockRunning);
        assert!(!visible(self.windows[TOOLS]));
        assert_eq!(self.running_lift(), 0.);
        self.root.options().set("ShowTopBar", true);
        self.root.options().set("TopBarRunningApps", true);
        self.root.options().set("TopBarEdge", 2);
        self.layout();
        self.paint(BAR);
        assert!(self.open_preview(BAR, A::Task(0), false));
        crate::app::check::capture(self, base, PREVIEW, "preview-side");
        self.preview_action(select(0));
        assert!(self.preview.active.is_none());
        self.root = root;
        self.tasks = tasks;
        self.layout();
        self.paint(DOCK);
    }
}
