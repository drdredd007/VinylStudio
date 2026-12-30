"""Materialize the pinned public OpenRage reader, never the game or its data.

All fetched inputs are checked against the source index before building.
Only the copy under work/ is patched. Requires Python 3.11+.
"""
from pathlib import Path
import argparse
import hashlib
import json
import tarfile
import tomllib
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
WORK = ROOT / "work"
REVISION = "5f5c0d5dd4e38c6938434a289377b9694ededafc"
URL = f"https://codeload.github.com/ragetools/openrage/tar.gz/{REVISION}"
INDEX = ROOT / "Scripts" / "openrage.sha256"


def write(path: Path, data: bytes):
    if not path.resolve().is_relative_to(WORK.resolve()):
        raise ValueError(f"Outside the build directory: {path}")
    if not path.exists() or path.read_bytes() != data:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)


def materialize(source: Path | None):
    hashes = dict(line.split("  ", 1)[::-1] for line in INDEX.read_text("utf-8").splitlines())
    upstream = WORK / "openrage"

    def accept(name, data):
        if hashlib.sha256(data).hexdigest() != hashes[name]:
            raise ValueError(f"OpenRage revision mismatch in {name}")
        write(upstream / name, data)
        del hashes[name]

    for name in list(hashes):
        if "\\" in name or ":" in name or not (upstream / name).resolve().is_relative_to(upstream.resolve()):
            raise ValueError(name)
        path = (source or upstream) / name
        if path.is_file() and (source or hashlib.sha256(path.read_bytes()).hexdigest() == hashes[name]):
            accept(name, path.read_bytes())
    if hashes and not source:
        prefix = f"openrage-{REVISION}/"
        with urllib.request.urlopen(URL, timeout=120) as stream, tarfile.open(fileobj=stream, mode="r|gz") as archive:
            for entry in archive:
                if not entry.name.startswith(prefix) or not entry.isfile():
                    continue
                name = entry.name[len(prefix):]
                if name in hashes and entry.size < 4 << 20:
                    accept(name, archive.extractfile(entry).read())
                    if not hashes:
                        break
    if hashes:
        raise ValueError(f"Missing OpenRage inputs: {list(hashes)[:4]}")
    return upstream


def toml(v):
    if isinstance(v, dict):
        return "{ " + ", ".join(k + " = " + toml(x) for k, x in v.items()) + " }"
    return json.dumps(v)


def prepare(src: Path):
    crate = src / "crates/io/or-io"
    reader = WORK / "reader"
    copy = reader / "or-io"
    info = tomllib.loads((src / "Cargo.toml").read_text("utf-8"))["workspace"]
    cfg = (crate / "Cargo.toml").read_text("utf-8").split("[dev-dependencies]")[0]
    data = tomllib.loads(cfg)
    lines = ['[workspace]', 'members = ["or-io"]', 'resolver = "2"', '[workspace.package]']
    for k, v in data["package"].items():
        if isinstance(v, dict) and v.get("workspace"):
            lines.append(f"{k} = {toml(info['package'][k])}")
    lines.append("[workspace.dependencies]")
    for k, v in data["dependencies"].items():
        if isinstance(v, dict) and v.get("workspace"):
            dep = info["dependencies"][k]
            if isinstance(dep, dict) and "path" in dep:
                dep["path"] = (Path("../openrage") / dep["path"]).as_posix()
            lines.append(f"{k} = {toml(dep)}")
    write(reader / "Cargo.toml", ("\n".join(lines)+"\n").encode())
    write(copy / "Cargo.toml", cfg.replace("[dependencies]", '[dependencies]\nblake3 = "1"').encode())
    # Expose read-only plans and the in-memory PSO checksum. The application stores
    # their changes as overlays, without calling a writer on an installed file.
    for name in INDEX.read_text("utf-8").splitlines():
        relative = name.split("  ", 1)[1]
        if not relative.startswith(("crates/io/or-io/src/", "crates/io/or-io/data/")):
            continue
        path = src / relative
        dest = copy / path.relative_to(crate)
        body = path.read_bytes()
        if path.name == "gta6_patch.rs":
            text = body.decode("utf-8")
            anchor = "    // A stream fills "
            if text.count(anchor) != 1:
                raise ValueError("Unexpected compression API")
            text = text.replace(anchor, """    if content.len() > (1 << 20) {
        // Most tables with padding fit at a regular compression level.
        // Tight rows fall through to the cached exact-length encoder.
        if let Some(stream) = deflate(content, 9, zlib) {
            if let Some(exact) = fill(&stream, zlib, len) {
                return Ok((exact, stream.len(), false));
            }
        }
        if let Some(stream) = parts::cached_stream(content, zlib) {
            if let Some(exact) = fill(&stream, zlib, len) {
                return Ok((exact, stream.len(), true));
            }
        }
    }
""" + anchor)
            # A busy PC can exhaust the reader's time estimate before the
            # 256 KiB pass for a tight localized product dictionary. Give
            # these small tables one bounded, reproducible attempt first.
            anchor = "    let Some(optimal) = optimal_parse(content, zlib, go) else {"
            if text.count(anchor) != 1:
                raise ValueError("Unexpected compression fallback")
            text = text.replace(anchor, """    if content.len() <= 512 * 1024
        && content.get(16..20) == Some(b"0DRP")
        && content.get(20..24) == Some(&122u32.to_le_bytes())
    {
        if let Some(options) = parse_options(48, 12, zopfli::Options::default().maximum_block_splits) {
            let cuts = even_cuts(content.len(), 256 * 1024);
            let Some(stream) = parse_with(content, zlib, options, &cuts, go) else {
                return Err((shortest, usize::MAX, None));
            };
            if let Some(out) = fill(&stream, zlib, len) {
                return Ok((out, stream.len(), true));
            }
        }
    }
""" + anchor)
            body = (text + """
impl PatchPlan {
    pub fn comet_ranges(&self) -> &[(u64, Vec<u8>)] { &self.writes }
}
#[path = "vinyl_parts.rs"] mod parts;
""").encode()
            write(dest.with_name("vinyl_parts.rs"), (ROOT / "Native/parts.rs").read_bytes())
        elif path == crate / "src/meta/binary/pso/mod.rs":
            body += b"""
/// Refresh a supported frame on an in-memory copy, and verify it.
pub fn vinyl_checksum(data: &mut [u8]) -> Option<u32> {
    chks::write_checksum(data);
    chks::checksum(data)
}
"""
        elif path == crate / "src/gta6/ttpf/write/mod.rs":
            body += b"""
impl TexturePack {
    pub fn comet_rows(&self, index: usize) -> Option<&[Vec<u8>]> {
        self.replaced.0.get(&index).map(Vec::as_slice)
    }

    // A verified sparse copy is safe for in-memory replacement. Never change
    // the file on disk or weaken the reader's general completeness check.
    pub fn comet_verify_sparse(&mut self, digest: blake3::Hash) -> std::io::Result<bool> {
        if !self.sparse || !matches!(self.envelope, Envelope::Rows)
            || self.file_rows().last().map(|r| r.offset) != Some(self.on_disk)
        {
            return Ok(false);
        }
        let mut hash = blake3::Hasher::new();
        hash.update_reader(File::open(self.path())?)?;
        if hash.count() == self.on_disk && hash.finalize() == digest {
            self.sparse = false;
        }
        Ok(self.is_complete())
    }
}
"""
        write(dest, body)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, help="Local clean OpenRage checkout (optional)")
    options = parser.parse_args()
    prepare(materialize(options.source))
    print("Prepared verified OpenRage inputs", REVISION)
