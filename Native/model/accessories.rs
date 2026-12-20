//! Bolt-on exterior parts. The vehicle's own tuning definitions associate a
//! fragment with a parent bone. Never place an unknown part at the world origin
//! or show a replacement panel on top of its stock counterpart.
use super::{Cars, File, Gta6Mount, Res, Value, Write, hex, open_at, uv_area};
use or_io::{
    gta6::{
        hash::name_hash64,
        headerless::{Drawable, read_drawable_with_bound, read_skeleton, stated_model_name},
    },
    meta::binary::rbm::gta6,
};
use serde_json::json;
use std::collections::HashMap;

mod solid;
pub(super) use solid::Cache;
pub use solid::SolidBinding;

const SPEC_BASE: u64 = 145514496;
const ATTACHMENTS: u32 = 0x77f2b89e;
const VEHICLE_PAINT: u32 = 0x4aa38282;
const GLASS: u32 = 0xfa9cc069;
const LOCAL_PAINT: u8 = 7;

// Only independently mounted meshes; paired left/right parts, kits and
// replacements require hiding or combining other geometry before display.
const FAMILIES: &[(&str, &str, &str)] = &[
    ("spoiler", "spoiler", "Spoiler"),
    ("spoiler_histr", "spoiler", "Spoiler HISTR"),
    ("spoiler_mu", "spoiler", "Spoiler MU"),
    ("splitter", "splitter", "Splitter"),
    ("splitter_histr", "splitter", "Splitter HISTR"),
    ("diffuser", "diffuser", "Diffuser"),
    ("diffuser_histr", "diffuser", "Diffuser HISTR"),
    ("roof_scoop_histr", "roof_scoop", "Roof scoop HISTR"),
];

type Point = [f32; 3];
type Uv = [f32; 2];

fn dot(a: Point, b: Point) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

fn cross([a, b, c]: Point, [x, y, z]: Point) -> Point {
    [b * z - c * y, c * x - a * z, a * y - b * x]
}

#[derive(Clone, Copy)]
struct Bind {
    rows: [Point; 3],
    normal_rows: [Point; 3],
    offset: Point,
    mirrored: bool,
}

impl Bind {
    // The four columns supplied by the reader are the inverse world bind.
    // This also accounts for rotations and scale in the bone's ancestors.
    fn new([x, y, z, offset]: [Point; 4]) -> Option<Self> {
        let rows = [cross(y, z), cross(z, x), cross(x, y)];
        let det = dot(x, rows[0]);
        if !det.is_finite() || det.abs() < 1e-6 || !offset.iter().all(|v| v.is_finite()) {
            return None;
        }
        Some(Self {
            rows: rows.map(|row| row.map(|n| n / det)),
            normal_rows: [x, y, z],
            offset,
            mirrored: det < 0.,
        })
    }

    fn position(self, p: Point) -> Point {
        let local = std::array::from_fn(|i| p[i] - self.offset[i]);
        self.rows.map(|row| dot(row, local))
    }

    fn normal(self, n: Point) -> Point {
        let v = self.normal_rows.map(|row| dot(row, n));
        let length = dot(v, v).sqrt().max(1e-10);
        v.map(|x| x / length)
    }
}

struct Part {
    id: String,
    group: &'static str,
    name: String,
    fragment: String,
    index: usize,
    bone: u32,
    bind: Bind,
    solid: Option<SolidBinding>,
}

impl Cars {
    fn spec_data(&self, car: &Value) -> Res<Vec<u8>> {
        let i = car["specEntry"].as_u64().ok_or("Vehicle specification")? as usize;
        self.table_data(i, hex(&car["specKey"])?)
    }

    fn table_data(&self, i: usize, key: u64) -> Res<Vec<u8>> {
        let mut file = File::open(&self.packs)?;
        let mount = Gta6Mount {
            base: SPEC_BASE,
            archive: open_at(&mut file, SPEC_BASE, &self.keys)?,
        };
        let entry = mount
            .archive
            .entries
            .get(i)
            .ok_or("Vehicle specification index")?;
        if entry.name64 != key {
            return Err("Other vehicle specification version".into());
        }
        let bytes = if entry.cipher.is_some() {
            mount.read_entry_decrypted(&mut file, entry, &self.keys)?
        } else {
            mount.read_entry(&mut file, entry)?
        };
        Ok(bytes)
    }

