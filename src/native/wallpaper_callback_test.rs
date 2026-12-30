//! In-memory implementations of the WebView2 download event and operation.
//! Exercise the production COM callbacks, file checks and WIC staging only.
//! No WebView, navigation, login, quota usage or setting a desktop wallpaper.
use super::*;

extern "system" {
    fn CoTaskMemAlloc(size: usize) -> H;
}

#[repr(C)]
struct Transfer {
    table: *const H,
    refs: Cell<u32>,
    url: Cell<&'static str>,
    total: Cell<i64>,
    received: Cell<i64>,
    status: Cell<i32>,
    path: RefCell<String>,
    observer: RefCell<Option<Com>>,
    cancels: Cell<usize>,
    fail_path: Cell<bool>,
}
#[repr(C)]
struct Starting {
    table: *const H,
    op: H,
    handled: Cell<bool>,
    cancel: Cell<bool>,
}
unsafe fn op<'a>(p: H) -> &'a Transfer {
    &*(p as *const Transfer)
}
unsafe fn event<'a>(p: H) -> &'a Starting {
    &*(p as *const Starting)
}
unsafe extern "system" fn add_ref(p: H) -> u32 {
    let v = op(p);
    v.refs.set(v.refs.get() + 1);
    v.refs.get()
}
unsafe extern "system" fn release_ref(p: H) -> u32 {
    let v = op(p);
    v.refs.set(v.refs.get() - 1);
    v.refs.get()
}
unsafe extern "system" fn observe(p: H, handler: H, token: &mut i64) -> i32 {
    op(p).observer.replace(Some(Com::retain(handler)));
    *token = 1;
    0
}
unsafe fn copy_string(s: &str, out: &mut H) -> i32 {
    let units = wide(s);
    *out = CoTaskMemAlloc(units.len() * 2);
    if *out == 0 {
        return -1;
    }
    std::ptr::copy_nonoverlapping(units.as_ptr(), *out as *mut u16, units.len());
    0
}
unsafe extern "system" fn uri(p: H, out: &mut H) -> i32 {
    copy_string(op(p).url.get(), out)
}
unsafe extern "system" fn result_path(p: H, out: &mut H) -> i32 {
    copy_string(&op(p).path.borrow(), out)
}
unsafe extern "system" fn total(p: H, out: &mut i64) -> i32 {
    *out = op(p).total.get();
    0
}
unsafe extern "system" fn bytes(p: H, out: &mut i64) -> i32 {
    *out = op(p).received.get();
    0
}
unsafe extern "system" fn status(p: H, out: &mut i32) -> i32 {
    *out = op(p).status.get();
    0
}
unsafe extern "system" fn abort(p: H) -> i32 {
    let t = op(p);
    t.cancels.set(t.cancels.get() + 1);
    t.status.set(1);
    0
}
unsafe extern "system" fn operation(p: H, out: &mut H) -> i32 {
    *out = event(p).op;
    add_ref(*out);
    0
}
unsafe extern "system" fn deny(p: H, value: i32) -> i32 {
    event(p).cancel.set(value != 0);
    0
}
unsafe extern "system" fn handled(p: H, value: i32) -> i32 {
    event(p).handled.set(value != 0);
    0
}
unsafe extern "system" fn path(p: H, value: *const u16) -> i32 {
    let v = op(event(p).op);
    if v.fail_path.get() {
        return -1;
    }
    let Some(s) = text(value as H) else { return -1 };
    v.path.replace(s);
    0
}
pub(super) fn run(base: &Path) {
    let root = base.canonicalize().unwrap().join(format!("hao-callback-{}", random()));
    fs::create_dir(&root).unwrap();
    let seed = root.join("synthetic.png");
    image::synthetic_png(&seed);
    let png = fs::read(&seed).unwrap();
    fs::remove_file(seed).unwrap();
    let size = png.len() as i64;
    let mut ot = [0isize; 19];
    ot[1] = add_ref as H;
    ot[2] = release_ref as H;
    ot[3] = observe as H;
    ot[9] = uri as H;
    ot[12] = total as H;
    ot[13] = bytes as H;
    ot[15] = result_path as H;
    ot[16] = status as H;
    ot[18] = abort as H;
    let mut et = [0isize; 10];
    et[3] = operation as H;
    et[5] = deny as H;
    et[7] = path as H;
    et[9] = handled as H;
    let valid = "https://cdn.haowallpaper.com/fixture.png";
    for scenario in [
        "ok",
        "invalid",
        "interrupted",
        "cancel",
        "oversized",
        "bad-path",
        "untrusted",
        "oversized-total",
        "early",
        "cancel-staging",
    ] {
        let file = Temp(root.join(format!("{scenario}.tmp")));
        let transfer = Transfer {
            table: ot.as_ptr(),
            refs: Cell::new(1),
            url: Cell::new(valid),
            total: Cell::new(size),
            received: Cell::new(0),
            status: Cell::new(0),
            path: RefCell::default(),
            observer: RefCell::default(),
            cancels: Cell::new(0),
            fail_path: Cell::new(false),
        };
        let op = std::ptr::addr_of!(transfer) as H;
        let args = Starting { table: et.as_ptr(), op, handled: Cell::new(false), cancel: Cell::new(false) };
        let arg = std::ptr::addr_of!(args) as H;
        let state = Rc::new(State::default());
        let cancel = AtomicBool::new(false);
        state.started.set(scenario != "early");
        let cb = download_handler(state.clone(), wide(file.0.to_str().unwrap()));
        let fire = || assert_eq!(method!(cb.0,3,H=>0,H=>arg), 0);
        match scenario {
            "bad-path" => transfer.fail_path.set(true),
            "untrusted" => transfer.url.set("https://example.invalid/file.png"),
            "oversized-total" => transfer.total.set(LIMIT as i64 + 1),
            _ => {}
        }
        assert_eq!(progress(&state, &file.0, &cancel), Ok(Progress::Waiting));
        fire();
        assert!(args.handled.get(), "{scenario}");
        if matches!(scenario, "untrusted" | "bad-path" | "oversized-total" | "early") {
            assert!(args.cancel.get() && state.failed.get() && !file.0.exists());
            assert_eq!(progress(&state, &file.0, &cancel), Err(MISS));
            assert_eq!(transfer.refs.get(), 1);
            continue;
        }
        assert!(!args.cancel.get() && !state.failed.get());
        assert_eq!(transfer.refs.get(), 2);
        let destination = PathBuf::from(transfer.path.borrow().as_str());
        assert_eq!(destination, file.0);
        assert_eq!(progress(&state, &file.0, &cancel), Ok(Progress::Receiving));
        let update = |n| {
            transfer.received.set(n);
            let handler = transfer.observer.borrow();
            assert_eq!(method!(handler.as_ref().unwrap().0,3,H=>op,H=>0), 0);
        };
        // Only the in-memory browser substitute writes to the approved path.
        if scenario == "invalid" {
            fs::write(&destination, vec![0u8; size as usize]).unwrap();
        } else {
            fs::write(&destination, &png).unwrap();
        }
        update(size);
        match scenario {
            "cancel" => {
                cancel.store(true, Ordering::Release);
                assert_eq!(progress(&state, &file.0, &cancel), Err(STOP));
            }
            "interrupted" => {
                transfer.status.set(1);
                assert_eq!(progress(&state, &file.0, &cancel), Err(MISS));
            }
            "oversized" => {
                update(LIMIT as i64 + 1);
                update(LIMIT as i64 + 2);
                assert_eq!(transfer.cancels.get(), 1);
                assert_eq!(progress(&state, &file.0, &cancel), Err(MISS));
            }
            _ => {
                // A second request may not replace the primary operation.
                fire();
                assert!(args.cancel.get() && !state.failed.get());
                transfer.status.set(2);
                for length in [size, 0, -1] {
                    transfer.total.set(length);
                    assert_eq!(progress(&state, &file.0, &cancel), Ok(Progress::Complete));
                }
                transfer.total.set(size + 1);
                assert_eq!(progress(&state, &file.0, &cancel), Err(INVALID));
                transfer.total.set(-1);
                transfer.received.set(size - 1);
                assert_eq!(progress(&state, &file.0, &cancel), Err(INVALID));
                transfer.received.set(size);
                transfer.url.set("https://example.invalid/redirect");
                assert_eq!(progress(&state, &file.0, &cancel), Err(MISS));
                transfer.url.set(valid);
                assert_eq!(progress(&state, &root.join("different.tmp"), &cancel), Err(WRITE));
                assert_eq!(progress(&state, &file.0, &cancel), Ok(Progress::Complete));
                let staged = prepare(&root, &file.0, (2, 1), &cancel, || {
                    if scenario == "cancel-staging" {
                        cancel.store(true, Ordering::Release)
                    }
                    (1, 1)
                });
                match scenario {
                    "invalid" => assert_eq!(staged, Err(INVALID)),
                    "cancel-staging" => assert_eq!(staged, Err(STOP)),
                    _ => assert_eq!(fs::read(staged.unwrap()).unwrap(), png),
                }
            }
        }
        let stop = matches!(scenario, "cancel" | "interrupted" | "oversized");
        finish(&state, stop);
        update(LIMIT as i64 + 1);
        assert_eq!(transfer.refs.get(), 1);
        assert_eq!(transfer.cancels.get(), usize::from(stop));
        assert!(!state.started.get() && state.operation.borrow().is_none());
    }
    let good = root.join("A").join("desktop.png");
    assert_eq!(fs::read(&good).unwrap(), png);
    assert!(!root.join("B").join("desktop.png").exists());
    fs::remove_file(good).unwrap();
    for slot in ["A", "B"] {
        fs::remove_dir(root.join(slot)).unwrap();
    }
    fs::remove_dir(root).unwrap();
}
