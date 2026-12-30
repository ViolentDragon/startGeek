//! Desktop pet's explicit online source. A click checks up to five public
//! detail pages and requests at most one original via the site's own UI.
use crate::win::*;
use std::{
    collections::HashSet,
    fs::{self, File},
    io::{Read, Write},
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, Ordering},
    time::{Duration, Instant},
};

use crate::com;
#[path = "wallpaper_image.rs"]
mod image;
#[path = "wallpaper_view.rs"]
mod site;
type Result<T> = std::result::Result<T, &'static str>;
type Size = (i32, i32);
const LIMIT: u64 = 64 * 1024 * 1024;
const TEMP: &str = "暂时无法连接哲风";
const MISS: &str = "未找到高清原图";
const INVALID: &str = "原图校验失败";
const WRITE: &str = "无法保存壁纸";
const STOP: &str = "已取消换壁纸";
const WEB: &str = "请检查 WebView2";
const LINK: &str = "https://haowallpaper.com/homeViewLook/";
const HOME: &str = "/homeView";
const PAGE: u64 = 2 * 1024 * 1024;
fn running(cancel: &AtomicBool) -> Result<()> {
    if cancel.load(Ordering::Acquire) {
        Err(STOP)
    } else {
        Ok(())
    }
}
fn good_id(s: &str) -> bool {
    (8..=24).contains(&s.len()) && s.bytes().all(|b| b.is_ascii_digit())
}
fn ids(html: &str) -> Vec<String> {
    let mut known = HashSet::new();
    html.split("href=")
        .skip(1)
        .filter_map(|s| {
            let quote = s.get(..1)?;
            if !matches!(quote, "\"" | "'") {
                return None;
            }
            let id = s.get(1..)?.strip_prefix("/homeViewLook/")?.split_once(quote)?.0;
            (good_id(id) && known.insert(id)).then(|| id.into())
        })
        .take(2048)
        .collect()
}
fn metadata(html: &str) -> Option<Size> {
    let lower = html.to_ascii_lowercase();
    let mut at = 0;
    for _ in 0..128 {
        let script = at + lower.get(at..)?.find("<script")?;
        let start = script + lower.get(script..)?.find('>')? + 1;
        let end = start + lower.get(start..)?.find("</script>")?;
        at = end + 9;
        let tag = lower.get(script..start)?;
        if end - start > 65536 || !tag.contains("application/ld+json") {
            continue;
        }
        if let Ok(record) = crate::data::parse(&html.as_bytes()[start..end]) {
            if record.text("@type") == "ImageObject" {
                return Some((record.num("width", 0), record.num("height", 0)));
            }
        }
    }
    None
}
fn fits((w, h): Size, screen: Size) -> bool {
    h > 0 && w > h && w >= screen.0 && h >= screen.1 && w <= 8192 && (w as i64) * (h as i64) <= 36_000_000
}
extern "system" {
    fn GetSystemMetrics(index: i32) -> i32;
    fn EnumDisplayMonitors(
        dc: H,
        clip: H,
        callback: unsafe extern "system" fn(H, H, &Rect, H) -> i32,
        data: H,
    ) -> i32;
}
fn required() -> Size {
    unsafe extern "system" fn collect(_: H, _: H, b: &Rect, p: H) -> i32 {
        let size = &mut *(p as *mut Size);
        if b.w() >= b.h() {
            size.0 = size.0.max(b.w());
            size.1 = size.1.max(b.h());
        }
        1
    }
    unsafe {
        let mut size = (GetSystemMetrics(0), GetSystemMetrics(1));
        EnumDisplayMonitors(0, 0, collect, &mut size as *mut _ as H);
        size
    }
}
fn random() -> u64 {
    use std::hash::{BuildHasher, RandomState};
    RandomState::new().hash_one(std::process::id())
}
fn read_ids(path: &Path) -> Vec<String> {
    let mut s = String::new();
    if File::open(path).and_then(|f| f.take(65536).read_to_string(&mut s)).is_err() {
        return Vec::new();
    }
    s.lines().filter(|s| good_id(s)).take(2048).map(str::to_owned).collect()
}
fn save_ids(path: &Path, items: &[String]) {
    let staged = path.with_extension(format!("{}.tmp", random()));
    if let Ok(mut file) = File::create_new(&staged) {
        let ok = file.write_all(items.join("\n").as_bytes()).is_ok();
        drop(file);
        if !ok || fs::rename(&staged, path).is_err() {
            let _ = fs::remove_file(staged);
        }
    }
}
fn next(
    home: &str,
    seen: &[String],
    unsuitable: &mut Vec<String>,
    screen: Size,
    cancel: &AtomicBool,
    mut page: impl FnMut(&str) -> Result<String>,
) -> Result<(String, Size)> {
    let mut pool = ids(home);
    let available: HashSet<_> = pool.iter().cloned().collect();
    unsuitable.retain(|id| available.contains(id));
    let blocked: HashSet<_> = unsuitable.iter().cloned().collect();
    pool.retain(|id| Some(id) != seen.first() && !blocked.contains(id));
    let history: HashSet<_> = seen.iter().collect();
    pool.sort_by_cached_key(|id| (history.contains(id), random()));
    for id in pool.into_iter().take(5) {
        running(cancel)?;
        let Ok(info) = page(&format!("/homeViewLook/{id}")) else { continue };
        running(cancel)?;
        if let Some(size) = metadata(&info) {
            if fits(size, screen) {
                return Ok((id, size));
            }
            unsuitable.push(id);
        } else if info.contains("VideoObject") {
            unsuitable.push(id);
        }
    }
    running(cancel)?;
    Err(MISS)
}
fn directory(path: &Path) -> Result<()> {
    fs::create_dir_all(path).map_err(|_| WRITE)?;
    use std::os::windows::fs::MetadataExt;
    if path.symlink_metadata().is_ok_and(|m| m.is_dir() && m.file_attributes() & 0x400 == 0) {
        Ok(())
    } else {
        Err(WRITE)
    }
}
struct Temp(PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}
fn prepare(
    root: &Path,
    download: &Path,
    size: Size,
    cancel: &AtomicBool,
    screen: impl FnOnce() -> Size,
) -> Result<PathBuf> {
    running(cancel)?;
    let a = root.join("A");
    let b = root.join("B");
    let recent = |dir: &Path| {
        ["desktop.jpg", "desktop.png"]
            .iter()
            .filter_map(|n| dir.join(n).metadata().ok()?.modified().ok())
            .max()
    };
    let dir = if recent(&a) > recent(&b) { b } else { a };
    directory(&dir)?;
    running(cancel)?;
    let generated = Temp(dir.join(format!("{}.tmp", random())));
    let ext = image::validate(download, &generated.0, size, cancel)?;
    let file = if ext == "webp" {
        "desktop.png"
    } else if ext == "jpg" {
        "desktop.jpg"
    } else {
        "desktop.png"
    };
    let ready = if ext == "webp" { &generated.0 } else { download };
    let path = dir.join(file);
    running(cancel)?;
    if !fits(size, screen()) {
        return Err(MISS);
    }
    running(cancel)?;
    fs::rename(ready, &path).map_err(|_| WRITE)?;
    let other = if file == "desktop.jpg" { "desktop.png" } else { "desktop.jpg" };
    let _ = fs::remove_file(dir.join(other));
    Ok(path)
}
fn install(root: &Path, download: &Path, size: Size, cancel: &AtomicBool) -> Result<()> {
    let path = prepare(root, download, size, cancel, required)?;
    running(cancel)?;
    let dir = path.parent().ok_or(WRITE)?;
    let file = path.file_name().and_then(|s| s.to_str()).ok_or(WRITE)?;
    let engine = super::engine::active();
    let project = dir.join("project.json");
    if engine.is_some() {
        // Only these locally authored static files are passed to the engine.
        let html=format!("<!doctype html><style>body{{margin:0;background:#111 url({file}) center/cover no-repeat;height:100vh}}</style>");
        let json =
            format!(r#"{{"title":"Qige Wallpaper","type":"web","file":"index.html","preview":"{file}"}}"#);
        for (name, text) in [("index.html", html), ("project.json", json)] {
            let tmp = Temp(dir.join(format!("{}.tmp", random())));
            File::create_new(&tmp.0).and_then(|mut f| f.write_all(text.as_bytes())).map_err(|_| WRITE)?;
            fs::rename(&tmp.0, dir.join(name)).map_err(|_| WRITE)?;
        }
    }
    running(cancel)?;
    let text = wide(path.to_str().ok_or(WRITE)?);
    if unsafe { super::SystemParametersInfoW(0x14, 0, text.as_ptr(), 3) } == 0 {
        return Err("壁纸切换失败");
    }
    if let Some(exe) = engine {
        if running(cancel).is_ok() {
            super::engine::control(&exe, Some(&project));
        }
    }
    Ok(())
}
fn change_once(base: &Path, cancel: &AtomicBool) -> Result<()> {
    running(cancel)?;
    directory(base)?;
    let root = base.join("PetWallpapers");
    directory(&root)?;
    let page = |path: &str| {
        running(cancel)?;
        let result = crate::update::get_cancelable_text("haowallpaper.com", path, PAGE as usize, cancel)
            .map_err(|_| TEMP);
        running(cancel)?;
        result
    };
    let home = page(HOME)?;
    let history = root.join("hao-round.txt");
    let skip = root.join("hao-skipped.txt");
    let mut seen = read_ids(&history);
    let screen = required();
    let dimensions = format!("{:05}{:05}", screen.0, screen.1);
    let mut bad = read_ids(&skip);
    if bad.first() == Some(&dimensions) {
        bad.remove(0);
    } else {
        bad.clear();
    }
    let chosen = next(&home, &seen, &mut bad, screen, cancel, page);
    bad.insert(0, dimensions);
    save_ids(&skip, &bad);
    let (id, size) = chosen?;
    running(cancel)?;
    let cache = base.join("HaoWallpaper");
    directory(&cache)?;
    let file = Temp(root.join(format!("download-{}.tmp", random())));
    let _apartment = site::Apartment::open()?;
    site::download(&cache, &format!("{LINK}{id}"), &file.0, cancel)?;
    running(cancel)?;
    install(&root, &file.0, size, cancel)?;
    if seen.contains(&id) {
        seen.clear();
    }
    seen.insert(0, id);
    seen.truncate(2048);
    save_ids(&history, &seen);
    Ok(())
}
pub(super) fn change(base: &Path, cancel: &AtomicBool) -> &'static str {
    change_once(base, cancel).err().unwrap_or("已更换哲风壁纸")
}

