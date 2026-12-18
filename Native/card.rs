//! Optional independent livery products. A project ID, its vehicle and the
//! reserved position survive renames and re-bakes, unlike the texture keys.
use super::{Res, Work, hex, tr};
use std::collections::HashSet;

pub const CAPACITY: usize = 46;
pub struct Card {
    pub position: usize,
    pub source: u32,
    pub source_mid: u32,
    pub item: u32,
    pub mid: u32,
    pub feature: u32,
    pub style: u32,
    pub title: u32,
    pub name: String,
}

pub const GROUP: u32 = 0x24ad5b34;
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
        Ok(Some(Self {
            position,
            source: hex(&slot["item"])? as u32,
            source_mid: hex(&slot["mid"])? as u32,
            item: 0,
            mid: key(0),
            feature: key(4),
            style: key(8),
            title: key(12),
            name,
        }))
    }
}

pub fn cards<'a>(works: &'a [Work<'_>]) -> impl Iterator<Item = &'a Card> {
    works.iter().filter_map(|w| w.card.as_ref())
}

// Keep the stock index, including its order, byte for byte. Never select a
// number from another installation's index or a key used by a stock product.
pub fn assign(index: &[u8], stock: &[&[u8]], works: &mut [Work]) -> Res<()> {
    let words = |v: &[u8]| {
        v.chunks_exact(4)
            .map(|p| u32::from_le_bytes(p.try_into().unwrap()))
            .collect::<HashSet<_>>()
    };
    let mut keys = words(index);
    let mut refs = HashSet::from([0, u32::MAX, GROUP]);
    let mut indices = HashSet::new();
    for c in cards(works) {
        if !indices.insert(c.position)
            || [c.mid, c.feature, c.style, c.title]
                .into_iter()
                .any(|x| keys.contains(&x) || !refs.insert(x))
        {
            return Err(tr("Идентификаторы карточек совпадают", "Conflicting card IDs").into());
        }
    }
    for body in stock {
        for p in body.chunks_exact(4) {
            let word = u32::from_le_bytes(p.try_into()?);
            keys.remove(&word);
            if word != 0 && word != u32::MAX && refs.contains(&word) {
                return Err(tr(
                    "Совпадение со штатным ключом. Сохраните копию проекта",
                    "Stock key collision. Save a copy of the project",
                )
                .into());
            }
        }
    }
    let mut pool = keys.into_iter().collect::<Vec<_>>();
    pool.sort_unstable();
    let fingerprint = pool.iter().fold(0xcbf29ce484222325u64, |acc, &v| {
        (acc ^ v as u64).wrapping_mul(1099511628211)
    });
    if pool.len() != CAPACITY || fingerprint != 0xd0f57ed5a74e4f1f {
        return Err(tr(
            "Изменился индекс товаров. Новые карточки отключены для этой версии",
            "Different item index. New cards are unavailable on this build",
        )
        .into());
    }
    for w in works {
        if let Some(c) = w.card.as_mut() {
            c.item = pool[c.position];
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn stable_identity_and_strict_titles() {
        let a = json!({"name":"The Owl","token":3,"id":"b4","code":"bird"});
        let slot = json!({"item":"dead", "mid":"beef"});
        let read = |obj: &serde_json::Value| Card::from_work(obj, &slot).unwrap().unwrap().mid;
        let mut b = a.clone();
        b["name"] = json!("Сова");
        assert_eq!(read(&a), read(&b));
        b["code"] = json!("forest");
        assert_ne!(read(&a), read(&b));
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
