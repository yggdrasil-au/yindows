#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

const STD_OUTPUT_HANDLE: u32 = (-11i32) as u32;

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

unsafe fn write_u32(handle: isize, mut value: u32) {
    let mut buf = [0u8; 16];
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
        write_all(
            stdout,
            b"Hello from a REAL Windows PE32+ (.exe)!\r\nRunning inside YggdrasilOS Win32 Sandbox!\r\nSum 1..10 = ",
        );

        let mut sum: u32 = 0;
        let mut i: u32 = 1;
        while i <= 10 {
            sum += i;
            i += 1;
        }

        write_u32(stdout, sum);
        write_all(stdout, b"\r\n");
        ExitProcess(0);
    }
}
