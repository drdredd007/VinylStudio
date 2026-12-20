//! RBM records are addressed by block number plus byte offset, never by
//! absolute file position. Keep every existing block number. If a car lacks
//! a diffuse feature, append its declaration and expand the three directories
//! inside the resource, leaving the original member definitions in place.
use super::diffuse::{DIFFUSE, Source, Table};
use super::{Placement, Res, put, u32at, u64at, wide};
use or_io::meta::binary::rbm::gta6;
use std::collections::{BTreeMap, HashMap};

type Site = (usize, usize);
type Slice = (usize, usize, usize, usize, bool);
const BAD: &str = "Unsupported vehicle block layout";
const LIMIT: usize = 1 << 20;
const CURVES: u32 = 0x17;
pub(super) fn ptr(id: usize, off: usize) -> u64 {
    (off as u64) << 20 | id as u64
}
pub(super) fn split(q: u64) -> Site {
    ((q & 0xfffff) as usize, (q >> 20) as usize)
}
pub(super) fn desc(r: &mut [u8], p: usize, n: usize, q: u64) {
    put(r, p, n as u32);
    put(r, p + 4, n as u32);
    wide(r, p + 8, q);
}
// Leaf offsets are relative to the original counted list, never the block.
#[derive(Default)]
pub(super) struct ListInsert {
    pub at: usize,
    pub data: Vec<u8>,
}
impl ListInsert {
    pub fn apply(self, target: &mut Vec<u8>, stride: usize) -> Res<()> {
        if self.at > target.len() || self.at % stride != 0 || self.data.len() % stride != 0 {
            return Err(BAD.into());
        }
        target.splice(self.at..self.at, self.data);
        Ok(())
    }
}

// Order is meaningful in a definition stream. Retain every original pointer
// and insert siblings immediately after the stock definition they clone.
fn interleave(original: &[u8], mut groups: HashMap<u64, Vec<u64>>) -> Res<Vec<u8>> {
    if original.len() % 8 != 0 {
        return Err(BAD.into());
    }
    let mut out =
        Vec::with_capacity(original.len() + groups.values().map(Vec::len).sum::<usize>() * 8);
    for chunk in original.chunks_exact(8) {
        out.extend_from_slice(chunk);
        if let Some(siblings) = groups.get_mut(&u64at(chunk, 0)) {
            if siblings.is_empty() {
                return Err("Duplicate registration anchor".into());
            }
            for q in siblings.drain(..) {
                out.extend_from_slice(&q.to_le_bytes());
            }
        }
    }
    if groups.values().any(|g| !g.is_empty()) {
        return Err("Missing registration anchor".into());
    }
    Ok(out)
}

// Curves often have long constant ends. If a sequence ends with another's
// prefix, the two descriptors can share those exact, whole samples.
fn overlap(left: &[u8], right: &[u8], stride: usize) -> usize {
    (1..=left.len().min(right.len()) / stride)
        .rev()
        .map(|n| n * stride)
        .find(|&n| left.ends_with(&right[..n]))
        .unwrap_or(0)
}

fn order_curves(raw: &[u8], list: &mut [Slice], stride: usize) {
    // The local resources have only a handful of curves. Bound work for
    // unfamiliar larger tables and keep their original order.
    let n = list.len();
    if !(2..=16).contains(&n) {
        return;
    }
    let curve = |i: usize| {
        let (off, m, ..) = list[i];
        &raw[off..off + m * stride]
    };
    let mut savings = vec![vec![0; n]; n];
    for (i, row) in savings.iter_mut().enumerate() {
        for (j, score) in row.iter_mut().enumerate() {
            if i != j {
                *score = overlap(curve(i), curve(j), stride);
            }
        }
    }
    // Try every starting curve, following the longest available match.
    let mut best = (0..n).collect::<Vec<_>>();
    let mut best_score = (1..n).map(|i| savings[i - 1][i]).sum::<usize>();
    for first in 0..n {
        let mut order = (0..n).collect::<Vec<_>>();
        order.swap(0, first);
        let mut total = 0;
        for i in 1..n {
            let row = &savings[order[i - 1]];
            let (score, j) = (i..n).map(|j| (row[order[j]], j)).max().unwrap();
            total += score;
            order.swap(i, j);
        }
        if total > best_score {
            best = order;
            best_score = total
        }
    }
    let original = list.to_vec();
    for (r, idx) in list.iter_mut().zip(best) {
        *r = original[idx]
    }
}

