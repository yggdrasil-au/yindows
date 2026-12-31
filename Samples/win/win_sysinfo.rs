#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;
const HKEY_CURRENT_USER: usize = 0x8000_0001;
const REG_SZ: u32 = 1;
const GENERIC_WRITE: u32 = 0x4000_0000;
const CREATE_ALWAYS: u32 = 2;
const FILE_ATTRIBUTE_NORMAL: u32 = 0x80;
const INVALID_HANDLE_VALUE: isize = -1;

#[repr(C)]
struct SystemTime {
    year: u16,
    month: u16,
    day_of_week: u16,
    day: u16,
    hour: u16,
    minute: u16,
    second: u16,
    milliseconds: u16,
}

#[repr(C)]
struct SystemInfo {
    arch: u16,
    reserved: u16,
    page_size: u32,
    min_addr: usize,
    max_addr: usize,
    active_proc_mask: usize,
    num_processors: u32,
    proc_type: u32,
    alloc_gran: u32,
    proc_level: u16,
    proc_rev: u16,
}

#[repr(C)]
struct Win32FindDataA {
    attrs: u32,
    ft_create: [u32; 2],
    ft_access: [u32; 2],
    ft_write: [u32; 2],
    size_hi: u32,
    size_lo: u32,
    res0: u32,
    res1: u32,
    file_name: [u8; 260],
    alt_name: [u8; 14],
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn GetStdHandle(n_std_handle: u32) -> isize;
    fn WriteFile(h: isize, buf: *const u8, len: u32, written: *mut u32, ov: *mut u8) -> i32;
    fn GetComputerNameA(buf: *mut u8, size: *mut u32) -> i32;
    fn GetSystemInfo(info: *mut SystemInfo);
    fn GetSystemTime(st: *mut SystemTime);
    fn SetEnvironmentVariableA(name: *const u8, val: *const u8) -> i32;
    fn GetEnvironmentVariableA(name: *const u8, buf: *mut u8, size: u32) -> u32;
    fn GetProcessHeap() -> isize;
    fn HeapAlloc(heap: isize, flags: u32, bytes: usize) -> *mut u8;
    fn HeapFree(heap: isize, flags: u32, ptr: *mut u8) -> i32;
    fn GetModuleHandleA(name: *const u8) -> isize;
    fn GetProcAddress(mod_h: isize, name: *const u8) -> usize;
    fn CreateDirectoryA(path: *const u8, sec: *mut u8) -> i32;
    fn CreateFileA(path: *const u8, access: u32, share: u32, sec: *mut u8, disp: u32, attrs: u32, tmpl: isize) -> isize;
    fn CloseHandle(h: isize) -> i32;
    fn FindFirstFileA(pattern: *const u8, data: *mut Win32FindDataA) -> isize;
    fn FindNextFileA(h: isize, data: *mut Win32FindDataA) -> i32;
    fn FindClose(h: isize) -> i32;
    fn ExitProcess(code: u32) -> !;
}

