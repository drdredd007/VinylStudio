mod insert;
pub(crate) mod market;
use super::{Res, Work, hex, vf};
use or_io::{
    container::rpf::{Gta6Mount, GtaViKeys, open_at, rpf9::gta6_patch::*},
    meta::binary::rbm::gta6,
};
use std::{
    collections::{BTreeMap, HashMap},
    fs::File,
    io::{self, Read, Seek, SeekFrom},
    path::Path,
};
struct Mounted<'a> {
    file: File,
    layer: &'a vf::Layer,
}
impl Read for Mounted<'_> {
    fn read(&mut self, out: &mut [u8]) -> io::Result<usize> {
        let pos = self.file.stream_position()?;
        let n = self.file.read(out)?;
        self.layer.apply(pos, &mut out[..n]);
        Ok(n)
    }
}
impl Seek for Mounted<'_> {
    fn seek(&mut self, whence: SeekFrom) -> io::Result<u64> {
        self.file.seek(whence)
    }
}
const BASE: u64 = 145514496;
const MENU: u32 = 0x46268fee;
const VICE_AUTO: u64 = 1 << 10;
const VICE_VINYL: u64 = 1 << 40;

// Vice Vinyl can hide the editable-livery menu even when the item is on
// sale there. Keep the donor shops and include Vice Auto, where the Comet
// has stock Customizable Liveries. Don't change the original donor row.
fn workshop_mask(stock: u64) -> u64 {
    stock | VICE_AUTO | VICE_VINYL
}

#[cfg(test)]
#[test]
fn editable_liveries_reach_vice_auto_and_keep_their_shops() {
    // Comet Retro's first template is sold at 0x4. Its other six
    // customizable cards sold at Vice Auto use 0x400.
    assert_eq!(workshop_mask(0x4), 0x100_0000_0404);
    assert_eq!(workshop_mask(0x400), 0x100_0000_0400);
    let cars: Vec<serde_json::Value> =
        serde_json::from_slice(include_bytes!("vehicles.json")).unwrap();
    for car in cars {
        for slot in car["slots"].as_array().unwrap() {
            let donor = slot["mask"].as_u64().unwrap();
            let mask = workshop_mask(donor);
            assert_eq!(mask & donor, donor);
            assert_ne!(mask & 0x400, 0);
            assert_eq!(workshop_mask(mask), mask);
        }
    }
}