struct Block {
    tag: u32,
    at: usize,
    orig: usize,
    bytes: Vec<u8>,
}
struct Zone {
    start: usize,
    end: usize,
    ids: Vec<usize>,
}
pub(super) struct Pool {
    b: Vec<Block>,
    directory: usize,
    root: Site,
    regions: Vec<Zone>,
    expansion: Option<[Table; 3]>,
}
impl Pool {
    pub fn read(data: &[u8]) -> Res<Self> {
        let mut b = vec![Block {
            tag: 0,
            at: 0,
            orig: 0,
            bytes: vec![],
        }];
        if data.len() < 96 || &data[16..20] != b"0DRP" {
            return Err(BAD.into());
        }
        let directory = (u32at(data, 56) & 0xfffffff) as usize;
        let root = u32at(data, 32) as usize;
        let model = gta6::read_model(data, &[])?;
        if model.data_blocks.len() != (u32at(data, 76) & 65535) as usize
            || directory + model.data_blocks.len() * 16 > data.len()
        {
            return Err(BAD.into());
        }
        for (i, row) in model.data_blocks.into_iter().enumerate() {
            let at = row.data_addr as usize & 0x0fff_ffff;
            let orig = row.data.len();
            let p = directory + 16 * i;
            if at + orig > data.len()
                || u32at(data, p) != row.data_type
                || u32at(data, p + 4) as usize != orig
                || u64at(data, p + 8) != (0x50000000 | at as u64)
                || (at < directory + 16 * (u32at(data, 76) & 65535) as usize
                    && at + orig > directory)
            {
                return Err(BAD.into());
            }
            b.push(Block {
                tag: row.data_type,
                at,
                orig,
                bytes: data[at..at + orig].to_vec(),
            });
        }
        let root_block = b.get(root).ok_or(BAD)?;
        if root_block.tag != 0xd25ffb01 || root_block.orig < 56 {
            return Err(BAD.into());
        }
        let mut order = (1..b.len()).filter(|&i| b[i].orig != 0).collect::<Vec<_>>();
        order.sort_by_key(|&i| b[i].at);
        let mut regions: Vec<Zone> = vec![];
        // The small style resources are often compressed in 64 KiB pages.
        // Mixing their tables can exhaust the allowance for one page even
        // when there is plenty of space in the resource as a whole.
        let styles = b.iter().any(|r| r.tag == 0xb07176ab);
        for i in order {
            let at = b[i].at;
            if at < 96 || regions.last().is_some_and(|r| r.end > at) {
                return Err(BAD.into());
            }
            if let Some(z) = regions.last_mut().filter(|z| {
                z.end.next_multiple_of(16) == at
                    && z.start % 16 == 0
                    && !(styles && at % 65536 == 0)
            }) {
                z.end = at + b[i].orig;
                z.ids.push(i);
            } else {
                regions.push(Zone {
                    start: at,
                    end: at + b[i].orig,
                    ids: vec![i],
                });
            }
        }
        // The small category index has an unused, zero-filled tail after its
        // final metadata table. Confirm the full known layout before using it.
        if data.len() == 0x50000
            && directory == 0x8790
            && b.len() == 5
            && b[1].tag == 0x3148b4b0
            && b[3].tag == 0x4a
            && b[3].orig == 29800
            && u64at(data, 40) == 0x50044328
            && regions.last().is_some_and(|r| r.end <= 0x45000)
            && data[0x45000..].iter().all(|&x| x == 0)
        {
            regions.push(Zone {
                start: 0x45000,
                end: 0x50000,
                ids: vec![],
            });
        }
        Ok(Self {
            b,
            directory,
            root: (root, 40),
            regions,
            expansion: None,
        })
    }
    pub fn prepare_source(&mut self, data: &[u8], donor: &Source) -> Res<()> {
        for r in super::diffuse::padding(data)? {
            self.regions.push(Zone {
                start: r.start,
                end: r.end,
                ids: vec![],
            });
        }
        if self.b.iter().any(|b| b.tag == DIFFUSE) {
            return donor.check(data);
        }
        let tables = donor.extend(data)?;
        for table in &tables {
            let r = &table.old;
            if self
                .regions
                .iter()
                .any(|z| z.start < r.end && z.end > r.start)
            {
                return Err(BAD.into());
            }
            self.regions.push(Zone {
                start: r.start.next_multiple_of(16),
                end: r.end,
                ids: vec![],
            });
        }
        self.expansion = Some(tables);
        self.b.push(Block {
            tag: DIFFUSE,
            at: 0,
            orig: 0,
            bytes: vec![],
        });
        Ok(())
    }
    pub fn site(&self, pos: usize) -> Res<Site> {
        let (id, block) = self
            .b
            .iter()
            .enumerate()
            .find(|(_, b)| pos >= b.at && pos < b.at + b.orig)
            .ok_or(BAD)?;
        Ok((id, pos - block.at))
    }
    pub fn append(&mut self, tag: u32, bytes: &[u8]) -> Res<u64> {
        let i = self
            .b
            .iter()
            .rposition(|b| {
                b.tag == tag
                    && (b.orig != 0 || (tag == DIFFUSE && self.expansion.is_some()))
                    && b.bytes.len() + bytes.len() <= LIMIT
            })
            .ok_or_else(|| format!("Missing or full vehicle table {tag:08x}"))?;
        let pos = self.b[i].bytes.len();
        self.b[i].bytes.extend_from_slice(bytes);
        Ok(ptr(i, pos))
    }
    pub fn record(&self, pos: usize, size: usize) -> Res<Vec<u8>> {
        let (j, at) = self.site(pos)?;
        Ok(self.b[j].bytes.get(at..at + size).ok_or(BAD)?.to_vec())
    }
    pub fn set_list(&mut self, pos: usize, data: &[u8]) -> Res<()> {
        let (j, at) = self.site(pos)?;
        let q = self.append(0x4a, data)?;
        desc(&mut self.b[j].bytes, at, data.len() / 4, q);
        Ok(())
    }
    pub fn register_after(&mut self, entries: &[(usize, u64)]) -> Res<()> {
        let mut groups = HashMap::<_, Vec<_>>::new();
        for &(anchor, q) in entries {
            let (block, at) = self.site(anchor)?;
            let (dst, off) = split(q);
            let record = self.b.get(dst).ok_or(BAD)?;
            // A new block has no same-type anchor in the stock registry.
            // Put its record directly after the layer it configures.
            let new_source = self.expansion.is_some()
                && record.tag == DIFFUSE
                && self.b[block].tag == 0x44cc9d8c;
            if (self.b[block].tag != record.tag && !new_source)
                || off < record.orig
                || off >= record.bytes.len()
            {
                return Err(BAD.into());
            }
            groups.entry(ptr(block, at)).or_default().push(q);
        }
        let (id, p) = self.root;
        let s = &self.b[id].bytes;
        let n = u32at(s, p) as usize;
        let (j, start) = split(u64at(s, p + 8));
        let v = self.b.get_mut(j).ok_or(BAD)?;
        if v.tag != 7
            || start != 0
            || v.orig != n * 8
            || v.bytes.len() != n * 8
            || n + entries.len() > LIMIT / 8
        {
            return Err(BAD.into());
        }
        let expanded = interleave(&v.bytes, groups)?;
        let mut inserted = entries
            .iter()
            .map(|(_, q)| *q)
            .collect::<std::collections::HashSet<_>>();
        if inserted.len() != entries.len()
            || !expanded
                .chunks_exact(8)
                .filter(|chunk| !inserted.remove(&u64at(chunk, 0)))
                .eq(v.bytes.chunks_exact(8))
            || !inserted.is_empty()
        {
            return Err("Invalid vehicle feature registration".into());
        }
        v.bytes = expanded;
        desc(&mut self.b[id].bytes, p, n + entries.len(), ptr(j, start));
        Ok(())
    }
    // Only deduplicate a complete partition of a primitive leaf block. Verify
    // every referenced sequence, including any explicitly appended mod IDs.
    pub fn share(
        &mut self,
        types: &[(u32, usize)],
        additions: HashMap<Site, ListInsert>,
    ) -> Res<()> {
        self.share_parts(types, additions, false)
    }

