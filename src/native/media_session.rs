//! Thin WinRT bindings for the selected Windows media session. COM objects
//! remain on the owning MTA. Only display metadata and a thumbnail leave it.
use super::*;
use std::{
    ffi::c_void,
    mem, ptr, slice,
    sync::atomic::{AtomicBool, Ordering},
    thread,
};

#[repr(C)]
struct Guid(u32, u16, u16, [u8; 8]);
const FACTORY: Guid = Guid(0x2050c4ee, 0x11a0, 0x57de, [0xae, 0xd7, 0xc9, 0x7c, 0x70, 0x33, 0x82, 0x45]);
const INFO: Guid = Guid(0x36, 0, 0, [0xc0, 0, 0, 0, 0, 0, 0, 0x46]);
const RANDOM_ACCESS: Guid = Guid(0x905a0fe1, 0xbc53, 0x11df, [0x8c, 0x49, 0, 0x1e, 0x4f, 0xc6, 0x86, 0xda]);
const STREAM: Guid = Guid(0xc, 0, 0, [0xc0, 0, 0, 0, 0, 0, 0, 0x46]);
type Raw = *mut c_void;
extern "system" {
    fn RoInitialize(mode: u32) -> i32;
    fn RoUninitialize();
    fn RoGetActivationFactory(name: H, id: &Guid, obj: &mut Raw) -> i32;
    fn WindowsCreateString(s: *const u16, len: u32, value: &mut H) -> i32;
    fn WindowsGetStringRawBuffer(value: H, len: &mut u32) -> *const u16;
    fn WindowsDeleteString(value: H) -> i32;
    fn CreateStreamOverRandomAccessStream(input: Raw, iid: &Guid, stream: &mut Raw) -> i32;
}
struct Apartment;
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}
struct Text(H);
impl Drop for Text {
    fn drop(&mut self) {
        unsafe {
            WindowsDeleteString(self.0);
        }
    }
}
struct Object(Raw);
impl Drop for Object {
    fn drop(&mut self) {
        unsafe {
            let release: unsafe extern "system" fn(Raw) -> u32 = mem::transmute(self.slot(2));
            release(self.0);
        }
    }
}
impl Object {
    fn wrap(pointer: Raw) -> Option<Self> {
        (!pointer.is_null()).then_some(pointer).map(Self)
    }
    unsafe fn slot(&self, n: usize) -> Raw {
        *(*(self.0 as *const *const Raw)).add(n)
    }
    unsafe fn property<T: Copy>(&self, n: usize) -> Option<T> {
        let mut out = mem::MaybeUninit::<T>::uninit();
        let f: unsafe extern "system" fn(Raw, *mut T) -> i32 = mem::transmute(self.slot(n));
        if f(self.0, out.as_mut_ptr()) < 0 {
            return None;
        }
        Some(out.assume_init())
    }
    unsafe fn object(&self, n: usize) -> Option<Self> {
        Self::wrap(self.property::<Raw>(n)?)
    }
    unsafe fn argument<T>(&self, n: usize, param: T) -> Option<Self> {
        let mut raw = ptr::null_mut();
        let f: unsafe extern "system" fn(Raw, T, &mut Raw) -> i32 = mem::transmute(self.slot(n));
        if f(self.0, param, &mut raw) < 0 {
            return None;
        }
        Self::wrap(raw)
    }
    unsafe fn query(&self, id: &Guid) -> Option<Self> {
        self.argument(0, id as *const Guid)
    }
    unsafe fn string(&self, n: usize, max: usize) -> Option<String> {
        let value = Text(self.property::<H>(n)?);
        let mut size = 0;
        let p = WindowsGetStringRawBuffer(value.0, &mut size);
        if p.is_null() || size as usize > max {
            return None;
        }
        let text = String::from_utf16(slice::from_raw_parts(p, size as usize)).ok()?;
        if text.contains('\0') {
            return None;
        }
        Some(text)
    }
    unsafe fn label(&self, n: usize) -> Option<String> {
        Some(self.string(n, 512)?.split_whitespace().collect::<Vec<_>>().join(" "))
    }
    // IAsyncInfo.Status, Cancel and IAsyncOperation<T>.GetResults. A player
    // that stops responding cannot hold the island UI or keep it awake.
    unsafe fn finish<T: Copy>(self, cancel: &AtomicBool) -> Option<T> {
        let info = self.query(&INFO)?;
        let started = Instant::now();
        loop {
            match info.property::<u32>(7)? {
                0 if !cancel.load(Ordering::Acquire) && started.elapsed() < Duration::from_secs(2) => {
                    thread::sleep(Duration::from_millis(18));
                }
                0 => {
                    let stop: unsafe extern "system" fn(Raw) -> i32 = mem::transmute(info.slot(9));
                    stop(info.0);
                    return None;
                }
                1 => return self.property(8),
                _ => return None,
            }
        }
    }
    unsafe fn await_object(&self, n: usize, cancel: &AtomicBool) -> Option<Self> {
        Self::wrap(self.object(n)?.finish::<Raw>(cancel)?)
    }
    unsafe fn factory(cancel: &AtomicBool) -> Option<Self> {
        let name = wide("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager");
        let mut text = Text(0);
        if WindowsCreateString(name.as_ptr(), (name.len() - 1) as u32, &mut text.0) < 0 {
            return None;
        }
        let mut raw = ptr::null_mut();
        if RoGetActivationFactory(text.0, &FACTORY, &mut raw) < 0 {
            return None;
        }
        Self::wrap(raw)?.await_object(6, cancel)
    }
}

