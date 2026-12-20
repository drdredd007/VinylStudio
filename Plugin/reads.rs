//! Synchronous reads only, as used by the title and Vodka 0.7.2's worker
//! handles. File identity instead of handle number also covers ReOpenFile and
//! avoids stale matches if Windows reuses a handle for an unrelated file.
use crate::library::{self, Asset};
use std::ffi::c_void;
use std::mem::size_of;
use std::ptr::{null, null_mut};
use windows_sys::{
    Wdk::Storage::FileSystem::NtReadFile,
    Win32::{
        Foundation::*,
        Storage::FileSystem::*,
        System::IO::{IO_STATUS_BLOCK, OVERLAPPED, PIO_APC_ROUTINE},
    },
};

struct Preserve(u32);
impl Preserve {
    fn new() -> Self {
        Self(unsafe { GetLastError() })
    }
}
impl Drop for Preserve {
    fn drop(&mut self) {
        unsafe { SetLastError(self.0) }
    }
}

fn span(h: HANDLE, explicit: Option<u64>, n: u32) -> Option<(&'static Asset, u64)> {
    let _error = Preserve::new();
    if n == 0 {
        return None;
    }
    let all = library::all()?;
    // Most DirectStorage work is elsewhere in the archives. Do not query
    // file identity when no active range can match an explicit offset.
    if explicit.is_some_and(|at| !all.iter().any(|a| a.layer.overlaps(at, n as usize))) {
        return None;
    }
    let file = library::find(all, &library::file_info(h)?)?;
    let at = match explicit {
        Some(at) => at,
        None => {
            let mut p = 0;
            if unsafe { SetFilePointerEx(h, 0, &mut p, FILE_CURRENT) } == 0 || p < 0 {
                return None;
            }
            p as u64
        }
    };
    file.layer.overlaps(at, n as usize).then_some((file, at))
}

// Extend a short read only when it ended at the physical file boundary or
// began inside the contiguous virtual tail. Never mask a short device read.
fn completed(at: u64, requested: u32, got: u32, physical: u64, visible: u64) -> u32 {
    if visible > physical && at.saturating_add(got as u64) >= physical && at < visible {
        return u64::from(requested).min(visible - at) as u32;
    }
    got
}
unsafe fn finish(
    h: HANDLE,
    source: &str,
    f: &Asset,
    at: u64,
    p: *mut u8,
    requested: u32,
    got: u32,
) -> u32 {
    let count = completed(at, requested, got, f.layer.original(), f.layer.len());
    if count == 0 || count > requested || count < got || p.is_null() {
        return got;
    }
    if count > got {
        // The extra bytes belong to a real, validated span. Initialise them
        // before creating a Rust slice over the kernel and virtual parts.
        unsafe { p.add(got as usize).write_bytes(0, (count - got) as usize) };
        unsafe { SetFilePointerEx(h, (at + count as u64) as i64, null_mut(), FILE_BEGIN) };
    }
    let bytes = unsafe { std::slice::from_raw_parts_mut(p, count as usize) };
    f.apply(at, bytes, source);
    count
}

pub unsafe extern "system" fn read(
    h: HANDLE,
    p: *mut u8,
    n: u32,
    out: *mut u32,
    ov: *mut OVERLAPPED,
) -> i32 {
    let pos = if ov.is_null() {
        None
    } else {
        let part = unsafe { (*ov).Anonymous.Anonymous };
        Some((part.OffsetHigh as u64) << 32 | part.Offset as u64)
    };
    let Some((file, at)) = span(h, pos, n) else {
        return unsafe { ReadFile(h, p, n, out, ov) };
    };
    let success = unsafe { ReadFile(h, p, n, out, ov) };
    let mut error = Preserve::new();
    let eof = success == 0
        && error.0 == ERROR_HANDLE_EOF
        && at >= file.layer.original()
        && at < file.layer.len();
    if (success == 0 && !eof) || (out.is_null() && ov.is_null()) {
        return success;
    }
    let got = if eof {
        0
    } else if !ov.is_null() {
        unsafe { (*ov).InternalHigh as u32 }
    } else {
        unsafe { *out }
    };
    let len = unsafe { finish(h, "ReadFile", file, at, p, n, got) };
    if len != got {
        if !out.is_null() {
            unsafe { *out = len };
        }
        if !ov.is_null() {
            unsafe {
                (*ov).InternalHigh = len as usize;
                (*ov).Internal = 0;
            }
        }
        error.0 = 0;
        return 1;
    }
    success
}

pub unsafe extern "system" fn nt_read(
    h: HANDLE,
    event: HANDLE,
    apc: PIO_APC_ROUTINE,
    ctx: *const c_void,
    status: *mut IO_STATUS_BLOCK,
    p: *mut c_void,
    n: u32,
    offset: *const i64,
    key: *const u32,
) -> i32 {
    let pos = if offset.is_null() {
        None
    } else {
        u64::try_from(unsafe { offset.read_unaligned() }).ok()
    };
    let candidate = if !status.is_null() && apc.is_none() && event.is_null() {
        span(h, pos, n)
    } else {
        None
    };
    let code = unsafe { NtReadFile(h, event, apc, ctx, status, p, n, offset, key) };
    let Some((file, at)) = candidate else {
        return code;
    };
    let _error = Preserve::new();
    let eof = code == STATUS_END_OF_FILE && at >= file.layer.original() && at < file.layer.len();
    if code != STATUS_SUCCESS && !eof {
        return code;
    }
    let got = if eof {
        0
    } else {
        unsafe { (*status).Information as u32 }
    };
    let len = unsafe { finish(h, "NtReadFile", file, at, p.cast(), n, got) };
    if len != got {
        unsafe {
            (*status).Information = len as usize;
            (*status).Anonymous.Status = STATUS_SUCCESS;
        }
        return STATUS_SUCCESS;
    }
    code
}

