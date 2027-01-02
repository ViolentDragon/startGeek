//! Windows x64 updates. No URL, executable name, command or
//! destination comes from a manifest. An official WPF package is never eligible.
use crate::{upgrade, win::*};
#[path = "gitee_download.rs"]
mod gitee_download;
#[cfg(not(native_assistant))]
#[path = "legacy_install.rs"]
mod legacy_install;
use std::{
    fs::{self, File, OpenOptions},
    io::{Read, Seek, SeekFrom, Write},
    os::windows::{ffi::OsStrExt, fs::OpenOptionsExt, io::AsRawHandle},
    path::{Path, PathBuf},
    ptr,
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc, Arc,
    },
    thread,
    time::{Duration, Instant},
};
pub const VERSION: &str = include!("version.rs");
const NAME: &str = "Qige.exe";
const GITEE_MANIFEST: &str = "Qige-update.json";
const PART: u64 = 4 * 1024 * 1024;
const MAX: u64 = 100 * 1024 * 1024;
// Keep the persisted 1/2 assignments used by the existing Rust client.
const MIRROR_MODE: i32 = 3;
const MIRROR_SITE: usize = 2;
const SITES: [(&str, &str); 2] = [
    ("raw.githubusercontent.com", "/ViolentDragon/startGeek/qige-updates/"),
    ("raw.giteeusercontent.com", "/silencedragon/start-geek/raw/qige-updates/"),
];
type Result<T> = std::result::Result<T, &'static str>;
const IO: &str = "无法写入更新文件，请检查安装目录和可用空间";
const NETWORK: &str = "更新源暂时不可用，请稍后重试";
const INVALID: &str = "更新包校验失败，已保留当前版本";
const STOP: &str = "已取消更新";
const META: &str = "更新清单无效";
fn path16(path: &Path) -> Vec<u16> {
    path.as_os_str().encode_wide().chain(Some(0)).collect()
}
extern "system" {
    fn WinHttpOpen(agent: *const u16, mode: u32, proxy: H, bypass: H, flags: u32) -> H;
    fn WinHttpConnect(session: H, host: *const u16, port: u16, reserved: u32) -> H;
    fn WinHttpOpenRequest(
        site: H,
        verb: H,
        path: *const u16,
        ver: H,
        referrer: H,
        accept: H,
        flags: u32,
    ) -> H;
    fn WinHttpSetTimeouts(session: H, resolve: i32, connect: i32, send: i32, receive: i32) -> i32;
    fn WinHttpSetOption(req: H, opt: u32, value: &u32, n: u32) -> i32;
    fn WinHttpSendRequest(
        req: H,
        headers: *const u16,
        n: u32,
        body: H,
        size: u32,
        total: u32,
        context: usize,
    ) -> i32;
    fn WinHttpReceiveResponse(req: H, reserved: H) -> i32;
    fn WinHttpQueryHeaders(req: H, level: u32, name: H, out: *mut u32, len: &mut u32, index: H) -> i32;
    fn WinHttpReadData(req: H, out: *mut u8, size: u32, used: &mut u32) -> i32;
    fn WinHttpCloseHandle(h: H) -> i32;
    fn GetFileVersionInfoSizeW(path: *const u16, handle: &mut u32) -> u32;
    fn GetFileVersionInfoW(path: *const u16, handle: u32, size: u32, buf: *mut u8) -> i32;
    fn VerQueryValueW(buf: *const u8, key: *const u16, ptr: &mut *const u16, n: &mut u32) -> i32;
    fn OpenProcess(access: u32, inherit: i32, id: u32) -> H;
    fn QueryFullProcessImageNameW(proc: H, flags: u32, path: *mut u16, n: &mut u32) -> i32;
    fn CreateEventW(attrs: H, manual: i32, initial: i32, name: *const u16) -> H;
    fn OpenEventW(access: u32, inherit: i32, name: *const u16) -> H;
    fn SetEvent(h: H) -> i32;
    fn ReplaceFileW(
        target: *const u16,
        package: *const u16,
        backup: *const u16,
        flags: u32,
        exclude: usize,
        reserved: usize,
    ) -> i32;
}
struct Http(H);
impl Http {
    fn open(h: H) -> Result<Self> {
        if h == 0 {
            Err(NETWORK)
        } else {
            Ok(Self(h))
        }
    }
}
impl Drop for Http {
    fn drop(&mut self) {
        unsafe {
            WinHttpCloseHandle(self.0);
        }
    }
}
#[derive(Default)]
struct Progress {
    stop: AtomicBool,
    bytes: AtomicU64,
}
impl Progress {
    fn check(&self) -> Result<()> {
        if self.stop.load(Ordering::Relaxed) {
            Err(STOP)
        } else {
            Ok(())
        }
    }
}
trait Source {
    fn read(
        &self,
        site: usize,
        name: &str,
        max: usize,
        progress: &Progress,
        emit: &mut dyn FnMut(&[u8]) -> Result<()>,
    ) -> Result<()>;
}
impl Source for Http {
    fn read(
        &self,
        site: usize,
        name: &str,
        max: usize,
        progress: &Progress,
        emit: &mut dyn FnMut(&[u8]) -> Result<()>,
    ) -> Result<()> {
        if site == 1 && name != GITEE_MANIFEST {
            version(name)?;
            return self.gitee_file(name, max, progress, emit);
        }
        // Never accept version or integrity metadata from the download proxy.
        if site == MIRROR_SITE {
            if !name.starts_with("Qige-Native-") || !name.ends_with(".bin") {
                return Err(INVALID);
            }
            let (host, path) = SITES[0];
            return self.request(
                "gh-proxy.com",
                &format!("/https://{host}{path}{name}"),
                max,
                progress,
                emit,
            );
        }
        let (host, path) = SITES[site];
        self.request(host, &format!("{path}{name}"), max, progress, emit)
    }
}
pub(crate) fn get_text(host: &str, path: &str, limit: usize) -> Result<String> {
    get_cancelable_text(host, path, limit, &AtomicBool::new(false))
}
pub(crate) fn get_cancelable_text(
    host: &str,
    path: &str,
    limit: usize,
    cancel: &AtomicBool,
) -> Result<String> {
    if cancel.load(Ordering::Acquire) {
        return Err("已取消");
    }
    if !path.starts_with('/')
        || path.contains(['\0', '\n', '\r'])
        || !host.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-'))
    {
        return Err(NETWORK);
    }
    let mut result = Vec::new();
    session()?.request(host, path, limit.min(4 * 1024 * 1024), &Progress::default(), &mut |b| {
        if cancel.load(Ordering::Acquire) {
            return Err("已取消");
        }
        result.extend_from_slice(b);
        Ok(())
    })?;
    if cancel.load(Ordering::Acquire) {
        return Err("已取消");
    }
    String::from_utf8(result).map_err(|_| NETWORK)
}
impl Http {
    fn request(
        &self,
        host: &str,
        path: &str,
        max: usize,
        progress: &Progress,
        emit: &mut dyn FnMut(&[u8]) -> Result<()>,
    ) -> Result<()> {
        progress.check()?;
        let (_server, req, status) = self.response(host, path)?;
        if status != 200 {
            return Err(NETWORK);
        }
        req.stream(max, progress, emit).map(|_| ())
    }
    // Keep the connection alive until the response body has been read.
    // Only the official release attachment downloader follows redirects.
    fn response(&self, host: &str, path: &str) -> Result<(Http, Http, u32)> {
        unsafe {
            let server = Http::open(WinHttpConnect(self.0, wide(host).as_ptr(), 443, 0))?;
            let req = Http::open(WinHttpOpenRequest(
                server.0,
                0,
                wide(path).as_ptr(),
                0,
                0,
                0,
                0x00800000 | 0x00000100,
            ))?;
            // No downgrade or redirection to a different host. Don't forward
            // cookies or Windows credentials to an update server.
            if WinHttpSetOption(req.0, 63, &7, 4) == 0
                || WinHttpSendRequest(
                    req.0,
                    wide("Cache-Control: no-cache\r\n").as_ptr(),
                    u32::MAX,
                    0,
                    0,
                    0,
                    0,
                ) == 0
                || WinHttpReceiveResponse(req.0, 0) == 0
            {
                return Err(NETWORK);
            }
            let mut status = 0;
            if WinHttpQueryHeaders(req.0, 0x20000013, 0, &mut status, &mut 4, 0) == 0 {
                return Err(NETWORK);
            }
            Ok((server, req, status))
        }
    }
    fn stream(
        &self,
        max: usize,
        progress: &Progress,
        emit: &mut dyn FnMut(&[u8]) -> Result<()>,
    ) -> Result<usize> {
        unsafe {
            let mut buf = [0u8; 32768];
            let mut total = 0;
            loop {
                progress.check()?;
                let mut n = 0;
                if WinHttpReadData(self.0, buf.as_mut_ptr(), buf.len() as u32, &mut n) == 0 {
                    return Err(NETWORK);
                }
                if n == 0 {
                    return Ok(total);
                }
                total += n as usize;
                if total > max {
                    return Err(INVALID);
                }
                emit(&buf[..n as usize])?;
            }
        }
    }
}
fn session() -> Result<Http> {
    unsafe {
        let h = Http::open(WinHttpOpen(wide("Qige/3").as_ptr(), 4, 0, 0, 0))?;
        if WinHttpSetTimeouts(h.0, 5000, 6000, 8000, 20000) == 0 {
            return Err(NETWORK);
        }
        Ok(h)
    }
}
fn version(tag: &str) -> Result<[i32; 3]> {
    let units = wide(tag);
    let mut parts = [0; 3];
    if unsafe { upgrade::qige_version(units.as_ptr(), (units.len() - 1) as i32, &mut parts) } == 1
        && parts.iter().all(|n| *n <= 65534)
    {
        Ok(parts)
    } else {
        Err(META)
    }
}
pub fn digest(path: &Path) -> Result<String> {
    let f = locked(path)?;
    let mut digest = [0; 32];
    if unsafe { upgrade::qige_digest(f.as_raw_handle() as usize, digest.as_mut_ptr(), 32) } != 1 {
        return Err(INVALID);
    }
    Ok(digest.iter().map(|b| format!("{b:02x}")).collect())
}
fn locked(path: &Path) -> Result<File> {
    OpenOptions::new().read(true).share_mode(1).open(path).map_err(|_| IO)
}
fn hex(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))
}
#[derive(Clone, Debug)]
struct Release {
    tag: String,
    size: u64,
    hash: String,
    parts: Vec<String>,
    source: usize,
}
impl Release {
    fn github(bytes: &[u8]) -> Result<Self> {
        let mut fields = std::str::from_utf8(bytes).map_err(|_| META)?.lines();
        if fields.next() != Some("QIGE-RUST-WIN64/1") {
            return Err(META);
        }
        let tag = fields.next().ok_or(META)?;
        version(tag)?;
        let size: u64 = fields.next().ok_or(META)?.parse().map_err(|_| META)?;
        let hash = fields.next().ok_or(META)?;
        let parts: Vec<_> = fields.map(str::to_owned).collect();
        if !(4096..=MAX).contains(&size)
            || !hex(hash)
            || parts.len() != size.div_ceil(PART) as usize
            || parts.iter().any(|s| !hex(s))
        {
            return Err(META);
        }
        Ok(Self { tag: tag.into(), size, hash: hash.into(), parts, source: 0 })
    }
    fn gitee(bytes: &[u8]) -> Result<Self> {
        use crate::data::{parse, Value};
        // The same JSON also carries the history. Only the release and its
        // single asset supply metadata. Reject ambiguous keys before lookup.
        fn fields(value: &Value, allowed: &[&str]) -> Result<()> {
            let Value::Obj(entries) = value else { return Err(META) };
            if entries.len() > allowed.len()
                || entries.iter().enumerate().any(|(i, (key, _))| {
                    !allowed.contains(&key.as_ref()) || entries[..i].iter().any(|(k, _)| k == key)
                })
            {
                return Err(META);
            }
            Ok(())
        }
        let doc = parse(bytes).map_err(|_| META)?;
        fields(&doc, &["tag_name", "draft", "prerelease", "update_branch", "assets", "changes", "change_format"])?;
        let tag = doc.text("tag_name");
        version(tag)?;
        if !matches!(doc.get("draft"), Value::Flag(false))
            || !matches!(doc.get("prerelease"), Value::Flag(false))
            || doc.text("update_branch") != "qige-updates"
        {
            return Err(META);
        }
        let [asset] = doc.get("assets").array() else { return Err(META) };
        fields(asset, &["name", "state", "size", "digest", "browser_download_url"])?;
        let Value::Int(size) = asset.get("size") else { return Err(META) };
        let hash = asset.text("digest").strip_prefix("sha256:").ok_or(META)?;
        if asset.text("name") != NAME
            || asset.text("state") != "uploaded"
            || !(4096..=MAX as i64).contains(size)
            || !hex(hash)
            // This field is shared with GitHub. Never request its contents.
            || asset.text("browser_download_url")
                != format!("https://github.com/ViolentDragon/startGeek/releases/download/{tag}/{NAME}")
        {
            return Err(META);
        }
        Ok(Self { tag: tag.into(), size: *size as u64, hash: hash.into(), parts: Vec::new(), source: 1 })
    }
}
fn read_release(src: &impl Source, site: usize, progress: &Progress) -> Result<Release> {
    let (name, limit) = match site {
        0 => ("Qige-Native.txt", 4096),
        1 => (GITEE_MANIFEST, 256 * 1024),
        _ => return Err(META),
    };
    progress.check()?;
    let mut bytes = Vec::new();
    src.read(site, name, limit, progress, &mut |b| {
        progress.check()?;
        if b.len() > limit - bytes.len() {
            return Err(META);
        }
        bytes.extend_from_slice(b);
        Ok(())
    })?;
    progress.check()?;
    if site == 0 { Release::github(&bytes) } else { Release::gitee(&bytes) }
}
fn check(src: &impl Source, mode: i32, progress: &Progress) -> Result<Option<Release>> {
    let mut best = None;
    let mut error = NETWORK;
    for site in 0..2 {
        let origin = if mode == MIRROR_MODE { 1 } else { mode };
        if origin > 0 && site + 1 != origin as usize {
            continue;
        }
        match read_release(src, site, progress) {
            Ok(release) => {
                if version(&release.tag)? > version(&format!("v{VERSION}"))? {
                    let mut release = release;
                    if mode == MIRROR_MODE {
                        release.source = MIRROR_SITE;
                    }
                    return Ok(Some(release));
                }
                best = Some(());
            }
            Err(STOP) => return Err(STOP),
            Err(e) => error = e,
        }
    }
    best.map(|_| None).ok_or(error)
}
fn preview_identity(path: &Path) -> Result<String> {
    let mut file = locked(path)?;
    let read = |f: &mut File, offset, buf: &mut [u8]| -> Result<()> {
        f.seek(SeekFrom::Start(offset)).and_then(|_| f.read_exact(buf)).map_err(|_| INVALID)
    };
    let mut dos = [0; 64];
    read(&mut file, 0, &mut dos)?;
    let mut pe = [0; 264];
    read(&mut file, u32::from_le_bytes(dos[60..64].try_into().unwrap()) as u64, &mut pe)?;
    if &dos[..2] != b"MZ"
        || &pe[..6] != b"PE\0\0\x64\x86"
        || pe[24..26] != [11, 2]
        || pe[92..94] != [2, 0]
        || pe[248..256] != [0; 8]
    {
        return Err(INVALID);
    }
    version_info(path)
}
fn version_info(path: &Path) -> Result<String> {
    let name = path16(path);
    unsafe {
        let len = GetFileVersionInfoSizeW(name.as_ptr(), &mut 0);
        if !(1..=1048576).contains(&len) {
            return Err(INVALID);
        }
        let mut data = vec![0; len as usize];
        if GetFileVersionInfoW(name.as_ptr(), 0, len, data.as_mut_ptr()) == 0 {
            return Err(INVALID);
        }
        let attr = |key: &str| -> Result<String> {
            for language in ["080404b0", "000004b0", "040904b0"] {
                let key = wide(&format!(r"\StringFileInfo\{language}\{key}"));
                let mut n = 0;
                let mut p = ptr::null();
                if VerQueryValueW(data.as_ptr(), key.as_ptr(), &mut p, &mut n) != 0
                    && !p.is_null()
                    && n <= 256
                {
                    return Ok(string(std::slice::from_raw_parts(p, n as usize)));
                }
            }
            Err(INVALID)
        };
        if attr("OriginalFilename")? != NAME || attr("ProductName")? != "启格" {
            return Err(INVALID);
        }
        let tag = format!("v{}", attr("ProductVersion")?);
        version(&tag)?;
        Ok(tag)
    }
}
fn checked(path: &Path, r: &Release) -> Result<File> {
    let lock = locked(path)?;
    if lock.metadata().map_err(|_| IO)?.len() != r.size
        || digest(path)? != r.hash
        || preview_identity(path)? != r.tag
    {
        return Err(INVALID);
    }
    Ok(lock)
}
struct Scratch(PathBuf);
impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}
fn fresh(path: PathBuf) -> Result<(Scratch, File)> {
    let file = OpenOptions::new().create_new(true).write(true).open(&path).map_err(|_| IO)?;
    Ok((Scratch(path), file))
}
fn fetch(src: &impl Source, r: &Release, dir: &Path, auto: bool, progress: &Progress) -> Result<PathBuf> {
    let result = fetch_one(src, r, dir, progress);
    if !auto || r.source >= SITES.len() || !matches!(result, Err(NETWORK | INVALID)) {
        return result;
    }
    // Never mix sources on the strength of a tag alone. Fetch independent
    // metadata before changing between segments and a release attachment.
    let other = read_release(src, 1 - r.source, progress)?;
    if other.tag != r.tag || other.size != r.size || other.hash != r.hash {
        return Err(INVALID);
    }
    progress.bytes.store(0, Ordering::Relaxed);
    let path = fetch_one(src, &other, dir, progress)?;
    for hash in &r.parts {
        let _ = fs::remove_file(dir.join(format!("{hash}.bin")));
    }
    Ok(path)
}
// Resume GitHub at a verified part boundary. Stream the Gitee attachment to
// the staging file. Both must pass the same whole-file and PE checks.
fn fetch_one(src: &impl Source, r: &Release, dir: &Path, progress: &Progress) -> Result<PathBuf> {
    progress.check()?;
    fs::create_dir_all(dir).map_err(|_| IO)?;
    let final_file = dir.join(format!("{}.exe", r.hash));
    if final_file.exists() {
        if checked(&final_file, r).is_ok() {
            return Ok(final_file);
        }
        fs::remove_file(&final_file).map_err(|_| IO)?;
    }
    let (staging, mut out) = fresh(dir.join(format!("{}-{}.partial", r.hash, std::process::id())))?;
    if r.source == 1 {
        let mut done = 0;
        src.read(1, &r.tag, r.size as usize, progress, &mut |buf| {
            progress.check()?;
            if buf.len() as u64 > r.size - done {
                return Err(INVALID);
            }
            out.write_all(buf).map_err(|_| IO)?;
            done += buf.len() as u64;
            progress.bytes.store(done, Ordering::Relaxed);
            Ok(())
        })?;
        if done != r.size {
            return Err(INVALID);
        }
    }
    for (i, hash) in r.parts.iter().enumerate() {
        progress.check()?;
        let file = dir.join(format!("{hash}.bin"));
        let offset = i as u64 * PART;
        let len = (r.size - offset).min(PART);
        let valid = || {
            fs::symlink_metadata(&file).is_ok_and(|m| m.is_file() && m.len() == len)
                && digest(&file).as_ref() == Ok(hash)
        };
        if !valid() {
            if file.exists() {
                fs::remove_file(&file).map_err(|_| IO)?;
            }
            let mut last = Err(NETWORK);
            for &site in if r.source == MIRROR_SITE { &[MIRROR_SITE, 0][..] } else { &[0][..] } {
                progress.check()?;
                let (temp, mut part) = fresh(dir.join(format!("{}-{i}.tmp", std::process::id())))?;
                let mut done = 0;
                let res = src.read(
                    site,
                    &format!("Qige-Native-{i:02}.bin"),
                    len as usize,
                    progress,
                    &mut |buf| {
                        progress.check()?;
                        if buf.len() as u64 > len - done {
                            return Err(INVALID);
                        }
                        part.write_all(buf).map_err(|_| IO)?;
                        done += buf.len() as u64;
                        progress.bytes.store(offset + done, Ordering::Relaxed);
                        Ok(())
                    },
                );
                drop(part);
                last = res.and_then(|_| {
                    if done == len && digest(&temp.0)? == *hash {
                        Ok(())
                    } else {
                        Err(INVALID)
                    }
                });
                if last.is_ok() {
                    fs::rename(&temp.0, &file).map_err(|_| IO)?;
                    break;
                }
                if !matches!(last, Err(NETWORK | INVALID)) {
                    break;
                }
            }
            last?;
        }
        progress.check()?;
        let mut part = locked(&file)?;
        if std::io::copy(&mut part, &mut out).map_err(|_| IO)? != len {
            return Err(INVALID);
        }
        progress.bytes.store(offset + len, Ordering::Relaxed);
    }
    out.sync_all().map_err(|_| IO)?;
    drop(out);
    progress.check()?;
    drop(checked(&staging.0, r)?);
    progress.check()?;
    fs::rename(&staging.0, &final_file).map_err(|_| IO)?;
    for hash in &r.parts {
        let _ = fs::remove_file(dir.join(format!("{hash}.bin")));
    }
    Ok(final_file)
}

