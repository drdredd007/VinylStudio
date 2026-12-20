//! Read the local vehicle at the selected catalogue entry. Geometry is streamed to
//! the foreground editor and never stored in the user's project or mod.
use crate::{
    Res, hex,
    panels::{Panel, fills_gap, uv_area},
};
use or_io::{
    container::rpf::{Gta6Mount, GtaViKeys, open_at},
    gta6::headerless::*,
};
use serde_json::Value;
use std::{
    fs::File,
    io::Write,
    path::{Path, PathBuf},
};
pub mod accessories;

pub struct Cars {
    source: File,
    packs: PathBuf,
    keys: GtaViKeys,
    current: Option<Gta6Mount>,
    solid: accessories::Cache,
}
impl Cars {
    pub fn open(game: &Path) -> Res<Self> {
        let keys = GtaViKeys::for_install_with(None, Some(&game.join("game_scarlett_master.exe")))?
            .ok_or("No installed resources")?;
        Ok(Self {
            source: File::open(game.join("levels.rpf"))?,
            packs: game.join("packs.rpf"),
            keys,
            current: None,
            solid: Default::default(),
        })
    }
    fn mount_car(&mut self, c: &Value) -> Res<usize> {
        let base = c["base"].as_u64().ok_or("mount")?;
        if self.current.as_ref().map(|m| m.base) != Some(base) {
            self.current = Some(Gta6Mount {
                base,
                archive: open_at(&mut self.source, base, &self.keys)?,
            });
        }
        let m = self.current.as_ref().unwrap();
        let i = c["entry"].as_u64().ok_or("model")? as usize;
        let e = m.archive.entries.get(i).ok_or("Vehicle index")?;
        if e.name64 != hex(&c["high"])? {
            return Err("Other vehicle version".into());
        }
        Ok(i)
    }

    fn geometry_data(&mut self, i: usize) -> Res<(Vec<u8>, usize)> {
        let m = self.current.as_ref().ok_or("Missing vehicle archive")?;
        Self::geometry_at(&mut self.source, m, &self.keys, i)
    }

    fn geometry_at(
        source: &mut File,
        m: &Gta6Mount,
        keys: &GtaViKeys,
        i: usize,
    ) -> Res<(Vec<u8>, usize)> {
        let e = m.archive.entries.get(i).ok_or("Model index")?;
        let split = m
            .archive
            .entry_extras()
            .get(i)
            .ok_or("Model metadata")?
            .nested
            .ok_or("Not model data")?
            .virtual_size as usize
            & !15;
        let bytes = if e.cipher.is_some() {
            m.read_entry_decrypted(source, e, keys)?
        } else {
            m.read_entry(source, e)?
        };
        if split >= bytes.len() {
            return Err("Missing geometry".into());
        }
        Ok((bytes, split))
    }

