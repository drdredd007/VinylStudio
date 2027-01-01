//! Control-map material selectors for emissive ink. R remains identical
//! to the ordinary design, including antialiasing and transparent texels.
//! Diffuse RGB is always encoded by the ordinary BC1 path.
use super::{Pixel, Result, W, bc7, mode6, selectors};
use std::path::Path;

pub(crate) const GAIN: [f32; 6] = [0., 0.115, 0.38, 0.92, 2.55, 13.4];
const SIZE: usize = 2048 * 2048;

#[cfg(test)]
mod tests;

pub(crate) fn read(dir: &Path, id: &str, flag: &serde_json::Value) -> Result<Option<Vec<u8>>> {
    let path = dir.join("images").join(format!("{id}.glow"));
    let invalid = crate::tr(
        "Повреждена маска свечения. Пересобери проект.",
        "Invalid glow mask. Rebuild the design.",
    );
    if flag.is_null() || flag == false {
        return if path.try_exists()? {
            Err(invalid.into())
        } else {
            Ok(None)
        };
    }
    if flag != true
        || !std::fs::metadata(&path).is_ok_and(|f| f.is_file() && f.len() == SIZE as u64)
    {
        return Err(invalid.into());
    }
    let bytes = std::fs::read(path)?;
    if bytes.len() != SIZE || !(1..GAIN.len()).contains(&(*bytes.iter().max().unwrap() as usize)) {
        return Err(invalid.into());
    }
    Ok(Some(bytes))
}

// Average in light space, weighting by the same ink coverage as RGB.
pub(super) fn lower(mask: &[u8], ink: &[Pixel], w: usize) -> Vec<u8> {
    let p = w / 2;
    (0..p * p)
        .map(|i| {
            let j = 2 * (i / p) * w + 2 * (i % p);
            let mut energy = 0.;
            let mut total = 0.;
            for k in [j, j + 1, j + w, j + w + 1] {
                let alpha = ink[k][3] as f32;
                total += alpha;
                energy += GAIN[mask[k] as usize] * alpha;
            }
            if energy == 0. {
                return 0;
            }
            let gain = energy / total;
            GAIN.windows(2)
                .position(|s| gain < (s[0] + s[1]) * 0.5)
                .unwrap_or(GAIN.len() - 1) as u8
        })
        .collect()
}
fn mix(p: u8, q: u8, w: i32) -> u8 {
    ((p as i32 * (64 - w) + q as i32 * w + 32) >> 6) as u8
}

// Uniform coverage frees all sixteen interpolation points for the five
// brightness steps. Preserve the shared low bit of each mode 6 endpoint.
fn flat(out: &mut Vec<u8>, slots: [u8; 16], red: u8) {
    let hi = *slots.iter().max().unwrap();
    let bit = red & 1;
    let a = [red, 128 + bit, 8 + bit, 254 + bit];
    let mut b = a;
    b[2] += hi * 16;
    let indices = slots.map(|n| {
        let want = a[2] + n * 16;
        (0..16)
            .min_by_key(|&j| mix(a[2], b[2], W[j]).abs_diff(want))
            .unwrap() as u8
    });
    mode6([a, b], indices, out);
}
// On edges use independent selectors for the material and ink coverage.
// BC7 mode 5, R rotated into the scalar channel. Only take this path if
// it is capable of reproducing the exact original coverage at every texel.
fn edges(out: &mut Vec<u8>, slots: [u8; 16], r: [u8; 16]) -> bool {
    let mut lo = *r.iter().min().unwrap();
    let mut hi = *r.iter().max().unwrap();
    let vals = [lo, mix(lo, hi, 21), mix(lo, hi, 43), hi];
    let mut reds = [0u8; 16];
    for (i, &v) in r.iter().enumerate() {
        let Some(k) = vals.iter().position(|&x| x == v) else {
            return false;
        };
        reds[i] = k as u8;
    }
    // Four blue selectors. Keep zero exact and never round an isolated
    // high-intensity detail up into a brighter material.
    let top = (*slots.iter().max().unwrap()).max(3);
    let (mut b0, mut b1) = (4u8, 4 + 8 * top);
    let band = [0, 21, 43, 64].map(|w| mix(8, 8 + top * 16, w) >> 4);
    let mut blues = slots.map(|s| band.iter().rposition(|&b| b <= s).unwrap() as u8);
    if blues[0] > 1 {
        std::mem::swap(&mut b0, &mut b1);
        blues.iter_mut().for_each(|i| *i = 3 - *i)
    }
    if reds[0] > 1 {
        std::mem::swap(&mut lo, &mut hi);
        reds.iter_mut().for_each(|i| *i = 3 - *i)
    }
    let mut value = 32u128 | (1u128 << 6);
    let mut pos = 8;
    for k in [127, 127, 64, 64, b0, b1] {
        value |= (k as u128) << pos;
        pos += 7
    }
    for k in [lo, hi] {
        value |= (k as u128) << pos;
        pos += 8
    }
    for channel in [blues, reds] {
        for (i, t) in channel.iter().enumerate() {
            value |= (*t as u128) << pos;
            pos += if i == 0 { 1 } else { 2 };
        }
    }
    debug_assert_eq!(pos, 128);
    out.extend(value.to_le_bytes());
    true
}

pub(super) fn block(ink: &[Pixel; 16], mut slots: [u8; 16], out: &mut Vec<u8>) {
    // The first nonzero 4-bit ink selector starts at alpha 8.
    for (p, s) in ink.iter().zip(&mut slots) {
        if p[3] < 8 {
            *s = 0
        }
    }
    if slots.iter().all(|&s| s == 0) {
        bc7(ink, out);
        return;
    }
    let ix = selectors(ink);
    let red = ix.map(|i| mix(128, 255, W[i as usize]));
    if red.iter().all(|&r| r == red[0]) {
        flat(out, slots, red[0]);
    } else if !edges(out, slots, red) {
        // Fine multilevel antialiasing requires all the original coverage
        // selectors. Find the closest blue ramp without lighting any gap.
        let mut best = (u32::MAX, 8, 9);
        for lo in 0..=5 {
            'curve: for hi in 0..=5 {
                let (u, v) = (8 + 16 * lo, 9 + 16 * hi);
                let mut err = 0;
                for k in 0..16 {
                    let b = mix(u, v, W[ix[k] as usize]);
                    let j = b >> 4;
                    if slots[k] == 0 && j != 0 {
                        continue 'curve;
                    }
                    let delta = slots[k].abs_diff(j) as u32;
                    err += delta * delta * (1 + ink[k][3] as u32);
                    if j != 0 {
                        err += b.abs_diff((j << 4) + 8) as u32;
                    }
                }
                if err < best.0 {
                    best = (err, u, v);
                }
            }
        }
        mode6([[128, 128, best.1, 254], [255, 129, best.2, 255]], ix, out);
    }
}
