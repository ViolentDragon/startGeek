// Segoe MDL2 icons and Microsoft YaHei UI, 13–14 DIP labels, 8 DIP
// end insets. A side rail keeps every glyph upright in an 84 DIP column.
const WHITE: u32 = 0xffffff;
const GLASS: u32 = 0x455872;

#[derive(Clone, Copy, Default, Debug)]
struct Axis {
    side: bool,
    len: i32,
    depth: i32,
}
impl Axis {
    fn new(side: bool, w: i32, h: i32) -> Self {
        Self { side, len: if side { h } else { w }, depth: if side { w } else { h } }
    }
    fn at(self, start: i32, size: i32) -> Rect {
        if self.side {
            rect(0, start, self.depth, size)
        } else {
            rect(start, 0, size, self.depth)
        }
    }
    fn along(self, p: Point) -> i32 {
        if self.side {
            p.y
        } else {
            p.x
        }
    }
    fn cross(self, p: Point) -> i32 {
        if self.side {
            p.x
        } else {
            p.y
        }
    }
    fn start(self, b: Rect) -> i32 {
        if self.side {
            b.y
        } else {
            b.x
        }
    }
    fn end(self, b: Rect) -> i32 {
        if self.side {
            b.bottom
        } else {
            b.right
        }
    }
}
#[derive(Default, Clone, Copy)]
struct Style {
    compact: bool,
    crowded: bool,
    step: i32,
    flags: i32,
    launch: i32,
    weather: i32,
    news: i32,
    date: i32,
    time: i32,
    status: i32,
}
impl Style {
    fn measure(axis: Axis, mut flags: i32, n: i32, meters: impl Fn(i32, bool, i32) -> i32) -> Self {
        let count = |mask: i32| (flags & mask).count_ones() as i32;
        let length = axis.len - 2 * GUTTER;
        let minimum = n.min(3) * 26;
        let mut style = Self::default();
        if axis.side {
            let step = ((length - count(2) * 52 - minimum) / count(0xf7d).max(1)).clamp(22, 36);
            style.step = step;
            style.compact = step < 30;
            style.crowded = true;
        } else {
            let full = count(1) * 82
                + count(1024) * 120
                + count(2048) * 80
                + count(2) * 148
                + count(4) * 64
                + meters(flags, false, 0);
            style.crowded = full + count(2) * 114 + n * 32 > length;
            style.compact = full - count(1024) * 86 - count(2048) * 46 + n * 30 > length;
        }
        for remove in [0, 2048, 1024, 256 | 512, 2, 64, 16, 8, 32, 1, 4] {
            flags &= !remove;
            let size = |bit, wide, small, rail| {
                if flags & bit == 0 {
                    0
                } else if axis.side {
                    rail
                } else if style.compact {
                    small
                } else {
                    wide
                }
            };
            style.launch = size(1, 82, 36, style.step);
            style.weather = size(1024, if style.crowded { 34 } else { 120 }, 34, style.step);
            style.news = size(2048, if style.crowded { 34 } else { 80 }, 34, style.step);
            style.date = size(2, if style.crowded { 148 } else { 262 }, 54, 52);
            style.time = size(4, 64, 60, style.step);
            style.status = meters(flags, style.compact, style.step);
            style.flags = flags;
            let total = style.launch + style.weather + style.news + style.date + style.time + style.status;
            if total + if n > 0 { 26 } else { 0 } <= length {
                break;
            }
        }
        style
    }
}
#[derive(Clone, Copy)]
struct Tile {
    rect: Rect,
    action: Action,
    right: bool,
}
impl BarLayout {
    // A centered clock divides the free track into two spans. If either
    // group outgrows its span, continue in the next one without empty slots.
    fn place(
        &mut self,
        axis: Axis,
        mut start: i32,
        mut end: i32,
        clock: i32,
        align: i32,
        sides: &[Vec<Action>; 2],
        split: bool,
    ) -> i32 {
        self.axis = axis;
        self.slots.clear();
        self.hidden.clear();
        let [left, right] = sides.each_ref().map(Vec::len);
        let total = left + right;
        let free = (end - start - clock).max(0);
        let pitch = (free / (total as i32).max(1)).clamp(26, 32);
        let mid = axis.len / 2;
        let mut center = ((axis.len - clock) / 2).clamp(start, (end - clock).max(start));
        let mut cut = clock > 0;
        match align {
            1 => {
                center = start;
                start += clock;
                cut = false;
            }
            2 => {
                end -= clock;
                center = end;
                cut = false;
            }
            _ => {}
        }
        let mut head = if cut { center } else { end };
        let mut tail = if cut { center + clock } else { start };
        if cut
            && (head - start) / pitch + (end - tail) / pitch < free / pitch
            && total as i32 >= (free / pitch)
        {
            // Recover a slot lost to rounding on both sides of the clock.
            let snapped = start + ((center - start + pitch / 2) / pitch).min(free / pitch) * pitch;
            center = snapped;
            head = center;
            tail = center + clock;
        }
        let count_a = (head - start).max(0) / pitch;
        let count_b = if cut { (end - tail).max(0) / pitch } else { 0 };
        let capacity = (count_a + count_b) as usize;
        self.near = start;
        self.far = end;
        self.packed = left as i32 * pitch > (head.min(mid) - start).max(0)
            || right as i32 * pitch > (end - tail.max(mid)).max(0);
        let mut index = 0;
        let more = total > capacity;
        let shown = capacity.saturating_sub(usize::from(more));
        let reserve = if more && split { right.min(shown.div_ceil(2)) } else { 0 };
        let a = left.min(shown.saturating_sub(reserve));
        let b = right.min(shown - a);
        let mut add = |action: Action, far: bool| {
            let pos = if !self.packed && far {
                end - (total - index) as i32 * pitch
            } else if index < count_a as usize {
                start + index as i32 * pitch
            } else {
                tail + (index as i32 - count_a) * pitch
            };
            self.slots.push(Tile { rect: axis.at(pos, pitch), action, right: far });
            index += 1;
        };
        for &item in &sides[0][..a] {
            add(item, false);
        }
        for &item in &sides[1][..b] {
            add(item, true);
        }
        if more && capacity > 0 {
            add(A::More, b > 0 || a == left);
        }
        self.hidden.extend_from_slice(&sides[0][a..]);
        self.hidden.extend_from_slice(&sides[1][b..]);
        center
    }
}

