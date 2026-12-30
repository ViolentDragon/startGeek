//! Recovery for the standalone executable. Never replay a stored HWND or
//! monitor rectangle without first matching it against the live Explorer.
use super::*;
use crate::data::{parse, Value};
use std::io::ErrorKind::{InvalidData, WouldBlock};
use std::path::Path;

pub(crate) fn trusted_parent() -> bool {
    extern "system" {
        fn GetNamedPipeServerProcessId(pipe: usize, pid: &mut u32) -> i32;
        fn OpenProcess(access: u32, inherit: i32, pid: u32) -> usize;
        fn QueryFullProcessImageNameW(process: usize, flags: u32, buf: *mut u16, len: &mut u32) -> i32;
    }
    let Ok(exe) = std::env::current_exe() else {
        return false;
    };
    unsafe {
        let mut pid = 0;
        if GetNamedPipeServerProcessId(GetStdHandle(-11), &mut pid) == 0 || pid == 0 {
            return false;
        }
        let handle = OpenProcess(0x1000, 0, pid);
        if handle == 0 {
            return false;
        }
        let mut path = [0u16; 32768];
        let mut len = path.len() as u32;
        let ok = QueryFullProcessImageNameW(handle, 0, path.as_mut_ptr(), &mut len) != 0;
        CloseHandle(handle);
        ok && exe
            .to_str()
            .is_some_and(|p| p.eq_ignore_ascii_case(&String::from_utf16_lossy(&path[..len as usize])))
    }
}
#[cfg(native_test)]
pub(crate) fn pipe_fixture() -> i32 {
    // No window creation or shell APIs in the subprocess used by these tests.
    let mut line = String::new();
    if io::stdin().read_line(&mut line).is_err() || line.trim_end() != "hide" {
        return 1;
    }
    if std::env::args_os().nth(2).is_some() {
        return 0;
    }
    if io::stdout().write_all(b"ready\r\n").is_err() || io::stdout().flush().is_err() {
        return 1;
    }
    if matches!(io::stdin().read_line(&mut line), Ok(0)) {
        0
    } else {
        1
    }
}

pub(super) fn new_temp(path: &Path) -> io::Result<File> {
    // There is just one writer per login session. Discard a partial record
    // from a crashed writer without following links or truncating its target.
    if let Err(e) = fs::remove_file(path) {
        if e.kind() != io::ErrorKind::NotFound {
            return Err(e);
        }
    }
    File::create_new(path)
}
fn number<T: TryFrom<i64>>(value: &Value, name: &str) -> io::Result<T> {
    let Value::Int(n) = value.get(name) else { return Err(InvalidData.into()) };
    T::try_from(*n).map_err(|_| InvalidData.into())
}
fn flag(value: &Value, name: &str) -> io::Result<bool> {
    let Value::Flag(b) = value.get(name) else { return Err(InvalidData.into()) };
    Ok(*b)
}
fn list<'a>(value: &'a Value, name: &str) -> io::Result<&'a [Value]> {
    match value.get(name) {
        Value::Array(a) if a.len() <= 256 => Ok(a),
        _ => Err(InvalidData.into()),
    }
}
fn recover(mask: &mut Mask) -> io::Result<()> {
    use std::io::Read;
    let mut bytes = Vec::new();
    File::open(&mask.path)?.take(262145).read_to_end(&mut bytes)?;
    if bytes.len() > 262144 || mask.bars.is_empty() {
        return Err(InvalidData.into());
    }
    let record = parse(&bytes)?;
    if flag(&record, "UndoAutoHide")? {
        return Err(InvalidData.into());
    }
    let mut restore = Mask {
        path: mask.path.clone(),
        bars: mask.bars.clone(),
        restore_auto_hide: flag(&record, "RestoreAutoHide")?,
        ..Mask::default()
    };
    for entry in list(&record, "Windows")? {
        let v = entry.get("Value");
        let saved = Saved {
            handle: number(entry, "Key")?,
            pid: number(v, "Process")?,
            tid: number(v, "Thread")?,
            layered: flag(v, "WasLayered")?,
            key: number(v, "Key")?,
            alpha: number(v, "Opacity")?,
            flags: number(v, "Flags")?,
        };
        if saved.flags & !3 != 0
            || saved.layered && (saved.flags == 0 || saved.flags & ALPHA != 0 && saved.alpha == 0)
            || restore.saved.iter().any(|s| s.handle == saved.handle)
        {
            return Err(InvalidData.into());
        }
        if mask.bars.contains(&saved.handle) && saved.owns() {
            restore.saved.push(saved);
        }
    }
    for entry in list(&record, "WorkAreas")? {
        let monitor = number(entry, "Handle")?;
        let screen = [
            number(entry, "Left")?,
            number(entry, "Top")?,
            number(entry, "Right")?,
            number(entry, "Bottom")?,
        ];
        let edge: usize = number(entry, "Edge")?;
        let before: i32 = number(entry, "Before")?;
        if edge > 3 || !valid(screen) || restore.areas.iter().any(|a| a.monitor == monitor) {
            return Err(InvalidData.into());
        }
        for &window in &mask.bars {
            let Some((m, bar)) = locate(window) else {
                continue;
            };
            if m != monitor {
                continue;
            }
            let Some((current, mut work)) = display(m) else {
                continue;
            };
            if current != screen || work[edge] != screen[edge] {
                continue;
            }
            work[edge] = before;
            // A changed resolution, moved taskbar or another app's reservation
            // takes priority over stale coordinates from the journal.
            if before != screen[edge] && reserved_edge(screen, work, bar) == Some(edge) {
                restore.areas.push(WorkArea {
                    monitor,
                    screen,
                    work,
                    edge,
                    window,
                    owner: owner(window),
                    bar,
                });
            }
            break;
        }
    }
    restore.restore(appbar)?;
    if restore.path.try_exists()? {
        return Err(WouldBlock.into());
    }
    Ok(())
}

