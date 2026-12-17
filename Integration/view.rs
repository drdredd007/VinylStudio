//! An immutable index of game assets. No request path can reach the source
//! filesystem. Only pre-opened, read-only files are visible to the driver.
use crate::vf::{Layer, TARGETS};
use std::{
    collections::HashMap,
    ffi::{OsStr, c_void},
    fs::{self, File},
    io::{self, Error, ErrorKind},
    os::windows::{
        ffi::OsStrExt,
        fs::{FileExt, MetadataExt, OpenOptionsExt},
    },
    path::{Path, PathBuf},
    sync::atomic::{AtomicU64, Ordering},
};
use windows_sys::Win32::Storage::FileSystem::{
    FILE_ATTRIBUTE_REPARSE_POINT, FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE,
};

pub fn invalid(msg: &str) -> Error {
    Error::new(ErrorKind::InvalidData, msg)
}
fn wide(s: &OsStr) -> Vec<u16> {
    s.encode_wide().chain([0]).collect()
}
fn marker(layer: &Layer, source: u64) -> u64 {
    // A changed generation cannot share a stale timestamp in Vodka's decoded cache.
    let mut stamp = source;
    for (p, n) in layer.test_spans() {
        stamp = stamp.wrapping_add(p.rotate_left(4)).wrapping_add(n as u64);
    }
    stamp % 80_000_000_000_000_000 + 100_000_000_000_000_000
}

