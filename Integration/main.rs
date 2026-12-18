//! Optional Vodka runner. Receives the normal launch command from the user,
//! prepares a local read-only file view, then delegates to the original sibling
//! vodka.exe. The editor never starts the runner or the game.
#[path = "../Native/vf.rs"]
mod vf;
mod view;

use std::{
    collections::HashMap,
    env,
    ffi::OsString,
    fs::{self, File},
    io::{self, Read, Seek, SeekFrom},
    os::windows::{fs::MetadataExt, io::AsRawHandle, process::CommandExt},
    path::{Path, PathBuf},
    process::{Child, Command},
};
use view::invalid;
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE},
    Storage::FileSystem::FILE_ATTRIBUTE_REPARSE_POINT,
    System::JobObjects::*,
};
const EXE: &str = "game_scarlett_master.exe";

fn regular(folder: &Path) -> io::Result<()> {
    if !folder.is_absolute() {
        return Err(invalid("Expected an absolute path"));
    }
    for path in folder.ancestors() {
        if fs::symlink_metadata(path)?.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            return Err(invalid("Use a regular game and mod folder"));
        }
    }
    Ok(())
}
fn text(p: &Path, max: u64) -> io::Result<String> {
    regular(p)?;
    let mut s = String::new();
    File::open(p)?.take(max + 1).read_to_string(&mut s)?;
    if s.len() as u64 > max {
        return Err(invalid("Invalid library record"));
    }
    Ok(s)
}
fn selected(folder: &Path) -> io::Result<Option<String>> {
    if !folder.join("active.txt").try_exists()? || folder.join("disabled").try_exists()? {
        return Ok(None);
    }
    let id = text(&folder.join("active.txt"), 64)?;
    let id = id.trim();
    if id.is_empty() || id == "off" {
        return Ok(None);
    }
    if id.len() != 32 || !id.bytes().all(|c| c.is_ascii_hexdigit()) {
        return Err(invalid("Invalid generation name"));
    }
    Ok(Some(id.to_string()))
}
fn layers(game: &Path, folder: &Path, id: &str) -> io::Result<HashMap<usize, vf::Layer>> {
    let set = folder.join("sets").join(id);
    let receipt = text(&set.join("ready"), 1024)?;
    let fields = receipt.lines().collect::<Vec<_>>();
    let extras = match (fields.first().copied(), fields.len()) {
        (Some("VINYL1"), 8) => 0,
        (Some("VINYL2"), 10) => 2,
        _ => return Err(invalid("Unknown mod format")),
    };
    if fields[1] != id {
        return Err(invalid("Incomplete generation"));
    }
    let mut loaded = HashMap::new();
    for &(i, index) in &[(0usize, 2usize), (2, 3), (3, 8), (4, 9)][..2 + extras] {
        let expected = fields[index];
        let part = set.join(vf::FRAGMENTS[i]);
        regular(&part)?;
        let mut f = File::open(part)?;
        f.seek(SeekFrom::End(-32))?;
        let mut footer = [0; 32];
        f.read_exact(&mut footer)?;
        if blake3::Hash::from_bytes(footer).to_hex().as_str() != expected {
            return Err(invalid("Mismatched generation files"));
        }
        loaded.insert(i, vf::Layer::load(&set, game, i)?);
    }
    Ok(loaded)
}
fn run_target(args: &[OsString]) -> io::Result<Option<PathBuf>> {
    if args.first().is_none_or(|a| a != "run")
        || !args.iter().any(|a| a == "--execute")
        || env::var_os("LARP_NO_MODS").is_some_and(|s| s == "1")
    {
        return Ok(None);
    }
    let Some(path) = args.get(1).map(Path::new) else {
        return Err(invalid("Missing game path"));
    };
    if !path
        .file_name()
        .is_some_and(|n| n.eq_ignore_ascii_case(EXE))
    {
        return Err(invalid("Unexpected game name"));
    }
    regular(path)?;
    let game = path.parent().ok_or_else(|| invalid("Invalid game path"))?;
    if let Some(dir) = env::var_os("LARP_GAME_DIR") {
        if Path::new(&dir).canonicalize()? != game.canonicalize()? {
            return Err(invalid("Game folder differs from launcher settings"));
        }
    }
    Ok(Some(game.to_owned()))
}
struct ChildGroup(HANDLE);
impl ChildGroup {
    fn new() -> io::Result<Self> {
        // Keep the original runner tied to the lifetime of the launcher command.
        // If Stop terminates the bridge, the real child cannot outlive its view.
        let job = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
        if job.is_null() {
            return Err(io::Error::last_os_error());
        }
        let result = Self(job);
        let mut info = JOBOBJECT_EXTENDED_LIMIT_INFORMATION::default();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if unsafe {
            SetInformationJobObject(
                job,
                JobObjectExtendedLimitInformation,
                (&info as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
                std::mem::size_of_val(&info) as u32,
            )
        } == 0
        {
            return Err(io::Error::last_os_error());
        }
        Ok(result)
    }
    fn wait(&self, mut child: Child) -> io::Result<i32> {
        if unsafe { AssignProcessToJobObject(self.0, child.as_raw_handle()) } == 0 {
            let error = io::Error::last_os_error();
            if let Some(status) = child.try_wait()? {
                return Ok(status.code().unwrap_or(1));
            }
            let _ = child.kill();
            let _ = child.wait();
            return Err(error);
        }
        Ok(child.wait()?.code().unwrap_or(1))
    }
}
impl Drop for ChildGroup {
    fn drop(&mut self) {
        unsafe { CloseHandle(self.0) };
    }
}
fn run() -> io::Result<i32> {
    let mut args = env::args_os().skip(1).collect::<Vec<_>>();
    if args.len() == 1 && args[0] == "--vinyl-check-driver" {
        return Ok(view::driver());
    }
    if args.is_empty() {
        return Err(invalid("Start through the Vodka launcher"));
    }
    let own = env::current_exe()?;
    let home = own
        .parent()
        .ok_or_else(|| invalid("Missing launcher folder"))?;
    if !own
        .file_name()
        .is_some_and(|s| s.eq_ignore_ascii_case("VinylHost.exe"))
    {
        return Err(invalid("Unexpected integration filename"));
    }
    let runner = home.join("vodka.exe");
    regular(&runner)?;
    if fs::metadata(&runner)?.len() == fs::metadata(&own)?.len() {
        return Err(invalid("Check the original vodka.exe"));
    }
    let folder = home.join("mods").join("VinylStudio");
    let mut cmd = Command::new(runner);
    let mut mounted = None;
    if let Some(game) = run_target(&args)? {
        if let Some(id) = selected(&folder)? {
            regular(&folder)?;
            let config: serde_json::Value =
                serde_json::from_str(&text(&folder.join("integration.json"), 32 * 1024)?)?;
            let intended = Path::new(
                config["game"]
                    .as_str()
                    .ok_or_else(|| invalid("Missing integration settings"))?,
            );
            if game.canonicalize()? != intended.canonicalize()? {
                return Err(invalid("Reconnect this game folder in Vinyl Studio"));
            }
            let library = layers(&game, &folder, &id)?;
            let mut view = view::View::new(&game, library, &id)?;
            let path = folder.join(format!("view-{}", std::process::id()));
            view.mount(&path)?;
            let exe = path.join(EXE);
            if !exe.is_file() || !path.join("packs.rpf").is_file() {
                return Err(invalid("Could not verify the mounted view"));
            }
            cmd.env("LARP_GAME_DIR", &path);
            args[1] = exe.into_os_string();
            eprintln!("Vinyl Studio mounted generation {id}");
            mounted = Some(view);
        }
    }
    let job = ChildGroup::new()?;
    let status = job.wait(cmd.args(args).creation_flags(0x0800_0000).spawn()?);
    if let Some(mut view) = mounted {
        view.close();
        let (reads, bytes) = view.stats();
        eprintln!("Vinyl Studio unmounted after {reads} range reads ({bytes} bytes)");
    }
    status
}
fn main() {
    match run() {
        Ok(code) => std::process::exit(code),
        Err(error) => {
            eprintln!("Vinyl Studio: {error}. Check integration settings in the editor.");
            std::process::exit(1)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn shader_and_profile_commands_never_mount() {
        for name in [
            "prepare-shaders",
            "translate",
            "config",
            "profile",
            "--version",
            "run",
        ] {
            assert!(run_target(&[name.into()]).unwrap().is_none())
        }
    }
    #[test]
    fn complete_library_only() -> io::Result<()> {
        let root = env::temp_dir().join(format!(
            "vinyl-parts-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        let game = root.join("source");
        let id = "00112233445566778899aabbccddeeff";
        let folder = root.join("library");
        let set = folder.join("sets").join(id);
        fs::create_dir_all(&set)?;
        let ready = set.join("ready");
        let mut lines = vec!["VINYL2".to_owned(), id.to_owned()];
        for (i, k) in [(0, 2), (2, 3), (3, 8), (4, 9)] {
            let path = game.join(vf::TARGETS[i]);
            fs::create_dir_all(path.parent().unwrap())?;
            fs::write(&path, vec![10; 131072])?;
            vf::build(&set, &game, i, vec![(4096, vec![23 + i as u8; 500])])?;
            let bytes = fs::read(set.join(vf::FRAGMENTS[i]))?;
            lines.resize(k, "-".to_owned());
            lines.push(
                blake3::Hash::from_bytes(bytes[bytes.len() - 32..].try_into().unwrap())
                    .to_hex()
                    .to_string(),
            );
        }
        let write = |v: &[String]| fs::write(&ready, v.join("\n"));
        write(&lines)?;
        let mut full = layers(&game, &folder, id)?;
        assert_eq!(full.len(), 4);
        for (&i, layer) in &mut full {
            let mut out = [10; 512];
            assert!(layer.apply(4095, &mut out));
            assert_eq!(out[0], 10);
            assert!(out[1..501].iter().all(|n| *n == 23 + i as u8));
            assert_eq!(out[501], 10);
        }
        if env::var("VINYL_TEST_DRIVER").as_deref() == Ok("1") {
            let m = root.join("view");
            let mut view = view::View::new(&game, full, id)?;
            view.mount(&m)?;
            for i in [0, 2, 3, 4] {
                let virtual_path = m.join(vf::TARGETS[i]);
                let inf = fs::read(&virtual_path)?;
                assert_eq!(inf[4096], 23 + i as u8);
                assert!(File::options().write(true).open(virtual_path).is_err());
            }
            view.close();
            assert!(!m.exists());
        }
        write(&lines[..8])?;
        assert!(layers(&game, &folder, id).is_err());
        let mut broken = lines.clone();
        broken[8] = "-".to_owned();
        write(&broken)?;
        assert!(layers(&game, &folder, id).is_err());
        lines[0] = "VINYL1".to_owned();
        write(&lines[..8])?;
        assert_eq!(layers(&game, &folder, id)?.len(), 2);
        for i in [0, 2, 3, 4] {
            let file = game.join(vf::TARGETS[i]);
            assert!(fs::read(&file)?.iter().all(|&b| b == 10));
            fs::remove_file(&file)?;
            fs::remove_file(set.join(vf::FRAGMENTS[i]))?;
            for d in file.ancestors().skip(1).take_while(|d| *d != game) {
                fs::remove_dir(d)?;
            }
        }
        fs::remove_file(ready)?;
        for d in [set, folder.join("sets"), folder, game, root] {
            fs::remove_dir(d)?;
        }
        Ok(())
    }
    #[test]
    fn invalid_pointer_cannot_escape() -> io::Result<()> {
        let p = env::temp_dir().join(format!(
            "vinyl-pointer-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&p)?;
        let active = p.join("active.txt");
        fs::write(&active, "../other")?;
        assert!(selected(&p).is_err());
        fs::write(&active, "off")?;
        assert!(selected(&p)?.is_none());
        fs::remove_file(active)?;
        fs::remove_dir(p)?;
        Ok(())
    }
}
