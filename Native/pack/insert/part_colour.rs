//! Pair a private paint target on a fitted part with an albedo-only route
//! on a new livery. A part alone has no paint and a livery alone has no
//! target. Do not edit the shared model, stock palette or purchase flags.
use super::pool::split;
use super::{Pool, Res, Schema, Work, put, u32at, u64at};
use crate::{body_parts::Coating, model::accessories::SolidBinding};
use or_io::{gta6::hash::name_hash32, meta::binary::rbm::gta6};
use std::collections::{BTreeMap, HashSet};

const BAD: &str = "Unsupported accessory colour layout";
const TARGET: u32 = 0x6225734f;
const ROUTE: u32 = 0x501ff112;
const PAINT: u32 = 0xc328e66e;
const COLOUR: u32 = 0xf1379639;

#[derive(Clone, Debug, PartialEq, Eq)]
struct Target {
    spec: u32,
    binding: SolidBinding,
    selector: u32,
    layout: u32,
}
impl Target {
    fn new(w: &Work, coat: &Coating) -> Res<Self> {
        let b = &coat.binding;
        // Only this panel has both an isolated material and the audited
        // overlay priority. Do not infer more groups from their names.
        if b.group != "spoiler" || b.slot != 0x8cb81681 || b.feature != 0x86fb935f || b.panel != 113
        {
            return Err(BAD.into());
        }
        let code = w.car["code"].as_str().ok_or(BAD)?;
        let key = |s: &str| name_hash32(format!("vinylstudio_{code}_{}_{s}", coat.id).as_bytes());
        Ok(Self {
            spec: super::key(w, "spec")?,
            binding: b.clone(),
            selector: key("target"),
            layout: key("layout"),
        })
    }
}
#[derive(Clone, Debug)]
struct Paint {
    target: Target,
    group: u32,
    route: u32,
    paint: u32,
    colour: u32,
    rgb: [u8; 3],
}
impl Paint {
    fn new(w: &Work, coat: &Coating) -> Res<Self> {
        let c = w.card.as_ref().ok_or(BAD)?;
        let target = Target::new(w, coat)?;
        let key = |s: &str| {
            name_hash32(format!("vinylstudio_{}_{:08x}_{s}", coat.binding.group, c.mid).as_bytes())
        };
        Ok(Self {
            target,
            group: key("group"),
            route: key("layout"),
            paint: key("albedo"),
            colour: key("colour"),
            rgb: coat.rgb,
        })
    }
}

fn words(v: &[u32]) -> Vec<u8> {
    v.iter().flat_map(|x| x.to_le_bytes()).collect()
}
pub(super) fn links(w: &Work) -> Res<Vec<u8>> {
    let c = w.card.as_ref().ok_or(BAD)?;
    let mut ids = vec![c.feature, c.diffuse_feature];
    for coat in &w.coatings {
        let p = Paint::new(w, coat)?;
        ids.extend([p.route, p.paint]);
    }
    Ok(words(&ids))
}

// A single model and variant can have multiple designs. Register exactly
// one new target per installed option, with distinct routes for each card.
fn unique(targets: impl IntoIterator<Item = Target>) -> Res<BTreeMap<u32, Target>> {
    let mut by_mod = BTreeMap::new();
    for t in targets {
        if by_mod.get(&t.binding.mid).is_some_and(|other| other != &t) {
            return Err(BAD.into());
        }
        by_mod.insert(t.binding.mid, t);
    }
    Ok(by_mod)
}

fn validate_owners(d: &[u8], s: &Schema, targets: &BTreeMap<u32, Target>) -> Res<()> {
    if targets.is_empty() {
        return Ok(());
    }
    let mut seen = HashSet::new();
    for (&spec, &pos) in &s.cars {
        for p in s.span(d, pos + 40, 4)?.step_by(4) {
            let id = u32at(d, p);
            if let Some(t) = targets.get(&id) {
                if t.spec != spec || !seen.insert(id) {
                    return Err(BAD.into());
                }
            }
        }
    }
    if seen.len() != targets.len() {
        return Err(BAD.into());
    }
    Ok(())
}

fn inspect(d: &[u8], s: &Schema, t: &Target) -> Res<(usize, Vec<u32>)> {
    let b = &t.binding;
    let pos = *s.mods.get(&b.mid).ok_or(BAD)?;
    if u32at(d, pos + 12) != b.slot || d[s.span(d, pos + 32, 4)?] != b.element.to_le_bytes() {
        return Err(BAD.into());
    }
    let features = s
        .span(d, pos + 48, 4)?
        .step_by(4)
        .map(|p| u32at(d, p))
        .collect::<Vec<_>>();
    if features.iter().filter(|&&id| id == b.feature).count() != 1 {
        return Err(BAD.into());
    }
    Ok((pos, features))
}

