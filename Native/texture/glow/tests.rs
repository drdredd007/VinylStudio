use super::*;
use or_io::codec::texture::{GrcTextureFormat, decode_texture_data};

fn decode(bytes: &[u8], w: usize) -> Result<Vec<u8>> {
    Ok(decode_texture_data(GrcTextureFormat::BC7, w as _, w as _, bytes)?.data)
}
fn verify(alpha: [u8; 16], mask: [u8; 16], exact: bool) -> Result<()> {
    let px = alpha.map(|a| [177, 11, 220, a]);
    let (mut original, mut encoded) = (vec![], vec![]);
    bc7(&px, &mut original);
    block(&px, mask, &mut encoded);
    if mask == [0; 16] {
        assert_eq!(original, encoded);
    }
    let before = decode(&original, 4)?;
    let after = decode(&encoded, 4)?;
    for (i, p) in after.chunks_exact(4).enumerate() {
        assert_eq!(p[0], before[i * 4]);
        assert!((128..=129).contains(&p[1]) && p[3] >= 254);
        let slot = p[2] >> 4;
        assert!(slot <= 5);
        if p[0] == 128 || mask[i] == 0 {
            assert_eq!(slot, 0);
        } else if exact {
            assert_eq!(slot, mask[i]);
        }
    }
    Ok(())
}

#[test]
fn material_choices_preserve_daylight_and_unmarked_pixels() -> Result<()> {
    for i in 0..=255 {
        verify(
            [i; 16],
            std::array::from_fn(|j| (j + i as usize) as u8 % 6),
            true,
        )?;
        let a = std::array::from_fn(|j| if j % 2 == 0 { 255 } else { i });
        for s in 1..=5 {
            verify(a, [s; 16], true)?;
        }
        verify(
            std::array::from_fn(|j| i.wrapping_add(j as u8)),
            [0; 16],
            true,
        )?;
    }
    // Both orientations of the anchor and densely antialiased blocks.
    let mut seed = 7761u32;
    let mut random = || {
        seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        (seed >> 24) as u8
    };
    for _ in 0..1024 {
        verify(
            std::array::from_fn(|_| random()),
            std::array::from_fn(|_| random() % 6),
            false,
        )?;
    }
    Ok(())
}

#[test]
fn mip_chain_keeps_paint_and_weights_only_visible_ink() -> Result<()> {
    let mut mask = vec![0u8; 32 * 32];
    let mut ink = vec![[88, 122, 221, 0]; 32 * 32];
    for n in 0..ink.len() {
        if n % 4 < 2 {
            ink[n][3] = 255;
            mask[n] = 3;
        } else {
            mask[n] = 5;
        }
    }
    assert_eq!(lower(&mask, &ink, 32)[..2], [3, 0]);
    let plain = super::super::mips(ink.clone(), 32, 6, None);
    let glow = super::super::mips(ink, 32, 6, Some(&mask));
    assert_eq!(plain[1], glow[1]);
    for level in 0..6 {
        let w = 32 >> level;
        let a = decode(&plain[0][level], w)?;
        let b = decode(&glow[0][level], w)?;
        assert!(b.chunks_exact(4).any(|p| p[2] >> 4 == 3));
        for (x, y) in a.chunks_exact(4).zip(b.chunks_exact(4)) {
            assert_eq!(x[0], y[0]);
            assert_eq!(y[2] >> 4, if x[0] > 128 { 3 } else { 0 });
        }
    }
    Ok(())
}

#[test]
fn masks_are_optional_but_must_match_the_manifest() -> Result<()> {
    use serde_json::Value::{Bool, Null};
    use std::fs;
    let dir = std::env::temp_dir().join(format!("vinyl-light-{}", std::process::id()));
    fs::create_dir(&dir)?;
    let images = dir.join("images");
    fs::create_dir(&images)?;
    let path = images.join("test.glow");
    assert!(read(&dir, "test", &Null)?.is_none());
    assert!(read(&dir, "test", &Bool(true)).is_err());
    for bytes in [vec![1; 10], vec![0; SIZE], vec![6; SIZE]] {
        fs::write(&path, bytes)?;
        assert!(read(&dir, "test", &Bool(true)).is_err());
    }
    fs::write(&path, vec![4; SIZE])?;
    assert!(read(&dir, "test", &Bool(false)).is_err());
    assert_eq!(read(&dir, "test", &Bool(true))?.unwrap(), vec![4; SIZE]);
    fs::remove_file(path)?;
    fs::remove_dir(images)?;
    fs::remove_dir(dir)?;
    Ok(())
}

// An already quantized, previously decoded reference mask should pass a
// second encode without changing a single material selector.
#[test]
#[ignore = "Set VINYL_GLOW_REFERENCE to a directory with day.png and baked.glow"]
fn reencode_reference() -> Result<()> {
    let path = std::path::PathBuf::from(
        std::env::var_os("VINYL_GLOW_REFERENCE").ok_or("Missing directory")?,
    );
    let image = super::super::load_png(path.join("day.png"))?;
    assert_eq!((image.width, image.height), (2048, 2048));
    let px: Vec<Pixel> = image
        .data
        .chunks_exact(4)
        .map(|p| p.try_into().unwrap())
        .collect();
    let mask = std::fs::read(path.join("baked.glow"))?;
    assert_eq!(mask.len(), px.len());
    assert!(mask.iter().all(|&b| b <= 5));
    let original = super::super::mips(px.clone(), 2048, 12, None);
    let lit = super::super::mips(px, 2048, 12, Some(&mask));
    assert_eq!(lit[1], original[1], "Diffuse mip chain changed");
    for i in 0..12 {
        let w = 2048 >> i;
        let plain = decode(&original[0][i], w)?;
        let actual = decode(&lit[0][i], w)?;
        let mut errors = 0;
        for (j, p) in actual.chunks_exact(4).enumerate() {
            assert_eq!(p[0], plain[j * 4], "Coverage changed at {w} {j}");
            if p[0] == 128 {
                assert_eq!(p[2] >> 4, 0);
            }
            if i == 0 && p[2] >> 4 != mask[j] {
                errors += 1;
            }
        }
        assert_eq!(errors, 0, "Changed material selectors");
    }
    Ok(())
}
