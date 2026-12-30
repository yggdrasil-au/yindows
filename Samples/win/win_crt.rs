// Minimal standalone CRT stubs for zero-SDK #![no_std] Rust Windows PE32+ binaries.

#[no_mangle]
pub static _fltused: i32 = 0;

#[no_mangle]
pub unsafe extern "C" fn memcpy(dst: *mut u8, src: *const u8, n: usize) -> *mut u8 {
    let mut i = 0;
    while i < n {
        *dst.add(i) = *src.add(i);
        i += 1;
    }
    dst
}

#[no_mangle]
pub unsafe extern "C" fn memset(dst: *mut u8, val: i32, n: usize) -> *mut u8 {
    let mut i = 0;
    while i < n {
        *dst.add(i) = val as u8;
        i += 1;
    }
    dst
}

#[no_mangle]
pub unsafe extern "C" fn memcmp(a: *const u8, b: *const u8, n: usize) -> i32 {
    let mut i = 0;
    while i < n {
        let ba = *a.add(i);
        let bb = *b.add(i);
        if ba != bb {
            return ba as i32 - bb as i32;
        }
        i += 1;
    }
    0
}

#[no_mangle]
pub extern "C" fn __CxxFrameHandler3() -> i32 {
    0
}