#[derive(Default)]
pub(super) struct Marked {
    targets: BTreeMap<u32, Target>,
    expected: BTreeMap<u32, Vec<u32>>,
}

pub(super) fn mark_targets(d: &[u8], s: &Schema, pool: &mut Pool, works: &[&Work]) -> Res<Marked> {
    let mut requests = vec![];
    for w in works {
        for coat in &w.coatings {
            requests.push(Target::new(w, coat)?)
        }
    }
    let targets = unique(requests)?;
    validate_owners(d, s, &targets)?;
    let mut expected = BTreeMap::new();
    for (&mid, t) in &targets {
        let (pos, mut features) = inspect(d, s, t)?;
        if features.contains(&t.selector) {
            return Err(BAD.into());
        }
        features.push(t.selector);
        pool.set_list(pos + 48, &words(&features))?;
        expected.insert(mid, features);
    }
    Ok(Marked { targets, expected })
}

pub(super) fn verify_targets(d: &[u8], s: &Schema, marked: &Marked) -> Res<()> {
    validate_owners(d, s, &marked.targets)?;
    for (&mid, t) in &marked.targets {
        let (_, features) = inspect(d, s, t)?;
        if marked.expected.get(&mid) != Some(&features) {
            return Err(BAD.into());
        }
    }
    Ok(())
}

// Both registries have the same colour format. The newer registry also
// caches 16-bit indices. Only append colours *at the end* in block and
// definition order so no existing palette index can be renumbered.
#[derive(Clone, Copy)]
struct Table {
    id: usize,
    offset: usize,
    count: usize,
    size: usize,
}
impl Table {
    fn pos(self, i: usize) -> usize {
        self.offset + self.size * i
    }
    fn get(self, d: &[u8], name: u32) -> Res<Vec<u8>> {
        let mut found = (0..self.count)
            .map(|i| self.pos(i))
            .filter(|&p| u32at(d, p + 8) == name);
        let at = found.next().ok_or(BAD)?;
        if found.next().is_some() {
            return Err(BAD.into());
        }
        Ok(d[at..at + self.size].to_vec())
    }
    fn add(self, pool: &mut Pool, add: &mut Pending, row: Vec<u8>) -> Res<()> {
        if row.len() != self.size {
            return Err(BAD.into());
        }
        let ptr = pool.append(add.tags[self.id - 1], &row)?;
        let (id, off) = split(ptr);
        if id != self.id || off != self.size * add.counts[id - 1] {
            return Err(BAD.into());
        }
        add.counts[id - 1] += 1;
        add.rows.push((self.pos(self.count - 1), ptr, row));
        Ok(())
    }
}

#[derive(Default)]
pub(super) struct Pending {
    tags: Vec<u32>,
    counts: Vec<usize>,
    rows: Vec<(usize, u64, Vec<u8>)>,
}
impl Pending {
    // Read back every appended definition and require exactly one entry
    // in the typed registration stream. This also catches stale pointers
    // after moving any data block to make room.
    pub(super) fn verify(self, d: &[u8]) -> Res<()> {
        if self.rows.is_empty() {
            return Ok(());
        }
        let blocks = gta6::read_model(d, &[])?.data_blocks;
        let mut registered = HashSet::new();
        for (_, ptr, row) in self.rows {
            let (id, off) = split(ptr);
            let block = blocks.get(id - 1).ok_or(BAD)?;
            if block.data_type != self.tags[id - 1]
                || block.data.get(off..off + row.len()) != Some(&row[..])
                || !registered.insert(ptr)
            {
                return Err(BAD.into());
            }
        }
        let root = &blocks
            .get((u32at(d, 32) as usize).wrapping_sub(1))
            .ok_or(BAD)?
            .data;
        if root.len() < 56 {
            return Err(BAD.into());
        }
        let (index, off) = split(u64at(root, 48));
        let table = blocks.get(index.wrapping_sub(1)).ok_or(BAD)?;
        if off != 0 || table.data_type != 7 || table.data.len() != u32at(root, 40) as usize * 8 {
            return Err(BAD.into());
        }
        let mut hits = HashSet::new();
        for p in table.data.chunks_exact(8) {
            let v = u64at(p, 0);
            if registered.contains(&v) && !hits.insert(v) {
                return Err(BAD.into());
            }
        }
        if registered != hits {
            return Err(BAD.into());
        }
        Ok(())
    }
}

