//! The sole accepted archive is the pinned upstream build checked by build-native.cmd.
//! Reading the embedded ZIP directly avoids shelling out or installing a runtime.
//! SHA-256 is checked for both newly expanded files and previously cached copies.
use std::{
    fs::{self, File, OpenOptions},
    io::Write,
    os::windows::{fs::OpenOptionsExt, io::AsRawHandle},
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, Ordering},
};

#[link_section = ".qige$20"]
static PHONE: [u8; include_bytes!(env!("QIGE_PHONE_ARCHIVE")).len()] = *include_bytes!(env!("QIGE_PHONE_ARCHIVE"));
pub(super) static ARCHIVE: &[u8] = &PHONE;
pub(super) const PACKAGE: &str = "scrcpy-win64-v5.0.1";
// Generated from the verified archive. Paths are always taken from this table.
// No filename from the ZIP is ever passed to a file-system API.
const MEMBERS: &[(&str, usize, &str)] = &[
    ("AdbWinApi.dll", 108184, "C1D653030B4BDE65D3E07E4D0B0979E17BE56DF1436CDD15528630F27808050D"),
    ("scrcpy.exe", 766717, "64BCEE493D9243DAB1E84093928014348738E31F3225E67558210E6B6CFB9CD6"),
    ("AdbWinUsbApi.dll", 73368, "0710E894D9B40F71A670C13C694079D564C92C1279DA382CFE4850983AAEBE1B"),
    ("avutil-61.dll", 1047552, "52EB504CED0EA6D9E936D348DF51C8AAEEC1CAE8FA4A7DBA339FEA87D7CCE725"),
    ("scrcpy.png", 6530, "8E8CA237898FAA16014CDD118396AF53405B423F3DB0508C50CC3EDCE08EB313"),
    ("open_a_terminal_here.bat", 5, "843758795A84D0D035A7D277AD29CC1FF1702048B4B61AE74B9E3439AE683423"),
    ("scrcpy-server", 733930, "764EB6F79811D5211FE9DF341120882BA9994C7A61B897D7BF3FB662E53BC536"),
    ("avcodec-63.dll", 8685568, "159928E3BBE7BEACA046CCF831FDF44F1E5559C0E63417F007889A6BB2C5DE88"),
    ("avformat-63.dll", 743424, "4DBB0C1C8262F7AE45E7EDC4866E26F53B358BF4FC7A0B971F15D1F2D7BAF22F"),
    ("swresample-7.dll", 139776, "7B57E891BF09C43422D79F98CF9D1830C4B1D48A251423CE5FB8C2048EB8FC1E"),
    ("disconnected.png", 4703, "E394873CD3E2CC3AB0CCA6212B10ED2A8A0FAD11A05675C8A9FA6F26F3AE12C0"),
    ("libusb-1.0.dll", 227005, "0C82E969C046D816507A2FE1E57253A334CB203BD6EA223194AD17C007154F32"),
    ("SDL3.dll", 5384859, "288AAF5B4F246BD84C276351867E3132CFCD9B0A9D25FB679C8D94B30CDF333E"),
    ("LICENSE.txt", 11387, "01C12035BF35AF37241298DC7AD538EB2A07E5C940437BC6876FEEAA9D1951D0"),
    ("adb.exe", 8273560, "B4A6B455702684652CCCF7B46258B29E653538904359A58FD4931CF3EF286B3F"),
    ("scrcpy-noconsole.vbs", 212, "3CCDA94C161F18CEF07C50D4D3C4913EB883D4B0FE3B939C35FAE52784FB1D2B"),
];
const DAMAGED: &str = "内置投屏组件校验失败，请重新获取完整的启格 Rust 版。";
const INSTALL: &str = "无法准备投屏组件，请关闭其他投屏窗口并检查本地应用目录。";

use super::super::deflate;
fn unpack(name: &str, size: usize, cancel: &AtomicBool) -> Option<Vec<u8>> {
    let expected = format!("{PACKAGE}/{name}");
    let data = deflate::entry(ARCHIVE, &expected)?.unpack(size, cancel)?;
    (data.len() == size).then_some(data)
}

