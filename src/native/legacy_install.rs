//! Accept PreparedUpdate.Start from the last managed releases. The running
//! apply.exe determines all paths. No command-line path is opened or executed.
use super::*;
use std::os::windows::fs::MetadataExt;

const PREFIX: &str = ".qige-update-";
const WORKER: &str = "apply.exe";
const EPOCH: i64 = 504_911_232_000_000_000;

fn valid_stage(name: &str) -> bool {
    name.strip_prefix(PREFIX).is_some_and(|s| s.len() == 32 && s.bytes().all(|c| c.is_ascii_hexdigit()))
}
fn ordinary(p: &Path) -> Result<&str> {
    let s = p.to_str().ok_or(INVALID)?;
    let s = s.strip_prefix(r"\\?\").unwrap_or(s);
    if s.len() < 3
        || !s.as_bytes()[0].is_ascii_alphabetic()
        || &s.as_bytes()[1..3] != b":\\"
        || s[3..].contains([':', '/', '\0'])
        || (s.len() > 3 && s[3..].split('\\').any(|c| c.is_empty() || c.ends_with([' ', '.'])))
    {
        return Err(INVALID);
    }
    Ok(s)
}
fn same(a: &Path, b: &Path) -> Result<()> {
    if ordinary(a)?.eq_ignore_ascii_case(ordinary(b)?) {
        Ok(())
    } else {
        Err(INVALID)
    }
}

struct Layout {
    target: PathBuf,
    stage: PathBuf,
}
impl Layout {
    fn new(worker: &Path) -> Result<Self> {
        let stage = worker.parent().ok_or(INVALID)?;
        let base = stage.parent().ok_or(INVALID)?;
        if !valid_stage(stage.file_name().and_then(|s| s.to_str()).ok_or(INVALID)?) {
            return Err(INVALID);
        }
        same(worker, &stage.join(WORKER))?;
        Ok(Self { target: base.join(NAME), stage: stage.to_owned() })
    }
    fn pin(&self) -> Result<(File, File)> {
        let base = self.stage.parent().ok_or(INVALID)?;
        let open = |dir: &Path| -> Result<File> {
            let f = OpenOptions::new()
                .access_mode(0x80)
                .share_mode(3)
                .custom_flags(0x02200000)
                .open(dir)
                .map_err(|_| INVALID)?;
            let m = f.metadata().map_err(|_| INVALID)?;
            if !m.is_dir() || m.file_attributes() & 0x400 != 0 {
                return Err(INVALID);
            }
            same(dir, &fs::canonicalize(dir).map_err(|_| INVALID)?)?;
            Ok(f)
        };
        let dirs = (open(base)?, open(&self.stage)?);
        if !matches!(fs::symlink_metadata(self.stage.join("previous.exe")),Err(e) if e.kind()==std::io::ErrorKind::NotFound)
        {
            return Err(INVALID);
        }
        Ok(dirs)
    }
}
struct Request {
    paths: Layout,
    pid: u32,
    ticks: i64,
    old: [i32; 3],
    original: String,
    hash: String,
}
fn number(s: &str) -> Result<u32> {
    s.parse::<u32>().ok().filter(|n| *n > 0 && *n <= i32::MAX as u32 && n.to_string() == s).ok_or(INVALID)
}
impl Request {
    fn parse(args: &[String], worker: &Path) -> Result<Self> {
        let [flag, id, time, target, tag, hash, prior, original] = args else { return Err(INVALID) };
        let paths = Layout::new(worker)?;
        same(&paths.target, Path::new(target))?;
        let pid = number(id)?;
        let ticks = time.parse::<i64>().map_err(|_| INVALID)?;
        let original = original.to_ascii_lowercase();
        let hash = hash.to_ascii_lowercase();
        let old = version(prior)?;
        if flag != "--install-update"
            || ticks <= EPOCH
            || ticks.to_string() != *time
            || *tag != format!("v{VERSION}")
            || old >= version(tag)?
            || !hex(&original)
            || !hex(&hash)
            || original == hash
        {
            return Err(INVALID);
        }
        Ok(Self { paths, pid, ticks, old, original, hash })
    }
}

extern "system" {
    fn GetFileInformationByHandle(file: H, info: *mut u32) -> i32;
}
fn pin_file(path: &Path) -> Result<File> {
    let f =
        OpenOptions::new().read(true).share_mode(1).custom_flags(0x00200000).open(path).map_err(|_| IO)?;
    let mut info = [0u32; 13];
    // BY_HANDLE_FILE_INFORMATION: attributes, three FILETIMEs, serial, size, links, index.
    if unsafe { GetFileInformationByHandle(f.as_raw_handle() as H, info.as_mut_ptr()) } == 0
        || info[0] & 0x410 != 0
        || info[10] != 1
        || !f.metadata().map_err(|_| IO)?.is_file()
    {
        return Err(INVALID);
    }
    Ok(f)
}
fn package(path: &Path, hash: &str) -> Result<File> {
    let f = pin_file(path)?;
    if preview_identity(path)? != format!("v{VERSION}") || digest(path)? != hash {
        return Err(INVALID);
    }
    Ok(f)
}

// Read only the assembly identity from ECMA-335 metadata. No CLR, DLL loading
// or execution, even when presented with a damaged or unrelated old executable.
fn word(b: &[u8], off: usize) -> Result<usize> {
    Ok(u16::from_le_bytes(b.get(off..off + 2).ok_or(INVALID)?.try_into().unwrap()) as usize)
}
fn dword(b: &[u8], off: usize) -> Result<usize> {
    Ok(u32::from_le_bytes(b.get(off..off + 4).ok_or(INVALID)?.try_into().unwrap()) as usize)
}
fn read_at(f: &mut File, off: usize, len: usize) -> Result<Vec<u8>> {
    let mut b = vec![0; len];
    f.seek(SeekFrom::Start(off as u64)).and_then(|_| f.read_exact(&mut b)).map_err(|_| INVALID)?;
    Ok(b)
}
fn assembly_row(t: &[u8]) -> Result<usize> {
    // II.24.2.6, II.22. Count all rows preceding the Assembly table (0x20).
    let valid = u64::from_le_bytes(t.get(8..16).ok_or(INVALID)?.try_into().unwrap());
    let mut rows = [0usize; 64];
    let mut off = 24;
    for (i, count) in rows.iter_mut().enumerate() {
        if valid & (1u64 << i) != 0 {
            *count = dword(t, off)?;
            off += 4;
        }
    }
    if rows[32] != 1 || t[4] != 2 || t[6] & 0x40 != 0 {
        return Err(INVALID);
    }
    let heap = |bit| if t[6] & bit != 0 { 4usize } else { 2 };
    let (s, g, b) = (heap(1), heap(2), heap(4));
    let coded =
        |bits: usize, ids: &[usize]| if ids.iter().any(|i| rows[*i] >= (65536 >> bits)) { 4usize } else { 2 };
    let index = |id: usize| coded(0, &[id]);
    let td = coded(2, &[2, 1, 27]);
    let method = coded(1, &[6, 10]);
    let attrs = coded(5, &[6, 4, 1, 2, 8, 9, 10, 0, 14, 23, 20, 17, 26, 27, 32, 35, 38, 39, 40, 42, 44, 43]);
    let widths = [
        2 + s + 3 * g,
        coded(2, &[0, 26, 35, 1]) + 2 * s,
        4 + 2 * s + td + index(4) + index(6),
        index(4),
        2 + s + b,
        index(6),
        8 + s + b + index(8),
        index(8),
        4 + s,
        index(2) + td,
        coded(3, &[2, 1, 26, 6, 27]) + s + b,
        2 + coded(2, &[4, 8, 23]) + b,
        attrs + coded(3, &[6, 10]) + b,
        coded(1, &[4, 8]) + b,
        2 + coded(2, &[2, 6, 32]) + b,
        6 + index(2),
        4 + index(4),
        b,
        index(2) + index(20),
        index(20),
        2 + s + td,
        index(2) + index(23),
        index(23),
        2 + s + b,
        2 + index(6) + coded(1, &[20, 23]),
        index(2) + 2 * method,
        s,
        b,
        2 + coded(1, &[4, 6]) + s + index(26),
        4 + index(4),
        8,
        4,
    ];
    Ok(off + widths.iter().zip(rows).map(|(w, n)| w * n).sum::<usize>())
}
fn assembly(f: &mut File) -> Result<[i32; 3]> {
    let dos = read_at(f, 0, 64)?;
    let pe = dword(&dos, 60)?;
    let h = read_at(f, pe, 24)?;
    let count = word(&h, 6)?;
    if &dos[..2] != b"MZ" || &h[..4] != b"PE\0\0" || !(1..=96).contains(&count) {
        return Err(INVALID);
    }
    let opt = read_at(f, pe + 24, word(&h, 20)?)?;
    let cli = match word(&opt, 0)? {
        0x10b => 96,
        0x20b => 112,
        _ => return Err(INVALID),
    } + 14 * 8;
    let sections = read_at(f, pe + 24 + opt.len(), 40 * count)?;
    let offset = |rva: usize, len: usize| -> Result<usize> {
        for sec in sections.chunks_exact(40) {
            if let Some(delta) = rva.checked_sub(dword(sec, 12)?) {
                if delta + len <= dword(sec, 16)? {
                    return Ok(dword(sec, 20)? + delta);
                }
            }
        }
        Err(INVALID)
    };
    let clr = read_at(f, offset(dword(&opt, cli)?, 16)?, 16)?;
    let size = dword(&clr, 12)?;
    let root = offset(dword(&clr, 8)?, size)?;
    let header = read_at(f, root, size.min(4096))?;
    if !header.starts_with(b"BSJB") {
        return Err(INVALID);
    }
    let mut pos = 16 + ((dword(&header, 12)? + 3) & !3);
    let streams = word(&header, pos + 2)?;
    pos += 4;
    for _ in 0..streams {
        let start = dword(&header, pos)?;
        let len = dword(&header, pos + 4)?;
        let names = header.get(pos + 8..).ok_or(INVALID)?;
        let n = names.iter().take(32).position(|b| *b == 0).ok_or(INVALID)?;
        pos += 8 + ((n + 4) & !3);
        if start + len > size {
            return Err(INVALID);
        }
        if &names[..n] == b"#~" || &names[..n] == b"#-" {
            let row = assembly_row(&read_at(f, root + start, len.min(280))?)?;
            if row + 22 > len {
                return Err(INVALID);
            }
            let ver = read_at(f, root + start + row + 4, 8)?;
            if word(&ver, 6)? != 0 {
                return Err(INVALID);
            }
            return Ok([word(&ver, 0)? as i32, word(&ver, 2)? as i32, word(&ver, 4)? as i32]);
        }
    }
    Err(INVALID)
}
fn is_qige(path: &Path) -> Result<()> {
    let name = path16(path);
    unsafe {
        let n = GetFileVersionInfoSizeW(name.as_ptr(), &mut 0);
        if !(1..=1048576).contains(&n) {
            return Err(INVALID);
        }
        let mut buf = vec![0; n as usize];
        if GetFileVersionInfoW(name.as_ptr(), 0, n, buf.as_mut_ptr()) == 0 {
            return Err(INVALID);
        }
        let mut p = ptr::null();
        let mut size = 0;
        if VerQueryValueW(buf.as_ptr(), wide(r"\VarFileInfo\Translation").as_ptr(), &mut p, &mut size) == 0
            || p.is_null()
            || !(4..=256).contains(&size)
        {
            return Err(INVALID);
        }
        let keys = std::slice::from_raw_parts(p, size as usize / 2);
        for pair in keys.chunks_exact(2) {
            let key = wide(&format!(r"\StringFileInfo\{:04x}{:04x}\ProductName", pair[0], pair[1]));
            if VerQueryValueW(buf.as_ptr(), key.as_ptr(), &mut p, &mut size) != 0
                && !p.is_null()
                && size == 3
                && string(std::slice::from_raw_parts(p, 3)) == "启格"
            {
                return Ok(());
            }
        }
        Err(INVALID)
    }
}
fn original(req: &Request) -> Result<File> {
    let path = &req.paths.target;
    let mut f = pin_file(path)?;
    if digest(path)? != req.original || assembly(&mut f)? != req.old {
        return Err(INVALID);
    }
    is_qige(path)?;
    Ok(f)
}

extern "system" {
    fn GetProcAddress(module: H, name: *const u8) -> H;
    fn GetProcessTimes(h: H, created: *mut i64, exit: *mut i64, kernel: *mut i64, user: *mut i64) -> i32;
    fn SetFileInformationByHandle(h: H, class: u32, info: *const i32, size: u32) -> i32;
}
fn parent_id() -> Result<u32> {
    unsafe {
        let module = GetModuleHandleW(wide("ntdll.dll").as_ptr());
        let ptr = GetProcAddress(module, b"NtQueryInformationProcess\0".as_ptr());
        if ptr == 0 {
            return Err(INVALID);
        }
        let query: unsafe extern "system" fn(H, u32, *mut usize, u32, *mut u32) -> i32 =
            std::mem::transmute(ptr);
        let mut pbi = [0usize; 6];
        let size = std::mem::size_of_val(&pbi) as u32;
        let mut used = 0;
        if query(-1, 0, pbi.as_mut_ptr(), size, &mut used) != 0
            || used != size
            || pbi[4] != std::process::id() as usize
            || pbi[5] == 0
        {
            return Err(INVALID);
        }
        Ok(pbi[5] as u32)
    }
}
fn wait_for_parent(pid: u32, path: &Path, ticks: Option<i64>) -> Result<()> {
    if parent_id()? != pid {
        return Err(INVALID);
    }
    unsafe {
        let proc = OpenProcess(0x101000, 0, pid);
        if proc == 0 {
            // An already exited parent is normal, especially during a cold start.
            if std::io::Error::last_os_error().raw_os_error() == Some(87) {
                return Ok(());
            }
            return Err(INVALID);
        }
        let wait = || -> Result<()> {
            let mut buf = vec![0; 32768];
            let mut n = buf.len() as u32;
            let mut creation = 0;
            if GetProcessTimes(proc, &mut creation, &mut 0, &mut 0, &mut 0) == 0
                || ticks.is_some_and(|t| creation.checked_add(EPOCH) != Some(t))
                || QueryFullProcessImageNameW(proc, 0, buf.as_mut_ptr(), &mut n) == 0
            {
                return Err(INVALID);
            }
            same(Path::new(&string(&buf[..n as usize])), path)?;
            if WaitForSingleObject(proc, 60000) != 0 {
                return Err("启格尚未退出，请稍后重试");
            }
            Ok(())
        };
        let result = wait();
        CloseHandle(proc);
        result
    }
}
// Delete through a verified open handle. An intervening rename must never
// redirect cleanup onto an unrelated file.
fn erase_if_match(path: &Path, hash: &str) -> Result<()> {
    let file = OpenOptions::new()
        .access_mode(0x80010000)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| IO)?;
    let mut buf = [0u8; 32];
    let mut info = [0u32; 13];
    let h = file.as_raw_handle() as H;
    unsafe {
        if GetFileInformationByHandle(h, info.as_mut_ptr()) == 0
            || info[0] & 0x410 != 0
            || info[10] != 1
            || upgrade::qige_digest(h as usize, buf.as_mut_ptr(), 32) != 1
            || buf.iter().map(|b| format!("{b:02x}")).collect::<String>() != hash
        {
            return Err(INVALID);
        }
        if SetFileInformationByHandle(h, 4, &1, 4) == 0 {
            return Err(IO);
        }
    }
    Ok(())
}
fn cleanup(exe: &Path, name: &str, pid: u32) -> Result<()> {
    if !valid_stage(name) {
        return Err(INVALID);
    }
    let worker = exe.parent().ok_or(INVALID)?.join(name).join(WORKER);
    let paths = Layout::new(&worker)?;
    same(exe, &paths.target)?;
    let (_root, stage) = paths.pin()?;
    wait_for_parent(pid, &worker, None)?;
    let _live = pin_file(&paths.target)?;
    if preview_identity(&paths.target)? != format!("v{VERSION}") {
        return Err(INVALID);
    }
    let hash = digest(&paths.target)?;
    for file in [&worker, &paths.stage.join(NAME)] {
        for i in 0..20 {
            match erase_if_match(file, &hash) {
                Ok(()) => break,
                Err(IO) if i < 19 => thread::sleep(Duration::from_millis(150)),
                Err(err) => return Err(err),
            }
        }
    }
    drop(stage);
    let _ = fs::remove_dir(&paths.stage);
    Ok(())
}
fn copy_package(src: &mut impl Read, temp: &Path) -> Result<()> {
    // CREATE_NEW: do not reuse an existing sibling. commit requires a source
    // right beside the destination, and never creates an old-version copy.
    let mut file = OpenOptions::new()
        .access_mode(0x40010000) // GENERIC_WRITE | DELETE, including partial copy cleanup.
        .write(true)
        .create_new(true)
        .share_mode(0)
        .open(temp)
        .map_err(|_| IO)?;
    let copied = std::io::copy(src, &mut file).and_then(|_| file.sync_all());
    if copied.is_err() {
        unsafe { SetFileInformationByHandle(file.as_raw_handle() as H, 4, &1, 4) };
        return Err(IO);
    }
    Ok(())
}
#[cfg(not(native_test))]
fn install(worker: &Path, args: &[String]) -> Result<()> {
    let req = Request::parse(args, worker)?;
    let paths = &req.paths;
    let target = &paths.target;
    let _dirs = paths.pin()?;
    wait_for_parent(req.pid, target, Some(req.ticks))?;
    let _worker = package(worker, &req.hash)?;
    let mut src = package(&paths.stage.join(NAME), &req.hash)?;
    let name = paths.stage.file_name().and_then(|s| s.to_str()).ok_or(INVALID)?;
    let temp = paths.stage.with_file_name(format!("{name}.tmp"));
    copy_package(&mut src, &temp)?;
    let replace = || -> Result<()> {
        for i in 0..16 {
            let attempt = || -> Result<()> {
                let old = original(&req)?;
                let new = package(&temp, &req.hash)?;
                drop((old, new));
                commit(&temp, target)
            };
            match attempt() {
                Err(IO) if i < 15 => thread::sleep(Duration::from_millis(150)),
                result => return result,
            }
        }
        Err(IO)
    };
    if let Err(error) = replace() {
        let _ = erase_if_match(&temp, &req.hash);
        return Err(if error == IO { "更新失败，请重新打开原版启格后重试" } else { error });
    }
    let _installed = package(target, &req.hash)?;
    let err = "新版已安装，请手动重新打开启格";
    let mut child = std::process::Command::new(target)
        .args(["--updated", name, &std::process::id().to_string()])
        .current_dir(target.parent().ok_or(INVALID)?)
        .spawn()
        .map_err(|_| err)?;
    for _ in 0..18 {
        if let Some(status) = child.try_wait().map_err(|_| err)? {
            return if status.success() { Ok(()) } else { Err(err) };
        }
        thread::sleep(Duration::from_millis(100));
    }
    Ok(())
}
#[cfg(not(native_test))]
pub(super) fn command() -> Option<i32> {
    let mut raw = std::env::args_os().skip(1);
    let first = raw.next()?;
    if first == "--updated" {
        if let (Some(name), Some(id), None) = (raw.next(), raw.next(), raw.next()) {
            if let (Ok(name), Some(pid), Ok(exe)) =
                (name.into_string(), id.to_str().and_then(|s| number(s).ok()), std::env::current_exe())
            {
                let _ = thread::Builder::new().spawn(move || {
                    let _ = cleanup(&exe, &name, pid);
                });
            }
        }
        return None;
    }
    if first != "--install-update" {
        return None;
    }
    let args = std::iter::once(first)
        .chain(raw.take(8))
        .map(|s| s.into_string().map_err(|_| INVALID))
        .collect::<Result<Vec<_>>>();
    let result = args.and_then(|args| install(&std::env::current_exe().map_err(|_| INVALID)?, &args));
    if let Err(message) = result {
        tip(0, message);
        return Some(1);
    }
    Some(0)
}