#[cfg(not(native_test))]
mod install {
    use super::*;
    use std::process::Command;
    struct Handle(H);
    impl Drop for Handle {
        fn drop(&mut self) {
            unsafe {
                CloseHandle(self.0);
            }
        }
    }
    fn event(pid: u32) -> Vec<u16> {
        wide(&format!("Local\\Qige.Rust.Update.{pid}"))
    }
    fn cache() -> Result<PathBuf> {
        Ok(PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(IO)?).join("QigeLauncher").join("updates"))
    }
    pub(super) fn launch(stage: &Path, r: &Release) -> Result<()> {
        let current = std::env::current_exe().map_err(|_| IO)?;
        if current.file_name().and_then(|n| n.to_str()) != Some(NAME) {
            return Err("请将主程序文件名恢复为 Qige.exe 后再安装");
        }
        let _guard = checked(stage, r)?;
        if stage != cache()?.join(format!("{}.exe", r.hash))
            || version(&preview_identity(&current)?)? >= version(&r.tag)?
        {
            return Err(INVALID);
        }
        let pid = std::process::id();
        let ready = Handle(unsafe { CreateEventW(0, 0, 0, event(pid).as_ptr()) });
        if ready.0 == 0 {
            return Err(IO);
        }
        let mut child =
            Command::new(stage).args(["--install-native", &pid.to_string()]).spawn().map_err(|_| IO)?;
        if unsafe { WaitForSingleObject(ready.0, 12000) } != 0 {
            let _ = child.kill();
            let _ = child.wait();
            return Err("无法启动更新，请检查程序目录是否可写");
        }
        Ok(())
    }
    fn apply(pid: u32) -> Result<()> {
        let me = std::env::current_exe().map_err(|_| IO)?;
        let hash = digest(&me)?;
        if me != cache()?.join(format!("{hash}.exe")) {
            return Err(INVALID);
        }
        let parent = Handle(unsafe { OpenProcess(0x101000, 0, pid) });
        let ready = Handle(unsafe { OpenEventW(2, 0, event(pid).as_ptr()) });
        let mut path = vec![0; 32768];
        let mut n = path.len() as u32;
        if parent.0 == 0
            || ready.0 == 0
            || unsafe { QueryFullProcessImageNameW(parent.0, 0, path.as_mut_ptr(), &mut n) } == 0
        {
            return Err(INVALID);
        }
        // No target argument is accepted. Only update the parent application.
        let target = PathBuf::from(String::from_utf16(&path[..n as usize]).map_err(|_| IO)?);
        let old = preview_identity(&target)?;
        if target.file_name().and_then(|n| n.to_str()) != Some(NAME)
            || version(&old)? >= version(&preview_identity(&me)?)?
            || fs::symlink_metadata(&target).map_err(|_| IO)?.file_type().is_symlink()
        {
            return Err(INVALID);
        }
        let old_digest = digest(&target)?;
        let (package, mut file) = fresh(target.with_file_name(format!(".Qige-Native-{pid}.new")))?;
        let mut src = locked(&me)?;
        std::io::copy(&mut src, &mut file).map_err(|_| IO)?;
        file.sync_all().map_err(|_| IO)?;
        drop(file);
        if digest(&package.0)? != hash {
            return Err(INVALID);
        }
        if unsafe { SetEvent(ready.0) } == 0 || unsafe { WaitForSingleObject(parent.0, 30000) } != 0 {
            return Err(IO);
        }
        if digest(&target)? != old_digest || digest(&package.0)? != hash {
            return Err(INVALID);
        }
        if commit(&package.0, &target).is_err() {
            let _ = Command::new(&target).spawn();
            return Err(IO);
        }
        Command::new(&target).args(["--updated-native", &hash]).spawn().map_err(|_| IO)?;
        Ok(())
    }
    pub(super) fn command() -> Option<i32> {
        let mut a = std::env::args_os().skip(1);
        let mode = a.next()?;
        if mode == "--install-native" {
            let pid = a.next().and_then(|n| n.to_str()?.parse().ok());
            let result = pid.ok_or(INVALID).and_then(apply);
            if let Err(msg) = result {
                tip(0, msg);
                return Some(1);
            }
            return Some(0);
        }
        if mode == "--updated-native" {
            let hash = a.next()?.into_string().ok()?;
            if hex(&hash) {
                thread::spawn(move || {
                    let (Ok(dir), Ok(exe)) = (cache(), std::env::current_exe()) else { return };
                    let stage = dir.join(format!("{hash}.exe"));
                    if digest(&exe).as_ref() == Ok(&hash) && digest(&stage).as_ref() == Ok(&hash) {
                        for _ in 0..40 {
                            if fs::remove_file(&stage).is_ok() {
                                break;
                            }
                            thread::sleep(Duration::from_millis(250));
                        }
                    }
                });
            }
        }
        None
    }
}
#[cfg(not(any(native_test, native_assistant)))]
pub fn installer() -> Option<i32> {
    legacy_install::command().or_else(install::command)
}

