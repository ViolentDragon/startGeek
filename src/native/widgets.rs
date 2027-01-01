//! Native top-bar cards. Network requests use only the city's explicit text,
//! not Windows location, GPS or any device identifier. Test fixtures are local.
use super::*;
use std::{fs, thread, time::Duration};

include!("bar_calendar.rs");
const WEATHER: usize = 0;
const NEWS: usize = 1;
const CALENDAR: usize = 2;
const REFRESH: usize = 3;
const APPLY: usize = 4;
const PRIOR: usize = 5;
const NEXT: usize = 6;
const TODAY: usize = 7;
const YEAR: usize = 8;
const MONTH: usize = 9;
const NEW: usize = 10;
const SAVE: usize = 11;
const CANCEL: usize = 12;
const REMOVE: usize = 13;
const LUNAR: usize = 14;
const ANNUAL: usize = 15;
const PREV_EVENT: usize = 16;
const NEXT_EVENT: usize = 17;
const PICK_DATE: usize = 18;
const KEEP_DATE: usize = 19;
const KIND: usize = 20;
const HEADLINE: usize = 30;
const CHOICE: usize = 40;
const CELL: usize = 60;
const EVENT: usize = 200;
const TICKS: i64 = 864_000_000_000;
const KINDS: [&str; 3] = ["日程", "生日", "纪念日"];
const TEXT: u32 = 0xf9fafc;
const ACCENT: u32 = 0x84e9c2;
const SUB: u32 = 0xbecadc;
const PLATE: u32 = 0x1f2d40;
const SELECTED: u32 = 0x284648;

#[derive(Default)]
pub(super) struct Widgets {
    island: IslandWeather,
    bar_calendar: BarCalendar,
    mode: usize,
    date: Date,
    today: Date,
    browse: i32,
    choice: usize,
    first: usize,
    calendar: Option<Result<Vec<Event>, ()>>,
    last_minute: Option<i32>,
    draft: Option<Event>,
    picking: Option<Date>,
    edits: [H; 4],
    // Weather and calendar share the first edit control. Preserve even
    // partially typed hours/minutes while another tab owns the controls.
    paused_fields: Option<Box<[String; 4]>>,
    zoom: f32,
    message: &'static str,
    confirm: bool,
    forecast: Option<Forecast>,
    feed: Vec<Headline>,
    headline: usize,
    rotate_at: Option<Instant>,
    city: String,
    pending_city: String,
    weather: Fetch<Forecast>,
    news: Fetch<Vec<Headline>>,
}
#[derive(Default)]
struct IslandWeather {
    city: String,
    pending: String,
    forecast: Option<Forecast>,
    weather: Fetch<Forecast>,
}
impl IslandWeather {
    fn start(&mut self, city: &str) {
        if city != self.city {
            self.city = clean(city, 60);
            self.forecast = None;
            self.weather.next = None;
            self.weather.status = "";
        }
        if self.city.is_empty()
            || self.weather.job.is_some()
            || self.weather.next.is_some_and(|d| d > Instant::now())
        {
            return;
        }
        self.pending.clone_from(&self.city);
        let city = self.city.clone();
        self.weather.start(move || weather(city, crate::update::get_text));
    }
}
struct Fetch<T> {
    job: Option<thread::JoinHandle<Result<T, &'static str>>>,
    next: Option<Instant>,
    status: &'static str,
}
impl<T: Send + 'static> Default for Fetch<T> {
    fn default() -> Self {
        Self { job: None, next: None, status: "" }
    }
}
impl<T: Send + 'static> Fetch<T> {
    fn start(&mut self, action: impl FnOnce() -> Result<T, &'static str> + Send + 'static) {
        if self.job.is_some() || self.next.is_some_and(|t| t > Instant::now()) {
            return;
        }
        self.job = thread::Builder::new().name("widget-fetch".into()).spawn(action).ok();
        self.status =
            if self.job.is_some() { "正在更新…" } else { "暂时无法更新，请稍后重试" };
        self.next = Some(Instant::now() + Duration::from_secs(120));
    }
    fn poll(&mut self, seconds: u64) -> Option<Option<T>> {
        if !self.job.as_ref()?.is_finished() {
            return None;
        }
        let result = self.job.take()?.join().unwrap_or(Err("更新失败，请稍后重试"));
        self.status = result.as_ref().err().copied().unwrap_or("");
        self.next = Some(Instant::now() + Duration::from_secs(if result.is_ok() { seconds } else { 120 }));
        Some(result.ok())
    }
}

fn clean(s: &str, n: usize) -> String {
    s.trim()
        .chars()
        .filter(|c| !c.is_control() && !matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        .take(n)
        .collect()
}
fn encode(s: &str) -> String {
    use std::fmt::Write;
    let mut output = String::new();
    for b in s.bytes() {
        if b.is_ascii_alphanumeric() || b"-_.~".contains(&b) {
            output.push(b as char);
        } else {
            let _ = write!(output, "%{b:02X}");
        }
    }
    output
}
fn number(v: &Value, key: &str) -> Option<f64> {
    match v.get(key) {
        Value::Int(n) => Some(*n as f64),
        Value::Real(s) => s.parse().ok(),
        _ => None,
    }
}
struct Forecast {
    location: String,
    temperature: i32,
    summary: &'static str,
}
fn weather(
    city: String,
    read: impl Fn(&str, &str, usize) -> Result<String, &'static str>,
) -> Result<Forecast, &'static str> {
    const ERROR: &str = "暂时无法获取天气，请稍后重试";
    let path = format!("/v1/search?count=8&language=zh&name={}", encode(&city));
    let lookup = read("geocoding-api.open-meteo.com", &path, 512 * 1024).map_err(|_| ERROR)?;
    let places = crate::data::parse(lookup.as_bytes()).map_err(|_| ERROR)?;
    let (mut location, lat, lon) = places
        .get("results")
        .array()
        .iter()
        .find_map(|p| {
            let mut name = clean(p.text("name"), 60);
            let lat = number(p, "latitude")?;
            let lon = number(p, "longitude")?;
            if name.is_empty() || lat.abs() > 90. || lon.abs() > 180. || !lat.is_finite() || !lon.is_finite()
            {
                return None;
            }
            let region = clean(p.text("admin1"), 48);
            if !region.is_empty() && region != name {
                name.push_str(" · ");
                name.push_str(&region);
            }
            Some((name, lat, lon))
        })
        .ok_or("未找到城市，请更改城市后重试")?;
    let path = format!("/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m,weather_code");
    let body = read("api.open-meteo.com", &path, 512 * 1024).map_err(|_| ERROR)?;
    let conditions = crate::data::parse(body.as_bytes()).map_err(|_| ERROR)?;
    let current = conditions.get("current");
    let value = number(current, "temperature_2m").filter(|n| (-100.0..=100.0).contains(n)).ok_or(ERROR)?;
    let code = current.num("weather_code", -1);
    let summary = match code {
        0 => "晴",
        1 | 2 => "多云",
        3 => "阴",
        45 | 48 => "雾",
        51..=57 => "毛毛雨",
        61..=67 => "下雨",
        71..=77 | 85 | 86 => "下雪",
        80..=82 => "阵雨",
        95..=99 => "雷雨",
        0..=99 => "天气状况未知",
        _ => return Err(ERROR),
    };
    location.shrink_to_fit();
    Ok(Forecast { location, temperature: value.round() as i32, summary })
}

#[derive(Debug, PartialEq)]
struct Headline {
    title: String,
    volume: u16,
    section: u32,
    article: u16,
}
impl Headline {
    fn new(title: &str, link: &str) -> Option<Self> {
        // Do not pass remote URLs to the shell. Only the three numeric IT Home
        // article components survive, with no query string, scheme, host or path.
        let path = link
            .strip_prefix("https://www.ithome.com/")
            .or_else(|| link.strip_prefix("http://www.ithome.com/"))?
            .strip_suffix(".htm")?;
        let (volume, path) = path.split_once('/')?;
        if !(1..=4).contains(&volume.len())
            || !volume.bytes().all(|b| b.is_ascii_digit())
            || volume.len() > 1 && volume.starts_with('0')
        {
            return None;
        }
        let (section, article) = path.split_once('/')?;
        if !(3..=6).contains(&section.len())
            || article.len() != 3
            || !section.bytes().chain(article.bytes()).all(|c| c.is_ascii_digit())
        {
            return None;
        }
        let title = clean(title, 128);
        if title.is_empty() {
            return None;
        }
        Some(Self {
            title,
            volume: volume.parse().ok()?,
            section: section.parse().ok()?,
            article: article.parse().ok()?,
        })
    }
    fn url(&self) -> String {
        format!("https://www.ithome.com/{}/{:03}/{:03}.htm", self.volume, self.section, self.article)
    }
}
fn xml_text(tag: &str, item: &str) -> Option<String> {
    let s = item.split_once(&format!("<{tag}>"))?.1.split_once(&format!("</{tag}>"))?.0.trim();
    if s.len() > 4096 {
        return None;
    }
    if let Some(cdata) = s.strip_prefix("<![CDATA[") {
        return Some(cdata.strip_suffix("]]>")?.trim().to_owned());
    }
    if s.contains('<') {
        return None;
    }
    let mut rest = s;
    let mut value = String::new();
    while let Some((before, after)) = rest.split_once('&') {
        value.push_str(before);
        let (code, tail) = after.split_once(';')?;
        value.push(match code {
            "lt" => '<',
            "gt" => '>',
            "amp" => '&',
            "quot" => '"',
            "apos" => '\'',
            _ => char::from_u32(if let Some(hex) = code.strip_prefix("#x") {
                u32::from_str_radix(hex, 16).ok()?
            } else {
                code.strip_prefix('#')?.parse().ok()?
            })?,
        });
        rest = tail;
    }
    value.push_str(rest);
    Some(value)
}
fn headlines(xml: &str) -> Result<Vec<Headline>, &'static str> {
    const INVALID: &str = "新闻源暂不可用，请稍后重试";
    if xml.len() > 2 * 1024 * 1024
        || xml.contains("<!DOCTYPE")
        || xml.contains("<!ENTITY")
        || !xml.contains("<rss")
    {
        return Err(INVALID);
    }
    let channel = xml.split_once("<channel>").and_then(|(_, s)| s.split_once("</channel>")).ok_or(INVALID)?.0;
    let mut list: Vec<Headline> = vec![];
    for s in channel.split("<item>").skip(1) {
        let Some((item, _)) = s.split_once("</item>") else { continue };
        let (Some(title), Some(link)) = (xml_text("title", item), xml_text("link", item)) else { continue };
        if let Some(line) = Headline::new(&title, &link) {
            if !list
                .iter()
                .any(|e| e.volume == line.volume && e.section == line.section && e.article == line.article)
            {
                list.push(line);
            }
        }
        if list.len() == 4 {
            break;
        }
    }
    if list.is_empty() && channel.contains("<item") {
        return Err(INVALID);
    }
    Ok(list)
}

