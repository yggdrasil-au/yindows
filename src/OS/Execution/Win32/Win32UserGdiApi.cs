#nullable enable
using System;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements user32.dll and gdi32.dll windowing, dialog, and retained-mode GDI APIs
/// inside Win32SandboxEnvironment.
/// </summary>
internal static class Win32UserGdiApi {
    private const uint WmPaint = 0x000Fu;

    internal static ulong Invoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "MessageBoxA":
            case "MessageBoxW":
            case "MessageBoxExA":
            case "MessageBoxExW": {
                bool wide = fn.Contains("W", StringComparison.Ordinal);
                string text = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                string caption = wide ? mem.ReadUtf16Z(a.A3) : mem.ReadAsciiZ(a.A3);
                if (env.AllowGui && env.WindowManager is not null) {
                    Win32DialogWindowClient dialog = new(
                        caption,
                        text,
                        env.SandboxRoot,
                        (state, code, msg) => env.NotifyGuiClosed(state, code, msg)
                    );
                    Win32DialogAppDescriptor desc = new(env.Pid, caption, dialog);
                    env.OpenedWindowId = env.WindowManager.OpenApp(desc);
                    return 1; // IDOK
                }
                env.AppendStdout($"[{caption}] {text}\n");
                return 1;
            }
            case "GetSystemMetrics":
                return unchecked((int)a.A1) switch {
                    0 => 1280, // SM_CXSCREEN
                    1 => 720,  // SM_CYSCREEN
                    _ => 0,
                };
            case "GetWindowRect":
            case "GetClientRect": {
                int w = 520, h = 340;
                if (env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws is not null) {
                    w = ws.Width;
                    h = ws.Height;
                }
                if (a.A2 != 0) {
                    mem.WriteU32(a.A2 + 0, 0);
                    mem.WriteU32(a.A2 + 4, 0);
                    mem.WriteU32(a.A2 + 8, (uint)w);
                    mem.WriteU32(a.A2 + 12, (uint)h);
                }
                return 1;
            }
            case "SetWindowTextA":
            case "SetWindowTextW": {
                string t = fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                if (env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws is not null) {
                    ws.Title = t;
                    ws.Client?.SetTitle(t);
                }
                return 1;
            }
            case "GetWindowTextA":
            case "GetWindowTextW": {
                string t = env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws is not null ? ws.Title : string.Empty;
                return (ulong)(fn.EndsWith("W", StringComparison.Ordinal)
                    ? mem.WriteUtf16ZBounded(a.A2, t, unchecked((int)a.A3))
                    : mem.WriteAsciiZBounded(a.A2, t, unchecked((int)a.A3)));
            }
            case "wsprintfA": {
                string fmt = mem.ReadAsciiZ(a.A2);
                string formatted = Win32CrtApi.FormatSimplePrintf(mem, fmt, a.A3, a.A4, a.A5, a.A6);
                return (ulong)mem.WriteAsciiZBounded(a.A1, formatted, 1024);
            }
            case "CharUpperA":
                return (a.A1 & 0xFFFF_FFFF_FFFF_0000UL) == 0 ? char.ToUpperInvariant((char)a.A1) : a.A1;
            case "CharLowerA":
                return (a.A1 & 0xFFFF_FFFF_FFFF_0000UL) == 0 ? char.ToLowerInvariant((char)a.A1) : a.A1;
            case "GetKeyState":
            case "GetAsyncKeyState":
                return 0;
            case "GetCursorPos":
                if (a.A1 != 0) { mem.WriteU32(a.A1, 0); mem.WriteU32(a.A1 + 4, 0); }
                return 1;
            case "GetDesktopWindow":
                return 0x10000UL;
            case "GetForegroundWindow":
                return 0x10_0000UL;
            case "SetForegroundWindow":
            case "BringWindowToTop":
            case "IsWindow":
            case "IsWindowVisible":
            case "InvalidateRect":
            case "ValidateRect":
            case "KillTimer":
            case "ScreenToClient":
            case "ClientToScreen":
            case "MessageBeep":
                return 1;
            case "IsIconic":
            case "IsZoomed":
                return 0;
            case "GetWindowLongPtrA":
            case "GetWindowLongPtrW":
            case "SetWindowLongPtrA":
            case "SetWindowLongPtrW":
                return 0;
            case "LoadCursorA":
            case "LoadCursorW":
            case "LoadIconA":
            case "LoadIconW":
                return 0x5000UL;
            case "SetTimer":
                return a.A2 != 0 ? a.A2 : 1UL;
            case "MapVirtualKeyA":
                return a.A1 & 0xFFUL;
            case "GetDoubleClickTime":
                return 500u;
            case "GetDeviceCaps":
                return unchecked((int)a.A2) switch {
                    8 => 1280,  // HORZRES
                    10 => 720,  // VERTRES
                    12 => 32,   // BITSPIXEL
                    88 => 96,   // LOGPIXELSX
                    90 => 96,   // LOGPIXELSY
                    _ => 0,
                };
            case "CreatePen":
                return env.AllocBrush(Win32SandboxEnvironment.ColorRefToArgb((uint)a.A3));
            case "SelectObject":
                return a.A2;
            case "CreateCompatibleDC":
                return a.A1 != 0 ? a.A1 : 0x10000UL;
            case "DeleteDC":
            case "MoveToEx":
            case "LineTo":
            case "BitBlt":
                return 1;
            case "Ellipse":
            case "RoundRect": {
                if (env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws?.Client is not null) {
                    int l = unchecked((int)a.A2), t = unchecked((int)a.A3), r = unchecked((int)a.A4), b = unchecked((int)a.A5);
                    ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.Rectangle, l, t, r - l, b - t, env.BkColorArgb, env.TextColorArgb, string.Empty, 0, true));
                }
                return 1;
            }

            // --- Windowing + Retained GDI ---
            case "RegisterClassExA":
            case "RegisterClassExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                ulong wndProc = mem.ReadU64(a.A1 + 8);
                ulong namePtr = mem.ReadU64(a.A1 + 64);
                string className = namePtr != 0
                    ? (wide ? mem.ReadUtf16Z(namePtr) : mem.ReadAsciiZ(namePtr))
                    : "Win32Class";
                env.WindowClasses[className] = wndProc;
                return 1;
            }
            case "CreateWindowExA":
            case "CreateWindowExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string cls = a.A2 != 0 && (a.A2 & 0xFFFF_FFFF_FFFF_0000UL) != 0
                    ? (wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2))
                    : "Win32Class";
                string title = a.A3 != 0
                    ? (wide ? mem.ReadUtf16Z(a.A3) : mem.ReadAsciiZ(a.A3))
                    : "Windows Application";
                int w = unchecked((int)a.A7);
                int h = unchecked((int)a.A8);
                if (w <= 0 || w > 1280) { w = 520; }
                if (h <= 0 || h > 800) { h = 340; }

                env.WindowClasses.TryGetValue(cls, out ulong wndProc);
                Win32AppWindowClient? client = null;
                if (env.AllowGui && env.WindowManager is not null) {
                    client = new Win32AppWindowClient(title, env.SandboxRoot, (state, code, msg) => env.NotifyGuiClosed(state, code, msg));
                    Win32AppDescriptor desc = new(env.Pid, title, w, h, client);
                    env.OpenedWindowId = env.WindowManager.OpenApp(desc);
                }

                ulong hwnd = env.AllocHwnd();
                env.Windows[hwnd] = new Win32WindowState(hwnd, title, w, h, wndProc, client);
                return hwnd;
            }
            case "ShowWindow":
            case "UpdateWindow": {
                if (env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws is not null && !ws.PaintedOnce && ws.WndProc != 0 && env.CallbackInvoker is not null) {
                    ws.PaintedOnce = true;
                    env.CallbackInvoker.InvokeCallback(ws.WndProc, a.A1, WmPaint, 0, 0);
                }
                return 1;
            }
            case "DestroyWindow":
                env.Windows.Remove(a.A1);
                return 1;
            case "DefWindowProcA":
            case "DefWindowProcW":
                return 0;
            case "GetMessageA":
            case "PeekMessageA":
                return 0; // Terminate loop cleanly after initial paint.
            case "TranslateMessage":
            case "DispatchMessageA":
            case "PostQuitMessage":
                return 0;
            case "GetDC":
            case "BeginPaint":
                if (fn == "BeginPaint" && a.A2 != 0) {
                    mem.FillBytes(a.A2, 0, 72);
                    mem.WriteU64(a.A2, a.A1); // hdc = hwnd
                    mem.WriteU32(a.A2 + 8, 1); // fErase
                    mem.WriteU32(a.A2 + 20, 520);
                    mem.WriteU32(a.A2 + 24, 340);
                }
                return a.A1;
            case "ReleaseDC":
            case "EndPaint":
            case "DeleteObject":
                return 1;
            case "CreateSolidBrush":
                return env.AllocBrush(Win32SandboxEnvironment.ColorRefToArgb((uint)a.A1));
            case "GetStockObject":
                return unchecked((int)a.A1) switch {
                    0 => env.AllocBrush(0xFFFFFFFFu), // WHITE_BRUSH
                    1 => env.AllocBrush(0xFFC0C0C0u), // LTGRAY_BRUSH
                    2 => env.AllocBrush(0xFF808080u), // GRAY_BRUSH
                    3 => env.AllocBrush(0xFF404040u), // DKGRAY_BRUSH
                    4 => env.AllocBrush(0xFF000000u), // BLACK_BRUSH
                    _ => env.AllocBrush(0xFF20242Cu),
                };
            case "FillRect": {
                if (!env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) || ws?.Client is null || a.A2 == 0) {
                    return 0;
                }
                int l = unchecked((int)mem.ReadU32(a.A2 + 0));
                int t = unchecked((int)mem.ReadU32(a.A2 + 4));
                int r = unchecked((int)mem.ReadU32(a.A2 + 8));
                int b = unchecked((int)mem.ReadU32(a.A2 + 12));
                uint argb = env.Brushes.TryGetValue(a.A3, out uint c) ? c : 0xFF0078D7u;
                ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.FillRect, l, t, r - l, b - t, argb, argb, string.Empty, 0, true));
                return 1;
            }
            case "Rectangle": {
                if (!env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) || ws?.Client is null) {
                    return 0;
                }
                int l = unchecked((int)a.A2), t = unchecked((int)a.A3), r = unchecked((int)a.A4), b = unchecked((int)a.A5);
                ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.Rectangle, l, t, r - l, b - t, env.BkColorArgb, env.TextColorArgb, string.Empty, 0, true));
                return 1;
            }
            case "SetPixel": {
                if (env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) && ws?.Client is not null) {
                    uint argb = Win32SandboxEnvironment.ColorRefToArgb((uint)a.A4);
                    ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.SetPixel, unchecked((int)a.A2), unchecked((int)a.A3), 1, 1, argb, argb, string.Empty, 0, true));
                }
                return a.A4;
            }
            case "TextOutA":
            case "TextOutW": {
                if (!env.Windows.TryGetValue(a.A1, out Win32WindowState? ws) || ws?.Client is null) {
                    return 0;
                }
                int count = Math.Clamp(unchecked((int)a.A5), 0, 512);
                string text = fn == "TextOutW"
                    ? Encoding.Unicode.GetString(mem.ReadBytes(a.A4, count * 2))
                    : Encoding.UTF8.GetString(mem.ReadBytes(a.A4, count));
                ws.Client.AddCommand(new Win32GdiDrawCommand(
                    Win32GdiCommandKind.TextOut,
                    unchecked((int)a.A2),
                    unchecked((int)a.A3),
                    0,
                    0,
                    env.TextColorArgb,
                    env.TextColorArgb,
                    text,
                    env.BkColorArgb,
                    env.TransparentBk
                ));
                return 1;
            }
            case "SetTextColor": {
                uint prev = env.TextColorArgb;
                env.TextColorArgb = Win32SandboxEnvironment.ColorRefToArgb((uint)a.A2);
                return prev;
            }
            case "SetBkColor": {
                uint prev = env.BkColorArgb;
                env.BkColorArgb = Win32SandboxEnvironment.ColorRefToArgb((uint)a.A2);
                return prev;
            }
            case "SetBkMode": {
                uint prev = env.TransparentBk ? 1u : 2u;
                env.TransparentBk = (uint)a.A2 == 1u;
                return prev;
            }

            default:
                throw new Win32TrapException($"Unimplemented user32/gdi32 import '{fn}'.");
        }
    }
}
