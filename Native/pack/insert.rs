//! Append livery and style records without changing the existing product.
use super::{GLOBAL, Preset, Res, SIZES, Schema, VICE_VINYL, Work, hex, put, u32at, u64at, wide};
use std::collections::{BTreeMap, HashMap};
mod pool;
use pool::{Pool, desc};

const BAD: &str = "Unsupported livery template";
fn key(w: &Work, field: &str) -> Res<u32> {
    Ok(hex(&w.slot[field])? as u32)
}

fn vehicle(entry: u32, body: &mut [u8], s: &Schema, works: &[&Work]) -> Res<()> {
    let mut pool = Pool::read(body)?;
    let mut bookings = BTreeMap::<usize, Vec<u8>>::new();
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let p = *s.cars.get(&key(w, "spec")?).ok_or(BAD)? + 40;
        if s.mods.contains_key(&c.mid) || s.features.contains_key(&c.feature) {
            return Err("Duplicate vehicle record".into());
        }
        bookings
            .entry(p)
            .or_default()
            .extend_from_slice(&c.mid.to_le_bytes());
    }
    if entry == GLOBAL {
        pool.share(&[(0x6442e507, 8)], HashMap::new())?;
        for (&p, ids) in &bookings {
            let mut list = body[s.span(body, p, 4)?].to_vec();
            list.extend_from_slice(ids);
            pool.set_list(p, &list)?;
        }
    } else {
        let mut extra = HashMap::new();
        for (&p, ids) in &bookings {
            extra.insert(pool.site(p)?, ids.clone());
        }
        pool.share(&[(0x6442e507, 8), (0x4a, 4)], extra)?;
    }
    let mut added = vec![];
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let mp = *s.mods.get(&c.source_mid).ok_or(BAD)?;
        let fp = *s.features.get(&key(w, "feature")?).ok_or(BAD)?;
        let mut m = pool.record(mp, 72)?;
        let mut f = pool.record(fp, 40)?;
        if u32at(&m, 32) != 0 || u32at(&m, 48) as u64 != w.slot["count"].as_u64().ok_or(BAD)? {
            return Err(BAD.into());
        }
        // Secondary accessories from the stock template are intentionally
        // omitted. This product installs only the new custom paint layer.
        put(&mut m, 8, c.mid);
        put(&mut m, 16, c.item);
        wide(&mut m, 64, VICE_VINYL);
        desc(&mut m, 48, 1, pool.append(0x4a, &c.feature.to_le_bytes())?);
        put(&mut f, 8, c.feature);
        put(&mut f, 16, c.style);
        added.push(pool.append(0x44cc9d8c, &f)?);
        added.push(pool.append(0x0caef606, &m)?);
    }
    pool.register(&added)?;
    pool.write(body)?;
    let new = Schema::read(body)?;
    if new.mods.len() != s.mods.len() + works.len()
        || new.features.len() != s.features.len() + works.len()
    {
        return Err(BAD.into());
    }
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let spec = *new.cars.get(&key(w, "spec")?).ok_or(BAD)?;
        let m = *new.mods.get(&c.mid).ok_or(BAD)?;
        let f = *new.features.get(&c.feature).ok_or(BAD)?;
        let ids = new
            .span(body, spec + 40, 4)?
            .step_by(4)
            .map(|p| u32at(body, p))
            .collect::<Vec<_>>();
        if !ids.contains(&c.source_mid)
            || ids.iter().filter(|&&id| id == c.mid).count() != 1
            || u32at(body, m + 16) != c.item
            || u32at(body, m + 12) != super::MENU
            || u64at(body, m + 64) != VICE_VINYL
            || body[new.span(body, m + 48, 4)?] != c.feature.to_le_bytes()
            || u32at(body, f + 16) != c.style
            || u32at(body, *new.mods.get(&c.source_mid).ok_or(BAD)? + 16) != c.source
        {
            return Err("Broken new vehicle reference".into());
        }
    }
    Ok(())
}