fn commit(package: &Path, target: &Path) -> Result<()> {
    if !target.is_file() || package.parent() != target.parent() {
        return Err(IO);
    }
    let result =
        unsafe { ReplaceFileW(path16(target).as_ptr(), path16(package).as_ptr(), ptr::null(), 0, 0, 0) };
    if result == 0 {
        Err(IO)
    } else {
        Ok(())
    }
}

enum Done {
    Checked(Option<Release>),
    Ready(Release, PathBuf),
    Exit,
}
#[derive(Clone)]
enum State {
    Idle,
    Checking,
    Current,
    Available(Release),
    Downloading(Release),
    Ready(Release, PathBuf),
    Installing,
}
pub struct Service {
    state: State,
    rx: Option<mpsc::Receiver<Result<Done>>>,
    progress: Arc<Progress>,
    error: Option<&'static str>,
    next: Instant,
    auto: bool,
}
impl Default for Service {
    fn default() -> Self {
        Self {
            state: State::Idle,
            rx: None,
            progress: Arc::default(),
            error: None,
            next: Instant::now() + Duration::from_secs(45),
            auto: false,
        }
    }
}
impl Drop for Service {
    fn drop(&mut self) {
        self.cancel();
    }
}
impl Service {
    pub fn latest(&self) -> &str {
        match &self.state {
            State::Current => VERSION,
            State::Available(r) | State::Downloading(r) | State::Ready(r, _) => &r.tag,
            State::Checking => "检查中…",
            State::Installing => "正在安装",
            State::Idle => "尚未检查",
        }
    }
    pub fn label(&self) -> &'static str {
        match self.state {
            State::Idle | State::Current => "检查更新",
            State::Checking => "检查中…",
            State::Available(_) => "下载更新",
            State::Downloading(_) => "正在下载",
            State::Ready(..) => "保存并重启安装",
            State::Installing => "正在安装",
        }
    }
    pub fn note(&self) -> String {
        if let Some(msg) = self.error {
            return msg.into();
        }
        match &self.state {
            State::Idle => "可从 GitHub 或 Gitee 获取启格更新。".into(),
            State::Checking => "正在检查更新…".into(),
            State::Current => "当前已是最新版本".into(),
            State::Available(r) => format!("发现 {}  ·  {:.1} MiB", r.tag, r.size as f64 / 1048576.),
            State::Downloading(r) => format!("正在下载 {}  ·  {}%", r.tag, self.percent().unwrap_or(0)),
            State::Ready(r, _) => format!("{} 已校验，点击安装后将重启启格。", r.tag),
            State::Installing => "正在校验并准备重启，请稍候…".into(),
        }
    }
    pub fn ready(&self) -> bool {
        matches!(self.state, State::Ready(..))
    }
    pub fn available(&self) -> bool {
        matches!(self.state, State::Available(_) | State::Ready(..))
    }
    pub fn can_download(&self) -> bool {
        matches!(self.state, State::Available(_)) && !self.busy()
    }
    pub fn update_title(&self) -> &'static str {
        match self.state {
            State::Ready(..) => "启格更新已就绪",
            State::Downloading(_) => "启格正在后台下载",
            State::Available(_) if self.error.is_some() => "启格更新失败",
            _ => "启格有更新",
        }
    }
    #[cfg(native_test)]
    pub fn fixture_notice(&mut self, kind: usize) {
        let r = Release {
            tag: "v65000.0.0".into(),
            size: 4096,
            hash: String::new(),
            parts: Vec::new(),
            source: 0,
        };
        self.state = match kind {
            1 => State::Available(r),
            2 => State::Downloading(r),
            3 => State::Ready(r, PathBuf::new()),
            _ => State::Idle,
        };
    }
    pub fn installing(&self) -> bool {
        matches!(self.state, State::Installing)
    }
    pub fn busy(&self) -> bool {
        self.rx.is_some()
    }
    pub fn reset(&mut self) {
        if !self.busy() {
            self.state = State::Idle;
            self.error = None;
            self.next = Instant::now() + Duration::from_secs(45);
        }
    }
    pub fn percent(&self) -> Option<u64> {
        match &self.state {
            State::Downloading(r) => {
                Some((self.progress.bytes.load(Ordering::Relaxed) * 100 / r.size).min(100))
            }
            _ => None,
        }
    }
    pub fn cancel(&self) {
        if !self.installing() {
            self.progress.stop.store(true, Ordering::Relaxed);
        }
    }
    pub fn begin(&mut self, folder: &Path, mode: i32, auto: bool) {
        if self.busy() {
            return;
        }
        self.auto = auto;
        self.error = None;
        let mode = mode.clamp(0, MIRROR_MODE);
        let (tx, rx) = mpsc::channel();
        self.rx = Some(rx);
        self.progress = Arc::default();
        let progress = self.progress.clone();
        let old = self.state.clone();
        self.state = match &old {
            State::Available(r) => State::Downloading(r.clone()),
            State::Ready(..) => State::Installing,
            _ => State::Checking,
        };
        let directory = folder.join("updates");
        thread::spawn(move || {
            let result = (|| match old {
                State::Available(r) => {
                    let path = fetch(&session()?, &r, &directory, mode == 0, &progress)?;
                    Ok(Done::Ready(r, path))
                }
                State::Ready(r, path) => {
                    #[cfg(not(native_test))]
                    {
                        install::launch(&path, &r)?;
                    }
                    #[cfg(native_test)]
                    {
                        let _ = (path, r);
                        panic!("test cannot launch installer");
                    }
                    #[cfg(not(native_test))]
                    Ok(Done::Exit)
                }
                _ => check(&session()?, mode, &progress).map(Done::Checked),
            })();
            let _ = tx.send(result);
        });
    }
    // The UI consumes the result on its own thread. Installation is always explicit.
    pub fn poll(&mut self, folder: &Path, mode: i32, enabled: bool, download: bool) -> (bool, bool) {
        let Some(rx) = &self.rx else {
            if enabled && Instant::now() >= self.next && !self.ready() {
                self.reset();
                self.begin(folder, mode, true);
                return (true, false);
            }
            return (false, false);
        };
        let result = match rx.try_recv() {
            Ok(v) => v,
            Err(mpsc::TryRecvError::Empty) => return (false, false),
            Err(_) => Err(NETWORK),
        };
        self.rx = None;
        self.next = Instant::now() + Duration::from_secs(6 * 3600);
        match result {
            Ok(Done::Checked(None)) => self.state = State::Current,
            Ok(Done::Checked(Some(r))) => {
                self.state = State::Available(r);
                if self.auto && download && enabled {
                    self.begin(folder, mode, true);
                }
            }
            Ok(Done::Ready(r, path)) => self.state = State::Ready(r, path),
            Ok(Done::Exit) => return (true, true),
            Err(msg) => {
                self.error = Some(msg);
                self.next = Instant::now() + Duration::from_secs(1800);
                self.state = match &self.state {
                    State::Downloading(r) if msg != INVALID => State::Available(r.clone()),
                    _ => State::Idle,
                };
            }
        }
        (true, false)
    }
}

