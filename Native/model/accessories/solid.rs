//! A solid colour targets one panel of an installed option. A matching
//! COLOR0 alone is insufficient: trim can share its index, and a selector
//! can also pick up material on a different accessory fitted at the same time.
use super::{
    ATTACHMENTS, Cars, HashMap, LOCAL_PAINT, Part, Res, VEHICLE_PAINT, Value, gta6, hex,
    name_hash64, read_drawable_with_bound, stated_model_name, surface,
};
use or_io::{
    gta6::{
        hash::name_hash32,
        headerless::{Drawable, Shader},
    },
    meta::binary::rbm::schema::RbmModel,
};
use std::{collections::HashSet, time::SystemTime};

const SLOT: u32 = 0x8cb81681; // Spoiler
const FEATURE: u32 = 0x86fb935f; // Spoiler Blade Respray
const PANEL: u8 = 113;
const SHELL: u8 = 207;
const LOW_PAINT: u32 = 0x476ac73a;
const MOD: u32 = 0x0caef606;
const SPEC: u32 = 0x78814510;

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct SolidBinding {
    pub mid: u32,
    pub element: u32,
    pub slot: u32,
    pub feature: u32,
    pub panel: u8,
    pub group: String,
}

type Bindings = HashMap<String, SolidBinding>;

// A Cars instance belongs to a single installation. Drop both the global
// catalogue and the last car's verdict on any change to either input file.
#[derive(Default)]
pub(crate) struct Cache {
    stamp: Option<[(u64, SystemTime); 2]>,
    global: Option<Registry>,
    last: Option<(Value, Bindings)>,
}

struct Registry {
    mods: HashMap<u32, bool>, // true if the global option installs geometry
    elements: HashSet<u32>,
}

fn word(d: &[u8], at: usize) -> u32 {
    u32::from_le_bytes(d[at..at + 4].try_into().unwrap())
}

fn wide(d: &[u8], at: usize) -> u64 {
    u64::from_le_bytes(d[at..at + 8].try_into().unwrap())
}

fn list<'a>(model: &'a RbmModel, desc: &[u8], kind: u32, stride: usize) -> Option<&'a [u8]> {
    let count = word(desc, 0) as usize;
    if count == 0 {
        return Some(&[]);
    }
    let pointer = wide(desc, 8) as usize;
    let block = model.data_blocks.get((pointer & 0xfffff).checked_sub(1)?)?;
    let off = pointer >> 20;
    if block.data_type != kind || off % stride != 0 || count > word(desc, 4) as usize {
        return None;
    }
    block
        .data
        .get(off..off.checked_add(count.checked_mul(stride)?)?)
}

fn ids<'a>(model: &'a RbmModel, desc: &[u8]) -> Option<impl Iterator<Item = u32> + 'a> {
    Some(
        list(model, desc, 0x4a, 4)?
            .chunks_exact(4)
            .map(|p| word(p, 0)),
    )
}

// Reject duplicate names and dangling or multiply registered definitions.
// The top-level directory consists of RBM block/offset pairs, not file offsets.
struct Table<'a> {
    model: &'a RbmModel,
    registered: HashSet<u64>,
}

impl<'a> Table<'a> {
    fn new(model: &'a RbmModel) -> Option<Self> {
        let root = model
            .data_blocks
            .get(model.root_block_id.checked_sub(1)? as usize)?;
        let refs = list(model, root.data.get(40..56)?, 7, 8)?;
        let registered: HashSet<_> = refs.chunks_exact(8).map(|p| wide(p, 0)).collect();
        (registered.len() == refs.len() / 8).then_some(Self { model, registered })
    }

    fn rows(&self, kind: u32, size: usize) -> Option<HashMap<u32, &'a [u8]>> {
        let mut result = HashMap::new();
        for (i, b) in self
            .model
            .data_blocks
            .iter()
            .enumerate()
            .filter(|(_, b)| b.data_type == kind)
        {
            if b.data.len() % size != 0 {
                return None;
            }
            for (j, row) in b.data.chunks_exact(size).enumerate() {
                let ptr = ((j * size) as u64) << 20 | (i + 1) as u64;
                if !self.registered.contains(&ptr) || result.insert(word(row, 8), row).is_some() {
                    return None;
                }
            }
        }
        Some(result)
    }
}

