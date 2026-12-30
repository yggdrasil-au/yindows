#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

#[link(name = "user32", kind = "raw-dylib")]
extern "system" {
    fn MessageBoxA(
        h_wnd: isize,
        lp_text: *const u8,
        lp_caption: *const u8,
        u_type: u32,
    ) -> i32;
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn ExitProcess(u_exit_code: u32) -> !;
}

#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    unsafe { ExitProcess(1) }
}

#[no_mangle]
pub extern "system" fn mainCRTStartup() -> ! {
    unsafe {
        let text = b"Hello from a real Windows GUI .exe!\nRunning inside YggdrasilOS Win32 Sandbox.\0";
        let caption = b"Yggdrasil Win32 Sandbox\0";
        MessageBoxA(0, text.as_ptr(), caption.as_ptr(), 0);
        ExitProcess(0);
    }
}