const GLOBAL: u32 = 662;
const TEMPLATE: u32 = 468;
const SIZES: [usize; 6] = [24, 20, 20, 20, 4, 4];
fn u32at(a: &[u8], i: usize) -> u32 {
    u32::from_le_bytes(a[i..i + 4].try_into().unwrap())
}
fn u64at(a: &[u8], i: usize) -> u64 {
    u64::from_le_bytes(a[i..i + 8].try_into().unwrap())
}
fn put(a: &mut [u8], i: usize, v: u32) {
    a[i..i + 4].copy_from_slice(&v.to_le_bytes())
}
fn wide(a: &mut [u8], i: usize, v: u64) {
    a[i..i + 8].copy_from_slice(&v.to_le_bytes())
}
#[derive(Default)]
struct Schema {
    blocks: Vec<(usize, usize)>,
    mods: HashMap<u32, usize>,
    features: HashMap<u32, usize>,
    diffuse_features: HashMap<u32, usize>,
    cars: HashMap<u32, usize>,
    style: HashMap<u32, usize>,
    body: Option<u64>,
}
impl Schema {
    fn read(bytes: &[u8]) -> Res<Self> {
        let mut t = Self::default();
        for b in &gta6::read_model(bytes, &[])?.data_blocks {
            let pos = b.data_addr as usize & 0x0fff_ffff;
            let n = b.data.len();
            if pos + n > bytes.len() {
                return Err(crate::tr("Размер таблицы изменился", "Table size changed").into());
            }
            t.blocks.push((pos, n));
            let (size, dest) = match b.data_type {
                0x78814510 => (208, &mut t.cars),
                0x0caef606 => (72, &mut t.mods),
                0x44cc9d8c => (40, &mut t.features),
                insert::DIFFUSE => (48, &mut t.diffuse_features),
                0xb07176ab => (208, &mut t.style),
                0xf14244fd => {
                    if n >= 16 {
                        t.body = Some(u64at(bytes, pos + 8))
                    }
                    continue;
                }
                _ => continue,
            };
            if n % size != 0 {
                return Err(
                    crate::tr("Другая структура записи", "Unexpected record structure").into(),
                );
            }
            for p in (pos..pos + n).step_by(size) {
                dest.insert(u32at(bytes, p + 8), p);
            }
        }
        Ok(t)
    }
    fn span(&self, d: &[u8], p: usize, stride: usize) -> Res<std::ops::Range<usize>> {
        let n = u32at(d, p) as usize;
        if n == 0 {
            return Ok(0..0);
        }
        let q = u64at(d, p + 8) as usize;
        let (base, size) = self
            .blocks
            .get((q & 0xfffff).wrapping_sub(1))
            .ok_or(crate::tr("Недопустимый указатель", "Invalid pointer"))?;
        let off = q >> 20;
        if n > u32at(d, p + 4) as usize || off + n * stride > *size {
            return Err(
                crate::tr("Указатель за пределами таблицы", "Pointer outside table").into(),
            );
        }
        Ok(base + off..base + off + n * stride)
    }
    fn product(&self, d: &mut [u8], w: &Work, edit: bool) -> Res<()> {
        let slot = |s: &str| hex(&w.slot[s]).map(|v| v as u32);
        let mid = slot("mid")?;
        let feature = slot("feature")?;
        let &c = self
            .cars
            .get(&slot("spec")?)
            .ok_or(crate::tr("Нет локальной модели", "Local vehicle not found"))?;
        let &m = self
            .mods
            .get(&mid)
            .ok_or(crate::tr("Нет карточки", "Card not found"))?;
        let &f = self
            .features
            .get(&feature)
            .ok_or(crate::tr("Нет варианта окраски", "Livery option not found"))?;
        if u64at(d, c + 24) != hex(&w.car["body"])?
            || !self
                .span(d, c + 40, 4)?
                .step_by(4)
                .any(|p| u32at(d, p) == mid)
            || u32at(d, m + 12) != MENU
            || u32at(d, m + 16) != slot("item")?
            || u32at(d, m + 24) != slot("category")?
            || self
                .span(d, m + 48, 4)?
                .step_by(4)
                .next()
                .map(|p| u32at(d, p))
                != Some(feature)
            || u32at(d, f + 16) != slot("style")?
            || u32at(d, f + 28) != 1
            || u64at(d, m + 64) != w.slot["mask"].as_u64().unwrap()
        {
            return Err(format!(
                "{} {} / {}",
                crate::tr(
                    "Условия продажи изменились для",
                    "Purchase conditions changed for"
                ),
                w.car["code"],
                w.slot["mid"]
            )
            .into());
        }
        let mask = u64at(d, m + 64);
        if edit {
            wide(d, m + 64, workshop_mask(mask));
        }
        Ok(())
    }
}
struct Preset {
    head: Vec<u8>,
    tables: Vec<Vec<u8>>,
}
impl Preset {
    fn new(data: &[u8], primary: bool) -> Res<Self> {
        let t = Schema::read(data)?;
        let &p = t
            .style
            .get(&if primary { 0x4386fccc } else { 0x819c56aa })
            .ok_or(crate::tr(
                "Нет образца материала",
                "Missing reference material",
            ))?;
        let mut head = data[p..p + 208].to_vec();
        let mut tables = Vec::new();
        for (k, size) in SIZES.iter().enumerate() {
            let seq = &data[t.span(data, p + 56 + k * 16, *size)?];
            if seq.len() != 32 * size {
                return Err(crate::tr("Неверная палитра", "Invalid palette").into());
            }
            tables.push(seq.to_vec());
        }
        if u32at(&tables[1], if primary { 4 } else { 324 }) != 0xfeca9f48 {
            return Err(crate::tr("Не найден цветной материал", "Missing colour material").into());
        }
        if !primary {
            // Control map 2, material 16. Use body paint as the lower layer
            // and the linked diffuse texture as the upper layer. Forcing the
            // preset at +152 makes even transparent pixels use palette white.
            put(&mut head, 152, 0);
            put(&mut head, 156, 1 << 16);
            put(&mut head, 160, 1 << 16);
        }
        Ok(Self { head, tables })
    }
    fn apply(&self, t: &Schema, data: &mut [u8], w: &Work) -> Res<()> {
        let style = hex(&w.slot["style"])? as u32;
        let &p = t
            .style
            .get(&style)
            .ok_or(crate::tr("Нет указанного шаблона", "Missing template"))?;
        if t.body != Some(hex(&w.car["body"])?) {
            return Err(crate::tr(
                "Кузов не совпадает с проектом",
                "Body does not match project",
            )
            .into());
        }
        // Do not transplant resource pointers or alter other variants.
        for (k, size) in SIZES.iter().enumerate() {
            let span = t.span(data, p + 56 + k * 16, *size)?;
            if span.is_empty() && k >= 4 {
                continue;
            }
            if span.len() != self.tables[k].len() {
                return Err(crate::tr(
                    "Другой размер массива материалов",
                    "Unexpected material array size",
                )
                .into());
            }
            for &other in t.style.values() {
                if other != p && t.span(data, other + 56 + k * 16, *size)? == span {
                    return Err(crate::tr(
                        "Общая палитра с другим вариантом",
                        "Palette shared with another variant",
                    )
                    .into());
                }
            }
            data[span].copy_from_slice(&self.tables[k]);
        }
        data[p + 16..p + 56].copy_from_slice(&self.head[16..56]);
        data[p + 152..p + 208].copy_from_slice(&self.head[152..208]);
        wide(data, p + if w.primary { 16 } else { 24 }, w.keys[0]);
        wide(data, p + 32, w.keys[1]);
        Ok(())
    }
}

