#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;

#[repr(C)]
struct OsVersionInfoW {
    size: u32,
    major: u32,
    minor: u32,
    build: u32,
    platform_id: u32,
    csd_version: [u16; 128],
}

#[repr(C)]
struct AnsiString {
    length: u16,
    max_length: u16,
    pad: u32,
    buffer: *const u8,
}

#[repr(C)]
struct ProcessBasicInfo {
    exit_status: usize,
    peb_base: usize,
    affinity: usize,
    base_prio: usize,
    unique_pid: usize,
    inherited_pid: usize,
}

#[repr(C)]
struct TimeZoneInfo {
    bias: i32,
    standard_name: [u16; 32],
    standard_date: [u16; 8],
    standard_bias: i32,
    daylight_name: [u16; 32],
    daylight_date: [u16; 8],
    daylight_bias: i32,
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn GetStdHandle(n_std_handle: u32) -> isize;
    fn WriteFile(h: isize, buf: *const u8, len: u32, written: *mut u32, ov: *mut u8) -> i32;
    fn GetLogicalDriveStringsA(len: u32, buf: *mut u8) -> u32;
    fn GetTimeZoneInformation(tzi: *mut TimeZoneInfo) -> u32;
    fn GetProcessHeap() -> isize;
    fn ExitProcess(code: u32) -> !;
}

#[link(name = "ntdll", kind = "raw-dylib")]
extern "system" {
    fn RtlGetVersion(info: *mut OsVersionInfoW) -> u32;
    fn RtlInitAnsiString(dest: *mut AnsiString, src: *const u8);
    fn RtlRandomEx(seed: *mut u32) -> u32;
    fn NtQueryInformationProcess(h: isize, cls: u32, info: *mut u8, len: u32, ret_len: *mut u32) -> u32;
    fn RtlAllocateHeap(heap: isize, flags: u32, size: usize) -> *mut u8;
    fn RtlFreeHeap(heap: isize, flags: u32, ptr: *mut u8) -> i32;
}

#[link(name = "user32", kind = "raw-dylib")]
extern "system" {
    fn GetDesktopWindow() -> isize;
    fn GetDoubleClickTime() -> u32;
    fn MapVirtualKeyA(code: u32, map_type: u32) -> u32;
    fn GetDC(hwnd: isize) -> isize;
    fn ReleaseDC(hwnd: isize, hdc: isize) -> i32;
}

#[link(name = "gdi32", kind = "raw-dylib")]
extern "system" {
    fn GetDeviceCaps(hdc: isize, index: i32) -> i32;
}

#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    unsafe { ExitProcess(1) }
}

unsafe fn write_all(h: isize, bytes: &[u8]) {
    let mut written: u32 = 0;
    WriteFile(h, bytes.as_ptr(), bytes.len() as u32, &mut written, core::ptr::null_mut());
}

unsafe fn write_cstr(h: isize, ptr: *const u8) {
    let mut len = 0usize;
    while len < 256 && *ptr.add(len) != 0 {
        len += 1;
    }
    write_all(h, core::slice::from_raw_parts(ptr, len));
}

unsafe fn write_u64(h: isize, mut value: u64) {
    let mut buf = [0u8; 24];
    let mut pos = buf.len();
    if value == 0 {
        pos -= 1;
        buf[pos] = b'0';
    } else {
        while value > 0 {
            pos -= 1;
            buf[pos] = b'0' + (value % 10) as u8;
            value /= 10;
        }
    }
    write_all(h, &buf[pos..]);
}

#[no_mangle]
pub extern "system" fn mainCRTStartup() -> ! {
    unsafe {
        let stdout = GetStdHandle(STD_OUTPUT_HANDLE);
        write_all(stdout, b"=== Win32 ntdll + GDI/User32 Wave F ===\r\n");

        let mut ver = OsVersionInfoW {
            size: core::mem::size_of::<OsVersionInfoW>() as u32,
            major: 0, minor: 0, build: 0, platform_id: 0,
            csd_version: [0; 128],
        };
        RtlGetVersion(&mut ver);
        write_all(stdout, b"NT Version: ");
        write_u64(stdout, ver.major as u64);
        write_all(stdout, b".");
        write_u64(stdout, ver.minor as u64);
        write_all(stdout, b".");
        write_u64(stdout, ver.build as u64);
        write_all(stdout, b"\r\n");

        let mut astr = AnsiString { length: 0, max_length: 0, pad: 0, buffer: core::ptr::null() };
        RtlInitAnsiString(&mut astr, b"YggdrasilNT\0".as_ptr());
        write_all(stdout, b"ANSI_STRING len: ");
        write_u64(stdout, astr.length as u64);
        write_all(stdout, b"\r\n");

        let mut seed: u32 = 12345;
        let rnd = RtlRandomEx(&mut seed);
        write_all(stdout, b"RtlRandomEx: ");
        write_u64(stdout, rnd as u64);
        write_all(stdout, b"\r\n");

        let mut pbi = ProcessBasicInfo { exit_status: 0, peb_base: 0, affinity: 0, base_prio: 0, unique_pid: 0, inherited_pid: 0 };
        let mut ret_len: u32 = 0;
        NtQueryInformationProcess(-1, 0, (&mut pbi as *mut ProcessBasicInfo) as *mut u8, core::mem::size_of::<ProcessBasicInfo>() as u32, &mut ret_len);
        write_all(stdout, b"NtQueryInfo PID: ");
        write_u64(stdout, pbi.unique_pid as u64);
        write_all(stdout, b"\r\n");

        let heap = GetProcessHeap();
        let p = RtlAllocateHeap(heap, 8, 32);
        if !p.is_null() {
            *p = 0x42u8;
            write_all(stdout, b"RtlHeap byte: ");
            write_u64(stdout, *p as u64);
            write_all(stdout, b"\r\n");
            RtlFreeHeap(heap, 0, p);
        }

        let mut drives = [0u8; 32];
        GetLogicalDriveStringsA(32, drives.as_mut_ptr());
        write_all(stdout, b"Drives: ");
        write_cstr(stdout, drives.as_ptr());
        write_all(stdout, b"\r\n");

        let mut tzi = TimeZoneInfo {
            bias: 0, standard_name: [0; 32], standard_date: [0; 8], standard_bias: 0,
            daylight_name: [0; 32], daylight_date: [0; 8], daylight_bias: 0,
        };
        GetTimeZoneInformation(&mut tzi);
        write_all(stdout, b"TZ char0: ");
        write_u64(stdout, tzi.standard_name[0] as u64);
        write_all(stdout, b"\r\n");

        let desk = GetDesktopWindow();
        let hdc = GetDC(desk);
        let dpi_x = GetDeviceCaps(hdc, 88);
        let bpp = GetDeviceCaps(hdc, 12);
        ReleaseDC(desk, hdc);
        write_all(stdout, b"GDI DPI=");
        write_u64(stdout, dpi_x as u64);
        write_all(stdout, b" BPP=");
        write_u64(stdout, bpp as u64);
        write_all(stdout, b" DblClick=");
        write_u64(stdout, GetDoubleClickTime() as u64);
        write_all(stdout, b" MapVK=");
        write_u64(stdout, MapVirtualKeyA(0x41, 0) as u64);
        write_all(stdout, b"\r\n");

        ExitProcess(0);
    }
}
