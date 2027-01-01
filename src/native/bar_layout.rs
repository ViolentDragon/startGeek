//! Four-edge bar. Layout, painting and pointer targets use the same logical
//! axis. Only popup placement and shell reservations use physical pixels.
use super::*;
#[path = "../appbar.rs"]
mod appbar;

const LEFT: i32 = 0;
const TOP: i32 = 1;
const RIGHT: i32 = 2;
const BOTTOM: i32 = 3;
const RAIL: i32 = 84;
const STRIP: i32 = 34;
const GUTTER: i32 = 8;
const TIMER: usize = 0xb017;

extern "system" {
    fn GetShellWindow() -> H;
    fn GetCapture() -> H;
    fn GetSystemMetrics(key: i32) -> i32;
    fn GetAsyncKeyState(key: i32) -> i16;
    fn qige_edge(left: f64, top: f64, right: f64, bottom: f64) -> i32;
}

fn edge(cfg: &Value) -> i32 {
    match cfg.num("TopBarEdge", TOP) {
        e @ LEFT..=BOTTOM => e,
        _ => TOP,
    }
}
fn vertical(side: i32) -> bool {
    matches!(side, LEFT | RIGHT)
}
fn thickness(side: i32) -> i32 {
    if vertical(side) {
        RAIL
    } else {
        STRIP
    }
}
fn reserve_enabled(cfg: &Value) -> bool {
    // The original profile omits OverlayTopBar when false. This means
    // reserve space for a visible bar, just as in DesktopTopBar.
    cfg.flag("ShowTopBar") && !cfg.flag("OverlayTopBar")
}
// Solve the same fit constraints as App::layout, accounting for the
// space this strip will reserve. Otherwise a small display at high DPI
// can reserve a whole extra row or column on every layout pass.
fn reservation_dpi(mut area: Rect, allocated: Option<Rect>, edge: i32, system: f32) -> f32 {
    if let Some(r) = allocated {
        area.x = area.x.min(r.x);
        area.y = area.y.min(r.y);
        area.right = area.right.max(r.right);
        area.bottom = area.bottom.max(r.bottom);
    }
    let column = if vertical(edge) { RAIL } else { 0 };
    let row = if vertical(edge) { 0 } else { STRIP };
    system
        .min((area.w() - 16) as f32 / (980 + column) as f32)
        .min((area.h() - 16) as f32 / (690 + row) as f32)
        .max(0.45)
}
fn strip(area: Rect, edge: i32, size: i32) -> Rect {
    let w = size.min(area.w());
    let h = size.min(area.h());
    match edge {
        LEFT => rect(area.x, area.y, w, area.h()),
        RIGHT => rect(area.right - w, area.y, w, area.h()),
        BOTTOM => rect(area.x, area.bottom - h, area.w(), h),
        _ => rect(area.x, area.y, area.w(), h),
    }
}
fn exclude(mut area: Rect, bar: Rect, edge: i32) -> Rect {
    match edge {
        LEFT => area.x = area.x.max(bar.right),
        RIGHT => area.right = area.right.min(bar.x),
        BOTTOM => area.bottom = area.bottom.min(bar.y),
        _ => area.y = area.y.max(bar.bottom),
    }
    area
}
#[cfg(native_test)]
fn attach(area: Rect, edge: i32, anchor: Rect, dpi: f32) -> Rect {
    attach_card(area, edge, anchor, dpi, 316, 246)
}
fn attach_card(area: Rect, edge: i32, anchor: Rect, dpi: f32, width: i32, height: i32) -> Rect {
    let px = |v| scale(v, dpi);
    let (w, h, g) = (px(width), px(height), px(7));
    let cx = anchor.x + (anchor.w() - w) / 2;
    let cy = anchor.y + (anchor.h() - h) / 2;
    let (x, y) = match edge {
        LEFT => (anchor.right + g, cy),
        RIGHT => (anchor.x - w - g, cy),
        BOTTOM => (cx, anchor.y - h - g),
        _ => (cx, anchor.bottom + g),
    };
    rect(
        x.clamp(area.x + g, (area.right - w - g).max(area.x + g)),
        y.clamp(area.y + g, (area.bottom - h - g).max(area.y + g)),
        w,
        h,
    )
}

