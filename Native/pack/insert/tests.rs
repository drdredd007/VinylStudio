use super::*;
use crate::pack::{
    BASE, File, Gta6Mount, GtaViKeys, TEMPLATE, gta6, open_at, plan_table, read_row_by_chunks,
};
use or_io::meta::Value as Field;
use serde_json::{Value, json};
use std::collections::HashSet;
mod parts;

fn example(car: &Value, n: usize) -> Res<Work<'_>> {
    let slot = crate::card::template(car["slots"].as_array().unwrap()).unwrap();
    let id = "00000000000000000000000000000001";
    let mock = json!({"name":"Example","id":id,"code":car["code"],"token":n});
    let mut card = crate::card::Card::from_work(&mock, slot)?.unwrap();
    card.item = 0xaabbccdd + n as u32;
    let key = (u64::from_le_bytes(blake3::hash(&n.to_le_bytes()).as_bytes()[..8].try_into()?)
        & 0x0000fffffffffffc)
        | 0xfff6000000000001;
    Ok(Work {
        id,
        car,
        coatings: vec![],
        slot,
        keys: [key, key + 2],
        primary: false,
        card: Some(card),
        glow: None,
    })
}

// Parse the actual RBM tree, including types and enums. Removing precisely
// the added records and their usableMods links must recover the stock tree.
fn preserved(stock: &[u8], result: &[u8], field: &str, works: &[Work]) -> Res<()> {
    let mut after = gta6::from_sections(result, &[])?.0;
    let Some(Field::Array(items)) = after.get_mut("hash_B411FA7E") else {
        return Err("Missing vehicle registry".into());
    };
    let mut added = HashSet::new();
    let mut installed = HashSet::new();
    let mut selectors = HashMap::new();
    if field != "stylesEntry" {
        for w in works {
            for coat in &w.coatings {
                let code = w.car["code"].as_str().ok_or("Unknown model")?;
                let label = format!("vinylstudio_{code}_{}_target", coat.id);
                let id = or_io::gta6::hash::name_hash32(label.as_bytes());
                if let Some(previous) = selectors.insert(coat.binding.mid,id){assert_eq!(previous,id)}
            }
        }
    }
    for c in crate::card::cards(works) {
        if field == "stylesEntry" {
            added.insert(c.style);
        } else {
            added.extend([c.mid, c.feature, c.diffuse_feature]);
            installed.insert(c.mid);
        }
    }
    items.retain_mut(|v| {
        let Field::Pointer(Some(rec))=v else {return true};
        if let Some(Field::Array(ids))=rec.get_mut("usableMods") {
            ids.retain(|v| !matches!(v, Field::Hash(h) if installed.remove(&h.hash)));
        }
        let Some(Field::Hash(name))=rec.get("name") else {return true};
        if let Some(target)=selectors.remove(&name.hash) {
            let Some(Field::Array(fields))=rec.get_mut("features") else {panic!("No fitted option")};
            assert!(matches!(fields.pop(),Some(Field::Hash(h)) if h.hash==target));
            return true;
        }
        if !added.remove(&name.hash) {return true}
        let c=crate::card::cards(works).find(|c|
            [c.mid,c.feature,c.diffuse_feature,c.style].contains(&name.hash)
        ).unwrap();
        if name.hash==c.diffuse_feature {
            assert!(matches!(rec.get("livery2"),Some(Field::Hash(h)) if h.hash==c.feature));
            assert!(matches!(rec.get("diffuseSource"),Some(Field::Enum{variant,..}) if variant=="hash_0007428C"));
        }
        false
    });
    if !selectors.is_empty() || !added.is_empty() || !installed.is_empty() || after != gta6::from_sections(stock, &[])?.0 {
        return Err("Decoded stock definitions changed".into());
    }
    Ok(())
}

#[test]
fn paired_features_use_independent_ids() -> Res<()> {
    let catalogue: Vec<Value> = serde_json::from_slice(include_bytes!("../../vehicles.json"))?;
    let mut seen = HashSet::new();
    for car in &catalogue {
        for n in 0..crate::card::CAPACITY {
            let c = example(car, n)?.card.unwrap();
            assert!(seen.insert(c.feature) && seen.insert(c.diffuse_feature));
            assert_ne!(c.style, c.diffuse_feature);
        }
    }
    Ok(())
}

