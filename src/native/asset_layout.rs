//! Build-only positioning for the existing fixed 4 MiB update protocol.
//! Let lld compute all file offsets, RVAs, imports and relocations. Its
//! first pass tells us how much space is needed around the read-only assets.
use super::{dword, word};
use std::{env, fs, path::Path};

// Keep the two largest archives at their v3.2.216 file positions so even
// the first build can reuse complete chunks already present in Git.
const PHONE: usize = 15_579_924;
const CURSORS: usize = 26_888_384;
const STEP: usize = 256 * 1024;
const PART: usize = 4 * 1024 * 1024;

// Keep changing .rsrc and .reloc data out of the last archive chunk.
// Skip this optimization if a future archive would need >512 KiB of padding.
fn tail_padding(end: usize) -> usize {
    let gap = end.next_multiple_of(PART) - end;
    if gap <= 512 * 1024 { gap } else { 0 }
}

fn section(image: &[u8]) -> (usize, usize) {
    let pe = dword(image, 60);
    assert_eq!(&image[pe..pe + 6], b"PE\0\0\x64\x86");
    let table = pe + 24 + word(image, pe + 20);
    for i in 0..word(image, pe + 6) {
        let p = table + i * 40;
        if &image[p..p + 8] == b".qige\0\0\0" {
            // Read-only initialized data. Never make archives executable.
            assert_eq!(dword(image, p + 36), 0x40000040);
            let start = dword(image, p + 20);
            let end = start + dword(image, p + 8);
            assert!(end <= image.len() && end - start <= dword(image, p + 16));
            return (start, end);
        }
    }
    panic!("missing .qige section");
}

fn locate(image: &[u8], start: usize, end: usize, source: &Path) -> (usize, usize) {
    let bytes = fs::read(source).unwrap();
    let offset = image[start..end].windows(128).position(|s| s == &bytes[..128]).expect("missing asset");
    let pos = start + offset;
    assert!(pos + bytes.len() <= end && image[pos..pos + bytes.len()] == *bytes, "asset differs");
    (pos, bytes.len())
}

pub fn prepare(dir: &Path, exe: &Path, verify: bool) {
    let image = fs::read(exe).unwrap();
    let (start, end) = section(&image);
    let source = env::var_os("QIGE_PHONE_ARCHIVE").unwrap();
    let (phone, size) = locate(&image, start, end, Path::new(&source));
    let (cursors, _) = locate(&image, phone + size, end, &dir.join("cursors.zip"));
    // Round to the next offset congruent to PHONE. Keep padding bounded
    // even if a future build shrinks by more than one step.
    let first = (PHONE % STEP + STEP - phone % STEP) % STEP;
    let second = (CURSORS - PHONE).saturating_sub(cursors - phone);
    let tail = tail_padding(end + first + second);
    if verify {
        assert_eq!((first, second, tail), (0, 0, 0), "unstable resource placement");
        println!("Verified .qige at {start}..{end}, phone at {phone}, cursors at {cursors}");
    } else {
        assert!(first < STEP && second < STEP, "unexpected asset spacing");
        fs::write(
            dir.join("align.s"),
            format!(
                ".section .qige$00,\"dr\"\n.zero {first}\n\
                 .section .qige$30,\"dr\"\n.zero {second}\n\
                 .section .qige$99,\"dr\"\n.zero {tail}\n"
            ),
        ).unwrap();
    }
}
