#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;
const GENERIC_WRITE: u32 = 0x4000_0000;
const GENERIC_READ: u32 = 0x8000_0000;
const CREATE_ALWAYS: u32 = 2;
const OPEN_EXISTING: u32 = 3;
const FILE_ATTRIBUTE_NORMAL: u32 = 0x80;
const INVALID_HANDLE_VALUE: isize = -1;

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn GetStdHandle(n_std_handle: u32) -> isize;
    fn WriteFile(
        h_file: isize,
        lp_buffer: *const u8,
        n_number_of_bytes_to_write: u32,
        lp_number_of_bytes_written: *mut u32,
        lp_overlapped: *mut u8,
    ) -> i32;
    fn ReadFile(
        h_file: isize,
        lp_buffer: *mut u8,
        n_number_of_bytes_to_read: u32,
        lp_number_of_bytes_read: *mut u32,
        lp_overlapped: *mut u8,
    ) -> i32;
    fn CreateFileA(
        lp_file_name: *const u8,
        dw_desired_access: u32,
        dw_share_mode: u32,
        lp_security_attributes: *mut u8,
        dw_creation_disposition: u32,
        dw_flags_and_attributes: u32,
        h_template_file: isize,
    ) -> isize;
    fn CloseHandle(h_object: isize) -> i32;
    fn GetTickCount64() -> u64;
    fn ExitProcess(u_exit_code: u32) -> !;
}

#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    unsafe { ExitProcess(1) }
}

unsafe fn write_all(handle: isize, bytes: &[u8]) {
    let mut written: u32 = 0;
    WriteFile(
        handle,
        bytes.as_ptr(),
        bytes.len() as u32,
        &mut written,
        core::ptr::null_mut(),
    );
}

unsafe fn write_u64(handle: isize, mut value: u64) {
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
    write_all(handle, &buf[pos..]);
}

#[no_mangle]
pub extern "system" fn mainCRTStartup() -> ! {
    unsafe {
        let stdout = GetStdHandle(STD_OUTPUT_HANDLE);
        write_all(stdout, b"Win32 Sandbox File I/O Test\r\n");

        let path = b"C:\\Windows\\win_test.txt\0";
        let payload = b"Sandboxed Win32 file I/O works!\r\n";

        let h_write = CreateFileA(
            path.as_ptr(),
            GENERIC_WRITE,
            0,
            core::ptr::null_mut(),
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            0,
        );
        if h_write == INVALID_HANDLE_VALUE {
            write_all(stdout, b"ERROR: CreateFileA write failed.\r\n");
            ExitProcess(2);
        }
        write_all(h_write, payload);
        CloseHandle(h_write);

        let h_read = CreateFileA(
            path.as_ptr(),
            GENERIC_READ,
            0,
            core::ptr::null_mut(),
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            0,
        );
        if h_read == INVALID_HANDLE_VALUE {
            write_all(stdout, b"ERROR: CreateFileA read failed.\r\n");
            ExitProcess(3);
        }

        let mut buf = [0u8; 128];
        let mut bytes_read: u32 = 0;
        ReadFile(
            h_read,
            buf.as_mut_ptr(),
            buf.len() as u32,
            &mut bytes_read,
            core::ptr::null_mut(),
        );
        CloseHandle(h_read);

        write_all(stdout, b"Read back from C:\\Windows\\win_test.txt:\r\n");
        let len = bytes_read as usize;
        let clamped = if len > buf.len() { buf.len() } else { len };
        write_all(stdout, &buf[..clamped]);

        write_all(stdout, b"TickCount64: ");
        write_u64(stdout, GetTickCount64());
        write_all(stdout, b"\r\n");

        ExitProcess(0);
    }
}