fn styles(body: &mut [u8], s: &Schema, works: &[&Work], preset: &Preset) -> Res<()> {
    let mut pool = Pool::read(body)?;
    let types = [0xfe88b23d, 0x825d57ab, 0x825d57ab, 0x825d57ab, 0x21, 0x4a];
    let mut leaves = vec![(types[0], 24), (types[1], 20), (types[4], 4), (types[5], 4)];
    let mut head = preset.head.clone();
    let mut present = [false; 6];
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let pos = *s.style.get(&key(w, "style")?).ok_or(BAD)?;
        if s.body != Some(hex(&w.car["body"])?) || s.style.contains_key(&c.style) {
            return Err(BAD.into());
        }
        for (k, size) in SIZES.iter().enumerate() {
            let span = s.span(body, pos + 56 + k * 16, *size)?;
            if span.is_empty() && k >= 4 {
                continue;
            }
            if span.len() != preset.tables[k].len() {
                return Err(BAD.into());
            }
            present[k] = true;
        }
    }
    leaves.retain(|(tag, _)| {
        types
            .iter()
            .enumerate()
            .any(|(i, t)| *tag == *t && present[i])
    });
    pool.share(&leaves, HashMap::new())?;
    for (i, &tag) in types.iter().enumerate() {
        let at = 56 + i * 16;
        if present[i] {
            desc(&mut head, at, 32, pool.append(tag, &preset.tables[i])?);
        } else {
            head[at..at + 16].fill(0);
        }
    }
    let mut added = vec![];
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        put(&mut head, 8, c.style);
        wide(&mut head, 24, w.keys[0]);
        wide(&mut head, 32, w.keys[1]);
        added.push(pool.append(0xb07176ab, &head)?);
    }
    pool.register(&added)?;
    pool.write(body)?;
    let new = Schema::read(body)?;
    if new.style.len() != s.style.len() + works.len() {
        return Err(BAD.into());
    }
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let q = *new.style.get(&c.style).ok_or(BAD)?;
        if !new.style.contains_key(&key(w, "style")?)
            || u64at(body, q + 24) != w.keys[0]
            || u64at(body, q + 32) != w.keys[1]
        {
            return Err("Invalid style reference".into());
        }
        for (i, size) in SIZES.iter().enumerate() {
            if present[i] && body[new.span(body, q + 56 + i * 16, *size)?] != preset.tables[i] {
                return Err("Invalid colour map".into());
            }
        }
    }
    Ok(())
}

pub(super) fn apply(
    entry: u32,
    body: &mut [u8],
    s: &Schema,
    all: &[Work],
    materials: &[Preset; 2],
) -> Res<()> {
    let active = |w: &&Work| w.card.is_some();
    let row = |w: &Work, k: &str| w.car[k].as_u64() == Some(entry as u64);
    let cars = all
        .iter()
        .filter(active)
        .filter(|w| entry == GLOBAL || row(w, "specEntry"))
        .collect::<Vec<_>>();
    let paints = all
        .iter()
        .filter(active)
        .filter(|w| row(w, "stylesEntry"))
        .collect::<Vec<_>>();
    // Check independent templates first, so a compatibility edit in this
    // generation can subsequently reuse the same base record.
    for &w in &cars {
        s.product(body, w, false)?;
    }
    for w in all.iter().filter(|w| w.card.is_none()) {
        if entry == GLOBAL || row(w, "specEntry") {
            s.product(body, w, true)?;
        }
        if row(w, "stylesEntry") {
            materials[w.primary as usize].apply(s, body, w)?;
        }
    }
    if !cars.is_empty() {
        vehicle(entry, body, s, &cars)?;
    }
    if !paints.is_empty() {
        styles(body, s, &paints, &materials[0])?;
    }
    Ok(())
}

