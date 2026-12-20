//! Optional independent livery products. A project ID, its vehicle and the
//! reserved position survive renames and re-bakes, unlike the texture keys.
use super::{Res, Work, hex, tr};
use or_io::gta6::hash::{name_hash32, name_hash64};
use std::collections::HashSet;

pub const CAPACITY: usize = 46;
pub struct Card {
    pub position: usize,
    pub source: u32,
    pub source_mid: u32,
    pub item: u32,
    pub mid: u32,
    pub model: u64,
    pub feature: u32,
    pub diffuse_feature: u32,
    pub style: u32,
    pub title: u32,
    pub name: String,
}

pub const GROUP: u32 = 0x24ad5b34;

// The first entry in the catalogue is sorted by label, not availability.
// Prefer a standalone basic livery over a shop-exclusive series. Keep the
// choice independent of display language, project name and publish order.
pub fn template(slots: &[serde_json::Value]) -> Option<&serde_json::Value> {
    let common = |s: &&serde_json::Value| {
        s["mask"] == 0x800 && s["category"] == "a0afda74" && s["count"] == 1
    };
    slots
        .iter()
        .filter(common)
        .find(|s| {
            slots
                .iter()
                .filter(|other| other["groupKey"] == s["groupKey"])
                .count()
                == 1
        })
        .or_else(|| slots.iter().find(common))
        .or_else(|| slots.iter().find(|s| s["mask"] == 0x400 && s["count"] == 1))
        .or_else(|| slots.first())
}
impl Card {
    pub fn from_work(item: &serde_json::Value, slot: &serde_json::Value) -> Res<Option<Self>> {
        let Some(token) = item.get("token").filter(|x| !x.is_null()) else {
            return Ok(None);
        };
        let position = token
            .as_u64()
            .filter(|x| *x < CAPACITY as u64)
            .ok_or(tr("Недопустимый номер карточки", "Invalid card number"))?
            as usize;
        let name = item["name"].as_str().unwrap_or("").trim().to_owned();
        if name.is_empty()
            || name.encode_utf16().count() > 64
            || name
                .chars()
                .any(|c| c.is_control() || matches!(c, '~' | '<' | '>' | '%'))
        {
            return Err(tr(
                "Имя карточки должно содержать от 1 до 64 знаков без ~, <, > и %",
                "Use 1–64 characters without ~, <, > or % in the card name",
            )
            .into());
        }
        let hash = blake3::hash(
            format!("VinylStudio.2/{}/{}/{}", item["id"], item["code"], position).as_bytes(),
        );
        let key = |n: usize| u32::from_le_bytes(hash.as_bytes()[n..n + 4].try_into().unwrap());
        // The shop and the vehicle registry refer to the same named part.
        // Both keys use the part name without the VEHICLEMOD_ prefix.
        let part = part_name(position);
        Ok(Some(Self {
            position,
            source: hex(&slot["item"])? as u32,
            source_mid: hex(&slot["mid"])? as u32,
            item: 0,
            mid: name_hash32(part.as_bytes()),
            model: name_hash64(part.as_bytes()),
            feature: key(4),
            // Keep the existing identity of the menu item, layer and style.
            diffuse_feature: key(16),
            style: key(8),
            title: key(12),
            name,
        }))
    }
}

