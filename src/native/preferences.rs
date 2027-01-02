use super::surfaces::icon;
use super::*;
#[path = "appearance.rs"]
pub(super) mod appearance;
#[path = "dock_editor.rs"]
pub(super) mod dock_editor;
#[path = "history.rs"]
pub(super) mod history;
#[path = "library_editor.rs"]
pub(super) mod library_editor;

#[path = "sections.rs"]
mod sections;
pub(super) use sections::Sections;

pub(super) const SOURCES: [(&str, i32); 4] =
    [("自动选择（推荐）", 0), ("GitHub", 1), ("GitHub · 国内镜像加速", 3), ("Gitee（码云）", 2)];
#[derive(Clone, Copy)]
struct Style {
    bg: u32,
    card: u32,
    field: u32,
    line: u32,
    stroke: u32,
    text: u32,
    body: u32,
    muted: u32,
    highlight: u32,
    soft: u32,
    hover: u32,
    selected: u32,
    selection_line: u32,
    track: u32,
    off: u32,
    danger: u32,
    success: u32,
    accent: u32,
}
// Settings.xaml SearchCue overlays the native EDIT without changing its
// value, IME handling, selection or keyboard focus.
pub(super) unsafe fn install_cue(edit: H, which: usize) -> bool {
    type Subclass = unsafe extern "system" fn(H, u32, usize, H, usize, usize) -> H;
    extern "system" {
        fn SetWindowSubclass(hwnd: H, proc: Subclass, id: usize, data: usize) -> i32;
        fn DefSubclassProc(hwnd: H, msg: u32, w: usize, l: H) -> H;
        fn GetFocus() -> H;
        fn SaveDC(dc: H) -> i32;
        fn RestoreDC(dc: H, state: i32) -> i32;
        fn DrawTextW(dc: H, text: *const u16, len: i32, b: &mut Rect, flags: u32) -> i32;
        fn SetBkMode(dc: H, mode: i32) -> i32;
        fn RoundRect(dc: H, l: i32, t: i32, r: i32, b: i32, rx: i32, ry: i32) -> i32;
    }
    unsafe extern "system" fn cue(hwnd: H, msg: u32, w: usize, l: H, id: usize, _: usize) -> H {
        let result = DefSubclassProc(hwnd, msg, w, l);
        if matches!(msg, 7 | 8) {
            redraw(hwnd);
        }
        if !matches!(msg, 0xf | 0x318) || SendMessageW(hwnd, 0xe, 0, 0) != 0 {
            return result;
        }
        let dc = if msg == 0xf { GetDC(hwnd) } else { w as H };
        if dc == 0 {
            return result;
        }
        let saved = SaveDC(dc);
        let mut b = Rect::default();
        if saved != 0 && GetClientRect(hwnd, &mut b) != 0 {
            let s = Style::new(DARK_EDITOR.get() != 0);
            SelectObject(dc, SendMessageW(hwnd, 0x31, 0, 0));
            SetTextColor(dc, bgr(s.muted));
            SetBkMode(dc, 1);
            if id == 2 && GetFocus() != hwnd {
                let px = |v| scale(v, b.h() as f32 / 22.);
                let mut hint = rect(b.right - px(62), 0, px(62), b.h());
                SelectObject(dc, GetStockObject(8));
                SelectObject(dc, GetStockObject(18));
                SetDCBrushColor(dc, bgr(s.soft));
                RoundRect(dc, hint.x, 0, hint.right, hint.bottom, px(10), px(10));
                DrawTextW(dc, wide("Ctrl + F").as_ptr(), -1, &mut hint, 0x825);
                b.right = hint.x - px(5);
            }
            let label = if id == 1 { "搜索设置" } else { "名称、路径或分组" };
            DrawTextW(dc, wide(label).as_ptr(), -1, &mut b, 0x8824);
        }
        if saved != 0 {
            RestoreDC(dc, saved);
        }
        if msg == 0xf {
            ReleaseDC(hwnd, dc);
        }
        result
    }
    SetWindowSubclass(edit, cue, which, 0) != 0
}
impl Style {
    // Settings.xaml merged dictionaries in light and dark resource order.
    fn new(dark: bool) -> Self {
        let [bg, card, field, line, stroke, text, body, muted, highlight, soft, hover, selected, selection_line, track, off, danger, success] =
            if dark {
                [
                    0x121a27, 0x1c2839, 0x152031, 0x324157, 0x485b75, 0xf1f5fb, 0xd5e1f1, 0xa9bbd3, 0x8cbeff,
                    0x263d5a, 0x2b405a, 0x274669, 0x557eaf, 0x101a29, 0x586f8f, 0xff99a6, 0x64dcc0,
                ]
            } else {
                [
                    0xf3f6fb, 0xffffff, 0xf8fafe, 0xd9e3f0, 0xcedaeb, 0x162c49, 0x354f70, 0x526983, 0x1d5fd2,
                    0xeaf2ff, 0xe2ebfa, 0xe6f0ff, 0xbed5f9, 0xebf0f7, 0x7b8ea9, 0xac384b, 0x147052,
                ]
            };
        Self {
            bg,
            card,
            field,
            line,
            stroke,
            text,
            body,
            muted,
            highlight,
            soft,
            hover,
            selected,
            selection_line,
            track,
            off,
            danger,
            success,
            accent: 0x1d5fd2,
        }
    }
}
struct Form<'a, 'b> {
    c: &'a Canvas<'b>,
    s: Style,
    hot: Action,
    pressed: Action,
    hits: &'a mut Hits,
}
impl Form<'_, '_> {
    fn icon_button(&mut self, b: Rect, a: A, g: u32, label: &str, primary: bool) {
        self.button(b, a, "", primary);
        let ink = if primary { 0xffffff } else { self.s.body };
        let left = b.x + 12;
        let top = b.y + (b.h() - 14) / 2;
        match g {
            0xe782 => {
                for dy in [0, 7] {
                    for dx in [0, 7] {
                        self.c.fill(rect(left + dx, top + dy, 6, 6), 0, ink);
                    }
                }
            }
            0xe8b7 => self.c.folder_mark(rect(left, b.y, 15, b.h()), ink, false, true),
            _ => self.c.glyph(rect(b.x + 8, b.y, 23, b.h()), g, 14, ink),
        }
        let text = rect(b.x + 30, b.y, b.w() - 39, b.h());
        if primary {
            self.c.center_bold(text, label, 14, ink);
        } else {
            self.c.center(text, label, 13, ink);
        }
        if self.pressed == a {
            self.c.tint(b, 9, self.s.bg, 51);
        }
    }
    fn heading(&self, y: i32, g: u32, title: &str) {
        let b = rect(235, y, 28, 28);
        self.c.fill(b, 7, self.s.soft);
        self.c.glyph(b, g, 14, self.s.highlight);
        self.c.bold(rect(272, y, 282, 28), title, 16, self.s.text);
    }
    fn dropdown(&mut self, b: Rect, a: A, label: &str) {
        self.c.box_at(
            b,
            7,
            if self.pressed == a { self.s.hover } else { self.s.field },
            if self.hot == a { 0x80b2fb } else { self.s.stroke },
        );
        self.c.text(rect(b.x + 10, b.y, b.w() - 42, b.h()), label, 13, self.s.body);
        self.c.glyph(rect(b.right - 29, b.y, 24, b.h()), 0xe70d, 12, self.s.muted);
        self.hits.push((b, a));
    }
    fn button(&mut self, b: Rect, a: Action, label: &str, primary: bool) {
        let (s, c) = (&self.s, self.c);
        let hover = a == self.hot;
        let bg = match (primary, hover) {
            (true, true) => 0x104db6,
            (true, false) => s.accent,
            (false, true) => s.hover,
            _ => s.card,
        };
        let fg = if primary {
            0xffffff
        } else if a == A::Library(11) {
            s.danger
        } else {
            s.text
        };
        c.box_at(
            b,
            9,
            bg,
            if primary {
                bg
            } else if hover {
                0x80b2fb
            } else {
                s.stroke
            },
        );
        if primary {
            c.center_bold(b, label, 14, fg);
        } else {
            c.center(b, label, 14, fg);
        }
        if self.pressed == a && !label.is_empty() {
            c.tint(b, 9, s.bg, 51);
        }
        self.hits.push((b, a));
    }
    fn toggle(&mut self, x: i32, y: i32, key: &'static str, state: bool) {
        self.switch(x, y, A::Toggle(key), state);
    }
    fn switch(&mut self, x: i32, y: i32, action: Action, state: bool) {
        let b = rect(x, y, 40, 22);
        let s = &self.s;
        if self.hot == action {
            self.c.tint(b.inset(-3), 14, 0x2064dc, 16);
        }
        self.c.fill(b, 11, if state { s.accent } else { s.off });
        let width = if self.pressed == action { 20 } else { 16 };
        self.c.fill(rect(x + if state { 37 - width } else { 3 }, y + 3, width, 16), 8, 0xffffff);
        self.hits.push((b.inset(-6), action));
    }
    fn choices(&mut self, b: Rect, key: &'static str, current: i32, options: &[(&str, i32)]) {
        let s = &self.s;
        self.c.fill(b, 10, s.track);
        let width = (b.w() - 6) / options.len() as i32;
        for (j, &(label, value)) in options.iter().enumerate() {
            let r = rect(b.x + 3 + j as i32 * width, b.y + 3, width, b.h() - 6);
            let a = A::Select(key, value);
            if value == current {
                self.c.box_at(r, 7, s.card, s.selection_line);
            } else if self.hot == a {
                self.c.fill(r, 7, s.hover);
            }
            self.c.center(r, label, 13, if value == current { s.highlight } else { s.body });
            self.hits.push((r, a));
        }
    }
}
impl App {
    fn pressed_action(&self, id: usize) -> A {
        self.drag.filter(|(i, _, _)| *i == id).map(|(_, a, _)| a).unwrap_or_default()
    }
    pub(super) fn dark_mode(&self) -> bool {
        match self.root.cfg().get("Appearance").get("DarkSettings") {
            Value::Flag(b) => *b,
            _ => self.dark,
        }
    }
    // SettingsNavigation uses a single selected radio stop and cycles the
    // seven pages with arrow keys. Native edit controls keep their own keys.
    pub(super) fn preference_key(&mut self, key: i32) -> bool {
        if self.prompt != A::None || self.launch.listening || self.drag.is_some() {
            return false;
        }
        let focused = self.pref_focus;
        if key == 9 {
            extern "system" {
                fn GetFocus() -> H;
            }
            let current = unsafe { GetFocus() };
            let backwards = !self.testing && unsafe { GetKeyState(16) } < 0;
            let mut stops = vec![(self.controls[1], A::None)];
            let parent = self.windows[PREFS];
            let mut search = visible(self.controls[2]);
            let edit = self.input_rects()[2];
            for &(b, a) in &self.hits[PREFS] {
                if b.h() < 1 || b.w() < 1 || matches!(a, A::None | A::Rail) || matches!(a,A::Page(n) if n!=self.page) {
                    continue;
                }
                if search && b.x >= 194 && b.y >= edit.y - 8 {
                    stops.push((self.controls[2], A::None));
                    search = false;
                }
                if !stops.contains(&(parent, a)) {
                    stops.push((parent, a));
                }
            }
            let n = stops.len();
            let at = stops.iter().position(|&(h, a)| a == focused && (a != A::None || h == current));
            let next = if backwards { (at.unwrap_or(0) + n - 1) % n } else { at.map_or(0, |i| (i + 1) % n) };
            let (h, a) = stops[next];
            self.pref_focus = a;
            if !self.testing {
                unsafe {
                    SetFocus(h);
                }
            }
            redraw(parent);
            return true;
        }
        if focused == A::None {
            return false;
        }
        if !self.hits[PREFS].iter().any(|&(_, a)| a == focused) {
            self.pref_focus = A::None;
            return false;
        }
        if let A::Section(section) = focused {
            if matches!(key, 37 | 39) {
                let next = (section + if key == 37 { 3 } else { 1 }) % 4;
                self.jump_setting(next);
                self.pref_focus = A::Section(next);
                return true;
            }
        }
        if let A::Page(page) = focused {
            if matches!(key, 37..=40) {
                let n = PAGES.len();
                let next = (page + if key <= 38 { n - 1 } else { 1 }) % n;
                self.settings(next);
                self.pref_focus = A::Page(next);
                return true;
            }
        }
        if matches!(key, 13 | 32) {
            if !matches!(focused, A::Page(_)) {
                self.action(PREFS, focused);
            }
            return true;
        }
        false
    }
    pub(super) fn preferences(&mut self, c: &Canvas, hits: &mut Hits) {
        let s = Style::new(self.dark_mode());
        if self.page == 0 {
            // Avoid repeatedly growing a cold hit list when the software
            // library is first opened from the Dock after idle reclamation.
            hits.reserve(40);
        }
        c.background(None, s.bg);
        c.fill(rect(194, 0, 1, c.h), 0, s.line);
        c.icon(rect(16, 12, 35, 35), self.logo);
        c.bold(rect(61, 12, 119, 35), "启格设置", 18, s.text);
        c.box_at(rect(12, 60, 170, 36), 8, s.field, s.stroke);
        c.glyph(rect(16, 60, 26, 36), 0xe721, 14, s.muted);
        c.fill(rect(12, 590, 170, 1), 0, s.stroke);
        let pressed = self.pressed_action(PREFS);
        let searching = self.finder_active();
        // Icons and labels have disjoint bounds. Draw each font in a batch
        // instead of selecting the symbol and body fonts for every row.
        let mut labels = [None; PAGES.len() + 2];
        for (i, &(text, g)) in
            PAGES[..7].iter().chain([("隐藏面板", 0xed1a), ("退出启格", 0xe7e8)].iter()).enumerate()
        {
            if searching && i < PAGES.len() {
                continue;
            }
            let a = match i {
                7 => A::Hide,
                8 => A::Quit,
                _ => A::Page(i),
            };
            let y = match i {
                6 => 382,
                7 => 597,
                8 => 633,
                _ => 107 + i as i32 * 44,
            };
            let r = rect(12, y, 170, if i >= 7 { 35 } else { 40 });
            let on = self.page == i;
            if on || a == self.hover[PREFS] || a == pressed {
                c.fill(
                    r,
                    10,
                    if a == pressed {
                        0x174ea7
                    } else if on {
                        0x2264d4
                    } else {
                        s.hover
                    },
                );
            }
            let fg = if on || a == pressed { 0xffffff } else { s.body };
            c.glyph(rect(24, y, 17, r.h()), g, 15, fg);
            labels[i] = Some((rect(51, y, 125, r.h()), text, fg));
            hits.push((r, a));
        }
        for (i, label) in labels.into_iter().enumerate() {
            let Some((r, text, fg)) = label else { continue };
            if self.page == i {
                c.semibold(r, text, 14, fg);
            } else {
                c.text(r, text, 14, fg);
            }
            if i == 6 && self.updates.available() {
                c.box_at(rect(157, r.y + 14, 10, 10), 5, 0xff5056, 0xffffff);
            }
        }
        if !searching {
            c.fill(rect(18, 374, 158, 1), 0, s.stroke);
        }
        c.bold(rect(217, 8, 365, 44), PAGES[self.page].0, 22, s.text);
        let mut f = Form { c, s, hot: self.hover[PREFS], pressed, hits };
        let page = self.page;
        match page {
            0 => self.library(&mut f),
            1..=4 => self.settings_scroll_view(&mut f),
            5 => {
                self.cursor_page(c, f.hits);
            }
            6 if self.history_view(&mut f) => {}
            _ => {
                let cfg = self.root.cfg();
                let hero = rect(217, 69, 735, 146);
                c.fill(hero, 15, 0x163455);
                self.gallery.scenic(c, hero);
                c.tint(hero, 15, 0x071b38, 67);
                c.icon(rect(241, 110, 64, 64), self.logo);
                c.bold(rect(322, 107, 340, 46), "启格", 26, 0xffffff);
                c.text(rect(322, 149, 66, 24), "当前版本", 14, 0xe4e8fe);
                c.bold(rect(386, 149, 221, 24), &format!("v{}", crate::update::VERSION), 15, 0xffffff);
                c.box_at(rect(217, 226, 735, 163), 15, s.card, s.line);
                f.heading(247, 0xe895, "软件更新");
                if !self.updates.busy() {
                    f.hits.push((rect(235, 246, 30, 30), A::RefreshUpdate));
                }
                c.text(rect(676, 242, 51, 37), "更新源", 14, s.muted);
                let source = cfg.num("RustUpdateSource", 0);
                f.dropdown(
                    rect(728, 242, 204, 37),
                    A::UpdateSource,
                    SOURCES.iter().find(|v| v.1 == source).unwrap_or(&SOURCES[0]).0,
                );
                c.bold(rect(236, 289, 490, 24), &format!("最新版本  {}", self.updates.latest()), 14, s.text);
                c.text(rect(236, 313, 546, 23), &self.updates.note(), 13, s.muted);
                let button = rect(804, 294, 128, 36);
                if self.updates.busy() {
                    if !self.updates.installing() {
                        f.button(button, A::CancelUpdate, "取消", false);
                    }
                } else {
                    f.button(button, A::Update, self.updates.label(), true);
                }
                if let Some(n) = self.updates.percent() {
                    c.fill(rect(236, 341, 696, 5), 2, s.soft);
                    c.fill(rect(236, 341, 696 * n as i32 / 100, 5), 2, s.accent);
                } else {
                    c.fill(rect(236, 345, 696, 1), 0, s.line);
                }
                c.text(rect(236, 351, 444, 29), "更新后启格将自动重启，请先保存设置。", 12, s.muted);
                f.button(rect(820, 351, 112, 31), A::History(0), "更新日志", false);
                c.box_at(rect(217, 401, 735, 84), 15, s.card, s.line);
                f.heading(417, 0xe943, "项目主页");
                c.text(rect(274, 446, 400, 24), "ViolentDragon/startGeek", 14, s.muted);
                f.icon_button(rect(804, 425, 128, 36), A::ProjectHome, 0xe8a7, "访问 GitHub", false);
                c.box_at(rect(217, 497, 735, 64), 15, s.card, s.line);
                for (x, key, title, on) in [
                    (236, "DisableRustUpdate", "自动检查更新", !cfg.flag("DisableRustUpdate")),
                    (592, "RustDownloadUpdates", "自动下载更新", cfg.flag("RustDownloadUpdates")),
                ] {
                    c.text(rect(x, 510, 175, 38), title, 14, s.body);
                    f.toggle(x + 290, 518, key, on);
                }
            }
        }
        c.fill(rect(194, 613, 780, 1), 0, s.stroke);
        let status = if self.scanning {
            "正在扫描软件…"
        } else if !self.status.is_empty() {
            &self.status
        } else if self.hot == 0 && !self.testing {
            "快捷键已被占用，可在「面板与启动」中更换。"
        } else {
            if self.updates.available() {
                "有新版本，请在「关于」中查看"
            } else {
                if self.page == 0 && !self.view.is_empty() {
                    "Ctrl 多选   ·   Shift 连选   ·   Ctrl + A 全选"
                } else {
                    "关闭时将撤销未保存的预览"
                }
            }
        };
        c.text(
            rect(217, 623, 528, 40),
            status,
            13,
            if self.status.is_empty() { s.muted } else { s.highlight },
        );
        f.button(rect(763, 626, 73, 36), A::Close, "关闭", false);
        f.icon_button(rect(844, 626, 108, 36), A::Save, 0xe74e, "保存设置", true);
        if !matches!(self.prompt, A::None | A::EditSoftware) {
            c.box_at(rect(217, 548, 735, 52), 10, f.s.card, f.s.stroke);
            c.fill(rect(234, 556, 450, 36), 6, f.s.card);
            f.button(rect(714, 556, 102, 36), A::Cancel, "取消", false);
            f.button(rect(828, 556, 105, 36), A::Submit, "确定", true);
        }
        self.finder_view(c, hits);
        if self.pref_focus != A::None {
            if let Some(&(b, a)) = hits.iter().find(|&&(_, a)| a == self.pref_focus) {
                c.outline(b, if matches!(a, A::Page(_)) { 10 } else { 8 }, 1, 0x6093e6, 255);
            } else {
                self.pref_focus = A::None;
            }
        }
    }
    fn library(&mut self, f: &mut Form) {
        let c = f.c;
        let cfg = self.root.cfg();
        let selected = self.selection_count();
        let count = if selected == 0 {
            format!("{} 项", self.view.len())
        } else {
            format!("{} 项  ·  已选 {} 项", self.view.len(), selected)
        };
        // The selected count may contain two five- or six-digit numbers.
        // Use the available header space before the Add button.
        let badge = rect(317, 19, (count.chars().count() as i32 * 8 + 18).min(380), 22);
        c.fill(badge, 7, f.s.soft);
        c.center(badge, &count, 12, f.s.body);
        f.icon_button(rect(717, 12, 103, 36), A::Add, 0xe710, "添加软件", false);
        f.icon_button(rect(828, 12, 124, 36), A::Scan, 0xe8b7, "扫描文件夹", true);
        c.box_at(rect(217, 69, 735, 122), 14, f.s.card, f.s.line);
        f.heading(83, 0xe8a9, "分组与显示");
        c.text(rect(796, 79, 98, 37), "显示设置齿轮", 13, f.s.body);
        f.toggle(894, 86, "HideSettingsButton", !cfg.flag("HideSettingsButton"));
        c.text(rect(234, 117, 300, 25), "分组标签位置", 13, f.s.body);
        f.choices(
            rect(234, 142, 411, 37),
            "TabMode",
            cfg.num("TabMode", 0),
            &[("自动", 0), ("顶部", 1), ("左侧", 2), ("隐藏", 3), ("底部", 4)],
        );
        c.text(rect(661, 117, 130, 25), "启动分组", 13, f.s.body);
        let default = self.root.default_group(&self.groups);
        let label = if default == 0 { "全部收纳" } else { name(&self.groups[default - 1]) };
        f.dropdown(rect(661, 142, 273, 37), A::DefaultGroup, label);
        c.box_at(rect(217, 200, 470, 36), 8, f.s.field, f.s.stroke);
        c.glyph(rect(222, 200, 28, 36), 0xe721, 15, f.s.muted);
        if !self.query.is_empty() {
            let b = rect(654, 202, 31, 32);
            c.glyph(b, 0xe711, 12, f.s.muted);
            f.hits.push((b, A::Clear));
        }
        f.icon_button(rect(695, 200, 144, 36), A::Import, 0xe782, "从开始菜单添加", false);
        f.icon_button(rect(847, 200, 105, 36), A::Library(1), 0xe8b7, "管理分组", false);
        self.library_rows(f);
    }
}