// Only the session's Thumbnail property is opened. No media files, network
// locations or local player databases are consulted.
unsafe fn thumbnail(props: &Object, cancel: &AtomicBool) -> Option<Picture> {
    let reference = props.object(15)?;
    let input = reference.await_object(6, cancel)?.query(&RANDOM_ACCESS)?;
    let size = input.property::<u64>(6)?;
    if !(1..=4 * 1024 * 1024).contains(&size) {
        return None;
    }
    let mut raw = ptr::null_mut();
    if CreateStreamOverRandomAccessStream(input.0, &STREAM, &mut raw) < 0 {
        return None;
    }
    let stream = Object::wrap(raw)?;
    let read: unsafe extern "system" fn(Raw, *mut u8, u32, &mut u32) -> i32 = mem::transmute(stream.slot(3));
    let mut bytes = vec![0u8; size as usize];
    let mut offset = 0;
    while offset < bytes.len() {
        if cancel.load(Ordering::Acquire) {
            return None;
        }
        let mut got = 0;
        let remaining = &mut bytes[offset..];
        if read(stream.0, remaining.as_mut_ptr(), remaining.len() as u32, &mut got) < 0 || got == 0 {
            return None;
        }
        offset += got as usize;
    }
    if cancel.load(Ordering::Acquire) {
        None
    } else {
        Picture::tile(&bytes)
    }
}

