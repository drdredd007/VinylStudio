//! The editable livery feature selects a layer; a second feature chooses
//! that layer as the source of the RGB texture. Use the same stock pair in
//! the vehicle-specific resource and the shared vehicle catalogue.
use super::{Res, Schema, put, u32at, u64at, wide};
use or_io::meta::binary::rbm::gta6;
use std::ops::Range;

pub(crate) const DONOR: u32 = 422;
pub(crate) const DIFFUSE: u32 = 0x57c88a9c;
const SOURCE: u32 = 0xd975fa9a;
const MODES: [u32; 2] = [0x5c40795e, 0xa31fdb88];
const BAD: &str = "Unsupported livery source schema";

// The three RBM directories are made of class headers, enum headers and
// block descriptors respectively. Offsets in their headers are virtual
// addresses. Existing class and enum members can stay where they are.
const WIDTH: [usize; 3] = [32, 24, 16];
fn directory(data: &[u8], kind: usize) -> Res<Range<usize>> {
    if kind >= WIDTH.len() || data.len() < 96 {
        return Err(BAD.into());
    }
    let count = u32at(data, 72 + 2 * kind) as u16;
    let start = u64at(data, 40 + 8 * kind)
        .checked_sub(0x50000000)
        .ok_or(BAD)?;
    let end = start
        .checked_add(count as u64 * WIDTH[kind] as u64)
        .ok_or(BAD)?;
    if start < 96 || start % 8 != 0 || count == 0 || end > data.len() as u64 {
        return Err(BAD.into());
    }
    Ok(start as usize..end as usize)
}

fn members(row: &[u8], kind: usize) -> Res<Range<usize>> {
    let (ptr, n) = match kind {
        0 => (16, (u32at(row, 28) >> 16) as usize * 16),
        1 => (8, u32at(row, 16) as usize * 16),
        _ => (8, u32at(row, 4) as usize),
    };
    if n == 0 {
        return Ok(0..0);
    }
    let start = u64at(row, ptr).checked_sub(0x50000000).ok_or(BAD)? as usize;
    Ok(start..start.checked_add(n).ok_or(BAD)?)
}

// Some vehicles reserve a page boundary before the string table or leave
// a whole unused tail after the metadata. Only use aligned zero padding
// beyond all known ranges. Never move or read the string payload itself.
pub(super) fn padding(data: &[u8]) -> Res<Vec<Range<usize>>> {
    let facts = gta6::header_facts(data)?;
    let Some((count, blobs)) = facts.strings else {
        return Ok(vec![]);
    };
    if facts.word_50h != 0 || facts.physical_blocks != 0 {
        return Ok(vec![]);
    }
    let strings = u64at(data, 64).checked_sub(0x50000000).ok_or(BAD)? as usize;
    let map = u64at(data, 8).checked_sub(0x50000000).ok_or(BAD)? as usize;
    let mut before = map
        .checked_add(16 + 8 * facts.virtual_blocks as usize)
        .ok_or(BAD)?
        .max(96);
    let mut after = strings
        .checked_add(4 + 8 * count as usize + blobs as usize)
        .ok_or(BAD)?
        .max(before);
    for (kind, width) in WIDTH.iter().enumerate() {
        let dir = directory(data, kind)?;
        for r in std::iter::once(Ok(dir.clone()))
            .chain(data[dir].chunks_exact(*width).map(|row| members(row, kind)))
        {
            let r = r?;
            if r.end > data.len() || (r.start < strings && r.end > strings) {
                return Err(BAD.into());
            }
            if r.end <= strings {
                before = before.max(r.end)
            }
            after = after.max(r.end);
        }
    }
    Ok([
        before.next_multiple_of(16)..strings,
        after.next_multiple_of(16)..data.len(),
    ]
    .into_iter()
    .filter(|r| r.len() >= 128 && data[r.clone()].iter().all(|&b| b == 0))
    .collect())
}

#[derive(PartialEq)]
struct Type {
    header: Vec<u8>,
    members: Vec<u8>,
}
impl Type {
    fn read(data: &[u8], kind: usize, tag: u32) -> Res<Self> {
        let mut matching = data[directory(data, kind)?]
            .chunks_exact(WIDTH[kind])
            .filter(|r| u32at(r, 0) == tag);
        let row = matching.next().ok_or(BAD)?;
        if matching.next().is_some() {
            return Err(BAD.into());
        }
        let members = data.get(members(row, kind)?).ok_or(BAD)?.to_vec();
        let mut header = row.to_vec();
        wide(&mut header, if kind == 0 { 16 } else { 8 }, 0);
        Ok(Self { header, members })
    }
}

// Pending directory expansion for models without an RGB livery. A table
// includes only its new members as a suffix; its old members stay external.
pub(super) struct Table {
    pub old: Range<usize>,
    pub bytes: Vec<u8>,
    count: u16,
    links: Vec<(usize, usize)>,
}

impl Table {
    fn extend(data: &[u8], kind: usize, types: &[Type]) -> Res<Self> {
        let old = directory(data, kind)?;
        let mut bytes = data[old.clone()].to_vec();
        let mut links = vec![];
        if kind == 2 {
            bytes.extend_from_slice(&[0; 16]);
        }
        let mut offset = bytes.len() + types.len() * WIDTH[kind];
        for t in types {
            if bytes
                .chunks_exact(WIDTH[kind])
                .any(|r| u32at(r, 0) == u32at(&t.header, 0))
            {
                return Err(BAD.into());
            }
            links.push((bytes.len() + if kind == 0 { 16 } else { 8 }, offset));
            bytes.extend_from_slice(&t.header);
            offset += t.members.len();
        }
        let count = u16::try_from(bytes.len() / WIDTH[kind])?;
        for t in types {
            bytes.extend_from_slice(&t.members);
        }
        Ok(Self {
            old,
            bytes,
            count,
            links,
        })
    }

