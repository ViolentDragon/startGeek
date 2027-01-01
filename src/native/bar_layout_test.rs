// No physical monitor or shell is consulted by this model test. It is
// also exercised with the real renderer on the isolated native test desktop.
pub(super) fn bar_checks() {
    let mut cfg = Value::Nil;
    assert!(!reserve_enabled(&cfg));
    cfg.set("ShowTopBar", true);
    assert!(reserve_enabled(&cfg));
    cfg.set("OverlayTopBar", true);
    assert!(!reserve_enabled(&cfg));
    cfg.set("OverlayTopBar", false);
    assert!(reserve_enabled(&cfg));
    cfg.set("ShowTopBar", false);
    assert!(!reserve_enabled(&cfg));
    let tasks = [r"C:\Apps\Weixin.exe", r"D:\New\QQNT.exe", r"C:\Work\QQ.exe", r"D:\Apps\Slack.exe"]
        .map(|p| Task { path: p.into(), windows: vec![] });
    let active = Active::index(&tasks);
    assert_eq!(active.get("chat:微信"), Some(0));
    assert_eq!(active.get("CHAT:qq"), Some(1));
    assert_eq!(active.save(tasks[0].path.clone()).string(), "chat:微信");
    assert_eq!(active.save(tasks[2].path.clone()).string(), tasks[2].path);
    let mut old = Value::Nil;
    old.set("Left", Value::list(vec!["chat:TIM".into(), "chat:Slack".into()]));
    old.set("Right", Value::list(vec!["chat:qq".into(), "chat:微信".into(), tasks[0].path.clone().into()]));
    let [left, right] = saved_order(&tasks, &old);
    assert_eq!(left, ["chat:TIM", tasks[3].path.as_str(), tasks[2].path.as_str()]);
    assert_eq!(right, [tasks[1].path.as_str(), tasks[0].path.as_str()]);
    let monitor = rect(-1600, -80, 1600, 940);
    for e in 0..4 {
        for dpi in [0.75, 1.0, 1.25, 1.5, 2.0] {
            let b = strip(monitor, e, scale(thickness(e), dpi));
            let room = exclude(monitor, b, e);
            assert_eq!(exclude(room, b, e), room);
            assert_eq!(reservation_dpi(monitor, None, e, dpi), reservation_dpi(room, Some(b), e, dpi));
            let mid = Point { x: b.x + b.w() / 2, y: b.y + b.h() / 2 };
            assert_eq!(nearest(monitor, mid), Some(e));
            let fly = attach(room, e, b, dpi);
            assert!(
                fly.x >= room.x && fly.right <= room.right && fly.y >= room.y && fly.bottom <= room.bottom
            );
            assert!(fly.x >= b.right || fly.right <= b.x || fly.y >= b.bottom || fly.bottom <= b.y);
        }
    }
    assert_eq!(nearest(monitor, Point { x: 500, y: 10 }), None);
    let mut bar = BarLayout::default();
    for side in [false, true] {
        for len in [240, 320, 480, 640, 690, 768, 915, 980, 1024, 1280, 1365, 1920, 2560, 3840] {
            let axis = Axis { side, len, depth: if side { 84 } else { 34 } };
            for flags in [0, 1, 2, 4, 6, 7, 127, 0xf7f] {
                for align in 0..3 {
                    for (left, right) in
                        [(0, 0), (0, 5), (1, 1), (5, 1), (0, 30), (16, 16), (32, 3), (70, 88)]
                    {
                        let groups =
                            [(0..left).map(A::Task).collect(), (left..left + right).map(A::Task).collect()];
                        let plan = Style::measure(axis, flags, (left + right) as i32, |mask, small, step| {
                            [
                                (8, 61, 34),
                                (16, 35, 29),
                                (32, 35, 29),
                                (64, 71, 43),
                                (256, 88, 44),
                                (512, 88, 44),
                            ]
                            .iter()
                            .map(|&(bit, normal, compact)| {
                                if mask & bit == 0 {
                                    0
                                } else if side {
                                    step
                                } else if small {
                                    compact
                                } else {
                                    normal
                                }
                            })
                            .sum()
                        });
                        let (start, end, clock) = (
                            GUTTER + plan.launch + plan.weather + plan.news,
                            len - GUTTER - plan.status,
                            plan.date + plan.time,
                        );
                        assert!(end - start >= clock);
                        for split in [false, true] {
                            let x = bar.place(axis, start, end, clock, align, &groups, split);
                            assert!(x >= start && x + clock <= end);
                            let mut prev = start;
                            let mut actions = bar.hidden.clone();
                            for t in &bar.slots {
                                let (a, b) = (axis.start(t.rect), axis.end(t.rect));
                                assert!(
                                    a >= prev && b <= end && b - a >= 26,
                                    "{side} {len} {flags} {align} {left} {right} {a} {b} {prev} {end}"
                                );
                                assert!(clock == 0 || b <= x || a >= x + clock);
                                if t.action != A::More {
                                    actions.push(t.action);
                                }
                                prev = b;
                            }
                            assert_eq!(actions.len(), left + right);
                            if !bar.hidden.is_empty() {
                                assert!(bar.slots.iter().any(|t| t.action == A::More));
                            }
                        }
                    }
                }
            }
        }
    }
    let list = [vec![A::Task(0), A::Task(1)], vec![A::Task(2)]];
    for side in [false, true] {
        let axis = Axis { side, len: 800, depth: if side { 84 } else { 34 } };
        bar.place(axis, 100, 700, 90, 0, &list, false);
        let point = |v| if side { Point { x: 31, y: v } } else { Point { x: v, y: 20 } };
        assert_eq!(bar.insertion(A::Task(0), point(133), false).unwrap().before, Some(A::Task(1)));
        assert!(bar.insertion(A::Task(0), point(699), false).unwrap().far);
        assert!(bar.insertion(A::Task(0), point(699), true).is_none());
        assert!(bar.insertion(A::Pin(0), point(101), true).is_none());
        assert!(bar.insertion(A::Task(1), point(-1), false).is_none());

        // Eight slots fit. Hold four for pins, three for open apps, and one
        // shared overflow button. A drop after app 2 must keep app 0 visible.
        let crowded = [(0..12).map(A::Task).collect(), (0..10).map(A::Pin).collect()];
        let narrow = Axis { len: 408, ..axis };
        bar.place(narrow, 100, 308, 0, 0, &crowded, true);
        assert!(bar.packed);
        assert_eq!(bar.slots.len(), 8);
        assert_eq!(bar.hidden.first().copied(), Some(A::Task(3)));
        let last = narrow.end(bar.slots[2].rect);
        let drop = bar.insertion(A::Task(0), point(last - 1), true).unwrap();
        assert_eq!(drop.before, Some(A::Task(3)));
        assert_eq!(drop.at, last);
        assert!(!drop.far);
        assert!(bar.insertion(A::Task(2), point(last - 1), true).is_none());
        let pin_end = narrow.end(bar.slots[6].rect);
        let drop = bar.insertion(A::Pin(0), point(pin_end - 1), true).unwrap();
        assert_eq!(drop.before, Some(A::Pin(4)));
        assert!(drop.far);
        assert!(bar.insertion(A::Pin(0), point(last - 1), true).is_none());
    }

    // Feed the native reservation ABI synthetic shell replies, including
    // a failed query and a shell restart. Passing None here would be unsafe.
    unsafe extern "system" fn ok(_: u32, _: *mut appbar::Data) -> usize {
        1
    }
    unsafe extern "system" fn fail(code: u32, _: *mut appbar::Data) -> usize {
        usize::from(code != 2)
    }
    let mut lease = Reservation::default();
    let area = unsafe { std::mem::transmute::<Rect, appbar::Rect>(monitor) };
    for e in 0..4 {
        unsafe {
            assert_eq!(
                appbar::qige_appbar_reserve(&mut lease.state, Some(ok), 123, e as u32, &area, thickness(e)),
                1
            );
            assert_eq!(lease.allocation(), Some(strip(monitor, e, thickness(e))));
            assert_eq!(
                appbar::qige_appbar_reserve(&mut lease.state, Some(fail), 123, e as u32, &area, thickness(e)),
                0
            );
            assert!(lease.allocation().is_none());
            assert_eq!(appbar::qige_appbar_event(&mut lease.state, Some(ok), e as u32, 77, 0, 77), 1);
        }
    }
}
impl App {
    pub(super) fn bar_layout_check(&mut self, base: &Path) {
        assert!(self.testing);
        bar_checks();
        let old = self.root.clone();
        let tasks = std::mem::take(&mut self.tasks);
        let options = self.root.options();
        options.set("ShowTopBar", true);
        options.set("OverlayTopBar", false);
        options.set("TopBarRunningApps", true);
        options.set("TopBarSplitApps", false);
        options.set("TopBarOrder", Value::Nil);
        options.set("TopBarItems", 0xf7f);
        self.tasks = (0..6).map(|i| Task { path: format!("pid:{}", i + 1), windows: vec![0] }).collect();
        let secondary = rect(self.screen.right, 0, 1920, 1080);
        assert_eq!(self.bar_avoid(secondary), secondary);
        for side in [TOP, RIGHT, BOTTOM, LEFT] {
            self.root.options().set("TopBarEdge", side);
            self.root.options().set("ClearTopBar", side == BOTTOM);
            self.layout();
            self.paint(BAR);
            assert!(self.bar_layout.reservation.allocation().is_none());
            let axis = self.bar_layout.axis;
            assert_eq!(axis.side, vertical(side));
            assert_eq!(self.bar_bounds(self.screen), bounds(self.windows[BAR]));
            let mut boxes: Vec<_> = self.hits[BAR].iter().map(|(b, _)| *b).collect();
            boxes.sort_by_key(|&r| axis.start(r));
            assert!(boxes.windows(2).all(|r| axis.end(r[0]) <= axis.start(r[1])));
            assert!(self.hits[BAR].iter().any(|&(_, a)| a == A::Task(0)));
            assert!(self.hits[BAR].iter().any(|&(_, a)| a == A::Indicator(16)));
            let name = ["rail-left", "strip-top", "rail-right", "strip-clear"][side as usize];
            crate::app::check::capture(self, base, BAR, name);
        }
        let axis = self.bar_layout.axis;
        let down = Point { x: axis.depth / 2, y: axis.len - 10 };
        self.drag = Some((BAR, A::Task(0), Point { x: down.x, y: 10 }));
        assert!(self.bar_pointer(0x200, down));
        assert!(self.bar_pointer(0x202, down));
        assert!(self.drag.is_none());
        assert!(self.ordering()[1].iter().any(|p| p == "pid:1"));
        self.root = old;
        self.tasks = tasks;
        self.layout();
        self.paint(BAR);
    }
}
