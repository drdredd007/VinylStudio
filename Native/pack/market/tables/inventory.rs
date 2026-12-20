//! Extend the inventory index only at the end. Both PSO frames must still
//! occupy exactly their original lengths in the read-only overlay.
use super::{ERR, Res, Span, Tables, padded, put, u32at};
use crate::card::{CAPACITY, STOCK_COUNT};
use or_io::container::rpf::GtaViKeys;
use or_io::meta::binary::pso::{string_blob, string_names};
use std::collections::BTreeMap;
use std::ops::Range;

const BAD: &str = "Unsupported inventory registry";
type Names = BTreeMap<u32, String>;

fn names(data: &[u8], keys: &GtaViKeys) -> Res<Names> {
    let mut names = Names::new();
    for row in string_names::registered_strings(data, Some(keys))? {
        let id = string_names::category_hash(row.category, row.text.as_bytes()).ok_or(BAD)?;
        if row.category != 1 || names.insert(id, row.text).is_some() {
            return Err(BAD.into());
        }
    }
    Ok(names)
}

fn strings(data: &[u8], start: usize) -> Res<Range<usize>> {
    let mut pos = start;
    let mut result = None;
    while pos < data.len() {
        let header = data.get(pos..pos + 8).ok_or(BAD)?;
        let len = u32::from_be_bytes(header[4..].try_into()?) as usize;
        if len < 8 || len > data.len() - pos {
            return Err(BAD.into());
        }
        if &header[..4] == b"LSNS" && result.replace(pos..pos + len).is_some() {
            return Err(BAD.into());
        }
        pos += len;
    }
    result.ok_or(BAD.into())
}

impl Tables {
    // Replace one string frame in memory. All following sections retain
    // their previous bytes. The table writer refreshes both checksums.
    fn reframe(&mut self, body: &mut [u8], range: Range<usize>, blob: Vec<u8>) -> Res<()> {
        let mut tail = body.get(self.end..range.start).ok_or(BAD)?.to_vec();
        tail.extend_from_slice(b"LSNS");
        tail.extend_from_slice(&u32::try_from(blob.len() + 8)?.to_be_bytes());
        tail.extend(blob);
        tail.extend_from_slice(body.get(range.end..).ok_or(BAD)?);
        let end = body.len().checked_sub(tail.len()).ok_or(BAD)?;
        if end % 16 != 0 || end < self.rows.len() * 16 {
            return Err(BAD.into());
        }
        body[end..].copy_from_slice(&tail);
        body[4..8].copy_from_slice(&u32::try_from(end)?.to_be_bytes());
        self.end = end;
        Ok(())
    }

    pub fn index(&self) -> Res<&[u8]> {
        let r = self.expect(1, 0xf06f9ee3, 24)?;
        let bytes = self.expect(2, 0x4a, 4)?;
        if r.len() != 24 || u32at(r, 0) != 0x297e {
            return Err(BAD.into());
        }
        let span = Span::get(r, 8)?;
        let used = span.count * 4;
        if span.id != 2
            || span.off != 0
            || used > bytes.len()
            || bytes[used..].iter().any(|&b| b != 0)
        {
            return Err(BAD.into());
        }
        Ok(&bytes[..used])
    }

