//! Larp's native loader does not export a file-provider interface. Title reads use
//! dynamically resolved Win32 functions. DirectStorage uses Rust's direct
//! imports. Adapt just those data slots in the importing EXE for this run.
//! No changes to executable code, system libraries, other mods or disk files.

use crate::{library, reads};
use std::ffi::{CStr, OsString, c_void};
use std::mem::{size_of, transmute};
use std::os::windows::ffi::OsStringExt;
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::sync::OnceLock;
use std::sync::atomic::{AtomicUsize, Ordering};
use windows_sys::Win32::{
    Foundation::{FARPROC, GetLastError, HMODULE, SetLastError},
    System::{
        Diagnostics::Debug::{IMAGE_DIRECTORY_ENTRY_IAT, IMAGE_NT_HEADERS64, IMAGE_SECTION_HEADER},
        LibraryLoader::*,
        Memory::{PAGE_READWRITE, VirtualProtect},
        ProcessStatus::{K32GetModuleInformation, MODULEINFO},
        Threading::GetCurrentProcess,
    },
};
use windows_sys::core::w;

pub fn module_path(module: HMODULE) -> Option<PathBuf> {
    let mut buf = vec![0u16; 32768];
    let len = unsafe { GetModuleFileNameW(module, buf.as_mut_ptr(), buf.len() as u32) } as usize;
    (0 < len && len < buf.len()).then(|| PathBuf::from(OsString::from_wide(&buf[..len])))
}

type Bindings = [(usize, usize); 10];
static FILE_APIS: OnceLock<Bindings> = OnceLock::new();

fn bind(module: HMODULE, name: &CStr, callback: *const ()) -> (usize, usize) {
    let addr = unsafe { GetProcAddress(module, name.as_ptr().cast()) };
    (addr.map_or(0, |f| f as usize), callback as usize)
}

// Do not dereference the input; symbol can be an ordinal. Only replace
// successful resolutions of the exact API currently served by the system.
unsafe extern "system" fn resolve(module: HMODULE, symbol: *const u8) -> FARPROC {
    let actual = unsafe { GetProcAddress(module, symbol) }?;
    if let Some(&(_, target)) = FILE_APIS.get()?.iter().find(|p| p.0 == actual as usize) {
        return unsafe { transmute::<usize, FARPROC>(target) };
    }
    Some(actual)
}

fn supported(base: usize, size: usize) -> Option<(*mut AtomicUsize, usize)> {
    // All bounds are those of the running image, never provided by a mod file.
    let at = |offset: usize, n: usize| (offset.checked_add(n)? <= size).then_some(base + offset);
    let pe = unsafe { *(at(0x3c, 4)? as *const u32) } as usize;
    let header = unsafe {
        (at(pe, size_of::<IMAGE_NT_HEADERS64>())? as *const IMAGE_NT_HEADERS64).read_unaligned()
    };
    if header.Signature != 0x4550
        || header.FileHeader.Machine != 0x8664
        || header.OptionalHeader.Magic != 0x20b
        || header.OptionalHeader.NumberOfRvaAndSizes <= IMAGE_DIRECTORY_ENTRY_IAT as u32
        || header.FileHeader.NumberOfSections > 96
    {
        return None;
    }
    let data = header.OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IAT as usize];
    let begin = data.VirtualAddress as usize;
    let len = data.Size as usize;
    if !(8..=65536).contains(&len) || (begin | len) % 8 != 0 {
        return None;
    }
    let address = at(begin, len)?;
    let table = pe + 24 + header.FileHeader.SizeOfOptionalHeader as usize;
    for i in 0..header.FileHeader.NumberOfSections as usize {
        let n = size_of::<IMAGE_SECTION_HEADER>();
        let s = unsafe { (at(table + i * n, n)? as *const IMAGE_SECTION_HEADER).read_unaligned() };
        let start = s.VirtualAddress as usize;
        let length = unsafe { s.Misc.VirtualSize } as usize;
        // Only a readable non-executable data section can contain our slots.
        if (s.Characteristics & 0x60000000) != 0x40000000 {
            continue;
        }
        if begin >= start && begin + len <= start + length && start + length <= size {
            // install() checks the required file APIs before touching any slot.
            return Some((address as *mut AtomicUsize, len / 8));
        }
    }
    None
}

