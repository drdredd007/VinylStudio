//! Append livery and style records without changing the existing product.
use super::{
    GLOBAL, Preset, Res, SIZES, Schema, Work, hex, put, u32at, u64at, wide, workshop_mask,
};
use std::collections::{BTreeMap, HashMap};
mod diffuse;
mod pool;
mod part_colour;
pub(super) use diffuse::{DIFFUSE, DONOR, Source};
use pool::{ListInsert, Pool, desc};

#[derive(Clone, Copy)]
pub(super) enum Placement {
    First,
    Tight,
}

const BAD: &str = "Unsupported livery template";
fn key(w: &Work, field: &str) -> Res<u32> {
    Ok(hex(&w.slot[field])? as u32)
}

// Shared stripe designs use the same shop bit on every car. A card based
// on one should have exactly the same sale conditions as its siblings.
fn card_shops(mask: u64) -> u64 {
    if mask == 0x800 {
        mask
    } else {
        workshop_mask(mask)
    }
}

fn vehicle(
    entry: u32,
    body: &mut [u8],
    s: &Schema,
    works: &[&Work],
    donor: &Source,
    placement: Placement,
) -> Res<()> {
    let mut pool = Pool::read(body)?;
    let mut bookings = BTreeMap::<usize, ListInsert>::new();
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let p = *s.cars.get(&key(w, "spec")?).ok_or(BAD)? + 40;
        if c.feature == c.diffuse_feature
            || s.mods.contains_key(&c.mid)
            || [c.feature, c.diffuse_feature]
                .iter()
                .any(|id| s.features.contains_key(id) || s.diffuse_features.contains_key(id))
        {
            return Err("Duplicate vehicle record".into());
        }
        let mut positions = s
            .span(body, p, 4)?
            .step_by(4)
            .filter(|&i| u32at(body, i) == c.source_mid);
        let at = positions.next().ok_or(BAD)? + 4 - s.span(body, p, 4)?.start;
        let booking = bookings
            .entry(p)
            .or_insert_with(|| ListInsert { at, data: vec![] });
        if positions.next().is_some() || at != booking.at {
            return Err("Ambiguous livery template".into());
        }
        booking.data.extend_from_slice(&c.mid.to_le_bytes());
    }
    let mut expected = BTreeMap::new();
    for (&p, ids) in &bookings {
        let original = &body[s.span(body, p, 4)?];
        expected.insert(
            p,
            [&original[..ids.at], &ids.data, &original[ids.at..]].concat(),
        );
    }
    if entry == GLOBAL {
        pool.share(&[(0x6442e507, 8)], HashMap::new())?;
        for (p, ids) in bookings {
            let mut list = body[s.span(body, p, 4)?].to_vec();
            ids.apply(&mut list, 4)?;
            pool.set_list(p, &list)?;
        }
    } else {
        let mut extra = HashMap::new();
        for (p, ids) in bookings {
            extra.insert(pool.site(p)?, ids);
        }
        // Share identical immutable lists from leaves to parents. The next
        // pass sees the canonical child descriptors written by the previous
        // one. Each pass checks the old partition and every resulting slice.
        pool.share(&[(0x6442e507, 8), (0x4a, 4), (0x11, 1)], extra)?;
        pool.share(&[(0xb4e27fcc, 16), (0x5c, 16)], HashMap::new())?;
        pool.share(&[(0x3aace08d, 64)], HashMap::new())?;
        pool.share_lookup_tables()?;
    }
    pool.prepare_source(body, donor)?;
    let targets = part_colour::mark_targets(body, s, &mut pool, works)?;
    let source_anchor = donor.anchor(s);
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
        // The extra colour features never buy, install or replace equipment.
        put(&mut m, 8, c.mid);
        put(&mut m, 16, c.item);
        let shops = card_shops(u64at(&m, 64));
        wide(&mut m, 64, shops);
        let links = part_colour::links(w)?;
        desc(&mut m, 48, links.len()/4, pool.append(0x4a, &links)?);
        put(&mut f, 8, c.feature);
        put(&mut f, 16, c.style);
        let d = donor.record(c.diffuse_feature, c.feature);
        added.push((fp, pool.append(0x44cc9d8c, &f)?));
        added.push((source_anchor.unwrap_or(fp), pool.append(DIFFUSE, &d)?));
        added.push((mp, pool.append(0x0caef606, &m)?));
    }
    pool.register_after(&added)?;
    pool.write(body, placement)?;
    let new = Schema::read(body)?;
    donor.check(body)?;
    part_colour::verify_targets(body, &new, &targets)?;
    if new.mods.len() != s.mods.len() + works.len()
        || new.features.len() != s.features.len() + works.len()
        || new.diffuse_features.len() != s.diffuse_features.len() + works.len()
    {
        return Err(BAD.into());
    }
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        // Check the original offering again, including its stock feature,
        // sale conditions and vehicle membership, after all relocations.
        new.product(body, w, false)?;
        let spec_id = key(w, "spec")?;
        let spec = *new.cars.get(&spec_id).ok_or(BAD)?;
        let m = *new.mods.get(&c.mid).ok_or(BAD)?;
        let f = *new.features.get(&c.feature).ok_or(BAD)?;
        let d = *new.diffuse_features.get(&c.diffuse_feature).ok_or(BAD)?;
        let ids = &body[new.span(body, spec + 40, 4)?];
        let links = part_colour::links(w)?;
        if ids != expected[&(s.cars[&spec_id] + 40)]
            || ids.chunks_exact(4).filter(|v| u32at(v, 0) == c.mid).count() != 1
            || u32at(body, m + 16) != c.item
            || u32at(body, m + 12) != super::MENU
            || u32at(body, m + 24) != key(w, "category")?
            || u32at(body, m + 52) as usize != links.len()/4
            || u64at(body, m + 64) != card_shops(w.slot["mask"].as_u64().ok_or(BAD)?)
            || body[new.span(body, m + 48, 4)?] != links
            || body[d..d + 48] != donor.record(c.diffuse_feature, c.feature)
            || u32at(body, f + 28) != 1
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
    let mut present = [false; 6];
    let mut needed = [false; 2];
    for &w in works {
        needed[w.glow.is_some() as usize] = true;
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
            .any(|(i, t)| *tag == *t && (present[i] || (i == 5 && needed[1])))
    });
    pool.share(&leaves, HashMap::new())?;
    // Keep stock records and non-emissive siblings untouched. At most two
    // sets of descriptors per car, sharing all identical material arrays.
    let mut variants = [None, None];
    let mut shared = [None; 6];
    for (variant, required) in needed.into_iter().enumerate() {
        if !required {
            continue;
        }
        let lit = variant == 1;
        let mut head = preset.head.clone();
        let mut tables = preset.tables.clone();
        if lit {
            // Material 16 is the daytime ink. Entries 17..21 inherit it
            // and differ only in emissive intensity.
            for (j, gain) in crate::texture::glow::GAIN.into_iter().enumerate().skip(1) {
                let slot = 16 + j;
                tables[1].copy_within(320..340, slot * 20);
                put(&mut tables[5], slot * 4, (gain * 157.88472).to_bits());
            }
            put(&mut head, 156, 0x003f_0000);
            put(&mut head, 160, 0x003f_0000);
            put(&mut head, 188, 0x003e_0000);
        }
        for (i, &tag) in types.iter().enumerate() {
            let at = 56 + i * 16;
            if !present[i] && !(lit && i == 5) {
                head[at..at + 16].fill(0);
                tables[i].clear();
                continue;
            }
            let address = if lit && matches!(i, 1 | 5) {
                pool.append(tag, &tables[i])?
            } else if let Some(address) = shared[i] {
                address
            } else {
                let address = pool.append(tag, &tables[i])?;
                shared[i] = Some(address);
                address
            };
            desc(&mut head, at, 32, address);
        }
        variants[variant] = Some(Preset { head, tables });
    }
    let variant = |w: &Work| variants[w.glow.is_some() as usize].as_ref().unwrap();
    let mut added = vec![];
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let mut head = variant(w).head.clone();
        put(&mut head, 8, c.style);
        wide(&mut head, 24, w.keys[0]);
        wide(&mut head, 32, w.keys[1]);
        let original = *s.style.get(&key(w, "style")?).ok_or(BAD)?;
        added.push((original, pool.append(0xb07176ab, &head)?));
    }
    pool.register_after(&added)?;
    pool.write(body, Placement::First)?;
    let new = Schema::read(body)?;
    if new.style.len() != s.style.len() + works.len() {
        return Err(BAD.into());
    }
    for &w in works {
        let c = w.card.as_ref().ok_or(BAD)?;
        let q = *new.style.get(&c.style).ok_or(BAD)?;
        let expected = variant(w);
        if !new.style.contains_key(&key(w, "style")?)
            || u64at(body, q + 24) != w.keys[0]
            || u64at(body, q + 32) != w.keys[1]
            || body[q + 152..q + 208] != expected.head[152..208]
        {
            return Err("Invalid style reference".into());
        }
        for (i, size) in SIZES.iter().enumerate() {
            if body[new.span(body, q + 56 + i * 16, *size)?] != expected.tables[i] {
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
    donor: &Source,
    placement: Placement,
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
        vehicle(entry, body, s, &cars, donor, placement)?;
    }
    if !paints.is_empty() {
        styles(body, s, &paints, &materials[0])?;
    }
    Ok(())
}

// The category order is duplicated in the base definitions and two
// packaged indexes. Preserve all stock rows and append the new product IDs.
pub(super) fn categories(body: &mut [u8], works: &[Work], entry:u32) -> Res<()> {
    let base_game=entry==476;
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
    let mut add = HashMap::<_, ListInsert>::new();
    for w in works {
        let Some(c) = &w.card else { continue };
        let (p, v) = before.get_mut(&key(w, "category")?).ok_or(BAD)?;
        let contains = |key| v.chunks_exact(4).any(|x| u32at(x, 0) == key);
        // Pre-update lists may lack later vehicles but use the same groups.
        if (!base_game && !contains(c.source_mid)) || contains(c.mid) {
            return Err("Category mismatch".into());
        }
        add.entry(blocks.site(*p)?)
            .or_insert_with(|| ListInsert {
                at: v.len(),
                data: vec![],
            })
            .data
            .extend_from_slice(&c.mid.to_le_bytes());
        v.extend_from_slice(&c.mid.to_le_bytes());
    }
    blocks.share(&[(0x4a, 4)], add)?;
    let pending = part_colour::register(body, &mut blocks, works, entry)?;
    blocks.write(body, Placement::First)?;
    pending.verify(body)?;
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

#[cfg(test)]
mod tests;
