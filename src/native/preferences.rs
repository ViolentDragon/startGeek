use super::surfaces::icon;
use super::*;

struct Style {
    bg: u32,
    card: u32,
    stroke: u32,
    text: u32,
    muted: u32,
    highlight: u32,
    soft: u32,
    accent: u32,
}
impl Style {
    fn new(dark: bool) -> Self {
        if dark {
            Self {
                bg: 0x111a27,
                card: 0x1c293a,
                stroke: 0x30415a,
                text: 0xf2f6ff,
                muted: 0xb5c5db,
                highlight: 0x89bdff,
                soft: 0x263d59,
                accent: 0x2162d1,
            }
        } else {
            Self {
                bg: 0xeef1f6,
                card: 0xffffff,
                stroke: 0xd4dfec,
                text: 0x182537,
                muted: 0x536781,
                highlight: 0x2361c3,
                soft: 0xe1ecff,
                accent: 0x205fce,
            }
        }
    }
}
struct Form<'a, 'b> {
    c: &'a Canvas<'b>,
    s: Style,
    hot: Action,
    hits: &'a mut Hits,
}
impl Form<'_, '_> {
    fn button(&mut self, b: Rect, a: Action, label: &str, primary: bool) {
        let (s, c) = (&self.s, self.c);
        let hover = a == self.hot;
        let bg = match (primary, hover) {
            (true, true) => 0x347be4,
            (true, false) => s.accent,
            (false, true) => s.soft,
            _ => s.card,
        };
        let fg = if primary {
            0xffffff
        } else if a == A::Remove {
            0xdd646d
        } else {
            s.text
        };
        c.box_at(b, 10, bg, if primary { bg } else { s.stroke });
        c.center(b, label, 14, fg);
        self.hits.push((b, a));
    }
    fn toggle(&mut self, x: i32, y: i32, key: &'static str, state: bool) {
        let b = rect(x, y, 40, 22);
        let s = &self.s;
        self.c.fill(b, 11, if state { s.accent } else { 0x778aa4 });
        self.c.fill(rect(x + if state { 21 } else { 3 }, y + 3, 16, 16), 8, 0xffffff);
        self.hits.push((b.inset(-6), A::Toggle(key)));
    }
    fn row(&mut self, y: i32, key: &'static str, title: &str, note: &str, on: bool) {
        let s = &self.s;
        self.c.box_at(rect(217, y, 735, 78), 14, s.card, s.stroke);
        self.c.bold(rect(237, y + 10, 572, 28), title, 15, s.text);
        self.c.text(rect(237, y + 40, 614, 23), note, 13, s.muted);
        self.toggle(886, y + 27, key, on);
    }
    fn choices(&mut self, b: Rect, key: &'static str, current: i32, options: &[(&str, i32)]) {
        let s = &self.s;
        self.c.fill(b, 10, s.bg);
        let width = (b.w() - 6) / options.len() as i32;
        for (j, &(label, value)) in options.iter().enumerate() {
            let r = rect(b.x + 3 + j as i32 * width, b.y + 3, width, b.h() - 6);
            let a = A::Select(key, value);
            if value == current || self.hot == a {
                self.c.box_at(r, 8, s.card, if value == current { s.highlight } else { s.stroke });
            }
            self.c.center(r, label, 13, if value == current { s.highlight } else { s.text });
            self.hits.push((r, a));
        }
    }
    fn choice_row(&mut self, y: i32, key: &'static str, title: &str, current: i32, opts: &[(&str, i32)]) {
        self.c.box_at(rect(217, y, 735, 70), 14, self.s.card, self.s.stroke);
        self.c.bold(rect(237, y, 211, 70), title, 15, self.s.text);
        self.choices(rect(459, y + 16, 470, 38), key, current, opts);
    }
}
impl App {
    pub(super) fn dark_mode(&self) -> bool {
        match self.root.cfg().get("Appearance").get("DarkSettings") {
            Value::Flag(b) => *b,
            _ => self.dark,
        }
    }
    pub(super) fn preferences(&mut self, c: &Canvas, hits: &mut Hits) {
        let s = Style::new(self.dark_mode());
        let cfg = self.root.cfg();
        c.fill(rect(0, 0, c.w, c.h), 0, s.bg);
        c.fill(rect(193, 0, 2, c.h), 0, s.stroke);
        c.icon(rect(16, 12, 35, 35), self.logo);
        c.bold(rect(61, 12, 119, 35), "启格设置", 18, s.text);
        c.box_at(rect(12, 59, 170, 35), 8, s.card, s.stroke);
        c.fill(rect(12, 590, 170, 1), 0, s.stroke);
        for (i, &(text, g)) in
            PAGES.iter().chain([("隐藏面板", 0xe890), ("退出启格", 0xe7e8)].iter()).enumerate()
        {
            let a = match i {
                7 => A::Hide,
                8 => A::Quit,
                _ => A::Page(i),
            };
            let y = match i {
                6 => 383,
                7 => 595,
                8 => 632,
                _ => 107 + i as i32 * 44,
            };
            let r = rect(13, y, 168, 39);
            let on = self.page == i;
            if on || a == self.hover[PREFS] {
                c.fill(r, 10, if on { s.accent } else { s.soft });
            }
            let fg = if on { 0xffffff } else { s.text };
            c.glyph(rect(17, y, 30, 39), g, 14, fg);
            c.text(rect(50, y, 126, 39), text, 14, fg);
            hits.push((r, a));
        }
        c.fill(rect(18, 374, 158, 1), 0, s.stroke);
        c.bold(rect(217, 8, 365, 44), PAGES[self.page].0, 22, s.text);
        c.fill(rect(194, 613, 780, 1), 0, s.stroke);
        let status = if self.scanning {
            "正在扫描软件…"
        } else if !self.status.is_empty() {
            &self.status
        } else if self.hot == 0 && !self.testing {
            "快捷键已被占用，可在「面板与启动」中更换。"
        } else {
            "Rust 预览版  ·  独立收纳库"
        };
        c.text(rect(217, 623, 528, 40), status, 13, s.highlight);
        let mut f = Form { c, s, hot: self.hover[PREFS], hits };
        f.button(rect(763, 626, 73, 36), A::Close, "关闭", false);
        f.button(rect(844, 626, 108, 36), A::Save, "保存设置", true);
        match self.page {
            0 => self.library(&mut f),
            1 => {
                f.choice_row(
                    69,
                    "RustHotkey",
                    "唤起面板的快捷键",
                    cfg.num("RustHotkey", 81),
                    &[("Ctrl + Alt + Q", 81), ("Ctrl + Alt + G", 71), ("Ctrl + Alt + K", 75)],
                );
                f.row(
                    151,
                    "StayOpen",
                    "打开软件后保留面板",
                    "关闭后，启动软件时会自动隐藏面板。",
                    cfg.flag("StayOpen"),
                );
                f.row(
                    241,
                    "ShowTopBar",
                    "顶部信息栏",
                    "在屏幕顶部显示应用入口和日期时间。",
                    cfg.flag("ShowTopBar"),
                );
                f.row(
                    331,
                    "TopBarRunningApps",
                    "在顶栏显示运行软件",
                    "开启顶栏后，拖动图标可调整左右位置和顺序。",
                    cfg.flag("TopBarRunningApps"),
                );
                f.row(
                    421,
                    "CustomTileOrder",
                    "自定义软件顺序",
                    "拖动软件调整位置，关闭后按名称排序。",
                    cfg.flag("CustomTileOrder"),
                );
                f.row(
                    511,
                    "SearchEntireIndex",
                    "同时搜索 Everything",
                    "在「全部」中输入关键词，可右键将索引结果加入收纳库。",
                    cfg.flag("SearchEntireIndex"),
                );
            }
            2 => {
                f.row(
                    69,
                    "HideIsland",
                    "显示灵动岛",
                    "鼠标移到灵动岛上可查看时间和待办事项。",
                    !cfg.flag("HideIsland"),
                );
                f.button(rect(830, 163, 122, 35), A::NewTodo, "＋ 添加待办", true);
                c.bold(rect(218, 160, 282, 40), "待办事项", 17, f.s.text);
                let list = cfg.get("IslandTodos").array();
                for (i, item) in list.iter().take(6).enumerate() {
                    let b = rect(217, 211 + i as i32 * 53, 735, 47);
                    c.box_at(b, 10, f.s.card, f.s.stroke);
                    let done = item.flag("Done");
                    c.glyph(rect(230, b.y, 32, 47), if done { 0xe73d } else { 0xecca }, 16, f.s.highlight);
                    c.text(
                        rect(270, b.y, 642, 47),
                        item.text("Text"),
                        14,
                        if done { f.s.muted } else { f.s.text },
                    );
                    f.hits.push((b, A::Todo(i)));
                }
                if list.is_empty() {
                    c.center(rect(220, 276, 730, 50), "暂无待办事项", 15, f.s.muted);
                }
            }
            3 => {
                f.row(69, "HideDock", "显示 Dock", "将常用软件固定到屏幕底部。", !cfg.flag("HideDock"));
                let d = cfg.get("Dock");
                f.row(
                    159,
                    "HideOpenApps",
                    "显示运行软件",
                    "移到顶栏后，Dock 只保留已固定的软件。",
                    !d.flag("HideOpenApps"),
                );
                f.row(
                    249,
                    "DisableMagnification",
                    "悬停放大",
                    "鼠标移入时放大当前图标。",
                    !d.flag("DisableMagnification"),
                );
                f.choice_row(
                    339,
                    "Scale",
                    "图标大小",
                    match d.num("Scale", 100) {
                        0 => 100,
                        v => v,
                    },
                    &[("小", 80), ("标准", 100), ("大", 120), ("特大", 140)],
                );
                c.bold(
                    rect(217, 425, 416, 36),
                    &format!("已固定  ·  {} 项", self.root.pins().len()),
                    16,
                    f.s.text,
                );
                c.text(
                    rect(217, 468, 585, 28),
                    "在软件管理中选择软件即可固定。拖动 Dock 图标可排序。",
                    14,
                    f.s.muted,
                );
                f.button(rect(830, 460, 122, 36), A::Page(0), "软件管理", false);
            }
            4 => {
                self.gallery.prepare(self.windows[PREFS]);
                let theme = cfg.get("Appearance");
                f.row(69, "DarkSettings", "深色设置界面", "即时预览设置窗口的颜色。", self.dark_mode());
                c.bold(rect(217, 155, 300, 34), "面板壁纸", 16, f.s.text);
                let sel = WALLS.iter().position(|w| w.1 == theme.text("WallpaperId")).unwrap_or(0);
                for (i, &(caption, _, _)) in WALLS.iter().enumerate() {
                    let b = rect(217 + (i as i32 % 3) * 248, 194 + (i as i32 / 3) * 63, 238, 55);
                    let active = sel == i;
                    c.box_at(
                        b,
                        10,
                        if active { f.s.soft } else { f.s.card },
                        if active { f.s.highlight } else { f.s.stroke },
                    );
                    c.fill(
                        rect(b.x + 11, b.y + 12, 31, 31),
                        8,
                        [
                            0x4173ba, 0xeea75b, 0x588781, 0x67749c, 0xcc7882, 0x8eb1da, 0xdb7d62, 0x48896e,
                            0x7474b5,
                        ][i],
                    );
                    self.gallery.draw(c, i, rect(b.x + 10, b.y + 10, 58, 34));
                    c.text(rect(b.x + 80, b.y, 100, 55), caption, 14, f.s.text);
                    if active {
                        c.glyph(rect(b.right - 40, b.y, 34, 55), 0xe73e, 16, f.s.highlight);
                    }
                    f.hits.push((b, A::Wallpaper(i)));
                }
                f.choice_row(
                    390,
                    "Opacity",
                    "壁纸不透明度",
                    theme.num("Opacity", 32),
                    &[("0%", 0), ("20%", 20), ("32%", 32), ("50%", 50), ("80%", 80), ("100%", 100)],
                );
                f.choice_row(
                    468,
                    "Fit",
                    "壁纸适配",
                    theme.num("Fit", 0),
                    &[("填充", 0), ("适应", 1), ("拉伸", 2)],
                );
                f.choice_row(
                    542,
                    "LabelSize",
                    "名称字号",
                    match theme.num("LabelSize", 14) {
                        0 => 14,
                        n => n,
                    },
                    &[("12", 12), ("14", 14), ("16", 16), ("18", 18), ("20", 20)],
                );
            }
            5 => {
                f.row(
                    69,
                    "DisableHand",
                    "悬停时显示手型指针",
                    "仅影响启格的可点击控件，保留 Windows 指针方案。",
                    !cfg.flag("DisableHand"),
                );
            }
            _ => {
                c.box_at(rect(217, 69, 735, 305), 15, f.s.card, f.s.stroke);
                c.icon(rect(535, 97, 88, 88), self.logo);
                c.center(rect(237, 196, 695, 40), "启格 · Rust 预览版", 22, f.s.text);
                c.center(rect(237, 244, 695, 26), "0.1.0    /    Windows x64", 14, f.s.muted);
                c.center(
                    rect(237, 294, 695, 28),
                    "预览版使用独立收纳库。正式版仍负责自动更新和系统级功能。",
                    14,
                    f.s.muted,
                );
            }
        }
        if self.prompt != A::None {
            c.box_at(rect(217, 548, 735, 52), 10, f.s.card, f.s.stroke);
            c.fill(rect(234, 556, 450, 36), 6, f.s.card);
            f.button(rect(714, 556, 102, 36), A::Cancel, "取消", false);
            f.button(rect(828, 556, 105, 36), A::Submit, "确定", true);
        }
    }
    fn library(&mut self, f: &mut Form) {
        let c = f.c;
        let cfg = self.root.cfg();
        c.fill(rect(319, 20, 74, 22), 7, f.s.soft);
        c.center(rect(319, 20, 74, 22), &format!("{} 项", self.root.apps().len()), 12, f.s.text);
        f.button(rect(717, 12, 103, 36), A::Add, "＋ 添加软件", false);
        f.button(rect(828, 12, 124, 36), A::Scan, "扫描文件夹", true);
        c.box_at(rect(217, 69, 735, 122), 14, f.s.card, f.s.stroke);
        c.glyph(rect(230, 80, 38, 36), 0xe80a, 16, f.s.highlight);
        c.bold(rect(272, 79, 320, 37), "分组与显示", 16, f.s.text);
        c.text(rect(796, 79, 98, 37), "显示设置齿轮", 13, f.s.muted);
        f.toggle(894, 86, "HideSettingsButton", !cfg.flag("HideSettingsButton"));
        c.text(rect(234, 117, 300, 25), "分组标签位置", 13, f.s.muted);
        f.choices(
            rect(234, 142, 410, 37),
            "TabMode",
            cfg.num("TabMode", 0),
            &[("自动", 0), ("顶部", 1), ("左侧", 2), ("隐藏", 3), ("底部", 4)],
        );
        c.text(rect(661, 117, 260, 25), "筛选分组", 13, f.s.muted);
        f.button(
            rect(661, 142, 273, 37),
            A::Menu,
            if self.group == 0 { "全部收纳  ▾" } else { name(&self.groups[self.group - 1]) },
            false,
        );
        c.box_at(rect(217, 201, 311, 36), 8, f.s.card, f.s.stroke);
        c.glyph(rect(222, 202, 33, 34), 0xe721, 15, f.s.muted);
        f.button(rect(537, 201, 157, 36), A::Import, "从开始菜单添加", false);
        f.button(rect(703, 201, 121, 36), A::EditGroup, "新建分组", false);
        f.button(rect(833, 201, 119, 36), A::Clear, "清除筛选", false);
        c.box_at(rect(217, 248, 735, 306), 14, f.s.card, f.s.stroke);
        c.fill(rect(218, 249, 733, 35), 7, f.s.soft);
        c.bold(rect(234, 249, 250, 35), "名称与位置", 12, f.s.text);
        c.text(rect(786, 249, 161, 35), "可直接拖入软件或快捷方式", 12, f.s.muted);
        for (j, &i) in self.view.iter().skip(self.offset).take(5).enumerate() {
            let a = &self.root.apps()[i];
            let b = rect(223, 289 + j as i32 * 52, 714, 51);
            if self.selected == Some(i) || self.hover[PREFS] == A::Entry(i) {
                c.fill(b, 8, f.s.soft);
            }
            icon(c, &mut self.worker, rect(235, b.y + 9, 32, 32), a.text("Target"), Some(a));
            c.bold(rect(277, b.y + 3, 477, 24), a.text("Name"), 14, f.s.text);
            c.text(rect(277, b.y + 26, 477, 20), a.text("Target"), 12, f.s.muted);
            if self.pin(a.text("Target")) {
                c.glyph(rect(754, b.y, 27, 50), 0xe718, 14, f.s.highlight);
            }
            let badge = rect(789, b.y + 14, 133, 23);
            c.fill(badge, 6, f.s.soft);
            c.center(badge, name(a.text("Category")), 12, f.s.highlight);
            f.hits.push((b, A::Entry(i)));
        }
        if self.view.len() > 5 {
            let h = (254 * 5 / self.view.len() as i32).max(18);
            let y = 290 + (254 - h) * self.offset as i32 / (self.view.len() - 5) as i32;
            c.fill(rect(939, y, 5, h), 3, f.s.muted);
        }
        if self.view.is_empty() {
            c.center(rect(221, 366, 724, 70), "暂无软件，可拖入快捷方式或从开始菜单添加", 15, f.s.muted);
        }
        if self.prompt != A::None {
            return;
        }
        if let Some(i) = self.selected {
            let is_pin = self.pin(self.root.apps()[i].text("Target"));
            f.button(
                rect(217, 565, 135, 37),
                A::TogglePin,
                if is_pin { "从 Dock 取消固定" } else { "固定到 Dock" },
                false,
            );
            f.button(rect(625, 565, 98, 37), A::EditName, "编辑名称", false);
            f.button(rect(731, 565, 106, 37), A::EditGroupMove, "移动到分组", false);
            f.button(rect(845, 565, 107, 37), A::Remove, "移出收纳库", false);
        } else {
            c.text(
                rect(218, 563, 600, 38),
                &format!("共 {} 项    选中软件可编辑、移动或固定到 Dock", self.view.len()),
                13,
                f.s.muted,
            );
        }
    }
}
