//! Optional Everything IPC. Decode WM_COPYDATA during the call and only pass
//! owned paths to the message loop. Stale results cannot replace a later query.
use super::*;
use crate::everything;
use std::thread;
const REPLY: u32 = 0x8151;
const FAILED: u32 = 0x8152;
#[repr(C)]
struct CopyData {
    id: usize,
    size: u32,
    data: *const u8,
}
thread_local! {
    static REQUEST:Cell<(H,u32)>=const{Cell::new((0,0))};
    static RESULTS:RefCell<Vec<Value>>=const{RefCell::new(Vec::new())};
}
pub(super) fn message(id: u32) -> bool {
    matches!(id, REPLY | FAILED)
}
fn decode(payload: &[u8]) -> Vec<Value> {
    let mut offsets = [0; 1600];
    let used = unsafe {
        everything::qige_everything_paths(
            payload.as_ptr(),
            payload.len() as i32,
            offsets.as_mut_ptr(),
            offsets.len(),
        )
    };
    let mut paths = Vec::new();
    let mut budget = 2 * 1024 * 1024;
    for pair in offsets[..used.max(0) as usize].chunks_exact(2) {
        let (start, len) = (pair[0] as usize, pair[1] as usize);
        if len > 32767 || len > budget {
            continue;
        }
        budget -= len;
        let wide: Vec<_> = payload[start..start + 2 * len]
            .chunks_exact(2)
            .map(|p| u16::from_le_bytes([p[0], p[1]]))
            .collect();
        let Ok(path) = String::from_utf16(&wide) else { continue };
        let file = Path::new(&path);
        if path.contains('\0') || !file.is_absolute() {
            continue;
        }
        let Some(name) = file.file_stem().and_then(|s| s.to_str()) else { continue };
        let ext = file.extension().unwrap_or_default().to_string_lossy().to_ascii_lowercase();
        if matches!(
            ext.as_str(),
            "exe" | "lnk" | "appref-ms" | "msi" | "msix" | "msixbundle" | "appx" | "appxbundle"
        ) {
            paths.push(Value::app(name, &path, ""));
        }
    }
    paths
}
pub(super) unsafe fn copy(h: H, l: H) -> H {
    let (receiver, id) = REQUEST.get();
    if l == 0 || receiver != h || id == 0 {
        return 0;
    }
    let packet = &*(l as *const CopyData);
    if packet.id != id as usize || packet.size > 16 * 1024 * 1024 || packet.data.is_null() {
        return 0;
    }
    let data = std::slice::from_raw_parts(packet.data, packet.size as usize);
    RESULTS.replace(decode(data));
    REQUEST.set((0, 0));
    PostMessageW(h, REPLY, id as usize, 0);
    1
}
#[derive(Default)]
pub(super) struct Index {
    pub items: Vec<Value>,
    pub note: &'static str,
    serial: u32,
    pending: Option<Instant>,
    sent: bool,
}
impl Index {
    pub fn reset(&mut self, active: bool) {
        REQUEST.set((0, 0));
        RESULTS.take();
        self.items.clear();
        self.serial = self.serial.wrapping_add(1).max(1);
        self.pending = active.then(Instant::now);
        self.sent = false;
        self.note = if active { "正在查询 Everything…" } else { "" };
    }
}
impl App {
    pub(super) fn index_tick(&mut self) {
        let Some(start) = self.index.pending else { return };
        let ms = start.elapsed().as_millis();
        if ms > 4800 {
            self.index_reply(FAILED, self.index.serial);
            return;
        }
        if self.testing || ms < 130 || self.index.sent {
            return;
        }
        let id = self.index.serial;
        self.index.sent = true;
        let instance = wide(self.root.cfg().text("EverythingInstance"));
        let query =
            wide(&format!("ext:exe;lnk;appref-ms;msi;msix;msixbundle;appx;appxbundle {}", self.query.trim()));
        let h = self.windows[PANEL];
        REQUEST.set((h, id));
        thread::spawn(move || unsafe {
            let target = everything::qige_everything_endpoint(instance.as_ptr(), instance.len() - 1);
            if target == 0
                || everything::qige_everything_send(target, h, id, query.as_ptr(), query.len() - 1) == 0
            {
                PostMessageW(h, FAILED, id as usize, 0);
            }
        });
    }
    pub(super) fn index_reply(&mut self, msg: u32, id: u32) {
        if id != self.index.serial || self.index.pending.is_none() {
            return;
        }
        self.index.pending = None;
        REQUEST.set((0, 0));
        if msg == REPLY {
            // Launcher.Search: return only Everything hits. Reuse the exact
            // collected row (name, custom icon and commands) for a matching target.
            let mut found = std::collections::HashMap::new();
            for item in RESULTS.take() {
                let target = item.text("Target").to_lowercase();
                let at = self.index.items.len();
                if let std::collections::hash_map::Entry::Vacant(slot) = found.entry(target) {
                    slot.insert(at);
                    self.index.items.push(item);
                }
            }
            let base = self.root.apps().len();
            self.view = (base..base + self.index.items.len()).collect();
            for (i, app) in self.root.apps().iter().enumerate() {
                if found.is_empty() {
                    break;
                }
                if let Some(at) = found.remove(&app.text("Target").to_lowercase()) {
                    self.view[at] = i;
                }
            }
            let mut next = base;
            let mut entries = self.view.iter_mut();
            self.index.items.retain(|_| {
                let id = entries.next().unwrap();
                if *id < base {
                    return false;
                }
                *id = next;
                next += 1;
                true
            });
            self.view.sort_by_cached_key(|&i| {
                let item = if i < base { &self.root.apps()[i] } else { &self.index.items[i - base] };
                let name = item.text("Name");
                (crate::data::initial(name), name.to_lowercase())
            });
            self.refresh_panel_letters();
            self.index.note = "";
        } else {
            self.index.note = "未连接";
        }
        redraw(self.windows[PANEL]);
    }
}
#[cfg(native_test)]
impl App {
    pub(super) fn check_index_results(&mut self) {
        let original = self.root.apps()[0].clone();
        let mut external = original.clone();
        external.set("Name", "Example");
        external.set("Target", "X:\\Example.exe");
        RESULTS.replace(vec![original.clone(), original, external]);
        self.index_reply(REPLY, self.index.serial);
        assert_eq!(self.view.len(), 2);
        assert!(self.view.contains(&0) && self.view.contains(&self.root.apps().len()));
        self.filter();
        self.index_reply(FAILED, self.index.serial);
        assert_eq!(self.index.note, "未连接");
        assert!(self.view.is_empty());
    }
}
#[cfg(native_test)]
pub(super) fn test_decode() {
    let mut reply = [0u8; 64];
    reply[4] = 1;
    reply[12] = 4;
    reply[24] = 28;
    let units = wide(r"C:\Demo.exe");
    reply[28] = (units.len() - 1) as u8;
    for (dest, v) in reply[32..].chunks_exact_mut(2).zip(units) {
        dest.copy_from_slice(&v.to_le_bytes());
    }
    assert_eq!(decode(&reply)[0].text("Name"), "Demo");
    assert!(decode(&reply[..38]).is_empty());
    reply[24] = 31;
    assert!(decode(&reply).is_empty());
}