// The category order is duplicated in the base definitions and two
// packaged indexes. Preserve all stock rows and append the new product IDs.
pub(super) fn categories(body: &mut [u8], works: &[Work], base_game: bool) -> Res<()> {
    let sites = |bytes: &[u8]| -> Res<BTreeMap<u32, (usize, Vec<u8>)>> {
        let mut map = BTreeMap::new();
        let data = super::gta6::read_model(bytes, &[])?.data_blocks;
        for block in data.iter().filter(|b| b.data_type == 0x3148b4b0) {
            if block.data.len() % 32 != 0 {
                return Err(BAD.into());
            }
            let start = block.data_addr as usize & 0x0fff_ffff;
            for j in (0..block.data.len()).step_by(32) {
                let p = start + j + 16;
                let id = u32at(bytes, p - 8);
                let n = u32at(bytes, p) as usize;
                if n == 0 {
                    continue;
                }
                let (index, off) = pool::split(u64at(bytes, p + 8));
                let b = data.get(index.wrapping_sub(1)).ok_or(BAD)?;
                if b.data_type != 0x4a {
                    return Err(BAD.into());
                }
                let v = b.data.get(off..off + n * 4).ok_or(BAD)?.to_vec();
                if map.insert(id, (p, v)).is_some() {
                    return Err(BAD.into());
                }
            }
        }
        Ok(map)
    };
    let mut before = sites(body)?;
    let mut blocks = Pool::read(body)?;
    let mut add = HashMap::<_, Vec<u8>>::new();
    for w in works {
        let Some(c) = &w.card else { continue };
        let (p, v) = before.get_mut(&key(w, "category")?).ok_or(BAD)?;
        let contains = |key| v.chunks_exact(4).any(|x| u32at(x, 0) == key);
        // Pre-update lists may lack later vehicles but use the same groups.
        if (!base_game && !contains(c.source_mid)) || contains(c.mid) {
            return Err("Category mismatch".into());
        }
        add.entry(blocks.site(*p)?)
            .or_default()
            .extend_from_slice(&c.mid.to_le_bytes());
        v.extend_from_slice(&c.mid.to_le_bytes());
    }
    blocks.share(&[(0x4a, 4)], add)?;
    blocks.write(body)?;
    let after = sites(body)?;
    if before.len() != after.len()
        || before
            .iter()
            .any(|(key, (_, v))| after.get(key).is_none_or(|(_, w)| w != v))
    {
        return Err("Category list mismatch".into());
    }
    Ok(())
}

/// Optional offline test for contributors with a matching installation.
/// Reads each vehicle once. No game, launcher or driver is started.
#[cfg(test)]
#[test]
#[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
fn catalogue_roundtrip() -> Res<()> {
    use super::{BASE, File, Gta6Mount, GtaViKeys, TEMPLATE, open_at, read_row_by_chunks};
    use serde_json::{Value, json};
    let game = std::path::PathBuf::from(
        std::env::var_os("VINYL_CATALOG_GAME").ok_or("Missing game path")?,
    );
    let mut file = File::open(game.join("packs.rpf"))?;
    let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
        .ok_or("Missing compatible game")?;
    let mount = Gta6Mount {
        base: BASE,
        archive: open_at(&mut file, BASE, &keys)?,
    };
    let mut read =
        |entry| -> Res<Vec<u8>> { Ok(read_row_by_chunks(&mount, &mut file, &keys, entry)?) };
    let mut verify = File::open(game.join("packs.rpf"))?;
    let sample = read(TEMPLATE)?;
    let materials = [Preset::new(&sample, false)?, Preset::new(&sample, true)?];
    let catalogue: Vec<Value> = serde_json::from_slice(include_bytes!("../vehicles.json"))?;
    let mut errors = vec![];
    for (number, car) in catalogue.iter().enumerate() {
        if number % 20 == 0 {
            eprintln!("Verifying vehicle tables {number} / {}", catalogue.len());
        }
        let slot = &car["slots"][0];
        let id = "00000000000000000000000000000001";
        let mock = json!({"name":"Example","id":id,"code":car["code"],"token":0});
        let mut card = crate::card::Card::from_work(&mock, slot)?.unwrap();
        card.item = 0xaabbccdd;
        let works = [Work {
            id,
            car,
            slot,
            keys: [0xfff6000011111111, 0xfff6000011111113],
            primary: false,
            card: Some(card),
        }];
        for field in ["specEntry", "stylesEntry"] {
            let entry = car[field].as_u64().unwrap() as u32;
            let mut body = read(entry)?;
            let t = Schema::read(&body)?;
            if let Err(e) = apply(entry, &mut body, &t, &works, &materials) {
                errors.push(format!("{} • {} • {e}", car["code"], field));
                continue;
            }
            if std::env::var_os("VINYL_CHECK_SIZE").is_some() {
                let patch = super::BodyPatch {
                    base: BASE,
                    entry,
                    body,
                };
                if let Err(e) =
                    super::plan_patch_with(&mut verify, &keys, &patch, 32 << 20, &mut |_, _| true)
                {
                    errors.push(format!("{} • {field} • {e}", car["code"]));
                }
            }
        }
    }
    for msg in &errors {
        eprintln!("{msg}");
    }
    assert!(
        errors.is_empty(),
        "{} failed entries for {} models",
        errors.len(),
        catalogue.len()
    );
    Ok(())
}