    // The model id at +32 in a tuning feature names the base LOD; the bone
    // id at +12 tells us where that specific option is mounted. A diffuser
    // can use the chassis on one car and the rear bumper on the next.
    fn read_mounts(spec: &or_io::meta::binary::rbm::schema::RbmModel) -> Res<HashMap<u64, u32>> {
        let mut by_model = HashMap::new();
        for b in &spec.data_blocks {
            if b.data_type != ATTACHMENTS {
                continue;
            }
            if b.data.len() % 48 != 0 {
                return Err("Unexpected attachment table".into());
            }
            for record in b.data.chunks_exact(48) {
                let model = u64::from_le_bytes(record[32..40].try_into().unwrap());
                let bone = u32::from_le_bytes(record[12..16].try_into().unwrap());
                // Ambiguous mounts may require another component of a kit.
                by_model
                    .entry(model)
                    .and_modify(|b| {
                        if *b != bone {
                            *b = 0
                        }
                    })
                    .or_insert(bone);
            }
        }
        Ok(by_model)
    }

    fn options(&mut self, car: &Value, requested: Option<&str>) -> Res<Vec<Part>> {
        let code = car["code"].as_str().ok_or("Vehicle code")?;
        let body = self.mount_car(car)?;
        let spec = gta6::read_model(&self.spec_data(car)?, &[])?;
        let mounts = Self::read_mounts(&spec)?;
        let mut candidates = Vec::new();
        for &(prefix, group, label) in FAMILIES {
            for n in 0..=99 {
                let id = format!("{prefix}_{n:02}");
                if requested.is_some_and(|s| s != id) {
                    continue;
                }
                let stem = format!("{code}_{id}");
                if let Some(&bone) = mounts
                    .get(&name_hash64(stem.as_bytes()))
                    .filter(|&&b| b != 0)
                {
                    candidates.push((
                        id,
                        group,
                        format!("{label} {n:02}"),
                        format!("{stem}_hi"),
                        bone,
                    ));
                }
            }
        }
        if candidates.is_empty() {
            return Ok(vec![]);
        }
        let (bytes, split) = self.geometry_data(body)?;
        let Some(skeleton) = read_skeleton(&bytes[..split], true)? else {
            return Ok(vec![]);
        };
        let mount = self.current.as_ref().ok_or("Missing vehicle archive")?;
        let mut parts = candidates
            .into_iter()
            .filter_map(|(id, group, name, fragment, bone)| {
                let bind = Bind::new(skeleton.bones.iter().find(|b| b.hash == bone)?.inverse_bind)?;
                let hash = name_hash64(fragment.as_bytes());
                let index = mount
                    .archive
                    .entries
                    .iter()
                    .position(|e| e.name64 == hash)?;
                Some(Part {
                    id,
                    group,
                    name,
                    fragment,
                    index,
                    bone,
                    bind,
                    solid: None,
                })
            })
            .collect::<Vec<_>>();
        // A single mesh request is preview-only. When listing or exporting,
        // share the specification and high body already read for the mounts.
        if requested.is_none() {
            self.solid_options(car, &mut parts, &spec, bytes.split_at(split));
        }
        Ok(parts)
    }

    fn read_part(&mut self, part: &Part) -> Res<Drawable> {
        let (bytes, split) = self.geometry_data(part.index)?;
        let (v, p) = bytes.split_at(split);
        if !stated_model_name(v)?.eq_ignore_ascii_case(&part.fragment) {
            return Err("Unexpected part model".into());
        }
        Ok(read_drawable_with_bound(v, Some(p))?.drawable)
    }

    pub fn accessories(&mut self, car: &Value) -> Res<Vec<Value>> {
        let mut list = Vec::new();
        let parts = self.options(car, None)?;
        for part in parts {
            let model = self.read_part(&part)?;
            let stats = mesh(&part, &model, None)?;
            let mut item = stats.info(&part);
            if part.solid.is_some() {
                item["solidVerified"] = Value::Bool(true);
            }
            // A valid chart alone is insufficient: most stock add-ons share
            // their texels with the body or a second workshop option.
            if item["support"] == "native"
                && stats.livery == 2053
                && stats.triangles == 3039
                && self.native_verified(car, &part.id)?
            {
                item["nativeVerified"] = Value::Bool(true);
            }
            list.push(item);
        }
        Ok(list)
    }

