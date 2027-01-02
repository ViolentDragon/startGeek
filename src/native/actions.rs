use super::*;
include!("tile_menu.rs");

pub(super) fn next_window(windows: &[H], foreground: H) -> Option<H> {
    if !windows.contains(&foreground) {
        return windows.first().copied();
    }
    // Z order changes on every activation. Cycle in a stable order instead.
    windows.iter().copied().filter(|&h| h > foreground).min().or_else(|| windows.iter().copied().min())
}

pub(super) fn bar_launch_items(path: &str, target: &str) -> Vec<(u32, String)> {
    if path.starts_with("pid:") {
        return Vec::new();
    }
    let mut items = vec![(1, "打开新窗口".into())];
    if Path::new(target).is_absolute() {
        items.push((2, "打开文件所在位置".into()));
    }
    items
}

impl App {
    pub(super) fn scan(&mut self, paths: Vec<PathBuf>, start: bool) {
        if self.scanning || paths.is_empty() && !start {
            return;
        }
        self.scanning = true;
        self.generation += 1;
        let group = if self.group == 0 { String::new() } else { self.groups[self.group - 1].clone() };
        self.worker.scan(self.generation, paths, group, start);
        redraw(self.windows[PREFS]);
    }
    fn open_file(&mut self, path: String) {
        if path.is_empty() || self.testing {
            return;
        }
        if !self.root.cfg().flag("StayOpen") {
            self.hide_panel();
        }
        self.prepare_launch(&path);
        self.worker.launch(path);
    }
    pub(super) fn bar_app(&self, a: Action) -> Option<(&str, Option<usize>)> {
        match a {
            A::Pin(i) => {
                let path = self.root.pins().get(i)?.string();
                let target = self.worker.target(path);
                Some((path, self.tasks.iter().position(|t| t.path.eq_ignore_ascii_case(target))))
            }
            A::Task(i) => Some((&self.tasks.get(i)?.path, Some(i))),
            _ => None,
        }
    }
    pub(super) fn bar_click_key(&self, a: Action) -> Option<(Action, String)> {
        self.bar_app(a).map(|(path, _)| (a, path.to_owned()))
    }
    pub(super) fn bar_modified_click(&mut self, a: Action, flags: usize) {
        let Some((path, running)) = self.bar_app(a) else { return };
        if flags & 4 != 0 || running.is_none() {
            if !path.starts_with("pid:") {
                self.open_file(path.to_owned());
            }
        } else if let Some(i) = running {
            let foreground = unsafe { GetForegroundWindow() };
            if let Some(window) = next_window(&self.tasks[i].windows, foreground) {
                self.activate_task_window(i, window, false);
            }
        }
    }
    fn task(&mut self, i: usize, menu_only: bool, split: bool) {
        let Some(task) = self.tasks.get(i) else { return };
        if self.testing {
            return;
        }
        let handles = &task.windows;
        let single = handles.len() == 1 && !menu_only;
        let target = if single {
            handles.first()
        } else {
            let list: Vec<_> = handles.iter().enumerate().map(|(i, &h)| ((i + 1) as u32, title(h))).collect();
            let index = menu(self.windows[if self.on_bar() { BAR } else { DOCK }], &list);
            handles.get(index.wrapping_sub(1) as usize)
        };
        if let Some(&window) = target {
            self.activate_task_window(i, window, single || !split);
        }
    }
    pub(super) fn activate_task_window(&mut self, i: usize, window: H, toggle: bool) {
        if self.testing {
            return;
        }
        unsafe {
            if IsWindow(window) == 0 {
                return;
            }
            if toggle && GetForegroundWindow() == window && IsIconic(window) == 0 {
                self.animate_task(i, window, false);
                ShowWindow(window, 6);
            } else {
                if IsIconic(window) != 0 {
                    ShowWindow(window, 9);
                    self.animate_task(i, window, true);
                }
                SetForegroundWindow(window);
            }
        }
    }
    fn split_context(&mut self, a: Action) {
        let Some((path, running)) = self.bar_app(a) else { return };
        let target = self.worker.target(path);
        let handles = running.map_or(&[][..], |i| self.tasks[i].windows.as_slice());
        let mut items = bar_launch_items(path, target);
        if !items.is_empty() && !handles.is_empty() {
            items.push((0, String::new()));
        }
        for (n, &window) in handles.iter().enumerate() {
            items.push((10 + n as u32, title(window)));
        }
        let verified: Vec<_> = handles.iter().filter_map(|&h| work::WindowKey::resolve(h, target)).collect();
        let foreground = unsafe { GetForegroundWindow() };
        let first = handles.iter().find(|&&h| h == foreground).or_else(|| handles.first());
        let current = verified.iter().find(|v| Some(&v.hwnd) == first);
        if current.is_some() {
            items.push((0, String::new()));
            let label = if handles.len() > 1 { "关闭当前窗口" } else { "关闭窗口" };
            items.push((3, label.into()));
            if verified.len() > 1 && verified.len() == handles.len() {
                items.push((4, "关闭所有窗口".into()));
            }
        }
        match menu(self.windows[BAR], &items) {
            1 => self.open_file(path.to_owned()),
            2 => self.worker.reveal(target),
            3 => {
                if let Some(key) = current {
                    key.request_close(target);
                }
            }
            4 => {
                for key in verified {
                    key.request_close(target);
                }
            }
            choice if choice >= 10 => {
                if let (Some(i), Some(&window)) = (running, handles.get((choice - 10) as usize)) {
                    self.activate_task_window(i, window, false);
                }
            }
            _ => {}
        }
    }
    pub(super) fn prompt(&mut self, action: Action, initial: &str) {
        self.prompt = action;
        self.inputs();
        set_text(self.controls[3], initial);
        if !self.testing {
            unsafe {
                SetFocus(self.controls[3]);
                SendMessageW(self.controls[3], 0xb1, 0, -1);
            }
        }
        redraw(self.windows[PREFS]);
    }
    fn submit(&mut self) {
        if self.prompt == A::EditSoftware {
            self.entry_edit_action(A::Submit);
            return;
        }
        let s = title(self.controls[3]);
        let text = s.trim();
        if text.is_empty() && !matches!(self.prompt, A::Instance | A::IslandCity) {
            return;
        }
        match self.prompt {
            A::IslandCity => {
                if text.encode_utf16().count() > 80 {
                    self.status = "天气城市最多可输入 80 个字符。".into();
                    redraw(self.windows[PREFS]);
                    return;
                }
                self.status.clear();
                self.root.options().set("IslandCity", text);
                self.prompt = A::None;
                self.inputs();
                redraw(self.windows[PREFS]);
                return;
            }
            A::Instance => {
                if text.chars().count() > 64 || text.chars().any(char::is_control) {
                    self.status = "实例名不能超过 64 个字符。".into();
                    redraw(self.windows[PREFS]);
                    return;
                }
                self.root.options().set("EverythingInstance", text);
                self.prompt = A::None;
                self.inputs();
                redraw(self.windows[PREFS]);
                return;
            }
            A::Pet(id @ 20..=22) => {
                if !self.submit_motion(id, text) {
                    return;
                }
            }
            A::EditName => {
                if let Some(i) = self.selected {
                    self.root.entries()[i].set("Name", text);
                }
            }
            A::EditGroup => {
                if !self.library_submit(0, text) {
                    return;
                }
            }
            A::Library(id) => {
                if !self.library_submit(id, text) {
                    return;
                }
            }
            A::NewTodo => {
                let mut item = Value::Nil;
                item.set("Text", text);
                item.set("Done", false);
                self.root.options().field("IslandTodos").edit().insert(0, item);
                self.island_todos();
            }
            _ => return,
        }
        self.prompt = A::None;
        self.changed();
    }
    fn groups_menu(&mut self, i: usize, entry: Option<usize>) {
        let mut opts: Vec<_> =
            self.groups.iter().enumerate().map(|(j, g)| ((j + 2) as u32, name(g).into())).collect();
        opts.insert(0, (1, if entry.is_some() { "仅在全部显示" } else { "全部收纳" }.into()));
        if self.testing {
            return;
        }
        let choice = menu(self.windows[i], &opts);
        if choice == 0 {
            return;
        }
        if let Some(id) = entry {
            let group = if choice == 1 { String::new() } else { self.groups[choice as usize - 2].clone() };
            let a = &mut self.root.entries()[id];
            a.set("Category", group);
            a.set("AllOnly", choice == 1);
            self.changed();
        } else {
            self.action(i, A::Group(choice as usize - 1));
        }
    }
    fn delete(&mut self, i: usize, id: usize) {
        let msg = format!("从收纳库移出「{}」？磁盘上的文件会保留。", self.root.apps()[id].text("Name"));
        if !self.testing
            && unsafe {
                MessageBoxW(self.windows[i], wide(&msg).as_ptr(), wide("启格 · 软件收纳").as_ptr(), 0x124)
            } == 6
        {
            let item = self.root.entries().remove(id);
            if self.pin(item.text("Target")) {
                self.root.toggle_pin(item.text("Target"));
            }
            self.changed();
        }
    }
    pub(crate) fn action(&mut self, i: usize, a: Action) {
        if self.updates.installing() {
            return;
        }
        if self.prompt == A::EditSoftware {
            if i == ENTRY {
                self.entry_edit_action(a);
            }
            return;
        }
        if i == CARDS {
            self.card_action(a);
            return;
        }
        if i == PREFS
            && self.prompt != A::None
            && !matches!(a, A::Submit | A::Cancel | A::Close | A::Save | A::Quit | A::Page(_))
        {
            return;
        }
        if i == PREFS && a != A::CaptureShortcut {
            self.launch.listening = false;
        }
        // Keep the flyout intact until the destination has a complete first
        // frame. settings() can switch the two windows in one USER transaction.
        if (i == DOCK && !matches!(a, A::DockQuick | A::DockTray | A::DockRunning | A::Page(_) | A::Settings)
            || i == TOOLS && a == A::Panel)
            && visible(self.windows[TOOLS])
        {
            self.tools_close();
        }
        match a {
            A::None | A::FoldNotice(_) => {}
            A::Close if i == WIFI_LIST => self.network_close(),
            A::Close if i == PREVIEW => self.preview_close(),
            A::Network(id) => self.network_action(id),
            A::Preview(id) => self.preview_action(id),
            A::Login => self.change_login(),
            A::SearchResult(id) => self.finder_action(id),
            A::History(id) => self.history_action(id),
            A::UpdateSource if !self.testing && !self.updates.busy() => {
                let source = self.root.cfg().num("RustUpdateSource", 0);
                let choices = preferences::SOURCES
                    .iter()
                    .map(|&(label, value)| {
                        ((value + 1) as u32, format!("{}{}", if source == value { "✓  " } else { "" }, label))
                    })
                    .collect::<Vec<_>>();
                let pick = menu(self.windows[PREFS], &choices);
                if (1..=4).contains(&pick) {
                    self.action(PREFS, A::Select("RustUpdateSource", pick as i32 - 1));
                }
            }
            A::ProjectHome => {
                if !self.testing {
                    self.worker.launch("https://github.com/ViolentDragon/startGeek".into());
                }
            }
            A::RefreshUpdate => {
                if !self.testing && !self.updates.busy() {
                    self.updates.reset();
                    self.start_update();
                }
            }
            A::CaptureShortcut => {
                self.launch.listening = !self.launch.listening;
                if !self.testing {
                    unsafe {
                        SetFocus(self.windows[PREFS]);
                    }
                }
                redraw(self.windows[PREFS]);
            }
            A::IslandCity => {
                if i == ISLAND {
                    self.island_tab = 3;
                    self.settings(2);
                    self.jump_setting(2);
                }
                self.prompt(A::IslandCity, &self.root.cfg().text("IslandCity").to_owned());
            }
            A::Instance => self.prompt(A::Instance, &self.root.cfg().text("EverythingInstance").to_owned()),
            A::StartIndex => self.open_index(),
            A::Find => {
                self.set_search_visible(true);
                // Empty local search already has the correct sort and position.
                if self.full_search() {
                    self.letter = 0;
                    self.filter();
                }
                self.search_focus();
            }
            A::SearchScope(full) => {
                self.scope = Some(full);
                self.letter = 0;
                self.set_search_visible(true);
                let hint = wide(if full {
                    "输入文件名，在 Everything 索引中搜索"
                } else {
                    "搜索软件名称或入口文件名"
                });
                unsafe {
                    SendMessageW(self.controls[0], 0x1501, 1, hint.as_ptr() as H);
                }
                self.filter();
                self.search_focus();
            }
            A::Close if i == PHONE => {
                self.phone_close();
                hide(self.windows[PHONE]);
            }
            A::Close if i == INBOX || i == STATUS => hide(self.windows[i]),
            A::Close if i == WIDGETS => hide(self.windows[WIDGETS]),
            A::Widget(mode @ 0..=1) if i == BAR => self.open_bar_feed(mode),
            A::Widget(2) if i == BAR => self.open_bar_calendar(),
            A::Widget(id) if i == STATUS => self.calendar_command(id),
            A::Widget(id) => {
                if id <= 2 && !self.open_auxiliary(WIDGETS) {
                    return;
                }
                self.widget_action(id);
            }
            A::Cursor(id) => self.cursor_action(id),
            A::Indicator(id) => self.indicator_action(id),
            A::BarItem(bit) if i == PREFS && bit > 0 && bit.count_ones() == 1 && bit & 0xf7f != 0 => {
                let next = self.bar_flags() ^ bit;
                self.root.options().set("TopBarItems", next);
                redraw(self.windows[PREFS]);
                redraw(self.windows[BAR]);
            }
            A::Media(id) => self.media_action(id),
            A::Drive(id) => self.drive_action(id),
            A::Island(id) => self.island_action(id),
            A::Inbox(id) => {
                if id == 0 {
                    self.open_auxiliary(INBOX);
                } else {
                    self.inbox_action(id);
                }
            }
            A::Phone(id) => {
                if id == 0 && !self.open_auxiliary(PHONE) {
                    return;
                }
                self.phone_action(id);
            }
            A::Pet(id) => self.pet_action(id),
            A::DownloadUpdate if i == ISLAND && !self.testing && self.updates.can_download() => {
                // Use the saved source. A click in the island must never install an
                // already downloaded build or commit an open settings draft.
                let source = self.backup.as_ref().unwrap_or(&self.root).cfg().num("RustUpdateSource", 0);
                self.updates.begin(self.store.directory(), source, false);
                self.arrange_island();
                redraw(self.windows[ISLAND]);
            }
            A::Update => self.start_update(),
            A::CancelUpdate => self.updates.cancel(),
            A::Close if i == TOOLS => self.tools_close(),
            A::Close | A::Hide => {
                if i == PREFS {
                    self.finish(false);
                } else {
                    self.hide_panel();
                }
            }
            A::Quit => self.running = false,
            A::Panel => self.toggle_panel(),
            A::Settings => self.settings(0),
            A::Turn(step) => self.turn_panel(step),
            A::Rail => {}
            A::DockTray | A::DockQuick | A::DockRunning => self.toggle_tools(a),
            A::DockTool(id) => self.quick_action(id),
            A::TrayItem(id) => self.tray_item(id),
            A::DockEditor(id) => self.dock_editor_action(id),
            A::Library(id) => self.library_action(id),
            A::Appearance(id) => self.appearance_action(id),
            A::Section(id) => self.jump_setting(id),
            A::EditSoftware => self.begin_entry_edit(),
            A::DefaultGroup => {
                if !self.testing {
                    let mut opts = vec![(1, "全部收纳".to_owned())];
                    opts.extend(
                        self.groups.iter().enumerate().map(|(i, g)| ((i + 2) as u32, name(g).to_owned())),
                    );
                    let chosen = menu(self.windows[PREFS], &opts);
                    if chosen > 0 {
                        self.action(PREFS, A::Select("DisplayCategory", chosen as i32 - 1));
                    }
                }
            }
            A::Select("DisplayCategory", index) => {
                if index == 0 {
                    self.root.options().remove_key("DisplayCategory");
                } else if let Some(label) = self.groups.get((index - 1) as usize) {
                    self.root.options().set("DisplayCategory", label.as_str());
                }
                redraw(self.windows[PREFS]);
            }
            A::Select("SettingsTheme", theme) => {
                let options = self.root.options().field("Appearance");
                match theme {
                    1 => options.set("DarkSettings", false),
                    2 => options.set("DarkSettings", true),
                    _ => {
                        options.remove_key("DarkSettings");
                    }
                }
                self.inputs();
                redraw(self.windows[PREFS]);
            }
            A::Page(page) => {
                if i == INBOX {
                    hide(self.windows[INBOX]);
                }
                self.settings(page)
            }
            A::Save => {
                if self.prompt != A::None {
                    self.submit();
                    if self.prompt != A::None {
                        return;
                    }
                }
                if self.scanning {
                    self.status = "扫描完成后再保存".into();
                    return;
                }
                self.finish(true);
            }
            A::Toggle(key) => {
                let value = if key == "DarkSettings" {
                    self.dark_mode()
                } else {
                    option(self.root.cfg(), key).flag(key)
                };
                change(&mut self.root, key).set(key, !value);
                if key == "HideWindowsTaskbar" && !value {
                    self.root.options().set("HideDock", false);
                }
                if key == "HideDock" && !value {
                    self.root.options().set("HideWindowsTaskbar", false);
                    self.taskbar.release();
                }
                if key == "TopBarRunningApps" && value {
                    self.root.options().set("TopBarSplitApps", false);
                }
                if key == "TopBarSplitApps" && !value {
                    self.root.options().set("TopBarRunningApps", true);
                    self.root.options().set("ShowTopBar", true);
                }
                if matches!(key, "ShowTopBar" | "TopBarRunningApps" | "HideDock" | "HideOpenApps") {
                    self.tasks_dirty = true;
                }
                self.layout();
            }
            A::Select(key @ ("ClearTopBar" | "SearchEntireIndex"), value) => {
                self.root.options().set(key, value == 1);
                self.layout();
            }
            A::Select("LabelMode", value) => {
                let theme = self.root.options().field("Appearance");
                match value {
                    1 => theme.set("LabelColor", "#000000"),
                    2 => theme.set("LabelColor", "#FFFFFF"),
                    _ => {
                        theme.remove_key("LabelColor");
                    }
                }
                redraw(self.windows[PREFS]);
            }
            A::Select("IslandSide", value) => {
                self.set_island_side(value);
                redraw(self.windows[PREFS]);
            }
            A::Select(key, value) => {
                if key == "IslandWidgetMode" {
                    self.reset_widget();
                }
                if key == "RustUpdateSource" {
                    if self.updates.busy() {
                        return;
                    }
                    self.updates.reset();
                }
                change(&mut self.root, key).set(key, value);
                if matches!(key, "Opacity" | "Fit") {
                    self.wall.clear();
                }
                self.layout();
            }
            A::Wallpaper(index) => self.appearance_preset(index),
            A::Collect(id) if i == PANEL => self.collect_result(id, None),
            A::Entry(id) if id < self.root.apps().len() => {
                if i == PREFS {
                    self.library_select(id);
                } else {
                    self.open_file(self.root.apps()[id].text("Target").to_owned());
                }
            }
            A::Entry(id) if i == PANEL => {
                if let Some(item) = self.index.items.get(id - self.root.apps().len()) {
                    self.open_file(item.text("Target").to_owned());
                }
            }
            A::Add | A::Import | A::Scan if !self.testing => {
                let paths = match a {
                    A::Add => select_files(self.windows[i]).into_iter().map(PathBuf::from).collect(),
                    A::Import => work::start_paths(),
                    _ => folder(self.windows[i]).into_iter().map(PathBuf::from).collect(),
                };
                self.scan(paths, a == A::Import);
            }
            A::ScrollGroups(delta) => {
                self.group_scroll = self.group_scroll.saturating_add(delta).max(0);
                redraw(self.windows[PANEL]);
            }
            A::Group(g) if g <= self.groups.len() => {
                self.group = if i == PANEL && self.group == g { 0 } else { g };
                self.letter = 0;
                self.filter();
                if i == PANEL {
                    self.search_focus();
                }
            }
            A::Letter(n) => {
                self.letter = if self.letter == n { 0 } else { n };
                self.filter();
            }
            A::Clear if i == PANEL => self.reset_search(),
            A::Clear => {
                self.group = 0;
                self.letter = 0;
                self.query.clear();
                set_text(self.controls[if i == PANEL { 0 } else { 2 }], "");
                self.filter();
            }
            A::EditName => {
                if let Some(id) = self.selected {
                    self.prompt(a, &self.root.apps()[id].text("Name").to_owned());
                }
            }
            A::EditGroup => self.prompt(A::EditGroup, ""),
            A::Pin(_) | A::Task(_) if matches!(i, DOCK | BAR | TOOLS) && self.preview_group(i, a) => {}
            A::Task(j) if i == TOOLS => {
                self.tools_close();
                self.task(j, false, false);
            }
            A::Pin(index) if index < self.root.pins().len() => {
                let path = self.root.pins()[index].string().to_owned();
                if let Some(j) =
                    self.tasks.iter().position(|t| t.path.eq_ignore_ascii_case(self.worker.target(&path)))
                {
                    self.task(j, false, i == BAR && self.split_bar());
                } else {
                    self.open_file(path);
                }
            }
            A::Task(j) => self.task(j, false, i == BAR && self.split_bar()),
            A::More if !self.testing => {
                let items = if i == DOCK { self.dock_actions() } else { self.bar_overflow() };
                let opts: Vec<_> = items
                    .iter()
                    .enumerate()
                    .filter_map(|(j, a)| {
                        let path = match a {
                            A::Pin(k) => self.root.pins()[*k].string(),
                            A::Task(k) => &self.tasks[*k].path,
                            _ => return None,
                        };
                        Some(((j + 1) as u32, path.rsplit('\\').next().unwrap_or(path).to_owned()))
                    })
                    .collect();
                let id = menu(self.windows[i], &opts);
                if let Some(&a) = items.get(id.wrapping_sub(1) as usize) {
                    self.action(i, a);
                }
            }
            A::Todo(n) => self.change_todo(n, false),
            A::NewTodo if i == ISLAND => self.new_island_todo(),
            A::NewTodo => {
                self.island_tab = 1;
                self.todo_start = 0;
                self.settings(2);
                self.jump_setting(3);
                self.prompt(A::NewTodo, "");
            }
            A::Submit => self.submit(),
            A::Cancel => {
                self.prompt = A::None;
                self.inputs();
                redraw(self.windows[i]);
            }
            _ => {}
        }
    }
    pub(super) fn context(&mut self, i: usize, a: Action) {
        if self.testing || self.prompt == A::EditSoftware {
            return;
        }
        let h = self.windows[i];
        match a {
            A::Pet(_) => self.pet_action(1),
            A::Task(_) | A::Pin(_) if i == BAR && self.split_bar() => self.split_context(a),
            A::Task(j) => self.task(j, true, false),
            _ if i == BAR => self.bar_menu(a),
            A::Pin(j) if i == DOCK && j < self.root.pins().len() => {
                let path = self.root.pins()[j].string().to_owned();
                match menu(h, &[(1, "打开新窗口".into()), (2, "从 Dock 取消固定".into())]) {
                    1 => self.open_file(path),
                    2 => {
                        self.root.toggle_pin(&path);
                        self.changed();
                    }
                    _ => {}
                }
            }
            A::Entry(id) if i == PANEL => self.tile_context(id),
            A::Entry(id) if id < self.root.apps().len() => {
                let path = self.root.apps()[id].text("Target").to_owned();
                let pin = if self.pin(&path) { "从 Dock 取消固定" } else { "固定到 Dock" };
                match menu(
                    h,
                    &[
                        (1, "打开".into()),
                        (2, pin.into()),
                        (3, "加入分组".into()),
                        (4, "编辑软件".into()),
                        (6, "更换图标".into()),
                        (7, "恢复原图标".into()),
                        (
                            if Path::new(&path).is_absolute() { 8 } else { 0 },
                            if Path::new(&path).is_absolute() {
                                "查看入口文件".into()
                            } else {
                                String::new()
                            },
                        ),
                        (0, String::new()),
                        (5, "移出收纳库".into()),
                    ],
                ) {
                    1 => self.open_file(path),
                    2 => {
                        self.root.toggle_pin(&path);
                        self.changed();
                    }
                    3 => self.groups_menu(i, Some(id)),
                    4 => {
                        self.open_entry(id, i);
                    }
                    5 => self.delete(i, id),
                    8 => self.worker.reveal(&path),
                    n @ (6 | 7) => self.library_icon(i, id, n == 7),
                    _ => {}
                }
            }
            A::Todo(j) => {
                if menu(h, &[(1, "删除待办".into())]) == 1 {
                    self.change_todo(j, true);
                }
            }
            _ if i == ISLAND => match menu(
                h,
                &[
                    (1, "灵动岛设置".into()),
                    (2, "重置停靠位置".into()),
                    (3, "消息中心".into()),
                    (4, "音乐播放器".into()),
                ],
            ) {
                1 => {
                    self.island_tab = 3;
                    self.settings(2);
                }
                2 => self.reset_island_position(),
                3 => {
                    self.open_auxiliary(INBOX);
                }
                4 => self.media_action(0),
                _ => {}
            },
            _ => match menu(h, &[(1, "显示面板".into()), (2, "启格设置".into()), (3, "退出启格".into())])
            {
                1 => self.show_panel(),
                2 => self.settings(0),
                3 => self.running = false,
                _ => {}
            },
        }
    }
    pub(crate) fn reorder(&mut self, i: usize, from: Action, to: Action, p: Point) {
        if from == to {
            return;
        }
        match (i, from, to) {
            (PANEL, A::Entry(a), A::Entry(b)) if a < self.root.apps().len() && b < self.root.apps().len() => {
                if !self.query.is_empty() {
                    return;
                }
                let apps = self.root.apps();
                let promoted = self.group == 0 && apps[a].flag("IsNew");
                if self.group == 0 && promoted != apps[b].flag("IsNew") {
                    return;
                }
                // Only rearrange the visible subset. The promoted section is
                // stored oldest first but displayed newest first.
                let mut changed: Vec<_> = self
                    .view
                    .iter()
                    .copied()
                    .filter(|&j| j < apps.len() && (self.group != 0 || apps[j].flag("IsNew") == promoted))
                    .collect();
                let Some(src) = changed.iter().position(|&j| j == a) else {
                    return;
                };
                changed.remove(src);
                let Some(dest) = changed.iter().position(|&j| j == b) else {
                    return;
                };
                let after = self.hits[PANEL]
                    .iter()
                    .find(|(_, act)| *act == to)
                    .is_some_and(|(r, _)| p.x >= r.x + r.w() / 2);
                changed.insert(dest + usize::from(after), a);
                if promoted {
                    changed.reverse();
                }
                let members: HashSet<_> = changed.iter().copied().collect();
                let mut all: Vec<_> = if self.root.cfg().flag("CustomTileOrder") {
                    (0..apps.len()).collect()
                } else {
                    let mut sorted = self.root.matches("", None, 0, &self.initials);
                    let new_count = sorted.iter().take_while(|&&i| apps[i].flag("IsNew")).count();
                    sorted[..new_count].reverse();
                    sorted
                };
                let mut order = changed.into_iter();
                for id in &mut all {
                    if members.contains(id) {
                        *id = order.next().unwrap();
                    }
                }
                let mut list = std::mem::take(self.root.entries());
                *self.root.entries() = all.into_iter().map(|j| std::mem::take(&mut list[j])).collect();
                self.root.options().set("CustomTileOrder", true);
            }
            (PANEL, A::Entry(a), A::Group(g)) if a < self.root.apps().len() && g <= self.groups.len() => {
                let group = if g == 0 { String::new() } else { self.groups[g - 1].clone() };
                self.root.entries()[a].set("Category", group);
                self.root.entries()[a].set("AllOnly", g == 0);
            }
            (DOCK, A::Pin(a), A::Pin(b)) if a < self.root.pins().len() && b < self.root.pins().len() => {
                let pins = self.root.options().field("DockPins").edit();
                let v = pins.remove(a);
                pins.insert(b, v);
            }
            (BAR, _, _) => {
                if !self.bar_reorder(from, to, p) {
                    return;
                }
            }
            _ => return,
        }
        if i == BAR || i == DOCK {
            redraw(self.windows[i]);
            if self.split_bar() {
                redraw(self.windows[BAR]);
            }
            if self.backup.is_none() {
                self.persist();
            }
        } else {
            self.changed();
        }
    }
    fn turn_panel(&mut self, step: i32) {
        let (cols, rows) = self.grid();
        let max = self.view.len().div_ceil(cols).saturating_sub(rows);
        let row = self.offset / cols;
        let target = if step > 0 { (row / rows + 1) * rows } else { row.saturating_sub(1) / rows * rows };
        self.scroll(PANEL, target.min(max) as i32 - row as i32);
    }
    pub(super) fn panel_rail(&mut self, m: &Msg, p: Point) -> bool {
        if m.id == 0x201 && self.hit(PANEL, p) == A::Rail {
            let v = self.measure_tiles();
            let Some((track, _)) = self.hits[PANEL].iter().find(|(_, a)| *a == A::Rail) else {
                return false;
            };
            let (top, thumb) = panel_view::thumb(*track, &v);
            let grab = if (top..top + thumb).contains(&p.y) {
                Point { x: v.top, y: p.y }
            } else {
                Point { x: -1, y: thumb / 2 }
            };
            self.drag = Some((PANEL, A::Rail, grab));
            if !self.testing {
                unsafe {
                    SetCapture(m.hwnd);
                }
            }
        }
        let Some((PANEL, A::Rail, grab)) = self.drag else {
            return false;
        };
        if m.id == 0x215 {
            self.drag = None;
            return false;
        }
        if !matches!(m.id, 0x200..=0x202) {
            return false;
        }
        if let Some((b, _)) = self.hits[PANEL].iter().find(|(_, a)| *a == A::Rail) {
            let (cols, rows) = self.grid();
            let total = self.view.len().div_ceil(cols);
            let thumb = (b.h() * rows as i32 / total.max(1) as i32).max(18);
            let track = (b.h() - thumb).max(1);
            let limit = total.saturating_sub(rows) as i64;
            let y = p.y - grab.y - if grab.x < 0 { b.y } else { 0 };
            let delta = (limit * y as i64 + track as i64 / 2).div_euclid(track as i64);
            let top = (grab.x.max(0) as i64 + delta).clamp(0, limit);
            self.scroll(PANEL, top as i32 - (self.offset / cols) as i32);
        }
        if m.id == 0x202 {
            self.drag = None;
            if !self.testing {
                unsafe {
                    ReleaseCapture();
                }
            }
        }
        true
    }
    pub(super) fn scroll(&mut self, i: usize, direction: i32) {
        if i == PREFS && self.page != 0 {
            return;
        }
        let (cols, rows) = if i == PANEL { self.grid() } else { (1, 5) };
        let max = self.view.len().div_ceil(cols).saturating_sub(rows) * cols;
        let next = self.offset.saturating_add_signed(direction as isize * cols as isize).min(max);
        if next == self.offset {
            return;
        }
        self.offset = next;
        self.focus = self.offset;
        redraw(self.windows[i]);
    }
    pub(crate) fn key(&mut self, key: i32) -> bool {
        if visible(self.windows[WIDGETS]) && unsafe { GetForegroundWindow() } == self.windows[WIDGETS] {
            if key == 27 {
                hide(self.windows[WIDGETS]);
                return true;
            }
            return false;
        }
        if visible(self.windows[PHONE]) && unsafe { GetForegroundWindow() } == self.windows[PHONE] {
            return self.phone_key(key);
        }
        if visible(self.windows[INBOX]) && unsafe { GetForegroundWindow() } == self.windows[INBOX] {
            if key == 27 {
                hide(self.windows[INBOX]);
                return true;
            }
            return false;
        }
        let i = self.backup.is_some() as usize;
        let h = self.windows[i];
        if !visible(h) {
            return false;
        }
        if i == PREFS && self.preference_key(key) {
            return true;
        }
        if i == PREFS && self.dock_editor_key(key) {
            return true;
        }
        if i == PREFS && self.finder_key(key) {
            return true;
        }
        if self.library_key(i, key) {
            return true;
        }
        let ctrl = unsafe { GetKeyState(17) } < 0;
        if key == 116 && !ctrl && unsafe { GetKeyState(16) | GetKeyState(18) } >= 0 {
            if i == PREFS {
                self.action(i, A::Close);
            } else {
                self.settings(0);
            }
            return true;
        }
        if i == PANEL {
            return self.panel_key(
                key,
                (ctrl as i32) * 2
                    + 4 * i32::from(unsafe { GetKeyState(16) } < 0)
                    + i32::from(unsafe { GetKeyState(18) } < 0),
            );
        }
        if key == 27 {
            let a = if self.prompt != A::None {
                A::Cancel
            } else if !self.query.is_empty() {
                A::Clear
            } else {
                A::Close
            };
            self.action(i, a);
            return true;
        }
        if i == PREFS {
            if key == 13 && self.prompt != A::None {
                self.submit();
                return true;
            }
            if key == 70 && self.page == 0 && unsafe { GetKeyState(17) } < 0 {
                unsafe {
                    SetFocus(self.controls[2]);
                }
                return true;
            }
            return false;
        }
        false
    }
    // Launcher.DispatchKey dispatches the original PanelEngine command IDs.
    pub(super) fn panel_key(&mut self, key: i32, mods: i32) -> bool {
        let dragging = matches!(self.drag, Some((PANEL, _, _)));
        let ime = self.composing || key == 229;
        if !dragging && !ime && mods == 0 && matches!(key, 35 | 36)
            && (self.browsing || !self.searching) && !self.view.is_empty()
        {
            let v = self.measure_tiles();
            self.focus = if key == 36 { 0 } else { self.view.len() - 1 };
            self.offset = if key == 36 { 0 } else { (v.last * v.columns) as usize };
            redraw(self.windows[PANEL]);
            return true;
        }
        let flags = if self.browsing { 1 } else { 2 }
            | 16 * i32::from(!self.query.is_empty())
            | 32 * i32::from(self.searching)
            | 64 * i32::from(self.letter != 0)
            | 128 * i32::from(self.view.is_empty())
            | 512 * i32::from(dragging)
            | 1024 * i32::from(ime);
        let command = crate::panel::qige_key(key, mods, flags);
        let h = self.windows[PANEL];
        let (cols, rows) = self.grid();
        let step = match command {
            0 => {
                let starts = ime
                    || (mods == 2 && key == 86)
                    || (mods == 4 && key == 45)
                    || (mods & !4 == 0 && matches!(key,32|48..=57|65..=90|96..=111|186..=226));
                if starts && (!self.searching || self.browsing) {
                    self.set_search_visible(true);
                    self.search_focus();
                }
                return false;
            }
            2 => {
                self.drag = None;
                if !self.testing {
                    unsafe {
                        ReleaseCapture();
                    }
                }
                return true;
            }
            3 => {
                self.settings(0);
                return true;
            }
            4..=6 => {
                self.search_focus();
                return false;
            }
            7 => {
                self.letter = 0;
                self.filter();
                self.leave_query_editor();
                return true;
            }
            8 => {
                self.reset_search();
                return true;
            }
            9 => {
                self.hide_panel();
                return true;
            }
            10 => {
                self.action(PANEL, A::Add);
                return true;
            }
            11 => {
                if self.searching {
                    self.reset_search()
                } else {
                    self.action(PANEL, A::Find);
                }
                return true;
            }
            12 => {
                if let Some(&id) = self.view.get(self.focus) {
                    self.action(PANEL, A::Entry(id));
                }
                return true;
            }
            13 => {
                if self.leave_query_editor() {
                    return true;
                }
                if self.view.is_empty() {
                    return false;
                }
                if key == 40 {
                    cols as i32
                } else {
                    -(cols as i32)
                }
            }
            14 | 15 => {
                self.turn_panel(if command == 14 { 1 } else { -1 });
                return true;
            }
            16 => -1,
            17 => 1,
            18 => -(cols as i32),
            19 => cols as i32,
            _ => return true,
        };
        self.focus = self.focus.saturating_add_signed(step as isize).min(self.view.len().saturating_sub(1));
        if self.focus < self.offset {
            self.offset = self.focus / cols * cols;
        }
        if self.focus >= self.offset + cols * rows {
            self.offset = (self.focus / cols + 1 - rows) * cols;
        }
        redraw(h);
        true
    }
}