// Older SAMURAI overlays reuse the first palette by pointing two style
// headers at the same rows. Restore the second header's original storage,
// copying the active values so both styles remain unchanged.
fn independent_palette(body: &mut [u8], stock: &[u8], schema: &Schema) -> Res<()> {
    let Some(&to) = schema.style.get(&0xa696d487) else {
        return Ok(());
    };
    let Some(&from) = schema.style.get(&0x4386fccc) else {
        return Ok(());
    };
    if body.len() != stock.len() {
        return Err("Incompatible SAMURAI palette".into());
    }
    for (i, size) in SIZES.iter().enumerate() {
        let field = 56 + 16 * i;
        let dst = to + field;
        if body[dst..dst + 16] == stock[dst..dst + 16] {
            continue;
        }
        let src = from + field;
        if body[dst..dst + 16] != stock[src..src + 16] {
            return Err("Unexpected SAMURAI palette alias".into());
        }
        let current = schema.span(body, dst, *size)?;
        let original = schema.span(stock, dst, *size)?;
        if current.len() != original.len() || body[original.clone()] != stock[original.clone()] {
            return Err("Conflicting SAMURAI material data".into());
        }
        body.copy_within(current, original.start);
        body[dst..dst + 16].copy_from_slice(&stock[dst..dst + 16]);
    }
    Ok(())
}

// Expanded directories can cross compressed pages. If the first layout
// exceeds a page's fixed budget, try packing into the tightest regions
// from the *same* original body. Both layouts carry the full design set.
fn plan_table(
    file: &mut File,
    keys: &GtaViKeys,
    entry: u32,
    body: Vec<u8>,
    schema: Option<&Schema>,
    apply: impl Fn(&mut [u8], insert::Placement) -> Res<()>,
) -> Res<(BodyPatch, PatchPlan)> {
    let backup = (entry != GLOBAL
        && schema.is_some_and(|s| !s.cars.is_empty() && s.diffuse_features.is_empty()))
    .then(|| body.clone());
    let mut patch = BodyPatch {
        base: BASE,
        entry,
        body,
    };
    apply(&mut patch.body, insert::Placement::First)?;
    let mut plan = plan_patch_with(file, keys, &patch, 32 << 20, &mut |_, _| true);
    if let (Err(PatchRefusal::ChunkDoesNotFit { .. }), Some(mut copy)) = (&plan, backup) {
        apply(&mut copy, insert::Placement::Tight)?;
        if copy != patch.body {
            patch.body = copy;
            plan = plan_patch_with(file, keys, &patch, 32 << 20, &mut |_, _| true);
        }
    }
    Ok((patch, plan?))
}

