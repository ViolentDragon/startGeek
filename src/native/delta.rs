//! Optional release helper. Never linked into the desktop application.
//! MSDelta receives raw files (including the resource section) just as in
//! existing Qige releases. All CLI paths are UTF-16; no shells are involved.
#[path = "../upgrade.rs"]
mod upgrade;
use std::{
    env,
    ffi::OsStr,
    fs::{self, File},
    io,
    os::windows::{ffi::OsStrExt, fs::OpenOptionsExt, io::AsRawHandle},
    path::{Path, PathBuf},
    ptr::null,
};

const RAW: i64 = 1;
const IGNORE_FILE_SIZE_LIMIT: i64 = 0x20000;
#[repr(C)]
#[derive(Default)]
struct Input {
    data: usize,
    length: usize,
    editable: i32,
}
type Wide = *const u16;
type Create =
    unsafe extern "system" fn(i64, i64, i64, Wide, Wide, Wide, Wide, Input, usize, u32, Wide) -> i32;
type Apply = unsafe extern "system" fn(i64, Wide, Wide, Wide) -> i32;
extern "system" {
    fn LoadLibraryExW(name: Wide, file: usize, flags: u32) -> usize;
    fn GetProcAddress(module: usize, name: *const u8) -> usize;
    fn FreeLibrary(module: usize) -> i32;
    fn MoveFileW(from: Wide, to: Wide) -> i32;
}
fn wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain([0]).collect()
}
fn checked(ok: i32) -> io::Result<()> {
    if ok == 0 {
        Err(io::Error::last_os_error())
    } else {
        Ok(())
    }
}
struct Library(usize);
impl Drop for Library {
    fn drop(&mut self) {
        unsafe {
            FreeLibrary(self.0);
        }
    }
}
struct Delta {
    _library: Library,
    create: Create,
    apply: Apply,
}
impl Delta {
    fn load() -> io::Result<Self> {
        let name = wide("msdelta.dll");
        unsafe {
            // LOAD_LIBRARY_SEARCH_SYSTEM32
            let handle = LoadLibraryExW(name.as_ptr(), 0, 0x800);
            if handle == 0 {
                return Err(io::Error::last_os_error());
            }
            let module = Library(handle);
            let create = GetProcAddress(handle, b"CreateDeltaW\0".as_ptr());
            if create == 0 {
                return Err(io::Error::last_os_error());
            }
            let apply = GetProcAddress(handle, b"ApplyDeltaW\0".as_ptr());
            if apply == 0 {
                return Err(io::Error::last_os_error());
            }
            Ok(Self {
                _library: module,
                create: std::mem::transmute::<usize, Create>(create),
                apply: std::mem::transmute::<usize, Apply>(apply),
            })
        }
    }
    fn create(&self, source: &Path, target: &Path, part: &Path, patch: &Path) -> io::Result<()> {
        let part = Part::new(part)?;
        let src = wide(source);
        let dst = wide(target);
        let out = wide(&part.0);
        checked(unsafe {
            (self.create)(
                RAW,
                IGNORE_FILE_SIZE_LIMIT,
                0,
                src.as_ptr(),
                dst.as_ptr(),
                null(),
                null(),
                Input::default(),
                0,
                0,
                out.as_ptr(),
            )
        })?;
        part.publish(patch)
    }
    fn restore(&self, source: &Path, patch: &Path, part: &Path) -> io::Result<Part> {
        let part = Part::new(part)?;
        let src = wide(source);
        let delta = wide(patch);
        let out = wide(&part.0);
        checked(unsafe { (self.apply)(0, src.as_ptr(), delta.as_ptr(), out.as_ptr()) })?;
        Ok(part)
    }
}