impl Registry {
    fn read(bytes: &[u8]) -> Option<Self> {
        let model = gta6::read_model(bytes, &[]).ok()?;
        let t = Table::new(&model)?;
        let targets = t.rows(0x6225734f, 40)?;
        let row = targets.get(&FEATURE)?;
        if word(row, 16) != 0x18e75781
            || word(row, 20) != 2
            || list(&model, &row[24..], 0x11, 1)? != [PANEL]
        {
            return None;
        }
        let mods = t
            .rows(MOD, 72)?
            .into_iter()
            .map(|(id, r)| (id, word(r, 32) != 0))
            .collect();
        let elements = t.rows(ATTACHMENTS, 48)?.into_keys().collect();
        Some(Self { mods, elements })
    }
}

struct Plan {
    /// All stock pieces except assets confined to the mutually exclusive
    /// spoiler slot. Unreferenced or shared assets remain in the audit.
    coexist: HashSet<u64>,
    candidates: Vec<(String, SolidBinding)>,
}

impl Plan {
    fn read(model: &RbmModel, registry: &Registry, car: &Value, parts: &[Part]) -> Option<Self> {
        let t = Table::new(model)?;
        let cars = t.rows(SPEC, 208)?;
        let mods = t.rows(MOD, 72)?;
        let elements = t.rows(ATTACHMENTS, 48)?;
        let body = hex(&car["body"]).ok()?;
        let spec = u32::try_from(hex(&car["slots"][0]["spec"]).ok()?).ok()?;
        if wide(cars.get(&spec)?, 24) != body
            || name_hash64(car["code"].as_str()?.as_bytes()) != body
        {
            return None;
        }
        let mut usable = HashSet::new();
        let mut other = HashSet::new();
        for (id, row) in cars {
            for mid in ids(model, &row[40..])? {
                if id != spec {
                    other.insert(mid);
                    continue;
                }
                if !usable.insert(mid) {
                    return None;
                }
                // A global part with geometry, or an unknown part, cannot be
                // audited from the car's own archive. Do not promise isolation.
                match (mods.contains_key(&mid), registry.mods.get(&mid)) {
                    (true, None) | (false, Some(false)) => {}
                    _ => return None,
                }
            }
        }
        let mut parents: HashMap<u32, Vec<u32>> = HashMap::new();
        for (&mid, row) in &mods {
            for element in ids(model, &row[32..])? {
                if !elements.contains_key(&element) || registry.elements.contains(&element) {
                    return None;
                }
                parents.entry(element).or_default().push(mid);
            }
        }
        let mut coexist = HashSet::new();
        let mut unique = HashMap::new();
        let mut repeated = HashSet::new();
        for (&element, row) in &elements {
            let asset = wide(row, 32);
            if unique.insert(asset, element).is_some() {
                repeated.insert(asset);
            }
            if parents
                .get(&element)
                .is_none_or(|pp| pp.iter().any(|mid| word(mods[mid], 12) != SLOT))
            {
                coexist.insert(asset);
            }
        }
        coexist.remove(&body);
        let mut candidates = Vec::new();
        for part in parts.iter().filter(|p| p.group == "spoiler") {
            let stem = part.fragment.strip_suffix("_hi")?;
            let asset = name_hash64(stem.as_bytes());
            let element = *unique.get(&asset)?;
            let Some([mid]) = parents.get(&element).map(Vec::as_slice) else {
                continue;
            };
            let row = mods[mid];
            let mount = elements[&element];
            if asset == body
                || repeated.contains(&asset)
                || !usable.contains(mid)
                || other.contains(mid)
                || *mid != name_hash32(stem.as_bytes())
                || word(row, 12) != SLOT
                || word(row, 16) == 0
                || wide(row, 64) == 0
                || word(row, 32) != 1
                || word(mount, 12) != part.bone
                || word(mount, 16) != 0
                || mount[43] != 2
                || ids(model, &row[48..])?.filter(|&n| n == FEATURE).count() != 1
            {
                continue;
            }
            candidates.push((
                part.id.clone(),
                SolidBinding {
                    mid: *mid,
                    element,
                    slot: SLOT,
                    feature: FEATURE,
                    panel: PANEL,
                    group: part.group.to_owned(),
                },
            ));
        }
        Some(Self {
            coexist,
            candidates,
        })
    }
}

