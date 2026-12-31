#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;
const CSIDL_WINDOWS: i32 = 0x0024;
const CSIDL_SYSTEM: i32 = 0x0025;
const CSIDL_PROFILE: i32 = 0x0028;

#[repr(C)]
struct MemoryStatusEx {
    dw_length: u32,
    dw_memory_load: u32,
    ull_total_phys: u64,
    ull_avail_phys: u64,
    ull_total_page_file: u64,
    ull_avail_page_file: u64,
    ull_total_virtual: u64,
    ull_avail_virtual: u64,
    ull_avail_extended_virtual: u64,
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn GetStdHandle(n_std_handle: u32) -> isize;
    fn WriteFile(h: isize, buf: *const u8, len: u32, written: *mut u32, ov: *mut u8) -> i32;
    fn GlobalMemoryStatusEx(ms: *mut MemoryStatusEx) -> i32;
    fn ExpandEnvironmentStringsA(src: *const u8, dst: *mut u8, size: u32) -> u32;
    fn GetDiskFreeSpaceExA(dir: *const u8, free_avail: *mut u64, total: *mut u64, free: *mut u64) -> i32;
    fn ExitProcess(code: u32) -> !;
}

#[link(name = "shlwapi", kind = "raw-dylib")]
extern "system" {
    fn PathFindFileNameA(path: *const u8) -> *const u8;
    fn PathFindExtensionA(path: *const u8) -> *const u8;
    fn PathCombineA(dst: *mut u8, dir: *const u8, more: *const u8) -> *mut u8;
}

#[link(name = "shell32", kind = "raw-dylib")]
extern "system" {
    fn SHGetFolderPathA(hwnd: isize, csidl: i32, token: isize, flags: u32, path: *mut u8) -> i32;
    fn IsUserAnAdmin() -> i32;
}

#[link(name = "winmm", kind = "raw-dylib")]
extern "system" {
    fn timeGetTime() -> u32;
}

#[link(name = "ole32", kind = "raw-dylib")]
extern "system" {
    fn CoInitialize(reserved: *mut u8) -> i32;
    fn CoTaskMemAlloc(cb: usize) -> *mut u8;
    fn CoTaskMemFree(pv: *mut u8);
    fn CoUninitialize();
}

#[link(name = "ws2_32", kind = "raw-dylib")]
extern "system" {
    fn gethostname(name: *mut u8, namelen: i32) -> i32;
    fn htons(hostshort: u16) -> u16;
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
    while len < 512 && *ptr.add(len) != 0 {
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
        write_all(stdout, b"=== Win32 Extra DLLs Self-Test ===\r\n");

        // shlwapi
        let sample = b"C:\\Yindows\\Samples\\Win\\win_extras.exe\0";
        write_all(stdout, b"FileName: ");
        write_cstr(stdout, PathFindFileNameA(sample.as_ptr()));
        write_all(stdout, b", Ext: ");
        write_cstr(stdout, PathFindExtensionA(sample.as_ptr()));
        write_all(stdout, b"\r\n");

        let mut combined = [0u8; 260];
        PathCombineA(combined.as_mut_ptr(), b"C:\\Windows\0".as_ptr(), b"System32\\kernel32.dll\0".as_ptr());
        write_all(stdout, b"Combined: ");
        write_cstr(stdout, combined.as_ptr());
        write_all(stdout, b"\r\n");

        // shell32
        let mut prof = [0u8; 260];
        SHGetFolderPathA(0, CSIDL_PROFILE, 0, 0, prof.as_mut_ptr());
        write_all(stdout, b"Profile: ");
        write_cstr(stdout, prof.as_ptr());
        write_all(stdout, b", Admin: ");
        write_u64(stdout, IsUserAnAdmin() as u64);
        write_all(stdout, b"\r\n");

        let mut win_dir = [0u8; 260];
        SHGetFolderPathA(0, CSIDL_WINDOWS, 0, 0, win_dir.as_mut_ptr());
        let mut sys_dir = [0u8; 260];
        SHGetFolderPathA(0, CSIDL_SYSTEM, 0, 0, sys_dir.as_mut_ptr());
        write_all(stdout, b"SysDir: ");
        write_cstr(stdout, sys_dir.as_ptr());
        write_all(stdout, b"\r\n");

        // ExpandEnvironmentStringsA
        let mut exp = [0u8; 260];
        ExpandEnvironmentStringsA(b"%SystemRoot%\\Temp\0".as_ptr(), exp.as_mut_ptr(), 260);
        write_all(stdout, b"Expanded: ");
        write_cstr(stdout, exp.as_ptr());
        write_all(stdout, b"\r\n");

        // GlobalMemoryStatusEx
        let mut ms = MemoryStatusEx {
            dw_length: core::mem::size_of::<MemoryStatusEx>() as u32,
            dw_memory_load: 0, ull_total_phys: 0, ull_avail_phys: 0,
            ull_total_page_file: 0, ull_avail_page_file: 0,
            ull_total_virtual: 0, ull_avail_virtual: 0, ull_avail_extended_virtual: 0,
        };
        GlobalMemoryStatusEx(&mut ms);
        write_all(stdout, b"TotalPhys MiB: ");
        write_u64(stdout, ms.ull_total_phys / (1024 * 1024));
        write_all(stdout, b"\r\n");

        // Disk free space
        let mut free_avail: u64 = 0;
        let mut total_disk: u64 = 0;
        let mut free_disk: u64 = 0;
        GetDiskFreeSpaceExA(b"C:\\\0".as_ptr(), &mut free_avail, &mut total_disk, &mut free_disk);
        write_all(stdout, b"DiskTotal KiB: ");
        write_u64(stdout, total_disk / 1024);
        write_all(stdout, b"\r\n");

        // winmm + ole32 + ws2_32
        write_all(stdout, b"timeGetTime: ");
        write_u64(stdout, timeGetTime() as u64);
        write_all(stdout, b"\r\n");

        CoInitialize(core::ptr::null_mut());
        let ptr = CoTaskMemAlloc(32);
        if !ptr.is_null() {
            *ptr = 0x77u8;
            write_all(stdout, b"CoTaskMem byte: ");
            write_u64(stdout, *ptr as u64);
            write_all(stdout, b"\r\n");
            CoTaskMemFree(ptr);
        }
        CoUninitialize();

        let mut host = [0u8; 64];
        gethostname(host.as_mut_ptr(), 64);
        write_all(stdout, b"WS2 Hostname: ");
        write_cstr(stdout, host.as_ptr());
        write_all(stdout, b", htons(0x1234): ");
        write_u64(stdout, htons(0x1234) as u64);
        write_all(stdout, b"\r\n");

        ExitProcess(0);
    }
}
