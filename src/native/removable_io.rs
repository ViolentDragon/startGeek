//! USB volume discovery and the worker's file I/O. The destination is the
//! exact volume selected in the island, never a drive letter reused by Windows.
use super::*;
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Write},
    mem::{offset_of, size_of},
    os::windows::{
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
    path::{Component, Prefix},
    ptr,
    sync::atomic::AtomicU32,
};

extern "system" {
    fn GetLogicalDrives() -> u32;
    fn GetWindowsDirectoryW(out: *mut u16, len: u32) -> u32;
    fn GetDriveTypeW(root: *const u16) -> u32;
    fn GetVolumeNameForVolumeMountPointW(root: *const u16, out: *mut u16, len: u32) -> i32;
    fn GetVolumeInformationW(
        root: *const u16,
        label: *mut u16,
        len: u32,
        serial: H,
        component: H,
        flags: H,
        fs: H,
        size: u32,
    ) -> i32;
    fn CreateFileW(
        name: *const u16,
        access: u32,
        share: u32,
        security: H,
        creation: u32,
        flags: u32,
        template: H,
    ) -> H;
    fn DeviceIoControl(
        device: H,
        code: u32,
        input: *const u8,
        n: u32,
        out: *mut u8,
        size: u32,
        written: *mut u32,
        overlapped: H,
    ) -> i32;
    fn SetThreadErrorMode(mode: u32, old: *mut u32) -> i32;
    fn SetFileInformationByHandle(file: H, class: u32, info: *const u8, size: u32) -> i32;
    fn GetFinalPathNameByHandleW(file: H, out: *mut u16, len: u32, flags: u32) -> u32;
}

// Removable drives and USB disks reported as fixed disks. No media probing
// on the system drive or on network, optical or RAM drives.
fn usb(letter: char, removable: bool) -> bool {
    unsafe {
        let device = CreateFileW(wide(&format!(r"\\.\{letter}:")).as_ptr(), 0, 7, 0, 3, 0, 0);
        if device == -1 {
            return removable;
        }
        let mut desc = [0u8; 1024];
        let mut n = 0;
        // IOCTL_STORAGE_QUERY_PROPERTY, StorageDeviceProperty. BusType at 28.
        let ok =
            DeviceIoControl(device, 0x002d1400, [0u8; 12].as_ptr(), 12, desc.as_mut_ptr(), 1024, &mut n, 0);
        CloseHandle(device);
        if ok != 0 && n >= 32 {
            match u32::from_le_bytes(desc[28..32].try_into().unwrap()) {
                0 => removable,
                7 => true,
                _ => false,
            }
        } else {
            removable
        }
    }
}
fn volume_name(name: &str) -> bool {
    let Some(id) = name.strip_prefix(r"\\?\Volume{").and_then(|s| s.strip_suffix("}\\")) else {
        return false;
    };
    id.len() == 36
        && id.bytes().enumerate().all(|(i, b)| {
            if matches!(i, 8 | 13 | 18 | 23) {
                b == b'-'
            } else {
                b.is_ascii_hexdigit()
            }
        })
}
fn probe(letter: char) -> Option<Volume> {
    let mount = format!("{letter}:\\");
    let root = wide(&mount);
    unsafe {
        let kind = GetDriveTypeW(root.as_ptr());
        if !matches!(kind, 2 | 3) || !usb(letter, kind == 2) {
            return None;
        }
        let mut name = [0; 64];
        if GetVolumeNameForVolumeMountPointW(root.as_ptr(), name.as_mut_ptr(), 64) == 0 {
            return None;
        }
        let id = string(&name);
        if !volume_name(&id) {
            return None;
        }
        let mut label = [0; 261];
        if GetVolumeInformationW(name.as_ptr(), label.as_mut_ptr(), 261, 0, 0, 0, 0, 0) == 0 {
            return None;
        }
        let label = string(&label).trim().chars().filter(|c| !c.is_control()).collect::<String>();
        Some(Volume { letter, id, label: if label.is_empty() { "U 盘".into() } else { label } })
    }
}
pub(super) fn discover() -> Vec<Volume> {
    let mut windows = [0; 32768];
    let size = unsafe { GetWindowsDirectoryW(windows.as_mut_ptr(), 32768) };
    if size < 3 || size >= 32768 || windows[1] != b':' as u16 {
        return Vec::new();
    }
    let boot = (windows[0] as u8).to_ascii_uppercase();
    let mut old = 0;
    // Suppress system media-insertion prompts just for this scan thread.
    if unsafe { SetThreadErrorMode(1, &mut old) } == 0 {
        return Vec::new();
    }
    let mask = unsafe { GetLogicalDrives() };
    let mut list = Vec::new();
    for c in b'A'..=b'Z' {
        if mask & (1 << (c - b'A')) == 0 || c == boot {
            continue;
        }
        if let Some(v) = probe(c as char) {
            if !list.iter().any(|d: &Volume| d.id.eq_ignore_ascii_case(&v.id)) {
                list.push(v);
            }
        }
    }
    unsafe {
        SetThreadErrorMode(old, ptr::null_mut());
    }
    list
}

