//! Read only named entries from two embedded, build-time ZIPs.
//! Do not expand archive paths or allocate from unchecked ZIP sizes.
use std::sync::atomic::{AtomicBool, Ordering};

struct Bits<'a> {
    data: &'a [u8],
    pos: usize,
}
impl Bits<'_> {
    fn take(&mut self, count: usize) -> Option<usize> {
        let end = self.pos.checked_add(count)?;
        if end > self.data.len() * 8 {
            return None;
        }
        let mut out = 0;
        for bit in 0..count {
            out |= (((self.data[self.pos / 8] >> (self.pos % 8)) & 1) as usize) << bit;
            self.pos += 1;
        }
        Some(out)
    }
}

// Canonical DEFLATE codes, in ascending length then symbol order.
struct Codes {
    count: [usize; 16],
    symbols: [u16; 288],
}
impl Codes {
    fn new(lengths: &[usize]) -> Option<Self> {
        let mut table = Self { count: [0; 16], symbols: [0; 288] };
        for &len in lengths {
            if len > 0 {
                *table.count.get_mut(len)? += 1;
            }
        }
        let mut free = 1usize;
        let mut at = [0; 16];
        for len in 1..16 {
            free = (free * 2).checked_sub(table.count[len])?;
            at[len] = at[len - 1] + table.count[len - 1];
        }
        for (i, &len) in lengths.iter().enumerate() {
            if len != 0 {
                *table.symbols.get_mut(at[len])? = i as u16;
                at[len] += 1;
            }
        }
        Some(table)
    }
    fn symbol(&self, bits: &mut Bits) -> Option<usize> {
        let (mut base, mut code, mut offset) = (0, 0, 0);
        for len in 1..16 {
            code = code * 2 + bits.take(1)?;
            if code < base + self.count[len] {
                return Some(self.symbols[offset + code - base] as usize);
            }
            offset += self.count[len];
            base = (base + self.count[len]) * 2;
        }
        None
    }
    fn pair(bits: &mut Bits, kind: usize) -> Option<(Self, Self)> {
        if kind == 1 {
            let mut len = [8; 288];
            len[144..256].fill(9);
            len[256..280].fill(7);
            return Some((Self::new(&len)?, Self::new(&[5; 32])?));
        }
        if kind != 2 {
            return None;
        }
        let literal = 257 + bits.take(5)?;
        let distance = 1 + bits.take(5)?;
        let order = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
        let mut code_lengths = [0; 19];
        for &n in &order[..4 + bits.take(4)?] {
            code_lengths[n] = bits.take(3)?;
        }
        let lengths = Self::new(&code_lengths)?;
        let mut table = [0usize; 320];
        let mut used = 0usize;
        let total = literal + distance;
        while used < total {
            let (value, n) = match lengths.symbol(bits)? {
                v @ 0..=15 => (v, 1),
                16 => (table[used.checked_sub(1)?], 3 + bits.take(2)?),
                17 => (0, 3 + bits.take(3)?),
                18 => (0, 11 + bits.take(7)?),
                _ => return None,
            };
            if used + n > total {
                return None;
            }
            table[used..used + n].fill(value);
            used += n;
        }
        if table[256] == 0 {
            return None;
        }
        Some((Self::new(&table[..literal])?, Self::new(&table[literal..total])?))
    }
}

fn inflate(data: &[u8], limit: usize, cancel: &AtomicBool) -> Option<Vec<u8>> {
    let mut out = Vec::with_capacity(limit);
    let mut bits = Bits { data, pos: 0 };
    loop {
        if cancel.load(Ordering::Relaxed) {
            return None;
        }
        let last = bits.take(1)?;
        let kind = bits.take(2)?;
        if kind == 0 {
            bits.pos = bits.pos.next_multiple_of(8);
            let len = bits.take(16)?;
            if len ^ bits.take(16)? != 65535 || out.len() + len > limit {
                return None;
            }
            out.extend_from_slice(data.get(bits.pos / 8..bits.pos / 8 + len)?);
            bits.pos += 8 * len;
        } else {
            let (literal, distance) = Codes::pair(&mut bits, kind)?;
            loop {
                match literal.symbol(&mut bits)? {
                    x @ 0..=255 => {
                        if out.len() >= limit {
                            return None;
                        }
                        out.push(x as u8);
                    }
                    256 => break,
                    x @ 257..=285 => {
                        let len = match x {
                            257..=264 => x - 254,
                            285 => 258,
                            _ => {
                                let extra = (x - 265) / 4 + 1;
                                3 + ((4 + (x - 265) % 4) << extra) + bits.take(extra)?
                            }
                        };
                        let d = distance.symbol(&mut bits)?;
                        let back = match d {
                            0..=3 => d + 1,
                            4..=29 => {
                                let extra = d / 2 - 1;
                                1 + ((2 + (d % 2)) << extra) + bits.take(extra)?
                            }
                            _ => return None,
                        };
                        if out.len() < back || out.len() + len > limit {
                            return None;
                        }
                        for _ in 0..len {
                            out.push(out[out.len() - back]);
                        }
                    }
                    _ => return None,
                }
            }
        }
        if last != 0 {
            break;
        }
    }
    (out.len() == limit).then_some(out)
}

