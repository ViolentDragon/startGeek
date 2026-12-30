//! The panel image belongs to the settings draft. A preset only changes
//! the selection, so the last local picture can be reselected without I/O.
use super::*;
use std::{sync::Arc, thread, time::Duration};

const IMPORT: usize = 0;
const CLEAR: usize = 1;
const LOCAL: usize = 2;
const RESET: usize = 3;
const COLOR: usize = 4;
const RESET_LABELS: usize = 7;
const COLORS: [(&str, &str, u32); 3] = [
    ("背景", "BackgroundColor", 0xdfebfa),
    ("文字", "LabelColor", 0x000000),
    ("强调色", "AccentColor", 0x514b9e),
];
const BUSY: &str = "正在处理本地壁纸…";

#[derive(Default)]
pub(crate) struct Appearance {
    slider: Option<&'static str>,
    pending: Option<thread::JoinHandle<Option<Vec<u8>>>>,
    dismissed: Option<Instant>,
}
#[repr(C)]
struct Choose {
    size: u32,
    owner: H,
    instance: H,
    color: u32,
    custom: *mut u32,
    flags: u32,
    data: H,
    hook: H,
    template: H,
}
extern "system" {
    fn ChooseColorW(dialog: &mut Choose) -> i32;
}
fn choose(owner: H, rgb: u32) -> Option<u32> {
    let mut custom = [0xffffffu32; 16];
    for (swatch, (_, _, value)) in custom.iter_mut().zip(COLORS) {
        *swatch = bgr(value);
    }
    let mut request = Choose {
        size: std::mem::size_of::<Choose>() as u32,
        owner,
        instance: 0,
        color: bgr(rgb),
        custom: custom.as_mut_ptr(),
        flags: 3,
        data: 0,
        hook: 0,
        template: 0,
    };
    (unsafe { ChooseColorW(&mut request) } != 0).then(|| bgr(request.color))
}
fn swatch(theme: &Value, index: usize) -> u32 {
    let (_, key, fallback) = COLORS[index];
    u32::from_str_radix(theme.text(key).trim_start_matches('#'), 16).unwrap_or(fallback) & 0xffffff
}
fn local(theme: &Value) -> bool {
    matches!(theme.get("BackgroundPng"),Value::Image(b) if !b.is_empty())
}
fn set_color(theme: &mut Value, index: usize, rgb: u32) {
    theme.set(COLORS[index].1, format!("#{:06X}", rgb & 0xffffff));
}
impl App {
    pub(crate) fn appearance_busy(&self) -> bool {
        self.appearance.pending.is_some()
    }
    pub(crate) fn appearance_reset(&mut self) {
        // The detached worker owns only the file name, no app pointer or
        // window. A late completion cannot change the next settings draft.
        self.appearance = Appearance::default();
        if self.status == BUSY {
            self.status.clear();
        }
        self.wall.clear();
    }
    fn appearance_changed(&mut self) {
        self.wall.clear();
        redraw(self.windows[PREFS]);
        if visible(self.windows[PANEL]) {
            redraw(self.windows[PANEL]);
        }
    }
    pub(crate) fn appearance_preset(&mut self, index: usize) {
        if self.backup.is_none() || self.page != 4 {
            return;
        }
        let Some(&(_, id, _)) = WALLS.get(index) else { return };
        self.appearance_reset();
        self.root.options().field("Appearance").set("WallpaperId", id);
        self.status.clear();
        self.appearance_changed();
    }
    fn begin_image(&mut self, file: String) {
        let worker = thread::Builder::new()
            .name("panel-wallpaper".into())
            .spawn(move || library_editor::import_scaled(Path::new(&file), 1920));
        self.appearance.pending = worker.ok();
        self.status =
            if self.appearance_busy() { BUSY } else { "暂时无法处理壁纸，请稍后再试。" }.into();
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn appearance_tick(&mut self) {
        if !self.appearance.pending.as_ref().is_some_and(|w| w.is_finished()) {
            return;
        }
        let Some(worker) = self.appearance.pending.take() else { return };
        if self.backup.is_none() {
            return;
        }
        if let Ok(Some(bytes)) = worker.join() {
            let theme = self.root.options().field("Appearance");
            theme.set("BackgroundPng", Value::Image(Arc::from(bytes)));
            theme.remove_key("WallpaperId");
            if self.page == 4 || self.status == BUSY {
                self.status = if theme.num("Opacity", 32) == 0 {
                    "已选择本地壁纸。调高壁纸不透明度后即可显示。"
                } else {
                    "已选择本地壁纸，保存设置后生效。"
                }
                .into();
            }
            self.appearance_changed();
        } else {
            self.status = "图片无法读取，请选择有效的 PNG、JPG 或 BMP 图片。".into();
            redraw(self.windows[PREFS]);
        }
    }
    pub(crate) fn appearance_action(&mut self, id: usize) {
        if self.backup.is_none() || self.page != 4 || self.prompt != A::None {
            return;
        }
        if id == IMPORT || (COLOR..COLOR + COLORS.len()).contains(&id) {
            // The native dialog pumps messages. A double-click queued
            // around its close must not immediately reopen the picker.
            if self.testing
                || self.appearance_busy()
                || self.appearance.dismissed.is_some_and(|t| t.elapsed() < Duration::from_millis(400))
            {
                return;
            }
            let owner = self.windows[PREFS];
            if id == IMPORT {
                let selected = pick(owner, "面板壁纸\0*.png;*.jpg;*.jpeg;*.bmp\0", false);
                self.appearance.dismissed = Some(Instant::now());
                if let Some(file) = selected.into_iter().next() {
                    self.begin_image(file);
                }
                return;
            }
            let i = id - COLOR;
            let value = choose(owner, swatch(self.root.cfg().get("Appearance"), i));
            self.appearance.dismissed = Some(Instant::now());
            let Some(rgb) = value else { return };
            set_color(self.root.options().field("Appearance"), i, rgb);
        } else {
            let theme = self.root.options().field("Appearance");
            match id {
                RESET_LABELS => {
                    theme.remove_key("LabelColor");
                    theme.remove_key("LabelSize");
                }
                CLEAR => {
                    theme.remove_key("BackgroundPng");
                }
                LOCAL if local(theme) => {
                    theme.remove_key("WallpaperId");
                }
                RESET => {
                    for key in [
                        "DesktopTransparency",
                        "DarkSettings",
                        "WallpaperId",
                        "BackgroundPng",
                        "Opacity",
                        "Fit",
                        "LabelSize",
                        "BackgroundColor",
                        "LabelColor",
                        "AccentColor",
                    ] {
                        theme.remove_key(key);
                    }
                }
                _ => return,
            }
            self.appearance.pending = None;
        }
        self.status.clear();
        self.appearance_changed();
    }
    pub(crate) fn appearance_pointer(&mut self, m: &Msg, p: Point) -> bool {
        if self.page != 4 || self.backup.is_none() || self.prompt != A::None || m.id == 0x215 {
            self.appearance.slider = None;
            return false;
        }
        if m.id == 0x201 {
            self.appearance.slider = None;
            if let A::Select(key @ ("DesktopTransparency" | "Opacity" | "LabelSize"), -1) = self.hit(PREFS, p)
            {
                self.drag = None;
                self.appearance.slider = Some(key);
                if !self.testing {
                    unsafe {
                        SetCapture(m.hwnd);
                    }
                }
            }
        }
        let Some(key) = self.appearance.slider else {
            return false;
        };
        if !matches!(m.id, 0x200..=0x202) {
            return false;
        }
        let percent = ((p.x - 456).clamp(0, 400) + 2) / 4;
        let value = if key == "LabelSize" { 10 + (percent + 5) / 10 } else { percent };
        if self.root.cfg().get("Appearance").num(key, -1) != value {
            change(&mut self.root, key).set(key, value);
            self.appearance_changed();
        }
        if m.id == 0x202 {
            self.appearance.slider = None;
            if !self.testing {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
        true
    }
    #[cfg(native_test)]
    pub(crate) fn appearance_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        let (original, status, page) = (self.root.clone(), self.status.clone(), self.page);
        self.settings(4);
        self.paint(PREFS);
        for (mode, want) in [(1, "#000000"), (2, "#FFFFFF"), (0, "")] {
            let a = A::Select("LabelMode", mode);
            assert!(self.hits[PREFS].iter().any(|(_, key)| *key == a));
            self.action(PREFS, a);
            assert_eq!(self.root.cfg().get("Appearance").text("LabelColor"), want);
        }
        for (key, y, x, expected) in
            [("DesktopTransparency", 468, 640, 46), ("LabelSize", 578, 736, 17), ("Opacity", 414, 776, 80)]
        {
            for id in [0x201, 0x200, 0x202] {
                self.dispatch(Msg {
                    hwnd: self.windows[PREFS],
                    id,
                    l: (scale(if id == 0x201 { 456 } else { x }, self.dpi) | (scale(y, self.dpi) << 16)) as H,
                    ..Msg::default()
                });
            }
            assert_eq!(self.root.cfg().get("Appearance").num(key, -1), expected);
        }
        crate::app::check::capture(self, base, PREFS, "appearance-sliders");
        self.appearance_action(RESET_LABELS);
        let options = self.root.cfg().get("Appearance");
        assert_eq!(options.num("LabelSize", 14), 14);
        assert_eq!(options.num("DesktopTransparency", 0), 46);
        self.appearance_action(RESET);
        assert_eq!(self.root.cfg().get("Appearance").num("DesktopTransparency", 0), 0);
        let path = base.join("panel-sample.bmp");
        let mut bytes = [0u8; 70];
        bytes[..2].copy_from_slice(b"BM");
        for (i, n) in [(2, 70u32), (10, 54), (14, 40), (18, 2), (22, 2), (26, 24 << 16 | 1), (34, 16)] {
            bytes[i..i + 4].copy_from_slice(&n.to_le_bytes());
        }
        bytes[54..].fill(0xae);
        std::fs::write(&path, bytes).unwrap();
        let wait = |app: &mut App| {
            for _ in 0..500 {
                app.appearance_tick();
                if !app.appearance_busy() {
                    return;
                }
                thread::sleep(Duration::from_millis(5));
            }
            panic!("wallpaper import did not complete");
        };
        self.begin_image(path.to_string_lossy().into_owned());
        assert!(self.appearance_busy());
        self.finish(true);
        assert!(self.backup.is_some());
        wait(self);
        assert!(self.status.starts_with("已选择本地壁纸"));
        let theme = self.root.options().field("Appearance");
        assert!(local(theme));
        for (i, (_, _, v)) in COLORS.iter().enumerate() {
            set_color(theme, i, *v ^ 0x123456);
            assert_eq!(swatch(theme, i), *v ^ 0x123456);
        }
        let saved = base.join("panel-draft.json");
        crate::data::write(&saved, &self.root).unwrap();
        assert_eq!(crate::data::read(&saved).unwrap(), self.root);
        self.appearance_preset(2);
        assert!(local(self.root.cfg().get("Appearance")));
        self.appearance_action(LOCAL);
        assert!(self.root.cfg().get("Appearance").text("WallpaperId").is_empty());
        crate::app::check::capture(self, base, PREFS, "appearance-local");
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::Appearance(CLEAR)));
        assert_eq!(self.hits[PREFS].iter().filter(|(_, a)| matches!(a, A::Wallpaper(_))).count(), 9);
        let previous = self.root.clone();
        std::fs::write(&path, b"not a picture").unwrap();
        self.begin_image(path.to_string_lossy().into_owned());
        wait(self);
        assert_eq!(previous, self.root);
        self.appearance_action(CLEAR);
        self.appearance_action(CLEAR);
        assert!(!local(self.root.cfg().get("Appearance")));
        self.appearance.pending = Some(thread::spawn(|| Some(vec![1, 2, 3])));
        self.appearance_action(RESET);
        self.appearance_tick();
        assert!(!self.appearance_busy());
        let theme = self.root.cfg().get("Appearance");
        assert!(!local(theme));
        assert_eq!(swatch(theme, 2), COLORS[2].2);
        self.root = original;
        self.status = status;
        self.settings(page);
    }
    pub(super) fn appearance_view(&mut self, f: &mut Form) {
        self.gallery.prepare(self.windows[PREFS]);
        let c = f.c;
        let theme = self.root.cfg().get("Appearance");
        let custom = local(theme);
        let selected = theme.text("WallpaperId");
        let active = custom && selected.is_empty();
        let preset = WALLS.iter().position(|w| w.1 == selected).unwrap_or(0);
        f.button(rect(842, 13, 110, 34), A::Appearance(RESET), "恢复默认", false);
        f.button(rect(657, 13, 174, 34), A::Appearance(RESET_LABELS), "恢复字号和文字颜色", false);
        c.box_at(rect(217, 65, 735, 51), 12, f.s.card, f.s.stroke);
        c.bold(rect(237, 65, 180, 51), "深色设置界面", 15, f.s.text);
        f.toggle(886, 80, "DarkSettings", self.dark_mode());
        c.bold(rect(217, 121, 216, 44), "面板壁纸", 16, f.s.text);
        if custom {
            f.button(
                rect(602, 126, 112, 34),
                A::Appearance(LOCAL),
                if active { "正在使用本地" } else { "使用本地" },
                active,
            );
            f.button(rect(722, 126, 98, 34), A::Appearance(CLEAR), "清除本地", false);
        }
        f.button(
            rect(828, 126, 124, 34),
            A::Appearance(IMPORT),
            if self.appearance_busy() { "处理中…" } else { "选择图片…" },
            false,
        );
        for (i, &(caption, _, _)) in WALLS.iter().enumerate() {
            let b = rect(217 + (i as i32 % 3) * 248, 170 + (i as i32 / 3) * 52, 239, 46);
            let on = !active && i == preset;
            let a = A::Wallpaper(i);
            c.box_at(
                b,
                10,
                if on || f.hot == a { f.s.soft } else { f.s.card },
                if on { f.s.highlight } else { f.s.stroke },
            );
            c.fill(
                rect(b.x + 11, b.y + 9, 28, 28),
                7,
                [0x4173ba, 0xeea75b, 0x588781, 0x67749c, 0xcc7882, 0x8eb1da, 0xdb7d62, 0x48896e, 0x7474b5][i],
            );
            self.gallery.draw(c, i, rect(b.x + 10, b.y + 6, 58, 34));
            c.text(rect(b.x + 81, b.y, 106, b.h()), caption, 14, f.s.text);
            if on {
                c.glyph(rect(b.right - 40, b.y, 34, b.h()), 0xe73e, 16, f.s.highlight);
            }
            f.hits.push((b, a));
        }
        for (i, (label, _, _)) in COLORS.iter().enumerate() {
            let a = A::Appearance(COLOR + i);
            let b = rect(217 + i as i32 * 248, 330, 239, 55);
            let rgb = swatch(theme, i);
            c.box_at(b, 12, if a == f.hot { f.s.soft } else { f.s.card }, f.s.stroke);
            if i == 1 {
                let mode = match theme.text("LabelColor").to_ascii_uppercase().as_str() {
                    "" => 0,
                    "#000000" | "#FF000000" => 1,
                    "#FFFFFF" | "#FFFFFFFF" => 2,
                    _ => -1,
                };
                f.choices(
                    rect(b.x + 5, b.y + 9, 178, 37),
                    "LabelMode",
                    mode,
                    &[("自动", 0), ("黑色", 1), ("白色", 2)],
                );
                let custom = rect(b.right - 47, b.y + 8, 40, 39);
                c.box_at(custom.inset(5), 7, rgb, f.s.stroke);
                c.glyph(custom, 0xe70f, 13, if rgb > 0x888888 { 0x142036 } else { 0xffffff });
                f.hits.push((custom, a));
                continue;
            }
            c.box_at(rect(b.x + 14, b.y + 14, 27, 27), 7, rgb, f.s.stroke);
            c.bold(rect(b.x + 53, b.y, 68, b.h()), label, 14, f.s.text);
            c.text(rect(b.x + 119, b.y, 88, b.h()), &format!("#{rgb:06X}"), 13, f.s.muted);
            c.glyph(rect(b.right - 31, b.y, 22, b.h()), 0xe70f, 13, f.s.muted);
            f.hits.push((b, a));
        }
        let size = match theme.num("LabelSize", 14) {
            0 => 14,
            n => n,
        };
        for (y, key, label, value) in [
            (390, "Opacity", "壁纸不透明度", theme.num("Opacity", 32).clamp(0, 100)),
            (445, "DesktopTransparency", "桌面透视度", theme.num("DesktopTransparency", 0).clamp(0, 100)),
            (500, "Fit", "壁纸适配", theme.num("Fit", 0)),
            (555, "LabelSize", "名称字号", size.clamp(10, 20)),
        ] {
            c.box_at(rect(217, y, 735, 50), 12, f.s.card, f.s.stroke);
            c.bold(rect(237, y, 200, 50), label, 15, f.s.text);
            if key == "Fit" {
                f.choices(rect(446, y + 7, 484, 36), key, value, &[("填充", 0), ("适应", 1), ("拉伸", 2)]);
                continue;
            }
            let label = if key == "LabelSize" { format!("{value} px") } else { format!("{value}%") };
            let x = 456 + if key == "LabelSize" { (value - 10) * 40 } else { value * 4 };
            let action = A::Select(key, -1);
            c.fill(rect(456, y + 23, 400, 4), 2, f.s.stroke);
            c.fill(rect(456, y + 23, x - 456, 4), 2, f.s.accent);
            c.box_at(rect(x - 9, y + 16, 18, 18), 9, 0xffffff, f.s.stroke);
            let r = if f.hot == action || self.appearance.slider == Some(key) { 7 } else { 5 };
            c.fill(rect(x - r, y + 25 - r, 2 * r, 2 * r), r, f.s.accent);
            c.center(rect(870, y, 68, 50), &label, 14, f.s.highlight);
            f.hits.push((rect(445, y + 5, 422, 40), action));
        }
    }
}
