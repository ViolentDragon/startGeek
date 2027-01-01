//! Settings.xaml: one scroll viewer under the four section shortcuts.
//! All geometry is in the original 974 x 674 client DIPs. Header and footer
//! remain fixed. Clip both the displayed controls and their input regions.
use super::*;

#[derive(Default)]
pub(crate) struct Sections {
    pub(crate) y: i32,
    thumb: Option<i32>,
}
const START: i32 = 101;
const END: i32 = 602;
const HEIGHT: i32 = END - START;
impl App {
    fn section_layout(&self) -> ([&'static str; 4], [i32; 4], i32) {
        match self.page {
            1 => (["桌面顶栏", "任务栏", "快捷键与启动", "搜索服务"], [0, 582, 671, 828], 1060),
            2 => (["显示与提醒", "桌宠与壁纸", "展开内容", "音乐与投屏"], [0, 164, 467, 642], 990),
            3 => (["固定软件", "位置与外观", "悬停动效", "图标倒影"], [0, 409, 682, 786], 961),
            4 => (["设置背景", "软件名称", "壁纸与配色", "窗口动画"], [0, 239, 405, 943], 1143),
            _ => ([""; 4], [0; 4], HEIGHT),
        }
    }
    fn section_stops(&self) -> [i32; 4] {
        let (_, anchors, content) = self.section_layout();
        // Short cards near the bottom share the last viewport. Leave a
        // little preceding context so their shortcuts remain distinct.
        let limit = content - HEIGHT;
        [0, anchors[1].min((limit - 112).max(0)), anchors[2].min((limit - 56).max(0)), limit]
    }
    pub(crate) fn jump_setting(&mut self, id: usize) {
        if let Some(&to) = self.section_stops().get(id) {
            self.sections.y = to;
            if self.page == 3 {
                self.dock_scroll_changed();
            }
            self.sections.thumb = None;
            self.hover[PREFS] = A::None;
            redraw(self.windows[PREFS]);
        }
    }
    pub(crate) fn section_event(&mut self, m: &Msg, p: Point) -> bool {
        if !matches!(self.page, 1..=4) || self.prompt != A::None || self.backup.is_none() {
            return false;
        }
        if self.page == 3 && self.dock_editor_confirming() {
            return m.id == 0x20a;
        }
        let limit = self.section_layout().2 - HEIGHT;
        let ht = HEIGHT * HEIGHT / (HEIGHT + limit);
        let track = HEIGHT - ht;
        let top = START + self.sections.y * track / limit;
        let old = self.sections.y;
        match m.id {
            0x215 => {
                self.sections.thumb = None;
                return false;
            }
            0x20a => {
                if self.page == 3 && self.dock_inner_scroll(m, p) {
                    return true;
                }
                let ticks = (m.w >> 16) as i16 as i32;
                self.sections.y = (old - ticks * 48 / 120).clamp(0, limit);
            }
            0x201 if (949..968).contains(&p.x) && (START..END).contains(&p.y) => {
                self.drag = None;
                if p.y < top || p.y >= top + ht {
                    self.sections.y = (old + if p.y < top { -HEIGHT } else { HEIGHT }).clamp(0, limit);
                } else {
                    self.sections.thumb = Some(p.y - top);
                    if !self.testing {
                        unsafe {
                            SetCapture(m.hwnd);
                        }
                    }
                }
            }
            0x200 | 0x202 if self.sections.thumb.is_some() => {
                let at = p.y - START - self.sections.thumb.unwrap();
                self.sections.y = (at * limit + track / 2).div_euclid(track).clamp(0, limit);
                if m.id == 0x202 {
                    self.sections.thumb = None;
                    if !self.testing {
                        unsafe {
                            ReleaseCapture();
                        }
                    }
                }
            }
            _ => return false,
        }
        if old != self.sections.y {
            if self.page == 3 {
                self.dock_scroll_changed();
            }
            self.hover[PREFS] = A::None;
            redraw(m.hwnd);
        }
        true
    }
    pub(crate) fn reveal_setting(&mut self, a: A) {
        let section = match (self.page, a) {
            (1, A::Toggle("HideWindowsTaskbar")) => 1,
            (1, A::CaptureShortcut | A::Login | A::Toggle("StayOpen" | "CustomTileOrder")) => 2,
            (
                1,
                A::StartIndex
                | A::Instance
                | A::Select("SearchEntireIndex", _)
                | A::Toggle("SearchEntireIndex"),
            ) => 3,
            (1, A::Widget(0) | A::BarItem(_)) => {
                self.sections.y = 190;
                return;
            }
            (2, A::Pet(1 | 3 | 17 | 18) | A::Toggle("DisablePetWallpaper")) => 1,
            (2, A::IslandCity | A::Select("IslandWidgetMode" | "IslandSide", _)) => 2,
            (
                2,
                A::Pet(_)
                | A::Widget(1 | 2)
                | A::Toggle("RustPet")
                | A::NewTodo
                | A::Phone(_)
                | A::Inbox(_)
                | A::Media(_)
                | A::Toggle("DisableAutoUsbMirror"),
            ) => 3,
            (3, A::DockEditor(11 | 14 | 15)) => 3,
            (3, A::Pet(2)) => 2,
            (3, A::DockEditor(7 | 8 | 12 | 13 | 20..=25)) => 1,
            (4, A::Select("LabelSize" | "LabelMode", _) | A::Appearance(5 | 7)) => 1,
            (4, A::Wallpaper(_) | A::Appearance(0..=2 | 4 | 6)) => 2,
            (4, A::Select("Opacity" | "DesktopTransparency" | "Fit", _)) => {
                self.sections.y = 530;
                return;
            }
            (
                4,
                A::Select("AnimationDuration", _)
                | A::Toggle("DisableGenie" | "DisableOpenAnimation" | "DisableGlobalGenie"),
            ) => 3,
            _ => 0,
        };
        self.jump_setting(section);
    }
    pub(super) fn settings_scroll_view(&mut self, f: &mut Form) {
        let (labels, _, content) = self.section_layout();
        let c = f.c;
        let start = f.hits.len();
        let y = START - self.sections.y;
        match self.page {
            1 => self.options_section(f, y),
            2 => self.island_section(f, y),
            3 => self.dock_editor_view(f),
            4 => self.appearance_view(f),
            _ => return,
        }
        let mut i = start;
        f.hits.retain_mut(|(b, _)| {
            if i > 0 {
                i -= 1;
                return true;
            }
            b.y = b.y.max(START);
            b.bottom = b.bottom.min(END);
            b.y < b.bottom
        });
        c.fill(rect(195, 0, c.w - 195, START), 0, f.s.bg);
        c.fill(rect(195, END, c.w - 195, c.h - END), 0, f.s.bg);
        c.bold(rect(217, 8, 273, 44), PAGES[self.page].0, 22, f.s.text);
        if self.page == 2 {
            c.text(rect(827, 12, 85, 36), "启用灵动岛", 14, f.s.body);
            f.toggle(912, 19, "HideIsland", !self.root.cfg().flag("HideIsland"));
        } else if self.page == 3 {
            let cfg = self.root.cfg();
            let dock = cfg.get("Dock");
            for (left, right, label, action, on) in [
                (378, 458, "显示 Dock", A::Toggle("HideDock"), !cfg.flag("HideDock")),
                (514, 622, "系统托盘", A::DockEditor(10), !dock.flag("HideSystemTray")),
                (678, 748, "快捷设置", A::DockEditor(9), !dock.flag("HideQuickSettings")),
                (804, 912, "运行中的软件", A::Toggle("HideOpenApps"), !dock.flag("HideOpenApps")),
            ] {
                c.text(rect(left, 12, right - left, 36), label, 14, f.s.body);
                f.switch(right, 19, action, on);
            }
        } else if self.page == 4 {
            f.icon_button(rect(821, 12, 131, 36), A::Appearance(3), 0xe7a7, "恢复默认外观", false);
        }
        let stops = self.section_stops();
        let selected = (0..4).min_by_key(|&i| (stops[i] - self.sections.y).abs()).unwrap_or(0);
        for (j, label) in labels.iter().enumerate() {
            let b = rect(217 + j as i32 * 185, 61, 178, 30);
            let a = A::Section(j);
            if j == selected {
                c.box_at(b, 8, f.s.selected, f.s.selection_line);
                c.center_bold(b, label, 13, f.s.highlight);
            } else {
                c.fill(b, 8, if f.hot == a { f.s.hover } else { f.s.soft });
                c.center(b, label, 13, f.s.body);
            }
            f.hits.push((b, a));
        }
        // Highlight the matching card when several sections fit on screen.
        let (_, anchors, _) = self.section_layout();
        let mark = y + anchors[selected] + 16;
        if (START..=END - 24).contains(&mark) {
            c.fill(rect(218, mark, 3, 24), 1, f.s.accent);
        }
        let h = HEIGHT * HEIGHT / content;
        c.fill(rect(956, START, 2, HEIGHT), 1, f.s.line);
        c.fill(
            rect(954, START + self.sections.y * (HEIGHT - h) / (content - HEIGHT), 6, h),
            3,
            if self.sections.thumb.is_some() { f.s.highlight } else { f.s.off },
        );
    }
    fn options_section(&self, f: &mut Form, y: i32) {
        let cfg = self.root.cfg();
        let c = f.c;
        let s = f.s;
        let vertical = matches!(self.bar_edge(), 0 | 2);
        if y + 572 > START {
            c.box_at(rect(217, y, 718, 570), 14, s.card, s.line);
            f.heading(y + 19, 0xe9e9, "桌面顶栏");
            c.text(rect(778, y + 16, 96, 34), "在主屏幕显示", 14, s.body);
            f.toggle(876, y + 22, "ShowTopBar", cfg.flag("ShowTopBar"));
            c.text(
                rect(236, y + 53, 680, 24),
                "开启顶栏后，点击日期或时间管理日程、生日和纪念日，点击网络查看 IP 和管理 Wi-Fi。",
                12,
                s.muted,
            );
            let running = cfg.flag("TopBarRunningApps");
            c.text(rect(236, y + 80, 610, 30), "在顶栏显示运行中的软件", 14, s.body);
            f.toggle(876, y + 85, "TopBarRunningApps", running);
            c.paragraph(rect(236,y+114,681,38),"悬停预览窗口，中键或 Shift + 单击新开窗口，Ctrl + 单击轮换窗口。已收纳或固定到 Dock 的软件退到托盘后仍会显示。",12,s.muted);
            c.text(rect(236, y + 152, 610, 30), "分区显示运行中的软件和 Dock 固定项", 14, s.body);
            f.toggle(876, y + 157, "TopBarSplitApps", running && cfg.flag("TopBarSplitApps"));
            c.paragraph(rect(236,y+185,681,39),if vertical{"上方显示未固定的运行软件，下方与 Dock 固定项同步。双击打开或切换窗口，右键管理软件，分区内可拖动排序。有新消息时图标闪动。"}else{"左侧显示未固定的运行软件，右侧与 Dock 固定项同步。双击打开或切换窗口，右键管理软件，分区内可拖动排序。有新消息时图标闪动。"},12,s.muted);
            for (dy, title) in [(226, "停靠位置"), (316, "背景材质"), (361, "时间位置")] {
                c.text(rect(236, y + dy, 76, 37), title, 13, s.body);
            }
            f.choices(
                rect(312, y + 226, 604, 37),
                "TopBarEdge",
                self.bar_edge(),
                &[("顶部", 1), ("底部", 3), ("左侧", 0), ("右侧", 2)],
            );
            f.toggle(237, y + 279, "OverlayTopBar", !cfg.flag("OverlayTopBar"));
            c.text(rect(286, y + 271, 382, 37), "为信息栏预留空间", 13, s.body);
            f.choices(
                rect(312, y + 316, 604, 37),
                "ClearTopBar",
                cfg.flag("ClearTopBar") as i32,
                &[("轻白毛玻璃", 0), ("全透明", 1)],
            );
            f.choices(
                rect(312, y + 361, 604, 37),
                "TopBarClock",
                cfg.num("TopBarClock", 0),
                &[
                    (if vertical { "上方" } else { "左侧" }, 1),
                    ("居中", 0),
                    (if vertical { "下方" } else { "右侧" }, 2),
                ],
            );
            c.fill(rect(236, y + 410, 680, 108), 10, s.field);
            let flags = self.bar_flags();
            for (i, (bit, label)) in [
                (1, "应用"),
                (2, "日期"),
                (4, "时间"),
                (8, "输入法"),
                (16, "网络"),
                (32, "音量"),
                (64, "电池电量"),
                (256, "CPU 占用"),
                (512, "内存占用"),
                (1024, "天气"),
                (2048, "新闻"),
            ]
            .into_iter()
            .enumerate()
            {
                let x = 252 + (i % 4) as i32 * 166;
                let t = y + 418 + (i / 4) as i32 * 35;
                f.switch(x, t, A::BarItem(bit), flags & bit != 0);
                c.text(rect(x + 47, t - 2, 111, 26), label, 13, s.body);
                f.hits.push((rect(x, t - 3, 157, 29), A::BarItem(bit)));
            }
            c.text(rect(236, y + 525, 72, 34), "天气城市", 13, s.body);
            f.dropdown(rect(308, y + 525, 470, 34), A::Widget(0), cfg.text("TopBarCity"));
            c.text(rect(789, y + 525, 135, 34), "数据来自 Open-Meteo", 12, s.muted);
        }
        if y + 582 >= END {
            return;
        }
        let top = y + 582;
        c.box_at(rect(217, top, 718, 77), 14, s.card, s.line);
        c.bold(rect(236, top + 8, 500, 25), "完全隐藏 Windows 任务栏", 14, s.text);
        c.paragraph(rect(236, top + 34, 605, 40), self.taskbar.note(self.alongside), 12, s.muted);
        f.toggle(876, top + 27, "HideWindowsTaskbar", cfg.flag("HideWindowsTaskbar"));
        let top = y + 671;
        c.box_at(rect(217, top, 718, 145), 14, s.card, s.line);
        f.heading(top + 12, 0xe765, "快捷键与启动");
        c.text(rect(743, top + 10, 172, 30), "F5    打开或关闭设置", 13, s.muted);
        c.text(rect(236, top + 47, 180, 32), "全局呼出快捷键", 13, s.body);
        f.button(
            rect(236, top + 81, 248, 36),
            A::CaptureShortcut,
            &self.shortcut_name(),
            self.launch.listening,
        );
        c.text(rect(236, top + 118, 248, 20), "在框内按下新的组合键", 12, s.muted);
        for (t, label, a, on) in [
            (46, "开机自启", A::Login, self.launch.enabled),
            (78, "打开软件后保留面板", A::Toggle("StayOpen"), cfg.flag("StayOpen")),
            (110, "自定义软件顺序", A::Toggle("CustomTileOrder"), cfg.flag("CustomTileOrder")),
        ] {
            f.switch(574, top + t, a, on);
            c.text(rect(626, top + t, 280, 22), label, 13, s.body);
        }
        let top = y + 828;
        c.box_at(rect(217, top, 718, 222), 14, s.card, s.line);
        f.heading(top + 15, 0xe721, "检索服务");
        f.button(rect(752, top + 12, 164, 36), A::StartIndex, "启动 Everything", false);
        c.text(rect(236, top + 63, 178, 37), "默认检索范围", 13, s.body);
        f.choices(
            rect(413, top + 63, 503, 37),
            "SearchEntireIndex",
            cfg.flag("SearchEntireIndex") as i32,
            &[("收纳库", 0), ("全盘搜索", 1)],
        );
        c.text(rect(236, top + 122, 178, 37), "Everything 实例名", 13, s.body);
        f.dropdown(rect(413, top + 122, 503, 37), A::Instance, cfg.text("EverythingInstance"));
        c.text(rect(415, top + 165, 470, 27), "留空时自动连接", 12, s.muted);
    }
    fn island_section(&mut self, f: &mut Form, y: i32) {
        let cfg = self.root.cfg();
        let c = f.c;
        let s = f.s;

        for (dy,h,key,title,description) in [
          (0,63,"IslandAlwaysVisible","始终显示灵动岛",if cfg.flag("IslandAlwaysVisible"){"始终显示，鼠标移入展开，移出收起。"}else{"贴边隐藏，鼠标移入展开，移出收起。"}),
          (75,77,"DisableMessageReminders","桌面消息提醒","顶栏显示运行软件时，微信、QQ 等新消息会合并到对应图标。其他情况下，Dock 图标轻跳或在屏幕右侧提示，4 秒后转到顶栏。全屏时暂停。")
        ]{
            c.box_at(rect(217,y+dy,718,h),14,s.card,s.line);
            c.bold(rect(236,y+dy+10,610,22),title,14,s.text);
            c.paragraph(rect(236,y+dy+34,621,h-36),description,12,s.muted);
            f.toggle(876,y+dy+(h-22)/2,key,cfg.flag(key)^(key=="DisableMessageReminders"));
        }
        let t = y + 164;
        if t + 148 > START {
            c.fill(rect(217, t, 718, 148), 15, 0x172f50);
            self.gallery.scenic(c, rect(217, t, 221, 148));
            self.pet_preview(c, rect(257, t + 36, 104, 76));
            c.bold(rect(455, t + 23, 330, 32), "动态桌宠", 18, 0xffffff);
            f.dropdown(rect(455, t + 63, 373, 36), A::Pet(1), self.pet_name());
            f.button(rect(837, t + 63, 80, 36), A::Pet(3), "导入 GIF", false);
            c.text(rect(455, t + 103, 443, 24), "拖入 GIF 实时预览，文件不超过 2 MB", 12, 0xd5e1f1);
        }
        let t = y + 324;
        c.box_at(rect(217, t, 718, 131), 14, s.card, s.line);
        c.bold(rect(236, t + 15, 400, 29), "点击桌宠随机换壁纸", 14, s.text);
        f.toggle(876, t + 19, "DisablePetWallpaper", !cfg.flag("DisablePetWallpaper"));
        let source = pet::wall_source(cfg);
        c.fill(rect(236, t + 60, 680, 37), 10, s.track);
        for (i, (id, label)) in [(18, "哲风壁纸"), (17, "Wallpaper Engine")].into_iter().enumerate() {
            let b = rect(239 + i as i32 * 337, t + 63, 336, 31);
            let a = A::Pet(id);
            if id == source as usize || f.hot == a {
                c.box_at(b, 7, s.card, s.selection_line);
            }
            c.center(b, label, 13, if id == source as usize { s.highlight } else { s.body });
            f.hits.push((b, a));
        }
        c.text(
            rect(236, t + 100, 678, 24),
            if source == 17 {
                "开启灵动岛和随机换壁纸后，使用 Wallpaper Engine 切换壁纸。"
            } else {
                "开启灵动岛和随机换壁纸后，从哲风获取高清壁纸。首次使用可能需要登录。"
            },
            12,
            s.muted,
        );
        let t = y + 467;
        if t >= END {
            return;
        }
        c.box_at(rect(217, t, 718, 163), 14, s.card, s.line);
        f.heading(t + 16, 0xe8a9, "展开内容");
        f.choices(
            rect(236, t + 54, 680, 37),
            "IslandWidgetMode",
            self.default_widget(),
            &[("天气", 0), ("待办", 1), ("新闻", 2), ("关闭", 3)],
        );
        if self.default_widget() == 0 {
            c.text(rect(236, t + 102, 110, 37), "天气城市", 14, s.body);
            let city = cfg.text("IslandCity");
            f.dropdown(
                rect(342, t + 102, 574, 37),
                A::IslandCity,
                if city.is_empty() { "选择天气组件后显示，如杭州" } else { city },
            );
        } else if self.default_widget() == 1 {
            f.button(rect(774, t + 102, 142, 37), A::NewTodo, "添加待办", false);
        }
        let t = y + 642;
        self.media_preferences(c, f.hits, t);
        c.box_at(rect(217, t + 84, 718, 100), 14, s.card, s.line);
        c.bold(rect(236, t + 94, 450, 26), "手机投屏", 15, s.text);
        c.text(rect(236, t + 122, 519, 26), "USB 连接安卓手机时自动投屏", 14, s.body);
        f.toggle(876, t + 122, "DisableAutoUsbMirror", !cfg.flag("DisableAutoUsbMirror"));
        c.text(
            rect(236, t + 150, 664, 25),
            "展开灵动岛，点击手机图标即可使用 USB、无线配对或蓝牙投屏。",
            12,
            s.muted,
        );
        // Retain the standalone Rust controls below the original sections.
        let t = t + 198;
        f.choices(
            rect(236, t, 680, 36),
            "IslandSide",
            self.island_side(),
            &[("自动", -1), ("上沿", 1), ("下沿", 3), ("左侧", 0), ("右侧", 2)],
        );
        for (j, (a, label)) in [
            (A::Inbox(0), "消息中心"),
            (A::Phone(0), "手机互联"),
            (A::Widget(1), "新闻"),
            (A::Widget(2), "日历日程"),
            (A::NewTodo, "添加待办"),
        ]
        .into_iter()
        .enumerate()
        {
            f.button(rect(236 + j as i32 * 138, t + 46, 128, 36), a, label, false);
        }
        f.button(rect(236, t + 94, 160, 36), A::Pet(8), "内置壁纸", source == 8);
        f.button(rect(406, t + 94, 160, 36), A::Pet(7), "本地文件夹…", source == 7);
        c.text(rect(680, t + 94, 181, 36), "独立显示桌宠", 13, s.body);
        f.toggle(876, t + 101, "RustPet", cfg.flag("RustPet"));
    }
}