fn valid_name(leaf: &str) -> bool {
    if leaf.is_empty()
        || leaf.ends_with([' ', '.'])
        || leaf.chars().any(|c| c.is_control() || "<>:\"/\\|?*".contains(c))
    {
        return false;
    }
    let base = leaf.split('.').next().unwrap_or_default().trim_end().to_ascii_uppercase();
    if matches!(base.as_str(), "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$") {
        return false;
    }
    !base
        .strip_prefix("COM")
        .or_else(|| base.strip_prefix("LPT"))
        .is_some_and(|n| matches!(n, "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"))
}
fn local_path(path: &Path) -> bool {
    let mut parts = path.components();
    if !matches!(parts.next(),Some(Component::Prefix(p)) if matches!(p.kind(),Prefix::Disk(_)))
        || parts.next() != Some(Component::RootDir)
    {
        return false;
    }
    path.file_name().is_some()
        && parts.all(|part| matches!(part,Component::Normal(n) if n.to_str().is_some_and(valid_name)))
}
fn regular(path: &Path) -> io::Result<File> {
    if !local_path(path) {
        return Err(io::Error::other("请拖入本地文件，文件名不能包含特殊字符"));
    }
    for ancestor in path.ancestors() {
        if fs::symlink_metadata(ancestor)?.file_attributes() & 0x400 != 0 {
            return Err(io::Error::other("不支持链接或重解析目录"));
        }
    }
    // Open the leaf itself, rejecting a replacement link even if it appeared
    // after the metadata check. Disallow writes and renames while reading.
    let file =
        OpenOptions::new().read(true).share_mode(1).custom_flags(0x0020_0000 | 0x0800_0000).open(path)?;
    let meta = file.metadata()?;
    if meta.file_attributes() & 0x400 != 0 || !meta.is_file() {
        return Err(io::Error::other("请拖入文件，文件夹可先打包"));
    }
    // A junction in an ancestor could have changed between the initial
    // checks and CreateFile. Check the actual open handle before reading.
    let requested = path.to_string_lossy().replace('/', "\\");
    let mut full = vec![0u16; requested.encode_utf16().count() + 5];
    let len = unsafe {
        GetFinalPathNameByHandleW(file.as_raw_handle() as H, full.as_mut_ptr(), full.len() as u32, 0)
    } as usize;
    if len == 0 {
        return Err(io::Error::last_os_error());
    }
    if len >= full.len()
        || !string(&full).strip_prefix(r"\\?\").is_some_and(|s| s.eq_ignore_ascii_case(&requested))
    {
        return Err(io::Error::other("文件路径已变化，请从原始目录拖入文件"));
    }
    Ok(file)
}

static SEQUENCE: AtomicU32 = AtomicU32::new(0);
struct Partial(File);
impl Partial {
    fn create(root: &Path) -> io::Result<Self> {
        for _ in 0..128 {
            let n = SEQUENCE.fetch_add(1, Ordering::Relaxed);
            let name = root.join(format!(".qige-{:08x}-{n:08x}.tmp", std::process::id()));
            // GENERIC_WRITE | DELETE, CREATE_NEW and no sharing. Never open,
            // replace, or remove anything that was already at this path.
            let file = match OpenOptions::new()
                .write(true)
                .create_new(true)
                .access_mode(0x4001_0000)
                .share_mode(0)
                .open(name)
            {
                Ok(f) => Self(f),
                Err(e) if e.kind() == io::ErrorKind::AlreadyExists => continue,
                Err(e) => return Err(e),
            };
            file.discard(true)?;
            return Ok(file);
        }
        Err(io::Error::other("无法创建临时文件"))
    }
    fn discard(&self, value: bool) -> io::Result<()> {
        let delete = u32::from(value);
        let ok = unsafe {
            SetFileInformationByHandle(self.0.as_raw_handle() as H, 4, ptr::addr_of!(delete).cast(), 4)
        };
        if ok == 0 {
            Err(io::Error::last_os_error())
        } else {
            Ok(())
        }
    }
    // FILE_RENAME_INFO with ReplaceIfExists=false. Addressing the owned
    // handle, even for cleanup, removes the reopen/swap race at a temp path.
    fn rename(&self, dest: &Path) -> io::Result<()> {
        #[repr(C)]
        struct Info {
            replace: u32,
            root: H,
            len: u32,
            name: [u16; 1],
        }
        use std::os::windows::ffi::OsStrExt;
        let data = dest.as_os_str().encode_wide().collect::<Vec<u16>>();
        let len = data.len() * 2;
        let bytes = size_of::<Info>() + len;
        let mut buf = vec![0usize; bytes.div_ceil(size_of::<usize>())];
        let start = buf.as_mut_ptr().cast::<u8>();
        unsafe {
            (*start.cast::<Info>()).len = len as u32;
            ptr::copy_nonoverlapping(data.as_ptr().cast::<u8>(), start.add(offset_of!(Info, name)), len);
            if SetFileInformationByHandle(self.0.as_raw_handle() as H, 3, start, bytes as u32) == 0 {
                return Err(io::Error::last_os_error());
            }
        }
        Ok(())
    }
    fn commit(self, root: &Path, leaf: &str, cancel: &AtomicBool) -> io::Result<()> {
        let stem = Path::new(leaf).file_stem().and_then(|s| s.to_str()).unwrap_or(leaf);
        let ext = &leaf[stem.len()..];
        self.0.sync_all()?;
        self.discard(false)?;
        let attempt = (|| {
            for n in 1..=10_000 {
                check_cancel(cancel)?;
                let dest = if n == 1 { root.join(leaf) } else { root.join(format!("{stem} ({n}){ext}")) };
                match self.rename(&dest) {
                    Ok(()) => return Ok(()),
                    Err(e)
                        if e.kind() == io::ErrorKind::AlreadyExists
                            || e.raw_os_error() == Some(5) && fs::symlink_metadata(&dest).is_ok() =>
                    {
                        continue
                    }
                    Err(e) => return Err(e),
                }
            }
            Err(io::Error::other("重名文件过多"))
        })();
        if attempt.is_err() {
            self.discard(true)?;
        }
        attempt
    }
}

fn check_cancel(cancel: &AtomicBool) -> io::Result<()> {
    if cancel.load(Ordering::Acquire) {
        return Err(io::Error::new(io::ErrorKind::Interrupted, "已取消"));
    }
    Ok(())
}
fn copy_one(
    root: &Path,
    path: &Path,
    cancel: &AtomicBool,
    buffer: &mut [u8],
    mut progress: impl FnMut(u8),
) -> io::Result<()> {
    check_cancel(cancel)?;
    let mut file = regular(path)?;
    let leaf = path.file_name().and_then(|n| n.to_str()).ok_or_else(|| io::Error::other("文件名无效"))?;
    let size = file.metadata()?.len();
    let mut temp = Partial::create(root)?;
    let mut done = 0;
    let mut percent = 0;
    loop {
        check_cancel(cancel)?;
        let got = file.read(buffer)?;
        if got == 0 {
            break;
        }
        temp.0.write_all(&buffer[..got])?;
        done += got as u64;
        let p = (done.saturating_mul(100) / size.max(1)).min(100) as u8;
        if p != percent {
            percent = p;
            progress(p);
        }
    }
    if size != done {
        return Err(io::Error::other("源文件已变化"));
    }
    check_cancel(cancel)?;
    temp.commit(root, leaf, cancel)
}
pub(super) fn transfer(
    volume: Volume,
    paths: Vec<String>,
    cancel: Arc<AtomicBool>,
    events: mpsc::SyncSender<Event>,
) {
    if !volume_name(&volume.id) {
        return;
    }
    let root = Path::new(&volume.id);
    let mut buffer = vec![0; 256 * 1024];
    let total = paths.len();
    for (i, path) in paths.iter().enumerate() {
        let path = Path::new(path);
        let label: Arc<str> = path.file_name().and_then(|n| n.to_str()).unwrap_or("文件").into();
        let _ = events.try_send(Event::Progress(i, 0, label.clone()));
        if let Err(e) = copy_one(root, path, &cancel, &mut buffer, |p| {
            let _ = events.try_send(Event::Progress(i, p, label.clone()));
        }) {
            let status = if cancel.load(Ordering::Acquire) {
                format!("已取消，已复制 {i}/{total} 个文件")
            } else {
                format!("已复制 {i}/{total} · {e} · {label}")
            };
            let _ = events.send(Event::Done(status));
            return;
        }
    }
    let _ = events.send(Event::Done(format!("已复制 {total} 个文件到 {}", volume.display())));
}

#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    assert!(volume_name(r"\\?\Volume{00000000-1234-5678-9876-111111111111}\"));
    for bad in [r"F:\", r"\\?\Volume{a}\", r"\\?\Volume{00000000-1234-5678-9876-111111111111}\foo"] {
        assert!(!volume_name(bad));
    }
    for bad in [
        r"..\a",
        r"F:\..\a",
        r"\\server\share\a",
        r"\\.\F:\a",
        r"F:\a.txt:stream",
        r"D:\COM1.log",
        r"F:\x. ",
        r"F:\temp\NUL",
    ] {
        assert!(!local_path(Path::new(bad)), "{bad}");
    }
    let root = base.join("usb-transfer");
    fs::create_dir(&root).unwrap();
    let src = root.join("测试文档.dat");
    let dest = root.join("disk");
    fs::create_dir(&dest).unwrap();
    let data = vec![12; 131071];
    fs::write(&src, &data).unwrap();
    let first = dest.join(src.file_name().unwrap());
    fs::write(&first, b"existing").unwrap();
    let second = dest.join("测试文档 (2).dat");
    fs::create_dir(&second).unwrap();
    let third = dest.join("测试文档 (3).dat");
    let cancel = AtomicBool::new(false);
    let mut buf = [0u8; 8192];
    let count = || fs::read_dir(&dest).unwrap().count();
    copy_one(&dest, &src, &cancel, &mut buf, |_| {}).unwrap();
    assert_eq!(fs::read(&third).unwrap(), data);
    assert_eq!(fs::read(&first).unwrap(), b"existing");
    assert_eq!(count(), 3);
    assert!(copy_one(&dest, &src, &cancel, &mut buf, |_| cancel.store(true, Ordering::Release)).is_err());
    assert_eq!(count(), 3);
    cancel.store(false, Ordering::Release);
    assert!(copy_one(&dest, &root, &cancel, &mut buf, |_| {}).is_err());
    let link = root.join("link.dat");
    if std::os::windows::fs::symlink_file(&src, &link).is_ok() {
        assert!(copy_one(&dest, &link, &cancel, &mut buf, |_| {}).is_err());
        fs::remove_file(&link).unwrap();
    }
    let alias = dest.join("测试文档 (4).dat");
    fs::hard_link(&src, &alias).unwrap();
    copy_one(&dest, &src, &cancel, &mut buf, |_| {}).unwrap();
    assert_eq!(fs::read(&src).unwrap(), data);
    assert_eq!(fs::read(&alias).unwrap(), data);
    assert_eq!(count(), 5);
    for file in [first, third, alias, dest.join("测试文档 (5).dat"), src] {
        fs::remove_file(file).unwrap();
    }
    for dir in [second, dest, root] {
        fs::remove_dir(dir).unwrap();
    }
}