#[cfg(native_assistant)]
pub fn assistant() -> Result<()> {
    let mut choice = pick(0, "启格主程序\0Qige.exe\0", false);
    let Some(file) = choice.pop() else { return Ok(()) };
    let target = PathBuf::from(file);
    if target.file_name().and_then(|n| n.to_str()) != Some(NAME)
        || !target.is_absolute()
        || !fs::symlink_metadata(&target).is_ok_and(|m| m.is_file() && !m.file_type().is_symlink())
    {
        return Err("请选择已安装的启格主程序 Qige.exe。");
    }
    let original = digest(&target)?;
    let old = version(&version_info(&target)?)?;
    let p = Progress::default();
    let src = session()?;
    let mut found = None;
    for site in 0..SITES.len() {
        let Ok(release) = read_release(&src, site, &p) else { continue };
        if found.as_ref().is_none_or(|(v, _)| version(&release.tag).is_ok_and(|n| n > *v)) {
            found = Some((version(&release.tag)?, release));
        }
    }
    let (latest, r) = found.ok_or(NETWORK)?;
    if latest <= old {
        tip(0, "当前已是最新版本。");
        return Ok(());
    }
    let question = format!(
        "将以下主程序升级到 {}？\n{}\n\n请先退出启格。收纳库和个人设置将保留。",
        r.tag,
        target.display()
    );
    if unsafe { MessageBoxW(0, wide(&question).as_ptr(), wide("启格升级助手").as_ptr(), 0x124) } != 6 {
        return Ok(());
    }
    let folder = std::env::current_exe().map_err(|_| IO)?.parent().ok_or(IO)?.to_path_buf();
    let package = fetch(&src, &r, &folder.join("updates"), true, &p)?;
    let mut src = checked(&package, &r)?;
    let (tmp, mut out) = fresh(target.with_file_name(format!(".Qige-{}.new", std::process::id())))?;
    std::io::copy(&mut src, &mut out).map_err(|_| IO)?;
    out.sync_all().map_err(|_| IO)?;
    drop(out);
    drop(checked(&tmp.0, &r)?);
    if digest(&target)? != original {
        return Err("程序文件已更改，请重新选择。");
    }
    commit(&tmp.0, &target)?;
    drop(src);
    let _ = fs::remove_file(package);
    std::process::Command::new(&target).spawn().map_err(|_| IO)?;
    Ok(())
}

