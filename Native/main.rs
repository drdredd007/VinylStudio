mod card;
mod labels;
mod model;
mod pack;
mod panels;
mod texture;
mod vf;
mod body_parts;
use serde_json::Value;
use std::{
    collections::HashSet,
    fs,
    io::{self, BufWriter, Write},
    path::Path,
};
type Res<T> = Result<T, Box<dyn std::error::Error>>;
fn russian() -> bool {
    static RU: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
    *RU.get_or_init(|| std::env::var("VINYL_LANGUAGE").as_deref() == Ok("ru"))
}
fn tr(ru: &'static str, en: &'static str) -> &'static str {
    if russian() { ru } else { en }
}
fn hex(x: &Value) -> Res<u64> {
    Ok(u64::from_str_radix(x.as_str().ok_or("hex")?, 16)?)
}
struct Work<'a> {
    id: &'a str,
    car: &'a Value,
    slot: &'a Value,
    keys: [u64; 2],
    primary: bool,
    coatings: Vec<body_parts::Coating>,
    card: Option<card::Card>,
    glow: Option<Vec<u8>>,
}
fn guid(id: &str) -> bool {
    id.len() == 32 && id.bytes().all(|c| c.is_ascii_hexdigit())
}
fn footer(dir: &Path, i: usize) -> Res<String> {
    use std::io::{Read, Seek, SeekFrom};
    let mut file = fs::File::open(dir.join(vf::FRAGMENTS[i]))?;
    file.seek(SeekFrom::End(-32))?;
    let mut digest = [0; 32];
    file.read_exact(&mut digest)?;
    Ok(blake3::Hash::from_bytes(digest).to_hex().to_string())
}
fn publish(game: &Path, dir: &Path, cars: &[Value]) -> Res<()> {
    let gid = dir
        .file_name()
        .and_then(|s| s.to_str())
        .ok_or(crate::tr("Нет имени экспорта", "Missing export name"))?;
    if !guid(gid)
        || dir.canonicalize()?.starts_with(game.canonicalize()?)
        || [
            "ready",
            "shop.smr",
            "paint.smr",
            "story.smr",
            "text.smr",
            "wing.smr",
            "comet",
        ]
        .iter()
        .any(|k| dir.join(k).exists())
    {
        return Err(crate::tr(
            "Нужна новая папка для экспорта вне игры",
            "Choose a new export folder outside the game",
        )
        .into());
    }
    let list: Value = serde_json::from_slice(&fs::read(dir.join("manifest.json"))?)?;
    if list["generation"] != gid || list["nativeVersion"] != 1 {
        return Err(tr(
            "Нужно пересобрать библиотеку в актуальной версии Vinyl Studio",
            "Rebuild this library in the current version of Vinyl Studio",
        ).into());
    }
    let entries = list["works"]
        .as_array()
        .ok_or(crate::tr("Формат библиотеки", "Invalid library format"))?;
    if !(1..=16).contains(&entries.len()) {
        return Err(crate::tr(
            "Допускается от 1 до 16 работ за один раз",
            "Select 1 to 16 designs per export",
        )
        .into());
    }
    let mut ids = HashSet::new();
    let mut work = vec![];
    let mut reader = None;
    for item in entries {
        let id = item["id"]
            .as_str()
            .ok_or(crate::tr("Проект без идентификатора", "Missing project ID"))?;
        if !guid(id) || !ids.insert(id) {
            return Err(
                crate::tr("Один и тот же проект указан дважды", "Duplicate project").into(),
            );
        }
        let car = cars
            .iter()
            .find(|c| c["code"] == item["code"])
            .ok_or(crate::tr("Нет модели", "Unknown model"))?;
        // A native set can only add products. Refuse an older replacement
        // manifest even when the editor has not run its migration yet.
        if item["mid"] != "new" || item["primary"] != false || !item["token"].is_u64() {
            return Err(tr(
                "Нужна новая карточка с собственным номером",
                "A new card with its own number is required",
            ).into());
        }
        let slot = card::template(car["slots"].as_array().unwrap())
            .ok_or(tr("Недоступная карточка", "Unavailable card"))?;
        let card = card::Card::from_work(item, slot)?;
        let coatings = body_parts::read(item, car, &mut reader, game)?;
        let primary = false;
        let image = fs::read(dir.join("images").join(format!("{id}.png")))?;
        if image.len() < 32 || image.len() > 24 << 20 || image[16..24] != [0, 0, 8, 0, 0, 0, 8, 0] {
            return Err(
                crate::tr("Неверное разрешение текстуры", "Invalid texture resolution").into(),
            );
        }
        let mut hasher = blake3::Hasher::new();
        hasher.update(id.as_bytes());
        hasher.update(&image);
        let glow = texture::glow::read(dir, id, &item["glow"])?;
        if let Some(mask) = &glow {
            hasher.update(b"/VinylStudio/glow/v1/");
            hasher.update(mask);
            for gain in texture::glow::GAIN {
                hasher.update(&gain.to_le_bytes());
            }
        }
        let k = u64::from_le_bytes(hasher.finalize().as_bytes()[..8].try_into()?)
            & 0x0000fffffffffffc
            | 0xfff6000000000001;
        work.push(Work {
            id,
            car,
            coatings,
            slot,
            primary,
            card,
            glow,
            keys: [k, k + 2],
        })
    }
    pack::market::publish(game, dir, &mut work)?;
    texture::publish(game, dir, &work, None)?;
    pack::publish(game, dir, &work, None)?;
    // Both material and atlas finishes fit the existing four-layer library.
    let receipt = [
        "VINYL2".to_owned(),
        gid.to_string(), footer(dir, 0)?, footer(dir, 2)?,
        "-".into(),
        "-".into(), "-".into(), "-".into(),
        footer(dir, 3)?, footer(dir, 4)?,
    ];
    fs::write(dir.join("ready"), receipt.join("\n"))?;
    if crate::russian() {
        println!("Проверено • {} проектов", work.len());
    } else {
        println!("Verified • {} projects", work.len());
    }
    Ok(())
}
fn run() -> Res<()> {
    let args = std::env::args_os().skip(1).collect::<Vec<_>>();
    let cmd = args.first().and_then(|s| s.to_str()).unwrap_or_default();
    let json = include_bytes!("vehicles.json");
    if cmd == "list" && args.len() == 1 {
        io::stdout().write_all(json)?;
        return Ok(());
    }
    let mut cars: Vec<Value> = serde_json::from_slice(json)?;
    let game = Path::new(
        args.get(1)
            .ok_or(crate::tr("Укажите папку Game", "Specify a Game folder"))?,
    );
    match cmd {
        "list" if args.len() == 3 => {
            labels::resolve(game, args[2].to_str().unwrap_or(""), &mut cars)?;
            serde_json::to_writer(io::stdout().lock(), &cars)?;
        }
        "mesh" if args.len() == 3 => {
            let code = args[2].to_str().unwrap_or("");
            let c = cars
                .iter()
                .find(|c| c["code"] == code)
                .ok_or(crate::tr("Неизвестный автомобиль", "Unknown vehicle"))?;
            let mut stream = BufWriter::new(io::stdout().lock());
            model::Cars::open(game)?.model(c, false, &mut stream)?;
            stream.flush()?;
        }
        "parts" | "part" if args.len() == if cmd == "part" { 4 } else { 3 } => {
            let code = args[2].to_str().unwrap_or("");
            let car = cars.iter().find(|c| c["code"] == code)
                .ok_or(tr("Неизвестный автомобиль", "Unknown vehicle"))?;
            let mut reader = model::Cars::open(game)?;
            let mut stream = BufWriter::new(io::stdout().lock());
            if cmd == "parts" {
                let mut parts = reader.accessories(car)?;
                body_parts::capabilities(code, &mut parts);
                serde_json::to_writer(&mut stream, &parts)?;
            } else {
                let id = args[3].to_str().ok_or("Invalid part")?;
                reader.accessory(car, id, &mut stream)?;
            }
            stream.flush()?;
        }
        "publish" if args.len() == 3 => publish(game, Path::new(&args[2]), &cars)?,
        _ => return Err("VinylBridge: list | mesh GAME code | parts GAME code | part GAME code id | publish GAME folder".into()),
    }
    Ok(())
}
fn main() {
    if let Err(e) = run() {
        eprintln!("{e}");
        std::process::exit(1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn catalog_has_valid_references() {
        let cars: Vec<Value> = serde_json::from_slice(include_bytes!("vehicles.json")).unwrap();
        assert_eq!(cars.len(), 147);
        let mut codes = HashSet::new();
        let mut items = HashSet::new();
        for c in &cars {
            assert!(codes.insert(c["code"].as_str().unwrap()));
            for field in ["titleKey", "body", "high", "specKey", "stylesKey"] {
                assert_ne!(hex(&c[field]).unwrap(), 0);
            }
            assert!(c.get("title").is_none());
            let slots = c["slots"].as_array().unwrap();
            assert!(!slots.is_empty());
            for s in slots {
                for field in [
                    "nameKey", "groupKey", "mid", "item", "feature", "style", "spec",
                ] {
                    assert_ne!(hex(&s[field]).unwrap(), 0);
                }
                assert!(s.get("name").is_none());
                assert!(items.insert(hex(&s["mid"]).unwrap()));
            }
        }
        assert_eq!(items.len(), 1865);
    }
    #[test]
    fn generation_ids_cannot_be_paths() {
        assert!(guid("0123456789abCDef0123456789abcdef"));
        for bad in [
            "",
            "../../",
            "0000000000000000000000000000000/",
            "abcdef",
            "0000000000000000000000000000000g",
        ] {
            assert!(!guid(bad));
        }
    }
}
