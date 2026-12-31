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
    pub(crate) fn drop_wallpaper(&mut self, paths: &[PathBuf]) -> bool {
        if self.backup.is_none()
            || self.page != 4
            || !paths.iter().any(|p| {
                p.extension().is_some_and(|e| {
                    ["png", "jpg", "jpeg", "bmp"].iter().any(|ext| e.eq_ignore_ascii_case(ext))
                })
            })
        {
            return false;
        }
        if paths.len() != 1 {
            self.status = "请一次拖入一张壁纸。".into();
            redraw(self.windows[PREFS]);
        } else if !self.appearance_busy() {
            self.begin_image(paths[0].to_string_lossy().into_owned());
        }
        true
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
            if let A::Select(
                key @ ("DesktopTransparency" | "Opacity" | "LabelSize" | "AnimationDuration"),
                -1,
            ) = self.hit(PREFS, p)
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
        let x = (p.x - 326).clamp(0, 545);
        let value = match key {
            "LabelSize" => 10 + (x * 10 + 272) / 545,
            "AnimationDuration" => 50 + (x * 1950 + 272) / 545,
            _ => (x * 100 + 272) / 545,
        };
        let section = if key == "AnimationDuration" { "Dock" } else { "Appearance" };
        if self.root.cfg().get(section).num(key, -1) != value {
            let options = self.root.options().field(section);
            if key == "LabelSize" && value == 14 {
                options.remove_key(key);
            } else {
                options.set(key, value);
            }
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
        for (key, section, x, expected) in
            [("DesktopTransparency", 2, 577, 46), ("LabelSize", 1, 708, 17), ("Opacity", 2, 762, 80)]
        {
            self.jump_setting(section);
            self.paint(PREFS);
            let b = self.hits[PREFS].iter().find(|(_, a)| *a == A::Select(key, -1)).unwrap().0;
            let y = b.y + b.h() / 2;
            for id in [0x201, 0x200, 0x202] {
                self.dispatch(Msg {
                    hwnd: self.windows[PREFS],
                    id,
                    l: (scale(if id == 0x201 { 326 } else { x }, self.dpi) | (scale(y, self.dpi) << 16)) as H,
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
        assert!(!self.drop_wallpaper(&[base.join("entry.exe")]));
        assert!(self.drop_wallpaper(std::slice::from_ref(&path)));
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
        let y = 101 - self.sections.y;
        let c = f.c;
        let s = f.s;
        let cfg = self.root.cfg();
        let theme = cfg.get("Appearance");
        let custom = local(theme);
        let selected = theme.text("WallpaperId");
        let active = custom && selected.is_empty();
        let preset = WALLS.iter().position(|w| w.1 == selected).unwrap_or(0);
        let size = match theme.num("LabelSize", 14) {
            n @ 10..=20 => n,
            _ => 14,
        };
        if y + 228 > 101 {
            c.box_at(rect(217, y, 718, 63), 14, s.card, s.line);
            f.heading(y + 17, 0xe706, "设置背景");
            let setting = match theme.get("DarkSettings") {
                Value::Flag(false) => 1,
                Value::Flag(true) => 2,
                _ => 0,
            };
            f.choices(
                rect(652, y + 13, 264, 37),
                "SettingsTheme",
                setting,
                &[("跟随系统", 0), ("浅色", 1), ("暗色", 2)],
            );
            let scene = rect(217, y + 75, 718, 152);
            c.fill(scene, 14, 0x172f50);
            self.gallery.scenic(c, scene);
            let frame = rect(356, y + 91, 440, 120);
            c.tint(
                frame,
                12,
                swatch(theme, 0),
                ((100 - theme.num("Opacity", 32).clamp(0, 100)) * 255 / 100) as u32,
            );
            let label = match theme.text("LabelColor") {
                "" => c.ink(frame, 0),
                _ => swatch(theme, 1),
            };
            for (i, (caption, glyph, rgb)) in [
                ("终端", 0xe756, 0x155b71),
                ("浏览器", 0xe774, 0x145dbb),
                ("文件夹", 0xe8b7, 0xb55d12),
                ("笔记", 0xe70b, 0x6745a8),
                ("音乐", 0xe8d6, 0xb22c97),
            ]
            .into_iter()
            .enumerate()
            {
                let b = rect(395 + i as i32 * 81, y + 105, 35, 35);
                c.fill(b, 8, rgb);
                c.glyph(b, glyph, 22, 0xffffff);
                c.center(rect(b.x - 20, b.bottom + 2, 75, 24), caption, size, label);
            }
            c.fill(rect(543, y + 173, 67, 24), 12, 0xffffff);
            c.center_bold(rect(543, y + 173, 67, 24), "启格", 12, swatch(theme, 2));
        }
        let t = y + 239;
        if t + 155 > 101 {
            c.box_at(rect(217, t, 718, 155), 14, s.card, s.line);
            f.heading(t + 19, 0xe8d2, "软件名称");
            f.button(rect(834, t + 16, 82, 36), A::Appearance(RESET_LABELS), "恢复默认", false);
            self.theme_slider(f, t + 76, "LabelSize", "字号", size, 10, 20);
            c.text(rect(236, t + 102, 90, 37), "文字颜色", 13, s.body);
            let mode = match theme.text("LabelColor").to_ascii_uppercase().as_str() {
                "" => 0,
                "#000000" | "#FF000000" => 1,
                "#FFFFFF" | "#FFFFFFFF" => 2,
                _ => -1,
            };
            f.choices(
                rect(326, t + 102, 473, 37),
                "LabelMode",
                mode,
                &[("自动", 0), ("黑色", 1), ("白色", 2)],
            );
            f.button(rect(809, t + 102, 107, 37), A::Appearance(COLOR + 1), "    自选颜色", false);
            c.fill(rect(823, t + 113, 14, 14), 4, swatch(theme, 1));
        }
        let t = y + 405;
        c.box_at(rect(217, t, 718, 525), 14, s.card, s.line);
        f.heading(t + 20, 0xe91b, "壁纸与透明度");
        if custom {
            f.button(
                rect(566, t + 16, 128, 36),
                A::Appearance(LOCAL),
                if active { "正在使用本地" } else { "使用本地" },
                active,
            );
            f.button(rect(702, t + 16, 105, 36), A::Appearance(CLEAR), "清除本地", false);
        }
        f.icon_button(
            rect(815, t + 16, 101, 36),
            A::Appearance(IMPORT),
            0xe91b,
            if self.appearance_busy() { "处理中…" } else { "本地图片" },
            false,
        );
        for (slot, index) in [1, 2, 3, 4, 0, 5, 6, 7, 8].into_iter().enumerate() {
            let b = rect(236 + (slot % 5) as i32 * 138, t + 66 + (slot / 5) as i32 * 89, 127, 77);
            if b.bottom < 101 || b.y >= 602 {
                continue;
            }
            let a = A::Wallpaper(index);
            let on = !active && index == preset;
            c.box_at(b, 10, s.field, if on || f.hot == a { s.highlight } else { s.line });
            self.gallery.draw(c, index, b.inset(3));
            f.hits.push((b, a));
            if on {
                let tick = rect(b.right - 25, b.y + 6, 18, 18);
                c.box_at(tick, 9, s.accent, 0xffffff);
                c.glyph(tick, 0xe73e, 12, 0xffffff);
            }
        }
        c.text(rect(236, t + 249, 86, 37), "壁纸适配", 13, s.body);
        f.choices(
            rect(326, t + 249, 590, 37),
            "Fit",
            theme.num("Fit", 0),
            &[("填充", 0), ("适应", 1), ("拉伸", 2)],
        );
        self.theme_slider(f, t + 313, "Opacity", "壁纸不透明度", theme.num("Opacity", 32), 0, 100);
        self.theme_slider(
            f,
            t + 363,
            "DesktopTransparency",
            "桌面透视度",
            theme.num("DesktopTransparency", 0),
            0,
            100,
        );
        for (j, id) in [0, 2].into_iter().enumerate() {
            let x = 236 + j as i32 * 345;
            let rgb = swatch(theme, id);
            c.text(rect(x, t + 410, 112, 36), if id == 0 { "玻璃底色" } else { "强调色" }, 14, s.body);
            f.button(
                rect(x + 112, t + 410, 190, 36),
                A::Appearance(COLOR + id),
                &format!("#{rgb:06X}"),
                false,
            );
            c.fill(rect(x + 123, t + 418, 20, 20), 6, rgb);
        }
        c.text(rect(236, t + 465, 672, 34), "也可以把图片直接拖到上方预览区", 13, s.muted);
        let t = y + 943;
        if t >= 602 {
            return;
        }
        let d = cfg.get("Dock");
        c.box_at(rect(217, t, 718, 188), 14, s.card, s.line);
        f.heading(t + 16, 0xe7c4, "窗口动画");
        c.text(rect(742, t + 12, 134, 34), "启用神灯动画", 14, s.body);
        f.toggle(876, t + 18, "DisableGenie", !d.flag("DisableGenie"));
        self.theme_slider(
            f,
            t + 74,
            "AnimationDuration",
            "动画时长",
            d.num("AnimationDuration", 400),
            50,
            2000,
        );
        c.text(rect(236, t + 107, 614, 28), "打开与还原动效", 14, s.body);
        f.toggle(876, t + 110, "DisableOpenAnimation", !d.flag("DisableOpenAnimation"));
        c.text(rect(236, t + 146, 614, 28), "系统最小化与还原", 14, s.body);
        f.toggle(876, t + 149, "DisableGlobalGenie", !d.flag("DisableGlobalGenie"));
    }
    fn theme_slider(
        &self,
        f: &mut Form,
        y: i32,
        key: &'static str,
        title: &str,
        value: i32,
        min: i32,
        max: i32,
    ) {
        let c = f.c;
        let s = f.s;
        c.text(rect(236, y - 16, 90, 32), title, 13, s.body);
        let x = 326 + 545 * (value.clamp(min, max) - min) / (max - min);
        c.fill(rect(326, y - 2, 545, 4), 2, s.track);
        c.fill(rect(326, y - 2, x - 326, 4), 2, s.highlight);
        let a = A::Select(key, -1);
        let d = if self.appearance.slider == Some(key) || f.hot == a { 10 } else { 8 };
        c.fill(rect(x - d, y - d, d * 2, d * 2), d, s.highlight);
        c.fill(rect(x - 4, y - 4, 8, 8), 4, 0xffffff);
        let label = if max == 100 { format!("{value}%") } else { value.to_string() };
        c.center(rect(874, y - 14, 47, 28), &label, 13, s.highlight);
        f.hits.push((rect(317, y - 14, 563, 28), a));
    }
}
