//! Main.xaml WindowChrome, Launcher.CreatePanel, LayoutTiles and RestoreBounds.
//! All screen positions are physical pixels. Only hit targets and XAML sizes use DIP.
use super::*;

const LEFT: u8 = 1;
const RIGHT: u8 = 2;
const TOP: u8 = 4;
const BOTTOM: u8 = 8;

#[derive(Clone, Copy)]
struct Drag {
    start: Point,
    original: Rect,
    edges: u8,
}

#[derive(Default)]
pub(super) struct Frame {
    normal: Option<Rect>,
    maximized: bool,
    drag: Option<Drag>,
}

fn cursor_id(edges: u8) -> usize {
    match edges {
        LEFT | RIGHT => 32644,
        TOP | BOTTOM => 32645,
        5 | 10 => 32642,
        6 | 9 => 32643,
        _ => 32512,
    }
}

pub(super) fn initial_size(area: Rect, dpi: f32) -> (i32, i32) {
    let px = |n| scale(n, dpi);
    (px(1180).min((area.w() - px(36)).max(px(720))), px(686).min((area.h() - px(36)).max(px(510))))
}

impl App {
    pub(super) fn layout_frame(&mut self) {
        let a = self.screen;
        let px = |n| scale(n, self.dpi);
        let (w, h) = initial_size(a, self.dpi);
        let mut b =
            self.frame.normal.unwrap_or_else(|| rect(a.x + (a.w() - w) / 2, a.y + (a.h() - h) / 2, w, h));
        // Keep an accessible caption when the display configuration changes.
        if b.right < a.x + px(36) || b.x > a.right - px(36) || b.y < a.y || b.y > a.bottom - px(36) {
            b = rect(a.x + (a.w() - w) / 2, a.y + (a.h() - h) / 2, w, h);
            self.frame.normal = None;
        }
        self.place_panel(if self.frame.maximized { a } else { b });
    }

    fn place_panel(&mut self, b: Rect) {
        let h = self.windows[PANEL];
        let old = bounds(h);
        if b == old {
            return;
        }
        if old.w() == b.w() && old.h() == b.h() {
            unsafe {
                SetWindowPos(h, 0, b.x, b.y, 0, 0, 0x15);
            }
            return;
        }
        position(h, b, scale(22, self.dpi), false);
        if old.w() <= 1 {
            return;
        }
        self.wall.clear();
        let v = self.measure_tiles();
        let cols = v.columns as usize;
        let last = self.view.len().div_ceil(cols).saturating_sub(v.rows as usize);
        let anchor = self.focus.max(self.offset).min(self.view.len().saturating_sub(1));
        self.offset = (anchor / cols).min(last) * cols;
        self.focus = anchor;
        if self.searching {
            let edit = self.search_edit().scaled(self.dpi);
            unsafe {
                SetWindowPos(self.controls[0], 0, edit.x, edit.y, edit.w(), edit.h(), 0x14);
            }
        }
        redraw(h);
    }

    pub(super) fn end_frame_drag(&mut self) {
        if self.frame.drag.take().is_some() && !self.testing {
            unsafe {
                ReleaseCapture();
            }
        }
    }

    pub(super) fn frame_event(&mut self, m: &Msg, p: Point) -> bool {
        if m.id == 0x215 {
            self.frame.drag = None;
            return false;
        }
        if !matches!(m.id, 0x200..=0x203) || self.drag.is_some() {
            return false;
        }
        if m.id == 0x202 {
            if self.frame.drag.is_none() {
                return false;
            }
            self.end_frame_drag();
            return true;
        }
        let b = bounds(m.hwnd);
        let at = Point { x: b.x + m.l as i16 as i32, y: b.y + (m.l >> 16) as i16 as i32 };
        let px = |n| scale(n, self.dpi);
        if let Some(d) = self.frame.drag {
            if m.id != 0x200 {
                return true;
            }
            let (dx, dy) = (at.x - d.start.x, at.y - d.start.y);
            let mut r = d.original;
            let e = d.edges;
            if !self.testing {
                unsafe {
                    SetCursor(LoadCursorW(0, cursor_id(e)));
                }
            }
            if e == 0 {
                if self.frame.maximized {
                    if dx.abs() + dy.abs() < px(4) {
                        return true;
                    }
                    let n = self.frame.normal.unwrap_or(b);
                    r = rect(
                        at.x - scale(n.w(), (d.start.x - b.x) as f32 / b.w() as f32),
                        at.y - (d.start.y - b.y),
                        n.w(),
                        n.h(),
                    );
                    self.frame.maximized = false;
                    self.frame.drag = Some(Drag { original: r, start: at, edges: 0 });
                } else {
                    r = rect(r.x + dx, r.y + dy, r.w(), r.h());
                }
            } else {
                if e & LEFT != 0 {
                    r.x = (r.x + dx).min(r.right - px(720));
                }
                if e & RIGHT != 0 {
                    r.right = (r.right + dx).max(r.x + px(720));
                }
                if e & TOP != 0 {
                    r.y = (r.y + dy).min(r.bottom - px(510));
                }
                if e & BOTTOM != 0 {
                    r.bottom = (r.bottom + dy).max(r.y + px(510));
                }
            }
            self.place_panel(r);
            self.frame.normal = Some(r);
            return true;
        }
        let mut edges = 0;
        if !self.frame.maximized {
            let grip = px(6);
            if at.x < b.x + grip {
                edges |= LEFT;
            } else if at.x >= b.right - grip {
                edges |= RIGHT;
            }
            if at.y < b.y + grip {
                edges |= TOP;
            } else if at.y >= b.bottom - grip {
                edges |= BOTTOM;
            }
        }
        if edges == 0
            && (p.y >= 36
                || self.hit(PANEL, p) != A::None
                || (self.searching && self.search_edit().inset(-9).inside(p)))
        {
            return false;
        }
        if m.id == 0x200 {
            if edges != 0 && !self.testing {
                unsafe {
                    SetCursor(LoadCursorW(0, cursor_id(edges)));
                }
            }
            return false;
        }
        if m.id == 0x203 && edges == 0 {
            if !self.frame.maximized {
                self.frame.normal = Some(b);
            }
            self.frame.maximized = !self.frame.maximized;
            self.layout_frame();
        } else {
            self.frame.drag = Some(Drag { original: b, start: at, edges });
            if !self.testing {
                unsafe {
                    SetCapture(m.hwnd);
                }
            }
        }
        true
    }
}