// High and middle files use the detailed paint shader. The second middle
// level and the low file use its simplified variant. Compare every bound
// texture and shader parameter against the matching stock body file.
const FILES: [(&str, &[u32]); 3] = [
    ("_hi", &[VEHICLE_PAINT]),
    ("_mid", &[VEHICLE_PAINT, LOW_PAINT]),
    ("", &[LOW_PAINT]),
];

fn channel(g: &or_io::gta6::headerless::Geometry, slot: u8) -> Option<&[[f32; 4]]> {
    let mut colours = g.vertices.colours.iter().filter(|v| v.0 == slot);
    match colours.next() {
        Some((_, a)) if a.len() == g.vertex_count as usize && colours.next().is_none() => Some(a),
        None if !g.channels.iter().any(|c| c.index == slot) => Some(&[]),
        _ => None,
    }
}

fn alpha(c: &[f32; 4]) -> Option<u8> {
    let n = c[3] * 255.;
    ((0.0..=255.).contains(&n) && (n - n.round()).abs() < 1e-4).then(|| n.round() as u8)
}

fn clear(model: &Drawable, levels: usize) -> Option<()> {
    for (i, slot) in model.levels.iter().enumerate() {
        if slot.is_some() != (i < levels) {
            return None;
        }
        for m in slot.iter().flatten() {
            for g in &m.geometries {
                let g = g.as_ref().ok()?;
                for v in channel(g, 24)? {
                    if alpha(v)? == PANEL {
                        return None;
                    }
                }
            }
        }
    }
    Some(())
}

fn paint_side(panel: u8, material: u8, shader: u32, required: u32) -> Option<bool> {
    let selected = panel == PANEL;
    let paint = if shader == LOW_PAINT {
        VEHICLE_PAINT
    } else {
        shader
    };
    let preview = surface("spoiler", paint, panel, material) == LOCAL_PAINT;
    if selected != preview || selected != (material == SHELL) || (selected && shader != required) {
        return None;
    }
    Some(selected)
}

fn consistent(model: &Drawable, required: &[u32], body: &[Shader]) -> Option<()> {
    for (i, slot) in model.levels.iter().enumerate() {
        if slot.is_some() != (i < required.len()) {
            return None;
        }
        let Some(level) = slot else { continue };
        let mut found = false;
        for m in level {
            for g in &m.geometries {
                let g = g.as_ref().ok()?;
                let shader = model.shaders.get(g.shader as usize)?;
                let a = channel(g, 24)?;
                let b = channel(g, 25)?;
                if a.len() != g.vertex_count as usize || a.len() != b.len() {
                    return None;
                }
                let mut selected = Vec::with_capacity(a.len());
                for (u, v) in a.iter().zip(b) {
                    selected.push(paint_side(
                        alpha(u)?,
                        alpha(v)?,
                        shader.name_hash,
                        required[i],
                    )?);
                }
                if selected.contains(&true)
                    && (!m.in_main_view()
                        || !body.contains(shader)
                        || g.positions.as_ref().ok()?.len() != a.len()
                        || g.vertices.normals.len() != a.len())
                {
                    return None;
                }
                for &[a, b, c] in &g.triangles {
                    let first = selected.get(a as usize)?;
                    if first != selected.get(b as usize)? || first != selected.get(c as usize)? {
                        return None;
                    }
                    found |= *first;
                }
            }
        }
        if !found {
            return None;
        }
    }
    Some(())
}

impl Cars {
    fn stamp(&self) -> Option<[(u64, SystemTime); 2]> {
        let files = [self.source.metadata().ok()?, self.packs.metadata().ok()?];
        Some([
            (files[0].len(), files[0].modified().ok()?),
            (files[1].len(), files[1].modified().ok()?),
        ])
    }

