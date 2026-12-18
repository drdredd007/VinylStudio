// A complete generation is selected once, before the first read. Keep bytes in memory
// so changing the library while the title runs never mixes two generations.
fn checked_part(folder: &Path, index: usize, digest: &str) -> io::Result<()> {
    let mut f = File::open(folder.join(FRAGMENTS[index]))?;
    let mut footer = [0u8; 32];
    f.seek(SeekFrom::End(-32))?;
    f.read_exact(&mut footer)?;
    if blake3::Hash::from_bytes(footer).to_hex().as_str() != digest {
        return Err(io::Error::other(
            "VinylStudio generation has mismatched files",
        ));
    }
    Ok(())
}
fn bind_studio(game: &Path, studio: &Path, sam: Option<&Path>) -> io::Result<bool> {
    let mut selected = String::new();
    File::open(studio.join("active.txt"))?
        .take(64)
        .read_to_string(&mut selected)?;
    let id = selected.trim();
    if id.is_empty() || id == "off" {
        return Ok(false);
    }
    if id.len() != 32 || !id.bytes().all(|c| c.is_ascii_hexdigit()) {
        return Err(io::Error::other("Invalid VinylStudio selection"));
    }
    let set = studio.join("sets").join(id);
    let mut receipt = String::new();
    File::open(set.join("ready"))?
        .take(1024)
        .read_to_string(&mut receipt)?;
    let lines: Vec<_> = receipt.lines().collect();
    let expanded = match (lines.first().copied(), lines.len()) {
        (Some("VINYL1"), 8) => false,
        (Some("VINYL2"), 10) => true,
        _ => return Err(io::Error::other("Incomplete VinylStudio generation")),
    };
    if lines[1] != id {
        return Err(io::Error::other("Incomplete VinylStudio generation"));
    }
    checked_part(&set, 2, lines[3])?;
    let paint = open_entry(game, &set, 2)?;
    let (shop, wing) = if let Some(basis) = sam {
        for i in 0..3 {
            checked_part(basis, i, lines[5 + i])?;
        }
        let combined = set.join("comet");
        checked_part(&combined, 0, lines[4])?;
        (open_entry(game, &combined, 0)?, open_entry(game, basis, 1)?)
    } else {
        checked_part(&set, 0, lines[2])?;
        let source = File::open(game.join(TARGETS[1]))?;
        let key = filekey(source.as_raw_handle()).ok_or_else(io::Error::last_os_error)?;
        (
            open_entry(game, &set, 0)?,
            Entry {
                key,
                layer: Layer::empty(source.metadata()?.len()),
                _source: source,
            },
        )
    };
    let mut files = vec![shop, wing, paint];
    if expanded {
        for (i, digest) in [(3, lines[8]), (4, lines[9])] {
            checked_part(&set, i, digest)?;
            files.push(open_entry(game, &set, i)?);
        }
        tracing::info!("VinylStudio extended catalogue v2");
    }
    let texpath = normalized(&game.join(TARGETS[2]).canonicalize()?.to_string_lossy());
    ACTIVE
        .set(Library {
            files,
            texpath,
            has_wing: sam.is_some(),
        })
        .map_err(|_| io::Error::other("Already mounted"))?;
    tracing::info!(
        generation = id,
        samurai = sam.is_some(),
        "VinylStudio mounted read-only library"
    );
    Ok(true)
}
