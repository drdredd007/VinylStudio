//! One immutable, verified generation per process. Never use a path supplied
//! by a .vinyl project to decide which game files a mod can overlay.
use crate::vf::{FRAGMENTS, Layer, TARGETS};
use std::env;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::os::windows::{
    fs::{MetadataExt, OpenOptionsExt},
    io::AsRawHandle,
};
use std::path::{Path, PathBuf};
use std::sync::{
    OnceLock,
    atomic::{AtomicBool, Ordering},
};
use windows_sys::Win32::{
    Foundation::{FILETIME, HANDLE},
    Storage::FileSystem::{
        BY_HANDLE_FILE_INFORMATION as Info, FILE_ATTRIBUTE_REPARSE_POINT,
        FILE_FLAG_OPEN_REPARSE_POINT, GetFileInformationByHandle,
    },
};

pub struct Host {
    pub folder: PathBuf,
    pub tequila_root: Option<PathBuf>,
}
pub static HOST: OnceLock<Host> = OnceLock::new();
pub static INSTALLED: AtomicBool = AtomicBool::new(false);
static SET: OnceLock<Option<Vec<Asset>>> = OnceLock::new();
static LOG: OnceLock<File> = OnceLock::new();

pub fn report(message: std::fmt::Arguments<'_>) {
    if let Some(mut out) = LOG.get() {
        let _ = out.write_all(format!("{message}\r\n").as_bytes());
    }
}

fn invalid(s: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, s)
}