struct Resource {
    name: Vec<u16>,
    parent: u32,
    file: Option<File>,
    source_size: u64,
    size: u64,
    stamp: u64,
    overlay: Option<Layer>,
}
impl Resource {
    fn read(&self, at: u64, out: &mut [u8]) -> io::Result<()> {
        if at
            .checked_add(out.len() as u64)
            .is_none_or(|end| end > self.size)
        {
            return Err(invalid("Read outside asset"));
        }
        let n = self.source_size.saturating_sub(at).min(out.len() as u64) as usize;
        let mut done = 0;
        let f = self
            .file
            .as_ref()
            .ok_or_else(|| invalid("Cannot read a directory"))?;
        while done < n {
            let got = f.seek_read(&mut out[done..n], at + done as u64)?;
            if got == 0 {
                return Err(invalid("Short source read"));
            }
            done += got;
        }
        out[n..].fill(0);
        if let Some(layer) = self.overlay.as_ref() {
            layer.apply(at, out);
        }
        Ok(())
    }
}
#[repr(C)]
struct Asset {
    name: *const u16,
    size: u64,
    stamp: u64,
    parent: u32,
    dir: u32,
}
struct Library {
    files: Vec<Resource>,
    reads: AtomicU64,
    bytes: AtomicU64,
}
impl Library {
    fn add(
        &mut self,
        base: &Path,
        rel: &Path,
        parent: u32,
        layers: &mut HashMap<usize, Layer>,
        changed: u64,
    ) -> io::Result<()> {
        if self.files.len() >= 4096 || rel.components().count() > 16 {
            return Err(invalid("Too many paths in game folder"));
        }
        let path = base.join(rel);
        let info = fs::symlink_metadata(&path)?;
        if info.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            return Err(invalid("Game folder contains a link"));
        }
        let id = self.files.len() as u32;
        let name = wide(Path::new("\\").join(rel).as_os_str());
        let mut stamp = info.last_write_time();
        if info.is_dir() {
            self.files.push(Resource {
                name,
                parent,
                file: None,
                source_size: 0,
                size: 0,
                stamp,
                overlay: None,
            });
            let mut list = fs::read_dir(&path)?.collect::<Result<Vec<_>, _>>()?;
            list.sort_by_key(|e| e.file_name());
            for e in list {
                let leaf = e.file_name();
                let child = rel.join(&leaf);
                let kind = e.file_type()?;
                if kind.is_symlink() {
                    return Err(invalid("Game folder contains a link"));
                }
                if kind.is_dir() {
                    if leaf.eq_ignore_ascii_case("mods") || leaf.eq_ignore_ascii_case("logs") {
                        continue;
                    }
                } else if !kind.is_file()
                    || !matches!(
                        child
                            .extension()
                            .and_then(OsStr::to_str)
                            .unwrap_or_default()
                            .to_ascii_lowercase()
                            .as_str(),
                        "rpf"
                            | "ttpf"
                            | "xml"
                            | "dll"
                            | "bin"
                            | "png"
                            | "config"
                            | "gfx"
                            | "xvd"
                            | "ini"
                            | "pri"
                            | "alignmentchunk"
                    ) && !leaf.eq_ignore_ascii_case("game_scarlett_master.exe")
                {
                    continue;
                }
                self.add(base, &child, id, layers, changed)?;
            }
        } else {
            let overlay = TARGETS
                .iter()
                .position(|k| Path::new(k) == rel)
                .and_then(|i| layers.remove(&i));
            let file = File::options()
                .read(true)
                .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE)
                .open(&path)?;
            let source_size = file.metadata()?.len();
            if overlay
                .as_ref()
                .is_some_and(|v| v.original() != source_size)
            {
                return Err(invalid("Source changed during preparation"));
            }
            let size = overlay.as_ref().map_or(source_size, Layer::len);
            if let Some(v) = &overlay {
                stamp = marker(v, changed)
            }
            self.files.push(Resource {
                name,
                parent,
                file: Some(file),
                source_size,
                size,
                stamp,
                overlay,
            });
        }
        Ok(())
    }
    fn index(&self) -> Vec<Asset> {
        self.files
            .iter()
            .map(|f| Asset {
                name: f.name.as_ptr(),
                size: f.size,
                stamp: f.stamp,
                parent: f.parent,
                dir: f.file.is_none() as u32,
            })
            .collect()
    }
}
type Read = unsafe extern "C" fn(*const c_void, u32, u64, *mut u8, u32) -> i32;
unsafe extern "C" fn read(
    owner: *const c_void,
    index: u32,
    at: u64,
    buf: *mut u8,
    len: u32,
) -> i32 {
    // SAFETY: the C++ driver adapter drains requests on unmount before
    // releasing the boxed owner. Each callback supplies its own buffer.
    if owner.is_null() || buf.is_null() {
        return 0;
    }
    let lib = unsafe { &*owner.cast::<Library>() };
    let Some(file) = lib.files.get(index as usize) else {
        return 0;
    };
    let out = unsafe { std::slice::from_raw_parts_mut(buf, len as usize) };
    if file.read(at, out).is_err() {
        return 0;
    }
    lib.reads.fetch_add(1, Ordering::Relaxed);
    lib.bytes.fetch_add(len as u64, Ordering::Relaxed);
    1
}
unsafe extern "C" {
    fn vs_driver() -> i32;
    fn vs_mount(
        items: *const Asset,
        count: u32,
        ctx: *const c_void,
        read: Read,
        dir: *const u16,
        out: *mut *mut c_void,
    ) -> i32;
    fn vs_close(handle: *mut c_void);
    #[cfg(test)]
    fn vs_check(
        items: *const Asset,
        count: u32,
        ctx: *const c_void,
        read: Read,
        file: *const u16,
        at: u64,
        out: *mut u8,
        len: u32,
    ) -> i32;
}
pub fn driver() -> i32 {
    unsafe { vs_driver() }
}
pub struct View {
    owner: Box<Library>,
    index: Vec<Asset>,
    folder: Vec<u16>,
    handle: *mut c_void,
    path: Option<PathBuf>,
}
impl View {
    pub fn new(
        base: &Path,
        mut layers: HashMap<usize, Layer>,
        generation: &str,
    ) -> io::Result<Self> {
        let mut owner = Box::new(Library {
            files: vec![],
            reads: 0.into(),
            bytes: 0.into(),
        });
        let stamp =
            u64::from_str_radix(generation.get(..15).unwrap_or_default(), 16).unwrap_or_default();
        owner.add(base, Path::new(""), 0, &mut layers, stamp)?;
        if !layers.is_empty() {
            return Err(invalid("Missing game resource"));
        }
        let index = owner.index();
        Ok(Self {
            owner,
            index,
            folder: vec![],
            handle: std::ptr::null_mut(),
            path: None,
        })
    }
    pub fn mount(&mut self, path: &Path) -> io::Result<()> {
        if self.path.is_some() {
            return Err(invalid("Already mounted"));
        }
        fs::create_dir(path)?;
        self.path = Some(path.to_owned());
        self.folder = wide(path.as_os_str());
        let code = unsafe {
            vs_mount(
                self.index.as_ptr(),
                self.index.len() as u32,
                std::ptr::from_ref(&*self.owner).cast(),
                read,
                self.folder.as_ptr(),
                &mut self.handle,
            )
        };
        if code != 0 {
            return Err(Error::other(format!("Dokan 2 mount failed ({code})")));
        }
        Ok(())
    }
    pub fn stats(&self) -> (u64, u64) {
        (
            self.owner.reads.load(Ordering::Relaxed),
            self.owner.bytes.load(Ordering::Relaxed),
        )
    }
    pub fn close(&mut self) {
        if !self.handle.is_null() {
            unsafe { vs_close(self.handle) }
            self.handle = std::ptr::null_mut();
        }
        // Never follow or recursively delete a mount point. At most remove
        // the one empty directory created by this instance.
        if let Some(path) = self.path.take() {
            if fs::symlink_metadata(&path).is_ok_and(|m| {
                m.is_dir() && m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0
            }) {
                let _ = fs::remove_dir(path);
            }
        }
    }
}
impl Drop for View {
    fn drop(&mut self) {
        self.close()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn verify_read_only_mounts() -> io::Result<()> {
        let scratch = std::env::temp_dir().join(format!(
            "vinyl-view-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&scratch)?;
        let base = scratch.join("source");
        let target = Path::new(TARGETS[2]);
        let source = base.join(target);
        fs::create_dir_all(source.parent().unwrap())?;
        let mut expected = vec![0xAC; 1_050_237];
        fs::write(&source, &expected)?;
        fs::write(base.join("no.txt"), b"hidden")?;
        let layer = crate::vf::build(
            &scratch,
            &base,
            2,
            vec![
                (65211, vec![77; 8000]),
                (expected.len() as u64, vec![91; 8500]),
            ],
        )?;
        expected[65211..73211].fill(77);
        expected.extend(vec![91; 8500]);
        let mut v = View::new(
            &base,
            HashMap::from([(2, layer)]),
            "00112233445566778899aabbccddeeff",
        )?;
        let name = wide(
            Path::new("\\")
                .join(target.to_string_lossy().replace("/", r"\"))
                .as_os_str(),
        );
        let mut bytes = 0;
        for (at, len) in [(0, 1), (65000, 9500), (expected.len() - 13200, 13200)] {
            let mut out = vec![0; len];
            let rc = unsafe {
                vs_check(
                    v.index.as_ptr(),
                    v.index.len() as u32,
                    std::ptr::from_ref(&*v.owner).cast(),
                    read,
                    name.as_ptr(),
                    at as u64,
                    out.as_mut_ptr(),
                    len as u32,
                )
            };
            assert_eq!(rc, 0);
            assert_eq!(&out, &expected[at..at + len]);
            bytes += len as u64;
        }
        assert_eq!(v.stats(), (3, bytes));
        if std::env::var("VINYL_TEST_DRIVER").as_deref() == Ok("1") {
            let m = scratch.join("view");
            v.mount(&m)?;
            assert_eq!(fs::read(m.join(target))?, expected);
            assert!(!m.join("no.txt").exists());
            assert!(File::options().write(true).open(m.join(target)).is_err());
            assert_eq!(fs::read_dir(m.join(target).parent().unwrap())?.count(), 1);
            v.close();
            assert!(!m.exists());
        }
        drop(v);
        assert!(fs::read(&source)?.iter().all(|n| *n == 0xAC));
        fs::remove_file(&source)?;
        fs::remove_file(base.join("no.txt"))?;
        fs::remove_file(scratch.join(crate::vf::FRAGMENTS[2]))?;
        for dir in source
            .ancestors()
            .skip(1)
            .take_while(|d| d.starts_with(&scratch))
        {
            fs::remove_dir(dir)?;
        }
        Ok(())
    }
}
