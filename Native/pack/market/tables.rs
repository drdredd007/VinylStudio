//! Fixed-length PSO tables. Only the known row sets are editable. New rows
//! reuse identical, immutable leaves. All stock array contents are checked
//! before storage is reused. Inventory and product dictionaries share
//! category 1 and retain all stock symbols across the two PSO frames.
pub(super) mod inventory;
use super::{Res, put, u32at, u64at, wide};
use crate::card::{Card, GROUP};
use std::collections::BTreeMap;

const ERR: &str = "Unsupported workshop table layout";
fn padded(n: usize) -> usize {
    n.next_multiple_of(16)
}

pub struct Tables {
    tags: Vec<u32>,
    rows: Vec<Vec<u8>>,
    end: usize,
}

fn checksum(body: &mut [u8]) -> Res<u32> {
    let n = body.len();
    if n < 20
        || &body[n - 4..] != b"zppp"
        || u32::from_be_bytes(body[n - 12..n - 8].try_into()?) as usize != n
    {
        return Err(ERR.into());
    }
    or_io::meta::binary::pso::vinyl_checksum(body).ok_or_else(|| ERR.into())
}

#[derive(Clone, Copy)]
struct Span {
    id: usize,
    off: usize,
    count: usize,
}
impl Span {
    fn get(row: &[u8], p: usize) -> Res<Self> {
        let v = row.get(p..p + 16).ok_or(ERR)?;
        let q = u64at(v, 0) as usize;
        let n = u32at(v, 8);
        if n >> 16 != n & 65535 || u32at(v, 12) != 0 {
            return Err(ERR.into());
        }
        Ok(Self {
            id: q & 0xfffff,
            off: q >> 20,
            count: (n & 65535) as usize,
        })
    }
    fn set(self, row: &mut [u8], p: usize) {
        wide(row, p, ((self.off as u64) << 20) | self.id as u64);
        put(row, p + 8, self.count as u32 * 0x10001);
    }
    fn range(self, stride: usize) -> std::ops::Range<usize> {
        self.off..self.off + self.count * stride
    }
}
impl Tables {
    pub fn parse(body: &mut [u8], count: usize) -> Res<Self> {
        if body.len() < 16 + count * 16
            || &body[..4] != b"PSIN"
            || &body[8 + count * 16..16 + count * 16] != b"pppppppp"
        {
            return Err(ERR.into());
        }
        let stored = u32::from_be_bytes(body[body.len() - 8..body.len() - 4].try_into()?);
        if checksum(body)? != stored {
            return Err("Workshop table checksum mismatch".into());
        }
        let mut start = 16 + count * 16;
        let end = u32::from_be_bytes(body[4..8].try_into()?) as usize;
        let mut rows = vec![vec![]];
        let mut tags = vec![0];
        for i in 0..count {
            let at = 8 + i * 16;
            if u64at(body, at + 8) != 0xaaaaaaaaaaaaaaaa {
                return Err(ERR.into());
            }
            tags.push(u32at(body, at));
            let n = u32at(body, at + 4) as usize;
            rows.push(body.get(start..start + n).ok_or(ERR)?.to_vec());
            start += padded(n);
        }
        if start != end || end > body.len() {
            return Err(ERR.into());
        }
        Ok(Self { tags, rows, end })
    }
    fn expect(&self, id: usize, tag: u32, stride: usize) -> Res<&[u8]> {
        let r = self.rows.get(id).ok_or(ERR)?;
        if self.tags[id] != tag || r.len() % stride != 0 {
            return Err(ERR.into());
        }
        Ok(r)
    }
    pub fn write(&self, body: &mut [u8]) -> Res<()> {
        let mut at = self.rows.len() * 16;
        for (i, r) in self.rows.iter().enumerate().skip(1) {
            if at + padded(r.len()) > self.end {
                return Err(ERR.into());
            }
            put(body, 12 + (i - 1) * 16, r.len() as u32);
            body[at..at + r.len()].copy_from_slice(r);
            at += padded(r.len());
        }
        if at != self.end {
            return Err(ERR.into());
        }
        checksum(body)?;
        let read = Self::parse(body, self.rows.len() - 1)?;
        if self.tags != read.tags || self.rows != read.rows {
            return Err("Could not verify workshop rows".into());
        }
        Ok(())
    }
    fn source(&self, desc: Span, stride: usize, key: u32) -> Res<Vec<u8>> {
        let rows = self
            .rows
            .get(desc.id)
            .and_then(|r| r.get(desc.range(stride)))
            .ok_or(ERR)?;
        let r = rows
            .chunks_exact(stride)
            .find(|r| u32at(r, 0) == key)
            .ok_or("Missing livery product template")?;
        Ok(r.to_vec())
    }
    fn insert(
        &mut self,
        root: usize,
        p: usize,
        id: usize,
        stride: usize,
        add: Vec<Vec<u8>>,
        following: &[usize],
    ) -> Res<()> {
        let mut desc = Span::get(&self.rows[root], p)?;
        if desc.id != id || desc.count + add.len() > 65535 || add.iter().any(|a| a.len() != stride)
        {
            return Err(ERR.into());
        }
        let span = desc.range(stride);
        let old = self.rows[id].get(span.clone()).ok_or(ERR)?;
        let mut sorted = old
            .chunks_exact(stride)
            .map(|row| (u32at(row, 0), row))
            .collect::<BTreeMap<_, _>>();
        if sorted.len() != desc.count || !sorted.values().copied().eq(old.chunks_exact(stride)) {
            return Err(ERR.into());
        }
        for v in &add {
            if sorted.insert(u32at(v, 0), v).is_some() {
                return Err("Duplicate workshop item".into());
            }
        }
        let rows = sorted.into_values().flatten().copied().collect::<Vec<_>>();
        let extra = add.len() * stride;
        self.rows[id].splice(span.clone(), rows);
        desc.count += add.len();
        desc.set(&mut self.rows[root], p);
        for &q in following {
            if q == p {
                continue;
            }
            let mut other = Span::get(&self.rows[root], q)?;
            if other.id != id || other.count == 0 {
                continue;
            }
            if other.off >= span.end {
                other.off += extra;
                other.set(&mut self.rows[root], q);
            } else if other.range(stride).end > span.start {
                return Err(ERR.into());
            }
        }
        Ok(())
    }
    fn append(&mut self, id: usize, data: &[u8]) -> Span {
        let off = self.rows[id].len();
        self.rows[id].extend_from_slice(data);
        Span { id, off, count: 1 }
    }
    // A donor must have a proven, exhaustive list of references. Do not
    // move unrelated records or apply pattern-based pointer replacements.
    fn share(&mut self, id: usize, stride: usize, parents: &[(usize, usize, usize)]) -> Res<()> {
        let mut refs = vec![];
        for &(table, width, field) in parents {
            for p in (field..self.rows[table].len()).step_by(width) {
                let s = Span::get(&self.rows[table], p)?;
                if s.id == id && s.count != 0 {
                    refs.push((s.off, s.count, table, p));
                }
            }
        }
        refs.sort_unstable();
        let data = std::mem::take(&mut self.rows[id]);
        let mut memo = BTreeMap::<&[u8], usize>::new();
        let mut start = 0;
        for (off, count, table, p) in refs {
            if off != start {
                return Err(ERR.into());
            }
            start += count * stride;
            let source = data.get(off..start).ok_or(ERR)?;
            let pos = *memo
                .entry(source)
                .or_insert_with(|| self.append(id, source).off);
            let s = Span {
                id,
                off: pos,
                count,
            };
            s.set(&mut self.rows[table], p);
            if &self.rows[id][Span::get(&self.rows[table], p)?.range(stride)] != source {
                return Err(ERR.into());
            }
        }
        if start != data.len() {
            return Err(ERR.into());
        }
        Ok(())
    }
    fn fit(&mut self, id: usize, stride: usize) -> Res<()> {
        let used = self.rows.len() * 16
            + self
                .rows
                .iter()
                .enumerate()
                .filter(|(i, _)| *i != id)
                .map(|(_, r)| padded(r.len()))
                .sum::<usize>();
        let room = self.end.checked_sub(used).ok_or(ERR)?;
        let n = room / stride * stride;
        if padded(n) != room || n < self.rows[id].len() {
            return Err("Insufficient workshop table capacity".into());
        }
        self.rows[id].resize(n, 0);
        Ok(())
    }
    pub fn products(&mut self, cards: &[&Card]) -> Res<()> {
        self.expect(15, 0x756e62e7, 312)?;
        self.expect(19, 0x101, 104)?;
        self.expect(5, 0x106, 48)?;
        self.expect(9, 0x102b3cf2, 24)?;
        self.expect(16, 0x4d, 4)?;
        self.expect(22, 0xc7bb2f85, 16)?;
        self.share(22, 16, &[(19, 104, 72)])?;
        let (mut products, mut labels) = (vec![], vec![]);
        for c in cards {
            let mut r = self.source(Span::get(&self.rows[15], 88)?, 104, c.source)?;
            if u32at(&r, 16) != c.source
                || u32at(&r, 20) != 0x12d416b7
                || u32at(&r, 24) != 0x7a5e4819
                || u32at(&r, 48) != c.source_mid
            {
                return Err(ERR.into());
            }
            // Both the 64-bit model and the MID identify the new part.
            // Preserve the template's sale conditions.
            put(&mut r, 0, c.item);
            put(&mut r, 16, c.item);
            wide(&mut r, 40, c.model);
            put(&mut r, 48, c.mid);
            products.push(r);
            let mut l = self.source(Span::get(&self.rows[15], 272)?, 48, c.source)?;
            let span = Span::get(&l, 16)?;
            if u32at(&l, 8) != c.source || !matches!(span.id, 8 | 9) || span.count != 3 {
                return Err(ERR.into());
            }
            let mut fields = self.rows[span.id].get(span.range(24)).ok_or(ERR)?.to_vec();
            // Stock livery labels occupy three consecutive cells, even
            // when the two title fields contain the same key.
            for (field, (kind, key)) in fields.chunks_exact_mut(24).zip([
                (0x00dca6e6, GROUP),
                (0x73186832, c.title),
                (0x1e32a1bb, c.title),
            ]) {
                if u32at(field, 0) != kind || Span::get(field, 8)?.count != 1 {
                    return Err(ERR.into());
                }
                self.append(16, &key.to_le_bytes()).set(field, 8);
            }
            put(&mut l, 0, c.item);
            put(&mut l, 8, c.item);
            Span {
                count: 3,
                ..self.append(9, &fields)
            }
            .set(&mut l, 16);
            labels.push(l);
        }
        self.insert(15, 88, 19, 104, products, &[])?;
        self.insert(15, 272, 5, 48, labels, &[])?;
        self.fit(22, 16)
    }
    pub fn prices(&mut self, cards: &[&Card]) -> Res<()> {
        self.expect(20, 0x42162344, 256)?;
        self.expect(21, 0x100, 64)?;
        self.expect(22, 0x101, 40)?;
        self.expect(25, 0x103, 32)?;
        self.expect(12, 0x5e46dbc5, 48)?;
        self.expect(18, 0x5e3366, 8)?;
        for i in 6..=8 {
            self.expect(i, 0x1e28ed16, 48)?;
        }
        self.share(18, 8, &[(6, 48, 16), (7, 48, 16), (8, 48, 16)])?;
        let (mut purchases, mut costs, mut tags) = (vec![], vec![], vec![]);
        for c in cards {
            let source = |p, w| self.source(Span::get(&self.rows[20], p)?, w, c.source);
            let mut r = source(24, 64)?;
            let mut cost = source(48, 40)?;
            let mut tag = source(144, 32)?;
            let span = Span::get(&r, 32)?;
            if span.count != 1 || !matches!(span.id, 11 | 12) {
                return Err(ERR.into());
            }
            let mut child = self.source(span, 48, c.source)?;
            put(&mut child, 0, c.item);
            self.append(12, &child).set(&mut r, 32);
            for (v, k) in [(&mut r, 8), (&mut cost, 16), (&mut tag, 8)] {
                if u32at(v, k) != c.source {
                    return Err(ERR.into());
                }
                put(v, 0, c.item);
                put(v, k, c.item);
            }
            purchases.push(r);
            costs.push(cost);
            tags.push(tag);
        }
        self.insert(20, 24, 21, 64, purchases, &[])?;
        self.insert(20, 48, 22, 40, costs, &[72])?;
        self.insert(20, 144, 25, 32, tags, &[168, 192])?;
        self.fit(18, 8)
    }
    pub fn flags(&mut self, cards: &[&Card]) -> Res<()> {
        let root = self.expect(14, 0x100, 112)?;
        let p = root
            .chunks_exact(112)
            .position(|r| u32at(r, 0) == 0xe3a29974)
            .ok_or(ERR)?
            * 112
            + 48;
        let refs = (48..root.len()).step_by(112).collect::<Vec<_>>();
        self.expect(11, 0x283bc1d8, 24)?;
        self.expect(8, 0xf49711ff, 12)?;
        self.share(8, 12, &[(11, 24, 8)])?;
        let mut flags = vec![];
        for c in cards {
            let mut r = self.source(Span::get(&self.rows[14], p)?, 24, c.source)?;
            if Span::get(&r, 8)?.count != 3 {
                return Err(ERR.into());
            }
            put(&mut r, 0, c.item);
            flags.push(r);
        }
        self.insert(14, p, 11, 24, flags, &refs)?;
        self.fit(8, 12)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn two_cards_keep_their_own_models_and_label_cells() -> Res<()> {
        use serde_json::json;
        let mut t = Tables {
            tags: vec![0; 25],
            rows: vec![vec![]; 25],
            end: 4096,
        };
        for (id, tag, len) in [
            (15, 0x756e62e7, 312),
            (19, 0x101, 104),
            (5, 0x106, 48),
            (9, 0x102b3cf2, 72),
            (16, 0x4d, 12),
            (22, 0xc7bb2f85, 0),
        ] {
            t.tags[id] = tag;
            t.rows[id].resize(len, 0);
        }
        let cell = |id, off| Span { id, off, count: 1 };
        cell(19, 0).set(&mut t.rows[15], 88);
        cell(5, 0).set(&mut t.rows[15], 272);
        Span {
            count: 3,
            ..cell(9, 0)
        }
        .set(&mut t.rows[5], 16);
        let template = json!({"item":"9d559d03", "mid":"30d0f378"});
        let card = |token, item| -> Res<Card> {
            let doc = json!({"name":"Example","token":token,"id":"a","code":"cometretro"});
            let mut c = Card::from_work(&doc, &template)?.unwrap();
            c.item = item;
            Ok(c)
        };
        let a = card(0, 0xffffb59d)?;
        let b = card(1, 0xffffb809)?;
        for offset in [0, 8] {
            put(&mut t.rows[5], offset, a.source);
        }
        let donor = &mut t.rows[19];
        put(donor, 0, a.source);
        put(donor, 16, a.source);
        put(donor, 20, 0x12d416b7);
        put(donor, 24, 0x7a5e4819);
        wide(donor, 40, 0xe5d8a3874ccc4c3d);
        put(donor, 48, a.source_mid);
        for (i, kind) in [0x00dca6e6, 0x73186832, 0x1e32a1bb].into_iter().enumerate() {
            put(&mut t.rows[9], i * 24, kind);
            cell(16, i * 4).set(&mut t.rows[9], i * 24 + 8);
        }
        t.products(&[&b, &a])?;
        assert_eq!(u64at(&t.rows[19], 40), 0xe5d8a3874ccc4c3d);
        let mut positions = std::collections::BTreeSet::new();
        for c in [&a, &b] {
            let product = t.source(Span::get(&t.rows[15], 88)?, 104, c.item)?;
            assert_eq!(u64at(&product, 40), c.model);
            assert_eq!(u32at(&product, 48), c.mid);
            let label = t.source(Span::get(&t.rows[15], 272)?, 48, c.item)?;
            let fields = Span::get(&label, 16)?;
            let mut off = None;
            for (p, key) in [GROUP, c.title, c.title].into_iter().enumerate() {
                let field = Span::get(&t.rows[fields.id], fields.off + p * 24 + 8)?;
                assert_eq!(field.off, *off.get_or_insert(field.off) + p * 4);
                assert!(positions.insert(field.off));
                assert_eq!(u32at(&t.rows[field.id], field.off), key);
            }
        }
        Ok(())
    }
    #[test]
    fn stable_sorted_insertion_and_duplicate_rejection() {
        let mut t = Tables {
            tags: vec![0, 0, 0],
            rows: vec![vec![], vec![0; 32], vec![0; 12]],
            end: 0,
        };
        put(&mut t.rows[2], 0, 1);
        put(&mut t.rows[2], 4, 5);
        put(&mut t.rows[2], 8, 6);
        Span {
            id: 2,
            off: 0,
            count: 2,
        }
        .set(&mut t.rows[1], 0);
        Span {
            id: 2,
            off: 8,
            count: 1,
        }
        .set(&mut t.rows[1], 16);
        let add = |value: u32| vec![value.to_le_bytes().to_vec()];
        t.insert(1, 0, 2, 4, add(4), &[16]).unwrap();
        assert_eq!(Span::get(&t.rows[1], 0).unwrap().count, 3);
        assert_eq!(Span::get(&t.rows[1], 16).unwrap().off, 12);
        assert_eq!(u32at(&t.rows[2], 4), 4);
        assert_eq!(u32at(&t.rows[2], 12), 6);
        assert!(t.insert(1, 0, 2, 4, add(5), &[16]).is_err());
    }
    #[test]
    fn sharing_requires_full_coverage() {
        let mut t = Tables {
            tags: vec![0, 0, 0],
            rows: vec![vec![], vec![0; 32], vec![1; 8]],
            end: 0,
        };
        for n in 0..2 {
            Span {
                id: 2,
                off: 4 * n,
                count: 1,
            }
            .set(&mut t.rows[1], 16 * n);
        }
        t.share(2, 4, &[(1, 16, 0)]).unwrap();
        assert_eq!(t.rows[2], vec![1; 4]);
        assert_eq!(Span::get(&t.rows[1], 16).unwrap().off, 0);
        t.rows[2].extend_from_slice(&[0; 4]);
        assert!(t.share(2, 4, &[(1, 16, 0)]).is_err());
    }
}
