//! Only release attachments need redirects. WinHTTP still has automatic
//! redirects, authentication and cookies disabled on every individual hop.
use super::*;

const PROJECT: &str = "gitee.com";
const CDN: &str = "foruda.gitee.com";

fn destination(location: &str, tag: &str) -> Result<(&'static str, String)> {
    if location.len() > 4096 || !location.bytes().all(|c| c.is_ascii_graphic() && !matches!(c, b'\\' | b'#')) {
        return Err(INVALID);
    }
    let url = location.strip_prefix("https://").ok_or(INVALID)?;
    let (host, rest) = url.split_once('/').ok_or(INVALID)?;
    let path = rest.split('?').next().unwrap_or_default();
    if path.contains('%') || path.split('/').any(|s| matches!(s, "" | "." | "..")) {
        return Err(INVALID);
    }
    let target = match host {
        PROJECT => {
            let route = path.strip_prefix("silencedragon/startGeek/")
                .or_else(|| path.strip_prefix("silencedragon/start-geek/")).ok_or(INVALID)?;
            if route != format!("releases/download/{tag}/{NAME}") && !route.starts_with("attach_files/") {
                return Err(INVALID);
            }
            PROJECT
        }
        CDN if path.starts_with("attach_file/") => CDN,
        _ => return Err(INVALID),
    };
    Ok((target, format!("/{rest}")))
}

impl Http {
    pub(super) fn gitee_file(
        &self,
        tag: &str,
        size: usize,
        progress: &Progress,
        emit: &mut dyn FnMut(&[u8]) -> Result<()>,
    ) -> Result<()> {
        version(tag)?;
        if !(4096..=MAX as usize).contains(&size) {
            return Err(META);
        }
        let mut host = PROJECT;
        let mut path = format!("/silencedragon/startGeek/releases/download/{tag}/{NAME}");
        for _ in 0..5 {
            progress.check()?;
            let (_connection, request, status) = self.response(host, &path)?;
            match status {
                200 => {
                    let count = request.stream(size, progress, emit)?;
                    return if count == size { Ok(()) } else { Err(INVALID) };
                }
                301 | 302 | 303 | 307 | 308 if host == PROJECT => {
                    // The returned byte count excludes the UTF-16 terminator.
                    const WINHTTP_QUERY_LOCATION: u32 = 33;
                    let mut buffer = [0u16; 4097];
                    let mut bytes = std::mem::size_of_val(&buffer) as u32;
                    if unsafe {
                        WinHttpQueryHeaders(request.0, WINHTTP_QUERY_LOCATION, 0,
                            buffer.as_mut_ptr().cast(), &mut bytes, 0)
                    } == 0 || bytes % 2 != 0 || bytes > 8192 {
                        return Err(NETWORK);
                    }
                    let url = String::from_utf16(&buffer[..bytes as usize / 2]).map_err(|_| INVALID)?;
                    (host, path) = destination(&url, tag)?;
                }
                _ => return Err(NETWORK),
            }
        }
        Err(NETWORK)
    }
}

#[cfg(native_test)]
pub(super) fn test() {
    let tag = "v3.2.221";
    assert_eq!(destination("https://gitee.com/silencedragon/startGeek/attach_files/1/download", tag).unwrap().0, PROJECT);
    let (host, path) = destination("https://foruda.gitee.com/attach_file/abc/qige.exe?s=1%2B2", tag).unwrap();
    assert_eq!((host, path.as_str()), (CDN, "/attach_file/abc/qige.exe?s=1%2B2"));
    for bad in [
        "http://foruda.gitee.com/attach_file/abc",
        "https://gitee.com@other.invalid/attach_file/abc",
        "https://foruda.gitee.com.invalid/attach_file/abc",
        "https://foruda.gitee.com/attach_file/../bad",
        "https://foruda.gitee.com/attach_file/%2e%2e/bad",
        "https://gitee.com/other/project/attach_files/1",
        "https://gitee.com/silencedragon/startGeek/releases/download/v3.2.0/Qige.exe",
        "https://foruda.gitee.com/attach_file/x\r\nHeader: secret",
        "https://foruda.gitee.com/attach_file/x\0y",
    ] {
        assert!(destination(bad, tag).is_err());
    }
}
