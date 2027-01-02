//! QA only. A second owner of file imports, like Tequila's Native storage
//! service. No launcher, title, external SDK or game code is included.
use std::ptr::{null, null_mut};
use windows_sys::{
    Wdk::Storage::FileSystem::NtReadFile,
    Win32::{
        Foundation::*,
        Storage::FileSystem::*,
        System::{IO::*, LibraryLoader::*},
    },
    core::w,
};

// Identification only. The ASI checks that both exports exist and never calls them.
#[unsafe(no_mangle)]
pub extern "system" fn tequila_start() {}
#[unsafe(no_mangle)]
pub extern "system" fn tequila_refresh_geometry_v1() {}

/// # Safety
/// The test host provides a synchronous file and a valid output buffer.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn vinyl_storage_probe(
    h: HANDLE,
    at: u64,
    buf: *mut u8,
    len: u32,
    size: u64,
    nt: bool,
) -> u32 {
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    let mut standard = FILE_STANDARD_INFO::default();
    unsafe {
        assert!(
            GetProcAddress(
                GetModuleHandleW(w!("kernel32.dll")),
                c"ReadFile".as_ptr().cast()
            )
            .is_some()
        );
        assert_ne!(GetFileInformationByHandle(h, &mut info), 0);
        assert_ne!(
            GetFileInformationByHandleEx(
                h,
                FileStandardInfo,
                (&mut standard as *mut FILE_STANDARD_INFO).cast(),
                size_of_val(&standard) as u32
            ),
            0
        );
    }
    assert_eq!(
        size,
        (u64::from(info.nFileSizeHigh) << 32) | u64::from(info.nFileSizeLow)
    );
    assert_eq!(size, standard.EndOfFile as u64);
    if nt {
        let mut status = IO_STATUS_BLOCK::default();
        let result = unsafe {
            NtReadFile(
                h,
                null_mut(),
                None,
                null(),
                &mut status,
                buf.cast(),
                len,
                &(at as i64),
                null(),
            )
        };
        assert_eq!(result, STATUS_SUCCESS);
        return status.Information as u32;
    }
    let mut pos = OVERLAPPED::default();
    pos.Anonymous.Anonymous.Offset = at as u32;
    pos.Anonymous.Anonymous.OffsetHigh = (at >> 32) as u32;
    let mut count = 0;
    assert_ne!(unsafe { ReadFile(h, buf, len, &mut count, &mut pos) }, 0);
    assert_eq!(count as usize, pos.InternalHigh);
    count
}
