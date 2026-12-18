mod card;
mod labels;
mod model;
mod pack;
mod panels;
mod texture;
mod vf;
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
    card: Option<card::Card>,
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
fn publish(game: &Path, dir: &Path, sam: &Path, cars: &[Value]) -> Res<()> {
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
    let mut distinct = HashSet::new();
    let mut ids = HashSet::new();
    let mut work = vec![];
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
        let separate = item["mid"] == "new";
        if separate != item.get("token").is_some_and(|x| !x.is_null()) {
            return Err(tr(
                "Номер карточки не совпадает с проектом",
                "Card mode and ID mismatch",
            )
            .into());
        }
        let slot = car["slots"]
            .as_array()
            .unwrap()
            .iter()
            .find(|s| separate || s["mid"] == item["mid"])
            .ok_or(crate::tr("Недоступная карточка", "Unavailable card"))?;
        let primary = item["primary"].as_bool().unwrap_or(false);
        let card = card::Card::from_work(item, slot)?;
        if card.is_some() && (primary || &car["slots"][0] != slot) {
            return Err(tr(
                "Неверный шаблон новой карточки",
                "Invalid new card template",
            )
            .into());
        }
        if card.is_none() && !distinct.insert((hex(&car["body"])?, hex(&slot["style"])?)) {
            return Err(
                crate::tr("Эта окраска уже занята", "This livery is already in use").into(),
            );
        }
        let image = fs::read(dir.join("images").join(format!("{id}.png")))?;
        if image.len() < 32 || image.len() > 24 << 20 || image[16..24] != [0, 0, 8, 0, 0, 0, 8, 0] {
            return Err(
                crate::tr("Неверное разрешение текстуры", "Invalid texture resolution").into(),
            );
        }
        let mut hasher = blake3::Hasher::new();
        hasher.update(id.as_bytes());
        hasher.update(&image);
        let k = u64::from_le_bytes(hasher.finalize().as_bytes()[..8].try_into()?)
            & 0x0000fffffffffffc
            | 0xfff6000000000001;
        work.push(Work {
            id,
            car,
            slot,
            primary,
            card,
            keys: [k, k + 2],
        })
    }
    let comet = sam.is_dir().then_some(sam);
    if let Some(s) = comet {
        vf::Layer::load(s, game, 1)?;
    }
    let expanded = card::cards(&work).next().is_some();
    if expanded {
        pack::market::publish(game, dir, &mut work)?;
    }
    texture::publish(game, dir, &work, comet)?;
    pack::publish(game, dir, &work, comet)?;
    let mut receipt = vec![
        if expanded { "VINYL2" } else { "VINYL1" }.to_string(),
        gid.to_string(),
        footer(dir, 0)?,
        footer(dir, 2)?,
    ];
    if let Some(s) = comet {
        receipt.push(footer(&dir.join("comet"), 0)?);
        for j in 0..3 {
            receipt.push(footer(s, j)?)
        }
    } else {
        receipt.extend(vec!["-".to_string(); 4]);
    }
    if expanded {
        receipt.push(footer(dir, 3)?);
        receipt.push(footer(dir, 4)?);
    }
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
        "publish" if args.len() == 4 => {
            publish(game, Path::new(&args[2]), Path::new(&args[3]), &cars)?
        }
        _ => return Err("VinylBridge: list | mesh GAME code | publish GAME folder samurai".into()),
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
