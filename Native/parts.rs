// Reuse compressed chunks of the vehicle, category and inventory tables.
// Each independently verified raw DEFLATE segment ends on a byte boundary.
// The published file still uses the stock size, checksum and read-back checks.
use std::{
    io::{Read, Write},
    path::Path,
    sync::atomic::{AtomicUsize, Ordering},
};
const SIZE: usize = 1024 * 1024;
fn segment(source: &[u8], cache: &Path) -> Option<Vec<u8>> {
    let key = blake3::hash(source).to_hex();
    let path = cache.join(format!("{key}.v1"));
    if path.symlink_metadata().is_ok_and(|m|!m.file_type().is_file() || m.len()>2*SIZE as u64) {return None;}
    if let Ok(data) = std::fs::read(&path) {
        if data.len() > 32 && data.len() < SIZE * 2 {
            let (bytes, record) = data.split_at(data.len() - 32);
            if blake3::hash(bytes).as_bytes() == record {
                if let Ok(f)=std::fs::File::options().write(true).open(&path) {
                    let _=f.set_modified(std::time::SystemTime::now());
                }
                return Some(bytes.to_owned());
            }
        }
    }
    let opts = zopfli::Options {
        iteration_count: std::num::NonZeroU64::new(7)?,
        iterations_without_improvement: std::num::NonZeroU64::new(3)?,
        ..Default::default()
    };
    let mut z = zopfli::DeflateEncoder::new(opts, zopfli::BlockType::Dynamic, vec![]);
    for chunk in source.chunks(64 * 1024) {
        z.write_all(chunk).ok()?
    }
    // An explicit empty write commits the previous chunk as nonfinal. The
    // encoder terminates with one empty fixed block, only its first two bits set.
    if z.write(&[]).ok()? != 0 {
        return None;
    }
    let mut data = z.finish().ok()?;
    let k = data.iter().rposition(|&b| b != 0)?;
    let pos = k * 8 + 7 - data[k].leading_zeros() as usize;
    let bit = pos.checked_sub(1)?;
    if data.len() != (bit + 10).div_ceil(8) || data[bit / 8] & (1 << (bit % 8)) == 0 {
        return None;
    }
    data[bit / 8] &= (1u8 << (bit % 8)) - 1;
    data[bit / 8 + 1..].fill(0);
    data.truncate((bit + 3).div_ceil(8));
    data.extend_from_slice(&[0, 0, 255, 255]);
    let mut closed = data.clone();
    closed.extend_from_slice(&[3, 0]);
    let mut result = Vec::new();
    flate2::read::DeflateDecoder::new(&closed[..])
        .read_to_end(&mut result)
        .ok()?;
    if result != source {
        return None;
    }
    let mut entry = data.clone();
    entry.extend_from_slice(blake3::hash(&data).as_bytes());
    if let Ok(mut f)=std::fs::File::options().write(true).create_new(true).open(path) {
        let _=f.write_all(&entry);
    }
    Some(data)
}
pub(super) fn cached_stream(content: &[u8], framed: bool) -> Option<Vec<u8>> {
    let root = std::env::current_exe()
        .ok()?
        .parent()?
        .join("Cache")
        .join("shop-v2");
    std::fs::create_dir_all(&root).ok()?;
    let parts = content.chunks(SIZE).collect::<Vec<_>>();
    let mut out = vec![None; parts.len()];
    let total = AtomicUsize::new(0);
    let workers = std::thread::available_parallelism()
        .ok()?
        .get()
        .saturating_sub(2)
        .clamp(1, 8);
    let jobs = parts.len().div_ceil(workers);
    std::thread::scope(|s| {
        for (dst, src) in out.chunks_mut(jobs).zip(parts.chunks(jobs)) {
            let root = &root;
            let total = &total;
            let count = parts.len();
            s.spawn(move || {
                for (slot, source) in dst.iter_mut().zip(src) {
                    *slot = segment(source, root);
                    let n = total.fetch_add(1, Ordering::Relaxed) + 1;
                    if n % 8 == 0 || n == count {
                        if std::env::var("VINYL_LANGUAGE").as_deref() == Ok("ru") {
                            println!("Подготовка каталога • {n} / {count}")
                        } else {
                            println!("Preparing catalogue • {n} / {count}")
                        }
                    }
                }
            });
        }
    });
    let mut data = Vec::new();
    if framed {
        data.extend_from_slice(&[0x78, 0xda])
    }
    for block in out {
        data.extend(block?)
    }
    data.extend_from_slice(&[3, 0]);
    if framed {
        let (mut a, mut b) = (1u32, 0u32);
        for chunk in content.chunks(5552) {
            for &x in chunk {
                a += x as u32;
                b += a;
            }
            a %= 65521;
            b %= 65521;
        }
        data.extend_from_slice(&((b << 16) | a).to_be_bytes());
    }
    // The cache can be discarded or damaged without affecting the layer.
    let mut check = Vec::with_capacity(content.len());
    if framed {
        flate2::read::ZlibDecoder::new(&data[..])
            .take(content.len() as u64 + 1)
            .read_to_end(&mut check)
            .ok()?;
    } else {
        flate2::read::DeflateDecoder::new(&data[..])
            .take(content.len() as u64 + 1)
            .read_to_end(&mut check)
            .ok()?;
    }
    if check != content {
        return None;
    }
    // Only touch cache entries generated by this version. Keep room for two catalogue generations.
    if let Ok(list) = std::fs::read_dir(&root) {
        let mut cached = list
            .filter_map(|v| v.ok())
            .filter_map(|v| {
                let name = v.file_name();
                let name = name.to_str()?;
                if name.len() != 67
                    || !name.ends_with(".v1")
                    || !name.as_bytes()[..64].iter().all(|c| c.is_ascii_hexdigit())
                    || !v.file_type().ok()?.is_file()
                {
                    return None;
                }
                let m = v.metadata().ok()?;
                Some((m.modified().ok()?, v.path(), m.len()))
            })
            .collect::<Vec<_>>();
        cached.sort_by_key(|v| std::cmp::Reverse(v.0));
        let mut sum = 0;
        for (_, p, len) in cached {
            sum += len;
            if sum > 96 * 1024 * 1024 {
                let _ = std::fs::remove_file(p);
            }
        }
    }
    Some(data)
}