pub unsafe extern "system" fn info(h: HANDLE, out: *mut BY_HANDLE_FILE_INFORMATION) -> i32 {
    let result = unsafe { GetFileInformationByHandle(h, out) };
    let _error = Preserve::new();
    if result != 0
        && !out.is_null()
        && let Some(set) = library::all()
    {
        let v = unsafe { &mut *out };
        if let Some(f) = library::find(set, v) {
            v.ftLastWriteTime = f.filetime();
            v.nFileSizeLow = f.layer.len() as u32;
            v.nFileSizeHigh = (f.layer.len() >> 32) as u32;
        }
    }
    result
}
pub unsafe extern "system" fn info_ex(h: HANDLE, class: i32, out: *mut c_void, n: u32) -> i32 {
    let result = unsafe { GetFileInformationByHandleEx(h, class, out, n) };
    let _error = Preserve::new();
    if result != 0
        && !out.is_null()
        && (class == FileStandardInfo || class == FileBasicInfo)
        && let Some(f) = library::lookup(h)
    {
        if class == FileStandardInfo && n as usize >= size_of::<FILE_STANDARD_INFO>() {
            let v = out.cast::<FILE_STANDARD_INFO>();
            let mut data = unsafe { v.read_unaligned() };
            data.EndOfFile = f.layer.len() as i64;
            data.AllocationSize = data.AllocationSize.max(data.EndOfFile);
            unsafe { v.write_unaligned(data) };
        }
        if class == FileBasicInfo && n as usize >= size_of::<FILE_BASIC_INFO>() {
            let v = out.cast::<FILE_BASIC_INFO>();
            let mut data = unsafe { v.read_unaligned() };
            data.LastWriteTime = f.modified as i64;
            unsafe { v.write_unaligned(data) };
        }
    }
    result
}
pub unsafe extern "system" fn size_ex(h: HANDLE, out: *mut i64) -> i32 {
    let result = unsafe { GetFileSizeEx(h, out) };
    let _error = Preserve::new();
    if result != 0
        && !out.is_null()
        && let Some(f) = library::lookup(h)
    {
        unsafe { out.write_unaligned(f.layer.len() as i64) };
    }
    result
}
pub unsafe extern "system" fn size(h: HANDLE, high: *mut u32) -> u32 {
    let value = unsafe { GetFileSize(h, high) };
    let _error = Preserve::new();
    if value != INVALID_FILE_SIZE
        && let Some(f) = library::lookup(h)
    {
        if !high.is_null() {
            unsafe { high.write_unaligned((f.layer.len() >> 32) as u32) };
        }
        return f.layer.len() as u32;
    }
    value
}
pub unsafe extern "system" fn time(
    h: HANDLE,
    c: *mut FILETIME,
    a: *mut FILETIME,
    w: *mut FILETIME,
) -> i32 {
    let result = unsafe { GetFileTime(h, c, a, w) };
    let _error = Preserve::new();
    if result != 0
        && !w.is_null()
        && let Some(f) = library::lookup(h)
    {
        unsafe { w.write_unaligned(f.filetime()) };
    }
    result
}
pub unsafe extern "system" fn attributes(name: *const u16, class: i32, out: *mut c_void) -> i32 {
    let result = unsafe { GetFileAttributesExW(name, class, out) };
    let _error = Preserve::new();
    if result != 0
        && !out.is_null()
        && class == GetFileExInfoStandard
        && let Some(set) = library::all()
    {
        let raw = out.cast::<WIN32_FILE_ATTRIBUTE_DATA>();
        let mut v = unsafe { raw.read_unaligned() };
        let size = (v.nFileSizeHigh as u64) << 32 | v.nFileSizeLow as u64;
        if set.iter().any(|f| f.layer.original() == size) {
            let handle = unsafe {
                CreateFileW(
                    name,
                    FILE_READ_ATTRIBUTES,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    null(),
                    OPEN_EXISTING,
                    0,
                    null_mut(),
                )
            };
            if handle != INVALID_HANDLE_VALUE {
                if let Some(f) = library::lookup(handle) {
                    v.ftLastWriteTime = f.filetime();
                    v.nFileSizeLow = f.layer.len() as u32;
                    v.nFileSizeHigh = (f.layer.len() >> 32) as u32;
                    unsafe { raw.write_unaligned(v) };
                }
                unsafe { CloseHandle(handle) };
            }
        }
    }
    result
}
pub unsafe extern "system" fn seek(h: HANDLE, delta: i64, out: *mut i64, method: u32) -> i32 {
    if method == FILE_END {
        let guard = Preserve::new();
        if let Some(f) = library::lookup(h)
            && let Some(pos) = (f.layer.len() as i64).checked_add(delta)
        {
            drop(guard);
            return unsafe { SetFilePointerEx(h, pos, out, FILE_BEGIN) };
        }
    }
    unsafe { SetFilePointerEx(h, delta, out, method) }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn tail_only_to_visible_length() {
        assert_eq!(completed(998, 20, 2, 1000, 1010), 12);
        assert_eq!(completed(1000, 10, 0, 1000, 1010), 10);
        assert_eq!(completed(1004, 50, 0, 1000, 1010), 6);
        assert_eq!(completed(1010, 2, 0, 1000, 1010), 0);
        assert_eq!(completed(1011, 2, 0, 1000, 1010), 0);
    }
    #[test]
    fn do_not_fill_failed_reads() {
        assert_eq!(completed(988, 20, 3, 1000, 1010), 3);
        assert_eq!(completed(0, 20, 0, 1000, 1010), 0);
        assert_eq!(completed(998, 12, 2, 1000, 1000), 2);
    }
}
