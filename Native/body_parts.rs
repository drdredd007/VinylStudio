//! The document specifies an accessory name and a finish, never a game
//! resource, material identifier, layout or patch. Revalidate each export
//! using the same stock resources as the preview, including on rebuild.
use crate::{
    Res,
    model::{Cars, accessories::SolidBinding},
    tr,
};
use serde_json::Value;
use std::collections::HashSet;

#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct Coating {
    pub id: String,
    pub binding: SolidBinding,
    pub rgb: [u8; 3],
}

fn factory_splitter(code: &str, id: &str) -> bool {
    code == "dominator7" && id == "splitter_01"
}

pub(crate) fn capabilities(code: &str, list: &mut [Value]) {
    for p in list {
        let atlas = factory_splitter(code, p["id"].as_str().unwrap_or(""))
            && p["group"] == "splitter"
            && p["support"] == "native"
            && p["nativeVerified"] == true;
        let material = p["group"] == "spoiler"
            && p["solidVerified"] == true
            && p["painted"].as_u64().unwrap_or(0) > 0;
        p["canExport"] = Value::Bool(atlas || material);
        p["canProject"] = Value::Bool(atlas);
        p["paintMethod"] = Value::from(if atlas {
            "atlas"
        } else if material {
            "material"
        } else {
            "preview"
        });
    }
}

enum Surface {
    Atlas,
    Material(SolidBinding),
    Unsupported,
}

pub(crate) fn read(
    item: &Value,
    car: &Value,
    reader: &mut Option<Cars>,
    game: &std::path::Path,
) -> Res<Vec<Coating>> {
    decode(item, |id| {
        if reader.is_none() {
            *reader = Some(Cars::open(game)?)
        }
        let source = reader.as_mut().unwrap();
        if factory_splitter(car["code"].as_str().unwrap_or(""), id)
            && source.native_verified(car, id)?
        {
            Ok(Surface::Atlas)
        } else {
            Ok(source
                .solid_binding(car, id)?
                .map_or(Surface::Unsupported, Surface::Material))
        }
    })
}

fn decode(item: &Value, mut resolve: impl FnMut(&str) -> Res<Surface>) -> Res<Vec<Coating>> {
    let bad = tr(
        "Эту деталь нельзя экспортировать с выбранным покрытием. Проверь «Детали кузова».",
        "This part cannot be exported with that finish. Check Body parts.",
    );
    let Some(fields) = item.get("parts") else {
        return Ok(vec![]);
    };
    let parts = fields.as_array().ok_or(bad)?;
    if parts.len() > 24 {
        return Err(bad.into());
    }
    let mut groups = HashSet::new();
    let mut ids = HashSet::new();
    let mut coatings = Vec::new();
    for p in parts {
        let group = p["group"].as_str().ok_or(bad)?;
        let id = p["id"].as_str().ok_or(bad)?;
        if !matches!(group, "spoiler" | "splitter")
            || !groups.insert(group)
            || !ids.insert(id)
            || id.is_empty()
            || id.len() > 96
            || !id
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'-')
        {
            return Err(bad.into());
        }
        let raw = p["color"]
            .as_str()
            .and_then(|s| s.strip_prefix('#'))
            .filter(|s| s.len() == 6 && s.bytes().all(|b| b.is_ascii_hexdigit()))
            .ok_or(bad)?;
        let [_, r, g, b] = u32::from_str_radix(raw, 16)?.to_be_bytes();
        match (resolve(id)?, p["finish"].as_str()) {
            (Surface::Atlas, Some("Solid" | "Livery")) if group == "splitter" => {}
            (Surface::Material(binding), Some("Solid"))
                if group == binding.group && group == "spoiler" =>
            {
                coatings.push(Coating {
                    id: id.to_owned(),
                    binding,
                    rgb: [r, g, b],
                });
            }
            _ => return Err(bad.into()),
        }
    }
    Ok(coatings)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    fn resolve(id: &str) -> Res<Surface> {
        Ok(match id {
            "spoiler_02" => Surface::Material(SolidBinding {
                mid: 1,
                element: 2,
                slot: 3,
                feature: 4,
                panel: 113,
                group: "spoiler".into(),
            }),
            "splitter_01" => Surface::Atlas,
            _ => Surface::Unsupported,
        })
    }

    #[test]
    fn only_revalidated_finishes_are_published() {
        let mut item = json!({"parts":[{"id":"spoiler_02","group":"spoiler","finish":"Solid","color":"#1A473B","mid":1729}]});
        let paints = decode(&item, resolve).unwrap();
        assert_eq!(paints[0].binding.mid, 1);
        assert_eq!(paints[0].rgb, [26, 71, 59]);
        assert!(decode(&item, |_| Ok(Surface::Unsupported)).is_err());
        for key in ["id", "group", "finish", "color"] {
            let mut corrupted = item.clone();
            corrupted["parts"][0][key] = json!("../invalid");
            assert!(decode(&corrupted, resolve).is_err());
        }
        let copy = item["parts"][0].clone();
        item["parts"][0]["finish"] = json!("Livery");
        assert!(decode(&item, resolve).is_err());
        assert!(decode(&json!({"parts":[copy,copy]}), resolve).is_err());
        assert!(decode(&json!({}), resolve).unwrap().is_empty());
    }

    #[test]
    fn atlas_only_parts_do_not_add_materials() {
        let mut item = json!({"parts":[{"id":"splitter_01","group":"splitter","finish":"Livery","color":"#738251","nativeVerified":true}]});
        assert!(decode(&item, |_| Ok(Surface::Unsupported)).is_err());
        assert!(decode(&item, resolve).unwrap().is_empty());
        item["parts"][0]["finish"] = json!("Solid");
        assert!(decode(&item, resolve).unwrap().is_empty());
        item["parts"][0]["group"] = json!("spoiler");
        assert!(decode(&item, resolve).is_err());
    }
}