#[cfg(native_test)]
pub(super) fn check(base: &Path) {
    let home = r#"<a href="/homeViewLook/12345678"><a href='/homeViewLook/12345678'><a href='/homeViewLook/98765432'><a href='/homeViewLook/../x'>"#;
    assert_eq!(ids(home), ["12345678", "98765432"]);
    let page = r#"<script type="application/ld+json">{"@type":"ImageObject","width":3840,"height":2160,"contentUrl":"https://example.org/preview.jpg"}</script>"#;
    assert_eq!(metadata(page), Some((3840, 2160)));
    assert!(fits((3840, 2160), (2560, 1440)));
    for s in [(9000, 5000), (7680, 5120), (1080, 1920), (800, 600)] {
        assert!(!fits(s, (1920, 1080)));
    }
    let cancel = AtomicBool::new(false);
    let seen = ["12345678".to_owned()];
    let mut bad = Vec::new();
    let got = next(home, &seen, &mut bad, (1280, 800), &cancel, |_| Ok(page.into())).unwrap();
    assert_eq!(got.0, "98765432");
    assert!(next(home, &seen, &mut bad, (1280, 800), &cancel, |_| Ok("VideoObject".into())).is_err());
    assert_eq!(bad, ["98765432"]);
    let links = (0..9).map(|i| format!("href='/homeViewLook/1234567{i}'")).collect::<String>();
    let mut attempts = 0;
    assert_eq!(
        next(&links, &[], &mut bad, (1280, 800), &cancel, |_| {
            attempts += 1;
            Err(TEMP)
        }),
        Err(MISS)
    );
    assert_eq!(attempts, 5);
    cancel.store(true, Ordering::Relaxed);
    assert_eq!(next(home, &[], &mut bad, (1280, 800), &cancel, |_| panic!()), Err(STOP));
    let path = base.join("hao-synthetic-round.txt");
    save_ids(&path, &seen);
    assert_eq!(read_ids(&path), seen);
    fs::remove_file(path).unwrap();
    site::check(base);
    image::check(base);
}