#[cfg(any(native_test, native_assistant))]
pub fn verify_published(base: &Path, preview: &Path) -> Result<()> {
    let src = session()?;
    let expected = digest(preview)?;
    let tag = preview_identity(preview)?;
    for site in 0..SITES.len() {
        let p = Progress::default();
        let dir = base.join(format!("verify-source-{}-{}", std::process::id(), site));
        println!("Fetching from {}", SITES[site].0);
        let r = read_release(&src, site, &p)?;
        if r.hash != expected || r.tag != tag {
            return Err(INVALID);
        }
        fs::create_dir(&dir).map_err(|_| IO)?;
        let package = fetch(&src, &r, &dir, false, &p)?;
        drop(checked(&package, &r)?);
        let kind = if site == 1 { "1 attachment".to_owned() } else { format!("{} parts", r.parts.len()) };
        println!("PASS {} {} bytes {} sha256={}", r.tag, r.size, kind, r.hash);
        fs::remove_file(package).map_err(|_| IO)?;
        fs::remove_dir(dir).map_err(|_| IO)?;
    }
    Ok(())
}

#[cfg(native_test)]
pub fn test(base: &Path, preview: &Path) {
    legacy_install::check(base, preview);
    gitee_download::test();
    use std::cell::Cell;
    struct Fixture<'a> {
        payload: &'a [u8],
        meta: Vec<u8>,
        json: String,
        reads: Cell<usize>,
        full_reads: Cell<usize>,
        no_github: bool,
        bad: bool,
    }
    impl Source for Fixture<'_> {
        fn read(
            &self,
            site: usize,
            name: &str,
            max: usize,
            progress: &Progress,
            emit: &mut dyn FnMut(&[u8]) -> Result<()>,
        ) -> Result<()> {
            progress.check()?;
            if site == 1 {
                if name == GITEE_MANIFEST {
                    return emit(self.json.as_bytes());
                }
                version(name).unwrap();
                self.full_reads.set(self.full_reads.get() + 1);
                for piece in self.payload.chunks(32768) {
                    emit(piece)?;
                }
                return Ok(());
            }
            if site == 0 && self.no_github {
                return Err(NETWORK);
            }
            if name == "Qige-Native.txt" {
                assert_eq!(site, 0);
                return emit(&self.meta);
            }
            let i: usize = name.trim_start_matches("Qige-Native-").trim_end_matches(".bin").parse().unwrap();
            self.reads.set(self.reads.get() + 1);
            if i == 1 && self.bad {
                return emit(&[1, 2, 3]);
            }
            emit(&self.payload[i * PART as usize..i * PART as usize + max])
        }
    }
    assert!(Release::github(b"QIGE-RUST-WIN64/1\nv0.3.0\n23\nno").is_err());
    assert!(version("v0.3.0/../").is_err() && version("v0.03.0").is_err());
    let current = preview_identity(preview).unwrap();
    assert_eq!(current, format!("v{VERSION}"));
    assert!(preview_identity(&std::env::current_exe().unwrap()).is_err());
    let buf = fs::read(preview).unwrap();
    let hash = digest(preview).unwrap();
    let mut meta = format!("QIGE-RUST-WIN64/1\nv65534.0.0\n{}\n{hash}\n", buf.len());
    let json = format!(
        r#"{{"tag_name":"v65534.0.0","draft":false,"prerelease":false,"update_branch":"qige-updates",
            "assets":[{{"name":"Qige.exe","state":"uploaded","size":{},"digest":"sha256:{hash}",
            "browser_download_url":"https://github.com/ViolentDragon/startGeek/releases/download/v65534.0.0/Qige.exe"}}],
            "change_format":"product","changes":[{{"tag_name":"v0.1.0","summary":"旧版本"}}]}}"#,
        buf.len()
    );
    for (old, new) in [
        ("v65534.0.0", "v65534.0.0/.."),
        (r#""draft":false"#, r#""draft":true"#),
        (r#""prerelease":false"#, r#""prerelease":0"#),
        (r#""draft":false"#, r#""draft":false,"dr\u0061ft":true"#),
        (r#""size":"#, r#""size":4096,"size":"#),
        (r#""size":"#, r#""size":-"#),
        ("Qige.exe", "Qige.dll"),
        ("uploaded", "pending"),
        ("sha256:", "sha256:0"),
        ("github.com/", "github.com.example/"),
        ("qige-updates", "main"),
        ("[{", "[{}, {"),
    ] {
        assert!(Release::gitee(json.replace(old, new).as_bytes()).is_err(), "{new}");
    }
    let temp = base.join("piece");
    for part in buf.chunks(PART as usize) {
        fs::write(&temp, part).unwrap();
        meta += &format!("{}\n", digest(&temp).unwrap());
    }
    let mut src = Fixture {
        payload: &buf,
        meta: meta.into_bytes(),
        json,
        reads: Cell::new(0),
        full_reads: Cell::new(0),
        no_github: true,
        bad: true,
    };
    let dir = base.join("updates");
    let p = Progress::default();
    let gitee = check(&src, 0, &p).unwrap().unwrap();
    assert_eq!(gitee.source, 1);
    assert!(gitee.parts.is_empty());
    assert_eq!(check(&src, 2, &p).unwrap().unwrap().hash, hash);
    // The fixture rejects GitHub metadata. A working proxy must not bypass it.
    assert!(matches!(check(&src, MIRROR_MODE, &p), Err(NETWORK)));
    src.no_github = false;
    assert_eq!(check(&src, MIRROR_MODE, &p).unwrap().unwrap().source, MIRROR_SITE);
    let mut r = check(&src, 0, &p).unwrap().unwrap();
    assert_eq!(r.source, 0);
    assert_eq!(fetch(&src, &r, &dir, false, &p), Err(INVALID));
    assert_eq!(src.full_reads.get(), 0);
    src.bad = false;
    src.reads.set(0);
    // Reject a manifest which claims an incorrect product version.
    assert_eq!(fetch(&src, &r, &dir, false, &p), Err(INVALID));
    assert_eq!(src.reads.get(), r.parts.len() - 1);
    r.tag = current.clone();
    let candidate = fetch(&src, &r, &dir, false, &p).unwrap();
    assert_eq!(digest(&candidate).unwrap(), r.hash);
    assert_eq!(src.reads.get(), r.parts.len() - 1);
    let dest = dir.join("test-destination");
    fs::write(&dest, b"old").unwrap();
    assert!(commit(&temp, &dest).is_err());
    assert_eq!(fs::read(&dest).unwrap(), b"old");
    commit(&candidate, &dest).unwrap();
    assert_eq!(digest(&dest).unwrap(), r.hash);
    fs::remove_file(&dest).unwrap();
    fs::remove_file(temp).unwrap();
    // A valid GitHub manifest can be followed by an unavailable chunk.
    // A different Gitee tag, digest or length must not trigger a download.
    src.no_github = true;
    assert_eq!(fetch(&src, &r, &dir, true, &p), Err(INVALID));
    src.json = src.json.replace("v65534.0.0", &current);
    let mut wrong = r.clone();
    wrong.hash = "0".repeat(64);
    assert_eq!(fetch(&src, &wrong, &dir, true, &p), Err(INVALID));
    wrong = r.clone();
    wrong.size += 1;
    assert_eq!(fetch(&src, &wrong, &dir, true, &p), Err(INVALID));
    assert_eq!(src.full_reads.get(), 0);
    let candidate = fetch(&src, &r, &dir, true, &p).unwrap();
    assert_eq!(digest(&candidate).unwrap(), r.hash);
    assert_eq!(src.full_reads.get(), 1);
    fs::remove_file(candidate).unwrap();
    // Check both bounds, a bad whole-file digest and a bad PE version.
    let package = read_release(&src, 1, &p).unwrap();
    for size in [package.size - 1, package.size + 1] {
        let bad = Release { size, ..package.clone() };
        assert_eq!(fetch(&src, &bad, &dir, false, &p), Err(INVALID));
    }
    let bad = Release { hash: "0".repeat(64), ..package };
    assert_eq!(fetch(&src, &bad, &dir, false, &p), Err(INVALID));
    assert_eq!(fetch(&src, &gitee, &dir, false, &p), Err(INVALID));
    assert_eq!(src.full_reads.get(), 5);
    src.no_github = false;
    src.meta = String::from_utf8(src.meta).unwrap().replace("v65534.0.0", "v0.1.0").into_bytes();
    assert!(check(&src, 0, &p).unwrap().is_none());
    p.stop.store(true, Ordering::Relaxed);
    assert_eq!(check(&src, 0, &p).unwrap_err(), STOP);
    assert_eq!(fetch(&src, &r, &dir, true, &p), Err(STOP));
    assert_eq!(src.full_reads.get(), 5);
}