#[cfg(not(guard_fixture))]
pub(super) fn session(base: PathBuf, session: u32) -> io::Result<()> {
    let file = format!("taskbar-restore-{session}.json");
    if crate::win::alongside() || base.join("QigeLauncher").join(&file).try_exists()? {
        return Err(WouldBlock.into());
    }
    let dir = base.join("QigeLauncher-Rust");
    fs::create_dir_all(&dir)?;
    let mut mask = Mask { path: dir.join(file), ..Mask::default() };
    enumerate(&mut mask.bars);
    if mask.bars.is_empty() {
        return Err(WouldBlock.into());
    }
    if mask.path.try_exists()? {
        recover(&mut mask)?;
    }
    if std::env::args_os().nth(2).as_deref() == Some(std::ffi::OsStr::new("recover")) {
        return Ok(());
    }
    if crate::win::alongside() || mask.bars.iter().any(|&w| transparent(w)) {
        return Err(WouldBlock.into());
    }
    let result = mask.watch();
    enumerate(&mut mask.bars);
    mask.restore(appbar)?;
    if mask.path.try_exists()? {
        return Err(WouldBlock.into());
    }
    result
}

#[cfg(all(guard_fixture, native_test))]
pub(crate) fn check(dir: &Path) {
    let path = dir.join("guard-test.json");
    let mut mask = Mask { path: path.clone(), ..Mask::default() };
    enumerate(&mut mask.bars);
    assert_eq!(mask.bars.len(), 2);
    mask.cover().unwrap();
    mask.policy(appbar).unwrap();
    assert!(mask.bars.iter().all(|&w| transparent(w)));
    assert_eq!(*AREAS.lock().unwrap(), [[0, 43, 2560, 1440], SCREEN[1]]);
    let saved = fs::read_to_string(&path).unwrap();
    let mut restarted = Mask { path: path.clone(), bars: mask.bars.clone(), ..Mask::default() };
    for bad in [
        "{}".into(),
        saved.replace("\"Edge\":3", "\"Edge\":4"),
        saved.replace("\"Opacity\":190", "\"Opacity\":999"),
    ] {
        fs::write(&path, bad).unwrap();
        assert!(recover(&mut restarted).is_err());
        assert!(path.exists() && mask.bars.iter().all(|&w| transparent(w)));
    }
    fs::write(&path, saved).unwrap();
    AREAS.lock().unwrap()[0][1] = 61;
    AREAS.lock().unwrap()[1][2] = -100;
    recover(&mut restarted).unwrap();
    assert!(!path.exists());
    assert_eq!(appbar(0, None), 3);
    assert_eq!(*AREAS.lock().unwrap(), [[0, 61, 2560, 1380], [-1280, 0, -100, 1024]]);
    unsafe {
        let (mut key, mut alpha, mut flags) = (0, 0, 0);
        assert_eq!(GetWindowLongW(mask.bars[0], STYLE) & LAYERED, 0);
        assert_ne!(GetLayeredWindowAttributes(mask.bars[1], &mut key, &mut alpha, &mut flags), 0);
        assert_eq!((alpha, flags), (190, ALPHA));
        for h in mask.bars {
            crate::win::DestroyWindow(h);
        }
    }
}