    /// Only this splitter has a separate stock island with an exact match to
    /// the body paint shader (including constants and bindings) in all four
    /// LODs. COLOR0/1 = 115/14 and 115/15. All 986 high-LOD trim faces stay
    /// unpainted. At 2048², 2x2 samples, the 80,417 combined LOD texels do
    /// not overlap body paint. The editor's 11px dilation covers all of them.
    ///
    /// Match the data on which that audit was performed: one spec and all
    /// 48 referenced models × 3 files (the mid file contains two LODs).
    /// An incompatible install must never silently opt into native painting.
    pub fn native_verified(&mut self, car: &Value, id: &str) -> Res<bool> {
        if car["code"] != "dominator7" || id != "splitter_01" {
            return Ok(false);
        }
        self.mount_car(car)?;
        let table = self.spec_data(car)?;
        if blake3::hash(&table).to_hex().as_str()
            != "919778e00b68b4c3cc11c1b2812c973ce1e5734085099aa8445a1327d898d0c5"
        {
            return Ok(false);
        }
        let mut digest = blake3::Hasher::new();
        digest.update(&table);
        let known = Self::read_mounts(&gta6::read_model(&table, &[])?)?;
        let mount = self.current.as_ref().ok_or("Missing vehicle archive")?;
        let by_name = mount
            .archive
            .entries
            .iter()
            .enumerate()
            .map(|(i, e)| (e.name64, i))
            .collect::<HashMap<_, _>>();
        let mut resources = known
            .keys()
            .filter_map(|k| by_name.get(k).copied())
            .collect::<Vec<_>>();
        if resources.len() != 48 {
            return Ok(false);
        }
        resources.sort_unstable();
        let mut include = |hash: u64, split: usize, bytes: &[u8]| {
            digest.update(&hash.to_le_bytes());
            digest.update(&(split as u64).to_le_bytes());
            digest.update(&(bytes.len() as u64).to_le_bytes());
            digest.update(bytes);
        };
        for index in resources {
            let (bytes, split) = self.geometry_data(index)?;
            let stem = stated_model_name(&bytes[..split])?;
            let base = name_hash64(stem.as_bytes());
            if by_name.get(&base) != Some(&index) {
                return Ok(false);
            }
            include(base, split, &bytes);
            for suffix in ["_mid", "_hi"] {
                let hash = name_hash64(format!("{stem}{suffix}").as_bytes());
                let Some(&ix) = by_name.get(&hash) else {
                    return Ok(false);
                };
                let (lod, offset) = self.geometry_data(ix)?;
                include(hash, offset, &lod);
            }
        }
        Ok(digest.finalize().to_hex().as_str()
            == "3ef99f3b5836f6443437794ad9c971cf5c3800a94be0067f1296193ad35de41d")
    }

    pub fn accessory(&mut self, car: &Value, id: &str, mut dest: impl Write) -> Res<()> {
        let part = self
            .options(car, Some(id))?
            .pop()
            .ok_or("Unknown vehicle part")?;
        let model = self.read_part(&part)?;
        mesh(&part, &model, Some(&mut dest))?;
        Ok(())
    }
}

// Both alpha channels matter. In particular the Comet's 113/207 shell and
// 30/63 grille share a shader and a vertex buffer. Material 63 also appears
// on textured plastic, so the mere presence of UV30 never implies paint.
fn surface(group: &str, shader: u32, panel: u8, material: u8) -> u8 {
    if shader == GLASS {
        return 2;
    }
    if shader != VEHICLE_PAINT {
        return 0;
    }
    match (group, panel, material) {
        ("roof_scoop", 81, 0) | ("splitter", 115, 12..=15) | ("diffuser", 116, 18..=21) => 1,
        ("spoiler", 112..=114 | 218, 207..=210)
        | ("splitter", 115, 202..=205)
        | ("diffuser", 116, 204..=205)
        | ("roof_scoop", 81, 206) => LOCAL_PAINT,
        _ => 0,
    }
}

#[derive(Default)]
struct Stats {
    vertices: usize,
    triangles: usize,
    painted: usize,
    livery: usize,
    parametric: usize,
    bounds: Option<[Uv; 2]>,
}

