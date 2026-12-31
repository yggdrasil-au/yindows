#![no_std]
#![no_main]

use core::panic::PanicInfo;

mod win_crt;

#[repr(C)]
struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

#[link(name = "user32", kind = "raw-dylib")]
extern "system" {
    fn CreateWindowExA(
        ex_style: u32,
        class_name: *const u8,
        window_name: *const u8,
        style: u32,
        x: i32,
        y: i32,
        width: i32,
        height: i32,
        parent: isize,
        menu: isize,
        instance: isize,
        param: *mut u8,
    ) -> isize;
    fn ShowWindow(hwnd: isize, cmd_show: i32) -> i32;
    fn GetDC(hwnd: isize) -> isize;
    fn ReleaseDC(hwnd: isize, hdc: isize) -> i32;
    fn FillRect(hdc: isize, rect: *const Rect, brush: isize) -> i32;
}

#[link(name = "gdi32", kind = "raw-dylib")]
extern "system" {
    fn CreateSolidBrush(color: u32) -> isize;
    fn DeleteObject(obj: isize) -> i32;
    fn SetTextColor(hdc: isize, color: u32) -> u32;
    fn SetBkMode(hdc: isize, mode: i32) -> i32;
    fn TextOutA(hdc: isize, x: i32, y: i32, text: *const u8, len: i32) -> i32;
}

#[link(name = "kernel32", kind = "raw-dylib")]
extern "system" {
    fn ExitProcess(code: u32) -> !;
}

#[panic_handler]
fn panic(_info: &PanicInfo) -> ! {
    unsafe { ExitProcess(1) }
}

const fn rgb(r: u32, g: u32, b: u32) -> u32 {
    r | (g << 8) | (b << 16)
}

#[no_mangle]
pub extern "system" fn mainCRTStartup() -> ! {
    unsafe {
        let hwnd = CreateWindowExA(
            0,
            b"YggWin32Canvas\0".as_ptr(),
            b"Win32 GDI Canvas Demo\0".as_ptr(),
            0x00CF_0000,
            100,
            100,
            520,
            320,
            0,
            0,
            0,
            core::ptr::null_mut(),
        );
        ShowWindow(hwnd, 5);

        let hdc = GetDC(hwnd);
        let bg = CreateSolidBrush(rgb(20, 28, 44));
        let card_blue = CreateSolidBrush(rgb(0, 120, 215));
        let card_green = CreateSolidBrush(rgb(16, 160, 110));
        let card_amber = CreateSolidBrush(rgb(232, 160, 32));

        let r_bg = Rect { left: 0, top: 0, right: 520, bottom: 320 };
        let r_b = Rect { left: 24, top: 64, right: 170, bottom: 200 };
        let r_g = Rect { left: 186, top: 64, right: 332, bottom: 200 };
        let r_a = Rect { left: 348, top: 64, right: 494, bottom: 200 };

        FillRect(hdc, &r_bg, bg);
        FillRect(hdc, &r_b, card_blue);
        FillRect(hdc, &r_g, card_green);
        FillRect(hdc, &r_a, card_amber);

        SetBkMode(hdc, 1); // TRANSPARENT
        SetTextColor(hdc, rgb(255, 255, 255));
        let title = b"Hello from real Win32 GDI (CreateWindowExA + FillRect + TextOutA)!";
        TextOutA(hdc, 24, 24, title.as_ptr(), title.len() as i32);

        let b1 = b"kernel32 + advapi32";
        let b2 = b"user32 + gdi32";
        let b3 = b"msvcrt + bcrypt";
        TextOutA(hdc, 36, 124, b1.as_ptr(), b1.len() as i32);
        TextOutA(hdc, 206, 124, b2.as_ptr(), b2.len() as i32);
        TextOutA(hdc, 364, 124, b3.as_ptr(), b3.len() as i32);

        DeleteObject(bg);
        DeleteObject(card_blue);
        DeleteObject(card_green);
        DeleteObject(card_amber);
        ReleaseDC(hwnd, hdc);

        ExitProcess(0);
    }
}
