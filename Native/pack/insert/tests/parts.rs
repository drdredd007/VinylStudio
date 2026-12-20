//! Optional offline coverage for every part exposed by the local reader.
//! No write access to the install and no running game required.
use super::*;
use crate::{
    body_parts::{self, Coating},
    model::Cars,
};

#[test]
#[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
fn paintable_registry_roundtrip() -> Res<()> {
    let game = std::path::PathBuf::from(
        std::env::var_os("VINYL_CATALOG_GAME").ok_or("Missing game path")?,
    );
    let cars: Vec<Value> = serde_json::from_slice(include_bytes!("../../../vehicles.json"))?;
    let mut reader = Cars::open(&game)?;
    let mut file = File::open(game.join("packs.rpf"))?;
    let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
        .ok_or("Missing compatible game")?;
    let mount = Gta6Mount {
        base: BASE,
        archive: open_at(&mut file, BASE, &keys)?,
    };
    let mut read =
        |entry| -> Res<Vec<u8>> { Ok(read_row_by_chunks(&mount, &mut file, &keys, entry)?) };
    let sample = read(TEMPLATE)?;
    let materials = [Preset::new(&sample, false)?, Preset::new(&sample, true)?];
    let donor = Source::read(&read(DONOR)?)?;
    let mut verify = File::open(game.join("packs.rpf"))?;
    let mut enabled = vec![];
    let mut models = 0;
    let mut unavailable = 0;
    let mut errors = vec![];
    let mut seen = HashSet::new();
    let mut atlas = 0;
    for car in &cars {
        let code = car["code"].as_str().unwrap();
        let mut parts = reader.accessories(car)?;
        body_parts::capabilities(code, &mut parts);
        let mut supported = vec![];
        for p in &parts {
            let id = p["id"].as_str().unwrap();
            if p["canProject"] == true {
                assert!(reader.native_verified(car, id)?);
                atlas += 1;
            } else if p["canExport"] == true {
                assert_eq!(p["paintMethod"], "material");
                let binding = reader.solid_binding(car, id)?.ok_or("Unverified model")?;
                assert!(seen.insert(binding.mid));
                supported.push(Coating {
                    id: id.to_owned(),
                    binding,
                    rgb: [26, 71, 59],
                });
            } else {
                unavailable += 1;
            }
        }
        if supported.is_empty() {
            continue;
        }
        models += 1;
        let entry = car["specEntry"].as_u64().unwrap() as u32;
        let source = read(entry)?;
        let schema = Schema::read(&source)?;
        for coat in supported {
            let mut work = example(car, 0)?;
            work.coatings.push(coat.clone());
            let check = plan_table(
                &mut verify,
                &keys,
                entry,
                source.clone(),
                Some(&schema),
                |body, placement| {
                    apply(
                        entry,
                        body,
                        &schema,
                        std::slice::from_ref(&work),
                        &materials,
                        &donor,
                        placement,
                    )
                },
            )
            .and_then(|(patch, _)| {
                preserved(
                    &source,
                    &patch.body,
                    "specEntry",
                    std::slice::from_ref(&work),
                )
            });
            if let Err(e) = check {
                errors.push(format!("{code} • {} • {e}", coat.id));
            } else {
                eprintln!("Material {code} {} {:08X}", coat.id, coat.binding.mid);
            }
            enabled.push((car, coat));
        }
    }
    let global = read(GLOBAL)?;
    let globals = Schema::read(&global)?;
    let colours = read(1470)?;
    for group in enabled.chunks(16) {
        let works = group
            .iter()
            .enumerate()
            .map(|(n, (car, coat))| {
                let mut w = example(car, n)?;
                w.coatings.push(coat.clone());
                Ok(w)
            })
            .collect::<Res<Vec<_>>>()?;
        let mut shared = global.clone();
        apply(
            GLOBAL,
            &mut shared,
            &globals,
            &works,
            &materials,
            &donor,
            Placement::First,
        )?;
        // Validate the shared vehicle table and paired material definitions
        // together even for vehicles with two or more fitted alternatives.
        preserved(&global, &shared, "specEntry", &works)?;
        categories(&mut colours.clone(), &works, 1470)?;
    }
    eprintln!(
        "Verified {} materials on {models} vehicles, {atlas} projected, {unavailable} preview only",
        enabled.len()
    );
    for e in &errors {
        eprintln!("Failed {e}")
    }
    assert!(errors.is_empty(), "{} unsafe part(s)", errors.len());
    assert!(
        enabled
            .iter()
            .any(|(c, p)| c["code"] == "cometretro" && p.id == "spoiler_02")
    );
    assert!(atlas > 0);
    Ok(())
}