pub(super) fn register(d: &[u8], pool: &mut Pool, works: &[Work], entry: u32) -> Res<Pending> {
    let mut changes = Pending::default();
    if !matches!(entry, 476 | 1470) {
        return Ok(changes);
    }
    let mut paints = Vec::new();
    for w in works {
        for coat in &w.coatings {
            paints.push(Paint::new(w, coat)?)
        }
    }
    if paints.is_empty() {
        return Ok(changes);
    }
    let distinct = unique(paints.iter().map(|p| p.target.clone()))?;
    let mut names = HashSet::new();
    for t in distinct.values() {
        if ![t.selector, t.layout]
            .into_iter()
            .all(|n| n != 0 && names.insert(n))
        {
            return Err(BAD.into());
        }
    }
    for p in &paints {
        if ![p.group, p.route, p.paint, p.colour]
            .into_iter()
            .all(|n| n != 0 && names.insert(n))
        {
            return Err(BAD.into());
        }
    }
    if d.chunks_exact(4).any(|p| names.contains(&u32at(p, 0))) {
        return Err("Part colour ID collision".into());
    }
    let cached = entry == 1470;
    let blocks = gta6::read_model(d, &[])?.data_blocks;
    changes.tags = blocks.iter().map(|b| b.data_type).collect();
    changes.counts = vec![0; blocks.len()];
    let mut table = |tag: u32, size: usize| -> Res<Table> {
        let mut found = blocks
            .iter()
            .enumerate()
            .filter(|(_, r)| r.data_type == tag);
        let (index, b) = found.next().ok_or(BAD)?;
        if found.next().is_some() || b.data.is_empty() || b.data.len() % size != 0 {
            return Err(BAD.into());
        }
        let count = b.data.len() / size;
        changes.counts[index] = count;
        Ok(Table {
            id: index + 1,
            offset: b.data_addr as usize & 0x0fff_ffff,
            count,
            size,
        })
    };
    let targets = table(TARGET, 40)?;
    let routes = table(ROUTE, 40)?;
    let palette = table(COLOUR, 88)?;
    let albedos = table(PAINT, if cached { 56 } else { 48 })?;
    if palette.count != if cached { 1523 } else { 1851 } {
        return Err(BAD.into());
    }
    if palette.count + paints.len() > u16::MAX as usize {
        return Err(BAD.into());
    }
    for t in distinct.values() {
        let mut target = targets.get(d, t.binding.feature)?;
        let (b, p) = split(u64at(&target, 32));
        let panels = blocks.get(b.wrapping_sub(1)).ok_or(BAD)?;
        if u32at(&target, 16) != 0x18e75781
            || u32at(&target, 20) != 2
            || u32at(&target, 24) != 1
            || panels.data_type != 0x11
            || panels.data.get(p) != Some(&t.binding.panel)
        {
            return Err(BAD.into());
        }
        put(&mut target, 8, t.selector);
        put(&mut target, 16, t.layout);
        // Stock target 0x3f04be27 also uses panel 113 with priority four.
        put(&mut target, 20, 4);
        targets.add(pool, &mut changes, target)?;
    }

    // stock stencils: an albedo-only route, a direct (option-free) colour
    // assignment and an RGB solid with no atlas page or texture lookup.
    let route = routes.get(d, 0xc50374c9)?;
    let albedo = albedos.get(d, 0xe8050efb)?;
    if u32at(&route, 28) != 1
        || u32at(&route, 32) != if cached { 0x10000 } else { 0 }
        || u32at(&albedo, 20) != 0x2a13d29a
        || u32at(&albedo, 24) != 0
        || u32at(&albedo, 32) != 0
        || (cached && u32at(&albedo, 48) != 222 << 16)
    {
        return Err(BAD.into());
    }
    for (i, p) in paints.iter().enumerate() {
        let mut binding = route.clone();
        put(&mut binding, 8, p.route);
        put(&mut binding, 16, p.group);
        put(&mut binding, 20, p.target.layout);
        put(&mut binding, 24, 2);
        routes.add(pool, &mut changes, binding)?;
        let mut ink = albedo.clone();
        put(&mut ink, 8, p.paint);
        put(&mut ink, 16, p.group);
        put(&mut ink, 20, p.colour);
        if cached {
            put(&mut ink, 48, ((palette.count + i) as u32) << 16)
        }
        albedos.add(pool, &mut changes, ink)?;
        let nearest = (0..palette.count)
            .map(|j| palette.pos(j))
            .filter(|&q| u32at(d, q + 12) == u32::MAX && d[q + 16] == 255 && d[q + 23] == 255)
            .min_by_key(|&q| {
                p.rgb
                    .iter()
                    .zip(&d[q + 20..q + 23])
                    .map(|(&a, &b)| i32::from(a.abs_diff(b)).pow(2))
                    .sum::<i32>()
            })
            .ok_or(BAD)?;
        let mut colour = d[nearest..nearest + 88].to_vec();
        put(&mut colour, 8, p.colour);
        colour[20..23].copy_from_slice(&p.rgb);
        palette.add(pool, &mut changes, colour)?;
    }
    let additions = changes
        .rows
        .iter()
        .map(|(p, ptr, _)| (*p, *ptr))
        .collect::<Vec<_>>();
    pool.register_after(&additions)?;
    Ok(changes)
}
