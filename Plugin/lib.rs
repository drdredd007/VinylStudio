//! Read-only vehicle catalogue plugin for Windows x64 Larp runners with native ASI loading.
//! The launcher's built-in mods folder loads this library before the title.
//! It owns no launcher, driver or worker process. All edits live in read buffers.
#![cfg(all(windows, target_arch = "x86_64"))]

mod imports;
mod library;
mod reads;
#[path = "../Native/vf.rs"]
#[allow(dead_code)]
mod vf;

use std::ffi::c_void;
use windows_sys::Win32::{Foundation::HINSTANCE, System::SystemServices::DLL_PROCESS_ATTACH};

/// # Safety
/// Called by Windows on the native module loading thread. No file parsing,
/// thread creation, waits, LoadLibrary or background work under the loader lock.
#[cfg(not(test))]
#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(module: HINSTANCE, reason: u32, _: *mut c_void) -> i32 {
    if reason == DLL_PROCESS_ATTACH {
        unsafe { imports::attach(module) };
    }
    1
}
