use or_io::{codec::texture::load_png, gta6::ttpf::TexturePack};
use std::{
    fs::File,
    io::{Read, Seek, SeekFrom},
    path::Path,
};
type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;
type Pixel = [u8; 4];
pub(crate) mod glow;
fn chan(v: u16, k: u16) -> u8 {
    ((v as u32 * 255 + k as u32 / 2) / k as u32) as u8
}
fn quant(v: u8, k: u16) -> u16 {
    (v as u16 * k + 127) / 255
}
fn to565([r, g, b, _]: Pixel) -> u16 {
    (quant(r, 31) << 11) | (quant(g, 63) << 5) | quant(b, 31)
}
fn from565(v: u16) -> Pixel {
    [
        chan(v >> 11, 31),
        chan(v >> 5 & 63, 63),
        chan(v & 31, 31),
        255,
    ]
}
fn len(a: Pixel, b: Pixel) -> i32 {
    (0..3).map(|i| (a[i] as i32 - b[i] as i32).pow(2)).sum()
}
fn palette(a: u16, b: u16) -> [Pixel; 4] {
    let (a, b) = (from565(a), from565(b));
    let mix =
        |n: u16| std::array::from_fn(|i| ((a[i] as u16 * n + b[i] as u16 * (3 - n) + 1) / 3) as u8);
    [a, b, mix(2), mix(1)]
}
fn bc1(px: &[Pixel; 16], out: &mut Vec<u8>) {
    let mut best = (u64::MAX, 0u16, 0u16, 0u32);
    let mut colors = [0u16; 16];
    let mut n = 0;
    for &p in px {
        let c = to565(p);
        if !colors[..n].contains(&c) {
            colors[n] = c;
            n += 1;
        }
    }
    if n == 1 {
        best = (0, colors[0], colors[0], 0)
    }
    for j in 0..n {
        for k in 0..j {
            let (a, b) = (colors[j].max(colors[k]), colors[j].min(colors[k]));
            let pal = palette(a, b);
            let mut bits = 0;
            let mut err = 0;
            for (i, p) in px.iter().enumerate() {
                let (id, score) = pal
                    .iter()
                    .enumerate()
                    .map(|(id, &z)| (id, len(*p, z)))
                    .min_by_key(|r| r.1)
                    .unwrap();
                bits |= (id as u32) << (i * 2);
                err += score as u64 * (p[3] as u64 + 1);
                if err >= best.0 {
                    break;
                }
            }
            if err < best.0 {
                best = (err, a, b, bits)
            }
        }
    }
    out.extend(best.1.to_le_bytes());
    out.extend(best.2.to_le_bytes());
    out.extend(best.3.to_le_bytes())
}
// BC7 mode 6. 4-bit selectors measure coverage along the stock full-colour control vector.
// Endpoints are stored component-major with one shared low bit per endpoint.
const W: [i32; 16] = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
fn selectors(px: &[Pixel; 16]) -> [u8; 16] {
    let mut ix = [0u8; 16];
    for (i, c) in px.iter().enumerate() {
        let target = c[3] as i32 * 64;
        ix[i] = (0..16)
            .min_by_key(|&j| (W[j] * 255 - target).abs())
            .unwrap() as u8
    }
    ix
}
fn bc7(px: &[Pixel; 16], out: &mut Vec<u8>) {
    // On material 16, R=128 is the body, R=255 is the artwork. Values below
    // 128 bring in the shop's colour swatch. G stays neutral and B must stay
    // on the same material for translucent art and across filtered edges.
    mode6([[128, 128, 8, 254], [255, 129, 9, 255]], selectors(px), out)
}
fn mode6(mut endpoints: [Pixel; 2], mut ix: [u8; 16], out: &mut Vec<u8>) {
    if ix[0] > 7 {
        endpoints.swap(0, 1);
        ix.iter_mut().for_each(|i| *i = 15 - *i)
    }
    let mut word = 64u128;
    let mut cursor = 7;
    for c in 0..4 {
        for p in endpoints {
            word |= ((p[c] >> 1) as u128) << cursor;
            cursor += 7
        }
    }
    for p in endpoints {
        word |= ((p[3] & 1) as u128) << cursor;
        cursor += 1
    }
    for (i, &idx) in ix.iter().enumerate() {
        word |= (idx as u128) << cursor;
        cursor += if i == 0 { 3 } else { 4 }
    }
    assert_eq!(cursor, 128);
    out.extend(word.to_le_bytes())
}
fn bleed(src: &mut [Pixel], w: usize) {
    // Dilate RGB only around transparent pixels. Real opacity remains in the control map.
    let mut used: Vec<bool> = src.iter().map(|p| p[3] != 0).collect();
    let mut queue = Vec::new();
    for (i, p) in src.iter().enumerate() {
        if p[3] != 0 {
            queue.push(i)
        }
    }
    for _ in 0..7 {
        let mut next = Vec::new();
        for &i in &queue {
            for j in [i.wrapping_sub(w), i.wrapping_sub(1), i + 1, i + w] {
                if j >= src.len() || (i % w).abs_diff(j % w) > 1 || used[j] {
                    continue;
                }
                src[j] = [src[i][0], src[i][1], src[i][2], 0];
                used[j] = true;
                next.push(j)
            }
        }
        queue = next;
    }
}
fn shrink(src: &[Pixel], w: usize) -> Vec<Pixel> {
    let mut dst = Vec::with_capacity(w * w / 4);
    for j in (0..w).step_by(2) {
        for i in (0..w).step_by(2) {
            let a = j * w + i;
            let group = [src[a], src[a + 1], src[a + w], src[a + w + 1]];
            let mut s = [0u32; 4];
            for p in group {
                for k in 0..3 {
                    s[k] += p[k] as u32 * p[3] as u32
                }
                s[3] += p[3] as u32;
            }
            let mut px = [0; 4];
            if s[3] > 0 {
                for k in 0..3 {
                    px[k] = ((s[k] + s[3] / 2) / s[3]) as u8
                }
                px[3] = ((s[3] + 2) / 4) as u8;
            }
            dst.push(px)
        }
    }
    dst
}
fn mips(mut px: Vec<Pixel>, mut w: usize, count: usize, glow: Option<&[u8]>) -> [Vec<Vec<u8>>; 2] {
    let mut m = [Vec::new(), Vec::new()];
    let mut light = glow.map(std::borrow::Cow::Borrowed);
    for _ in 0..count {
        bleed(&mut px, w);
        let mut color = Vec::new();
        let mut coverage = Vec::new();
        for y in (0..w).step_by(4) {
            for x in (0..w).step_by(4) {
                let at = |i: usize| (y + i / 4).min(w - 1) * w + (x + i % 4).min(w - 1);
                let block: [Pixel; 16] = std::array::from_fn(|i| px[at(i)]);
                bc1(&block, &mut color);
                if let Some(mask) = light.as_deref() {
                    glow::block(&block, std::array::from_fn(|i| mask[at(i)]), &mut coverage);
                } else {
                    bc7(&block, &mut coverage);
                }
            }
        }
        m[0].push(coverage);
        m[1].push(color);
        if w > 1 {
            light = light.map(|mask| std::borrow::Cow::Owned(glow::lower(&mask, &px, w)));
            px = shrink(&px, w);
            w /= 2
        }
    }
    m
}
fn u32at(buf: &[u8], p: usize) -> u32 {
    u32::from_le_bytes(buf[p..p + 4].try_into().unwrap())
}
fn put(buf: &mut [u8], p: usize, v: u32) {
    buf[p..p + 4].copy_from_slice(&v.to_le_bytes())
}
fn row(head: &mut [u8], i: usize, off: u64, va: u64, kind: u8, pad: u16) {
    assert_eq!(off % 256, 0);
    assert_eq!(va % 4096, 0);
    assert!(off < 1 << 32 && va < 1 << 34 && pad < 4096);
    let page = (va / 4096) as u32;
    put(
        head,
        16 + i * 8,
        (off as u32 >> 8) | ((kind as u32) << 26) | (page << 30),
    );
    put(head, 20 + i * 8, (page >> 2) | ((pad as u32) << 20))
}

