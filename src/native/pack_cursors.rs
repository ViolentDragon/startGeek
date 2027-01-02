//! Build-only compaction of the checked-in, single-disk cursor ZIP. Preserve
//! each distinct compressed payload verbatim, including its original CRC.
use std::{collections::btree_map::{BTreeMap, Entry}, env, fmt::Write, fs, path::PathBuf};
mod asset_layout;

fn word(b: &[u8], p: usize) -> usize {
    u16::from_le_bytes(b[p..p + 2].try_into().unwrap()) as usize
}
fn dword(b: &[u8], p: usize) -> usize {
    u32::from_le_bytes(b[p..p + 4].try_into().unwrap()) as usize
}

#[no_mangle]
pub extern "C" fn main() -> i32 {
    let out = PathBuf::from(env::args_os().nth(1).unwrap());
    if let Some(exe) = env::args_os().nth(2) {
        asset_layout::prepare(&out, &PathBuf::from(exe), env::args_os().nth(3).is_some());
        return 0;
    }
    let source = fs::read("CursorThemes.zip").unwrap();
    let mut end = source[source.len() - 22..].to_vec();
    assert!(end.starts_with(b"PK\x05\x06") && word(&end, 20) == 0);
    let mut records = &source[dword(&end, 16)..source.len() - 22];
    let mut zip = Vec::with_capacity(source.len());
    let mut directory = Vec::new();
    let mut seen = BTreeMap::new();
    let mut index = String::from(
        "#[link_section = \".qige$40\"]\nstatic CURSORS: [u8; include_bytes!(\"cursors.zip\").len()] = *include_bytes!(\"cursors.zip\");\nstatic ARCHIVE: &[u8] = &CURSORS;\nfn packaged_name(name: &str) -> &str { match name {\n",
    );
    for _ in 0..word(&end, 10) {
        let name_end = 46 + word(records, 28);
        let (record, rest) = records.split_at(name_end + word(records, 30) + word(records, 32));
        records = rest;
        assert!(record.starts_with(b"PK\x01\x02") && word(record, 8) & 9 == 0);
        let name = std::str::from_utf8(&record[46..name_end]).unwrap();
        let local = &source[dword(record, 42)..];
        assert!(local.starts_with(b"PK\x03\x04"));
        assert_eq!(&local[30..30 + word(local, 26)], name.as_bytes());
        assert_eq!(&local[6..26], &record[8..28]);
        let start = 30 + word(local, 26) + word(local, 28);
        let stop = start + dword(record, 20);
        // Match method, CRC, both sizes and every compressed byte.
        match seen.entry((&record[10..12], &record[16..28], &local[start..stop])) {
            Entry::Occupied(e) => writeln!(index, "{name:?} => {:?},", e.get()).unwrap(),
            Entry::Vacant(e) => {
                e.insert(name);
                directory.extend_from_slice(&record[..42]);
                directory.extend_from_slice(&(zip.len() as u32).to_le_bytes());
                directory.extend_from_slice(&record[46..]);
                zip.extend_from_slice(&local[..stop]);
            }
        }
    }
    assert!(records.is_empty());
    let count = (seen.len() as u16).to_le_bytes();
    end[8..10].copy_from_slice(&count);
    end[10..12].copy_from_slice(&count);
    end[12..16].copy_from_slice(&(directory.len() as u32).to_le_bytes());
    end[16..20].copy_from_slice(&(zip.len() as u32).to_le_bytes());
    zip.extend(directory);
    zip.extend(end);
    index.push_str("_ => name, } }\n");
    fs::write(out.join("cursors.zip"), zip).unwrap();
    fs::write(out.join("cursors.rs"), index).unwrap();
    0
}
