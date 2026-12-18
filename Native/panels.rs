//! Match independently shaded inserts to the body's paint atlas.
//! Position alone would also match trim around the same opening.
use std::collections::{HashMap, hash_map::Entry};

#[derive(Clone, Copy)]
pub struct Panel<'a> {
    pub positions: &'a [[f32; 3]],
    pub uv: &'a [[f32; 2]],
    pub faces: &'a [[u32; 3]],
}

// Signed twice-area. Keep the same acceptance criteria for material selection,
// panel matching, the preview and the exported paint mask.
pub fn uv_area(uv: &[[f32; 2]], face: [u32; 3]) -> f32 {
    let [p, q, r] = face.map(|i| uv.get(i as usize).copied().unwrap_or([-5.; 2]));
    if !p
        .iter()
        .chain(&q)
        .chain(&r)
        .all(|s| (-0.002..=1.002).contains(s))
    {
        return 0.;
    }
    let det = (q[0] - p[0]) * (r[1] - p[1]) - (r[0] - p[0]) * (q[1] - p[1]);
    if (1e-10..0.06).contains(&det.abs()) {
        det
    } else {
        0.
    }
}

type Vertex = [u32; 5];
type Edge = (Vertex, Vertex);

impl Panel<'_> {
    fn vertex(&self, index: u32) -> Option<Vertex> {
        let &[x, y, z] = self.positions.get(index as usize)?;
        let &[u, v] = self.uv.get(index as usize)?;
        if ![x, y, z].iter().all(|n| n.is_finite() && n.abs() < 45.) {
            return None;
        }
        Some([x, y, z, u, v].map(|n| if n == 0. { 0 } else { n.to_bits() }))
    }

    fn edges(&self, face: [u32; 3]) -> Option<[(Edge, i8); 3]> {
        let area = uv_area(self.uv, face);
        if area == 0. {
            return None;
        }
        let [a, b, c] = face.map(|i| self.vertex(i));
        let (a, b, c) = (a?, b?, c?);
        // Relative side in UV space, independent of vertex indices and winding.
        let side = if area > 0. { 1 } else { -1 };
        Some([(a, b), (b, c), (c, a)].map(|(p, q)| {
            if p < q {
                ((p, q), side)
            } else {
                ((q, p), -side)
            }
        }))
    }
}

pub fn fills_gap<'a>(insert: Panel<'_>, body: impl Iterator<Item = Panel<'a>>) -> bool {
    let mut rim = HashMap::new();
    for &face in insert.faces {
        let Some(edges) = insert.edges(face) else {
            return false;
        };
        for (edge, side) in edges {
            match rim.entry(edge) {
                Entry::Vacant(e) => {
                    e.insert(side);
                }
                Entry::Occupied(mut e) if *e.get() == -side => {
                    e.insert(0);
                }
                _ => return false, // Overlapping or non-manifold insert
            }
        }
    }
    rim.retain(|_, side| *side != 0);
    if rim.len() < 3 {
        return false;
    }
    // Require a single neighbour on the opposite UV side along the entire
    // perimeter. Partial seams, tiled trim and duplicate faces cannot qualify.
    for panel in body {
        for &face in panel.faces {
            let Some(edges) = panel.edges(face) else {
                continue;
            };
            for (edge, side) in edges {
                if let Some(expected) = rim.get_mut(&edge) {
                    if *expected != -side {
                        return false;
                    }
                    *expected = 0;
                }
            }
        }
    }
    rim.values().all(|&side| side == 0)
}

#[cfg(test)]
mod tests {
    use super::*;

    // A two-triangle insert with an independent neighbour along each outer edge.
    const XY: [[f32; 2]; 8] = [
        [0.4, 0.4],
        [0.5, 0.4],
        [0.5, 0.5],
        [0.4, 0.5],
        [0.4, 0.3],
        [0.6, 0.4],
        [0.5, 0.6],
        [0.3, 0.5],
    ];
    const BODY: [[u32; 3]; 4] = [[0, 1, 4], [2, 1, 5], [2, 3, 6], [3, 0, 7]];
    const PATCH: [[u32; 3]; 2] = [[0, 1, 2], [0, 2, 3]];

    #[test]
    fn only_a_complete_matching_hole_is_paintable() {
        let xyz = XY.map(|[x, y]| [x, y, 0.]);
        let insert = Panel {
            positions: &xyz,
            uv: &XY,
            faces: &PATCH,
        };
        let body = Panel {
            faces: &BODY,
            ..insert
        };
        assert!(fills_gap(insert, [body].into_iter()));
        let half = Panel {
            faces: &BODY[..2],
            ..body
        };
        let other = Panel {
            faces: &BODY[2..],
            ..body
        };
        assert!(fills_gap(insert, [half, other].into_iter()));
        assert!(!fills_gap(insert, [half].into_iter()));
        assert!(!fills_gap(insert, [body, half].into_iter()));
        assert!(!fills_gap(insert, [insert].into_iter()));
        let mut shifted = xyz;
        shifted[0][2] = 0.001;
        let mut remapped = XY;
        remapped[3][0] += 0.001;
        assert!(!fills_gap(
            Panel {
                positions: &shifted,
                ..insert
            },
            [body].into_iter()
        ));
        assert!(!fills_gap(
            Panel {
                uv: &remapped,
                ..insert
            },
            [body].into_iter()
        ));
    }

    #[test]
    fn bad_or_ambiguous_uvs_do_not_expand_paint() {
        let xyz = XY.map(|[x, y]| [x, y, 0.]);
        let body = Panel {
            positions: &xyz,
            uv: &XY,
            faces: &BODY,
        };
        for faces in [
            &[[0, 1, 2], [0, 2, 3], [0, 1, 2]][..],
            &[[0, 1, 2], [0, 2, 3], [0, 1, 1]],
            &[[0, 1, 2], [0, 2, 3], [0, 1, 999]],
            &[],
        ] {
            assert!(!fills_gap(Panel { faces, ..body }, [body].into_iter()));
        }
        let mut nan = XY;
        nan[0][0] = f32::NAN;
        assert_eq!(uv_area(&nan, PATCH[0]), 0.);
        assert_eq!(uv_area(&XY, [0, 1, 2]), -uv_area(&XY, [0, 2, 1]));
    }
}