// Never expose partially written patches. Batch uses the worker PID so
// Stop-DeltaBuild can remove an interrupted part after waiting for exit.
struct Part(PathBuf);
impl Part {
    fn new(path: &Path) -> io::Result<Self> {
        File::options().write(true).create_new(true).open(path)?;
        Ok(Self(path.to_owned()))
    }
    fn publish(mut self, destination: &Path) -> io::Result<()> {
        let out = wide(destination);
        let temp = wide(&self.0);
        // MoveFileW refuses to replace a file created by a competing worker.
        checked(unsafe { MoveFileW(temp.as_ptr(), out.as_ptr()) })?;
        self.0.clear();
        Ok(())
    }
    fn verify(&self, expected: &str) -> io::Result<()> {
        let expected = expected.strip_prefix("sha256:").unwrap_or(expected);
        if expected.len() != 64 || !expected.bytes().all(|b| b.is_ascii_hexdigit()) {
            return Err(io::Error::other("expected a SHA-256 hexadecimal digest"));
        }
        let file = File::options().read(true).share_mode(1).open(&self.0)?;
        let mut bytes = [0u8; 32];
        if unsafe { upgrade::qige_digest(file.as_raw_handle() as usize, bytes.as_mut_ptr(), 32) } == 0 {
            return Err(io::Error::other("could not hash restored program"));
        }
        let hash: String = bytes.iter().map(|n| format!("{n:02x}")).collect();
        if !hash.eq_ignore_ascii_case(expected) {
            return Err(io::Error::other("restored program SHA-256 mismatch"));
        }
        Ok(())
    }
}
impl Drop for Part {
    fn drop(&mut self) {
        if !self.0.as_os_str().is_empty() {
            let _ = fs::remove_file(&self.0);
        }
    }
}

fn text(path: &Path) -> io::Result<&str> {
    path.to_str().ok_or_else(|| io::Error::other("expected ASCII argument"))
}
fn version(tag: &str) -> io::Result<[i32; 3]> {
    let s = wide(tag);
    let mut numbers = [0; 3];
    if unsafe { upgrade::qige_version(s.as_ptr(), (s.len() - 1) as i32, &mut numbers) } == 0 {
        return Err(io::Error::other("expected vMAJOR.MINOR.BUILD"));
    }
    Ok(numbers)
}
fn batch(api: &Delta, target: &Path, cache: &Path, tag: &str, bases: &[PathBuf]) -> io::Result<()> {
    let current = version(tag)?;
    let part = cache.join(format!("{tag}-{}.delta.part", std::process::id()));
    for item in bases {
        let base = text(item)?;
        let old = version(&format!("v{base}"))?;
        if current[..2] != old[..2] || current[2] <= old[2] {
            return Err(io::Error::other("base must be an older build on the same release line"));
        }
        let source = cache.join(format!("download-v{base}.exe"));
        let patch = cache.join(format!("{tag}-Qige-from-v{base}.delta"));
        if patch.exists() {
            continue;
        }
        if let Err(error) = api.create(&source, target, &part, &patch) {
            eprintln!("Skipping optional delta from {base}: {error}");
        }
    }
    Ok(())
}
fn temporary(dest: &Path) -> PathBuf {
    dest.with_file_name(format!("qige-check-{}.delta.part", std::process::id()))
}
fn run() -> io::Result<()> {
    let args: Vec<PathBuf> = env::args_os().skip(1).map(PathBuf::from).collect();
    let api = Delta::load()?;
    match args.as_slice(){
        [mode,target,cache,tag,versions @ ..] if mode==Path::new("batch") && !versions.is_empty()=>
            batch(&api,target,cache,text(tag)?,versions),
        [mode,src,target,out] if mode==Path::new("create")=>
            api.create(src,target,&temporary(out),out),
        [mode,src,patch,out] if mode==Path::new("apply")=>
            api.restore(src,patch,&temporary(out))?.publish(out),
        [mode,src,patch,expected] if mode==Path::new("verify")=>
            api.restore(src,patch,&temporary(patch))?.verify(text(expected)?),
        _=>Err(io::Error::other("usage: Qige-Delta create SOURCE TARGET PATCH | apply SOURCE PATCH TARGET | verify SOURCE PATCH SHA256 | batch TARGET CACHE TAG BASE...")),
    }
}
#[no_mangle]
pub extern "C" fn main() -> i32 {
    match run() {
        Ok(()) => 0,
        Err(error) => {
            eprintln!("Qige-Delta: {error}");
            1
        }
    }
}
