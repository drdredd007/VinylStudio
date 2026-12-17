//! Immutable read-only overlay. One file per target and no paths supplied by the binary format.
use std::fs::File;
use std::io::{self, Read, Seek, SeekFrom};
use std::path::Path;
pub const TARGETS: [&str; 5] = [
    "packs.rpf",
    "levels.rpf",
    "data/ttdb/vehicles/ttdb_vehicles_loose_1_1.ttpf",
    "pack/story000/story000.rpf",
    "data.rpf",
];
pub const FRAGMENTS: [&str; 5] = ["shop.smr", "wing.smr", "paint.smr", "story.smr", "text.smr"];
const LIMIT: usize = 160 * 1024 * 1024;
const MAGIC: &[u8; 8] = b"COMETv1\0";
fn bad(s: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, s)
}
fn bytes(file: &mut File, offset: u64, len: usize) -> io::Result<Vec<u8>> {
    let mut buf = vec![0; len];
    file.seek(SeekFrom::Start(offset))?;
    file.read_exact(&mut buf)?;
    Ok(buf)
}
#[derive(Debug)]
struct Span {
    at: u64,
    body: Vec<u8>,
}
#[derive(Debug)]
pub struct Layer {
    original: u64,
    virtual_len: u64,
    spans: Vec<Span>,
}
impl Layer {
    pub fn load(root: &Path, game: &Path, kind: usize) -> io::Result<Self> {
        let mut patch = File::open(root.join(FRAGMENTS[kind]))?;
        let size = usize::try_from(patch.metadata()?.len()).map_err(|_| bad("Bad size"))?;
        if !(88..=LIMIT).contains(&size) {
            return Err(bad("Invalid layer size"));
        }
        let data = bytes(&mut patch, 0, size)?;
        let (body, digest) = data.split_at(size - 32);
        if blake3::hash(body).as_bytes() != digest {
            return Err(bad("Corrupt layer"));
        }
        let mut buf = body;
        fn take<const N: usize>(buf: &mut &[u8]) -> io::Result<[u8; N]> {
            let mut v = [0; N];
            buf.read_exact(&mut v)?;
            Ok(v)
        }
        if &take::<8>(&mut buf)? != MAGIC || u32::from_le_bytes(take(&mut buf)?) != kind as u32 {
            return Err(bad("Wrong target"));
        }
        let count = u32::from_le_bytes(take(&mut buf)?);
        if !(1..=2048).contains(&count) {
            return Err(bad("Invalid range count"));
        }
        let original = u64::from_le_bytes(take(&mut buf)?);
        let mut file = File::open(game.join(TARGETS[kind]))?;
        if original != file.metadata()?.len()
            || original < 65536
            || blake3::hash(&bytes(&mut file, 0, 65536)?).as_bytes() != &take::<32>(&mut buf)?
        {
            return Err(bad("Different game version"));
        }
        let mut last = 0;
        let mut spans = Vec::new();
        for _ in 0..count {
            let at = u64::from_le_bytes(take(&mut buf)?);
            let length = u32::from_le_bytes(take(&mut buf)?) as usize;
            let pre = take::<32>(&mut buf)?;
            let end = at
                .checked_add(length as u64)
                .ok_or_else(|| bad("Range overflow"))?;
            if length == 0
                || length > buf.len()
                || at < last
                || at > original.max(last)
                || (kind != 2 && end > original)
            {
                return Err(bad("Invalid range"));
            }
            let old = bytes(
                &mut file,
                at,
                original.saturating_sub(at).min(length as u64) as usize,
            )?;
            if blake3::hash(&old).as_bytes() != &pre {
                return Err(bad("Resource changed"));
            }
            spans.push(Span {
                at,
                body: buf[..length].to_owned(),
            });
            buf = &buf[length..];
            last = end
        }
        if !buf.is_empty() {
            return Err(bad("Unexpected layer padding"));
        }
        Ok(Self {
            original,
            virtual_len: last.max(original),
            spans,
        })
    }
    #[allow(dead_code)]
    pub fn original(&self) -> u64 {
        self.original
    }
    pub fn len(&self) -> u64 {
        self.virtual_len
    }
    #[allow(dead_code)]
    pub fn test_spans(&self) -> Vec<(u64, usize)> {
        self.spans.iter().map(|s| (s.at, s.body.len())).collect()
    }
    #[allow(dead_code)]
    pub fn overlaps(&self, offset: u64, len: usize) -> bool {
        if len == 0 {
            return false;
        }
        let end = offset.saturating_add(len as u64);
        let next = self
            .spans
            .partition_point(|s| s.at + s.body.len() as u64 <= offset);
        self.spans.get(next).is_some_and(|s| s.at < end)
    }
    pub fn apply(&self, offset: u64, out: &mut [u8]) -> bool {
        let end = offset.saturating_add(out.len() as u64);
        let i = self
            .spans
            .partition_point(|s| s.at + s.body.len() as u64 <= offset);
        let mut changed = false;
        for s in &self.spans[i..] {
            if s.at >= end {
                break;
            }
            let start = offset.max(s.at);
            let n = (end.min(s.at + s.body.len() as u64) - start) as usize;
            let a = (start - offset) as usize;
            let b = (start - s.at) as usize;
            out[a..a + n].copy_from_slice(&s.body[b..b + n]);
            changed |= n != 0
        }
        changed
    }
}
#[allow(dead_code)]
pub fn build(
    root: &Path,
    game: &Path,
    kind: usize,
    mut ranges: Vec<(u64, Vec<u8>)>,
) -> io::Result<Layer> {
    let mut f = File::open(game.join(TARGETS[kind]))?;
    let len = f.metadata()?.len();
    let mut b = MAGIC.to_vec();
    b.extend((kind as u32).to_le_bytes());
    b.extend((ranges.len() as u32).to_le_bytes());
    b.extend(len.to_le_bytes());
    b.extend(blake3::hash(&bytes(&mut f, 0, 65536)?).as_bytes());
    ranges.sort_by_key(|s| s.0);
    for (pos, v) in ranges {
        let before = bytes(
            &mut f,
            pos,
            len.saturating_sub(pos).min(v.len() as u64) as usize,
        )?;
        b.extend(pos.to_le_bytes());
        b.extend((v.len() as u32).to_le_bytes());
        b.extend(blake3::hash(&before).as_bytes());
        b.extend(v)
    }
    b.extend_from_slice(blake3::hash(&b).as_bytes());
    std::fs::create_dir_all(root)?;
    std::fs::write(root.join(FRAGMENTS[kind]), b)?;
    Layer::load(root, game, kind)
}
