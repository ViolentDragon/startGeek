// TopBarCalendar.cs keeps the selected day separate from the schedule editor.
#[derive(Default)]
struct BarCalendar {
    date: Date,
    mode: usize,
    browse: i32,
    scroll: usize,
}
impl BarCalendar {
    fn select(&mut self, date: Date) {
        self.date = date;
        self.browse = date.year;
        self.mode = 0;
        self.scroll = 0;
    }
    fn year_start(&self) -> i32 {
        1901 + (self.browse - 1901) / 12 * 12
    }
    fn cell(&self, i: i32) -> Option<Date> {
        let first = Date { day: 1, ..self.date }.index();
        Date::from_index(first - first % 7 + i)
    }
    fn go(&mut self, id: usize, today: Date) {
        match id {
            TODAY => self.select(today),
            MONTH | YEAR => {
                if self.mode == 0 || self.mode == id {
                    self.browse = self.date.year;
                }
                self.mode = if self.mode == id { 0 } else { id };
            }
            PRIOR | NEXT => {
                let step = if id == PRIOR { -1 } else { 1 };
                if self.mode == 0 {
                    self.select(self.date.month(step));
                } else {
                    self.browse =
                        (self.browse + step * if self.mode == YEAR { 12 } else { 1 }).clamp(1901, 2100);
                }
            }
            CHOICE..CELL if id < CHOICE + 12 => {
                let i = (id - CHOICE) as i32;
                if self.mode == YEAR && self.year_start() + i <= 2100 {
                    self.browse = self.year_start() + i;
                    self.mode = MONTH;
                } else if self.mode == MONTH {
                    self.select(Date { year: self.browse, month: i + 1, ..self.date }.clipped());
                }
            }
            CELL..EVENT if id < CELL + 42 => {
                if let Some(day) = self.cell((id - CELL) as i32) {
                    self.select(day);
                }
            }
            _ => {}
        }
    }
}
impl App {
    pub(super) fn open_bar_calendar(&mut self) {
        if !self.widget_open(A::Widget(CALENDAR)) {
            self.calendar_tick();
            self.widgets.bar_calendar.select(self.widgets.today);
        }
        self.toggle_bar_calendar();
    }
    pub(super) fn calendar_state(&self) -> String {
        let day = self.widgets.bar_calendar.date.index() as usize % 7;
        format!("星期{}", ["一", "二", "三", "四", "五", "六", "日"][day])
    }
    fn bar_agenda(&self) -> Vec<&Event> {
        let mut rows: Vec<_> =
            self.widgets.events().iter().filter(|e| e.matches(self.widgets.bar_calendar.date)).collect();
        rows.sort_by_key(|e| e.minute - e.ahead * 1440);
        rows
    }
    fn agenda_capacity(&self) -> usize {
        (((self.screen.h() as f32 / self.dpi) as i32 - 562) / 39).clamp(1, 12) as usize
    }
    pub(super) fn calendar_height(&self) -> i32 {
        510 + 39 * self.bar_agenda().len().min(self.agenda_capacity()) as i32
    }
    pub(super) fn calendar_command(&mut self, id: usize) {
        if !self.widget_open(A::Widget(CALENDAR)) {
            return;
        }
        if id == NEW || id >= EVENT {
            self.close_bar_calendar();
            if self.widgets.draft.is_some() {
                if self.open_auxiliary(WIDGETS) && self.widgets.mode != CALENDAR {
                    self.widget_action(CALENDAR);
                }
                return;
            }
            if !self.open_auxiliary(WIDGETS) {
                return;
            }
            self.widget_action(CALENDAR);
            self.widgets.select(self.widgets.bar_calendar.date);
            self.widget_action(id);
            return;
        }
        self.widgets.bar_calendar.go(id, self.widgets.today);
        self.place_status();
        redraw(self.windows[STATUS]);
    }
    pub(super) fn calendar_wheel(&mut self, delta: i32) {
        if !self.widget_open(A::Widget(CALENDAR)) {
            return;
        }
        let last = self.bar_agenda().len().saturating_sub(self.agenda_capacity());
        if last > 0 {
            let first = &mut self.widgets.bar_calendar.scroll;
            *first = first.saturating_add_signed(delta as isize).min(last);
            redraw(self.windows[STATUS]);
        } else {
            self.calendar_command(if delta > 0 { NEXT } else { PRIOR });
        }
    }
    pub(super) fn calendar_key(&mut self, key: usize) -> bool {
        if !self.widget_open(A::Widget(CALENDAR)) {
            return false;
        }
        match key {
            33 => self.calendar_command(PRIOR),
            34 => self.calendar_command(NEXT),
            36 => self.calendar_command(TODAY),
            37..=40 if self.widgets.bar_calendar.mode == 0 => {
                let cal = &mut self.widgets.bar_calendar;
                if let Some(date) = Date::from_index(cal.date.index() + [-1, -7, 1, 7][key - 37]) {
                    cal.select(date);
                    self.place_status();
                    redraw(self.windows[STATUS]);
                }
            }
            _ => return false,
        }
        true
    }
    pub(super) fn calendar_card(&self, c: &Canvas, hits: &mut Hits) {
        const INK: u32 = 0x142842;
        const WHITE: u32 = 0xffffff;
        const SEASON: u32 = 0x8ef1d7;
        const FESTIVAL: u32 = 0xffe397;
        const SECONDARY: u32 = 0xe1e5f0;
        let cal = &self.widgets.bar_calendar;
        let w = &self.widgets;
        let hot = self.hover[STATUS];
        let start = cal.year_start();
        let end = (start + 11).min(2100);
        let years = cal.mode == YEAR;
        let button = |hits: &mut Hits, b: Rect, id: usize, label: &str, fill: bool, active: bool| {
            let a = A::Widget(id);
            if active {
                c.fill(b, 9, WHITE);
            } else if fill || hot == a {
                c.tint(b, 9, WHITE, if hot == a { 0x32 } else { 0x1f });
            }
            c.center(b, label, 13, if active { INK } else { WHITE });
            hits.push((b, a));
        };
        let back =
            if years { start > 1901 } else { cal.browse > 1901 || cal.mode == 0 && cal.date.month > 1 };
        let forward =
            if years { end < 2100 } else { cal.browse < 2100 || cal.mode == 0 && cal.date.month < 12 };
        for (id, x, glyph, enabled) in [(PRIOR, 15, 0xe76b, back), (NEXT, 195, 0xe76c, forward)] {
            let b = rect(x, 57, 28, 30);
            if enabled {
                if hot == A::Widget(id) {
                    c.tint(b, 9, WHITE, 0x1f);
                }
                hits.push((b, A::Widget(id)));
            }
            c.glyph(b, glyph, 12, if enabled { WHITE } else { 0x8292a3 });
        }
        let year =
            if years { format!("{start} – {end}年  ﹀") } else { format!("{}年  ﹀", cal.browse) };
        button(hits, rect(43, 57, if years { 152 } else { 88 }, 30), YEAR, &year, years, false);
        if !years {
            button(
                hits,
                rect(131, 57, 64, 30),
                MONTH,
                &format!("{}月 ﹀", cal.date.month),
                cal.mode == MONTH,
                false,
            );
        }
        button(hits, rect(253, 57, 48, 30), TODAY, "今天", true, false);
        if cal.mode == 0 {
            for (i, name) in ["一", "二", "三", "四", "五", "六", "日"].iter().enumerate() {
                c.center(rect(14 + i as i32 * 41, 93, 41, 24), name, 11, SECONDARY);
            }
            for i in 0..42 {
                let Some(day) = cal.cell(i) else { continue };
                let x = 14 + i % 7 * 41;
                let y = 118 + i / 7 * 43;
                let b = rect(x, y, 41, 41);
                let action = A::Widget(CELL + i as usize);
                let selected = day == cal.date;
                let today = day == w.today;
                let dim = day.month != cal.date.month && !today;
                let moon = day.lunar();
                let captions = day.events(&moon);
                let caption = captions.into_iter().find(|s| !s.is_empty());
                let label = match caption {
                    Some("北方小年" | "南方小年") => "小年".into(),
                    Some(s) => s.to_owned(),
                    None => moon.short(),
                };
                if selected {
                    c.fill(b, 9, WHITE);
                } else if today {
                    c.box_at(b, 9, 0x344862, SEASON);
                } else if hot == action {
                    c.tint(b, 9, WHITE, 0x1f);
                }
                let ink = if selected {
                    INK
                } else if dim {
                    0x98a7b9
                } else {
                    WHITE
                };
                let sub = if selected || dim {
                    ink
                } else if captions[..5].iter().any(|s| !s.is_empty()) {
                    FESTIVAL
                } else if !moon.term.is_empty() {
                    SEASON
                } else {
                    SECONDARY
                };
                let number = rect(x, y + 1, 41, 20);
                if selected || today {
                    c.center_bold(number, &day.day.to_string(), 14, ink);
                } else {
                    c.center(number, &day.day.to_string(), 14, ink);
                }
                c.center(rect(x, y + 20, 41, 18), &label, 11, sub);
                if w.events().iter().any(|e| e.matches(day)) {
                    c.fill(rect(x + 32, y + 4, 5, 5), 3, if selected { INK } else { SEASON });
                }
                hits.push((b, action));
            }
        } else {
            for i in 0..12 {
                let (value, unit, active) = if years {
                    (start + i, "年", start + i == cal.browse)
                } else {
                    (i + 1, "月", i + 1 == cal.date.month)
                };
                if value > 2100 {
                    continue;
                }
                button(
                    hits,
                    rect(17 + i % 3 * 96, 102 + i / 3 * 70, 90, 53),
                    CHOICE + i as usize,
                    &format!("{value}{unit}"),
                    true,
                    active,
                );
            }
        }
        c.tint(rect(18, 384, 280, 1), 0, 0xcee2ff, 0x29);
        let moon = cal.date.lunar();
        let summary = format!("{} 农历{}", cal.date.label(), moon.label());
        let events =
            cal.date.events(&moon).into_iter().filter(|s| !s.is_empty()).collect::<Vec<_>>().join(" · ");
        c.semibold(rect(19, 393, 205, 20), &summary, 12, WHITE);
        c.text(rect(19, 415, 205, 19), &events, 12, if events == moon.term { SEASON } else { FESTIVAL });
        if matches!(w.calendar, Some(Ok(_))) {
            button(hits, rect(230, 396, 72, 32), NEW, "＋ 日程", true, false);
        }
        let agenda = self.bar_agenda();
        let limit = self.agenda_capacity();
        let first = cal.scroll.min(agenda.len().saturating_sub(limit));
        for (i, e) in agenda.iter().skip(first).take(limit).enumerate() {
            let b = rect(14, 438 + i as i32 * 39, 288, 34);
            button(hits, b, EVENT + e.id as usize, "", true, false);
            let alert = e.alert();
            let width = c.text_width(&alert, 11).min(150) + 3;
            c.text(rect(31, b.y, 246 - width, 34), &e.name, 13, WHITE);
            c.text(rect(285 - width, b.y, width, 34), &alert, 11, SEASON);
        }
    }
}
