// Drag in client DIP. Map a side rail to a single ascending axis so the
// caret and drop use identical logic in both orientations.
#[derive(Clone, Copy)]
struct Insertion {
    far: bool,
    before: Option<Action>,
    at: i32,
}
fn tile(a: Action) -> bool {
    matches!(a, A::Task(_) | A::Pin(_))
}
impl BarLayout {
    fn insertion(&self, from: Action, p: Point, split: bool) -> Option<Insertion> {
        let axis = self.axis;
        let pos = axis.along(p);
        let cross = axis.cross(p);
        if pos < 0 || pos > axis.len || cross < -12 || cross > axis.depth + 12 {
            return None;
        }
        let mut far = pos >= axis.len / 2;
        if self.packed {
            // A long group can spill past the midpoint. Use the actual
            // visible neighbour for an in-group reorder in that case.
            if let Some(t) = self.slots.iter().find(|t| tile(t.action) && t.rect.inside(p)) {
                // A slight drag inside the same icon must not send the last
                // item across the group boundary or into the overflow menu.
                if t.action == from {
                    return None;
                }
                if split {
                    far = t.right;
                }
            }
        }
        if split && far != matches!(from, A::Pin(_)) {
            return None;
        }
        let mut gap = if far { self.far } else { self.near };
        let mut before = None;
        for t in &self.slots {
            if (split || !self.packed) && t.right != far {
                continue;
            }
            let (start, end) = (axis.start(t.rect), axis.end(t.rect));
            if t.action == from {
                continue;
            }
            if pos < (start + end) / 2 || t.action == A::More {
                before = (t.action != A::More).then_some(t.action);
                if self.packed && !split {
                    far = t.right;
                }
                gap = start;
                break;
            }
            gap = end;
            if self.packed && !split && t.right {
                far = true;
            }
        }
        // The single More button may belong to the other group. The gap
        // after our last visible item is still before our first hidden one.
        if before.is_none() {
            before = self.hidden.iter().copied().find(|&a| !split || matches!(a, A::Pin(_)) == far);
        }
        Some(Insertion { far, before, at: gap.clamp(1, (axis.len - 2).max(1)) })
    }
    fn stop_guide(&mut self) {
        self.target = None;
        if self.guide != 0 {
            unsafe {
                DestroyWindow(self.guide);
            }
            self.guide = 0;
        }
    }
}
fn nearest(screen: Rect, p: Point) -> Option<i32> {
    screen.inside(p).then(|| unsafe {
        qige_edge(
            (p.x - screen.x) as f64,
            (p.y - screen.y) as f64,
            (screen.right - p.x) as f64,
            (screen.bottom - p.y) as f64,
        )
    })
}
impl App {
    pub(super) fn bar_reorder(&mut self, from: Action, to: Action, p: Point) -> bool {
        if !self.on_bar() || !tile(from) {
            return false;
        }
        let split = self.split_bar();
        // A drop over the original slot cancels the gesture. Releases beyond
        // a physical end of the strip still use that end's manual group, even
        // when an earlier layout left a nonempty slot map.
        let drop = self.bar_layout.insertion(from, p, split).or_else(|| {
            if self.bar_layout.slots.iter().any(|t| t.action == from && t.rect.inside(p)) {
                return None;
            }
            let b = client(self.windows[BAR]);
            let axis = Axis::new(
                vertical(self.bar_edge()),
                scale(b.w(), 1. / self.dpi),
                scale(b.h(), 1. / self.dpi),
            );
            (!split).then_some(Insertion {
                far: axis.along(p) >= axis.len / 2,
                before: tile(to).then_some(to),
                at: 0,
            })
        });
        let Some(ins) = drop else { return false };
        if let A::Pin(src) = from {
            if !split || !ins.far || src >= self.root.pins().len() {
                return false;
            }
            let pins = self.root.options().field("DockPins").edit();
            let dst = match ins.before {
                Some(A::Pin(idx)) => idx.min(pins.len()),
                _ => pins.len(),
            };
            let dst = dst.saturating_sub(usize::from(src < dst));
            if dst == src {
                return false;
            }
            let pin = pins.remove(src);
            pins.insert(dst, pin);
            redraw(self.windows[DOCK]);
            return true;
        }
        let A::Task(i) = from else { return false };
        let Some(task) = self.tasks.get(i) else { return false };
        let mut order = self.ordering();
        let key = &task.path;
        let before = match ins.before {
            Some(A::Task(idx)) => self.tasks.get(idx).map(|t| &t.path),
            _ => None,
        };
        if before.is_some_and(|v| key.eq_ignore_ascii_case(v)) {
            return false;
        }
        let far = if split {
            if ins.far {
                return false;
            }
            // Split mode presents the two manual groups as a single list.
            // Keep their stored boundary, inserting beside the chosen neighbour.
            before.map_or_else(
                || order[1].iter().any(|v| self.tasks.iter().any(|t| t.path.eq_ignore_ascii_case(v))),
                |b| order[1].iter().any(|v| v.eq_ignore_ascii_case(b)),
            )
        } else {
            ins.far
        };
        for group in &mut order {
            group.retain(|v| !v.eq_ignore_ascii_case(key));
        }
        let group = &mut order[usize::from(far)];
        let index = group
            .iter()
            .position(|v| before.is_some_and(|key| v.eq_ignore_ascii_case(key)))
            .unwrap_or(group.len());
        group.insert(index, key.clone());
        let active = Active::index(&self.tasks);
        for (name, items) in ["Left", "Right"].into_iter().zip(order) {
            self.root
                .options()
                .field("TopBarOrder")
                .set(name, Value::list(items.into_iter().map(|v| active.save(v)).collect()));
        }
        true
    }
    fn bar_ghost(&mut self, c: &Canvas) {
        let Some((BAR, from, _)) = self.drag else { return };
        let Some(p) = self.bar_layout.moving else { return };
        if !tile(from) {
            return;
        }
        let Some(ins) = self.bar_layout.insertion(from, p, self.split_bar()) else { return };
        let axis = self.bar_layout.axis;
        let pos = axis.along(p);
        let center = axis.depth / 2;
        let (r, mark) = if axis.side {
            (rect(center - 11, pos - 11, 22, 22), rect(center - 13, ins.at - 1, 26, 3))
        } else {
            (rect(pos - 11, center - 11, 22, 22), rect(ins.at - 1, center - 13, 3, 26))
        };
        if let Some((path, _)) = self.bar_app(from) {
            let target = path.to_owned();
            c.tint(r.inset(-3), 8, 0x294866, 236);
            surfaces::icon(c, &mut self.worker, r, &target, None);
        }
        c.fill(mark, 1, self.animation.bar_colors.map_or(WHITE, |(_, ink)| ink));
    }
    fn bar_target(&self, p: Point) -> Option<i32> {
        let b = bounds(self.windows[BAR]);
        let pt = Point { x: b.x + scale(p.x, self.dpi), y: b.y + scale(p.y, self.dpi) };
        nearest(if self.testing { self.screen } else { desktop() }, pt)
    }
    fn show_guide(&mut self, target: Option<i32>) {
        if self.bar_layout.target == target {
            return;
        }
        self.bar_layout.target = target;
        if self.testing {
            return;
        }
        let Some(side) = target else {
            self.bar_layout.stop_guide();
            return;
        };
        let px = |n| scale(n, self.dpi);
        let area = self.screen;
        let (w, h, g) = (px(170), px(40), px(12));
        let x = match side {
            LEFT => area.x + g,
            RIGHT => area.right - w - g,
            _ => area.x + (area.w() - w) / 2,
        };
        let y = match side {
            TOP => area.y + g,
            BOTTOM => area.bottom - h - g,
            _ => area.y + (area.h() - h) / 2,
        };
        let target = rect(x, y, w, h);
        if self.bar_layout.guide == 0 {
            // Nonactivating click-through tool window, alive only during
            // a user drag. Draw a static cue, including in reduced motion.
            self.bar_layout.guide = unsafe {
                CreateWindowExW(
                    0x080800a8,
                    wide("STATIC").as_ptr(),
                    std::ptr::null(),
                    0x80000000,
                    x,
                    y,
                    w,
                    h,
                    0,
                    0,
                    GetModuleHandleW(std::ptr::null()),
                    0,
                )
            };
        }
        let guide = self.bar_layout.guide;
        if guide == 0 {
            return;
        }
        position(guide, target, px(12), true);
        if let Some(c) = Canvas::create(guide, self.dpi, &self.fonts, true) {
            let name = ["左侧", "顶部", "右侧", "底部"][side as usize];
            let b = rect(0, 0, c.w, c.h);
            c.tint(b, 12, 0x1a2d49, 245);
            c.center(b, &format!("松开停靠到{name}"), 14, WHITE);
        }
        show(guide, false);
    }
    fn stop_bar_timer(&mut self) {
        if self.bar_layout.polling {
            unsafe {
                KillTimer(self.windows[BAR], TIMER);
            }
            self.bar_layout.polling = false;
        }
    }
    fn cancel_bar_drag(&mut self) {
        self.stop_bar_timer();
        self.bar_layout.stop_guide();
        if matches!(self.drag, Some((BAR, _, _))) {
            self.drag = None;
            if !self.testing && unsafe { GetCapture() } == self.windows[BAR] {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
        if self.bar_layout.moving.take().is_some() {
            redraw(self.windows[BAR]);
        }
    }
    fn finish_bar_drag(&mut self, from: Action, p: Point) {
        self.cancel_bar_drag();
        if tile(from) {
            if self.bar_layout.insertion(from, p, self.split_bar()).is_some() {
                let to = self.hit(BAR, p);
                self.reorder(BAR, from, to, p);
            }
        } else if let Some(side) = self.bar_target(p) {
            if side != self.bar_edge() {
                self.root.options().set("TopBarEdge", side);
                if self.backup.is_none() && !self.testing {
                    self.persist();
                }
                self.layout();
                redraw(self.windows[PREFS]);
            }
        }
    }
    pub(super) fn bar_pointer(&mut self, id: u32, p: Point) -> bool {
        if id == 0x201 {
            self.cancel_bar_drag();
            if !self.testing {
                self.bar_layout.polling = unsafe { SetTimer(self.windows[BAR], TIMER, 16, 0) } != 0;
            }
            return false;
        }
        if id == 0x113 && self.bar_layout.polling {
            self.poll_bar_drag();
            return true;
        }
        let Some((BAR, from, start)) = self.drag else { return false };
        match id {
            0x205 | 0x215 => {
                let moving = self.bar_layout.moving.is_some();
                self.cancel_bar_drag();
                return moving;
            }
            0x200 | 0x202 => {}
            _ => return false,
        }
        if id == 0x202 {
            self.stop_bar_timer();
        }
        if self.bar_layout.moving.is_none() && (p.x - start.x).abs() < 4 && (p.y - start.y).abs() < 4 {
            return false;
        }
        if id == 0x202 {
            self.finish_bar_drag(from, p);
        } else if self.bar_layout.moving != Some(p) {
            self.bar_layout.moving = Some(p);
            if tile(from) {
                redraw(self.windows[BAR]);
            } else {
                self.show_guide(self.bar_target(p));
            }
            if !self.testing {
                unsafe {
                    SetCursor(LoadCursorW(0, if tile(from) { 32649 } else { 32646 }));
                }
            }
        }
        true
    }
    fn poll_bar_drag(&mut self) {
        if self.testing || !self.bar_layout.polling {
            return;
        }
        if !matches!(self.drag, Some((BAR, _, _)))
            || !visible(self.windows[BAR])
            || unsafe { GetAsyncKeyState(27) } < 0
        {
            self.cancel_bar_drag();
            return;
        }
        let pt = cursor();
        let b = bounds(self.windows[BAR]);
        let p = Point { x: scale(pt.x - b.x, 1. / self.dpi), y: scale(pt.y - b.y, 1. / self.dpi) };
        let key = if unsafe { GetSystemMetrics(23) } != 0 { 2 } else { 1 };
        if unsafe { GetAsyncKeyState(key) } < 0 {
            self.bar_pointer(0x200, p);
        } else if !self.bar_pointer(0x202, p) {
            // Preserve an ordinary click for the main dispatcher. When
            // capture was lost, there is no matching button-up to wait for.
            if unsafe { GetCapture() } != self.windows[BAR] {
                self.cancel_bar_drag();
            }
        }
    }
    pub(super) fn bar_drag_tick(&mut self) {
        if self.testing {
            return;
        }
        if !visible(self.windows[BAR]) && self.bar_layout.polling {
            self.cancel_bar_drag();
        }
        let lease = &self.bar_layout.reservation;
        if self.tick % 10 == 0
            && !self.alongside
            && self.backup.is_none()
            && reserve_enabled(self.root.cfg())
            && (unsafe { GetShellWindow() } != lease.shell || lease.allocation().is_none())
        {
            self.layout();
        }
    }
}