// Read the repr(C) state returned by the existing native appbar ABI. Keep
// all Explorer calls in that implementation, including ownership/release.
#[repr(C)]
struct Allocation {
    owner: H,
    requested: Rect,
    allocated: Rect,
}
const _: () = assert!(
    std::mem::size_of::<Allocation>() == std::mem::size_of::<appbar::State>()
        && std::mem::align_of::<Allocation>() == std::mem::align_of::<appbar::State>()
);
#[derive(Default)]
struct Reservation {
    shell: H,
    edge: i32,
    state: appbar::State,
}
impl Reservation {
    fn allocation(&self) -> Option<Rect> {
        let value = unsafe { &*std::ptr::addr_of!(self.state).cast::<Allocation>() };
        (value.owner != 0).then_some(value.allocated)
    }
    fn release(&mut self) {
        if self.allocation().is_some() && self.shell == unsafe { GetShellWindow() } {
            unsafe {
                appbar::qige_appbar_reserve(
                    &mut self.state,
                    None,
                    0,
                    self.edge as u32,
                    &appbar::Rect::default(),
                    0,
                );
            }
        }
        *self = Self::default();
    }
    fn update(&mut self, owner: H, side: i32, dpi: f32) {
        let shell = unsafe { GetShellWindow() };
        if self.shell != shell {
            // Registrations are lost with Explorer. Do not release a stale
            // owner in a newly created shell.
            unsafe {
                appbar::qige_appbar_event(&mut self.state, None, side as u32, 1, 0, 1);
            }
        } else if self.edge != side {
            self.release();
        }
        self.edge = side;
        self.shell = shell;
        if shell == 0 || owner == 0 {
            return;
        }
        let screen = unsafe { std::mem::transmute::<Rect, appbar::Rect>(desktop()) };
        unsafe {
            appbar::qige_appbar_reserve(
                &mut self.state,
                None,
                owner,
                side as u32,
                &screen,
                scale(thickness(side), dpi),
            );
        }
    }
}
#[derive(Default)]
pub(super) struct BarLayout {
    reservation: Reservation,
    axis: Axis,
    slots: Vec<Tile>,
    hidden: Vec<Action>,
    packed: bool,
    near: i32,
    far: i32,
    moving: Option<Point>,
    guide: H,
    target: Option<i32>,
    polling: bool,
}
impl App {
    pub(super) fn bar_edge(&self) -> i32 {
        edge(self.root.cfg())
    }
    pub(super) fn bar_reserve(&mut self) {
        if self.testing {
            return;
        }
        // A draft can preview any edge without changing the system work area.
        let saved = self.backup.as_ref().unwrap_or(&self.root).cfg();
        if self.alongside || !reserve_enabled(saved) {
            self.bar_layout.reservation.release();
            return;
        }
        if self.backup.is_some() && self.bar_layout.reservation.allocation().is_none() {
            return;
        }
        if alongside() {
            self.bar_layout.reservation.release();
            return;
        }
        let side = edge(saved);
        let lease = &mut self.bar_layout.reservation;
        let dpi =
            reservation_dpi(workarea(), lease.allocation(), side, unsafe { GetDpiForSystem() } as f32 / 96.);
        lease.update(self.windows[BAR], side, dpi);
    }
    pub(super) fn bar_release(&mut self) {
        self.cancel_bar_drag();
        self.bar_layout.reservation.release();
    }
    fn bar_area(&self, mut area: Rect) -> Rect {
        if self.alongside {
            area.y += scale(48, self.dpi);
        }
        area
    }
    pub(super) fn bar_bounds(&self, area: Rect) -> Rect {
        let side = self.bar_edge();
        let lease = &self.bar_layout.reservation;
        if lease.edge == side {
            if let Some(r) = lease.allocation() {
                return r;
            }
        }
        strip(self.bar_area(area), side, scale(thickness(side), self.dpi))
    }
    pub(super) fn bar_avoid(&self, area: Rect) -> Rect {
        // The top bar belongs to the primary monitor. A dock or an island
        // pinned to another monitor keeps that monitor's own work area.
        if area.right <= self.screen.x
            || area.x >= self.screen.right
            || area.bottom <= self.screen.y
            || area.y >= self.screen.bottom
        {
            return area;
        }
        let base = self.bar_area(area);
        if self.root.cfg().flag("ShowTopBar") {
            exclude(base, self.bar_bounds(area), self.bar_edge())
        } else {
            base
        }
    }
    pub(super) fn bar_status_bounds(&self) -> Rect {
        self.bar_card_bounds(316, self.status_height())
    }
    pub(super) fn bar_card_bounds(&self, width: i32, height: i32) -> Rect {
        let b = bounds(self.windows[BAR]);
        let anchor = self.status_anchor();
        let find = |action| self.hits[BAR].iter().find(|(_, a)| *a == action).map(|(r, _)| *r);
        let target = find(anchor)
            .or_else(|| find(self.hover[BAR]))
            .map(|r| {
                let r = r.scaled(self.dpi);
                rect(b.x + r.x, b.y + r.y, r.w(), r.h())
            })
            .unwrap_or(b);
        attach_card(self.screen, self.bar_edge(), target, self.dpi, width, height)
    }
    pub(super) fn bar_overflow(&self) -> Vec<Action> {
        self.bar_layout.hidden.iter().copied().filter(|&a| self.bar_app(a).is_some()).collect()
    }
}

include!("bar_order.rs");
include!("bar_strip.rs");
include!("bar_drag.rs");
#[cfg(native_test)]
include!("bar_layout_test.rs");