unsafe fn install(module: HMODULE) -> Option<()> {
    let exe = module_path(null_mut())?;
    let home = exe.parent()?;
    let plugin = module_path(module)?;
    let mods = plugin.parent()?;
    // Use the native mod location across differently named Larp forks.
    // Avoid activating a copy loaded by a secondary host from a temporary path.
    let native_dir = home.join("mods");
    let beside = mods
        .as_os_str()
        .eq_ignore_ascii_case(native_dir.as_os_str());
    let configured = || {
        std::env::var_os("LARP_MODS_DIR").is_some_and(|p| {
            mods.as_os_str()
                .eq_ignore_ascii_case(home.join(p).as_os_str())
        })
    };
    if home
        .file_name()
        .is_some_and(|p| p.eq_ignore_ascii_case("CometCore"))
        || !plugin.file_name()?.eq_ignore_ascii_case("VinylStudio.asi")
        || (!beside && !configured())
    {
        return None;
    }
    let folder = mods.join("VinylStudio");
    let host = unsafe { GetModuleHandleW(null()) };
    let mut image = MODULEINFO::default();
    if host.is_null()
        || unsafe {
            K32GetModuleInformation(
                GetCurrentProcess(),
                host,
                &mut image,
                size_of::<MODULEINFO>() as u32,
            )
        } == 0
    {
        return None;
    }
    let (ptr, count) = supported(host as usize, image.SizeOfImage as usize)?;
    let k = unsafe { GetModuleHandleW(w!("kernel32.dll")) };
    let nt = unsafe { GetModuleHandleW(w!("ntdll.dll")) };
    if k.is_null() || nt.is_null() {
        return None;
    }
    let api = [
        bind(k, c"GetProcAddress", resolve as *const ()),
        bind(k, c"ReadFile", reads::read as *const ()),
        bind(nt, c"NtReadFile", reads::nt_read as *const ()),
        bind(k, c"GetFileInformationByHandle", reads::info as *const ()),
        bind(
            k,
            c"GetFileInformationByHandleEx",
            reads::info_ex as *const (),
        ),
        bind(k, c"GetFileSizeEx", reads::size_ex as *const ()),
        bind(k, c"GetFileSize", reads::size as *const ()),
        bind(k, c"GetFileTime", reads::time as *const ()),
        bind(k, c"GetFileAttributesExW", reads::attributes as *const ()),
        bind(k, c"SetFilePointerEx", reads::seek as *const ()),
    ];
    let slots = unsafe { std::slice::from_raw_parts(ptr, count) };
    // Decline a conflicting or unrecognised setup instead of half-installing.
    if api.iter().any(|entry| entry.0 == 0)
        || !api[..5]
            .iter()
            .all(|pair| slots.iter().any(|s| s.load(Ordering::Acquire) == pair.0))
    {
        return None;
    }
    library::FOLDER.set(folder).ok()?;
    FILE_APIS.set(api).ok()?;
    // The launcher keeps plugins loaded. Pin once as a safeguard against
    // someone unloading the callbacks while the title still holds a pointer.
    let mut pinned = null_mut();
    if unsafe {
        GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            module.cast(),
            &mut pinned,
        )
    } == 0
    {
        return None;
    }
    // Protect and restore each page separately: the IAT can cross pages.
    let width = size_of::<AtomicUsize>();
    let mut pos = 0;
    while pos < count {
        let address = unsafe { ptr.add(pos) } as usize;
        let n = ((4096 - address % 4096) / width).min(count - pos);
        let mut old = 0;
        if unsafe {
            VirtualProtect(
                address as *const c_void,
                n * width,
                PAGE_READWRITE,
                &mut old,
            )
        } == 0
        {
            return None;
        }
        for slot in &slots[pos..pos + n] {
            let existing = slot.load(Ordering::Acquire);
            if let Some(&(_, new)) = api.iter().find(|p| p.0 == existing) {
                let _ = slot.compare_exchange(existing, new, Ordering::AcqRel, Ordering::Acquire);
            }
        }
        let mut dummy = 0;
        unsafe { VirtualProtect(address as *const c_void, n * width, old, &mut dummy) };
        pos += n;
    }
    library::INSTALLED.store(true, Ordering::Release);
    Some(())
}
pub unsafe fn attach(module: HMODULE) {
    let error = unsafe { GetLastError() };
    let _ = unsafe { install(module) };
    unsafe { SetLastError(error) };
}