    pub fn relocate(&self, data: &mut [u8], kind: usize, pos: usize) {
        wide(data, 40 + 8 * kind, 0x50000000 | pos as u64);
        let count = 72 + 2 * kind;
        data[count..count + 2].copy_from_slice(&self.count.to_le_bytes());
        for &(link, target) in &self.links {
            wide(data, pos + link, 0x50000000 | (pos + target) as u64);
        }
    }
}

pub(crate) struct Source {
    row: [u8; 48],
    class: Type,
    modes: [Type; 2],
}

impl Source {
    pub(crate) fn read(body: &[u8]) -> Res<Self> {
        let s = Schema::read(body)?;
        let m = *s.mods.get(&0x4d6997dd).ok_or(BAD)?;
        let f = *s.features.get(&0x6fac2708).ok_or(BAD)?;
        let p = *s.diffuse_features.get(&SOURCE).ok_or(BAD)?;
        let links = &body[s.span(body, m + 48, 4)?];
        let class = Type::read(body, 0, DIFFUSE)?;
        let modes = [
            Type::read(body, 1, MODES[0])?,
            Type::read(body, 1, MODES[1])?,
        ];
        if links.len() != 8
            || u32at(links, 0) != 0x6fac2708
            || u32at(links, 4) != SOURCE
            || u32at(body, f + 16) != 0x819c56aa
            || u32at(body, f + 28) != 1
            || u32at(body, p + 24) != 0
            || u32at(body, p + 28) != u32at(links, 0)
            || u32at(body, p + 32) != 0
            || u32at(body, p + 36) != 1
            || u32at(body, p + 40) != 1
            || u32at(&class.header, 24) != 48
            || class.members.len() != 128
            || modes[0].members.len() != 32
            || modes[1].members.len() != 48
            || u32at(&class.members, 4 * 16 + 4) != 28
            || u32at(&class.members, 7 * 16 + 4) != 40
            || u32at(&class.members, 7 * 16 + 12) != MODES[1]
        {
            return Err(BAD.into());
        }
        Ok(Self {
            row: body[p..p + 48].try_into()?,
            class,
            modes,
        })
    }

    pub(super) fn record(&self, name: u32, layer: u32) -> [u8; 48] {
        let mut row = self.row;
        put(&mut row, 8, name);
        put(&mut row, 28, layer);
        row
    }

    pub(super) fn anchor(&self, s: &Schema) -> Option<usize> {
        s.diffuse_features
            .get(&u32at(&self.row, 8))
            .or_else(|| s.diffuse_features.values().min())
            .copied()
    }

    pub(super) fn check(&self, data: &[u8]) -> Res<()> {
        if self.class != Type::read(data, 0, DIFFUSE)?
            || self.modes[0] != Type::read(data, 1, MODES[0])?
            || self.modes[1] != Type::read(data, 1, MODES[1])?
        {
            return Err(BAD.into());
        }
        Ok(())
    }

    pub(super) fn extend(&self, data: &[u8]) -> Res<[Table; 3]> {
        Ok([
            Table::extend(data, 0, std::slice::from_ref(&self.class))?,
            Table::extend(data, 1, &self.modes)?,
            Table::extend(data, 2, &[])?,
        ])
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mock_source() -> Source {
        let make_type = |kind: usize, tag: u32, n: u32| {
            let mut header = vec![0; WIDTH[kind]];
            put(&mut header, 0, tag);
            if kind == 0 {
                put(&mut header, 28, n << 16);
            } else {
                put(&mut header, 16, n);
            }
            Type {
                header,
                members: vec![tag as u8; 16 * n as usize],
            }
        };
        Source {
            row: [23; 48],
            class: make_type(0, DIFFUSE, 8),
            modes: [make_type(1, MODES[0], 2), make_type(1, MODES[1], 3)],
        }
    }

    #[test]
    fn source_record_retains_the_donor_settings() {
        let src = mock_source();
        let mut record = src.record(0x1234, 0x5678);
        assert_eq!(u32at(&record, 8), 0x1234);
        assert_eq!(u32at(&record, 28), 0x5678);
        record[8..12].fill(23);
        record[28..32].fill(23);
        assert_eq!(record, src.row);
    }

    #[test]
    fn missing_schema_is_appended_without_reindexing() -> Res<()> {
        let src = mock_source();
        let mut b = vec![0; 1024];
        for (k, at) in [96, 128, 152].into_iter().enumerate() {
            wide(&mut b, 40 + 8 * k, 0x50000000 | at);
            b[72 + 2 * k] = 1;
            put(&mut b, at as usize, 10 + k as u32);
        }
        b[78] = 77;
        assert!(src.check(&b).is_err());
        let tables = src.extend(&b)?;
        for (k, t) in tables.iter().enumerate() {
            let dst = [256, 512, 768][k];
            b[dst..dst + t.bytes.len()].copy_from_slice(&t.bytes);
            t.relocate(&mut b, k, dst);
            assert_eq!(b[t.old.clone()], b[dst..dst + t.old.len()]);
            assert_eq!(directory(&b, k)?.len(), [2, 3, 2][k] * WIDTH[k]);
        }
        assert_eq!(b[78], 77);
        src.check(&b)?;
        assert!(src.extend(&b).is_err());
        // A table with a mismatched definition must not be used by name alone.
        b[256 + 64] ^= 1;
        assert!(src.check(&b).is_err());
        Ok(())
    }
}