    pub fn model(&mut self, c: &Value, diagnostic: bool, mut dest: impl Write) -> Res<String> {
        let i = self.mount_car(c)?;
        let (bytes, split) = self.geometry_data(i)?;
        let (a, b) = bytes.split_at(split);
        let drawable = read_drawable_with_bound(a, Some(b))?.drawable;
        let code = c["code"].as_str().ok_or("code")?;
        let levels = drawable
            .levels
            .iter()
            .flatten()
            .next()
            .ok_or("Empty vehicle")?;
        let mut groups = Vec::new();
        let mut areas = vec![0.0f32; drawable.shaders.len()];
        let mut spans = vec![0usize; drawable.shaders.len()];
        for (mi, model) in levels.iter().enumerate() {
            if !model.in_main_view() {
                continue;
            }
            for g in model.geometries.iter().filter_map(|r| r.as_ref().ok()) {
                let Ok(positions) = g.positions.as_ref() else {
                    continue;
                };
                if positions.is_empty()
                    || g.triangles.is_empty()
                    || g.shader as usize >= areas.len()
                {
                    continue;
                }
                let uv = g.vertices.uvs.iter().find(|f| f.0 == 30).map(|p| &p.1);
                let mut weight = 0f32;
                let mut nt = 0usize;
                if let Some(uv) = uv {
                    for &ids in &g.triangles {
                        let det = uv_area(uv, ids).abs();
                        if det > 0. {
                            weight += det * 0.5;
                            nt += 1;
                        }
                    }
                }
                areas[g.shader as usize] += weight;
                spans[g.shader as usize] += nt;
                groups.push((mi, g, positions, uv, weight));
            }
        }
        let mut order = (0..areas.len())
            .filter(|&i| areas[i] > 0.0001)
            .collect::<Vec<_>>();
        order.sort_by(|&u, &v| areas[v].total_cmp(&areas[u]));
        let main = *order.first().ok_or("No UV30 painted panels")?;
        let mut report = format!("{code}\t{}\t{}\t{main}", drawable.name, groups.len());
        for &i in order.iter().take(6) {
            report.push_str(&format!(
                "\t{i},{:08x},{:.4},{}",
                drawable.shaders[i].name_hash, areas[i], spans[i]
            ));
        }
        if diagnostic {
            return Ok(report);
        }
        // A paintable surface uses vehicle paint plus the third UV set. Other
        // shaders can have a much larger, tiled UV span and must not win by area.
        let motorcycle = !drawable.shaders.iter().any(|s| s.name_hash == 0xfa9cc069);
        let valid = |i: usize| {
            drawable.shaders[i].name_hash == 0x4aa38282 && areas[i] > 0.005 && areas[i] <= 1.2
        };
        let main = if !motorcycle && valid(0) {
            0
        } else {
            order
                .iter()
                .copied()
                .find(|&i| valid(i))
                .ok_or_else(|| format!("{code}: unsupported paint layout"))?
        };
        let mut wheels = Vec::new();
        if let Ok(Some(s)) = read_skeleton(a, true) {
            for bone in &s.bones {
                match bone.name.as_str() {
                    "wheel_lf" | "wheel_rf" | "wheel_lr" | "wheel_rr" | "wheel_lm1"
                    | "wheel_rm1" | "wheel_f" | "wheel_r" => {
                        let xyz = bone.inverse_bind[3];
                        if xyz.iter().all(|v| v.is_finite() && v.abs() < 10.0) {
                            wheels.push([-xyz[0], -xyz[1], -xyz[2]]);
                        }
                    }
                    _ => {}
                }
            }
        }
        let mut binary = Vec::with_capacity(2 << 20);
        let mut vc = 0;
        let mut fc = 0;
        let mut valid_tris = 0;
        let body = groups
            .iter()
            .filter_map(|&(_, g, positions, uv, area)| {
                if g.shader as usize != main
                    || area <= 0.00001
                    || positions.len() != g.vertices.normals.len()
                    || positions.len() > 300000
                {
                    return None;
                }
                Some(Panel {
                    positions,
                    uv: uv?,
                    faces: &g.triangles,
                })
            })
            .collect::<Vec<_>>();
        for (mi, g, positions, uv, area) in groups {
            if positions.len() != g.vertices.normals.len() || positions.len() > 300000 {
                continue;
            }
            let material = drawable.shaders[g.shader as usize].name_hash;
            let paint = area > 0.00001
                && material == 0x4aa38282
                && (g.shader as usize == main
                    || uv.is_some_and(|uv| {
                        fills_gap(
                            Panel {
                                positions,
                                uv,
                                faces: &g.triangles,
                            },
                            body.iter().copied(),
                        )
                    }));
            let kind = if paint {
                1
            } else if material == 0xfa9cc069 {
                2
            } else if material == 0x4aa38282 && mi < 2 {
                3
            } else {
                0
            };
            if vc + positions.len() > 1200000 || fc + g.triangles.len() > 1800000 {
                return Err("Vehicle too complex".into());
            }
            let colors = g.vertices.colours.iter().find(|v| v.0 == 25).map(|p| &p.1);
            let mut triangles = Vec::new();
            for &idx in &g.triangles {
                if idx.iter().any(|&i| i as usize >= positions.len()) {
                    continue;
                }
                let mut tag = kind;
                if paint {
                    if uv.is_none_or(|uv| uv_area(uv, idx) == 0.) {
                        tag = 3;
                    } else {
                        valid_tris += 1;
                    }
                }
                if kind == 0 && mi >= 2 && positions.len() > 20000 {
                    continue;
                }
                triangles.push((idx, tag));
            }
            if triangles.is_empty() {
                continue;
            }
            binary.extend((positions.len() as u32).to_le_bytes());
            binary.extend((triangles.len() as u32).to_le_bytes());
            for (i, p) in positions.iter().enumerate() {
                for &n in p.iter().chain(g.vertices.normals[i].iter()) {
                    binary.extend(
                        (if n.is_finite() && n.abs() < 45.0 {
                            n
                        } else {
                            0.0
                        })
                        .to_le_bytes(),
                    );
                }
                for x in uv.and_then(|x| x.get(i)).copied().unwrap_or_default() {
                    binary.extend((if x.is_finite() { x } else { 0.0 }).to_le_bytes())
                }
                binary.push(
                    colors
                        .and_then(|v| v.get(i))
                        .map(|c| (c[3] * 255.0).round() as u8)
                        .unwrap_or(63),
                );
            }
            for (idx, tag) in &triangles {
                for n in idx {
                    binary.extend(n.to_le_bytes());
                }
                binary.push(*tag);
            }
            vc += positions.len();
            fc += triangles.len();
        }
        if valid_tris < 32 {
            return Err(format!("{code}: no usable UV triangles").into());
        }
        dest.write_all(b"VEH3")?;
        dest.write_all(&(wheels.len() as u32).to_le_bytes())?;
        for wheel in &wheels {
            for v in wheel {
                dest.write_all(&v.to_le_bytes())?
            }
        }
        dest.write_all(&(vc as u32).to_le_bytes())?;
        dest.write_all(&(fc as u32).to_le_bytes())?;
        dest.write_all(&binary)?;
        Ok(format!(
            "{report}\t{vc}\t{fc}\t{valid_tris}\t{main}\t{}",
            wheels.len()
        ))
    }
}
