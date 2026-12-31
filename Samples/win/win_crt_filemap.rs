#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;
const HKEY_LOCAL_MACHINE: usize = 0x8000_0002;
const GENERIC_READ: u32 = 0x8000_0000;
const GENERIC_WRITE: u32 = 0x4000_0000;
const OPEN_EXISTING: u32 = 3;
const FILE_ATTRIBUTE_NORMAL: u32 = 0x80;
const PAGE_READONLY: u32 = 2;
const FILE_MAP_READ: u32 = 4;

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn GetStdHandle(n_std_handle: u32) -> isize;
    fn WriteFile(h: isize, buf: *const u8, len: u32, written: *mut u32, ov: *mut u8) -> i32;
    fn ReadFile(h: isize, buf: *mut u8, len: u32, read: *mut u32, ov: *mut u8) -> i32;
    fn CreatePipe(r: *mut isize, w: *mut isize, sec: *mut u8, size: u32) -> i32;
    fn CreateFileA(path: *const u8, access: u32, share: u32, sec: *mut u8, disp: u32, attrs: u32, tmpl: isize) -> isize;
    fn CreateFileMappingA(h: isize, sec: *mut u8, prot: u32, max_hi: u32, max_lo: u32, name: *const u8) -> isize;
    fn MapViewOfFile(h: isize, access: u32, off_hi: u32, off_lo: u32, bytes: usize) -> *const u8;
    fn UnmapViewOfFile(addr: *const u8) -> i32;
    fn CloseHandle(h: isize) -> i32;
    fn ExitProcess(code: u32) -> !;
}

#[link(name = "advapi32", kind = "raw-dylib")]
extern "system" {
    fn RegGetValueA(h_key: usize, sub: *const u8, val: *const u8, flags: u32, ty: *mut u32, data: *mut u8, cb: *mut u32) -> u32;
    fn OpenProcessToken(proc_h: isize, access: u32, tok: *mut isize) -> i32;
    fn GetTokenInformation(tok: isize, cls: u32, info: *mut u8, len: u32, ret_len: *mut u32) -> i32;
}

#[link(name = "msvcrt", kind = "raw-dylib")]
extern "C" {
    fn fopen(path: *const u8, mode: *const u8) -> *mut u8;
    fn fclose(fp: *mut u8) -> i32;
    fn fwrite(ptr: *const u8, size: usize, count: usize, fp: *mut u8) -> usize;
    fn fread(ptr: *mut u8, size: usize, count: usize, fp: *mut u8) -> usize;
    fn fseek(fp: *mut u8, off: i32, origin: i32) -> i32;
    fn toupper(c: i32) -> i32;
    fn isdigit(c: i32) -> i32;
    fn _stricmp(a: *const u8, b: *const u8) -> i32;
    fn strlen(s: *const u8) -> usize;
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
    let len = strlen(ptr);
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
        write_all(stdout, b"=== Win32 Wave G: Pipe + FileMap + CRT + Token ===\r\n");

        // 1. CreatePipe roundtrip
        let mut h_r: isize = 0;
        let mut h_w: isize = 0;
        CreatePipe(&mut h_r, &mut h_w, core::ptr::null_mut(), 0);
        let pmsg = b"win32-pipe-ok";
        write_all(h_w, pmsg);
        let mut pbuf = [0u8; 32];
        let mut got: u32 = 0;
        ReadFile(h_r, pbuf.as_mut_ptr(), 32, &mut got, core::ptr::null_mut());
        CloseHandle(h_r);
        CloseHandle(h_w);
        write_all(stdout, b"Pipe: ");
        write_all(stdout, &pbuf[..(got as usize).min(32)]);
        write_all(stdout, b"\r\n");

        // 2. CRT fopen/fwrite/fseek/fread/fclose
        let fp = fopen(b"C:\\Temp\\crt_test.txt\0".as_ptr(), b"wb+\0".as_ptr());
        if !fp.is_null() {
            let msg = b"crt-file-stream-ok";
            fwrite(msg.as_ptr(), 1, msg.len(), fp);
            fseek(fp, 0, 0);
            let mut fbuf = [0u8; 32];
            let fn_read = fread(fbuf.as_mut_ptr(), 1, 31, fp);
            fclose(fp);
            write_all(stdout, b"CRT FILE*: ");
            write_all(stdout, &fbuf[..fn_read.min(31)]);
            write_all(stdout, b"\r\n");
        }

        // 3. CreateFileMappingA / MapViewOfFile
        let hf = CreateFileA(b"C:\\Temp\\crt_test.txt\0".as_ptr(), GENERIC_READ | GENERIC_WRITE, 0, core::ptr::null_mut(), OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, 0);
        if hf != -1 {
            let hm = CreateFileMappingA(hf, core::ptr::null_mut(), PAGE_READONLY, 0, 0, core::ptr::null());
            if hm != 0 {
                let view = MapViewOfFile(hm, FILE_MAP_READ, 0, 0, 64);
                if !view.is_null() {
                    write_all(stdout, b"MapView: ");
                    write_all(stdout, core::slice::from_raw_parts(view, 18));
                    write_all(stdout, b"\r\n");
                    UnmapViewOfFile(view);
                }
                CloseHandle(hm);
            }
            CloseHandle(hf);
        }

        // 4. ctype + _stricmp
        let up = toupper(b'y' as i32) as u8;
        write_all(stdout, b"toupper('y')=");
        write_all(stdout, &[up]);
        write_all(stdout, b" isdigit('7')=");
        write_u64(stdout, isdigit(b'7' as i32) as u64);
        write_all(stdout, b" _stricmp=");
        write_u64(stdout, _stricmp(b"AbC\0".as_ptr(), b"aBc\0".as_ptr()) as u64);
        write_all(stdout, b"\r\n");

        // 5. RegGetValueA + OpenProcessToken / GetTokenInformation
        let mut rbuf = [0u8; 64];
        let mut rcb: u32 = 64;
        let mut rty: u32 = 0;
        let rc = RegGetValueA(
            HKEY_LOCAL_MACHINE,
            b"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\0".as_ptr(),
            b"ProductName\0".as_ptr(),
            0,
            &mut rty,
            rbuf.as_mut_ptr(),
            &mut rcb,
        );
        if rc == 0 {
            write_all(stdout, b"RegGetValue: ");
            write_cstr(stdout, rbuf.as_ptr());
            write_all(stdout, b"\r\n");
        }

        let mut tok: isize = 0;
        OpenProcessToken(-1, 8, &mut tok);
        let mut elev: u32 = 0;
        let mut rlen: u32 = 0;
        GetTokenInformation(tok, 20, (&mut elev as *mut u32) as *mut u8, 4, &mut rlen);
        CloseHandle(tok);
        write_all(stdout, b"TokenElevation=");
        write_u64(stdout, elev as u64);
        write_all(stdout, b"\r\n");

        ExitProcess(0);
    }
}