fn shifted(b: Rect) -> Rect {
    rect(b.x + 1, b.y + 1, b.w(), b.h())
}
impl App {
    pub(super) fn draw_bar(
        &mut self,
        c: &Canvas,
        hits: &mut Hits,
        widget_icon: fn(&Canvas, Rect, u32, i32, u32),
    ) {
        let side = vertical(self.bar_edge());
        let colors = self.animation.bar_colors;
        let fg = colors.map_or(WHITE, |(_, fg)| fg);
        let clear = colors.is_none() && self.root.cfg().flag("ClearTopBar");
        let title = |c: &Canvas, b: Rect, value: &str, size: i32, clear: bool| {
            if clear {
                c.center(shifted(b), value, size, 0x1e2c40);
            }
            c.center_bold(b, value, size, fg);
        };
        let axis = Axis::new(side, c.w, c.h);
        let sides = self.bar_items();
        let count = sides.iter().map(Vec::len).sum::<usize>() as i32;
        let style = Style::measure(axis, self.bar_flags(), count, |mask, small, step| {
            if step == 0 {
                self.indicator_width(mask, small)
            } else {
                self.rail_count(mask) * step
            }
        });
        let mut style = style;
        let weather = if style.weather > 0 { self.weather_label() } else { String::new() };
        if !side && !style.crowded && (style.weather > 0 || style.news > 0) {
            let available = axis.len
                - 2 * GUTTER
                - style.launch
                - style.weather
                - style.date
                - style.time
                - style.status
                - count * 32;
            let extra = if style.weather > 0 {
                let target = (c.semibold_width(&weather, 13) + 38).clamp(style.weather, 196);
                (available - style.news).clamp(0, target - style.weather)
            } else {
                0
            };
            style.weather += extra;
            if style.news > 0 {
                let target = (c.semibold_width(self.top_headline(), 13) + 38).clamp(style.news, 370);
                style.news = (available - extra).clamp(style.news, target);
            }
        }
        // Fully zero alpha would let mouse input pass to the desktop.
        // One alpha unit preserves the transparent drag target.
        if let Some((bg, _)) = colors {
            c.background(None, bg);
            c.mark_backdrop(0, 255);
        } else {
            c.tint(rect(0, 0, c.w, c.h), 0, WHITE, if clear { 1 } else { 22 });
        }
        let end = self.indicators(c, hits, style.flags, axis.len - GUTTER, style.compact, style.step);
        let mut begin = GUTTER;
        for (width, action, glyph, label) in [
            (style.launch, A::Panel, 0xe80a, "应用"),
            (style.weather, A::Widget(0), 0xe753, "天气"),
            (
                style.news,
                A::Widget(1),
                0xe900,
                if side || style.news < 110 { "新闻" } else { self.top_headline() },
            ),
        ] {
            if width <= 0 {
                continue;
            }
            let b = axis.at(begin, width);
            self.bar_highlight(
                c,
                b,
                action,
                action == A::Panel && visible(self.windows[PANEL]) || self.widget_open(action),
            );
            let text = b.w() >= if action == A::Panel { 64 } else { 68 };
            let icon = if text { rect(b.x + 2, b.y, 29, b.h()) } else { b };
            if clear {
                widget_icon(c, shifted(icon), glyph, 16, 0x1e2c40);
            }
            widget_icon(c, icon, glyph, 16, fg);
            if text {
                let label = if action == A::Widget(0) {
                    if side || b.w() < 110 {
                        weather
                            .split_whitespace()
                            .find(|word| word.contains('°'))
                            .unwrap_or("天气")
                            .trim_end_matches('C')
                    } else {
                        &weather
                    }
                } else {
                    label
                };
                let r = rect(b.x + 31, b.y, b.w() - 34, b.h());
                let size = 13;
                if clear {
                    c.semibold(shifted(r), label, size, 0x1e2c40);
                }
                c.semibold(r, label, size, fg);
            }
            hits.push((b, action));
            begin += width;
        }
        let clock = style.date + style.time;
        let pos = self.root.cfg().num("TopBarClock", 0);
        let split = self.split_bar();
        let at = self.bar_layout.place(axis, begin, end, clock, pos, &sides, split);
        if clock > 0 {
            let t = time();
            if style.date > 0 {
                let b = axis.at(at, style.date);
                let a = A::Widget(2);
                self.bar_highlight(c, b, a, self.widget_open(a));
                hits.push((b, a));
                if side {
                    title(c, rect(1, at, c.w - 2, 17), &format!("{}年", t.year), 12, clear);
                    title(c, rect(1, at + 16, c.w - 2, 19), &format!("{}月{}日", t.month, t.day), 13, clear);
                    title(
                        c,
                        rect(1, at + 34, c.w - 2, 17),
                        self.lunar_label().trim_start_matches("农历"),
                        11,
                        clear,
                    );
                } else {
                    let date = if style.compact {
                        format!("{}/{}", t.month, t.day)
                    } else {
                        format!("{}年{}月{}日", t.year, t.month, t.day)
                    };
                    let lunar = if style.crowded { String::new() } else { self.lunar_label() };
                    if lunar.is_empty() {
                        title(c, b, &date, 13, clear);
                    } else {
                        let day = rect(b.x, b.y, 118, b.h());
                        title(c, day, &date, 13, clear);
                        let moon = rect(day.right, b.y, b.right - day.right, b.h());
                        let label = format!("（{lunar}）");
                        if clear {
                            c.text(shifted(moon), &label, 12, 0x091830);
                        }
                        c.text(moon, &label, 12, fg);
                    }
                }
            }
            if style.time > 0 {
                let b = axis.at(at + style.date, style.time);
                let a = A::Indicator(indicators::CLOCK);
                self.bar_highlight(c, b, a, self.status_anchor() == a && visible(self.windows[STATUS]));
                hits.push((b, a));
                title(
                    c,
                    axis.at(at + style.date, style.time),
                    &format!("{:02}:{:02}", t.hour, t.minute),
                    14,
                    clear,
                );
            }
        }
        let mut badges = 0u128;
        let foreground = if split && !self.testing { unsafe { GetForegroundWindow() } } else { 0 };
        let moving = self.bar_layout.moving.and_then(|_| self.drag.map(|(_, a, _)| a));
        for tile in &self.bar_layout.slots {
            let Tile { rect: b, action, .. } = *tile;
            let h = self.hover[BAR] == action;
            let center = Point { x: b.x + b.w() / 2, y: b.y + b.h() / 2 };
            let image = rect(center.x - 11, center.y - 11, 22, 22);
            if action == A::More {
                if h {
                    c.tint(b.inset(1), 8, fg, 46);
                }
                c.glyph(b, 0xe712, 17, fg);
                if self
                    .bar_layout
                    .hidden
                    .iter()
                    .any(|&a| self.bar_app(a).and_then(|(_, i)| i).is_some_and(|i| self.task_unread(i)))
                {
                    c.fill(rect(image.right - 4, image.y - 1, 8, 8), 4, 0xf24962);
                }
                hits.push((b, action));
                continue;
            }
            let (path, task) = match action {
                A::Task(i) => (self.tasks[i].path.as_str(), Some(i)),
                A::Pin(i) => {
                    let path = self.root.pins()[i].string();
                    let target = self.worker.target(path);
                    (path, self.tasks.iter().position(|t| t.path.eq_ignore_ascii_case(target)))
                }
                _ => continue,
            };
            let active = foreground != 0
                && task.is_some_and(|i| {
                    self.tasks[i].windows.contains(&foreground) && unsafe { IsIconic(foreground) == 0 }
                });
            if h || active {
                c.tint(b.inset(1), 8, fg, if h { 53 } else { 33 });
            }
            surfaces::icon(c, &mut self.worker, image, path, None);
            if Some(action) == moving {
                c.tint(image, 4, GLASS, 132);
            }
            if let Some(i) = task.filter(|&i| self.task_unread(i)) {
                badges |= 1u128 << i.min(127);
                let alpha = self.effects.dim();
                if alpha > 0 {
                    c.tint(image, 0, GLASS, alpha);
                }
                c.fill(rect(image.right - 5, image.y - 2, 9, 9), 5, 0xf24962);
            }
            if task.is_some_and(|i| split || self.tasks[i].windows.len() > 1) {
                let w = if active { 16 } else { 10 };
                let r = if side {
                    rect(if self.bar_edge() == LEFT { b.right - 6 } else { 4 }, center.y - w / 2, 2, w)
                } else {
                    rect(center.x - w / 2, if self.bar_edge() == BOTTOM { 2 } else { b.bottom - 4 }, w, 2)
                };
                c.fill(r, 1, if active && colors.is_none() { 0x87dcff } else { fg });
            }
            hits.push((b, action));
        }
        self.bar_ghost(c);
        self.mark_cues(BAR, badges);
    }
}