    pub fn extend_inventory(
        &mut self,
        idx: &mut [u8],
        goods: &mut Self,
        data: &mut [u8],
        add: &[(u32, String)],
        keys: &GtaViKeys,
    ) -> Res<()> {
        let index = self.index()?.to_vec();
        let mut names_before = names(idx, keys)?;
        if names_before.len() != STOCK_COUNT
            || self.rows[2] != index
            || !names_before
                .keys()
                .copied()
                .eq(index.chunks_exact(4).map(|p| u32at(p, 0)))
            || add.is_empty()
            || add.len() > CAPACITY
            || !names(data, keys)?.is_empty()
        {
            return Err(BAD.into());
        }
        // Every eight extra numeric IDs need 32 bytes. Transfer an intact
        // vehicle symbol of that size to the adjacent product dictionary.
        // Transfer symbols only, never inventory IDs, prices or progress.
        let range = strings(idx, self.end)?;
        let mut blob = idx[range.start + 8..range.end].to_vec();
        let runs = string_blob::parse(&blob)?;
        let run = runs.first().ok_or(BAD)?;
        if runs.len() != 1
            || run.id != string_blob::CATEGORY_1_RUN
            || run.off != 12
            || run.off + run.len as usize != blob.len()
        {
            return Err(BAD.into());
        }
        string_blob::decipher_blob(&mut blob, keys)?;
        let entries = string_blob::run_strings(&blob, run);
        let needed = add.len().div_ceil(8);
        let mut moved = Vec::new();
        let mut keep = Vec::new();
        for name in entries {
            if moved.len() < needed && name.len() == 31 && name.starts_with("VEHICLEMOD_") {
                moved.push(name);
            } else {
                keep.extend_from_slice(name.as_bytes());
                keep.push(0);
            }
        }
        if moved.len() != needed || padded(keep.len() + 1) + needed * 32 != run.len as usize {
            return Err(BAD.into());
        }
        keep.resize(padded(keep.len() + 1), 0);
        keys.string_encrypt(&mut keep)?;
        blob.truncate(12);
        put(&mut blob, 8, keep.len() as u32);
        blob.extend(keep);
        let old_end = self.end;
        self.reframe(idx, range, blob)?;
        if self.end != old_end + needed * 32 {
            return Err(BAD.into());
        }

        for (hash, name) in add {
            if or_io::string_hash(name.as_bytes()) != *hash
                || names_before.insert(*hash, name.clone()).is_some()
            {
                return Err("Reserved item name conflict".into());
            }
            self.rows[2].extend_from_slice(&hash.to_le_bytes());
        }
        self.rows[2].resize(index.len() + needed * 32, 0);
        Span {
            id: 2,
            off: 0,
            count: STOCK_COUNT + add.len(),
        }
        .set(&mut self.rows[1], 8);
        self.write(idx)?;

        // The product table has space after deduplicating filter lists.
        // Category 1 is the named, case-folded string registry. Its plain
        // run and its eight-byte descriptor together occupy whole rows.
        let range = strings(data, goods.end)?;
        let mut results = data[range.start + 8..range.end].to_vec();
        let runs = string_blob::parse(&results)?;
        if runs.len() != 4
            || runs.iter().any(|v| v.id == 1 || v.category == Some(1))
            || runs
                .last()
                .is_none_or(|v| v.off + v.len as usize != results.len())
        {
            return Err(BAD.into());
        }
        let mut text = Vec::new();
        for name in moved.iter().chain(add.iter().map(|(_, n)| n)) {
            text.extend_from_slice(name.as_bytes());
            text.push(0);
        }
        text.resize(padded(text.len() + 1 + 8) - 8, 0);
        put(&mut results, 0, (runs.len() + 1) as u32);
        let at = 4 + 8 * runs.len();
        results.splice(
            at..at,
            [1u32.to_le_bytes(), u32::try_from(text.len())?.to_le_bytes()].concat(),
        );
        results.extend(text);
        goods.reframe(data, range, results)?;

        let check = Self::parse(idx, 2)?;
        let ids = check.index()?;
        if !ids.starts_with(&index)
            || !names_before
                .keys()
                .copied()
                .eq(ids.chunks_exact(4).map(|p| u32at(p, 0)))
        {
            return Err("Inventory order changed".into());
        }
        // Product data and its checksum are serialized after products().
        // Verify the complete registry after those writes in verify_names.
        Ok(())
    }
}

pub(in crate::pack::market) fn verify_names(
    original: &[u8],
    idx: &[u8],
    goods: &[u8],
    add: &[(u32, String)],
    keys: &GtaViKeys,
) -> Res<()> {
    let mut expected = names(original, keys)?;
    expected.extend(add.iter().cloned());
    let mut actual = names(idx, keys)?;
    for (id, name) in names(goods, keys)? {
        if actual.insert(id, name).is_some() {
            return Err(ERR.into());
        }
    }
    if expected != actual {
        return Err("Inventory symbol mismatch".into());
    }
    Ok(())
}