    // Some cars keep unrelated data in the same primitive array as the
    // constant lookup tables. Leave such blocks completely untouched.
    pub fn share_lookup_tables(&mut self) -> Res<()> {
        self.share_parts(&[(CURVES, 8), (0x15, 4)], HashMap::new(), true)
    }

    fn share_parts(
        &mut self,
        types: &[(u32, usize)],
        mut additions: HashMap<Site, ListInsert>,
        optional: bool,
    ) -> Res<()> {
        let mut leaves = BTreeMap::new();
        for (id, b) in self.b.iter().enumerate() {
            if let Some(&(_, stride)) = types.iter().find(|&&(tag, _)| tag == b.tag) {
                leaves.insert(id, (stride, vec![]));
            }
        }
        for (j, b) in self.b.iter().enumerate().skip(1) {
            if leaves.contains_key(&j) {
                continue;
            }
            // Two optional counted lists on vehicle options use PSO order.
            if b.tag == 0xe59aa857 && b.bytes.len() >= 320 {
                for p in [272, 304] {
                    let (id, off) = split(u64at(&b.bytes, p));
                    if let Some((stride, list)) = leaves.get_mut(&id) {
                        let n = u32at(&b.bytes, p + 8);
                        if self.b[id].tag != 0x4a || *stride != 4 || n >> 16 != n & 65535 || n == 0
                        {
                            return Err(BAD.into());
                        }
                        list.push((off, (n & 65535) as usize, j, p, true));
                    }
                }
            }
            for p in (0..b.bytes.len().saturating_sub(15)).step_by(8) {
                let v = u32at(&b.bytes, p) as usize;
                if v == 0 || v != u32at(&b.bytes, p + 4) as usize {
                    continue;
                }
                let (id, off) = split(u64at(&b.bytes, p + 8));
                if let Some((stride, list)) = leaves.get_mut(&id) {
                    if off + v * (*stride) <= self.b[id].orig {
                        list.push((off, v, j, p, false));
                    }
                }
            }
        }
        for (id, (stride, mut list)) in leaves {
            list.sort_unstable();
            let mut end = 0;
            if !list.iter().all(|&(off, n, ..)| {
                let expected = end;
                end += n * stride;
                off == expected
            }) || end != self.b[id].bytes.len()
            {
                if optional {
                    continue;
                }
                return Err(format!("Incomplete leaf partition for block {id}").into());
            }
            let raw = std::mem::take(&mut self.b[id].bytes);
            let curves = self.b[id].tag == CURVES;
            if curves {
                order_curves(&raw, &mut list, stride)
            }
            let mut pos = BTreeMap::<Vec<u8>, usize>::new();
            for (off, n, table, p, reversed) in list {
                let mut part = raw[off..off + n * stride].to_vec();
                if let Some(extra) = additions.remove(&(table, p)) {
                    if reversed {
                        return Err(BAD.into());
                    }
                    extra.apply(&mut part, stride)?;
                }
                let addr = *pos.entry(part.clone()).or_insert_with(|| {
                    let out = &mut self.b[id].bytes;
                    let shared = if curves {
                        overlap(out, &part, stride)
                    } else {
                        0
                    };
                    let dest = out.len() - shared;
                    out.extend_from_slice(&part[shared..]);
                    dest
                });
                if reversed {
                    wide(&mut self.b[table].bytes, p, ptr(id, addr));
                } else {
                    desc(
                        &mut self.b[table].bytes,
                        p,
                        part.len() / stride,
                        ptr(id, addr),
                    );
                }
                if self.b[id].bytes[addr..addr + part.len()] != part {
                    return Err(BAD.into());
                }
            }
        }
        if !additions.is_empty() {
            return Err(BAD.into());
        }
        Ok(())
    }
    // Fit whole blocks into disjoint regions. Narrow unaligned ranges are
    // kept in their original positions. References inside blocks use the
    // block number, so moving a complete block preserves all such links.
    fn arrange(&mut self, placement: Placement) -> Res<()> {
        let mut movable = vec![];
        for zone in &mut self.regions {
            if zone.start % 16 == 0 {
                movable.append(&mut zone.ids);
            }
        }
        movable.sort_by_key(|&i| (std::cmp::Reverse(self.b[i].bytes.len()), i));
        let mut offsets = self.regions.iter().map(|z| z.start).collect::<Vec<_>>();
        for i in movable {
            let n = self.b[i].bytes.len();
            // Fill the low regions first. Later pages can already contain
            // a near-full string table, with little compressed space left.
            let mut candidates = self
                .regions
                .iter()
                .enumerate()
                .filter(|(k, z)| z.start % 16 == 0 && offsets[*k] + n <= z.end);
            let k = match placement {
                Placement::First => candidates.next(),
                Placement::Tight => candidates.min_by_key(|(k, z)| z.end - offsets[*k] - n),
            }
            .map(|(k, _)| k)
            .ok_or_else(no_room)?;
            self.regions[k].ids.push(i);
            offsets[k] = (offsets[k] + n).next_multiple_of(16);
        }
        Ok(())
    }
    pub fn write(mut self, data: &mut [u8], placement: Placement) -> Res<()> {
        let first_table = self.b.len();
        let mut expansion = self.expansion.take();
        if let Some(tables) = expansion.as_mut() {
            // The final three buffers belong to the header, never to the
            // game's block namespace. Include them in the placement pass.
            let zone = self
                .regions
                .iter_mut()
                .find(|z| z.start % 16 == 0)
                .ok_or(BAD)?;
            zone.ids.push(first_table - 1);
            for table in tables {
                zone.ids.push(self.b.len());
                self.b.push(Block {
                    tag: 0,
                    at: 0,
                    orig: 0,
                    bytes: std::mem::take(&mut table.bytes),
                });
            }
            self.arrange(placement)?;
        }
        let size = |ids: &[usize]| -> usize {
            ids.iter()
                .enumerate()
                .map(|(k, &i)| {
                    let n = self.b[i].bytes.len();
                    if k + 1 == ids.len() {
                        n
                    } else {
                        n.next_multiple_of(16)
                    }
                })
                .sum()
        };
        // A tight region may contain the array of root pointers. Move a
        // suitable block to a region with slack, never across its boundary.
        for k in 0..self.regions.len() {
            while size(&self.regions[k].ids) > self.regions[k].end - self.regions[k].start {
                let mut dest = None;
                for (idx, &i) in self.regions[k].ids.iter().enumerate() {
                    if self.b[i].bytes.is_empty() {
                        continue;
                    }
                    for (dst, z) in self.regions.iter().enumerate() {
                        if dst != k
                            && z.start % 16 == 0
                            && size(&z.ids).next_multiple_of(16) + self.b[i].bytes.len()
                                <= z.end - z.start
                        {
                            let freed = self.b[i].bytes.len().next_multiple_of(16);
                            let needed = size(&self.regions[k].ids)
                                - (self.regions[k].end - self.regions[k].start);
                            let score = (
                                needed.saturating_sub(freed),
                                self.b[i].at / 65536 != z.start / 65536,
                                freed,
                            );
                            if dest.is_none_or(|(s, _, _)| score < s) {
                                dest = Some((score, idx, dst));
                            }
                        }
                    }
                }
                let (_, idx, dst) = dest.ok_or_else(no_room)?;
                let i = self.regions[k].ids.remove(idx);
                self.regions[dst].ids.push(i);
            }
        }
        for z in &self.regions {
            let mut at = z.start;
            for &i in &z.ids {
                let block = &mut self.b[i];
                let end = at + block.bytes.len();
                if end > z.end {
                    return Err(BAD.into());
                }
                data[at..end].copy_from_slice(&block.bytes);
                data[end..end.next_multiple_of(16).min(z.end)].fill(0);
                block.at = at;
                at = end.next_multiple_of(16);
            }
            if at < z.end {
                data[at..z.end].fill(0);
            }
        }
        if let Some(tables) = expansion {
            for (kind, table) in tables.iter().enumerate() {
                table.relocate(data, kind, self.b[first_table + kind].at);
            }
            self.directory = self.b[first_table + 2].at;
            self.b.truncate(first_table);
        }
        for (i, block) in self.b[1..].iter().enumerate() {
            let p = self.directory + i * 16;
            put(data, p, block.tag);
            put(data, p + 4, block.bytes.len() as u32);
            wide(data, p + 8, 0x50000000 | block.at as u64);
        }
        let check = gta6::read_model(data, &[])?;
        if check.data_blocks.len() != self.b.len() - 1
            || check
                .data_blocks
                .iter()
                .zip(&self.b[1..])
                .any(|(a, b)| a.data_type != b.tag || a.data.as_slice() != b.bytes.as_slice())
        {
            return Err("Vehicle table readback mismatch".into());
        }
        Ok(())
    }
}
pub(super) fn no_room() -> &'static str {
    crate::tr(
        "В таблице этого кузова нет места для ещё одной карточки",
        "This model has no room for another card",
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn curves_share_only_whole_samples() {
        assert_eq!(overlap(&[1, 2, 3, 4], &[3, 4, 0, 1], 2), 2);
        assert_eq!(overlap(&[1, 2, 3, 4], &[4, 0, 1, 2], 2), 0);
        let raw = [2, 3, 4, 5, 0, 1, 2, 3, 4, 5, 6, 7];
        let mut order = [
            (0, 2, 3, 20, false),
            (4, 2, 8, 72, false),
            (8, 2, 9, 16, false),
        ];
        order_curves(&raw, &mut order, 2);
        assert_eq!(
            order,
            [
                (4, 2, 8, 72, false),
                (0, 2, 3, 20, false),
                (8, 2, 9, 16, false)
            ]
        );
    }

    #[test]
    fn incomplete_tables_keep_their_unreferenced_data() -> Res<()> {
        let block = |tag, bytes: Vec<u8>| Block {
            tag,
            at: 0,
            orig: bytes.len(),
            bytes,
        };
        let mut header = vec![0; 32];
        desc(&mut header, 0, 1, ptr(2, 0));
        desc(&mut header, 16, 1, ptr(2, 8));
        let mut pool = Pool {
            b: vec![
                block(0, vec![]),
                block(123, header.clone()),
                block(CURVES, vec![42; 24]),
            ],
            regions: vec![],
            root: (0, 0),
            directory: 0,
            expansion: None,
        };
        pool.share_lookup_tables()?;
        assert_eq!(pool.b[1].bytes, header);
        assert_eq!(pool.b[2].bytes, [42; 24]);
        assert!(pool.share(&[(CURVES, 8)], HashMap::new()).is_err());
        pool.b[2].bytes.truncate(16);
        pool.b[2].orig = 16;
        pool.share_lookup_tables()?;
        assert_eq!(pool.b[2].bytes, [42; 8]);
        assert_eq!(u64at(&pool.b[1].bytes, 8), ptr(2, 0));
        assert_eq!(u64at(&pool.b[1].bytes, 24), ptr(2, 0));
        Ok(())
    }

    #[test]
    fn register_two_designs_before_the_vehicle() {
        let group = || HashMap::from([(1, vec![11, 12]), (2, vec![21, 22])]);
        let encode = |v: &[u64]| v.iter().flat_map(|x| x.to_le_bytes()).collect::<Vec<_>>();
        let original = encode(&[1, 8, 2, 9]);
        assert_eq!(
            interleave(&original, group()).unwrap(),
            encode(&[1, 11, 12, 8, 2, 21, 22, 9])
        );
        assert!(interleave(&encode(&[1, 9]), group()).is_err());
        assert!(interleave(&encode(&[1, 1, 2]), group()).is_err());
    }
    #[test]
    fn insert_ids_next_to_template_preserving_other_options() {
        let mut ids = vec![1, 0, 2, 0, 50, 0];
        let patch = |at| ListInsert {
            at,
            data: vec![3, 0, 4, 0],
        };
        assert!(patch(3).apply(&mut ids, 2).is_err());
        assert!(patch(8).apply(&mut ids, 2).is_err());
        patch(4).apply(&mut ids, 2).unwrap();
        assert_eq!(ids, [1, 0, 2, 0, 3, 0, 4, 0, 50, 0]);
    }
}