// Optional installation test. VINYL_CHECK_CAPACITY also tries larger
// libraries. VINYL_CHECK_SIZE checks every compressed entry's budget.
// Nothing is launched or written to the installation.
#[test]
#[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
fn catalogue_roundtrip() -> Res<()> {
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
    let mut sample = read(DONOR)?;
    let donor = Source::read(&sample)?;
    // A donor pointing back at the wrong layer must never pass validation.
    let spec = Schema::read(&sample)?;
    let source = donor.anchor(&spec).unwrap();
    sample[source + 28] ^= 1;
    assert!(Source::read(&sample).is_err());
    let catalogue: Vec<Value> = serde_json::from_slice(include_bytes!("../../vehicles.json"))?;
    let mut errors = vec![];
    let cap = std::env::var_os("VINYL_CHECK_CAPACITY").is_some();
    let size = std::env::var_os("VINYL_CHECK_SIZE").is_some();
    let glow = std::env::var_os("VINYL_CHECK_GLOW").is_some();
    let mut extended = 0;
    for (number, car) in catalogue.iter().enumerate() {
        if number % 20 == 0 {
            eprintln!("Verifying vehicle tables {number} / {}", catalogue.len());
        }
        let mut works = (0..16).map(|n| example(car, n)).collect::<Res<Vec<_>>>()?;
        if glow {
            // Only style tables are built here. Exercise lit and ordinary siblings.
            for work in works.iter_mut().step_by(2) {
                work.glow = Some(vec![]);
            }
        }
        let mut both = vec![];
        for field in ["specEntry", "stylesEntry"] {
            let entry = car[field].as_u64().unwrap() as u32;
            let source = read(entry)?;
            let t = Schema::read(&source)?;
            if field == "specEntry" && t.diffuse_features.is_empty() {
                extended += 1
            }
            let mut max = 0;
            for count in (1..=if cap { 16 } else { 1 }).rev() {
                let mut body = source.clone();
                let edits = &works[..count];
                let apply_row = |body: &mut [u8], placement| {
                    apply(entry, body, &t, edits, &materials, &donor, placement)
                };
                let check = if size {
                    plan_table(&mut verify, &keys, entry, body, Some(&t), apply_row)
                        .map(|(patch, _)| patch.body)
                } else {
                    apply_row(&mut body, Placement::First).map(|_| body)
                };
                let body = match check {
                    Ok(body) => body,
                    Err(e) => {
                        if count > 1 && e.to_string() == pool::no_room() {
                            continue;
                        }
                        errors.push(format!("{} • {} • {count} • {e}", car["code"], field));
                        break;
                    }
                };
                if let Err(e) = preserved(&source, &body, field, edits) {
                    errors.push(format!("{} • {field} • {count} • {e}", car["code"]));
                    break;
                }
                max = count;
                break;
            }
            both.push(max);
        }
        if cap {
            eprintln!(
                "Capacity {} {} {}",
                car["code"].as_str().unwrap(),
                both[0],
                both[1]
            );
        }
    }
    eprintln!(
        "Local source schema additions {extended}/{}",
        catalogue.len()
    );
    let global = read(GLOBAL)?;
    let schema = Schema::read(&global)?;
    for group in catalogue.chunks(16) {
        let works = group
            .iter()
            .enumerate()
            .map(|(n, car)| example(car, n))
            .collect::<Res<Vec<_>>>()?;
        let mut body = global.clone();
        apply(
            GLOBAL,
            &mut body,
            &schema,
            &works,
            &materials,
            &donor,
            Placement::First,
        )?;
    }
    for msg in &errors {
        eprintln!("{msg}");
    }
    assert!(extended > 0 && extended < catalogue.len());
    assert!(
        errors.is_empty(),
        "{} failed entries for {} models",
        errors.len(),
        catalogue.len()
    );
    Ok(())
}