fn regular(path: &Path) -> io::Result<()> {
    if !path.is_absolute() {
        return Err(invalid("Expected an absolute path"));
    }
    for p in path.ancestors() {
        if fs::symlink_metadata(p)?.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            return Err(invalid("Expected a regular directory or file"));
        }
    }
    Ok(())
}
fn text(p: &Path, limit: u64) -> io::Result<String> {
    regular(p)?;
    let mut result = String::new();
    File::open(p)?.take(limit + 1).read_to_string(&mut result)?;
    if result.len() as u64 > limit {
        return Err(invalid("Record too long"));
    }
    Ok(result.trim_start_matches('\u{feff}').trim().to_owned())
}
fn database(folder: &Path, game: &Path) -> io::Result<Vec<Asset>> {
    let pick = folder.join("native.txt");
    if !pick.try_exists()? || folder.join("disabled").try_exists()? {
        return Ok(vec![]);
    }
    let id = text(&pick, 64)?;
    if id == "off" || id.is_empty() {
        return Ok(vec![]);
    }
    if id.len() != 32 || !id.bytes().all(|v| v.is_ascii_hexdigit()) {
        return Err(invalid("Invalid library selection"));
    }
    let legacy = folder.join("active.txt");
    if legacy.try_exists()? && !matches!(text(&legacy, 64)?.as_str(), "" | "off") {
        return Err(invalid(
            "Legacy integration still active. Reconnect in the editor.",
        ));
    }
    let dir = folder.join("sets").join(&id);
    let receipt = text(&dir.join("ready"), 1024)?;
    let parts: Vec<_> = receipt.lines().collect();
    if parts.len() != 10 || parts[0] != "VINYL2" || parts[1] != id {
        return Err(invalid("Incomplete catalogue generation"));
    }
    let mut assets = Vec::new();
    for (kind, field) in [(0, 2), (2, 3), (3, 8), (4, 9)] {
        let p = dir.join(FRAGMENTS[kind]);
        let actual = game.join(TARGETS[kind]);
        regular(&p)?;
        regular(&actual)?;
        let mut f = File::open(p)?;
        let mut digest = [0; 32];
        f.seek(SeekFrom::End(-32))?;
        f.read_exact(&mut digest)?;
        if blake3::Hash::from_bytes(digest).to_hex().as_str() != parts[field] {
            return Err(invalid("Mismatched library fragments"));
        }
        let layer = Layer::load(&dir, game, kind)?;
        let key =
            file_info(File::open(&actual)?.as_raw_handle()).ok_or_else(io::Error::last_os_error)?;
        let identity = identity(&key);
        if identity.1 == 0 || assets.iter().any(|a: &Asset| a.id == identity) {
            return Err(invalid("Ambiguous game file identity"));
        }
        // Version the DirectStorage cache using the original timestamp and
        // content, even if an updated design has the same compressed length.
        let mut hasher = blake3::Hasher::new();
        hasher.update(&stamp(key.ftLastWriteTime).to_le_bytes());
        hasher.update(&digest);
        let tag = u64::from_le_bytes(hasher.finalize().as_bytes()[..8].try_into().unwrap());
        let modified = 125911584000000000 + tag % 9_460_800_000_000_000;
        let spans = layer
            .test_spans()
            .into_iter()
            .map(|(at, n)| (at, at + n as u64, AtomicBool::new(false)))
            .collect();
        report(format_args!(
            "{} {} -> {} bytes",
            TARGETS[kind],
            layer.original(),
            layer.len()
        ));
        assets.push(Asset {
            kind,
            layer,
            id: identity,
            modified,
            spans,
        });
    }
    report(format_args!("Ready {id}"));
    Ok(assets)
}
fn game_root(tequila: bool) -> Option<PathBuf> {
    if env::var_os("LARP_NO_MODS").is_some_and(|s| s == "1") {
        return None;
    }
    // Tequila's Native child receives title arguments only. The parent
    // passes the title directory explicitly, never infer it from the cwd.
    if tequila {
        let game = PathBuf::from(env::var_os("LARP_GAME_DIR")?);
        let title = game.join("game_scarlett_master.exe");
        regular(&title).ok()?;
        return title.is_file().then_some(game);
    }
    let mut args = env::args_os().skip(1);
    if args.next()? != "run" {
        return None;
    }
    let exe = PathBuf::from(args.next()?);
    if !args.any(|s| s == "--execute")
        || !exe
            .file_name()?
            .eq_ignore_ascii_case("game_scarlett_master.exe")
    {
        return None;
    }
    Some(exe.parent()?.to_owned())
}
fn load() -> Option<Vec<Asset>> {
    let host = HOST.get()?;
    let folder = &host.folder;
    let game = game_root(host.tequila_root.is_some())?;
    regular(folder).ok()?;
    let log = folder.join("native-session.log");
    // A previous log can be a hard link. Replace the directory entry only.
    if (!log.exists() || (regular(&log).is_ok() && fs::remove_file(&log).is_ok()))
        && let Ok(f) = OpenOptions::new()
            .create_new(true)
            .write(true)
            .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
            .open(&log)
    {
        let _ = LOG.set(f);
    }
    report(format_args!(
        "VinylStudio.asi | native | {}pid {}",
        if host.tequila_root.is_some() {
            "Tequila Native (title + storage) | "
        } else {
            ""
        },
        std::process::id()
    ));
    if env::var_os("LARP_GAME_DIR")
        .is_some_and(|dir| Path::new(&dir).canonicalize().ok() != game.canonicalize().ok())
    {
        report(format_args!("Skipped: different game root"));
        return None;
    }
    // A replacement file has a different identity. Keep the entire generation
    // off if the runner would serve someone else's archive for any one target.
    if let Some(root) = &host.tequila_root
        && !env::var("LARP_MODS_RPF").is_ok_and(|v| v.trim() == "0")
    {
        for dir in ["mods/rpf", "native/mods/rpf"] {
            for kind in [0, 2, 3, 4] {
                if root.join(dir).join(TARGETS[kind]).is_file() {
                    report(format_args!(
                        "Skipped entire generation: conflicting {dir}/{}",
                        TARGETS[kind]
                    ));
                    return None;
                }
            }
        }
    }
    match database(folder, &game) {
        Ok(v) if !v.is_empty() => Some(v),
        Ok(_) => {
            report(format_args!("Disabled or empty library"));
            None
        }
        Err(e) => {
            report(format_args!("Skipped entire generation: {e}"));
            None
        }
    }
}
pub fn all() -> Option<&'static [Asset]> {
    if !INSTALLED.load(Ordering::Acquire) {
        return None;
    }
    SET.get_or_init(load).as_deref()
}
fn identity(info: &Info) -> (u32, u64) {
    (
        info.dwVolumeSerialNumber,
        (info.nFileIndexHigh as u64) << 32 | info.nFileIndexLow as u64,
    )
}
pub fn file_info(handle: HANDLE) -> Option<Info> {
    let mut data = Info::default();
    (unsafe { GetFileInformationByHandle(handle, &mut data) } != 0).then_some(data)
}
fn stamp(value: FILETIME) -> u64 {
    (value.dwHighDateTime as u64) << 32 | value.dwLowDateTime as u64
}
pub fn find<'a>(set: &'a [Asset], info: &Info) -> Option<&'a Asset> {
    let key = identity(info);
    let size = (info.nFileSizeHigh as u64) << 32 | info.nFileSizeLow as u64;
    set.iter()
        .find(|f| f.id == key && f.layer.original() == size)
}
pub fn lookup(h: HANDLE) -> Option<&'static Asset> {
    let set = all()?;
    find(set, &file_info(h)?)
}

pub struct Asset {
    kind: usize,
    pub layer: Layer,
    id: (u32, u64),
    pub modified: u64,
    spans: Vec<(u64, u64, AtomicBool)>,
}
impl Asset {
    pub fn filetime(&self) -> FILETIME {
        FILETIME {
            dwHighDateTime: (self.modified >> 32) as u32,
            dwLowDateTime: self.modified as u32,
        }
    }
    pub fn apply(&self, offset: u64, bytes: &mut [u8], source: &str) {
        if !self.layer.apply(offset, bytes) {
            return;
        }
        let end = offset.saturating_add(bytes.len() as u64);
        for (start, stop, seen) in &self.spans {
            if *start >= end {
                break;
            }
            if *stop > offset
                && !seen.load(Ordering::Relaxed)
                && !seen.swap(true, Ordering::Relaxed)
            {
                report(format_args!(
                    "{source} {} span {start}..{stop} touched",
                    TARGETS[self.kind]
                ));
            }
        }
    }
}