    fn audit_solid(
        &mut self,
        car: &Value,
        parts: &[Part],
        spec: &RbmModel,
        high: (&[u8], &[u8]),
    ) -> Option<Bindings> {
        if self.solid.global.is_none() {
            let bytes = self.table_data(1470, 0xd5ad9b21ad36303a).ok()?;
            self.solid.global = Registry::read(&bytes);
        }
        let plan = Plan::read(spec, self.solid.global.as_ref()?, car, parts)?;
        if plan.candidates.is_empty() {
            return None;
        }
        let mut names = HashMap::new();
        for (i, e) in self.current.as_ref()?.archive.entries.iter().enumerate() {
            names
                .entry(e.name64)
                .and_modify(|v| *v = usize::MAX)
                .or_insert(i);
        }
        let mount = self.current.as_ref()?;
        let keys = &self.keys;
        let path = self.packs.with_file_name("levels.rpf");
        let read = |file: &mut std::fs::File, key: u64| -> Option<(String, Drawable)> {
            let (bytes, split) = Cars::geometry_at(file, mount, keys, *names.get(&key)?).ok()?;
            let (v, p) = bytes.split_at(split);
            let name = stated_model_name(v).ok()?;
            if name_hash64(name.as_bytes()) != key {
                return None;
            }
            Some((name, read_drawable_with_bound(v, Some(p)).ok()?.drawable))
        };
        // Most cars have dozens of optional parts. Use independent read-only
        // file positions for the side checks, sharing one parsed archive.
        let mut extras: Vec<_> = plan.coexist.into_iter().collect();
        extras.sort_unstable_by_key(|key| names.get(key).copied());
        let workers = std::thread::available_parallelism()
            .map_or(1, usize::from)
            .min(4);
        let inspect = |chunk: &[u64]| -> Option<()> {
            let mut file = std::fs::File::open(&path).ok()?;
            for &asset in chunk {
                let (base, model) = read(&mut file, asset)?;
                clear(&model, 1)?;
                for (suffix, levels) in &FILES[..2] {
                    let stem = format!("{base}{suffix}");
                    let (name, model) = read(&mut file, name_hash64(stem.as_bytes()))?;
                    if name != stem {
                        return None;
                    }
                    clear(&model, levels.len())?;
                }
            }
            Some(())
        };
        std::thread::scope(|scope| {
            let mut jobs = Vec::new();
            for chunk in extras.chunks(extras.len().div_ceil(workers).max(1)) {
                jobs.push(
                    std::thread::Builder::new()
                        .spawn_scoped(scope, || inspect(chunk))
                        .ok()?,
                );
            }
            let code = car["code"].as_str()?;
            let mut body = Vec::new();
            for (suffix, levels) in FILES {
                let stem = format!("{code}{suffix}");
                let key = name_hash64(stem.as_bytes());
                let (name, model) = if suffix == "_hi" {
                    if key != hex(&car["high"]).ok()?
                        || *names.get(&key)? != car["entry"].as_u64()? as usize
                    {
                        return None;
                    }
                    (
                        stated_model_name(high.0).ok()?,
                        read_drawable_with_bound(high.0, Some(high.1))
                            .ok()?
                            .drawable,
                    )
                } else {
                    read(&mut self.source, key)?
                };
                if stem != name {
                    return None;
                }
                clear(&model, levels.len())?;
                body.push(model.shaders);
            }
            let mut approved = Bindings::new();
            for (id, binding) in plan.candidates {
                let pass = FILES.iter().zip(&body).all(|((suffix, levels), shaders)| {
                    let stem = format!("{code}_{id}{suffix}");
                    read(&mut self.source, name_hash64(stem.as_bytes())).is_some_and(
                        |(name, model)| {
                            name == stem && consistent(&model, levels, shaders).is_some()
                        },
                    )
                });
                if pass {
                    approved.insert(id, binding);
                }
            }
            for job in jobs {
                job.join().ok()??;
            }
            Some(approved)
        })
    }

    fn cached(&self, car: &Value) -> Option<&Bindings> {
        let (saved, approved) = self.solid.last.as_ref()?;
        (saved == car && self.solid.stamp == Some(self.stamp()?)).then_some(approved)
    }

    pub(super) fn solid_options(
        &mut self,
        car: &Value,
        parts: &mut [Part],
        spec: &RbmModel,
        high: (&[u8], &[u8]),
    ) {
        if !parts.iter().any(|p| p.group == "spoiler") {
            return;
        }
        let Some(stamp) = self.stamp() else { return };
        if self.solid.stamp != Some(stamp) {
            self.solid = Cache {
                stamp: Some(stamp),
                ..Default::default()
            };
        }
        if self
            .solid
            .last
            .as_ref()
            .is_none_or(|(saved, _)| saved != car)
        {
            // Optional data that cannot be proven safe only disables solid paint.
            let approved = self.audit_solid(car, parts, spec, high).unwrap_or_default();
            if self.stamp() != Some(stamp) {
                return;
            }
            self.solid.last = Some((car.clone(), approved));
        }
        if let Some((_, approved)) = &self.solid.last {
            for part in parts {
                part.solid = approved.get(&part.id).cloned();
            }
        }
    }

