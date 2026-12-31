//! DesktopDock.ScrollViewer and the track in DockControls.xaml.
use super::*;

#[derive(Default)]
pub(in crate::app) struct Scroll {
    extent: i32,
    page: i32,
    pub(in crate::app) x: i32,
    held: Option<i32>,
    hover: bool,
}
impl Scroll {
    pub(in crate::app) fn resize(&mut self, extent: i32, page: i32) {
        self.page = page;
        self.extent = extent;
        self.x = self.x.min(self.max());
        if !self.visible() {
            self.hover = false;
        }
    }
    fn max(&self) -> i32 {
        (self.extent - self.page).max(0)
    }
    pub(in crate::app) fn visible(&self) -> bool {
        self.max() > 0
    }
    fn geometry(&self, s: f32) -> (Rect, Rect) {
        let track = rect(scale(12, s), scale(86, s), (self.page - scale(24, s)).max(1), scale(12, s));
        let w = ((track.w() as i64 * self.page as i64 / self.extent.max(1) as i64) as i32)
            .max(scale(12, s))
            .min(track.w());
        let x = track.x + ((track.w() - w) as i64 * self.x as i64 / self.max().max(1) as i64) as i32;
        (track, rect(x, track.y, w, track.h()))
    }
    pub(in crate::app) fn draw(&self, c: &Canvas, s: f32) {
        if !self.visible() {
            return;
        }
        let (track, thumb) = self.geometry(s);
        let middle = track.y + track.h() / 2;
        c.tint(track, 0, 0, 1);
        let h = scale(3, s);
        c.tint(rect(track.x, middle - h / 2, track.w(), h), h / 2, 0x10233e, 85);
        let h = scale(if self.hover || self.held.is_some() { 7 } else { 5 }, s);
        let thumb = rect(thumb.x, middle - h / 2, thumb.w(), h);
        let (rgb, a) = if self.held.is_some() { (0x84e9c2, 255) } else { (0xecf5ff, 228) };
        c.tint(thumb, h / 2, rgb, a);
        c.outline(thumb, h / 2, 1, 0x132641, 140);
    }
}
impl App {
    pub(super) fn scroll_dock(&mut self, m: &Msg, p: Point) -> bool {
        let s = self.dock_scale() as f32 / 100.;
        let scroll = &mut self.animation.scroll;
        if !scroll.visible() && scroll.held.is_none() {
            return false;
        }
        let (track, thumb) = scroll.geometry(s);
        let old = scroll.x;
        let bar = track.inside(p);
        match m.id {
            0x20a if scroll.visible() => {
                scroll.x -= (m.w as i32 >> 16).signum() * scale(55, s);
            }
            0x201 if bar => {
                if thumb.inside(p) {
                    scroll.held = Some(p.x - thumb.x);
                    if !self.testing {
                        unsafe {
                            SetCapture(m.hwnd);
                        }
                    }
                } else {
                    scroll.x += if p.x < thumb.x { -scroll.page } else { scroll.page };
                }
            }
            0x200 if scroll.held.is_some() => {
                let delta = p.x - track.x - scroll.held.unwrap();
                scroll.x = (delta as f64 * scroll.max() as f64 / (track.w() - thumb.w()).max(1) as f64)
                    .round() as i32;
            }
            0x202 | 0x215 if scroll.held.is_some() => {
                scroll.held = None;
                if !self.testing && m.id == 0x202 {
                    unsafe {
                        ReleaseCapture();
                    }
                }
            }
            0x200 | 0x2a3 => {
                let hover = m.id == 0x200 && thumb.inside(p);
                if scroll.hover != hover {
                    scroll.hover = hover;
                    redraw(m.hwnd);
                }
                return false;
            }
            _ => return false,
        }
        scroll.x = scroll.x.clamp(0, scroll.max());
        if old != scroll.x {
            self.tools_close();
            self.hover[DOCK] = A::None;
            self.animation.collapse_slots();
            self.animation.pointer = None;
            self.animation.next_pointer = None;
            self.animation.pending = None;
            // Update hit rectangles before an immediately following click.
            self.paint(DOCK);
        }
        redraw(m.hwnd);
        true
    }
}
#[cfg(native_test)]
pub(super) fn check(app: &mut App) {
    let saved = std::mem::take(&mut app.animation.scroll);
    let s = app.dock_scale() as f32 / 100.;
    let scroll = &mut app.animation.scroll;
    scroll.resize(700, 350);
    let (track, thumb) = scroll.geometry(s);
    assert_eq!(track.x, thumb.x);
    let message = |id, w| Msg { hwnd: app.windows[DOCK], id, w, ..Msg::default() };
    let down = message(0x201, 0);
    let moved = message(0x200, 0);
    let up = message(0x202, 0);
    let wheel = message(0x20a, 120 << 16);
    let left = Point { x: thumb.x + 2, y: thumb.y + 1 };
    let right = Point { x: track.right, y: thumb.y + 1 };
    assert!(app.scroll_dock(&down, left));
    assert!(app.scroll_dock(&moved, right));
    assert!(app.scroll_dock(&up, right));
    assert_eq!(app.animation.scroll.x, 350);
    assert!(app.scroll_dock(&wheel, left));
    assert_eq!(app.animation.scroll.x, 350 - scale(55, s));
    app.animation.scroll.resize(20, 350);
    assert_eq!(app.animation.scroll.x, 0);
    app.animation.scroll = saved;
    app.paint(DOCK);
}
