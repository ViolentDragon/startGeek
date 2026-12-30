//! Background app discovery. No heap, runtime threads or cached process handles.
#![no_std]
use core::ffi::c_void;
use core::{mem, slice};

type Handle = *mut c_void;

#[repr(C)]
struct ProcessEntry {
    size: u32,
    usage: u32,
    pid: u32,
    heap: usize,
    module: u32,
    threads: u32,
    parent: u32,
    priority: i32,
    flags: u32,
    exe: [u16; 260],
}

extern "system" {
    fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> Handle;
    fn Process32FirstW(snapshot: Handle, entry: *mut ProcessEntry) -> i32;
    fn Process32NextW(snapshot: Handle, entry: *mut ProcessEntry) -> i32;
    fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
    fn CompareStringOrdinal(a: *const u16, n: i32, b: *const u16, m: i32, ignore_case: i32) -> i32;
    fn CloseHandle(handle: Handle) -> i32;
    fn GetLastError() -> u32;
}

// The caller indexes filenames by UTF-16 length once per catalog. Most names
// can be skipped without any text comparisons, even for a large library.
fn matches(records: &[u16], offsets: &[u32; 261], exe: &[u16]) -> bool {
    let n = exe.iter().position(|&c| c == 0).unwrap_or(exe.len());
    if n == 0 || n >= 260 { return false; }
    let mut pos = offsets[n] as usize;
    let end = offsets[n+1] as usize;
    if end > records.len() { return false; }
    while pos + n <= end {
        // Reject a different ASCII initial before calling into Windows. Keep its
        // ordinal comparison for every possible hit, including Unicode names.
        let first = records[pos];
        if first < 128 && exe[0] < 128 && !(first as u8).eq_ignore_ascii_case(&(exe[0] as u8)) {
            pos += n;
            continue;
        }
        if unsafe {
            CompareStringOrdinal(records.as_ptr().add(pos), n as i32, exe.as_ptr(), n as i32, 1) == 2
        } { return true; }
        pos += n;
    }
    false
}

#[no_mangle]
pub extern "system" fn DllMainCRTStartup(_: Handle, _: u32, _: Handle) -> i32 { 1 }

/// The caller pins the UTF-16 catalog and an output array of (pid, name_match)
/// pairs for this synchronous call. Never expose a partial snapshot as complete.
#[no_mangle]
pub unsafe extern "system" fn qige_processes(
    session: u32, own: u32, packaged: i32, input: *const u16, length: i32,
    offsets: *const [u32; 261], output: *mut u32, capacity: i32,
) -> i32 {
    if length < 0 || capacity <= 0 || output.is_null() || input.is_null() || offsets.is_null() { return -1; }
    let catalog = slice::from_raw_parts(input, length as usize);
    let handle = CreateToolhelp32Snapshot(2, 0);
    if handle as isize == -1 { return -1; }
    let mut entry: ProcessEntry = mem::zeroed();
    entry.size = mem::size_of::<ProcessEntry>() as u32;
    let mut count = 0;
    let mut ok = Process32FirstW(handle, &mut entry);
    while ok != 0 {
        if entry.pid != 0 && entry.pid != own {
            let exact = matches(catalog, &*offsets, &entry.exe);
            let mut owner = 0;
            if (exact || packaged != 0) &&
                ProcessIdToSessionId(entry.pid, &mut owner) != 0 && owner == session {
                if count < capacity {
                    let row = output.add(2 * count as usize);
                    row.write(entry.pid);
                    row.add(1).write(exact as u32);
                }
                count += 1;
            }
        }
        ok = Process32NextW(handle, &mut entry);
    }
    let ended = GetLastError() == 18; // ERROR_NO_MORE_FILES
    CloseHandle(handle);
    if ended { count } else { -1 }
}