#[cfg(native_test)]
pub(super) fn check(base: &Path, exe: &Path) {
    let base = fs::canonicalize(base).unwrap().join("legacy-protocol");
    let name = ".qige-update-0123456789abcdef0123456789ABCDEF";
    let stage = base.join(name);
    let worker = stage.join(WORKER);
    let src = stage.join(NAME);
    let dest = base.join(NAME);
    fs::create_dir(&base).unwrap();
    fs::create_dir(&stage).unwrap();
    fs::copy(exe, &src).unwrap();
    fs::copy(exe, &worker).unwrap();
    let hash = digest(&src).unwrap();
    let tmp = stage.with_file_name(format!("{name}.tmp"));
    struct Broken;
    impl Read for Broken {
        fn read(&mut self, _: &mut [u8]) -> std::io::Result<usize> {
            Err(std::io::Error::other("interrupted copy"))
        }
    }
    assert!(copy_package(&mut Broken, &tmp).is_err());
    assert!(!tmp.exists());
    copy_package(&mut pin_file(&src).unwrap(), &tmp).unwrap();
    assert!(copy_package(&mut Broken, &tmp).is_err());
    erase_if_match(&tmp, &hash).unwrap();
    // Synthetic managed executable. It has a well-formed Assembly row but no
    // product resource, so it can never pass the final old-target check.
    let mut pe = vec![0u8; 1024];
    let put = |b: &mut [u8], p: usize, n: u32| b[p..p + 4].copy_from_slice(&n.to_le_bytes());
    pe[..2].copy_from_slice(b"MZ");
    put(&mut pe, 60, 64);
    pe[64..68].copy_from_slice(b"PE\0\0");
    pe[70] = 1;
    pe[84] = 224;
    pe[88..90].copy_from_slice(&0x10bu16.to_le_bytes());
    put(&mut pe, 88 + 96 + 14 * 8, 0x2000);
    put(&mut pe, 312 + 12, 0x2000);
    put(&mut pe, 312 + 16, 512);
    put(&mut pe, 312 + 20, 512);
    put(&mut pe, 520, 0x2040);
    put(&mut pe, 524, 256);
    let root = &mut pe[576..];
    root[..4].copy_from_slice(b"BSJB");
    root[18] = 1;
    put(root, 20, 32);
    put(root, 24, 224);
    root[28..30].copy_from_slice(b"#~");
    let t = &mut root[32..];
    t[4] = 2;
    t[8] = 1;
    t[12] = 1;
    put(t, 24, 1);
    put(t, 28, 1);
    assert_eq!(assembly_row(t), Ok(42));
    t[46..54].copy_from_slice(&[3, 0, 2, 0, 206, 0, 0, 0]);
    assert!(assembly_row(&t[..30]).is_err());
    fs::write(&dest, &pe).unwrap();
    assert_eq!(assembly(&mut File::open(&dest).unwrap()), Ok([3, 2, 206]));
    let orig = digest(&dest).unwrap();
    let args = vec![
        "--install-update".into(),
        "1234".into(),
        "639341268000000000".into(),
        ordinary(&dest).unwrap().into(),
        format!("v{VERSION}"),
        hash.to_uppercase(),
        "v3.2.206".into(),
        orig.to_uppercase(),
    ];
    let req = Request::parse(&args, &worker).unwrap();
    assert_eq!(req.pid, 1234);
    assert_eq!(req.ticks, 639341268000000000);
    assert_eq!(req.old, [3, 2, 206]);
    assert_eq!(req.hash, hash);
    assert_eq!(req.original, orig);
    drop(req.paths.pin().unwrap());
    assert!(original(&req).is_err());
    assert!(is_qige(&src).is_ok());
    assert!(package(&src, &hash).is_ok() && package(&worker, &hash).is_ok());
    assert!(package(&worker, &orig).is_err());
    for (i, bad) in [
        (0, "--updated"),
        (1, "0"),
        (2, "-1"),
        (3, "C:\\foreign\\Qige.exe"),
        (3, "..\\Qige.exe"),
        (4, "v3.2.206"),
        (5, "1234"),
        (6, "v65534.0.0"),
        (7, &hash),
    ] {
        let mut broken = args.clone();
        broken[i] = bad.into();
        assert!(Request::parse(&broken, &worker).is_err());
    }
    assert!(Request::parse(&args[..7], &worker).is_err());
    assert!(Request::parse(&args, &src).is_err());
    assert!(Request::parse(&args, &base.join(".qige-update-123").join(WORKER)).is_err());
    assert!(Request::parse(&args, &base.join("other").join(name).join(WORKER)).is_err());
    assert!(same(Path::new(r"D:\"), Path::new(r"\\?\D:\")).is_ok());
    for path in [r"D:\..\Qige.exe", r"C:\.\Qige.exe", r"C:\Qige.exe:payload", r"\\host\Qige.exe"] {
        assert!(ordinary(Path::new(path)).is_err());
    }
    assert!(cleanup(&dest, "..", 0).is_err());
    assert!(wait_for_parent(0, &dest, Some(req.ticks)).is_err());
    let occupied = stage.join("previous.exe");
    fs::write(&occupied, b"unrelated").unwrap();
    assert!(req.paths.pin().is_err());
    assert_eq!(fs::read(&occupied).unwrap(), b"unrelated");
    assert!(erase_if_match(&src, &orig).is_err());
    assert_eq!(digest(&src).unwrap(), hash);
    assert_eq!(fs::read(&dest).unwrap(), pe);
    erase_if_match(&src, &hash).unwrap();
    erase_if_match(&worker, &hash).unwrap();
    fs::remove_file(&occupied).unwrap();
    fs::remove_file(&dest).unwrap();
    fs::remove_dir(&stage).unwrap();
    fs::remove_dir(&base).unwrap();
}
