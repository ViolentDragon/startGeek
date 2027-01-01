//! Search within the existing navigation column. A result navigates to the
//! control and briefly outlines it. It never invokes a setting or permission.
use super::*;
const COUNT: usize = 8;
const UP: usize = 500;
const DOWN: usize = 501;
const CLOSE: usize = 502;
const LETTER: usize = 600;
type Item = (usize, usize, &'static str, &'static str, A);
const ITEMS: &[Item] = &[
    (0, 0, "分组标签位置", "分组与显示 贴边 自动 顶部 左侧 隐藏 底部", A::Select("TabMode", 0)),
    (0, 0, "启动分组", "默认显示 默认分组", A::DefaultGroup),
    (0, 0, "显示设置齿轮", "F5", A::Toggle("HideSettingsButton")),
    (0, 0, "添加软件", "拖入文件 快捷方式", A::Add),
    (0, 0, "扫描文件夹", "扫描软件 便携应用", A::Scan),
    (0, 0, "从开始菜单添加", "导入", A::Import),
    (0, 0, "新建分组", "新增", A::EditGroup),
    (0, 0, "管理分组", "改名 删除 排序 上移 下移", A::Library(1)),
    (0, 0, "查找收纳项", "软件搜索 路径 拼音 首字母 软件筛选", A::None),
    (0, 0, "编辑软件", "图标 恢复图标 名称 重命名", A::EditSoftware),
    (0, 0, "移动到分组", "多选 批量", A::Library(9)),
    (0, 0, "移出收纳库", "删除软件 批量", A::Library(11)),
    (1, 0, "全局呼出快捷键", "热键 面板快捷键", A::CaptureShortcut),
    (1, 0, "开机自启", "登录后启动 开机启动 自动启动", A::Login),
    (1, 0, "Everything 实例名", "全盘搜索 检索服务", A::Instance),
    (1, 0, "启动 Everything", "检索服务", A::StartIndex),
    (1, 0, "保留面板", "打开软件后保留面板", A::Toggle("StayOpen")),
    (1, 0, "顶部信息栏", "桌面顶栏 自定义顶栏", A::Toggle("ShowTopBar")),
    (1, 0, "顶栏运行中的软件", "任务栏 运行软件 应用 图标排序 拖动 消息合并", A::Toggle("TopBarRunningApps")),
    (1, 0, "顶栏分区显示", "运行软件 固定软件 固定项 左侧 右侧", A::Toggle("TopBarSplitApps")),
    (1, 0, "自定义软件排序", "拖动 位置 名称", A::Toggle("CustomTileOrder")),
    (1, 0, "默认检索范围", "同时搜索 Everything 默认全盘搜索", A::Select("SearchEntireIndex", 0)),
    (2, 0, "启用灵动岛", "显示灵动岛 隐藏", A::Toggle("HideIsland")),
    (2, 0, "始终显示灵动岛", "常驻 贴边隐藏 悬停", A::Toggle("IslandAlwaysVisible")),
    (2, 0, "桌面消息提醒", "提示 闪烁 微信 QQ 通知", A::Toggle("DisableMessageReminders")),
    (2, 0, "消息中心", "通知权限 已读 微信会话定位", A::Inbox(0)),
    (2, 0, "连接手机自动投屏", "安卓 USB Android", A::Toggle("DisableAutoUsbMirror")),
    (2, 0, "手机互联", "手机投屏 蓝牙 配对 无线", A::Phone(0)),
    (2, 0, "音乐播放器", "网易云 Spotify 媒体", A::Media(5)),
    (2, 2, "桌宠壁纸来源", "Wallpaper Engine 哲风在线壁纸 本地文件夹", A::Pet(18)),
    (2, 3, "灵动岛天气城市", "天气组件", A::IslandCity),
    (2, 0, "新闻", "IT之家", A::Widget(1)),
    (2, 0, "日历日程", "农历生日 纪念日 提醒", A::Widget(2)),
    (2, 1, "待办事项", "添加待办", A::NewTodo),
    (2, 2, "动态桌宠", "桌宠形象 宠物", A::Pet(1)),
    (2, 2, "导入桌宠 GIF", "动画 动图", A::Pet(3)),
    (2, 2, "桌宠随机换壁纸", "桌面壁纸 随机更换", A::Toggle("DisablePetWallpaper")),
    (2, 3, "停靠边缘", "停靠位置 布局", A::Select("IslandSide", 0)),
    (2, 3, "展开内容", "默认内容 小组件 天气 待办 新闻", A::Select("IslandWidgetMode", 0)),
    (3, 0, "显示 Dock", "程序坞", A::Toggle("HideDock")),
    (3, 0, "固定软件", "添加 搜索 拖动 排序 取消固定", A::Section(0)),
    (3, 0, "运行中的软件", "运行软件 运行区 未固定 浮条 叠窗 缩略图", A::Toggle("HideOpenApps")),
    (1, 0, "隐藏 Windows 任务栏", "接管系统任务栏 全屏 最大化", A::Toggle("HideWindowsTaskbar")),
    (3, 1, "系统托盘", "托盘图标", A::DockEditor(10)),
    (3, 1, "快捷设置", "亮度 蓝牙 音量 Wi-Fi wifi 输入法", A::DockEditor(9)),
    (3, 1, "显示器", "主屏 副屏 多屏", A::DockEditor(8)),
    (3, 1, "底部对齐", "位置", A::DockEditor(20)),
    (3, 1, "背景材质", "毛玻璃", A::DockEditor(23)),
    (3, 1, "图标大小", "缩放 尺寸", A::DockEditor(12)),
    (3, 1, "距离底边", "间距 偏移", A::DockEditor(13)),
    (3, 1, "图标倒影", "镜像 反射", A::DockEditor(11)),
    (3, 1, "动画效果", "悬停样式 悬停动效 放大", A::Pet(2)),
    (3, 1, "倒影强度", "图标倒影", A::DockEditor(14)),
    (3, 1, "倒影长度", "图标倒影", A::DockEditor(15)),
    (4, 0, "窗口动画时长", "神灯动画", A::Select("AnimationDuration", -1)),
    (4, 0, "窗口神灯动画", "窗口动画", A::Toggle("DisableGenie")),
    (4, 0, "打开与还原动效", "应用打开动画", A::Toggle("DisableOpenAnimation")),
    (4, 0, "系统最小化与还原", "窗口动画", A::Toggle("DisableGlobalGenie")),
    (3, 1, "重置 Dock 外观", "恢复默认", A::DockEditor(7)),
    (4, 0, "设置背景", "主题 深色 夜间模式 跟随系统", A::Select("SettingsTheme", 0)),
    (4, 0, "面板壁纸", "背景图片 壁纸与透明度", A::Wallpaper(0)),
    (4, 0, "导入本地图片", "壁纸 自定义背景", A::Appearance(0)),
    (4, 0, "玻璃底色", "面板背景颜色", A::Appearance(4)),
    (4, 0, "软件名称颜色", "自选文字颜色 字体", A::Appearance(5)),
    (4, 0, "强调色", "面板配色", A::Appearance(6)),
    (4, 0, "壁纸不透明度", "背景透明度", A::Select("Opacity", 0)),
    (4, 0, "桌面透视度", "窗口透明度 透过面板 桌面背景", A::Select("DesktopTransparency", 0)),
    (4, 0, "壁纸适配", "图片显示方式 填充 拉伸", A::Select("Fit", 0)),
    (4, 0, "软件名称字号", "字体大小", A::Select("LabelSize", 0)),
    (4, 0, "恢复默认外观", "重置", A::Appearance(3)),
    (4, 0, "恢复默认字号和颜色", "重置名称 恢复字号和文字颜色", A::Appearance(7)),
    (5, 0, "鼠标主题分类", "指针 光标 萌宠 左手 高分屏", A::Cursor(10)),
    (5, 0, "试用光标", "鼠标预览 试用指针", A::Cursor(20)),
    (5, 0, "应用到系统", "鼠标指针", A::Cursor(3)),
    (5, 0, "恢复原方案", "鼠标指针", A::Cursor(4)),
    (6, 0, "软件更新", "当前版本 检查 下载 升级", A::Update),
    (6, 0, "更新日志", "历史版本 更新记录", A::History(0)),
    (6, 0, "刷新版本信息", "最新版本", A::RefreshUpdate),
    (6, 0, "项目主页", "GitHub 源码", A::ProjectHome),
    (6, 0, "更新源", "自动选择 镜像 Gitee GitHub 码云", A::UpdateSource),
    (6, 0, "自动检查更新", "自动升级", A::Toggle("DisableRustUpdate")),
    (6, 0, "自动下载更新", "自动升级", A::Toggle("RustDownloadUpdates")),
    (1, 0, "显示顶栏", "顶部信息栏 开关", A::Toggle("ShowTopBar")),
    (1, 0, "顶栏背景材质", "透明背景", A::Select("ClearTopBar", 0)),
    (1, 0, "顶栏预留空间", "信息栏 遮挡", A::Toggle("OverlayTopBar")),
    (1, 0, "顶栏停靠位置", "拖动 信息栏", A::Select("TopBarEdge", 1)),
    (1, 0, "日期与时间位置", "顶栏时间位置 时钟居中", A::Select("TopBarClock", 0)),
    (1, 0, "顶栏应用", "启动台 应用入口", A::BarItem(1)),
    (1, 0, "顶栏日期与日历", "日程 农历 公历 节气 提醒", A::BarItem(2)),
    (1, 0, "顶栏时间", "时钟", A::BarItem(4)),
    (1, 0, "顶栏输入法", "切换 键盘", A::BarItem(8)),
    (1, 0, "顶栏网络与 Wi-Fi", "网络面板 IP WLAN wifi", A::BarItem(16)),
    (1, 0, "顶栏音量", "声音", A::BarItem(32)),
    (1, 0, "顶栏电池电量", "电源", A::BarItem(64)),
    (1, 0, "顶栏 CPU 占用", "处理器 性能", A::BarItem(256)),
    (1, 0, "顶栏内存占用", "性能 RAM", A::BarItem(512)),
    (1, 0, "顶栏天气", "天气预报", A::BarItem(1024)),
    (1, 0, "顶栏新闻", "IT之家", A::BarItem(2048)),
    (1, 0, "设置天气城市", "顶栏天气城市", A::Widget(0)),
];
#[derive(Default)]
pub(crate) struct Finder {
    active: bool,
    rows: Vec<usize>,
    at: usize,
    focus: Option<(usize, Instant)>,
}
fn normalized(s: &str) -> impl Iterator<Item = char> + '_ {
    s.chars().filter(|c| !c.is_whitespace() && *c != '-').flat_map(char::to_lowercase)
}
fn matches(q: &str) -> Vec<usize> {
    let terms: Vec<String> = q.split_whitespace().map(|s| normalized(s).collect()).collect();
    let exact = terms.concat();
    let mut rows = Vec::new();
    let mut full = String::new();
    for (id, &(page, _, title, extra, _)) in ITEMS.iter().enumerate() {
        // Reuse one string for all candidates in this keystroke. The title
        // slice keeps exact and title-only matches ahead of keyword matches.
        full.clear();
        full.extend(normalized(PAGES[page].0));
        let start = full.len();
        full.extend(normalized(title));
        let end = full.len();
        full.extend(normalized(extra));
        let label = &full[start..end];
        if terms.iter().all(|v| full.contains(v)) {
            let score = if label == exact {
                0
            } else if terms.iter().all(|v| label.contains(v)) {
                1
            } else {
                2
            };
            rows.push((score, id));
        }
    }
    rows.sort_unstable();
    rows.into_iter().map(|(_, id)| id).collect()
}
fn ring_alpha(ms: u128, reduced: bool) -> u32 {
    if ms < 950 {
        255
    } else if reduced || ms >= 1350 {
        0
    } else {
        ((1350 - ms) * 255 / 400) as u32
    }
}
impl App {
    pub(super) fn finder_active(&self) -> bool {
        self.finder.active
    }
    pub(crate) fn finder_clear(&mut self) {
        if self.finder.focus.is_some() {
            unsafe {
                KillTimer(self.windows[PREFS], 9);
            }
        }
        self.finder = Finder::default();
    }
    pub(crate) fn find_setting(&mut self, q: &str) {
        self.finder_clear();
        if !q.trim().is_empty() {
            self.finder = Finder { active: true, rows: matches(q), ..Default::default() };
        }
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn finder_tick(&mut self) {
        let Some((id, t)) = self.finder.focus else { return };
        let ms = t.elapsed().as_millis();
        if ITEMS[id].0 != self.page || ring_alpha(ms, self.animation.reduced) == 0 {
            self.finder.focus = None;
            unsafe {
                KillTimer(self.windows[PREFS], 9);
            }
            redraw(self.windows[PREFS]);
        } else if ms >= 950 {
            if !self.testing {
                unsafe {
                    SetTimer(self.windows[PREFS], 9, 16, 0);
                }
            }
            redraw(self.windows[PREFS]);
        }
    }
    pub(crate) fn finder_key(&mut self, key: i32) -> bool {
        if self.prompt != A::None || self.backup.is_none() {
            return false;
        }
        if key == 75 && !self.testing && unsafe { GetKeyState(17) } < 0 {
            unsafe {
                SetFocus(self.controls[1]);
                SendMessageW(self.controls[1], 0xb1, 0, -1);
            }
            return true;
        }
        if !self.finder.active {
            return false;
        }
        if key == 27 {
            self.finder_action(CLOSE);
            return true;
        }
        if !self.testing {
            extern "system" {
                fn GetFocus() -> H;
            }
            if unsafe { GetFocus() } != self.controls[1] {
                return false;
            }
        }
        match key {
            13 => {
                if let Some(&id) = self.finder.rows.get(self.finder.at) {
                    self.finder_action(id);
                }
            }
            33 | 34 | 38 | 40 => {
                let by = match key {
                    33 => -(COUNT as isize),
                    34 => COUNT as isize,
                    38 => -1,
                    _ => 1,
                };
                let finder = &mut self.finder;
                finder.at = finder.at.saturating_add_signed(by).min(finder.rows.len().saturating_sub(1));
                redraw(self.windows[PREFS]);
            }
            _ => return false,
        }
        true
    }
    pub(crate) fn finder_action(&mut self, id: usize) {
        if self.backup.is_none() || self.prompt != A::None {
            return;
        }
        if (LETTER + 1..=LETTER + 27).contains(&id) {
            if self.page == 0 {
                if let Some(pos) =
                    self.view.iter().position(|&i| self.initials.get(i).copied() == Some((id - LETTER) as u8))
                {
                    self.focus = pos;
                    self.offset = pos.min(self.view.len().saturating_sub(5));
                    redraw(self.windows[PREFS]);
                }
            }
            return;
        }
        if !self.finder.active {
            return;
        }
        if matches!(id, UP | DOWN) {
            let f = &mut self.finder;
            f.at = if id == UP {
                f.at.saturating_sub(COUNT)
            } else {
                (f.at + COUNT).min(f.rows.len().saturating_sub(1))
            };
            redraw(self.windows[PREFS]);
            return;
        }
        if id != CLOSE && !self.finder.rows.contains(&id) {
            return;
        }
        self.finder_clear();
        set_text(self.controls[1], "");
        if let Some(&(page, tab, _, _, target)) = ITEMS.get(id) {
            self.settings(page);
            self.reveal_setting(target);
            if page == 2 {
                self.island_tab = tab;
            }

            if page == 0 {
                self.library_reset();
                // The New Group button only exists in the group manager.
                // Expose it without opening a dialog or changing the draft.
                if target == A::EditGroup {
                    self.library_action(preferences::library_editor::MANAGE);
                }
            }
            self.finder.focus = Some((id, Instant::now()));
            if !self.testing {
                unsafe {
                    SetTimer(self.windows[PREFS], 9, 950, 0);
                }
            }
            if !self.testing {
                unsafe {
                    SetFocus(self.windows[PREFS]);
                }
            }
        }
        redraw(self.windows[PREFS]);
    }
    pub(crate) fn finder_view(&self, c: &Canvas, hits: &mut Hits) {
        if !self.finder.active && self.finder.focus.is_none() {
            return;
        }
        let dark = self.dark_mode();
        let (ink, soft, accent, muted) = if dark {
            (0xf1f5fb, 0x263d5a, 0x8cbeff, 0xa9bbd3)
        } else {
            (0x162c49, 0xeaf2ff, 0x1d5fd2, 0x526983)
        };
        if let Some((id, t)) = self.finder.focus {
            let (page, tab, _, _, target) = ITEMS[id];
            let target = match target {
                A::DockEditor(14 | 15) if !self.root.cfg().get("Dock").flag("ShowReflection") => {
                    A::DockEditor(11)
                }
                A::IslandCity if self.default_widget() != 0 => A::Select("IslandWidgetMode", 0),
                a => a,
            };
            if page == self.page && (page != 2 || self.island_tab == tab) {
                let mut bounds = None::<Rect>;
                for &(b, a) in hits.iter() {
                    if b.x < 195 || target == A::None {
                        continue;
                    }
                    if a == target || matches!((a,target),(A::Select(x,_),A::Select(y,_))if x==y) {
                        bounds = Some(if let Some(old) = bounds {
                            Rect {
                                x: b.x.min(old.x),
                                y: b.y.min(old.y),
                                right: b.right.max(old.right),
                                bottom: b.bottom.max(old.bottom),
                            }
                        } else {
                            b
                        });
                    }
                }
                let b = bounds
                    .unwrap_or_else(|| match target {
                        A::None if page == 0 => rect(217, 200, 470, 36),
                        _ if page == 0 => rect(217, 248, 735, 306),
                        _ => rect(217, 8, 210, 44),
                    })
                    .inset(-2);
                c.outline(b, 8, 2, accent, ring_alpha(t.elapsed().as_millis(), self.animation.reduced));
            }
        }
        let f = &self.finder;
        if !f.active {
            return;
        }
        let total = f.rows.len();
        let start = f.at / COUNT * COUNT;
        c.text(rect(15, 99, 108, 30), &format!("找到 {total} 项"), 12, muted);
        let mut button = |x, y, w, id, text: &str| {
            let b = rect(x, y, w, 29);
            let action = A::SearchResult(id);
            if self.hover[PREFS] == action {
                c.fill(b, 8, soft);
            }
            c.center(b, text, 13, accent);
            hits.push((b, action));
        };
        button(128, 99, 53, CLOSE, "清空");
        if start > 0 {
            button(9, 554, 62, UP, "上一页");
        }
        if start + COUNT < total {
            button(120, 554, 64, DOWN, "下一页");
        }
        if total > COUNT {
            c.center(
                rect(69, 554, 52, 29),
                &format!("{}/{}", start / COUNT + 1, total.div_ceil(COUNT)),
                12,
                muted,
            );
        }
        if total == 0 {
            c.paragraph(rect(18, 150, 163, 52), "未找到相关设置，请换个关键词。", 13, muted);
        }
        for (i, &id) in f.rows.iter().skip(start).take(COUNT).enumerate() {
            let (page, _, label, _, _) = ITEMS[id];
            let b = rect(10, 133 + i as i32 * 52, 173, 50);
            let a = A::SearchResult(id);
            if f.at == start + i || self.hover[PREFS] == a {
                c.fill(b, 9, soft);
            }
            c.text(rect(b.x + 9, b.y + 2, 155, 25), label, 13, ink);
            c.text(rect(b.x + 9, b.y + 25, 155, 21), PAGES[page].0, 12, muted);
            hits.push((b, a));
        }
    }
    pub(crate) fn finder_letters(&self, c: &Canvas, hits: &mut Hits, ink: u32, muted: u32, accent: u32) {
        // filter() already updates the alphabet for the group and query.
        // Only the optional single-letter restriction is applied afterwards.
        // Measure the two columns with one GDI call. A repaint used to
        // select/restore the very same font and query metrics 26 times.
        extern "system" {
            fn GetTextExtentExPointW(
                dc: H, text: *const u16, count: i32, max: i32,
                fit: *mut i32, widths: *mut i32, size: &mut Point,
            ) -> i32;
            fn ExtTextOutW(
                dc: H, x: i32, y: i32, options: u32, clip: *const Rect,
                text: *const u16, count: u32, dx: *const i32,
            ) -> i32;
        }
        let font = self.fonts.get(scale(11, c.dpi), 400);
        let old = unsafe { SelectObject(c.dc, font) };
        let letters: [u16; 26] = std::array::from_fn(|i| 65 + i as u16);
        let mut widths = [0; 27];
        let mut extent = Point::default();
        let mut fit = 0;
        let measured = old != 0 && unsafe {
            GetTextExtentExPointW(
                c.dc, letters.as_ptr(), 26, i32::MAX, &mut fit,
                widths[1..].as_mut_ptr(), &mut extent,
            ) != 0
        } && fit == 26;
        let mut color = None;
        for (i, &present) in self.alphabet.iter().enumerate().skip(1).take(26) {
            let available = present && (self.letter == 0 || self.letter == i as i32);
            let n = i as i32 - 1;
            let b = rect(897 + n % 2 * 24, 288 + n / 2 * 20, 24, 20);
            let action = A::SearchResult(LETTER + i);
            let hover = available && self.hover[PREFS] == action;
            if hover {
                c.fill(b.inset(1), 6, accent);
            }
            let fg = if hover { 0xffffff } else if available { ink } else { muted };
            let area = b.scaled(c.dpi);
            let w = widths[i] - widths[i - 1];
            let drawn = measured && unsafe {
                if color != Some(fg) {
                    SetTextColor(c.dc, bgr(fg));
                    color = Some(fg);
                }
                ExtTextOutW(
                    c.dc, area.x + (area.w() - w) / 2, area.y + (area.h() - extent.y) / 2,
                    4, &area, &letters[i - 1], 1, std::ptr::null(),
                ) != 0
            };
            if !drawn {
                c.center(b, ((64 + i as u8) as char).encode_utf8(&mut [0; 4]), 11, fg);
            }
            if available {
                hits.push((b, action));
            }
        }
        if old != 0 {
            unsafe { SelectObject(c.dc, old); }
        }
        c.invalidate_text_font();
    }
    #[cfg(native_test)]
    pub(crate) fn finder_check(&mut self, base: &Path) {
        assert_eq!(matches("顶栏 CPU"), matches(" 顶栏   c-pU "));
        assert_eq!(ITEMS[matches("显示 设置齿轮")[0]].2, "显示设置齿轮");
        assert_eq!([949, 950, 1150, 1350].map(|ms| ring_alpha(ms, false)), [255, 255, 127, 0]);
        assert_eq!(ring_alpha(950, true), 0);
        assert!(self.testing && self.backup.is_some());
        // Published search captions in the 3.2.206 settings finder.
        for caption in [
            "分组标签位置",
            "启动分组",
            "显示设置齿轮",
            "添加软件",
            "扫描文件夹",
            "从开始菜单添加",
            "管理分组",
            "查找收纳项",
            "编辑软件",
            "移动到分组",
            "移出收纳库",
            "桌面顶栏",
            "顶栏运行中的软件",
            "顶栏分区显示",
            "顶栏停靠位置",
            "顶栏预留空间",
            "顶栏背景材质",
            "顶栏时间位置",
            "顶栏应用",
            "顶栏日期与日历",
            "顶栏时间",
            "顶栏输入法",
            "顶栏网络与 Wi-Fi",
            "顶栏音量",
            "顶栏电池电量",
            "顶栏 CPU 占用",
            "顶栏内存占用",
            "顶栏天气",
            "顶栏天气城市",
            "顶栏新闻",
            "隐藏 Windows 任务栏",
            "全局呼出快捷键",
            "开机自启",
            "默认检索范围",
            "Everything 实例名",
            "启动 Everything",
            "启用灵动岛",
            "始终显示灵动岛",
            "桌面消息提醒",
            "动态桌宠",
            "导入桌宠 GIF",
            "桌宠随机换壁纸",
            "桌宠壁纸来源",
            "展开内容",
            "灵动岛天气城市",
            "音乐播放器",
            "手机投屏",
            "显示 Dock",
            "系统托盘",
            "快捷设置",
            "运行软件",
            "固定软件",
            "显示器",
            "底部对齐",
            "背景材质",
            "图标大小",
            "距离底边",
            "悬停动效",
            "悬停样式",
            "图标倒影",
            "倒影强度",
            "倒影长度",
            "重置 Dock 外观",
            "设置背景",
            "软件名称字号",
            "软件名称颜色",
            "自选文字颜色",
            "恢复默认字号和颜色",
            "面板壁纸",
            "本地图片",
            "图片显示方式",
            "壁纸不透明度",
            "桌面透视度",
            "玻璃底色",
            "强调色",
            "神灯动画",
            "动画时长",
            "应用打开动画",
            "恢复默认外观",
            "鼠标主题分类",
            "试用光标",
            "应用到系统",
            "恢复原方案",
            "当前版本",
            "更新源",
            "刷新版本信息",
            "软件更新",
            "项目主页",
        ] {
            let rows = matches(caption);
            assert!(!rows.is_empty(), "missing search caption {caption}");
            assert!(ITEMS[rows[0]].0 < PAGES.len());
        }
        let page = self.page;
        let tab = self.island_tab;
        self.find_setting("新建分组");
        self.paint(PREFS);
        assert!(!self.hits[PREFS].iter().any(|(_, a)| matches!(a, A::Page(_))));
        self.finder_key(13);
        self.paint(PREFS);
        assert_eq!(self.prompt, A::None);
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::EditGroup));
        self.library_reset();
        self.find_setting("顶栏");
        assert!(self.finder.rows.len() > COUNT);
        self.finder_key(34);
        assert_eq!(self.finder.at, COUNT);
        self.finder_key(38);
        assert_eq!(self.finder.at, COUNT - 1);
        self.finder_action(CLOSE);
        self.find_setting("顶栏 CPU");
        assert_eq!(self.finder.rows.len(), 1);
        self.finder_key(13);
        assert_eq!(self.page, 1);
        self.paint(PREFS);
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::BarItem(256)));
        assert!(self.finder.focus.is_some());
        self.find_setting("没有此选项 xxx");
        assert!(self.finder.rows.is_empty());
        self.finder_key(27);
        assert!(!self.finder.active);
        self.find_setting("导入 GIF");
        self.finder_key(13);
        assert_eq!((self.page, self.island_tab), (2, 2));
        assert!(self.finder.focus.is_some());
        self.find_setting("消息");
        check::capture(self, base, PREFS, "settings-matches");
        self.finder_action(CLOSE);
        self.settings(0);
        if let Some(&i) = self.view.last() {
            let n = self.initials[i];
            if n > 0 {
                let first = self.view.iter().position(|&x| self.initials[x] == n).unwrap();
                self.finder_action(LETTER + n as usize);
                assert_eq!(self.focus, first);
            }
        }
        self.finder_clear();
        let previous = (self.query.clone(), self.group, self.letter);
        for (query, group, letter) in [
            ("测试", 0, 0),
            ("", 1, 0),
            ("", 0, crate::data::initial("测试")),
            ("没有匹配 xyz", 0, 0),
        ] {
            self.query = query.into();
            self.group = group;
            self.letter = letter;
            self.filter();
            self.paint(PREFS);
            for n in 1..=26 {
                let enabled = self.hits[PREFS].iter().any(|(_, a)| *a == A::SearchResult(LETTER + n));
                assert_eq!(enabled, self.view.iter().any(|&id| self.initials[id] as usize == n));
            }
        }
        (self.query, self.group, self.letter) = previous;
        self.filter();
        // A caption match alone used to pass when its control was clipped or
        // linked to the old page. Inspect the live hit map after navigation.
        let draft = self.root.clone();
        self.root.options().set("IslandWidgetMode", 0);
        self.root.options().field("Dock").set("ShowReflection", true);
        for page in 1..=4 {
            self.settings(page);
            for &(p, _, caption, _, target) in ITEMS {
                if p != page {
                    continue;
                }
                self.reveal_setting(target);
                self.paint(PREFS);
                assert!(
                    self.hits[PREFS].iter().any(|(b, a)| b.x >= 195
                        && b.y >= 0
                        && b.bottom <= 602
                        && (*a == target || matches!((*a,target),(A::Select(x,_),A::Select(y,_)) if x==y))),
                    "unreachable {caption} on {page} at {}: {target:?}",
                    self.sections.y
                );
            }
        }
        self.root = draft;
        self.island_tab = tab;
        self.settings(page);
    }
}