pub fn publish(game: &Path, out: &Path, works: &[Work], comet: Option<&Path>) -> Res<()> {
    let path = game.join(vf::TARGETS[0]);
    let mut file = File::open(&path)?;
    let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
        .ok_or(crate::tr(
            "Не найдена локальная установка",
            "Local installation not found",
        ))?;
    let mount = Gta6Mount {
        base: BASE,
        archive: open_at(&mut file, BASE, &keys)?,
    };
    let row = |w: &Work, s: &str| w.car[s].as_u64().unwrap() as u32;
    let mut entries = BTreeMap::new();
    entries.insert(GLOBAL, 0x6c515f365f7bdf08);
    if crate::card::cards(works).next().is_some() {
        entries.insert(1127, 0x630d3cfc6b4e593e);
        entries.insert(1470, 0xd5ad9b21ad36303a);
    }
    for w in works {
        entries.insert(row(w, "specEntry"), hex(&w.car["specKey"])?);
        entries.insert(row(w, "stylesEntry"), hex(&w.car["stylesKey"])?);
    }
    if mount
        .archive
        .entries
        .get(TEMPLATE as usize)
        .map(|row| row.name64)
        != Some(0xdf6268ae72940340)
        || mount
            .archive
            .entries
            .get(insert::DONOR as usize)
            .map(|row| row.name64)
            != Some(0xee25a0a7476388b6)
    {
        return Err(crate::tr("Другой каталог мастерской", "Unexpected workshop catalogue").into());
    }
    let basis = read_row_by_chunks(&mount, &mut file, &keys, TEMPLATE)?;
    let materials = [Preset::new(&basis, false)?, Preset::new(&basis, true)?];
    let donor = insert::Source::read(&read_row_by_chunks(
        &mount,
        &mut file,
        &keys,
        insert::DONOR,
    )?)?;
    let mut shared = HashMap::new();
    let mut build = |dir: &Path, sam: Option<&Path>| -> Res<()> {
        let mut list = entries.clone();
        if sam.is_some() {
            list.insert(insert::DONOR, 0xee25a0a7476388b6);
            list.insert(TEMPLATE, 0xdf6268ae72940340);
        }
        let overlay = sam.map(|s| vf::Layer::load(s, game, 0)).transpose()?;
        let mut layered = if let Some(layer) = &overlay {
            Some(Mounted {
                file: File::open(&path)?,
                layer,
            })
        } else {
            None
        };
        let mut edits = Vec::new();
        let mut check = Vec::new();
        for (&entry, &id) in &list {
            if mount.archive.entries.get(entry as usize).map(|e| e.name64) != Some(id) {
                return Err(crate::tr(
                    "Другая версия данных автомобилей",
                    "Unsupported vehicle data version",
                )
                .into());
            }
            if let Some((parts, h)) = shared.get(&entry) {
                let parts: &Vec<(u64, Vec<u8>)> = parts;
                edits.extend(parts.iter().cloned());
                check.push((entry, *h));
                continue;
            }
            let body = match &mut layered {
                Some(layer) => read_row_by_chunks(&mount, layer, &keys, entry)?,
                None => read_row_by_chunks(&mount, &mut file, &keys, entry)?,
            };
            let schema = (!matches!(entry, 1127 | 1470))
                .then(|| Schema::read(&body))
                .transpose()?;
            let (patch, plan) = plan_table(
                &mut file,
                &keys,
                entry,
                body,
                schema.as_ref(),
                |body, placement| {
                    let Some(t) = &schema else {
                        return insert::categories(body, works, entry)
                            .map_err(|e| format!("Category {entry} • {e}").into());
                    };
                    if entry == TEMPLATE
                        && sam.is_some()
                        && crate::card::cards(works).next().is_some()
                    {
                        independent_palette(body, &basis, t)?;
                    }
                    insert::apply(entry, body, t, works, &materials, &donor, placement).map_err(
                        |e| format!("{} {entry} • {e}", crate::tr("Таблица", "Table")).into(),
                    )
                },
            )?;
            let h = blake3::hash(&patch.body);
            let parts = plan.comet_ranges().to_vec();
            edits.extend(parts.iter().cloned());
            check.push((entry, h));
            if sam.is_none()
                && comet.is_some()
                && !matches!(entry, insert::DONOR | TEMPLATE | GLOBAL)
            {
                shared.insert(entry, (parts, h));
            }
        }
        let layer = vf::build(dir, game, 0, edits)?;
        let mut reader = Mounted {
            file: File::open(&path)?,
            layer: &layer,
        };
        let verified = Gta6Mount {
            base: BASE,
            archive: open_at(&mut reader, BASE, &keys)?,
        };
        for (entry, hash) in check {
            let actual = read_row_by_chunks(&verified, &mut reader, &keys, entry)?;
            if blake3::hash(&actual) != hash {
                return Err(crate::tr(
                    "Не удалось проверить результат сборки мастерской",
                    "Workshop verification failed",
                )
                .into());
            }
        }
        Ok(())
    };
    println!(
        "{}",
        crate::tr("Мастерская • обычный запуск", "Workshop • standard launch")
    );
    build(out, None)?;
    if comet.is_some() {
        println!(
            "{}",
            crate::tr(
                "Мастерская • совместимость с SAMURAI",
                "Workshop • SAMURAI compatibility"
            )
        );
        build(&out.join("comet"), comet)?;
    }
    Ok(())
}
