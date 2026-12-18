//! RBM records are addressed by block number plus byte offset, never by
//! absolute file position. Grow a table only inside the original data ranges.
//! The block directory and all non-data sections remain at their old offsets.
use super::{Res, put, u32at, u64at, wide};
use or_io::meta::binary::rbm::gta6;
use std::collections::{BTreeMap, HashMap};

type Site = (usize, usize);
const BAD: &str = "Unsupported vehicle block layout";
const LIMIT: usize = 1 << 20;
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
        })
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
            .rposition(|b| b.tag == tag && b.orig != 0 && b.bytes.len() + bytes.len() <= LIMIT)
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
    pub fn register(&mut self, entries: &[u64]) -> Res<()> {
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
        for refid in entries {
            v.bytes.extend_from_slice(&refid.to_le_bytes());
        }
        desc(&mut self.b[id].bytes, p, n + entries.len(), ptr(j, start));
        Ok(())
    }
    // Only deduplicate a complete partition of a primitive leaf block. Verify
    // every referenced sequence, including any explicitly appended mod IDs.
    pub fn share(
        &mut self,
        types: &[(u32, usize)],
        mut additions: HashMap<Site, Vec<u8>>,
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
            let raw = std::mem::take(&mut self.b[id].bytes);
            let mut used = 0;
            let mut pos = BTreeMap::<Vec<u8>, usize>::new();
            for (off, n, table, p, reversed) in list {
                if off != used {
                    return Err(format!("Incomplete leaf partition for block {id}").into());
                }
                used += n * stride;
                let mut part = raw[off..used].to_vec();
                if let Some(extra) = additions.remove(&(table, p)) {
                    if extra.len() % stride != 0 {
                        return Err(BAD.into());
                    }
                    part.extend_from_slice(&extra);
                }
                let addr = *pos.entry(part.clone()).or_insert_with(|| {
                    let out = &mut self.b[id].bytes;
                    let dest = out.len();
                    out.extend_from_slice(&part);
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
            if used != raw.len() {
                return Err(format!("Unreferenced leaf data in block {id}").into());
            }
        }
        if !additions.is_empty() {
            return Err(BAD.into());
        }
        Ok(())
    }
    pub fn write(mut self, data: &mut [u8]) -> Res<()> {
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
                let (_, idx, dst) = dest.ok_or_else(|| {
                    crate::tr(
                        "В таблице этого кузова нет места для ещё одной карточки",
                        "This model has no room for another card",
                    )
                })?;
                let i = self.regions[k].ids.remove(idx);
                self.regions[dst].ids.push(i);
            }
        }
        for z in &self.regions {
            let mut at = z.start;
            for &i in &z.ids {
                let block = &self.b[i];
                let end = at + block.bytes.len();
                if end > z.end {
                    return Err(BAD.into());
                }
                data[at..end].copy_from_slice(&block.bytes);
                data[end..end.next_multiple_of(16).min(z.end)].fill(0);
                let p = self.directory + (i - 1) * 16;
                put(data, p + 4, block.bytes.len() as u32);
                wide(data, p + 8, 0x50000000 | at as u64);
                at = end.next_multiple_of(16);
            }
            if at < z.end {
                data[at..z.end].fill(0);
            }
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
