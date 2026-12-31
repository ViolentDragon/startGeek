// Main.xaml TileMenu and Launcher.PopulateGroupMenu. A search hit can
// be collected, grouped or pinned before it has a library row.
const OPEN: u32 = 1;
const PIN: u32 = 2;
const EDIT_OR_ADD: u32 = 3;
const REVEAL: u32 = 4;
const OPTIONS: u32 = 5;
const GROUP: u32 = 16;

fn tile_menu(groups: &[String], row: &Value, saved: bool, pinned: bool) -> H {
    let main = unsafe { CreatePopupMenu() };
    if main == 0 {
        return 0;
    }
    let sub = unsafe { CreatePopupMenu() };
    if sub == 0 {
        unsafe {
            DestroyMenu(main);
        }
        return 0;
    }
    let append = |m, flags, id, label: &str| unsafe {
        AppendMenuW(m, flags, id, wide(&label.replace('&', "&&")).as_ptr()) != 0
    };
    for (i, key) in groups.iter().enumerate() {
        let current = saved && !row.flag("AllOnly") && crate::data::same_group(row.text("Category"), key);
        append(sub, if current { 0x9 } else { 0 }, GROUP as usize + i, name(key));
    }
    if groups.is_empty() {
        append(sub, 1, 0, "可在设置中新增分组");
    }
    append(main, 0, OPEN as usize, "打开软件");
    if !append(main, 0x10, sub as usize, "加入分组") {
        unsafe {
            DestroyMenu(sub);
            DestroyMenu(main);
        }
        return 0;
    }
    append(main, 0, PIN as usize, if pinned { "从 Dock 取消固定" } else { "固定到 Dock" });
    append(main, 0, EDIT_OR_ADD as usize, if saved { "编辑软件" } else { "收纳此软件" });
    append(main, 0x800, 0, "");
    append(
        main,
        if Path::new(row.text("Target")).is_absolute() { 0 } else { 1 },
        REVEAL as usize,
        "查看入口文件",
    );
    append(main, 0x800, 0, "");
    append(main, 0, OPTIONS as usize, "设置\tF5");
    main
}
fn collect_tile(root: &mut Value, mut item: Value, group: Option<&str>) -> bool {
    if let Some(key) = group {
        item.set("Category", key);
    }
    item.set("KeepOnPanel", true);
    item.set("AllOnly", group.is_none() && item.text("Category").is_empty());
    root.add(vec![item]) != 0
}
fn pin_tile(root: &mut Value, row: &Value, saved: bool, pinned: bool) {
    let path = row.text("Target");
    if path.is_empty() || path.contains('\0') {
        return;
    }
    if !pinned {
        if !saved {
            collect_tile(root, row.clone(), None);
        }
        root.options().set("HideDock", false);
    }
    root.toggle_pin(path);
}
impl App {
    pub(super) fn collect_result(&mut self, id: usize, group: Option<&str>) {
        let Some(row) = id.checked_sub(self.root.apps().len()).and_then(|j| self.index.items.get(j)).cloned()
        else {
            return;
        };
        if collect_tile(&mut self.root, row, group) {
            self.changed();
        }
    }
    pub(super) fn tile_context(&mut self, id: usize) {
        if self.testing {
            return;
        }
        let saved = id < self.root.apps().len();
        let Some(item) = self
            .root
            .apps()
            .get(id)
            .or_else(|| self.index.items.get(id.checked_sub(self.root.apps().len())?))
        else {
            return;
        };
        let path = item.text("Target").to_owned();
        let pinned = self.pin(&path);
        let handle = tile_menu(&self.groups, item, saved, pinned);
        if handle == 0 {
            return;
        }
        let p = cursor();
        let choice = unsafe { TrackPopupMenuEx(handle, 0x182, p.x, p.y, self.windows[PANEL], 0) } as u32;
        unsafe {
            DestroyMenu(handle);
        }
        match choice {
            OPEN => self.open_file(path),
            PIN => {
                let row = item.clone();
                pin_tile(&mut self.root, &row, saved, pinned);
                if saved || pinned {
                    self.layout();
                    if self.backup.is_none() {
                        self.persist();
                    }
                    redraw(self.windows[DOCK]);
                    redraw(self.windows[BAR]);
                } else {
                    self.changed();
                }
            }
            EDIT_OR_ADD if saved => {
                self.open_entry(id, PANEL);
            }
            EDIT_OR_ADD => self.collect_result(id, None),
            REVEAL if Path::new(&path).is_absolute() => self.worker.reveal(&path),
            OPTIONS => self.settings(0),
            n if n >= GROUP => {
                let Some(group) = self.groups.get((n - GROUP) as usize).cloned() else {
                    return;
                };
                if saved {
                    let item = &mut self.root.entries()[id];
                    item.set("Category", group);
                    item.set("AllOnly", false);
                    self.changed();
                } else {
                    self.collect_result(id, Some(&group));
                }
            }
            _ => {}
        }
    }
}
#[cfg(native_test)]
pub(super) fn tile_menu_check() {
    let mut root = Value::Nil;
    let row = Value::app("工具", r"X:\Qige-Test\Tool.exe", "");
    root.options().set("HideDock", true);
    for groups in [vec![], vec!["工具".to_string(), "A&B".to_string()]] {
        let m = tile_menu(&groups, &row, false, false);
        assert_ne!(m, 0);
        unsafe {
            DestroyMenu(m);
        }
    }
    pin_tile(&mut root, &row, false, false);
    assert_eq!(root.pins().len(), 1);
    assert!(!root.cfg().flag("HideDock"));
    assert!(root.apps()[0].flag("KeepOnPanel") && root.apps()[0].flag("IsNew"));
    pin_tile(&mut root, &row, true, true);
    assert!(root.pins().is_empty());
    assert!(!collect_tile(&mut root, row, None));
    assert_eq!(root.apps().len(), 1);
    let another = Value::app("新软件", r"X:\Qige-Test\Another.exe", "");
    assert!(collect_tile(&mut root, another, Some("工具")));
    assert_eq!(root.apps()[1].text("Category"), "工具");
    assert!(!root.apps()[1].flag("AllOnly"));
}