#[link(name = "advapi32", kind = "raw-dylib")]
extern "system" {
    fn GetUserNameA(buf: *mut u8, size: *mut u32) -> i32;
    fn RegCreateKeyExA(
        h_key: usize,
        sub_key: *const u8,
        reserved: u32,
        class: *const u8,
        options: u32,
        sam: u32,
        sec: *mut u8,
        out_key: *mut usize,
        disp: *mut u32,
    ) -> u32;
    fn RegSetValueExA(h_key: usize, name: *const u8, res: u32, ty: u32, data: *const u8, cb: u32) -> u32;
    fn RegQueryValueExA(h_key: usize, name: *const u8, res: *mut u32, ty: *mut u32, data: *mut u8, cb: *mut u32) -> u32;
    fn RegCloseKey(h_key: usize) -> u32;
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
        write_all(stdout, b"=== Win32 Extended API Self-Test ===\r\n");

        // Computer & user name
        let mut comp = [0u8; 64];
        let mut comp_len: u32 = 64;
        GetComputerNameA(comp.as_mut_ptr(), &mut comp_len);
        write_all(stdout, b"Computer: ");
        write_cstr(stdout, comp.as_ptr());
        write_all(stdout, b"\r\n");

        let mut user = [0u8; 64];
        let mut user_len: u32 = 64;
        GetUserNameA(user.as_mut_ptr(), &mut user_len);
        write_all(stdout, b"User: ");
        write_cstr(stdout, user.as_ptr());
        write_all(stdout, b"\r\n");

        // SystemInfo & Time
        let mut si = SystemInfo {
            arch: 0, reserved: 0, page_size: 0, min_addr: 0, max_addr: 0,
            active_proc_mask: 0, num_processors: 0, proc_type: 0, alloc_gran: 0,
            proc_level: 0, proc_rev: 0,
        };
        GetSystemInfo(&mut si);
        write_all(stdout, b"PageSize: ");
        write_u64(stdout, si.page_size as u64);
        write_all(stdout, b", CPUs: ");
        write_u64(stdout, si.num_processors as u64);
        write_all(stdout, b"\r\n");

        let mut st = SystemTime { year: 0, month: 0, day_of_week: 0, day: 0, hour: 0, minute: 0, second: 0, milliseconds: 0 };
        GetSystemTime(&mut st);
        write_all(stdout, b"UTC Year: ");
        write_u64(stdout, st.year as u64);
        write_all(stdout, b"\r\n");

        // Env var roundtrip
        SetEnvironmentVariableA(b"YGG_WIN_TEST\0".as_ptr(), b"OK_ENV\0".as_ptr());
        let mut env_buf = [0u8; 64];
        let env_len = GetEnvironmentVariableA(b"YGG_WIN_TEST\0".as_ptr(), env_buf.as_mut_ptr(), 64);
        write_all(stdout, b"Env[YGG_WIN_TEST]: ");
        if env_len > 0 { write_cstr(stdout, env_buf.as_ptr()); }
        write_all(stdout, b"\r\n");

        // Private Sandbox Registry roundtrip
        let mut h_key: usize = 0;
        let mut disp: u32 = 0;
        let rc_create = RegCreateKeyExA(
            HKEY_CURRENT_USER,
            b"Software\\YggdrasilTest\0".as_ptr(),
            0,
            core::ptr::null(),
            0,
            0xF003F,
            core::ptr::null_mut(),
            &mut h_key,
            &mut disp,
        );
        if rc_create == 0 && h_key != 0 {
            let val = b"RegIsolatedOK\0";
            RegSetValueExA(h_key, b"Status\0".as_ptr(), 0, REG_SZ, val.as_ptr(), val.len() as u32);
            let mut out_buf = [0u8; 64];
            let mut out_len: u32 = 64;
            let mut out_ty: u32 = 0;
            let rc_q = RegQueryValueExA(h_key, b"Status\0".as_ptr(), core::ptr::null_mut(), &mut out_ty, out_buf.as_mut_ptr(), &mut out_len);
            if rc_q == 0 {
                write_all(stdout, b"Registry: ");
                write_cstr(stdout, out_buf.as_ptr());
                write_all(stdout, b"\r\n");
            }
            RegCloseKey(h_key);
        }

        // Dynamic GetProcAddress call
        let k32 = GetModuleHandleA(b"kernel32.dll\0".as_ptr());
        let p_get_pid = GetProcAddress(k32, b"GetCurrentProcessId\0".as_ptr());
        if p_get_pid != 0 {
            let get_pid: extern "system" fn() -> u32 = core::mem::transmute(p_get_pid);
            write_all(stdout, b"Dynamic GetCurrentProcessId: ");
            write_u64(stdout, get_pid() as u64);
            write_all(stdout, b"\r\n");
        }

        // HeapAlloc / HeapFree
        let heap = GetProcessHeap();
        let mem_ptr = HeapAlloc(heap, 8, 64);
        if !mem_ptr.is_null() {
            *mem_ptr = 0x5Au8;
            write_all(stdout, b"HeapAlloc byte[0]: ");
            write_u64(stdout, *mem_ptr as u64);
            write_all(stdout, b"\r\n");
            HeapFree(heap, 0, mem_ptr);
        }

        // Directory + FindFirstFileA/FindNextFileA
        CreateDirectoryA(b"C:\\Temp\0".as_ptr(), core::ptr::null_mut());
        let hf = CreateFileA(b"C:\\Temp\\probe.txt\0".as_ptr(), GENERIC_WRITE, 0, core::ptr::null_mut(), CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, 0);
        if hf != INVALID_HANDLE_VALUE {
            write_all(hf, b"find-me");
            CloseHandle(hf);
        }
        let mut fd = Win32FindDataA {
            attrs: 0, ft_create: [0; 2], ft_access: [0; 2], ft_write: [0; 2],
            size_hi: 0, size_lo: 0, res0: 0, res1: 0,
            file_name: [0; 260], alt_name: [0; 14],
        };
        let h_find = FindFirstFileA(b"C:\\Temp\\*\0".as_ptr(), &mut fd);
        let mut found_count: u64 = 0;
        if h_find != INVALID_HANDLE_VALUE {
            loop {
                found_count += 1;
                write_all(stdout, b"Found: ");
                write_cstr(stdout, fd.file_name.as_ptr());
                write_all(stdout, b"\r\n");
                if FindNextFileA(h_find, &mut fd) == 0 {
                    break;
                }
            }
            FindClose(h_find);
        }
        write_all(stdout, b"FindCount: ");
        write_u64(stdout, found_count);
        write_all(stdout, b"\r\n");

        ExitProcess(0);
    }
}