impl Stats {
    fn classify(&mut self, kind: u8, uv: &[Uv], face: [u32; 3]) -> u8 {
        self.triangles += 1;
        if !matches!(kind, 1 | LOCAL_PAINT) {
            return kind;
        }
        self.painted += 1;
        let [a, b, c] = face.map(|i| uv.get(i as usize).copied().unwrap_or_default());
        let [lo, hi] = self.bounds.get_or_insert([a, a]);
        for p in [a, b, c] {
            for k in 0..2 {
                lo[k] = lo[k].min(p[k]);
                hi[k] = hi[k].max(p[k]);
            }
        }
        let area = (b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1]);
        if area.abs() > 1e-10 {
            self.parametric += 1;
            if kind == 1 && uv_area(uv, face) != 0. {
                self.livery += 1;
                return 1;
            }
        }
        LOCAL_PAINT
    }

    fn info(&self, part: &Part) -> Value {
        let [lo, hi] = self.bounds.unwrap_or_default();
        // This is the capability of the source mesh. The bridge separately
        // checks whether an actual export adapter is installed for the part.
        let support = if self.parametric == 0 || self.parametric * 2 < self.painted {
            "preview"
        } else if self.livery == self.parametric {
            "native"
        } else {
            "remap"
        };
        json!({"id":part.id,"group":part.group,"name":part.name,
            "triangles":self.triangles,"painted":self.painted,"livery":self.livery,
            "support":support,"uvMin":lo,"uvMax":hi})
    }
}