#[derive(Default)]
struct Artwork {
    key: String,
    picture: Option<Arc<Picture>>,
    last: Option<Instant>,
}
impl Artwork {
    unsafe fn fetch(&mut self, props: &Object, key: String, cancel: &AtomicBool) -> Option<Arc<Picture>> {
        let retry =
            self.picture.is_none() && self.last.is_none_or(|t| t.elapsed() >= Duration::from_secs(10));
        if self.key != key || retry {
            self.picture = thumbnail(props, cancel).map(Arc::new);
            self.key = key;
            self.last = Some(Instant::now());
        }
        self.picture.clone()
    }
}
struct Player {
    key: String,
    manager: Option<Object>,
    art: Artwork,
    _runtime: Apartment,
}
impl Player {
    fn new(target: &str) -> Option<Self> {
        if unsafe { RoInitialize(1) } < 0 {
            return None;
        }
        let _runtime = Apartment;
        let key = player_key(resolved_link(target).as_deref().unwrap_or(target));
        Some(Self { key, manager: None, art: Artwork::default(), _runtime })
    }
    unsafe fn session(&mut self, cancel: &AtomicBool) -> Result<Option<(Object, String)>, ()> {
        if self.manager.is_none() {
            self.manager = Object::factory(cancel);
        }
        let manager = self.manager.as_ref().ok_or(())?;
        // Prefer the active instance if a player publishes several sessions.
        let eligible = |s: Object| {
            let id = s.string(6, 1024)?;
            matches_player(&self.key, &id).then_some((s, id))
        };
        if let Some(session) = manager.object(6).and_then(eligible) {
            return Ok(Some(session));
        }
        let list = manager.object(7).ok_or(())?;
        let n = list.property::<u32>(7).ok_or(())?;
        for index in 0..n.min(128) {
            if cancel.load(Ordering::Acquire) {
                return Err(());
            }
            if let Some(session) = list.argument(6, index).and_then(eligible) {
                return Ok(Some(session));
            }
        }
        Ok(None)
    }
    unsafe fn state(session: &Object) -> Option<(bool, Buttons)> {
        let playback = session.object(9)?;
        let playing = playback.property::<i32>(7)? == 4;
        let buttons = if let Some(controls) = playback.object(6) {
            let has = |n| controls.property::<u8>(n) == Some(1);
            Buttons { play: has(6), pause: has(7), previous: has(13), next: has(12), toggle: has(16) }
        } else {
            Buttons::default()
        };
        Some((playing, buttons))
    }
    unsafe fn read(&mut self, cancel: &AtomicBool) -> Result<Option<Track>, ()> {
        let Some((session, source)) = self.session(cancel)? else {
            self.art = Artwork::default();
            return Ok(None);
        };
        let (playing, buttons) = Self::state(&session).ok_or(())?;
        let mut track = Track { source, playing, buttons, ..Default::default() };
        if let Some(props) = session.await_object(7, cancel) {
            track.title = props.label(6).unwrap_or_default();
            track.artist =
                props.label(9).filter(|v| !v.is_empty()).or_else(|| props.label(8)).unwrap_or_default();
            let album = props.label(10).unwrap_or_default();
            let key = format!("{}\n{}\n{}\n{album}", track.source, track.title, track.artist);
            if !cancel.load(Ordering::Acquire) {
                track.picture = self.art.fetch(&props, key, cancel);
            }
        }
        Ok(Some(track))
    }
    unsafe fn send(&mut self, command: Command, cancel: &AtomicBool) -> bool {
        let Ok(Some((session, source))) = self.session(cancel) else { return false };
        if source != command.source || cancel.load(Ordering::Acquire) {
            return false;
        }
        let Some((playing, buttons)) = Self::state(&session) else {
            return false;
        };
        // Revalidate after crossing threads. A stale Play click may not pause
        // a track the user just started elsewhere, or control another app.
        if command.id == PLAY && command.playing != playing {
            return true;
        }
        let Some(slot) = buttons.slot(command.id, playing) else { return false };
        if cancel.load(Ordering::Acquire) {
            return false;
        }
        session.object(slot).and_then(|op| op.finish::<u8>(cancel)) == Some(1)
    }
}
pub(super) fn watch(
    target: String,
    cancel: Arc<AtomicBool>,
    commands: mpsc::Receiver<Command>,
    tx: mpsc::SyncSender<Reply>,
) {
    let Some(_graphics) = Engine::new() else {
        return;
    };
    let Some(mut player) = Player::new(&target) else {
        return;
    };
    let mut command = None;
    loop {
        if cancel.load(Ordering::Acquire) {
            break;
        }
        let accepted = command.take().map(|c| unsafe { player.send(c, &cancel) });
        if cancel.load(Ordering::Acquire) {
            break;
        }
        let track = unsafe { player.read(&cancel) };
        if track.is_err() {
            player.manager = None;
            player.art = Artwork::default();
        }
        if cancel.load(Ordering::Acquire) || tx.send(Reply { track, accepted }).is_err() {
            break;
        }
        match commands.recv_timeout(Duration::from_secs(1)) {
            Ok(c) => command = Some(c),
            Err(mpsc::RecvTimeoutError::Timeout) => {}
            Err(mpsc::RecvTimeoutError::Disconnected) => break,
        }
    }
}
