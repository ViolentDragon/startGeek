//! Pure fixture data. The app test harness owns the private desktop and draft.
//! No file chooser, shell operation, message box or settings save is involved.
use super::*;
use crate::app::check::capture;

impl App {
    fn check_list_rail(&mut self) {
        self.paint(PREFS);
        let groups = self.editor.groups;
        let count = if groups { self.groups.len() } else { self.view.len() };
        let max = count - ROWS;
        let offset = |app: &App| if groups { app.editor.scroll } else { app.offset };
        assert_eq!(offset(self), 0);
        let rail = self.hits[PREFS].iter().find(|(_, a)| *a == A::Rail).unwrap().0;
        assert_eq!(rail, rail_geometry(groups, 0, count).unwrap().0);
        if groups {
            assert!(self.hits[PREFS]
                .iter()
                .filter(|(_, a)| matches!(a, A::Library(n) if *n >= ITEM))
                .all(|(b, _)| b.right <= rail.x));
        } else {
            assert!(rail.right <= 897);
        }
        let send = |app: &mut App, id, y| {
            let x = scale(rail.x + rail.w() / 2, app.dpi);
            let y = scale(y, app.dpi);
            let l = ((y as H) << 16) | x as H;
            app.dispatch(Msg { hwnd: app.windows[PREFS], id, l, ..Msg::default() });
        };
        send(self, 0x201, rail.bottom - 5);
        send(self, 0x202, rail.bottom - 5);
        assert_eq!(offset(self), max.min(ROWS));
        send(self, 0x201, rail.y + 5);
        send(self, 0x202, rail.y + 5);
        assert_eq!(offset(self), 0);
        send(self, 0x201, rail.y + 7);
        assert!(matches!(self.drag, Some((PREFS, A::Rail, _))));
        send(self, 0x200, rail.bottom + 20);
        assert_eq!(offset(self), max);
        send(self, 0x215, 0);
        assert!(self.drag.is_none());
        send(self, 0x200, rail.y);
        assert_eq!(offset(self), max);
        send(self, 0x201, rail.bottom - 7);
        send(self, 0x202, rail.y - 20);
        assert!(self.drag.is_none());
        assert_eq!(offset(self), 0);
        send(self, 0x201, rail.y + 5);
        assert!(self.library_key(PREFS, 27));
        assert!(self.drag.is_none());
        for (key, target) in [(35, count - 1), (33, count - 1 - ROWS), (36, 0), (34, ROWS), (36, 0)] {
            assert!(self.library_key(PREFS, key));
            if groups {
                assert_eq!(self.editor.group, target);
            } else {
                assert_eq!(self.selected, Some(self.view[target]));
            }
            assert!((offset(self)..offset(self) + ROWS).contains(&target));
            assert_eq!(offset(self), if matches!(key, 34 | 35) { max } else { 0 });
        }
    }
    pub(crate) fn library_editor_check(&mut self, base: &Path) {
        assert!(self.testing && self.backup.is_some());
        icons::check(base);
        let original = self.root.clone();
        let (page, query, group, letter, status) =
            (self.page, self.query.clone(), self.group, self.letter, self.status.clone());
        self.settings(0);
        self.root = Value::Nil;
        self.root.set("Settings", original.cfg().clone());
        self.root.options().set("CustomTileOrder", true);
        self.root.options().set("DockPins", Value::list(Vec::new()));
        self.root.options().set("DisplayCategory", "OFFICE");
        assert!(same_group("项目 Alpha", "项目 ALPHA") && same_group("École", "école"));
        let names = ["终端", "代码编辑器", "浏览器", "文件管理", "项目笔记", "画板", "相机", "音乐播放器"];
        for (i, label) in names.iter().enumerate() {
            let mut item =
                Value::app(label, &format!("pid:fixture-{i}"), if i < 3 { "Office" } else { "工具" });
            item.set("IconPng", Value::Image(Arc::from(icons::preset(i).unwrap())));
            self.root.entries().push(item);
        }
        self.root.entries()[2].set("AllOnly", true);
        self.order_groups(&[
            "Office".into(),
            "工具".into(),
            "备用".into(),
            "开发".into(),
            "设计".into(),
            "娱乐".into(),
        ]);
        self.query.clear();
        self.group = 0;
        self.letter = 0;
        self.rebuild();
        // No result pump between scrolls: stale rows must lose their pending
        // tickets, while images shared by a desktop surface remain live.
        self.worker.clear_images();
        let shared = Arc::from(icons::preset(0).unwrap());
        self.worker.image("pid:shared", &shared);
        for offset in [0, 1, 3, 2, 0] {
            self.offset = offset;
            self.paint(PREFS);
            assert_eq!(self.worker.cached().2, ROWS + 1);
        }
        self.library_action(MANAGE);
        self.paint(PREFS);
        assert_eq!(self.worker.cached().2, 1);
        assert_eq!(Arc::weak_count(&shared), 1);
        self.library_action(BACK);
        self.paint(PREFS);
        assert!(self.hits[PREFS].iter().any(|(_, a)| *a == A::Library(MANAGE)));
        self.check_list_rail();
        self.library_action(MANAGE);
        self.check_list_rail();
        self.library_action(BACK);
        self.group = 3;
        self.filter();
        assert!(self.view.is_empty());
        capture(self, base, PREFS, "library-empty-group");
        let clear = Point { x: 583, y: 493 };
        assert_eq!(self.hit(PREFS, clear), A::Clear);
        assert!(!self.hits[PREFS].iter().any(|(_, a)| *a == A::Rail));
        self.action(PREFS, A::Clear);
        assert_eq!(self.view.len(), names.len());
        self.query = "不存在的软件".into();
        set_text(self.controls[2], &self.query);
        self.filter();
        capture(self, base, PREFS, "library-empty-search");
        assert!(self.view.is_empty());
        assert_eq!(self.hit(PREFS, clear), A::Clear);
        self.action(PREFS, A::Clear);
        assert!(self.query.is_empty() && title(self.controls[2]).is_empty());
        assert_eq!(self.view.len(), names.len());
        let previous = self.root.clone();
        self.library_select(1);
        self.action(PREFS, A::EditSoftware);
        assert_eq!(self.prompt, A::EditSoftware);
        let fields = self.entry_fields();
        assert!(visible(self.windows[ENTRY]));
        assert_eq!(title(self.controls[2]), self.query);
        assert_eq!(title(fields[0]), "代码编辑器");
        assert_eq!(title(fields[1]), "Office");
        capture(self, base, ENTRY, "entry-edit");
        self.action(ENTRY, A::DefaultGroup);
        capture(self, base, ENTRY, "entry-groups");
        assert!(self.hits[ENTRY].iter().any(|(_, a)| *a == A::Group(0)));
        self.action(ENTRY, A::Group(0));
        assert_eq!(title(fields[1]), *self.groups.iter().find(|g| !g.is_empty()).unwrap());
        self.action(ENTRY, A::Library(RESTORE));
        set_text(fields[1], "仅测试");
        self.action(ENTRY, A::Cancel);
        assert_eq!(previous, self.root);
        assert_eq!(self.windows[ENTRY], 0);
        assert_eq!(title(self.controls[2]), self.query);
        self.action(PREFS, A::EditSoftware);
        let fields = self.entry_fields();
        set_text(fields[0], "  ");
        self.action(ENTRY, A::Submit);
        assert_eq!(self.prompt, A::EditSoftware);
        set_text(fields[0], "  脚本  ");
        set_text(fields[1], &"测".repeat(41));
        self.action(ENTRY, A::Submit);
        assert_eq!(self.prompt, A::EditSoftware);
        set_text(fields[1], " 开发 ");
        self.action(ENTRY, A::Library(PRESET + 4));
        self.action(ENTRY, A::Submit);
        assert_eq!(self.prompt, A::None);
        let item = &self.root.apps()[1];
        assert_eq!(item.text("Category"), "开发");
        assert_eq!(item.text("Name"), "脚本");
        assert_eq!(item.get("IconPng"), &Value::Image(Arc::from(icons::preset(4).unwrap())));
        self.root = previous;
        self.rebuild();
        self.library_select(1);
        self.select_with(4, false, true);
        assert_eq!(self.chosen_ids(), vec![1, 2, 3, 4]);
        self.library_action(ITEM + 2);
        assert_eq!(self.chosen_ids(), vec![1, 3, 4]);
        self.select_with(6, true, true);
        assert_eq!(self.chosen_ids(), vec![1, 2, 3, 4, 5, 6]);
        self.library_action(CLEAR);
        self.library_select(1);
        self.library_action(ITEM + 3);
        self.library_action(PIN);
        self.library_action(PIN);
        assert_eq!(self.root.pins().len(), 2);
        capture(self, base, PREFS, "library-multi");
        self.library_action(UNPIN);
        assert!(self.root.pins().is_empty());
        assert!(self.library_submit(MOVE_NEW, "协作"));
        self.changed();
        assert_eq!(self.chosen_ids(), vec![1, 3]);
        assert_eq!(self.root.apps()[1].text("Category"), "协作");
        assert_eq!(self.root.apps()[3].text("Category"), "协作");
        self.group = 1;
        self.filter();
        self.library_action(ALL);
        assert_eq!(self.chosen_ids(), vec![0]);
        self.library_action(MANAGE);
        assert!(!self.library_submit(RENAME, "未分类"));
        assert!(!self.library_submit(RENAME, "全部收纳"));
        assert!(!self.library_submit(RENAME, "工具"));
        assert!(!self.library_submit(CREATE, "office"));
        assert!(!self.library_submit(CREATE, &"a".repeat(41)));
        assert!(self.library_submit(RENAME, "常用"));
        self.changed();
        assert_eq!(self.root.apps()[0].text("Category"), "常用");
        assert_eq!(self.root.apps()[2].text("Category"), "Office");
        assert_eq!(self.root.cfg().text("DisplayCategory"), "常用");
        let counts = self.group_counts.clone();
        assert_ne!(counts[0], counts[1]);
        let current = self.view.as_ptr();
        self.library_action(DOWN);
        assert_eq!(self.group, 2);
        assert_eq!(self.groups[1], "常用");
        assert_eq!(self.view.as_ptr(), current);
        assert_eq!(self.group_counts[1], counts[0]);
        assert_eq!(self.group_counts, self.root.groups_with_counts().1);
        assert_eq!(self.root.get("CategoryOrder").array()[1].string(), "常用");
        self.library_action(UP);
        assert_eq!(self.group, 1);
        assert_eq!(self.group_counts, counts);
        self.library_scroll(99);
        assert_eq!(self.editor.scroll, self.groups.len() - ROWS);
        self.library_scroll(-99);
        assert_eq!(self.editor.scroll, 0);
        capture(self, base, PREFS, "library-groups");
        assert!(self.edit_group(None));
        self.changed();
        assert_eq!(self.root.apps().len(), 8);
        assert_eq!(self.root.apps()[0].text("Category"), "");
        assert!(matches!(self.root.cfg().get("DisplayCategory"), Value::Nil));
        assert!(self.groups.iter().any(String::is_empty));
        self.editor.group = self.groups.iter().position(String::is_empty).unwrap();
        assert!(!self.edit_group(None));
        self.library_action(BACK);
        self.library_select(3);
        self.library_action(ICON);
        capture(self, base, PREFS, "library-palette");
        assert_eq!(self.editor.previews.len(), icons::COUNT);
        let expected = icons::preset(11).unwrap();
        self.library_action(PRESET + 11);
        assert!(matches!(self.root.apps()[3].get("IconPng"),Value::Image(v) if v.as_ref()==expected));
        assert!(self.editor.previews.is_empty());
        self.library_icon(PREFS, 3, true);
        assert!(matches!(self.root.apps()[3].get("IconPng"), Value::Nil));
        // A late decoder result must never overwrite a different record.
        for (target, data) in [("pid:other", Some(expected.clone())), ("pid:fixture-3", None)] {
            self.editor.pending =
                Some(Pending { item: 3, target: target.into(), worker: thread::spawn(move || data) });
            let deadline = std::time::Instant::now() + std::time::Duration::from_secs(2);
            while self.library_busy() && std::time::Instant::now() < deadline {
                self.library_tick();
                thread::yield_now();
            }
            assert!(!self.library_busy());
            assert!(matches!(self.root.apps()[3].get("IconPng"), Value::Nil));
        }
        self.editor.pending = Some(Pending {
            item: 3,
            target: "pid:fixture-3".into(),
            worker: thread::spawn(move || Some(expected)),
        });
        self.library_action(BACK);
        self.library_tick();
        assert!(!self.library_busy());
        assert!(matches!(self.root.apps()[3].get("IconPng"), Value::Nil));
        self.library_action(ALL);
        assert_eq!(self.chosen_len(), 8);
        assert!(self.library_key(PREFS, 27));
        assert_eq!(self.chosen_len(), 0);
        self.library_select(0);
        self.library_action(ITEM + 1);
        self.library_action(PIN);
        self.remove_selected(&mut [1, 0]);
        assert!(self.root.pins().is_empty());
        assert_eq!(self.root.apps().len(), 6);
        assert_eq!(self.root.apps()[0].text("Target"), "pid:fixture-2");
        self.library_action(ALL);
        assert!(self.move_selected(None));
        self.changed();
        assert!(self.root.apps().iter().all(|v| v.flag("AllOnly")));
        self.library_action(ALL);
        assert!(self.move_selected(Some("")));
        self.changed();
        assert!(self.root.apps().iter().all(|v| !v.flag("AllOnly")));
        self.root.remove_key("CategoryOrder");
        self.root.entries()[0].set("Category", "临时组");
        self.rebuild();
        self.group = self.groups.iter().position(|g| g == "临时组").unwrap() + 1;
        self.filter();
        self.library_action(ALL);
        assert!(self.move_selected(Some("")));
        self.changed();
        assert_eq!(self.groups[self.group - 1], "临时组");
        assert!(self.view.is_empty() && self.selected.is_none());
        self.worker.clear_images();
        self.root = original;
        self.query = query;
        self.group = group;
        self.letter = letter;
        self.status = status;
        self.rebuild();
        self.settings(page);
        self.layout();
    }
}