fn mesh(part: &Part, model: &Drawable, mut output: Option<&mut dyn Write>) -> Res<Stats> {
    let mut stats = Stats::default();
    let mut bytes = Vec::new();
    let level = model
        .levels
        .iter()
        .flatten()
        .next()
        .ok_or("Empty vehicle part")?;
    for m in level.iter().filter(|m| m.in_main_view()) {
        for g in m.geometries.iter().filter_map(|g| g.as_ref().ok()) {
            let Ok(pos) = g.positions.as_ref() else {
                continue;
            };
            if pos.is_empty() || g.triangles.is_empty() {
                continue;
            }
            if stats.vertices + pos.len() > 1_200_000
                || stats.triangles + g.triangles.len() > 1_800_000
                || pos.len() != g.vertices.normals.len()
            {
                return Err("Invalid vehicle part geometry".into());
            }
            let shader = model
                .shaders
                .get(g.shader as usize)
                .ok_or("Unknown part shader")?
                .name_hash;
            let colors = |n| {
                g.vertices
                    .colours
                    .iter()
                    .find(|c| c.0 == n)
                    .map(|p| p.1.as_slice())
                    .unwrap_or_default()
            };
            let (panel, material) = (colors(24), colors(25));
            let alpha = |c: &[[f32; 4]], i: usize| {
                c.get(i).map(|v| (v[3] * 255.).round() as u8).unwrap_or(63)
            };
            let kind = |i| surface(part.group, shader, alpha(panel, i), alpha(material, i));
            let uv = g
                .vertices
                .uvs
                .iter()
                .find(|f| f.0 == 30)
                .map(|p| p.1.as_slice())
                .unwrap_or_default();
            if !uv.is_empty()
                && (uv.len() != pos.len() || uv.iter().flatten().any(|u| !u.is_finite()))
            {
                return Err("Invalid part UV30".into());
            }
            stats.vertices += pos.len();
            if output.is_some() {
                bytes.extend((pos.len() as u32).to_le_bytes());
                bytes.extend((g.triangles.len() as u32).to_le_bytes());
                for (i, &p) in pos.iter().enumerate() {
                    let xyz = part.bind.position(p);
                    let normal = part.bind.normal(g.vertices.normals[i]);
                    let tex = uv.get(i).copied().unwrap_or_default();
                    if xyz.iter().any(|x| x.abs() > 45.)
                        || xyz
                            .iter()
                            .chain(&normal)
                            .chain(&tex)
                            .any(|x| !x.is_finite())
                    {
                        return Err("Invalid vehicle part vertex".into());
                    }
                    for v in xyz.into_iter().chain(normal).chain(tex) {
                        bytes.extend(v.to_le_bytes());
                    }
                    bytes.push(alpha(material, i));
                }
            }
            for &face in &g.triangles {
                if face.iter().any(|&v| v as usize >= pos.len()) {
                    return Err("Invalid part vertex index".into());
                }
                let [a, b, c] = face.map(|i| kind(i as usize));
                let tag = stats.classify(if a == b && b == c { a } else { 0 }, uv, face);
                if output.is_some() {
                    let mut order = face;
                    if part.bind.mirrored {
                        order.swap(1, 2);
                    }
                    for i in order {
                        bytes.extend(i.to_le_bytes());
                    }
                    bytes.push(tag);
                }
            }
        }
    }
    if stats.triangles == 0 {
        return Err("No visible vehicle part".into());
    }
    if let Some(dest) = output.as_mut() {
        dest.write_all(b"VEH3")?;
        dest.write_all(&0u32.to_le_bytes())?;
        dest.write_all(&(stats.vertices as u32).to_le_bytes())?;
        dest.write_all(&(stats.triangles as u32).to_le_bytes())?;
        dest.write_all(&bytes)?;
    }
    Ok(stats)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inverse_bind_places_the_model_and_preserves_normal_direction() {
        let b = Bind::new([[0., -0.5, 0.], [1., 0., 0.], [0., 0., 1.], [-2., 1., -3.]]).unwrap();
        assert_eq!(b.position([1., 2., 3.]), [-2., 3., 6.]);
        assert_eq!(b.normal([0., 1., 0.]), [-1., 0., 0.]);
        assert!(!b.mirrored);
        assert!(Bind::new([[0.; 3]; 4]).is_none());
    }

    #[test]
    fn panel_and_material_must_both_match() {
        let wing = |panel, material| surface("spoiler", VEHICLE_PAINT, panel, material);
        assert_eq!(wing(113, 207), LOCAL_PAINT);
        assert_eq!(wing(113, 63), 0);
        assert_eq!(wing(30, 63), 0);
        assert_eq!(wing(30, 207), 0);
        assert_eq!(surface("spoiler", 0x4d2b05e7, 113, 207), 0);
        assert_eq!(surface("splitter", VEHICLE_PAINT, 113, 207), 0);
        assert_eq!(surface("splitter", VEHICLE_PAINT, 115, 14), 1);
        assert_eq!(surface("splitter", VEHICLE_PAINT, 115, 15), 1);
        assert_eq!(surface("splitter", VEHICLE_PAINT, 115, 63), 0);
        assert_eq!(surface("splitter", VEHICLE_PAINT, 31, 63), 0);
        assert_eq!(surface("roof_scoop", VEHICLE_PAINT, 81, 0), 1);
        assert_eq!(surface("roof_scoop", VEHICLE_PAINT, 117, 63), 0);
    }

    #[test]
    fn signed_uvs_and_degenerate_triangles_cannot_claim_the_body_atlas() {
        let mut stats = Stats::default();
        let uv = [[-0.3, 0.4], [-0.2, 0.4], [-0.3, 0.5]];
        assert_eq!(stats.classify(LOCAL_PAINT, &uv, [0, 1, 2]), LOCAL_PAINT);
        assert_eq!(stats.classify(1, &uv, [0, 1, 2]), LOCAL_PAINT);
        assert_eq!(stats.classify(1, &uv, [0, 1, 1]), LOCAL_PAINT);
        assert_eq!(stats.classify(0, &[[0., 0.]; 3], [0, 1, 2]), 0);
        assert_eq!(stats.bounds, Some([[-0.3, 0.4], [-0.2, 0.5]]));
        assert_eq!(
            (
                stats.triangles,
                stats.painted,
                stats.parametric,
                stats.livery
            ),
            (4, 3, 2, 0)
        );
    }

    #[test]
    #[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
    fn comet_retro_spoiler_roundtrip() -> Res<()> {
        let path = std::env::var_os("VINYL_CATALOG_GAME").ok_or("Missing game path")?;
        let mut cars = Cars::open(std::path::Path::new(&path))?;
        let catalog: Vec<Value> = serde_json::from_slice(include_bytes!("../vehicles.json"))?;
        let car = catalog.iter().find(|c| c["code"] == "cometretro").unwrap();
        let list = cars.accessories(car)?;
        let id = "spoiler_02";
        let option = list.iter().find(|v| v["id"] == id).unwrap();
        assert_eq!(
            list.iter()
                .filter(|p| p["solidVerified"] == true)
                .map(|p| p["id"].as_str().unwrap())
                .collect::<Vec<_>>(),
            ["spoiler_01", "spoiler_02"]
        );
        assert_eq!(
            cars.solid_binding(car, id)?,
            Some(SolidBinding {
                mid: 0x2137908e,
                element: 0x80f1b4ea,
                slot: 0x8cb81681,
                feature: 0x86fb935f,
                panel: 113,
                group: "spoiler".into(),
            })
        );
        assert!(cars.solid_binding(car, "whaletail_wing_01")?.is_none());
        assert!(cars.solid_binding(car, "spoiler_02_hi")?.is_none());
        assert!(cars.solid_binding(car, "splitter_histr_20")?.is_none());
        let mut other = car.clone();
        other["slots"][0]["spec"] = json!("00000000");
        assert!(cars.solid_binding(&other, id)?.is_none());
        assert_eq!(option["group"], "spoiler");
        assert_eq!(option["support"], "remap");
        assert_eq!(option["painted"], 11714);
        assert_eq!(option["triangles"], 12678);
        assert_eq!(option["livery"], 0);
        assert_eq!(option["uvMin"][0], -0.3812255859375);
        let mut raw = Vec::new();
        cars.accessory(car, id, &mut raw)?;
        assert_eq!(&raw[..8], b"VEH3\0\0\0\0");
        let num = |i: usize| u32::from_le_bytes(raw[i..i + 4].try_into().unwrap()) as usize;
        assert_eq!((num(8), num(12)), (10300, 12678));
        let mut at = 16;
        let (mut shell, mut trim) = (0, 0);
        let mut min_y = f32::MAX;
        let mut min_z = f32::MAX;
        while at < raw.len() {
            let (nv, nf) = (num(at), num(at + 4));
            at += 8;
            for _ in 0..nv {
                let f = |i: usize| f32::from_le_bytes(raw[at + i..at + i + 4].try_into().unwrap());
                min_y = min_y.min(f(4));
                min_z = min_z.min(f(8));
                if raw[at + 32] == 207 {
                    shell += 1;
                    assert!(f(24) < 0.);
                } else {
                    trim += 1;
                }
                at += 33;
            }
            at += 13 * nf;
        }
        assert_eq!((shell, trim), (9686, 614));
        assert!((min_y + 2.1349964).abs() < 0.0001 && (min_z - 0.4286992).abs() < 0.0001);
        assert!(cars.accessory(car, "spoiler_99", std::io::sink()).is_err());
        // This car has one COLOR0=113 plastic vertex on a compatible diffuser.
        let conflict = catalog
            .iter()
            .find(|c| c["code"] == "sentinelclassic2")
            .unwrap();
        assert!(
            !cars
                .accessories(conflict)?
                .iter()
                .any(|p| p["solidVerified"] == true)
        );
        Ok(())
    }

    #[test]
    #[ignore = "Set VINYL_CATALOG_GAME to a compatible Game directory"]
    fn dominator_splitter_uses_the_body_shader_in_all_lods() -> Res<()> {
        let path = std::env::var_os("VINYL_CATALOG_GAME").ok_or("Missing game path")?;
        let mut cars = Cars::open(std::path::Path::new(&path))?;
        let catalog: Vec<Value> = serde_json::from_slice(include_bytes!("../vehicles.json"))?;
        let car = catalog.iter().find(|c| c["code"] == "dominator7").unwrap();
        let options = cars.accessories(car)?;
        let mut approved = options.iter().filter(|p| p["nativeVerified"] == true);
        let part = approved.next().unwrap();
        assert!(approved.next().is_none());
        assert_eq!(part["id"], "splitter_01");
        assert_eq!(part["livery"], 2053);
        assert_eq!(part["triangles"], 3039);
        assert!(!cars.native_verified(car, "splitter_histr_04")?);
        let mut read = |name: &str| -> Res<Drawable> {
            let key = name_hash64(name.as_bytes());
            let i = cars
                .current
                .as_ref()
                .unwrap()
                .archive
                .entries
                .iter()
                .position(|e| e.name64 == key)
                .unwrap();
            let (bytes, split) = cars.geometry_data(i)?;
            Ok(read_drawable_with_bound(&bytes[..split], Some(&bytes[split..]))?.drawable)
        };
        for (suffix, paint, body) in [("_hi", 1, 0), ("_mid", 1, 0), ("_mid", 3, 26), ("", 1, 0)] {
            let bumper = read(&format!("dominator7_splitter_01{suffix}"))?;
            let car = read(&format!("dominator7{suffix}"))?;
            assert_eq!(bumper.shaders[paint], car.shaders[body]);
        }
        Ok(())
    }
}