pub fn cards<'a>(works: &'a [Work<'_>]) -> impl Iterator<Item = &'a Card> {
    works.iter().filter_map(|w| w.card.as_ref())
}

// These suffixes give our own VEHICLEMOD names monotonically increasing
// hashes above the final ID on this build. Index positions of existing
// products and non-shop progression flags must never change.
const SUFFIXES: [u32; CAPACITY] = [
    0x0067e211, 0x00655ed0, 0x0007136e, 0x00046172, 0x003c180a, 0x002d0785, 0x003cbd69, 0x0037117e,
    0x003b764b, 0x003308ea, 0x001955fd, 0x005e0d6d, 0x00065449, 0x00384f43, 0x00cbc6ed, 0x00e15104,
    0x00c56605, 0x0057914b, 0x000cb9fc, 0x0086b534, 0x000704f4, 0x000684c8, 0x00db1077, 0x00bb2a3f,
    0x00448307, 0x00ecf98b, 0x003d9638, 0x005b0bed, 0x000d364f, 0x005f3443, 0x00cc09b1, 0x00b6efb5,
    0x0080df6d, 0x00e20ff4, 0x007ca594, 0x00779e74, 0x00181625, 0x00e598a6, 0x0061d904, 0x007590a2,
    0x000c5154, 0x000237c2, 0x00497211, 0x003ba02d, 0x00d0d27e, 0x008abe61,
];
pub const STOCK_COUNT: usize = 28028;
fn part_name(position: usize) -> String {
    format!("VINYLSTUDIO_{:08X}", SUFFIXES[position])
}
fn products() -> Vec<(u32, String)> {
    (0..CAPACITY)
        .map(|position| {
            let name = format!("VEHICLEMOD_{}", part_name(position));
            (or_io::string_hash(name.as_bytes()), name)
        })
        .collect()
}

// The index also contains awards, unlocks and progress flags. Absence from
// goods and prices is NOT evidence that an existing number is unallocated.
pub fn assign(index: &[u8], stock: &[&[u8]], works: &mut [Work]) -> Res<Vec<(u32, String)>> {
    let words = |v: &[u8]| {
        v.chunks_exact(4)
            .map(|p| u32::from_le_bytes(p.try_into().unwrap()))
            .collect::<Vec<_>>()
    };
    let original = words(index);
    let digest = original.iter().fold(0xcbf29ce484222325u64, |acc, &v| {
        (acc ^ v as u64).wrapping_mul(1099511628211)
    });
    let mut pool = products();
    if index.len() != STOCK_COUNT * 4 || digest != 0x54901e5690180a56 || !ordered(&original, &pool)
    {
        return Err(tr(
            "Изменился индекс товаров. Новые карточки отключены для этой версии",
            "Different item index. New cards are unavailable on this build",
        )
        .into());
    }
    let keys = original.into_iter().collect::<HashSet<_>>();
    let mut refs = HashSet::from([0, u32::MAX, GROUP]);
    let mut indices = HashSet::new();
    for (id, _) in &pool {
        if !refs.insert(*id) {
            return Err("Duplicate reserved product".into());
        }
    }
    for c in cards(works) {
        if !indices.insert(c.position)
            || [c.mid, c.feature, c.diffuse_feature, c.style, c.title]
                .into_iter()
                .any(|x| keys.contains(&x) || !refs.insert(x))
        {
            return Err(tr("Идентификаторы карточек совпадают", "Conflicting card IDs").into());
        }
    }
    for body in stock {
        for p in body.chunks_exact(4) {
            let word = u32::from_le_bytes(p.try_into()?);
            if word != 0 && word != u32::MAX && refs.contains(&word) {
                return Err(tr(
                    "Совпадение со штатным ключом. Сохраните копию проекта",
                    "Stock key collision. Save a copy of the project",
                )
                .into());
            }
        }
    }
    // Reserve a stable prefix including holes when a project is removed.
    let mut used = 0;
    for w in works {
        if let Some(c) = w.card.as_mut() {
            c.item = pool.get(c.position).ok_or("Product ID out of range")?.0;
            used = used.max(c.position + 1);
        }
    }
    pool.truncate(used);
    Ok(pool)
}

fn ordered(original: &[u32], pool: &[(u32, String)]) -> bool {
    original.windows(2).all(|p| p[0] < p[1])
        && original
            .last()
            .zip(pool.first())
            .is_some_and(|(x, q)| *x < q.0)
        && pool.windows(2).all(|p| p[0].0 < p[1].0)
        && pool.last().is_some_and(|q| q.0 != u32::MAX)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn reservations_do_not_reuse_story_flags() {
        let ids = products();
        assert_eq!(ids.len(), CAPACITY);
        assert!(ordered(&[0x011677b3, 0x04649bb1, 0xffffb43e], &ids));
        assert_eq!((ids[0].0, ids[1].0), (0xffffb59d, 0xffffb809));
        assert!(!ordered(&[ids[0].0], &ids));
        assert!(!ordered(&[2, 1], &ids));
    }
    #[test]
    fn reserved_products_match_both_vehicle_keys() {
        let slot = json!({"item":"9d559d03", "mid":"30d0f378"});
        let mut mids = HashSet::new();
        let mut models = HashSet::new();
        for (position, (_, product)) in products().into_iter().enumerate() {
            let doc = json!({"name":"Example","token":position,"id":"a","code":"cometretro"});
            let card = Card::from_work(&doc, &slot).unwrap().unwrap();
            let part = product.strip_prefix("VEHICLEMOD_").unwrap().as_bytes();
            assert_eq!(card.mid, name_hash32(part));
            assert_eq!(card.model, name_hash64(part));
            assert!(mids.insert(card.mid));
            assert!(models.insert(card.model));
            if position == 0 {
                assert_eq!((card.mid, card.model), (0x43c115f1, 0x18f6905469132a11));
            }
        }
    }
    #[test]
    fn templates_use_basic_singletons_when_available() {
        let cars: Vec<serde_json::Value> =
            serde_json::from_slice(include_bytes!("vehicles.json")).unwrap();
        for car in cars {
            let slots = car["slots"].as_array().unwrap();
            let slot = template(slots).unwrap();
            if car["code"] == "cometretro" {
                assert_eq!(slot["mid"], "30d0f378");
                assert_eq!(slot["mask"], 0x800);
            }
            if slots
                .iter()
                .any(|s| s["category"] == "a0afda74" && s["mask"] == 0x800 && s["count"] == 1)
            {
                assert_eq!(slot["mask"], 0x800);
                assert_eq!(slot["count"], 1);
            }
        }
        assert!(template(&[]).is_none());
    }
    #[test]
    fn stable_identity_and_strict_titles() {
        let a = json!({"name":"The Owl","token":3,"id":"b4","code":"bird"});
        let slot = json!({"item":"dead", "mid":"beef"});
        let read = |obj: &serde_json::Value| {
            let card = Card::from_work(obj, &slot).unwrap().unwrap();
            assert_ne!(card.diffuse_feature, card.feature);
            (
                card.mid,
                card.model,
                card.feature,
                card.style,
                card.title,
                card.diffuse_feature,
            )
        };
        let mut b = a.clone();
        b["name"] = json!("Сова");
        assert_eq!(read(&a), read(&b));
        b["code"] = json!("forest");
        assert_ne!(read(&a), read(&b));
        assert_eq!(read(&a).0, read(&b).0);
        b["token"] = json!(4);
        assert_ne!(read(&a).0, read(&b).0);
        for n in ["~x~", "<br>", "a\nb", " ", "%s"] {
            b["name"] = json!(n);
            assert!(Card::from_work(&b, &slot).is_err());
        }
        b["name"] = json!("Car");
        b["token"] = json!(46);
        assert!(Card::from_work(&b, &slot).is_err());
        assert!(Card::from_work(&json!({}), &slot).unwrap().is_none());
    }
}