fn verified(path: &Path, size: usize, hash: &str) -> Option<File> {
    let metadata = path.symlink_metadata().ok()?;
    if !metadata.is_file() || metadata.len() != size as u64 {
        return None;
    }
    let file = OpenOptions::new().read(true).share_mode(1).open(path).ok()?;
    let mut digest = [0; 32];
    if unsafe { crate::upgrade::qige_digest(file.as_raw_handle() as usize, digest.as_mut_ptr(), 32) } != 1 {
        return None;
    }
    if !digest.iter().enumerate().all(|(i, d)| u8::from_str_radix(&hash[i * 2..i * 2 + 2], 16) == Ok(*d)) {
        return None;
    }
    Some(file)
}

pub(super) struct Package {
    pub directory: PathBuf,
    // Keep the validated files open read-only until the mirror exits.
    _files: Vec<File>,
}
impl Package {
    pub fn prepare(base: &Path, cancel: &AtomicBool) -> Result<Self, &'static str> {
        let directory = base.join(PACKAGE);
        fs::create_dir_all(&directory).map_err(|_| INSTALL)?;
        if !directory.symlink_metadata().is_ok_and(|m| m.is_dir()) {
            return Err(INSTALL);
        }
        let mut files = Vec::with_capacity(MEMBERS.len());
        for &(name, size, hash) in MEMBERS {
            if cancel.load(Ordering::Relaxed) {
                return Err("操作已结束。");
            }
            let path = directory.join(name);
            let file = if let Some(good) = verified(&path, size, hash) {
                good
            } else {
                let data = unpack(name, size, cancel).ok_or(DAMAGED)?;
                let tmp = directory.join(format!(".{name}.{}.tmp", std::process::id()));
                let mut file = File::create_new(&tmp).map_err(|_| INSTALL)?;
                let result = (|| {
                    file.write_all(&data).map_err(|_| INSTALL)?;
                    drop(file);
                    drop(verified(&tmp, size, hash).ok_or(DAMAGED)?);
                    if cancel.load(Ordering::Relaxed) {
                        return Err("操作已结束。");
                    }
                    fs::rename(&tmp, &path).map_err(|_| INSTALL)?;
                    verified(&path, size, hash).ok_or(DAMAGED)
                })();
                if result.is_err() {
                    let _ = fs::remove_file(&tmp);
                }
                result?
            };
            files.push(file);
        }
        Ok(Self { directory, _files: files })
    }
}

#[cfg(native_test)]
pub(super) fn check() {
    let cancel = AtomicBool::new(false);
    deflate::check();
    assert!(unpack("../adb.exe", 1, &cancel).is_none());
    assert!(unpack("scrcpy.exe", 1, &cancel).is_none());
    let path = std::env::current_exe().unwrap();
    let nonce = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
    let base = path.parent().unwrap().join(format!("phone-fixture-{}-{nonce}", std::process::id()));
    fs::create_dir(&base).unwrap();
    let package = Package::prepare(&base, &cancel).unwrap();
    let dir = package.directory.clone();
    drop(package);
    let server = dir.join("scrcpy-server");
    let license = dir.join("LICENSE.txt");
    let ts = license.metadata().unwrap().modified().unwrap();
    let mut broken = fs::read(&server).unwrap();
    broken[0] ^= 1;
    fs::write(&server, &broken).unwrap();
    fs::remove_file(dir.join("AdbWinUsbApi.dll")).unwrap();
    let package = Package::prepare(&base, &cancel).unwrap();
    assert_eq!(ts, license.metadata().unwrap().modified().unwrap());
    assert_ne!(fs::read(&server).unwrap(), broken);
    assert!(dir.join("AdbWinUsbApi.dll").is_file());
    drop(package);
    for &(name, _, _) in MEMBERS {
        fs::remove_file(dir.join(name)).unwrap();
    }
    fs::remove_dir(&dir).unwrap();
    fs::remove_dir(&base).unwrap();
}