const MONTHS: [&str; 12] =
    ["正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "腊月"];
const DAYS: [&str; 30] = [
    "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十", "十一", "十二", "十三",
    "十四", "十五", "十六", "十七", "十八", "十九", "二十", "廿一", "廿二", "廿三", "廿四", "廿五", "廿六",
    "廿七", "廿八", "廿九", "三十",
];
const TERMS: [&str; 24] = [
    "小寒", "大寒", "立春", "雨水", "惊蛰", "春分", "清明", "谷雨", "立夏", "小满", "芒种", "夏至", "小暑",
    "大暑", "立秋", "处暑", "白露", "秋分", "寒露", "霜降", "立冬", "小雪", "大雪", "冬至",
];
fn before(y: i32) -> i32 {
    let n = y - 1;
    n * 365 + n / 4 - n / 100 + n / 400
}
fn length(y: i32, m: i32) -> i32 {
    match m {
        4 | 6 | 9 | 11 => 30,
        2 => before(y + 1) - before(y) - 337,
        _ => 31,
    }
}
#[derive(Copy, Clone, PartialEq, Eq, PartialOrd, Ord, Debug)]
struct Date {
    year: i32,
    month: i32,
    day: i32,
}
impl Default for Date {
    fn default() -> Self {
        Self { year: 1901, month: 1, day: 1 }
    }
}
impl Date {
    fn at(now: &Time) -> Self {
        Self { year: now.year as i32, month: now.month as i32, day: now.day as i32 }.clipped()
    }
    fn clipped(mut self) -> Self {
        self.year = self.year.clamp(1901, 2100);
        self.month = self.month.clamp(1, 12);
        self.day = self.day.clamp(1, length(self.year, self.month));
        self
    }
    fn month(self, shift: i32) -> Self {
        let n = (self.year * 12 + self.month - 1 + shift).clamp(1901 * 12, 2100 * 12 + 11);
        Self { year: n / 12, month: n % 12 + 1, ..self }.clipped()
    }
    fn index(self) -> i32 {
        before(self.year) + (1..self.month).map(|m| length(self.year, m)).sum::<i32>() + self.day - 1
    }
    fn from_index(n: i32) -> Option<Self> {
        if !(before(1901)..before(2101)).contains(&n) {
            return None;
        }
        let mut year = 1901 + (n - before(1901)) / 365;
        if before(year) > n {
            year -= 1
        }
        let mut day = n - before(year) + 1;
        let mut month = 1;
        while day > length(year, month) {
            day -= length(year, month);
            month += 1;
        }
        Some(Self { year, month, day })
    }
    fn label(self) -> String {
        format!("{}年{}月{}日", self.year, self.month, self.day)
    }
    fn lunar(self) -> Lunar {
        let (data, bits) = YEARS[(self.year - 1901) as usize];
        let mut month = 11 + ((data >> 48) & 1) as i32;
        let mut day = ((data >> 49) & 31) as i32 + self.index() - before(self.year);
        let leap = ((data >> 54) & 15) as i32;
        let count = (data >> 58) as i32;
        let mut slot = 1;
        let size = |s: i32| 29 + ((bits >> (s - 1)) & 1) as i32;
        while slot <= count && day > size(slot) {
            day -= size(slot);
            slot += 1;
            if slot != leap {
                month = month % 12 + 1
            }
        }
        let term_day = |i: usize| EARLIEST[i] + ((data >> (2 * i)) & 3) as i32;
        let i = ((self.month - 1) * 2 + (self.day > 15) as i32) as usize;
        Lunar {
            month,
            day,
            leap: slot == leap,
            eve: month == 12 && slot <= count && slot + 1 != leap && day == size(slot),
            cold: self.month == 4 && self.day + 1 == term_day(6),
            term: if self.day == term_day(i) { TERMS[i] } else { "" },
        }
    }
    fn events(self, moon: &Lunar) -> [&'static str; 6] {
        let festival = if moon.leap {
            ""
        } else {
            match moon.month * 100 + moon.day {
                101 => "春节",
                115 => "元宵节",
                202 => "龙抬头",
                303 => "上巳节",
                505 => "端午节",
                707 => "七夕节",
                715 => "中元节",
                815 => "中秋节",
                909 => "重阳节",
                1001 => "寒衣节",
                1015 => "下元节",
                1208 => "腊八节",
                1223 => "北方小年",
                1224 => "南方小年",
                _ => "",
            }
        };
        let public = match self.month * 100 + self.day {
            101 => "元旦",
            308 => "妇女节",
            312 => "植树节",
            501 => "劳动节",
            504 => "青年节",
            601 => "儿童节",
            701 => "建党节",
            801 => "建军节",
            910 => "教师节",
            1001 => "国庆节",
            _ => "",
        };
        let family = if self.index() % 7 == 6 {
            match (self.month, self.day) {
                (5, 8..=14) => "母亲节",
                (6, 15..=21) => "父亲节",
                _ => "",
            }
        } else {
            ""
        };
        [
            festival,
            if moon.eve { "除夕" } else { "" },
            if moon.cold { "寒食节" } else { "" },
            public,
            family,
            moon.term,
        ]
    }
}
#[derive(Clone, Copy, Debug)]
struct Lunar {
    month: i32,
    day: i32,
    leap: bool,
    eve: bool,
    cold: bool,
    term: &'static str,
}
impl Lunar {
    fn label(self) -> String {
        format!(
            "{}{}{}",
            if self.leap { "闰" } else { "" },
            MONTHS[self.month as usize - 1],
            DAYS[self.day as usize - 1]
        )
    }
    fn short(self) -> String {
        if self.day == 1 {
            self.label().trim_end_matches("初一").replace("十一月", "冬月")
        } else {
            DAYS[self.day as usize - 1].to_owned()
        }
    }
}

#[derive(Clone, Default, PartialEq, Eq, Debug)]
struct Event {
    id: u32,
    name: String,
    kind: usize,
    start: Date,
    lunar: bool,
    annual: bool,
    minute: i32,
    ahead: i32,
    sent: i64,
    occurrence: i64,
}
impl Event {
    fn matches(&self, date: Date) -> bool {
        if date == self.start {
            return true;
        }
        if !self.annual || date < self.start {
            return false;
        }
        if !self.lunar {
            return self.start.month == date.month && self.start.day == date.day;
        }
        let a = self.start.lunar();
        let b = date.lunar();
        a.month == b.month && a.day == b.day && a.leap == b.leap
    }
    fn mark(&mut self, today: Date, minute: i32, utc: i64) -> bool {
        if minute < self.minute {
            return false;
        }
        let n = today.index() + self.ahead;
        let target = n as i64 * TICKS;
        if target <= self.occurrence || !Date::from_index(n).is_some_and(|d| self.matches(d)) {
            return false;
        }
        self.occurrence = target;
        self.sent = utc;
        true
    }
    fn parse(v: &Value) -> Option<Self> {
        let number = |key: &str| match v.get(key) {
            Value::Int(n) => Some(*n),
            Value::Nil => Some(0),
            _ => None,
        };
        let flag = |key: &str| match v.get(key) {
            Value::Flag(v) => Some(*v),
            Value::Nil => Some(false),
            _ => None,
        };
        let ticks = number("DayTicks")?;
        let start = Date::from_index(i32::try_from(ticks / TICKS).ok()?)?;
        let e = Self {
            id: u32::try_from(number("Id")?).ok()?,
            name: v.text("Title").into(),
            kind: usize::try_from(number("Kind")?).ok()?,
            start,
            lunar: flag("Lunar")?,
            annual: flag("Annual")?,
            minute: i32::try_from(number("Minute")?).ok()?,
            ahead: i32::try_from(number("Advance")?).ok()?,
            sent: number("SentUtc")?,
            occurrence: number("RemindedFor")?,
        };
        if ticks % TICKS != 0
            || e.id == 0
            || e.kind >= 3
            || e.name.trim().is_empty()
            || e.name.contains('\0')
            || e.name.encode_utf16().count() > 60
            || !(0..1440).contains(&e.minute)
            || !(0..=30).contains(&e.ahead)
            || [e.sent, e.occurrence].iter().any(|n| !(0..=3155378975999999999).contains(n))
        {
            return None;
        }
        Some(e)
    }
    fn value(&self) -> Value {
        let mut v = Value::Nil;
        v.set("Id", Value::Int(self.id as i64));
        v.set("Title", self.name.clone());
        v.set("Kind", self.kind as i32);
        v.set("DayTicks", Value::Int(self.start.index() as i64 * TICKS));
        v.set("Annual", self.annual);
        v.set("Lunar", self.lunar);
        v.set("Minute", self.minute);
        v.set("Advance", self.ahead);
        v.set("RemindedFor", Value::Int(self.occurrence));
        v.set("SentUtc", Value::Int(self.sent));
        v
    }
    fn time(&self) -> String {
        format!("{:02}:{:02}", self.minute / 60, self.minute % 60)
    }
    fn when(&self) -> String {
        match self.ahead {
            0 => "今天".into(),
            1 => "明天".into(),
            n => format!("{n} 天后"),
        }
    }
    fn alert(&self) -> String {
        let when = if self.ahead == 0 { "当天".into() } else { format!("提前 {} 天", self.ahead) };
        format!("{}  {}", when, self.time())
    }
}
fn load_calendar(file: &Path) -> Result<Vec<Event>, ()> {
    if !file.try_exists().map_err(|_| ())? {
        return Ok(vec![]);
    }
    if fs::metadata(file).map_err(|_| ())?.len() > 4 * 1024 * 1024 {
        return Err(());
    }
    let v = crate::data::parse(&fs::read(file).map_err(|_| ())?).map_err(|_| ())?;
    if !matches!(v, Value::Array(_)) {
        return Err(());
    }
    let mut ids = HashSet::new();
    v.array()
        .iter()
        .map(|item| {
            let event = Event::parse(item).ok_or(())?;
            if ids.insert(event.id) {
                Ok(event)
            } else {
                Err(())
            }
        })
        .collect()
}
fn save_calendar(file: &Path, events: &[Event]) -> bool {
    crate::data::write(file, &Value::list(events.iter().map(Event::value).collect())).is_ok()
}
impl App {
    pub(super) fn weather_label(&self) -> String {
        let w = &self.widgets;
        if let Some(f) = &w.forecast {
            return format!("{}  {}°C  {}", f.location, f.temperature, f.summary);
        }
        if w.city.is_empty() {
            return "请设置城市".into();
        }
        if w.weather.job.is_some() || w.weather.status.is_empty() {
            return format!("{}  查询中…", w.city);
        }
        if w.weather.status.starts_with("未找到城市") {
            "未找到该城市".into()
        } else {
            "天气暂不可用".into()
        }
    }
    pub(super) fn widget_open(&self, action: Action) -> bool {
        if matches!(action, A::Widget(WEATHER | NEWS | CALENDAR)) {
            return self.status_anchor() == action && visible(self.windows[STATUS]);
        }
        action == A::Widget(self.widgets.mode) && visible(self.windows[WIDGETS])
    }
    pub(super) fn top_headline(&self) -> &str {
        let w = &self.widgets;
        if let Some(item) = w.feed.get(w.headline) {
            return &item.title;
        }
        if w.news.job.is_some() || w.news.next.is_none() {
            "正在获取新闻…"
        } else if w.news.status.is_empty() {
            "暂无新闻"
        } else {
            "新闻暂不可用"
        }
    }
    pub(super) fn lunar_label(&self) -> String {
        let now = time();
        if !(1901..=2100).contains(&now.year) {
            return String::new();
        }
        format!("农历{}", Date::at(&now).lunar().label())
    }
    pub(super) fn widget_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let w = &self.widgets;
        let hover = self.hover[WIDGETS];
        let button = |hits: &mut Hits, r: Rect, id: usize, label: &str, on: bool| {
            let action = A::Widget(id);
            c.fill(
                r,
                12,
                if hover == action {
                    0x34465d
                } else if on {
                    SELECTED
                } else {
                    PLATE
                },
            );
            c.center(r, label, 14, if on { ACCENT } else { TEXT });
            hits.push((r, action));
        };
        c.fill(rect(0, 0, c.w + 1, c.h + 1), 0, 0x101b2c);
        for (i, label) in ["天气", "新闻", "日历"].into_iter().enumerate() {
            button(hits, rect(20 + i as i32 * 82, 18, 75, 34), i, label, w.mode == i);
        }
        let now = time();
        let clock = format!("{:02}:{:02}:{:02}", now.hour, now.minute, now.second);
        c.center(rect(344, 18, 125, 34), &clock, 19, TEXT);
        let close = rect(486, 18, 34, 34);
        if hover == A::Close {
            c.fill(close, 17, PLATE)
        }
        c.glyph(close, 0xe711, 14, TEXT);
        hits.push((close, A::Close));
        c.fill(rect(20, 66, 500, 1), 0, 0x304058);
        match w.mode {
            WEATHER => {
                c.fill(rect(20, 82, 500, 236), 19, PLATE);
                if let Some(f) = &w.forecast {
                    c.center(rect(38, 108, 464, 36), &f.location, 18, TEXT);
                    c.center(rect(38, 139, 464, 92), &format!("{}°C", f.temperature), 58, TEXT);
                    c.center(rect(38, 232, 464, 40), f.summary, 22, ACCENT);
                } else {
                    c.glyph(rect(190, 136, 160, 60), 0xe706, 37, ACCENT);
                    let info = if w.city.is_empty() { "请填写城市查看天气" } else { &w.city };
                    c.center(rect(38, 206, 464, 44), info, 21, TEXT);
                }
                c.center(rect(40, 274, 460, 31), w.weather.status, 13, SUB);
                c.bold(rect(40, 348, 448, 36), "天气城市", 17, TEXT);
                c.fill(w.field(0).unwrap(), 10, 0xffffff);
                button(hits, rect(361, 398, 138, 42), APPLY, "保存并查询", true);
                c.text(rect(40, 455, 459, 29), "仅使用填写的城市查询天气，不读取设备位置。", 13, SUB);
                c.text(rect(40, 536, 326, 30), "天气数据来自 Open-Meteo", 13, SUB);
                if !w.city.is_empty() && w.weather.job.is_none() {
                    button(hits, rect(395, 533, 105, 34), REFRESH, "刷新", false);
                }
            }
            NEWS => {
                c.bold(rect(24, 82, 300, 33), "IT之家", 20, TEXT);
                c.text(
                    rect(24, 117, 385, 28),
                    if w.news.status.is_empty() { "科技新闻" } else { w.news.status },
                    13,
                    SUB,
                );
                if w.news.job.is_none() {
                    button(hits, rect(414, 91, 103, 36), REFRESH, "刷新", false);
                }
                if w.feed.is_empty() {
                    c.glyph(rect(192, 241, 156, 62), 0xe900, 33, SUB);
                    c.center(
                        rect(30, 318, 480, 34),
                        if w.news.job.is_some() { "正在获取新闻…" } else { "暂无新闻" },
                        16,
                        TEXT,
                    );
                }
                for (i, item) in w.feed.iter().enumerate() {
                    let action = A::Widget(HEADLINE + i);
                    let y = 159 + i as i32 * 94;
                    let r = rect(20, y, 500, 84);
                    c.fill(r, 15, if hover == action { 0x32455e } else { PLATE });
                    c.center(rect(28, y, 41, 84), &format!("{:02}", i + 1), 15, ACCENT);
                    let mut title = item.title.chars();
                    let first: String = title.by_ref().take(24).collect();
                    let rest = title.as_str();
                    c.text(rect(75, y + if rest.is_empty() { 25 } else { 11 }, 389, 33), &first, 15, TEXT);
                    if !rest.is_empty() {
                        c.text(rect(75, y + 41, 389, 31), rest, 15, TEXT);
                    }
                    c.glyph(rect(473, y + 24, 32, 36), 0xe8a7, 14, SUB);
                    hits.push((r, action));
                }
                if !w.feed.is_empty() {
                    c.text(rect(25, 542, 470, 30), "点击标题，在默认浏览器中阅读原文", 13, SUB);
                }
            }
            _ if w.draft.is_some() && w.picking.is_none() => {
                let e = w.draft.as_ref().unwrap();
                c.bold(rect(40, 79, 294, 36), if e.id == 0 { "添加日程" } else { "编辑日程" }, 19, TEXT);
                let d = format!("{}   农历{}", e.start.label(), e.start.lunar().label());
                c.text(rect(40, 117, 352, 32), &d, 14, SUB);
                button(hits, rect(397, 116, 102, 33), PICK_DATE, "修改日期", false);
                for i in 0..4 {
                    c.fill(w.field(i).unwrap(), 10, 0xffffff);
                }
                for (i, label) in KINDS.iter().enumerate() {
                    button(hits, rect(40 + i as i32 * 155, 229, 149, 36), KIND + i, label, e.kind == i);
                }
                button(
                    hits,
                    rect(40, 280, 223, 39),
                    LUNAR,
                    if e.lunar { "农历日期" } else { "公历日期" },
                    e.lunar,
                );
                button(
                    hits,
                    rect(273, 280, 226, 39),
                    ANNUAL,
                    if e.annual { "每年重复" } else { "仅一次" },
                    e.annual,
                );
                c.text(rect(40, 347, 171, 31), "提前提醒", 14, TEXT);
                c.text(rect(235, 347, 218, 31), "提醒时间", 14, TEXT);
                c.text(rect(140, 392, 78, 41), "天", 15, SUB);
                c.center(rect(303, 393, 27, 39), "︰", 17, SUB);
                c.text(rect(410, 392, 86, 41), "时 / 分", 14, SUB);
                c.text(rect(40, 445, 450, 32), "提前 0 天表示当天提醒，可提前 0 到 30 天。", 13, SUB);
                if e.id != 0 {
                    button(
                        hits,
                        rect(40, 525, 125, 40),
                        REMOVE,
                        if w.confirm { "确认删除" } else { "删除日程" },
                        false,
                    );
                }
                button(hits, rect(263, 525, 112, 40), CANCEL, "取消", false);
                button(hits, rect(387, 525, 112, 40), SAVE, "保存", true);
            }
            _ => {
                let year = match w.choice {
                    YEAR => format!("{}–{}", w.year_start(), (w.year_start() + 11).min(2100)),
                    MONTH => format!("{}年", w.browse),
                    _ => format!("{}年", w.date.year),
                };
                button(hits, rect(20, 79, 106, 34), YEAR, &year, w.choice == YEAR);
                button(hits, rect(134, 79, 75, 34), MONTH, &format!("{}月", w.date.month), w.choice == MONTH);
                button(hits, rect(337, 79, 44, 34), PRIOR, "‹", false);
                button(hits, rect(389, 79, 80, 34), TODAY, "今天", false);
                button(hits, rect(477, 79, 43, 34), NEXT, "›", false);
                if w.choice == 0 {
                    for (i, name) in ["一", "二", "三", "四", "五", "六", "日"].iter().enumerate() {
                        c.center(
                            rect(22 + i as i32 * 71, 120, 69, 26),
                            name,
                            12,
                            if i >= 5 { ACCENT } else { SUB },
                        );
                    }
                    for i in 0..42 {
                        let Some(day) = w.cell(i) else { continue };
                        let selected = day == w.date;
                        let moon = day.lunar();
                        let caption = day.events(&moon).into_iter().find(|e| !e.is_empty());
                        let label = match caption {
                            Some("南方小年" | "北方小年") => "小年".into(),
                            Some(e) => e.into(),
                            None => moon.short(),
                        };
                        let x = 22 + i % 7 * 71;
                        let y = 148 + i / 7 * 44;
                        let cell = rect(x, y, 69, 43);
                        let action = A::Widget(CELL + i as usize);
                        let in_month = day.month == w.date.month;
                        if selected || hover == action || day == w.today {
                            c.fill(
                                cell,
                                11,
                                if selected {
                                    SELECTED
                                } else if hover == action {
                                    0x34465d
                                } else {
                                    PLATE
                                },
                            );
                        }
                        let main = if !in_month {
                            0x77879f
                        } else if selected || day == w.today {
                            ACCENT
                        } else {
                            TEXT
                        };
                        let sub = if !in_month {
                            0x77879f
                        } else if selected || caption.is_some() {
                            ACCENT
                        } else {
                            SUB
                        };
                        c.center(rect(x, y, 69, 22), &day.day.to_string(), 14, main);
                        c.center(rect(x, y + 20, 69, 21), &label, 11, sub);
                        if w.events().iter().any(|e| e.matches(day)) {
                            c.fill(rect(x + 52, y + 7, 5, 5), 3, ACCENT);
                        }
                        hits.push((cell, action));
                    }
                } else {
                    for i in 0..12 {
                        let (label, active) = if w.choice == YEAR {
                            let year = w.year_start() + i;
                            if year > 2100 {
                                continue;
                            }
                            (format!("{year}年"), year == w.date.year)
                        } else {
                            (format!("{}月", i + 1), w.browse == w.date.year && i + 1 == w.date.month)
                        };
                        button(
                            hits,
                            rect(23 + i % 4 * 125, 138 + i / 4 * 91, 116, 77),
                            CHOICE + i as usize,
                            &label,
                            active,
                        );
                    }
                }
                c.fill(rect(20, 419, 500, 1), 0, 0x304058);
                let lunar = w.date.lunar();
                let d = format!("{}   农历{}", w.date.label(), lunar.label());
                c.bold(rect(23, 426, 351, 29), &d, 15, TEXT);
                let events = w
                    .date
                    .events(&lunar)
                    .into_iter()
                    .filter(|s| !s.is_empty())
                    .collect::<Vec<_>>()
                    .join(" · ");
                if w.picking.is_some() {
                    c.text(rect(23, 453, 460, 28), &events, 13, ACCENT);
                    button(hits, rect(261, 523, 116, 40), CANCEL, "取消", false);
                    button(hits, rect(387, 523, 122, 40), KEEP_DATE, "选用此日期", true);
                    return;
                }
                let agenda = w.agenda();
                let hint = if matches!(w.calendar, Some(Err(_))) {
                    "日程文件无法读取，已停止写入"
                } else if events.is_empty() && agenda.is_empty() {
                    "当天暂无日程"
                } else {
                    &events
                };
                c.text(rect(23, 453, 336, 25), hint, 13, if events.is_empty() { SUB } else { ACCENT });
                if matches!(w.calendar, Some(Ok(_))) {
                    button(hits, rect(405, 432, 114, 34), NEW, "＋ 添加日程", true);
                }
                for (i, e) in agenda.iter().skip(w.first).take(2).enumerate() {
                    let r = rect(20, 482 + i as i32 * 47, 449, 41);
                    let action = A::Widget(EVENT + e.id as usize);
                    c.fill(r, 11, if hover == action { 0x34465d } else { PLATE });
                    c.center(rect(24, r.y, 72, 41), KINDS[e.kind], 13, ACCENT);
                    c.text(rect(106, r.y, 203, 41), &e.name, 14, TEXT);
                    c.text(rect(317, r.y, 148, 41), &e.alert(), 13, SUB);
                    hits.push((r, action));
                }
                if w.first > 0 {
                    button(hits, rect(477, 482, 43, 41), PREV_EVENT, "⌃", false);
                }
                if w.first + 2 < agenda.len() {
                    button(hits, rect(477, 529, 43, 41), NEXT_EVENT, "⌄", false);
                }
            }
        }
        if !w.message.is_empty() {
            let r = rect(35, 482, 470, 35);
            c.fill(r, 10, 0x403039);
            c.text(rect(43, 482, 450, 35), w.message, 13, 0xffccc4);
        }
    }
    #[cfg(native_test)]
    pub(super) fn widget_check(&mut self) {
        assert!(self.testing);
        let (forecast, feed) = widget_models();
        let original = std::mem::take(&mut self.widgets);
        let inbox = std::mem::take(&mut self.inbox);
        let root = self.root.clone();
        let dir = self.store.directory().parent().unwrap().to_owned();
        self.root.options().set("TopBarCity", "杭州");
        self.action(PREFS, A::IslandCity);
        set_text(self.controls[3], "  北京  ");
        self.action(PREFS, A::Submit);
        assert_eq!(self.root.cfg().text("IslandCity"), "北京");
        assert_eq!(city_setting(self.root.cfg()), "杭州");
        self.action(WIDGETS, A::Widget(WEATHER));
        self.widget_action(REFRESH);
        assert!(self.widgets.weather.job.is_none());
        self.widgets.forecast = Some(forecast);
        assert_eq!(self.weather_label(), "杭州 · 浙江  18°C  多云");
        super::check::capture(self, &dir, WIDGETS, "weather");
        self.action(WIDGETS, A::Widget(NEWS));
        let now = Instant::now();
        self.widgets.set_headlines(feed, now);
        assert!(!self.widgets.rotate_news(now + Duration::from_secs(29), false));
        assert!(!self.widgets.rotate_news(now + Duration::from_secs(30), true));
        assert!(self.widgets.rotate_news(now + Duration::from_secs(30), false));
        assert_eq!(self.top_headline(), self.widgets.feed[1].title);
        for i in 2..=4 {
            assert!(self.widgets.rotate_news(now + Duration::from_secs(30 * i), false));
        }
        assert_eq!(self.top_headline(), self.widgets.feed[0].title);
        for (mode, name) in [(WEATHER, "top-weather"), (NEWS, "top-news")] {
            let button = A::Widget(mode);
            self.action(BAR, button);
            assert!(self.widget_open(button));
            super::check::capture(self, &dir, STATUS, name);
            self.action(BAR, button);
            assert!(!self.widget_open(button));
        }
        self.widget_action(REFRESH);
        assert!(self.widgets.news.job.is_none());
        super::check::capture(self, &dir, WIDGETS, "news");
        self.action(BAR, A::Widget(CALENDAR));
        assert!(self.widget_open(A::Widget(CALENDAR)));
        let today = self.widgets.today;
        super::check::capture(self, &dir, STATUS, "top-calendar");
        assert!(self.hits[STATUS].iter().any(|(_, a)| *a == A::Widget(NEW)));
        self.action(STATUS, A::Widget(YEAR));
        super::check::capture(self, &dir, STATUS, "top-years");
        self.action(STATUS, A::Widget(CHOICE + ((today.year - 1901) % 12) as usize));
        assert_eq!(self.widgets.bar_calendar.mode, MONTH);
        self.action(STATUS, A::Widget(CHOICE + (today.month - 1) as usize));
        assert_eq!(self.widgets.bar_calendar.date, today);
        assert!(self.calendar_key(37));
        assert_eq!(self.widgets.bar_calendar.date.index(), today.index() - 1);
        assert!(self.calendar_key(36));
        assert_eq!(self.widgets.bar_calendar.date, today);
        self.action(STATUS, A::Widget(NEW));
        assert!(!self.widget_open(A::Widget(CALENDAR)));
        assert_eq!(self.widgets.draft.as_ref().unwrap().start, today);
        self.widget_action(CANCEL);
        self.action(WIDGETS, A::Widget(CALENDAR));
        self.widget_action(YEAR);
        self.widget_action(CHOICE + ((today.year - 1901) % 12) as usize);
        self.widget_action(CHOICE + today.month as usize - 1);
        assert_eq!(self.widgets.date, today);
        self.widget_scroll(-1);
        assert_eq!(self.widgets.date, today.month(-1));
        self.widget_action(TODAY);
        self.widget_action(NEW);
        self.widget_action(KIND + 1);
        self.widget_action(LUNAR);
        let fields = self.widgets.edits;
        assert!(fields.into_iter().all(|h| h != 0));
        for (h, text) in fields.into_iter().zip(["家人生日", "0", "00", "00"]) {
            set_text(h, text);
        }
        self.widget_action(CALENDAR);
        assert!(self.widgets.draft.is_some());
        set_text(fields[3], "3");
        self.widget_action(WEATHER);
        assert_eq!(title(fields[0]), "杭州");
        self.widget_action(NEWS);
        self.widget_action(CALENDAR);
        assert_eq!(fields.map(title), ["家人生日", "0", "00", "3"]);
        set_text(fields[3], "00");
        self.widget_action(PICK_DATE);
        self.widget_scroll(1);
        self.widget_action(NEWS);
        self.widget_action(CALENDAR);
        assert!(self.widgets.picking.is_some());
        assert_eq!(self.widgets.date, today.month(1));
        self.widget_action(CANCEL);
        assert_eq!(self.widgets.date, today);
        assert_eq!(title(fields[0]), "家人生日");
        self.widget_action(PICK_DATE);
        self.widget_action(TODAY);
        self.widget_action(KEEP_DATE);
        assert_eq!(title(fields[2]), "00");
        super::check::capture(self, &dir, WIDGETS, "schedule");
        set_text(fields[2], "25");
        self.widget_action(SAVE);
        assert!(self.widgets.draft.is_some() && !self.widgets.message.is_empty());
        set_text(fields[2], "00");
        self.widget_action(SAVE);
        assert!(self.widgets.draft.is_none(), "{}", self.widgets.message);
        let file = self.store.directory().join("calendar.json");
        let events = load_calendar(&file).unwrap();
        assert_eq!(events.len(), 1);
        assert!(events[0].annual && events[0].lunar && events[0].sent > 0);
        assert_eq!(self.widgets.agenda().len(), 1);
        super::check::capture(self, &dir, WIDGETS, "calendar");
        self.widget_action(EVENT + events[0].id as usize);
        set_text(fields[0], "农历生日");
        self.widget_action(SAVE);
        let after = load_calendar(&file).unwrap();
        assert_eq!(events[0].sent, after[0].sent);
        self.widget_action(EVENT + events[0].id as usize);
        self.widget_action(REMOVE);
        assert!(self.widgets.confirm);
        self.widget_action(REMOVE);
        assert!(load_calendar(&file).unwrap().is_empty());
        hide(self.windows[WIDGETS]);
        self.widgets = original;
        self.inbox = inbox;
        self.root = root;
    }
}
#[cfg(native_test)]
fn widget_models() -> (Forecast, Vec<Headline>) {
    let test_weather=weather("杭州".into(),|host,path,max|{
        assert_eq!(max,512*1024);
        match host{
            "geocoding-api.open-meteo.com"=>{
                assert!(path.ends_with("name=%E6%9D%AD%E5%B7%9E"));
                Ok(r#"{"results":[{"name":"无效","latitude":91,"longitude":1},{"name":"杭州","admin1":"浙江","latitude":30.25,"longitude":120.1}]}"#.into())
            }
            "api.open-meteo.com"=>{
                assert!(path.contains("latitude=30.25&longitude=120.1"));
                Ok(r#"{"current":{"temperature_2m":18.4,"weather_code":2}}"#.into())
            }
            _=>panic!("unexpected host"),
        }
    }).unwrap();
    assert_eq!(test_weather.temperature, 18);
    assert_eq!(test_weather.summary, "多云");
    assert_eq!(test_weather.location, "杭州 · 浙江");
    assert!(weather("测试".into(), |_, _, _| Ok(r#"{"results":[]}"#.into())).is_err());
    assert!(weather("测试".into(), |_, _, _| Err("offline")).is_err());
    assert!(weather("测试".into(), |host, _, _| Ok(if host.starts_with("geocoding") {
        r#"{"results":[{"name":"测试","latitude":1,"longitude":1}]}"#
    } else {
        r#"{"current":{"temperature_2m":120,"weather_code":2}}"#
    }
    .into()))
    .is_err());
    let mut failing: Fetch<Forecast> = Fetch::default();
    failing.start(|| Err("offline"));
    let deadline = Instant::now() + Duration::from_secs(5);
    loop {
        if let Some(result) = failing.poll(900) {
            assert!(result.is_none());
            break;
        }
        assert!(Instant::now() < deadline);
        thread::sleep(Duration::from_millis(1));
    }
    failing.start(|| panic!("retry delay was ignored"));
    assert!(failing.job.is_none());
    assert_eq!(failing.status, "offline");
    assert_eq!(encode("a b&c"), "a%20b%26c");
    let rss = r#"<rss version="2.0"><channel>
        <item><title><![CDATA[新款轻薄笔记本发布，支持多屏协作与快速充电]]></title><link>https://www.ithome.com/0/123/002.htm</link></item>
        <item><title>重复内容</title><link>http://www.ithome.com/0/123/002.htm</link></item>
        <item><title>桌面系统更新，新增键盘 &amp; 鼠标快捷操作</title><link>https://www.ithome.com/0/123/003.htm</link></item>
        <item><title>恶意链接</title><link>file:///C:/danger.exe</link></item>
        <item><title>显示器新品体验，大屏与高刷新率兼顾&#x3002;</title><link>https://www.ithome.com/0/123/004.htm</link></item>
        <item><title>开发者大会公布最新日程</title><link>https://www.ithome.com/0/123/005.htm</link></item>
        </channel></rss>"#;
    let news = headlines(rss).unwrap();
    assert_eq!(news.len(), 4);
    assert_eq!(news[0].url(), "https://www.ithome.com/0/123/002.htm");
    let newer=headlines("<rss><channel><item><title>A</title><link>https://www.ithome.com/1/049/984.htm</link></item><item><title>B</title><link>http://www.ithome.com/0/049/984.htm</link></item></channel></rss>").unwrap();
    assert_eq!(newer.len(), 2);
    assert_eq!(newer[0].url(), "https://www.ithome.com/1/049/984.htm");
    assert!(headlines("<rss><channel><item><title>A</title><link>https://example.com/1/049/984.htm</link></item></channel></rss>").is_err());
    assert!(Headline::new("x", "https://www.ithome.com/../049/984.htm").is_none());
    assert!(news[1].title.contains('&'));
    assert!(news[2].title.ends_with('。'));
    assert!(Headline::new("x", "https://www.ithome.com/0/123/456.htm?x").is_none());
    assert!(Headline::new("x", "https://www.ithome.com/0/123/../456.htm").is_none());
    assert!(headlines("<!DOCTYPE rss><rss><channel></channel></rss>").is_err());
    for n in before(1901)..before(2101) {
        let date = Date::from_index(n).unwrap();
        assert_eq!(date.index(), n);
        let moon = date.lunar();
        assert!((1..=12).contains(&moon.month) && (1..=30).contains(&moon.day), "{date:?}: {moon:?}");
    }
    let date = Date { year: 2024, month: 2, day: 10 };
    assert_eq!(date.lunar().label(), "正月初一");
    assert_eq!(date.events(&date.lunar())[0], "春节");
    assert!(Date { day: 9, ..date }.lunar().eve);
    assert_eq!(Date { year: 2023, month: 3, day: 22 }.lunar().label(), "闰二月初一");
    assert_eq!(length(2000, 2), 29);
    assert_eq!(length(2100, 2), 28);
    assert_eq!(date.month(-2), Date { year: 2023, month: 12, day: 10 });
    let mut e = Event {
        id: 1,
        start: date,
        kind: 1,
        name: "测试生日".into(),
        lunar: true,
        annual: true,
        minute: 600,
        ahead: 1,
        ..Event::default()
    };
    assert_eq!(Some(e.clone()), Event::parse(&e.value()));
    let day = Date { year: 2025, month: 1, day: 28 };
    assert!(!e.mark(day, 599, 1));
    assert!(e.mark(day, 600, 1));
    assert!(!e.mark(day, 602, 2));
    assert_eq!(e.sent, 1);
    assert!(!e.matches(Date { year: 2025, ..date }));
    assert!(e.matches(Date { day: 29, ..day }));
    (test_weather, news)
}

impl Widgets {
    fn field(&self, i: usize) -> Option<Rect> {
        if self.mode == CALENDAR && self.picking.is_some() {
            return None;
        }
        match (self.mode, self.draft.is_some(), i) {
            (WEATHER, _, 0) => Some(rect(40, 398, 307, 42)),
            (CALENDAR, true, 0) => Some(rect(40, 166, 459, 42)),
            (CALENDAR, true, 1) => Some(rect(40, 391, 90, 42)),
            (CALENDAR, true, 2) => Some(rect(235, 391, 68, 42)),
            (CALENDAR, true, 3) => Some(rect(330, 391, 68, 42)),
            _ => None,
        }
    }
    fn layout(&mut self, window: H, dpi: f32, fonts: &Fonts, reset: bool) {
        self.zoom = dpi;
        for i in 0..4 {
            let Some(r) = self.field(i) else {
                if self.edits[i] != 0 {
                    hide(self.edits[i]);
                    if self.picking.is_none() {
                        set_text(self.edits[i], "");
                    }
                }
                continue;
            };
            let field = &mut self.edits[i];
            unsafe {
                if *field == 0 {
                    let style = 0x40010080 | if i > 0 { 0x2000 } else { 0 };
                    *field = CreateWindowExW(
                        0,
                        wide("EDIT").as_ptr(),
                        wide("").as_ptr(),
                        style,
                        0,
                        0,
                        1,
                        1,
                        window,
                        (760 + i) as H,
                        GetModuleHandleW(std::ptr::null()),
                        0,
                    );
                    if *field == 0 {
                        self.message = "输入框创建失败";
                        continue;
                    }
                    SendMessageW(*field, 0xc5, if i == 0 { 60 } else { 2 }, 0);
                }
                if i == 0 && (reset || !visible(*field)) {
                    let cue = if self.mode == WEATHER { "输入城市名称" } else { "日程名称" };
                    SendMessageW(*field, 0x1501, 1, wide(cue).as_ptr() as H);
                }
                if reset {
                    let value = if self.mode == WEATHER {
                        self.city.clone()
                    } else if let Some(e) = &self.draft {
                        match i {
                            0 => e.name.clone(),
                            1 => e.ahead.to_string(),
                            2 => format!("{:02}", e.minute / 60),
                            _ => format!("{:02}", e.minute % 60),
                        }
                    } else {
                        String::new()
                    };
                    set_text(*field, &value);
                }
                let b = r.inset(10).scaled(dpi);
                SendMessageW(*field, 0x30, fonts.get(scale(15, dpi), 400) as usize, 1);
                SetWindowPos(*field, 0, b.x, b.y, b.w(), b.h(), 0x14);
                ShowWindow(*field, 4);
            }
        }
        redraw(window);
    }
    fn select(&mut self, d: Date) {
        self.date = d;
        self.browse = d.year;
        self.choice = 0;
        self.first = 0;
    }
    fn move_by(&mut self, amount: i32) {
        match self.choice {
            YEAR => self.browse = (self.browse + 12 * amount).clamp(1901, 2100),
            MONTH => self.browse = (self.browse + amount).clamp(1901, 2100),
            _ => self.select(self.date.month(amount)),
        }
    }
    fn year_start(&self) -> i32 {
        1901 + ((self.browse - 1901) / 12) * 12
    }
    fn cell(&self, i: i32) -> Option<Date> {
        let start = Date { day: 1, ..self.date }.index();
        Date::from_index(start - start % 7 + i)
    }
    fn events(&self) -> &[Event] {
        self.calendar.as_ref().and_then(|v| v.as_deref().ok()).unwrap_or_default()
    }
    fn agenda(&self) -> Vec<&Event> {
        let mut list: Vec<_> = self.events().iter().filter(|e| e.matches(self.date)).collect();
        list.sort_by_key(|e| e.minute - e.ahead * 1440);
        list
    }
    fn commit(&mut self, path: &Path, remove: bool) -> Result<(), &'static str> {
        if !matches!(self.calendar, Some(Ok(_))) {
            return Err("日程文件无法读取，已停止写入");
        }
        let Some(mut e) = self.draft.clone() else { return Err("请重新选择日程") };
        let mut next = self.events().to_vec();
        let previous = if e.id != 0 {
            let pos = next.iter().position(|a| a.id == e.id).ok_or("日程已变更，请重新选择")?;
            Some(next.remove(pos))
        } else {
            None
        };
        if !remove {
            let name = title(self.edits[0]);
            let name = name.trim();
            if name.is_empty() || name.encode_utf16().count() > 60 {
                return Err("请输入 1 到 60 个字符的日程名称");
            }
            e.name = name.into();
            let get = |index: usize, max| {
                title(self.edits[index]).parse::<i32>().ok().filter(|v| (0..=max).contains(v))
            };
            e.ahead = get(1, 30).ok_or("提前提醒的天数范围是 0 到 30")?;
            e.minute =
                get(2, 23).ok_or("请输入 00 到 23 点")? * 60 + get(3, 59).ok_or("请输入 00 到 59 分")?;
            if let Some(old) = previous {
                if old.minute != e.minute
                    || old.ahead != e.ahead
                    || old.lunar != e.lunar
                    || old.start != e.start
                {
                    e.sent = 0;
                    e.occurrence = 0;
                }
            } else {
                e.id =
                    next.iter().map(|a| a.id).max().unwrap_or(0).checked_add(1).ok_or("日程数量已达上限")?;
            }
            next.push(e);
        }
        if !save_calendar(path, &next) {
            return Err("保存日程失败，更改尚未生效");
        }
        self.calendar = Some(Ok(next));
        self.draft = None;
        self.first = 0;
        self.last_minute = None;
        Ok(())
    }
    fn set_headlines(&mut self, items: Vec<Headline>, now: Instant) {
        self.feed = items;
        self.headline = 0;
        self.rotate_at = Some(now + Duration::from_secs(30));
    }
    fn rotate_news(&mut self, now: Instant, reading: bool) -> bool {
        if reading || self.feed.len() < 2 || !self.rotate_at.is_some_and(|at| now >= at) {
            return false;
        }
        self.headline = (self.headline + 1) % self.feed.len();
        self.rotate_at = Some(now + Duration::from_secs(30));
        true
    }
    fn start(&mut self, mode: usize) {
        if mode == NEWS {
            self.news.start(|| {
                let xml = crate::update::get_text("www.ithome.com", "/rss/", 2 * 1024 * 1024)
                    .map_err(|_| "更新失败，可点击刷新重试")?;
                headlines(&xml)
            });
        } else if mode == WEATHER && !self.city.is_empty() {
            if self.weather.job.is_some() || self.weather.next.is_some_and(|t| Instant::now() < t) {
                return;
            }
            self.pending_city.clone_from(&self.city);
            let city = self.pending_city.clone();
            self.weather.start(move || weather(city, crate::update::get_text));
        }
    }
}

fn city_setting(cfg: &Value) -> String {
    clean(
        match cfg.get("TopBarCity") {
            s @ (Value::Text(_) | Value::Short(..)) => s.string(),
            _ => cfg.text("IslandCity"),
        },
        60,
    )
}
impl App {
    fn calendar_tick(&mut self) {
        let now = time();
        if !(1901..=2100).contains(&now.year) {
            return;
        }
        let today = Date::at(&now);
        let minute = (now.hour * 60 + now.minute) as i32;
        let state = &mut self.widgets;
        if state.last_minute == Some(minute) && state.today == today {
            return;
        }
        let path = self.store.directory().join("calendar.json");
        let refresh = state.today != today || state.last_minute.is_none();
        if state.today != today && state.bar_calendar.date == state.today && state.bar_calendar.mode == 0 {
            state.bar_calendar.select(today);
            redraw(self.windows[STATUS]);
        }
        if state.today != today && state.date == state.today && state.draft.is_none() {
            state.select(today)
        }
        state.last_minute = Some(minute);
        state.today = today;
        let Ok(events) = state.calendar.get_or_insert_with(|| load_calendar(&path)) else { return };
        let utc =
            std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default().as_nanos()
                as i64
                / 100
                + 621355968000000000;
        let mut changed = false;
        for e in events.iter_mut() {
            changed |= e.mark(today, minute, utc);
        }
        if changed && !save_calendar(&path, events) {
            state.message = "日程提醒状态未能保存"
        }
        if refresh || changed {
            let items = events
                .iter()
                .filter(|e| e.sent != 0 && e.occurrence / TICKS == today.index() as i64 + e.ahead as i64)
                .map(|e| {
                    let mut text = format!("{} · {}", KINDS[e.kind], e.when());
                    if e.lunar {
                        if let Some(d) = Date::from_index((e.occurrence / TICKS) as i32) {
                            text.push_str(" 农历");
                            text.push_str(&d.lunar().label());
                        }
                    }
                    (e.id, e.sent, (e.occurrence / TICKS) as i32, e.name.clone(), text)
                })
                .collect::<Vec<_>>();
            self.inbox_calendar(items.into_iter());
        }
    }
    pub(super) fn island_weather(&self, c: &Canvas, hits: &mut Hits, b: Rect) {
        let w = &self.widgets.island;
        let t = time();
        let day = ["日", "一", "二", "三", "四", "五", "六"][t.weekday as usize % 7];
        c.glyph(rect(b.x + 12, b.y + 9, 18, 22), 0xe787, 13, SUB);
        c.text(rect(b.x + 35, b.y + 9, 120, 22), &format!("星期{day}"), 13, TEXT);
        let line = if let Some(f) = &w.forecast {
            format!("{}　{}　{}°C", f.location, f.summary, f.temperature)
        } else if !w.weather.status.is_empty() {
            w.weather.status.into()
        } else if w.city.is_empty() {
            "设置天气城市".into()
        } else {
            w.city.clone()
        };
        c.bold(rect(b.x + 14, b.y + 37, b.w() - 28, 34), &line, 16, TEXT);
        c.text(rect(b.x + 14, b.y + 76, b.w() - 28, 22), "天气数据 Open-Meteo", 11, SUB);
        hits.push((b, A::IslandCity));
    }
    pub(super) fn island_news(&self, c: &Canvas, hits: &mut Hits, b: Rect) {
        let w = &self.widgets;
        if w.feed.is_empty() {
            c.fill(b, 14, PLATE);
            c.center(b, if w.news.status.is_empty() { "查看最新科技新闻" } else { w.news.status }, 14, SUB);
            hits.push((b, A::Widget(1)));
            return;
        }
        for (i, item) in w.feed.iter().take(3).enumerate() {
            let line = rect(b.x, b.y + i as i32 * 31, b.w(), 30);
            let a = A::Island(20 + i);
            if self.hover[ISLAND] == a {
                c.fill(line, 8, PLATE);
            }
            c.fill(rect(line.x + 8, line.y + 13, 5, 5), 3, ACCENT);
            c.text(rect(line.x + 22, line.y, line.w() - 30, 30), &item.title, 14, TEXT);
            hits.push((line, a));
        }
        let more = rect(b.x, b.bottom - 30, b.w(), 30);
        c.center(more, "更多新闻  ›", 13, ACCENT);
        hits.push((more, A::Widget(1)));
    }
    pub(super) fn island_widget_action(&mut self, id: usize) {
        let mode = self.island_mode();
        if self.testing || self.island.inbox {
            return;
        }
        let w = &mut self.widgets;
        match (mode, id) {
            (0, 6) if self.backup.is_none() => {
                w.island.weather.next = None;
                w.island.start(self.root.cfg().text("IslandCity"));
            }
            (2, 6) => {
                w.news.next = None;
                w.start(NEWS);
            }
            (2, 20..=22) => {
                if let Some(item) = w.feed.get(id - 20) {
                    self.worker.launch(item.url());
                }
            }
            _ => {}
        }
    }
    pub(super) fn widget_tick(&mut self) {
        if self.testing {
            return;
        }
        let open = visible(self.windows[WIDGETS]);
        let island = self.expanded && !self.island.inbox && visible(self.windows[ISLAND]);
        let mode = self.island_mode();
        if self.tick % 5 == 0 {
            self.calendar_tick();
            let cfg = self.root.cfg();
            let bar = cfg.flag("ShowTopBar") && self.bar_flags() & 1024 != 0;
            let news_visible = cfg.flag("ShowTopBar") && self.bar_flags() & 2048 != 0;
            if news_visible {
                let reading = self.hover[BAR] == A::Widget(NEWS) || self.widget_open(A::Widget(NEWS));
                if self.widgets.rotate_news(Instant::now(), reading) {
                    redraw(self.windows[BAR]);
                }
            }
            if island && mode == 0 && self.backup.is_none() {
                self.widgets.island.start(cfg.text("IslandCity"));
            }
            if bar || (open && self.widgets.mode == WEATHER) {
                let city = city_setting(cfg);
                let state = &mut self.widgets;
                if city != state.city {
                    state.forecast = None;
                    state.city = city;
                    state.weather.status = "";
                    state.weather.next = Some(Instant::now() + Duration::from_secs(1));
                    redraw(self.windows[BAR]);
                }
                if self.backup.is_none() {
                    state.start(WEATHER)
                }
            }
            if (open && self.widgets.mode == NEWS) || (island && mode == 2) || news_visible {
                self.widgets.start(NEWS);
            }
            if open {
                if self.widgets.zoom != self.dpi {
                    self.widgets.layout(self.windows[WIDGETS], self.dpi, &self.fonts, false);
                }
                redraw(self.windows[WIDGETS]);
            }
        }
        let feed_card =
            visible(self.windows[STATUS]) && matches!(self.status_anchor(), A::Widget(WEATHER | NEWS));
        let state = &mut self.widgets;
        if let Some(result) = state.island.weather.poll(900) {
            if state.island.pending != state.island.city {
                state.island.weather.next = None;
            } else if let Some(f) = result {
                state.island.forecast = Some(f);
            }
            if island && mode == 0 {
                redraw(self.windows[ISLAND]);
            }
        }
        if let Some(result) = state.weather.poll(900) {
            if island && mode == 0 {
                redraw(self.windows[ISLAND]);
            }
            if feed_card {
                redraw(self.windows[STATUS]);
            }
            if state.city != state.pending_city {
                state.weather.next = None;
                state.weather.status = "";
            } else if let Some(f) = result {
                state.forecast = Some(f)
            } else {
                state.forecast = None;
            }
            if visible(self.windows[BAR]) {
                redraw(self.windows[BAR]);
            }
            if open {
                redraw(self.windows[WIDGETS]);
            }
        }
        if let Some(result) = state.news.poll(600) {
            if island && mode == 2 {
                redraw(self.windows[ISLAND]);
            }
            if let Some(headlines) = result {
                state.set_headlines(headlines, Instant::now());
            }
            if visible(self.windows[BAR]) {
                redraw(self.windows[BAR]);
            }
            if feed_card {
                redraw(self.windows[STATUS]);
            }
            if open {
                redraw(self.windows[WIDGETS]);
            }
        }
    }
    pub(super) fn widget_target(&mut self, day: i32) {
        if let Some(d) = Date::from_index(day) {
            self.widgets.select(d);
            redraw(self.windows[WIDGETS]);
        }
    }
    pub(super) fn widget_scroll(&mut self, direction: i32) {
        if self.widgets.mode == CALENDAR && (self.widgets.draft.is_none() || self.widgets.picking.is_some()) {
            self.widgets.move_by(direction.signum());
            redraw(self.windows[WIDGETS]);
        }
    }
    pub(super) fn widget_action(&mut self, id: usize) {
        if id == CALENDAR {
            if self.widgets.mode == CALENDAR && self.widgets.draft.is_some() {
                return;
            }
            self.calendar_tick();
        }
        let w = &mut self.widgets;
        w.message = "";
        if id != REMOVE {
            w.confirm = false;
        }
        let mut layout = false;
        match id {
            WEATHER | NEWS | CALENDAR => {
                if w.mode == CALENDAR && w.draft.is_some() {
                    w.paused_fields = Some(Box::new(w.edits.map(title)));
                }
                w.mode = id;
                layout = true;
                if id == CALENDAR && w.draft.is_none() {
                    w.select(w.today)
                }
                if id == WEATHER {
                    let city = city_setting(self.root.cfg());
                    if w.city != city {
                        w.city = city;
                        w.weather.status = "";
                        w.forecast = None;
                        w.weather.next = None;
                    }
                }
                if !self.testing && (id == NEWS || self.backup.is_none()) {
                    w.start(id)
                }
            }
            APPLY if w.mode == WEATHER => {
                let city = clean(&title(w.edits[0]), 60);
                if city != w.city {
                    let old = self.root.cfg().get("TopBarCity").clone();
                    self.root.options().set("TopBarCity", city.clone());
                    if self.backup.is_none() && !self.persist() {
                        self.root.options().set("TopBarCity", old);
                        self.widgets.message = "城市尚未保存";
                        redraw(self.windows[WIDGETS]);
                        return;
                    }
                    self.widgets.city = city;
                    self.widgets.forecast = None;
                    self.widgets.weather.status = "";
                    redraw(self.windows[BAR]);
                }
                if self.backup.is_some() {
                    self.widgets.message = "保存设置后会自动更新天气。"
                } else {
                    self.widget_action(REFRESH);
                    return;
                }
            }
            REFRESH => {
                if w.mode == WEATHER {
                    w.weather.next = None;
                } else {
                    w.news.next = None;
                }
                if !self.testing {
                    w.start(w.mode)
                }
            }
            HEADLINE..CHOICE if w.mode == NEWS && !self.testing => {
                if let Some(item) = w.feed.get(id - HEADLINE) {
                    self.worker.launch(item.url());
                }
            }
            PRIOR | NEXT => w.move_by(if id == PRIOR { -1 } else { 1 }),
            TODAY => w.select(w.today),
            MONTH | YEAR => {
                w.choice = if w.choice == id { 0 } else { id };
                w.browse = w.date.year;
            }
            CHOICE..CELL => {
                let pos = (id - CHOICE) as i32;
                if w.choice == YEAR && w.year_start() + pos <= 2100 {
                    w.browse = w.year_start() + pos;
                    w.choice = MONTH;
                } else if w.choice == MONTH && pos < 12 {
                    w.select(Date { year: w.browse, month: pos + 1, ..w.date }.clipped())
                }
            }
            CELL..EVENT => {
                if let Some(day) = w.cell((id - CELL) as i32) {
                    w.select(day);
                }
            }
            NEW if matches!(w.calendar, Some(Ok(_))) => {
                let minute =
                    if w.date == w.today { (w.last_minute.unwrap_or(530) + 10).min(1439) } else { 540 };
                w.draft = Some(Event { start: w.date, minute, ..Event::default() });
                layout = true;
            }
            PICK_DATE if w.draft.is_some() => {
                w.picking = Some(w.date);
                w.select(w.draft.as_ref().unwrap().start);
                w.layout(self.windows[WIDGETS], self.dpi, &self.fonts, false);
            }
            KEEP_DATE | CANCEL if w.picking.is_some() => {
                let original = w.picking.take().unwrap();
                if id == KEEP_DATE {
                    if let Some(e) = &mut w.draft {
                        e.start = w.date;
                    }
                } else {
                    w.select(original);
                }
                w.choice = 0;
                w.layout(self.windows[WIDGETS], self.dpi, &self.fonts, false);
            }
            KIND..HEADLINE if id < KIND + 3 => {
                if let Some(e) = &mut w.draft {
                    e.kind = id - KIND;
                    e.annual = e.kind != 0;
                }
            }
            LUNAR | ANNUAL => {
                if let Some(e) = &mut w.draft {
                    if id == LUNAR {
                        e.lunar = !e.lunar
                    } else {
                        e.annual = !e.annual
                    }
                }
            }
            CANCEL => {
                w.draft = None;
                layout = true
            }
            REMOVE if !w.confirm => {
                w.confirm = true;
                w.message = "再点一次确认删除这条日程。";
            }
            SAVE | REMOVE => match w.commit(&self.store.directory().join("calendar.json"), id == REMOVE) {
                Ok(()) => {
                    self.calendar_tick();
                    layout = true
                }
                Err(message) => w.message = message,
            },
            NEXT_EVENT | PREV_EVENT => {
                w.first = w
                    .first
                    .saturating_add_signed(if id == NEXT_EVENT { 1 } else { -1 })
                    .min(w.agenda().len().saturating_sub(2));
            }
            EVENT.. => {
                if let Some(e) = w.events().iter().find(|v| v.id as usize == id - EVENT && v.matches(w.date))
                {
                    w.draft = Some(e.clone());
                    layout = true;
                }
            }
            _ => {}
        }
        if layout {
            self.widgets.layout(self.windows[WIDGETS], self.dpi, &self.fonts, true);
            if self.widgets.mode == CALENDAR {
                if let Some(fields) = self.widgets.paused_fields.take() {
                    for (h, text) in self.widgets.edits.into_iter().zip(fields.iter()) {
                        set_text(h, text);
                    }
                }
            }
        }
        redraw(self.windows[WIDGETS]);
    }
}

// Same Hong Kong Observatory civil dates (UTC+8) as the release calendar, 1901–2100.
// Each term uses two bits relative to its earliest day. Bits 48, 49–53, 54–57,
// and 58–61 hold Jan 1 lunar month minus 11, day, leap slot and completed
// month count. Bit i in the second word is the extra day in lunar month i.
const EARLIEST: [i32; 24] =
    [4, 19, 3, 18, 4, 19, 4, 19, 4, 20, 4, 20, 6, 22, 6, 22, 6, 22, 7, 22, 6, 21, 6, 21];
#[rustfmt::skip]
const YEARS:[(u64,u16);200]=[
    (0x30166aaaa6aa9a5a, 0x0d4a), // 1901
    (0x342caaaaaabaaa6a, 0x1a95), // 1902
    (0x31c7aaabbabbafaa, 0x0c95), // 1903
    (0x301c5aa665a65aab, 0x092e), // 1904
    (0x34346aaaa6aa9a5a, 0x0a6d), // 1905
    (0x318faaaaaaaaaa6a, 0x0aad), // 1906
    (0x3022aaabbabbafaa, 0x05aa), // 1907
    (0x34385aa665a65aab, 0x0d65), // 1908
    (0x31156aaaa6aa9a5a, 0x0ea5), // 1909
    (0x3028aaaaaaaaaa6a, 0x0d4a), // 1910
    (0x3203aaabbabbafaa, 0x064a), // 1911
    (0x301a5aa665a65aab, 0x0c97), // 1912
    (0x34306aaaa6aa9a56, 0x092e), // 1913
    (0x31cdaaaaaaaa9a5a, 0x0957), // 1914
    (0x3020aaabaabaaeaa, 0x0ab6), // 1915
    (0x3434569665a65aaa, 0x15ac), // 1916
    (0x31115aa6a6a69a56, 0x06d2), // 1917
    (0x30266aaaaaaa9a5a, 0x06a5), // 1918
    (0x36bcaaabaabaaeaa, 0x164b), // 1919
    (0x3016569665a65aaa, 0x0a4b), // 1920
    (0x342e5aa6a6a65a56, 0x1497), // 1921
    (0x31c96aaaaaaa9a5a, 0x049b), // 1922
    (0x301eaaabaabaaa6a, 0x095b), // 1923
    (0x3432569665a65aaa, 0x0ada), // 1924
    (0x318f5aa6a6a65a56, 0x0b6a), // 1925
    (0x30226aaaa6aa9a5a, 0x0b52), // 1926
    (0x3438aaaaaabaaa6a, 0x1aa5), // 1927
    (0x3113555665665aaa, 0x0d25), // 1928
    (0x342a5aa665a65a56, 0x1a4b), // 1929
    (0x32056aaaa6aa9a5a, 0x0a4d), // 1930
    (0x301aaaaaaabaaa6a, 0x04ad), // 1931
    (0x3430555665665aaa, 0x095d), // 1932
    (0x31cd5aa665a65a56, 0x056d), // 1933
    (0x30206aaaa6aa9a5a, 0x0d6a), // 1934
    (0x3434aaaaaaaaaa6a, 0x1b52), // 1935
    (0x314f555665665aaa, 0x0d92), // 1936
    (0x30265aa665a65a56, 0x0d25), // 1937
    (0x36bc6aaaa6aa9a5a, 0x1a4d), // 1938
    (0x3016aaaaaaaaaa6a, 0x0a4e), // 1939
    (0x342c555665665aaa, 0x14ae), // 1940
    (0x32095aa665a65a56, 0x04b6), // 1941
    (0x301e6aaaa6aa9a5a, 0x0ab5), // 1942
    (0x3432aaaaaaaaaa6a, 0x15aa), // 1943
    (0x318d555665655aaa, 0x06aa), // 1944
    (0x3024569665a65a56, 0x0e93), // 1945
    (0x34386aa6a6aa9a56, 0x0d26), // 1946
    (0x3115aaaaaaaa9a5a, 0x0527), // 1947
    (0x342a5556556559aa, 0x0a57), // 1948
    (0x3247569665a65a55, 0x0a5b), // 1949
    (0x301a6aa6a6a65a56, 0x04da), // 1950
    (0x3430aaaaaaaa9a5a, 0x0ab5), // 1951
    (0x31cb5556556559aa, 0x0b55), // 1952
    (0x3020569665a65a55, 0x06ca), // 1953
    (0x34365aa6a6a65a56, 0x1695), // 1954
    (0x31516aaaa6aa9a5a, 0x0a95), // 1955
    (0x30265556556555aa, 0x052b), // 1956
    (0x3283569665a65a55, 0x052b), // 1957
    (0x30185aa665a65a56, 0x0a5d), // 1958
    (0x342c6aaaa6aa9a5a, 0x155a), // 1959
    (0x320755555565556a, 0x056a), // 1960
    (0x301e555665665a55, 0x0b55), // 1961
    (0x34325aa665a65a56, 0x1b4a), // 1962
    (0x318d6aaaa6aa9a5a, 0x0d4a), // 1963
    (0x302255555565556a, 0x0a95), // 1964
    (0x343a555665665a55, 0x192b), // 1965
    (0x31555aa665a65a56, 0x092e), // 1966
    (0x342a6aaaa6aa9a5a, 0x0a6d), // 1967
    (0x324555555555556a, 0x0ab5), // 1968
    (0x301a555665665a55, 0x05aa), // 1969
    (0x34305aa665a65a56, 0x0da5), // 1970
    (0x31cb6aaaa6aa9a5a, 0x0ea5), // 1971
    (0x301e55555555556a, 0x0d4a), // 1972
    (0x3436555665655a55, 0x0c96), // 1973
    (0x31935aa665a65a56, 0x0c97), // 1974
    (0x30266aa6a6aa9a5a, 0x092e), // 1975
    (0x328355555555456a, 0x0957), // 1976
    (0x3018555655655a55, 0x0ab6), // 1977
    (0x342c5a9665a65a56, 0x15b4), // 1978
    (0x32076aa6a6a69a5a, 0x06d2), // 1979
    (0x301c55555555456a, 0x06a5), // 1980
    (0x3434555655655a55, 0x164b), // 1981
    (0x318f569665a65a56, 0x0a4b), // 1982
    (0x30246aa6a6a65a56, 0x0497), // 1983
    (0x377a55555155455a, 0x0937), // 1984
    (0x3016555655655955, 0x095b), // 1985
    (0x342a569665a65a55, 0x0ada), // 1986
    (0x32055aa6a5a65a56, 0x0b6a), // 1987
    (0x301815555155455a, 0x0b54), // 1988
    (0x3430555555655555, 0x1aa5), // 1989
    (0x31cb569665665a55, 0x0d25), // 1990
    (0x30205aa665a65a56, 0x0a4b), // 1991
    (0x343615555155455a, 0x149b), // 1992
    (0x3153555555655515, 0x04ad), // 1993
    (0x3028555665665a55, 0x095d), // 1994
    (0x32835aa665a65a56, 0x09ad), // 1995
    (0x301615555155455a, 0x0d6a), // 1996
    (0x342c555555555515, 0x1b54), // 1997
    (0x31c7555665665a55, 0x0d92), // 1998
    (0x301c5aa665a65a56, 0x0d26), // 1999
    (0x343215555155455a, 0x1a4d), // 2000
    (0x318f555555555515, 0x0a56), // 2001
    (0x3024555665665a55, 0x04ae), // 2002
    (0x343a5aa665a65a56, 0x096d), // 2003
    (0x311515555155455a, 0x0ab5), // 2004
    (0x342a555555555515, 0x15aa), // 2005
    (0x3245555655655a55, 0x06aa), // 2006
    (0x301a5aa665a65a56, 0x0e93), // 2007
    (0x342e15515155455a, 0x0d26), // 2008
    (0x31cd555555554515, 0x0527), // 2009
    (0x3022555655655a55, 0x0a57), // 2010
    (0x34365a9665a65a56, 0x14b6), // 2011
    (0x319115515151455a, 0x055a), // 2012
    (0x3028555551554515, 0x0ad5), // 2013
    (0x32c3555655655a55, 0x0b55), // 2014
    (0x3016569665a65a56, 0x074a), // 2015
    (0x342c155151510556, 0x1695), // 2016
    (0x3209555551554505, 0x0a95), // 2017
    (0x301e555655655955, 0x052b), // 2018
    (0x3434569665665a55, 0x1257), // 2019
    (0x318f155110510556, 0x0a5d), // 2020
    (0x3024155551554505, 0x055a), // 2021
    (0x343a555555655555, 0x0ad5), // 2022
    (0x3115569665665a55, 0x0b65), // 2023
    (0x3428055110510556, 0x1b4a), // 2024
    (0x3205155551554505, 0x0d4a), // 2025
    (0x301a555555555515, 0x0c95), // 2026
    (0x3430555665665a55, 0x192d), // 2027
    (0x31cb055110510556, 0x092e), // 2028
    (0x3022155551554505, 0x02ad), // 2029
    (0x3438555555555515, 0x156b), // 2030
    (0x3151555665665a55, 0x05ac), // 2031
    (0x3026055110510556, 0x0da5), // 2032
    (0x3343155551554505, 0x0ea5), // 2033
    (0x3056555555555515, 0x0d4a), // 2034
    (0x342c555655655a55, 0x0c96), // 2035
    (0x3209055110510556, 0x0497), // 2036
    (0x3020155551554505, 0x092f), // 2037
    (0x3434555555555515, 0x12ae), // 2038
    (0x31cf555655655a55, 0x0ab6), // 2039
    (0x3022055110510556, 0x06b4), // 2040
    (0x343a155151514505, 0x0da9), // 2041
    (0x3115555555554515, 0x06a5), // 2042
    (0x342a555655655a55, 0x164b), // 2043
    (0x3245054110510556, 0x0a4b), // 2044
    (0x301c155151510505, 0x0497), // 2045
    (0x3432555551554515, 0x0957), // 2046
    (0x31cd555655655a55, 0x095b), // 2047
    (0x3020014110110556, 0x02da), // 2048
    (0x3438155110510501, 0x16d5), // 2049
    (0x3151555551554505, 0x0b54), // 2050
    (0x3026555555655555, 0x0b25), // 2051
    (0x36fc014110110555, 0x1a4b), // 2052
    (0x3018155110510501, 0x0a4b), // 2053
    (0x342e555551554505, 0x149b), // 2054
    (0x3209555555555555, 0x04ad), // 2055
    (0x301e014110110555, 0x095d), // 2056
    (0x3434055110510501, 0x155a), // 2057
    (0x318f155551554505, 0x0daa), // 2058
    (0x3022555555555555, 0x0d54), // 2059
    (0x3438000110110555, 0x1d25), // 2060
    (0x3155055110510501, 0x0d26), // 2061
    (0x342a155551554505, 0x1a4d), // 2062
    (0x3245555555555515, 0x0a56), // 2063
    (0x301a000110110555, 0x04ae), // 2064
    (0x3432055110510501, 0x096d), // 2065
    (0x31cd155551554505, 0x0ab5), // 2066
    (0x3020555555555515, 0x05aa), // 2067
    (0x3436000100100555, 0x0d95), // 2068
    (0x3193055110510501, 0x0e95), // 2069
    (0x3026155151514505, 0x0d2a), // 2070
    (0x3283555555555515, 0x052b), // 2071
    (0x3018000100100555, 0x0a57), // 2072
    (0x342e054110510501, 0x14b6), // 2073
    (0x3209155151514505, 0x055a), // 2074
    (0x301e555551554515, 0x0ad5), // 2075
    (0x3432000100100555, 0x16aa), // 2076
    (0x318f054110510501, 0x074a), // 2077
    (0x3024155150510505, 0x0695), // 2078
    (0x343a555551554515, 0x152b), // 2079
    (0x3155000100100555, 0x092b), // 2080
    (0x342c014110110501, 0x125b), // 2081
    (0x3247155110510505, 0x029d), // 2082
    (0x301c555551554505, 0x055b), // 2083
    (0x3430000000100055, 0x0ad5), // 2084
    (0x31cd014110110500, 0x0b65), // 2085
    (0x3020155110510501, 0x0b4a), // 2086
    (0x3436555551554505, 0x1a95), // 2087
    (0x3191000000000055, 0x0c95), // 2088
    (0x3028014110110500, 0x0a2d), // 2089
    (0x3283055110510501, 0x092e), // 2090
    (0x3018155551554505, 0x02ad), // 2091
    (0x342e000000000055, 0x156d), // 2092
    (0x3209000110110500, 0x05ac), // 2093
    (0x301e055110510501, 0x0da9), // 2094
    (0x3432155551554505, 0x1d4a), // 2095
    (0x318d000000000015, 0x0e4a), // 2096
    (0x3024000100110500, 0x0d16), // 2097
    (0x343a055110510501, 0x0a2e), // 2098
    (0x3117155551554505, 0x0937), // 2099
    (0x342a555555555515, 0x12ae), // 2100
];
