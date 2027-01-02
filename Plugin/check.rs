//! QA only. Acts as a small synthetic host; never executes a game or launcher.
//! Invoked by Scripts/test-native.ps1 in a fresh directory.
#[allow(dead_code)]
#[path = "../Native/vf.rs"]
mod vf;

use std::{
    env,
    fs::{self, File},
    io::{Read, Seek, SeekFrom},
    os::windows::{
        ffi::OsStrExt,
        fs::{FileExt, MetadataExt},
        io::{AsRawHandle, FromRawHandle},
    },
    path::Path,
    ptr::{null, null_mut},
};
use windows_sys::{
    Wdk::Storage::FileSystem::NtReadFile,
    Win32::{
        Foundation::*,
        Storage::FileSystem::*,
        System::{IO::*, LibraryLoader::*},
    },
    core::w,
};

const SAMPLE: &str = "abcdef12345678901234567890123456";
const KINDS: [usize; 4] = [0, 2, 3, 4];
type StorageProbe = unsafe extern "system" fn(HANDLE, u64, *mut u8, u32, u64, bool) -> u32;

fn wide(path: &Path) -> Vec<u16> {
    path.as_os_str().encode_wide().chain([0]).collect()
}

fn fixtures(home: &Path, game: &Path) {
    // Refuse to touch anything except a brand new fixture beside this QA exe.
    assert_eq!(game, home.join("fixture"));
    fs::create_dir(game).unwrap();
    fs::write(
        game.join("game_scarlett_master.exe"),
        b"fixture marker only",
    )
    .unwrap();
    let folder = home.join("mods/VinylStudio");
    let set = folder.join("sets").join(SAMPLE);
    fs::create_dir_all(&set).unwrap();
    let mut fields = vec![String::from("VINYL2"), SAMPLE.to_string()];
    fields.resize(10, "-".to_string());
    for (i, k) in KINDS.into_iter().enumerate() {
        let src = game.join(vf::TARGETS[k]);
        fs::create_dir_all(src.parent().unwrap()).unwrap();
        fs::write(&src, vec![k as u8; 131072]).unwrap();
        let mut edits = vec![
            (0, vec![64 + k as u8; 1000]),
            (91001, vec![68 + k as u8; 50]),
        ];
        if k == 2 {
            edits.push((131072, vec![0x77; 8192]));
        }
        vf::build(&set, game, k, edits).unwrap();
        let data = fs::read(set.join(vf::FRAGMENTS[k])).unwrap();
        fields[[2, 3, 8, 9][i]] =
            blake3::Hash::from_bytes(data[data.len() - 32..].try_into().unwrap())
                .to_hex()
                .to_string();
    }
    fs::write(set.join("ready"), fields.join("\n")).unwrap();
    fs::write(folder.join("native.txt"), SAMPLE).unwrap();
    fs::write(game.join("untouched"), vec![83; 131072]).unwrap();
}
fn verify_at(
    f: &mut File,
    reopened: &File,
    offset: u64,
    len: usize,
    expected: &[u8],
    storage: Option<StorageProbe>,
    size: u64,
) {
    let mut buf = vec![0xfe; len];
    let h = f.as_raw_handle();
    let mut count = 0u32;
    let check = |tag: &str, buf: &[u8], count: usize| {
        assert_eq!(count, expected.len(), "{tag} at {offset} size");
        if buf[..count] != *expected {
            let mismatch = buf.iter().zip(expected).position(|(a, b)| a != b).unwrap();
            panic!(
                "{tag} mismatch at {} actual {} expected {}",
                offset + mismatch as u64,
                buf[mismatch],
                expected[mismatch]
            );
        }
    };
    f.seek(SeekFrom::Start(offset)).unwrap();
    assert_ne!(
        unsafe { ReadFile(h, buf.as_mut_ptr(), len as u32, &mut count, null_mut()) },
        0
    );
    check("ReadFile", &buf, count as usize);
    assert_eq!(f.stream_position().unwrap(), offset + count as u64);
    buf.fill(0xfe);
    let mut overlapped = OVERLAPPED::default();
    overlapped.Anonymous.Anonymous.Offset = offset as u32;
    overlapped.Anonymous.Anonymous.OffsetHigh = (offset >> 32) as u32;
    let proc = unsafe {
        GetProcAddress(
            GetModuleHandleW(w!("kernel32.dll")),
            c"ReadFile".as_ptr().cast(),
        )
    }
    .unwrap();
    let read: unsafe extern "system" fn(HANDLE, *mut u8, u32, *mut u32, *mut OVERLAPPED) -> i32 =
        unsafe { std::mem::transmute(proc) };
    assert_ne!(
        unsafe { read(h, buf.as_mut_ptr(), len as u32, &mut count, &mut overlapped) },
        0
    );
    check("Resolved ReadFile", &buf, count as usize);
    buf.fill(0xfe);
    let mut status = IO_STATUS_BLOCK::default();
    let code = unsafe {
        NtReadFile(
            reopened.as_raw_handle(),
            null_mut(),
            None,
            null(),
            &mut status,
            buf.as_mut_ptr().cast(),
            len as u32,
            &(offset as i64),
            null(),
        )
    };
    assert_eq!(code, STATUS_SUCCESS);
    check("NtReadFile", &buf, status.Information);
    buf.fill(0xfe);
    let bytes = reopened.seek_read(&mut buf, offset).unwrap();
    check("Rust seek_read", &buf, bytes);
    if let Some(probe) = storage {
        // API-set imports in the title go through KernelBase, not Kernel32.
        let address = unsafe {
            GetProcAddress(
                GetModuleHandleW(w!("kernelbase.dll")),
                c"ReadFile".as_ptr().cast(),
            )
        }
        .unwrap();
        let read: unsafe extern "system" fn(
            HANDLE,
            *mut u8,
            u32,
            *mut u32,
            *mut OVERLAPPED,
        ) -> i32 = unsafe { std::mem::transmute(address) };
        buf.fill(0xfe);
        assert_ne!(
            unsafe { read(h, buf.as_mut_ptr(), len as u32, &mut count, &mut overlapped) },
            0
        );
        check("Title API set", &buf, count as usize);
        for nt in [false, true] {
            buf.fill(0xfe);
            let n = unsafe { probe(h, offset, buf.as_mut_ptr(), len as u32, size, nt) };
            check("Separate storage module", &buf, n as usize);
        }
    }
}
fn main() {
    // This synthetic host deliberately carries no launcher version stamp.
    let home = env::current_exe().unwrap().parent().unwrap().to_owned();
    let args: Vec<_> = env::args_os().collect();
    if args[1] == "fixtures" {
        fixtures(&home, &home.join("fixture"));
        return;
    }
    let tequila = args[1] == "--storage-test";
    let home = if tequila && home.ends_with("native") {
        home.parent().unwrap().to_owned()
    } else {
        home
    };
    let storage = if tequila && !args.iter().any(|a| a == "--no-storage") {
        let dll = wide(&home.join("native/tequila_native.dll"));
        let engine = unsafe { LoadLibraryW(dll.as_ptr()) };
        assert!(!engine.is_null());
        let probe =
            unsafe { GetProcAddress(engine, c"vinyl_storage_probe".as_ptr().cast()) }.unwrap();
        Some(unsafe {
            std::mem::transmute::<unsafe extern "system" fn() -> isize, StorageProbe>(probe)
        })
    } else {
        None
    };
    let game = if tequila {
        Path::new(&args[2])
    } else {
        assert_eq!(args[1], "run");
        Path::new(&args[2]).parent().unwrap()
    };
    let folder = home.join("mods/VinylStudio");
    let id = fs::read_to_string(folder.join("native.txt")).unwrap();
    let directory = folder.join("sets").join(id.trim());
    let skip = args.iter().any(|a| a == "--expect-stock");
    let mut pending = Vec::new();
    for k in KINDS {
        let mut f = File::open(game.join(vf::TARGETS[k])).unwrap();
        let original = f.metadata().unwrap();
        let mut samples = Vec::new();
        let mut size = original.len();
        if !skip {
            let layer = vf::Layer::load(&directory, game, k).unwrap();
            size = layer.len();
            for (at, n) in layer.test_spans() {
                for (offset, requested) in
                    [(at, n), (at.saturating_sub(7), 21), (at + n as u64 - 1, 20)]
                {
                    let data_len = (size - offset).min(requested as u64) as usize;
                    let old_len =
                        original.len().saturating_sub(offset).min(data_len as u64) as usize;
                    let mut data = vec![0; data_len];
                    f.seek(SeekFrom::Start(offset)).unwrap();
                    f.read_exact(&mut data[..old_len]).unwrap();
                    layer.apply(offset, &mut data);
                    samples.push((offset, requested, data));
                }
            }
        } else {
            let mut data = vec![0; 1024];
            f.read_exact(&mut data).unwrap();
            samples.push((0, 1024, data));
        }
        pending.push((k, f, original, size, samples));
    }
    let file = wide(&home.join("mods/VinylStudio.asi"));
    assert!(!unsafe { LoadLibraryW(file.as_ptr()) }.is_null());
    for (k, mut f, original, size, samples) in pending {
        let handle = f.as_raw_handle();
        let h = unsafe { ReOpenFile(handle, GENERIC_READ, FILE_SHARE_READ, 0) };
        assert_ne!(h, INVALID_HANDLE_VALUE);
        let reopened = unsafe { File::from_raw_handle(h) };
        let m = reopened.metadata().unwrap();
        assert_eq!(m.len(), size, "virtual size of {}", vf::TARGETS[k]);
        assert_eq!(
            m.last_write_time() == original.last_write_time(),
            skip,
            "timestamp of {}",
            vf::TARGETS[k]
        );
        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        assert_ne!(unsafe { GetFileInformationByHandle(h, &mut info) }, 0);
        assert_eq!(
            (info.nFileSizeHigh as u64) << 32 | info.nFileSizeLow as u64,
            size
        );
        let mut standard = FILE_STANDARD_INFO::default();
        assert_ne!(
            unsafe {
                GetFileInformationByHandleEx(
                    h,
                    FileStandardInfo,
                    (&mut standard as *mut FILE_STANDARD_INFO).cast(),
                    std::mem::size_of_val(&standard) as u32,
                )
            },
            0
        );
        assert_eq!(standard.EndOfFile, size as i64);
        let mut length = 0i64;
        let mut time = FILETIME::default();
        let mut attrs = WIN32_FILE_ATTRIBUTE_DATA::default();
        let path = wide(&game.join(vf::TARGETS[k]));
        unsafe {
            assert_ne!(GetFileSizeEx(h, &mut length), 0);
            assert_ne!(GetFileTime(h, null_mut(), null_mut(), &mut time), 0);
            assert_ne!(
                GetFileAttributesExW(
                    path.as_ptr(),
                    GetFileExInfoStandard,
                    (&mut attrs as *mut WIN32_FILE_ATTRIBUTE_DATA).cast()
                ),
                0
            );
            assert_ne!(SetFilePointerEx(h, 0, null_mut(), FILE_BEGIN), 0);
        }
        assert_eq!(length as u64, size);
        assert_eq!(
            u64::from(attrs.nFileSizeHigh) << 32 | u64::from(attrs.nFileSizeLow),
            size
        );
        assert_eq!(
            u64::from(time.dwHighDateTime) << 32 | u64::from(time.dwLowDateTime),
            m.last_write_time()
        );
        assert_eq!(f.seek(SeekFrom::End(0)).unwrap(), size);
        for (at, n, want) in &samples {
            verify_at(&mut f, &reopened, *at, *n, want, storage, size);
        }
        println!(
            "{} matched {} read cases on {} paths",
            vf::TARGETS[k],
            samples.len(),
            if storage.is_some() { 7 } else { 4 }
        );
    }
    if game == home.join("fixture") {
        assert_eq!(fs::read(game.join("untouched")).unwrap(), vec![83; 131072]);
    }
    println!("PASS");
}
