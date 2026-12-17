//! Resolve references using the installation selected by the user.
//! The source tree contains no extracted dictionaries or mesh buffers.
use super::{Res, hex};
use or_io::container::rpf::{Gta6Mount, GtaViKeys, open_at};
use serde_json::Value;
use std::{collections::HashMap, fs::File, path::Path};

pub const EN: u64 = 18_735_104;
pub const RU: u64 = 142_135_296;
pub const PRODUCTS: u64 = 0x78e15e94a3da6455;
const VEHICLES: u64 = 0x0691181643bace08;

pub fn resolve(game: &Path, lang: &str, cars: &mut [Value]) -> Res<()> {
    let base = match lang {
        "ru" => RU,
        "en" => EN,
        _ => return Err("Language must be en or ru".into()),
    };
    let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
        .ok_or("Select a compatible installation")?;
    let mut source = File::open(game.join("data.rpf"))?;
    let mount = Gta6Mount {base, archive: open_at(&mut source, base, &keys)?};
    let mut labels = HashMap::new();
    for table in [VEHICLES, PRODUCTS] {
        let entry = mount.archive.entries.iter().find(|e| e.name64 == table)
            .ok_or("This build does not have a supported vehicle dictionary")?;
        let data = if entry.cipher.is_some() {
            mount.read_entry_decrypted(&mut source, entry, &keys)?
        } else {
            mount.read_entry(&mut source, entry)?
        };
        let (dict, _) = or_io::gta6::text::read(&data)?;
        for (key, text) in dict.texts() {
            labels.insert(key, text.trim().to_owned());
        }
    }
    let label = |key: &Value| -> Res<Value> {
        let key = hex(key)? as u32;
        let text = labels.get(&key).ok_or_else(|| format!("Missing vehicle label {key:08x}"))?;
        Ok(Value::String(text.clone()))
    };
    for c in cars {
        c["title"] = label(&c["titleKey"])?;
        for s in c["slots"].as_array_mut().ok_or("Missing livery references")? {
            s["name"] = label(&s["nameKey"])?;
            s["group"] = label(&s["groupKey"])?;
        }
    }
    Ok(())
}