use super::{Work, vf};
const IDS: [usize; 2] = [589, 3302];
// BLAKE3 of the complete stock vehicle pack. Only the sparse fallback
// uses this fingerprint. Ordinary installations retain the normal checks.
const VEHICLE_PACK_HASH: &str = "4e6c4e46432e7f2aca63004cfaaed7615a7e23b7dbdc4c4226d31f8c3dcdc3f1";

fn open_vehicle_pack(path: &Path, digest: blake3::Hash) -> Result<(TexturePack, Option<File>)> {
    let pack = TexturePack::open(path)?;
    if pack.is_complete() {
        return Ok((pack, None));
    }

    let name = vf::TARGETS[2];
    let actual = pack.size_on_disk();
    if let Some(expected) = pack.rows.last().map(|r| r.offset)
        && actual != expected
    {
        return Err(if crate::russian() {
            format!("Неполный файл {name}. Размер {actual} байт, ожидается {expected}. Заверши установку или проверь файлы игры.")
        } else {
            format!("Incomplete file {name}. Found {actual} bytes, expected {expected}. Finish installing or verify the game files.")
        }.into());
    }

    // Keep writers and replacement out from verification through the last
    // read of the overlay source. Reopen the index under the same guard.
    let mut options = File::options();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.share_mode(1); // FILE_SHARE_READ
    }
    let guard = options.open(path)?;
    let mut pack = TexturePack::open(path)?;
    if pack.comet_verify_sparse(digest)? {
        return Ok((pack, Some(guard)));
    }
    Err(if crate::russian() {
        format!("Не удалось подтвердить содержимое {name} (SparseFile). Проверь файлы игры и версию пакета. Не снимай флаг SparseFile вручную.")
    } else {
        format!("Could not verify {name} (SparseFile). Check the game files and pack version. Do not clear the sparse flag manually.")
    }.into())
}

