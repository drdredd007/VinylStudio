use super::*;
use crate::{
    card::{self, Card, cards},
    labels::{EN, PRODUCTS, RU},
};
use or_io::gta6::text::{self, TextItem};
mod tables;
use tables::Tables;

const INDEX: (u64, u32, u64) = (0, 547, 0x4eb207b7227d3a40);
const GOODS: (u64, u32, u64) = (14347689984, 0, 0x9db3b26141d4e80c);
const PRICES: (u64, u32, u64) = (14341189632, 0, 0xa2c9cfc80e5f57ee);
const FLAGS: (u64, u32, u64) = (14339608576, 0, 0x98e43f814d342b84);

fn row<R: Read + Seek>(
    f: &mut R,
    keys: &GtaViKeys,
    (base, entry, name): (u64, u32, u64),
) -> Res<Vec<u8>> {
    let mount = Gta6Mount {
        base,
        archive: open_at(f, base, keys)?,
    };
    if mount
        .archive
        .entries
        .get(entry as usize)
        .map(|row| row.name64)
        != Some(name)
    {
        return Err(format!("Unsupported workshop catalogue {name:x}").into());
    }
    Ok(read_row_by_chunks(&mount, f, keys, entry)?)
}

fn overlay(
    game: &Path,
    out: &Path,
    keys: &GtaViKeys,
    i: usize,
    records: Vec<((u64, u32, u64), Vec<u8>)>,
) -> Res<()> {
    let path = game.join(vf::TARGETS[i]);
    let mut f = File::open(&path)?;
    let mut digests = vec![];
    let mut edits = vec![];
    for (spec, body) in records {
        let (base, entry, name) = spec;
        digests.push((spec, blake3::hash(&body)));
        let plan = plan_patch_with(
            &mut f,
            keys,
            &BodyPatch { base, entry, body },
            32 << 20,
            &mut |_, _| true,
        )
        .map_err(|e| format!("{} {base:x}/{name:x} • {e}", vf::FRAGMENTS[i]))?;
        edits.extend_from_slice(plan.comet_ranges());
    }
    let layer = vf::build(out, game, i, edits)?;
    let mut reader = Mounted {
        file: f,
        layer: &layer,
    };
    for (spec, expected) in digests {
        if blake3::hash(&row(&mut reader, keys, spec)?) != expected {
            return Err("Shop overlay readback failed".into());
        }
    }
    Ok(())
}

fn dictionary(data: &[u8], items: &[&Card]) -> Res<Vec<u8>> {
    let (mut dict, _) = text::read(data)?;
    let mut add = |id: u32, s: &str| -> Res<()> {
        if dict.find(id).is_some() {
            return Err("Duplicate text key".into());
        }
        dict.insert(id, TextItem::Text(s.to_owned()))?;
        Ok(())
    };
    add(card::GROUP, "Vinyl Studio")?;
    for c in items {
        add(c.title, &c.name)?;
    }
    let changed = dict.to_section_within(data.len())?;
    if text::read(&changed)?.0 != dict {
        return Err("Workshop names could not be verified".into());
    }
    Ok(changed)
}

pub(crate) fn publish(game: &Path, out: &Path, works: &mut [Work]) -> Res<()> {
    let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
        .ok_or("Missing installation")?;
    println!(
        "{}",
        crate::tr("Проверка каталога мастерской", "Checking workshop index")
    );
    let mut f = File::open(game.join(vf::TARGETS[3]))?;
    let mut index = row(&mut f, &keys, INDEX)?;
    let original = index.clone();
    let mut list = Tables::parse(&mut index, 2)?;
    let mut goods = row(&mut f, &keys, GOODS)?;
    let mut prices = row(&mut f, &keys, PRICES)?;
    let mut flags = row(&mut f, &keys, FLAGS)?;
    let mut shop = File::open(game.join(vf::TARGETS[0]))?;
    let stock = row(&mut shop, &keys, (BASE, GLOBAL, 0x6c515f365f7bdf08))?;
    let add = card::assign(list.index()?, &[&goods, &prices, &flags, &stock], works)?;
    let cards = cards(works).collect::<Vec<_>>();
    let mut t = Tables::parse(&mut goods, 24)?;
    list.extend_inventory(&mut index, &mut t, &mut goods, &add, &keys)?;
    t.products(&cards).map_err(|e| format!("Products • {e}"))?;
    t.write(&mut goods)?;
    tables::inventory::verify_names(&original, &index, &goods, &add, &keys)?;
    let mut t = Tables::parse(&mut prices, 27)?;
    t.prices(&cards).map_err(|e| format!("Prices • {e}"))?;
    t.write(&mut prices)?;
    let mut t = Tables::parse(&mut flags, 17)?;
    t.flags(&cards).map_err(|e| format!("Flags • {e}"))?;
    t.write(&mut flags)?;
    println!(
        "{}",
        crate::tr(
            "Названия карточек • Русский и английский",
            "Card titles • Russian and English"
        )
    );
    let mut f = File::open(game.join(vf::TARGETS[4]))?;
    let mut labels = vec![];
    for base in [EN, RU] {
        let spec = (base, 687, PRODUCTS);
        let body = row(&mut f, &keys, spec)?;
        labels.push((spec, dictionary(&body, &cards)?));
    }
    let spec = (0, 476, 0x4709429e5ea758d5);
    let mut groups = row(&mut f, &keys, spec)?;
    super::insert::categories(&mut groups, works, spec.1)
        .map_err(|e| format!("Category 476 • {e}"))?;
    labels.push((spec, groups));
    overlay(game, out, &keys, 4, labels)?;
    println!(
        "{}",
        crate::tr(
            "Новые товары • Условия продажи",
            "Additional products • Shop conditions"
        )
    );
    overlay(
        game,
        out,
        &keys,
        3,
        vec![
            (INDEX, index),
            (GOODS, goods),
            (PRICES, prices),
            (FLAGS, flags),
        ],
    )
}