    /// Recompute from the installation and the trusted catalogue on export.
    /// No part of a binding is supplied by the editor's project file.
    pub fn solid_binding(&mut self, car: &Value, id: &str) -> Res<Option<SolidBinding>> {
        if !id.starts_with("spoiler_") {
            return Ok(None);
        }
        if let Some(approved) = self.cached(car) {
            return Ok(approved.get(id).cloned());
        }
        Ok(self
            .options(car, None)?
            .into_iter()
            .find(|p| p.id == id)
            .and_then(|p| p.solid))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn panel_must_be_exactly_the_visible_shell() {
        assert_eq!(
            paint_side(113, 207, VEHICLE_PAINT, VEHICLE_PAINT),
            Some(true)
        );
        assert_eq!(paint_side(113, 207, LOW_PAINT, LOW_PAINT), Some(true));
        assert_eq!(
            paint_side(30, 63, VEHICLE_PAINT, VEHICLE_PAINT),
            Some(false)
        );
        for (panel, material) in [
            (113, 63),
            (113, 65),
            (113, 209),
            (112, 207),
            (114, 210),
            (218, 208),
            (30, 207),
        ] {
            assert_eq!(
                paint_side(panel, material, VEHICLE_PAINT, VEHICLE_PAINT),
                None
            );
        }
        assert_eq!(paint_side(113, 207, 0xfa9cc069, VEHICLE_PAINT), None);
        assert_eq!(paint_side(113, 207, VEHICLE_PAINT, LOW_PAINT), None);
        assert_eq!(alpha(&[0., 0., 0., f32::NAN]), None);
    }

    #[test]
    #[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
    fn fitting_requires_one_registered_parent_and_the_factory_selector() -> Res<()> {
        let path = std::env::var_os("VINYL_CATALOG_GAME").ok_or("Missing game path")?;
        let mut reader = Cars::open(std::path::Path::new(&path))?;
        let catalog: Vec<Value> = serde_json::from_slice(include_bytes!("../../vehicles.json"))?;
        let car = catalog.iter().find(|c| c["code"] == "cometretro").unwrap();
        let parts = reader.options(car, None)?;
        let registry = reader.solid.global.as_ref().unwrap();
        let stock = gta6::read_model(&reader.spec_data(car)?, &[])?;
        let permits = |model: &RbmModel| {
            Plan::read(model, registry, car, &parts)
                .is_some_and(|p| p.candidates.iter().any(|(id, _)| id == "spoiler_02"))
        };
        assert!(permits(&stock));
        // Simulate only in memory. An invalid owner, wrong slot, missing
        // mount or replacing the single element with a kit must all fail.
        for (kind, stride, id, offset, value) in [
            (MOD, 72, 0x2137908e, 12, 0xe646752c),
            (MOD, 72, 0x2137908e, 32, 2),
            (MOD, 72, 0x2137908e, 48, 1),
            (ATTACHMENTS, 48, 0x80f1b4ea, 12, 0),
            (ATTACHMENTS, 48, 0x80f1b4ea, 32, 0),
            (SPEC, 208, 0x2f249bb7, 40, 0),
        ] {
            let mut altered = stock.clone();
            let row = altered
                .data_blocks
                .iter_mut()
                .filter(|b| b.data_type == kind)
                .flat_map(|b| b.data.chunks_exact_mut(stride))
                .find(|r| word(r, 8) == id)
                .unwrap();
            row[offset..offset + 4].copy_from_slice(&u32::to_le_bytes(value));
            assert!(!permits(&altered), "{id:08x} +{offset}");
        }
        let mut duplicate = stock.clone();
        let row = Table::new(&stock).unwrap().rows(MOD, 72).unwrap()[&0x14eaf7f5];
        let ptr = wide(row, 40) as usize;
        let pos = ptr >> 20;
        duplicate.data_blocks[(ptr & 0xfffff) - 1].data[pos..pos + 4]
            .copy_from_slice(&0x80f1b4eau32.to_le_bytes());
        assert!(!permits(&duplicate));
        Ok(())
    }
}