pub(super) struct Member<'a> {
    method: usize,
    size: usize,
    data: &'a [u8],
    crc: u32,
}
impl Member<'_> {
    pub(super) fn unpack(&self, limit: usize, cancel: &AtomicBool) -> Option<Vec<u8>> {
        if self.size > limit || cancel.load(Ordering::Relaxed) {
            return None;
        }
        let bytes = match self.method {
            0 if self.data.len() == self.size => self.data.to_vec(),
            8 => inflate(self.data, self.size, cancel)?,
            _ => return None,
        };
        const TABLE: [u32; 256] = {
            let mut table = [0u32; 256];
            let mut n = 0;
            while n < 256 {
                let mut c = n as u32;
                let mut k = 0;
                while k < 8 {
                    c = if c & 1 != 0 { 0xedb88320 ^ (c >> 1) } else { c >> 1 };
                    k += 1;
                }
                table[n] = c;
                n += 1;
            }
            table
        };
        let crc = bytes.iter().fold(!0u32, |crc, b| (crc >> 8) ^ TABLE[(crc as u8 ^ b) as usize]);
        (!crc == self.crc).then_some(bytes)
    }
}

// Scan only the central directory. Looking up a thumbnail should not page in
// the rest of the archive, even when it is near the end of the gallery.
pub(super) fn entry<'a>(archive: &'a [u8], name: &str) -> Option<Member<'a>> {
    fn n16(b: &[u8], p: usize) -> Option<usize> {
        Some(u16::from_le_bytes(b.get(p..p + 2)?.try_into().ok()?) as usize)
    }
    fn n32(b: &[u8], p: usize) -> Option<usize> {
        Some(u32::from_le_bytes(b.get(p..p + 4)?.try_into().ok()?) as usize)
    }
    let end = archive.get(archive.len().saturating_sub(22)..)?;
    if !end.starts_with(b"PK\x05\x06") || n16(end, 20)? != 0 {
        return None;
    }
    let mut dir = archive.get(n32(end, 16)?..)?;
    for _ in 0..n16(end, 10)? {
        if !dir.starts_with(b"PK\x01\x02") {
            return None;
        }
        let end = 46 + n16(dir, 28)?;
        if dir.get(46..end)? == name.as_bytes() {
            if n16(dir, 8)? & 1 != 0 {
                return None;
            }
            let local = archive.get(n32(dir, 42)?..)?;
            let pos = 30 + n16(local, 26)?;
            if !local.starts_with(b"PK\x03\x04") || local.get(30..pos)? != name.as_bytes() {
                return None;
            }
            let start = pos + n16(local, 28)?;
            return Some(Member {
                method: n16(dir, 10)?,
                size: n32(dir, 24)?,
                data: local.get(start..start + n32(dir, 20)?)?,
                crc: n32(dir, 16)? as u32,
            });
        }
        dir = dir.get(end + n16(dir, 30)? + n16(dir, 32)?..)?;
    }
    None
}

#[cfg(native_test)]
pub(super) fn check() {
    let cancel = AtomicBool::new(false);
    assert!(entry(&[], "").is_none());
    assert!(inflate(&[], 256, &cancel).is_none());
    let stored = [1, 1, 0, 254, 255, 42];
    assert_eq!(inflate(&stored, 1, &cancel), Some(vec![42]));
    assert!(inflate(&stored, 0, &cancel).is_none());
    cancel.store(true, Ordering::Relaxed);
    assert!(inflate(&stored, 1, &cancel).is_none());
}