fn u64at(buf: &[u8], p: usize) -> u64 {
    u64::from_le_bytes(buf[p..p + 8].try_into().unwrap())
}
struct NewImage {
    key: u64,
    id: usize,
    parts: Vec<Vec<u8>>,
}
fn encode(dir: &Path, pack: &mut TexturePack, works: &[Work]) -> Result<Vec<NewImage>> {
    if pack.entries.get(IDS[0]).map(|e| e.key) != Some(0x1c6a37eb32dec9e9)
        || pack.entries.get(IDS[1]).map(|e| e.key) != Some(0x9f940b3bdbd45d07)
    {
        return Err(crate::tr("Другая версия комплекта текстур", "Unsupported texture pack version").into());
    }
    let levels = IDS.map(|i| pack.texture(i).unwrap().levels as usize);
    let mut assets = vec![];
    for (n, item) in works.iter().enumerate() {
        if crate::russian() {
            println!("Текстуры • {} из {}", n + 1, works.len());
        } else {
            println!("Textures • {} of {}", n + 1, works.len());
        }
        let image = load_png(dir.join("images").join(format!("{}.png", item.id)))?;
        if (image.width, image.height) != (2048, 2048) || image.data.len() != 2048 * 2048 * 4 {
            return Err(crate::tr("Ожидается атлас RGBA 2048 × 2048", "Expected a 2048 × 2048 RGBA atlas").into());
        }
        let px: Vec<Pixel> = image
            .data
            .chunks_exact(4)
            .map(|p| p.try_into().unwrap())
            .collect();
        // A verified, independent material can be the entire design.
        // Keep both body maps transparent so the original paint shows.
        if item.coatings.is_empty() && !px.iter().any(|c| c[3] > 8) {
            return Err(crate::tr("Рисунок не попал на кузов", "Artwork missed the body").into());
        }
        let chain = mips(px, 2048, *levels.iter().max().unwrap(), item.glow.as_deref());
        for (j, id) in IDS.into_iter().enumerate() {
            pack.replace_levels(id, &chain[j][..levels[j]])?;
            let parts = pack
                .comet_rows(id)
                .ok_or(crate::tr("Нет данных кодирования", "Missing encoding data"))?
                .iter()
                .map(|b| b.to_vec())
                .collect();
            assets.push(NewImage {
                key: item.keys[j],
                id,
                parts,
            })
        }
    }
    assets.sort_by_key(|a| a.key);
    Ok(assets)
}
fn shift_table(
    pack: &TexturePack,
    file: &Path,
    mut head: Vec<u8>,
    shift: usize,
) -> Result<Vec<u8>> {
    if shift == 0 {
        return Ok(head);
    }
    if shift > 1024 {
        return Err(crate::tr("Слишком много новых текстур", "Too many new textures").into());
    }
    // Free the exact aligned space needed for new row descriptors. Only the first
    // three streams can move. Compare every decompressed byte before accepting.
    let dir = pack.rows[0].offset as usize;
    let mut dst = vec![0; dir + shift];
    dst[..dir].copy_from_slice(&head[..dir]);
    dst.extend_from_slice(&head.split_off(dir));
    row(
        &mut dst,
        0,
        (dir + shift) as u64,
        0,
        pack.rows[0].kind,
        pack.rows[0].pad,
    );
    let mut input = File::open(file)?;
    for i in 1..=3 {
        let r = &pack.rows[i];
        let len = (pack.rows[i + 1].offset - r.offset) as usize;
        let mut original = vec![0; len];
        input.seek(SeekFrom::Start(r.offset))?;
        input.read_exact(&mut original)?;
        let size = match (shift, i) {
            (256 | 512, 1) | (512, 2) | (768, 1) => 256,
            (768 | 1024, 3) => 512,
            (1024, 1 | 2) => 256,
            _ => 0,
        };
        let mut pad = r.pad;
        if size > 0 {
            let mut decoded = vec![];
            flate2::read::ZlibDecoder::new(&original[..len - r.pad as usize])
                .read_to_end(&mut decoded)?;
            let mut compact = Vec::new();
            let opts = zopfli::Options {
                iteration_count: std::num::NonZeroU64::new(4).unwrap(),
                ..Default::default()
            };
            zopfli::compress(opts, zopfli::Format::Zlib, &decoded[..], &mut compact)?;
            let mut verify = vec![];
            flate2::read::ZlibDecoder::new(&compact[..]).read_to_end(&mut verify)?;
            if decoded != verify || compact.len().next_multiple_of(256) != len - size {
                return Err(crate::tr("Невозможно безопасно расширить каталог", "Cannot safely expand the texture index").into());
            }
            pad = (len - size - compact.len()) as u16;
            compact.resize(len - size, 0);
            original = compact;
        }
        let start = dst.len() as u64;
        row(&mut dst, i, start, r.virtual_address, r.kind, pad);
        dst.extend_from_slice(&original);
    }
    if dst.len() != pack.rows[4].offset as usize {
        return Err(crate::tr("Ошибка смещения каталога", "Invalid index offset").into());
    }
    Ok(dst)
}
fn append(
    pack: &TexturePack,
    file: &Path,
    images: &[NewImage],
    comet: Option<&vf::Layer>,
) -> Result<(Vec<u8>, Vec<u8>)> {
    let dir = pack.rows[0].offset as usize;
    let mut head = vec![0; pack.rows[1].offset as usize];
    File::open(file)?.read_exact(&mut head)?;
    let base = file.metadata()?.len();
    let mut payload = vec![];
    if let Some(layer) = comet {
        if layer.len() <= base || layer.len() - base > 32 << 20 {
            return Err(crate::tr("Неизвестный формат CometSamurai", "Unknown CometSamurai format").into());
        }
        payload.resize((layer.len() - base) as usize, 0);
        layer.apply(0, &mut head);
        layer.apply(base, &mut payload);
    }
    let n = u32at(&head, dir + 8) as usize;
    let mut i = u32at(&head, 4) as usize - 1;
    if n != pack.entries.len() + if comet.is_some() { 2 } else { 0 }
        || i + 1 != pack.rows.len() + if comet.is_some() { 8 } else { 0 }
    {
        return Err(crate::tr("Каталог текстур изменился", "Texture index changed").into());
    }
    let mut va = (u64at(&head, 16 + 8 * i) >> 30 & 0x3fffff) * 4096;
    if (u64at(&head, 16 + 8 * i) & 0x03ffffff) * 256 != base + payload.len() as u64 {
        return Err(crate::tr("Размер исходного пакета изменился", "Original pack size changed").into());
    }
    let k = images.len();
    let rows = i + 1 + images.iter().map(|a| a.parts.len()).sum::<usize>();
    let shift = (16 + 8 * rows).next_multiple_of(256) - dir;
    let end = dir + 16 + 32 * n + u32at(&head, dir + 12) as usize;
    let entries = dir + 16;
    let keytab = entries + 16 * n;
    let opaque = keytab + 8 * n;
    if end + 32 * k > head.len() || head[end..].iter().any(|v| *v != 0) {
        return Err(crate::tr("Каталог текстур заполнен", "Texture index is full").into());
    }
    let orig = head.clone();
    head[opaque + 24 * k..opaque + 24 * k + 8 * n].copy_from_slice(&orig[opaque..opaque + 8 * n]);
    head[opaque + 24 * k + 8 * n..opaque + 32 * k + 8 * n].fill(0);
    head[opaque + 32 * k + 8 * n..end + 32 * k].copy_from_slice(&orig[opaque + 8 * n..end]);
    head[keytab + 16 * k..opaque + 16 * k].copy_from_slice(&orig[keytab..opaque]);
    put(&mut head, dir + 8, (n + k) as u32);
    let mut prev = u64at(&orig, opaque - 8);
    head = shift_table(pack, file, head, shift)?;
    let mut last_pad = 0;
    for (j, a) in images.iter().enumerate() {
        if a.key <= prev {
            return Err(crate::tr("Конфликт имён текстур", "Texture name collision").into());
        }
        prev = a.key;
        let mut e = orig[entries + a.id * 16..entries + a.id * 16 + 16].to_vec();
        if va / 4096 >= 0x200000 {
            return Err(crate::tr("Слишком большой пакет", "Pack too large").into());
        }
        let flags = u32at(&e, 8) & !0x1fffff;
        put(&mut e, 8, flags | ((va / 4096) as u32));
        let p = keytab + shift + j * 16;
        head[p..p + 16].copy_from_slice(&e);
        let p = opaque + 16 * k + shift + j * 8;
        head[p..p + 8].copy_from_slice(&a.key.to_le_bytes());
        let span = pack.rows_of(a.id).ok_or(crate::tr("Нет исходного формата", "Original format missing"))?;
        if span.len() != a.parts.len() {
            return Err(crate::tr("Неполная цепочка текстур", "Incomplete texture chain").into());
        }
        for (src, body) in span.zip(&a.parts) {
            let pos = base + payload.len() as u64;
            payload.extend_from_slice(body);
            last_pad = ((256 - body.len() % 256) % 256) as u16;
            payload.resize(payload.len() + last_pad as usize, 0);
            row(&mut head, i, pos, va, pack.rows[src].kind, last_pad);
            i += 1;
            va += pack.rows[src + 1].virtual_address - pack.rows[src].virtual_address;
        }
    }
    row(&mut head, i, base + payload.len() as u64, va, 8, last_pad);
    put(&mut head, 4, (i + 1) as u32);
    put(&mut head, 8, va as u32);
    head[12] = (va >> 32) as u8;
    if i + 1 != rows {
        return Err(crate::tr("Ошибка конца каталога", "Invalid index end").into());
    }
    Ok((head, payload))
}
pub fn publish(game: &Path, out: &Path, works: &[Work], comet: Option<&Path>) -> Result<()> {
    let path = game.join(vf::TARGETS[2]);
    let (mut pack, _guard) = open_vehicle_pack(&path, blake3::Hash::from_hex(VEHICLE_PACK_HASH)?)?;
    let sam = comet.map(|p| vf::Layer::load(p, game, 2)).transpose()?;
    let images = encode(out, &mut pack, works)?;
    let (head, appendix) = append(&pack, &path, &images, sam.as_ref())?;
    let original = path.metadata()?.len();
    let expected = (blake3::hash(&head), blake3::hash(&appendix));
    let mut check = vec![0; head.len()];
    let layer = vf::build(out, game, 2, vec![(0, head), (original, appendix)])?;
    layer.apply(0, &mut check);
    if blake3::hash(&check) != expected.0 {
        return Err(crate::tr("Ошибка записи каталога", "Could not write index").into());
    }
    let n = u32at(&check, 4) as usize;
    let dir = (16 + 8 * n).next_multiple_of(256);
    let count = u32at(&check, dir + 8) as usize;
    let keys = dir + 16 + 16 * count;
    if count != pack.entries.len() + images.len() + if sam.is_some() { 2 } else { 0 } {
        return Err(crate::tr("Потеряны записи", "Missing records").into());
    }
    for (j, stock) in pack.entries.iter().enumerate() {
        if stock.key != u64at(&check, keys + 8 * j) {
            return Err(crate::tr("Изменена базовая текстура", "Base texture changed").into());
        }
    }
    let offset = |i: usize| (u64at(&check, 16 + 8 * i) & 0x03ffffff) << 8;
    if offset(0) != dir as u64
        || offset(n - 1) != layer.len()
        || (1..n).any(|j| offset(j) <= offset(j - 1))
    {
        return Err(crate::tr("Повреждён индекс текстур", "Damaged texture index").into());
    }
    let mut payload = vec![0; (layer.len() - original) as usize];
    layer.apply(original, &mut payload);
    if blake3::hash(&payload) != expected.1 {
        return Err(crate::tr("Текстуры не прошли проверку", "Texture verification failed").into());
    }
    let mut row_idx = n - 1 - images.iter().map(|a| a.parts.len()).sum::<usize>();
    for (j, a) in images.iter().enumerate() {
        if u64at(&check, keys + 8 * (count - images.len() + j)) != a.key {
            return Err(crate::tr("Неверный ключ", "Invalid texture key").into());
        }
        for encoded in &a.parts {
            let pad = u32at(&check, 20 + row_idx * 8) >> 20;
            let start = (offset(row_idx) - original) as usize;
            let end = (offset(row_idx + 1) - original - pad as u64) as usize;
            if payload.get(start..end) != Some(&encoded[..]) {
                return Err(crate::tr("Не совпадают данные текстуры", "Texture data mismatch").into());
            }
            row_idx += 1;
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use or_io::codec::texture::{GrcTextureFormat, decode_texture_data};

    #[cfg(windows)]
    #[test]
    fn sparse_pack_requires_the_complete_content() -> Result<()> {
        use std::{fs, io::Write, path::PathBuf, process::Command};

        struct Fixture(PathBuf);
        impl Drop for Fixture {
            fn drop(&mut self) {
                let _ = fs::remove_file(&self.0);
            }
        }

        // A small synthetic RDS5 directory, one stored body and its end row.
        let mut bytes = vec![0; 0x2100];
        bytes[..4].copy_from_slice(b"RDS5");
        put(&mut bytes, 4, 3);
        put(&mut bytes, 8, 0x2000);
        bytes[15] = 0x16;
        row(&mut bytes, 0, 0x100, 0, 0, 0);
        row(&mut bytes, 1, 0x1100, 0x1000, 0, 0);
        row(&mut bytes, 2, 0x2100, 0x2000, 0, 0);
        bytes[0x100..0x104].copy_from_slice(b"ETPF");
        put(&mut bytes, 0x104, 0x27a);
        bytes[0x1100..].fill(0xa5);
        let digest = blake3::hash(&bytes);
        let path = std::env::temp_dir().join(format!("vinyl-pack-{}.ttpf", std::process::id()));
        let mut file = File::create_new(&path)?;
        let _fixture = Fixture(path.clone());
        file.write_all(&bytes)?;
        drop(file);

        // Regular packs do not depend on the sparse reference fingerprint.
        assert!(
            open_vehicle_pack(&path, blake3::hash(b"other"))?
                .1
                .is_none()
        );
        let fsutil = PathBuf::from(std::env::var("SystemRoot")?).join("System32/fsutil.exe");
        assert!(
            Command::new(fsutil)
                .args(["sparse", "setflag"])
                .arg(&path)
                .status()?
                .success()
        );
        assert!(!TexturePack::open(&path)?.is_complete());
        {
            let (pack, guard) = open_vehicle_pack(&path, digest)?;
            assert!(pack.is_complete() && guard.is_some());
            assert!(File::options().write(true).open(&path).is_err());
        }
        assert!(!TexturePack::open(&path)?.is_complete());
        assert_eq!(fs::read(&path)?, bytes);

        // Equal logical length and a valid directory cannot prove the body.
        {
            let mut file = File::options().write(true).open(&path)?;
            file.seek(SeekFrom::Start(0x1100))?;
            file.write_all(&[0; 0x1000])?;
        }
        assert!(
            open_vehicle_pack(&path, digest)
                .unwrap_err()
                .to_string()
                .contains("SparseFile")
        );
        let short = &bytes[..0x1100];
        File::options()
            .write(true)
            .open(&path)?
            .set_len(short.len() as u64)?;
        let err = open_vehicle_pack(&path, blake3::hash(short))
            .unwrap_err()
            .to_string();
        assert!(err.contains("4352") && err.contains("8448"));
        Ok(())
    }

    // Decode using an independent reader. Both orders exercise the mode-6
    // anchor bit, which flips the endpoints for an opaque first pixel.
    #[test]
    fn coverage_blends_on_one_material() -> Result<()> {
        for reverse in [false, true] {
            for group in 0..16 {
                let pixels = std::array::from_fn(|i| {
                    let alpha = (group * 16 + i) as u8;
                    [0, 0, 0, if reverse { 255 - alpha } else { alpha }]
                });
                let mut bytes = vec![];
                bc7(&pixels, &mut bytes);
                let image = decode_texture_data(GrcTextureFormat::BC7, 4, 4, &bytes)?;
                for (p, t) in pixels.iter().zip(image.data.chunks_exact(4)) {
                    assert!((128..=129).contains(&t[1]));
                    assert!((8..=9).contains(&t[2]));
                    assert!(t[3] >= 254 && t[0] >= 128);
                    let value = 128 + (p[3] as u16 * 127 + 127) / 255;
                    assert!(t[0].abs_diff(value as u8) <= 6);
                    if matches!(p[3], 0 | 255) {
                        assert_eq!(t[0], value as u8);
                    }
                }
            }
        }
        Ok(())
    }

    #[test]
    fn transparent_pixels_affect_coverage_but_not_ink_colour() {
        let mut pixels = [[232, 3, 29, 0]; 4];
        pixels[1] = [9, 170, 47, 255];
        assert_eq!(shrink(&pixels, 2), vec![[9, 170, 47, 64]]);
    }
}
