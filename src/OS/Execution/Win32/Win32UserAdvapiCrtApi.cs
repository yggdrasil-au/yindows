#nullable enable
using System;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements advapi32, bcrypt, user32, gdi32, shell32, shlwapi, and basic msvcrt/ucrtbase APIs
/// inside Win32SandboxEnvironment.
/// </summary>
internal static class Win32UserAdvapiCrtApi {
    private const uint WmPaint = 0x000Fu;

    public static ulong InvokeAdvapiOrBcrypt(
        Win32SandboxEnvironment env,
        string fn,
        ulong a1,
        ulong a2,
        ulong a3,
        ulong a4,
        ulong a5,
        ulong a6,
        ulong a7,
        ulong a8,
        ulong a9
    ) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "RegOpenKeyExA":
            case "RegOpenKeyExW":
            case "RegOpenKeyA":
            case "RegOpenKeyW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                ulong outPtr = fn.Contains("Ex", StringComparison.Ordinal) ? a5 : a3;
                uint err = env.Registry.OpenKey(a1, subKey, out ulong h);
                if (err == 0 && outPtr != 0) { mem.WriteU64(outPtr, h); }
                return err;
            }
            case "RegCreateKeyExA":
            case "RegCreateKeyExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                uint err = env.Registry.CreateKey(a1, subKey, out ulong h, out uint disp);
                if (err == 0) {
                    if (a8 != 0) { mem.WriteU64(a8, h); }
                    if (a9 != 0) { mem.WriteU32(a9, disp); }
                }
                return err;
            }
            case "RegSetValueExA":
            case "RegSetValueExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string name = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                uint regType = (uint)a4;
                int cbData = unchecked((int)a6);
                byte[] data = cbData > 0 && a5 != 0 ? mem.ReadBytes(a5, Math.Min(cbData, 65536)) : Array.Empty<byte>();
                return env.Registry.SetValue(a1, name, regType, data);
            }
            case "RegQueryValueExA":
            case "RegQueryValueExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string name = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                uint err = env.Registry.QueryValue(a1, name, out uint regType, out byte[] data);
                if (err != 0) { return err; }
                if (a4 != 0) { mem.WriteU32(a4, regType); }
                if (a6 != 0) {
                    uint cap = mem.ReadU32(a6);
                    mem.WriteU32(a6, (uint)data.Length);
                    if (a5 != 0) {
                        if (cap < (uint)data.Length) { return 234u; } // ERROR_MORE_DATA
                        if (data.Length > 0) { mem.WriteBytes(a5, data, 0, data.Length); }
                    }
                }
                return 0;
            }
            case "RegDeleteValueA":
            case "RegDeleteValueW":
                return env.Registry.DeleteValue(a1, fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2));
            case "RegDeleteKeyA":
            case "RegDeleteKeyW":
                return env.Registry.DeleteKey(a1, fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2));
            case "RegEnumKeyExA":
            case "RegEnumKeyExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                uint err = env.Registry.EnumKey(a1, (uint)a2, out string subName);
                if (err != 0) { return err; }
                uint cap = a4 != 0 ? mem.ReadU32(a4) : 0;
                int written = wide
                    ? mem.WriteUtf16ZBounded(a3, subName, (int)cap)
                    : mem.WriteAsciiZBounded(a3, subName, (int)cap);
                if (a4 != 0) { mem.WriteU32(a4, (uint)written); }
                return 0;
            }
            case "RegEnumValueA":
            case "RegEnumValueW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                uint err = env.Registry.EnumValue(a1, (uint)a2, out string valName, out uint regType, out byte[] data);
                if (err != 0) { return err; }
                uint nameCap = a4 != 0 ? mem.ReadU32(a4) : 0;
                int written = wide
                    ? mem.WriteUtf16ZBounded(a3, valName, (int)nameCap)
                    : mem.WriteAsciiZBounded(a3, valName, (int)nameCap);
                if (a4 != 0) { mem.WriteU32(a4, (uint)written); }
                if (a6 != 0) { mem.WriteU32(a6, regType); }
                if (a8 != 0) {
                    uint dataCap = mem.ReadU32(a8);
                    mem.WriteU32(a8, (uint)data.Length);
                    if (a7 != 0 && dataCap >= (uint)data.Length && data.Length > 0) {
                        mem.WriteBytes(a7, data, 0, data.Length);
                    }
                }
                return 0;
            }
            case "RegCloseKey":
                return env.Registry.CloseKey(a1);
            case "RegFlushKey":
                return 0;
            case "RegQueryInfoKeyA":
            case "RegQueryInfoKeyW":
                if (a4 != 0) { mem.WriteU32(a4, 0u); }
                if (a5 != 0) { mem.WriteU32(a5, 64u); }
                if (a7 != 0) { mem.WriteU32(a7, 0u); }
                if (a8 != 0) { mem.WriteU32(a8, 64u); }
                if (a9 != 0) { mem.WriteU32(a9, 256u); }
                return 0;
            case "RegGetValueA":
            case "RegGetValueW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                string valName = wide ? mem.ReadUtf16Z(a3) : mem.ReadAsciiZ(a3);
                uint openErr = env.Registry.OpenKey(a1, subKey, out ulong h);
                if (openErr != 0) { return openErr; }
                uint qErr = env.Registry.QueryValue(h, valName, out uint regType, out byte[] data);
                env.Registry.CloseKey(h);
                if (qErr != 0) { return qErr; }
                if (a5 != 0) { mem.WriteU32(a5, regType); }
                if (a7 != 0) {
                    uint cap = mem.ReadU32(a7);
                    mem.WriteU32(a7, (uint)data.Length);
                    if (a6 != 0 && cap >= (uint)data.Length && data.Length > 0) {
                        mem.WriteBytes(a6, data, 0, data.Length);
                    }
                }
                return 0;
            }
            case "OpenProcessToken":
                if (a3 != 0) { mem.WriteU64(a3, env.AllocSyncHandle()); }
                return 1;
            case "GetTokenInformation":
                if (a3 != 0 && a4 >= 4) {
                    mem.FillBytes(a3, 0, Math.Min(unchecked((int)a4), 32));
                    if (a2 == 20) { mem.WriteU32(a3, 1u); } // TokenElevation = 1
                }
                if (a5 != 0) { mem.WriteU32(a5, 4u); }
                return 1;
            case "AllocateAndInitializeSid":
                if (a9 != 0) { mem.WriteU64(a9, mem.AllocateHeap(16, true)); }
                return 1;
            case "CheckTokenMembership":
                if (a3 != 0) { mem.WriteU32(a3, 1u); } // TRUE
                return 1;
            case "FreeSid":
                return 0;

            case "GetUserNameA":
            case "GetUserNameW": {
                const string user = "SYSTEM";
                uint cap = a2 != 0 ? mem.ReadU32(a2) : 0;
                int written = fn == "GetUserNameW"
                    ? mem.WriteUtf16ZBounded(a1, user, (int)cap)
                    : mem.WriteAsciiZBounded(a1, user, (int)cap);
                if (a2 != 0) { mem.WriteU32(a2, (uint)(written + 1)); }
                return 1;
            }
            case "SystemFunction036": { // RtlGenRandom(buf, len)
                int len = Math.Clamp(unchecked((int)a2), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a1 + (ulong)i, (byte)env.NextRandomU32()); }
                return 1;
            }
            case "BCryptGenRandom": { // (hAlg, pbBuffer, cbBuffer, dwFlags)
                int len = Math.Clamp(unchecked((int)a3), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a2 + (ulong)i, (byte)env.NextRandomU32()); }
                return 0; // STATUS_SUCCESS
            }

            default:
                throw new Win32TrapException($"Unimplemented advapi32/bcrypt import '{fn}'.");
        }
    }

    public static ulong InvokeUserOrGdi(
        Win32SandboxEnvironment env,
        string fn,
        ulong a1,
        ulong a2,
        ulong a3,
        ulong a4,
        ulong a5,
        ulong a6,
        ulong a7,
        ulong a8,
        ulong a9
    ) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "MessageBoxA":
            case "MessageBoxW":
            case "MessageBoxExA":
            case "MessageBoxExW": {
                bool wide = fn.Contains("W", StringComparison.Ordinal);
                string text = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                string caption = wide ? mem.ReadUtf16Z(a3) : mem.ReadAsciiZ(a3);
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
                return unchecked((int)a1) switch {
                    0 => 1280, // SM_CXSCREEN
                    1 => 720,  // SM_CYSCREEN
                    _ => 0,
                };
            case "GetWindowRect":
            case "GetClientRect": {
                int w = 520, h = 340;
                if (env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws is not null) {
                    w = ws.Width;
                    h = ws.Height;
                }
                if (a2 != 0) {
                    mem.WriteU32(a2 + 0, 0);
                    mem.WriteU32(a2 + 4, 0);
                    mem.WriteU32(a2 + 8, (uint)w);
                    mem.WriteU32(a2 + 12, (uint)h);
                }
                return 1;
            }
            case "SetWindowTextA":
            case "SetWindowTextW": {
                string t = fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                if (env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws is not null) {
                    ws.Title = t;
                    ws.Client?.SetTitle(t);
                }
                return 1;
            }
            case "GetWindowTextA":
            case "GetWindowTextW": {
                string t = env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws is not null ? ws.Title : string.Empty;
                return (ulong)(fn.EndsWith("W", StringComparison.Ordinal)
                    ? mem.WriteUtf16ZBounded(a2, t, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, t, unchecked((int)a3)));
            }
            case "wsprintfA": {
                string fmt = mem.ReadAsciiZ(a2);
                string formatted = FormatSimplePrintf(mem, fmt, a3, a4, a5, a6);
                return (ulong)mem.WriteAsciiZBounded(a1, formatted, 1024);
            }
            case "CharUpperA":
                return (a1 & 0xFFFF_FFFF_FFFF_0000UL) == 0 ? char.ToUpperInvariant((char)a1) : a1;
            case "CharLowerA":
                return (a1 & 0xFFFF_FFFF_FFFF_0000UL) == 0 ? char.ToLowerInvariant((char)a1) : a1;
            case "GetKeyState":
            case "GetAsyncKeyState":
                return 0;
            case "GetCursorPos":
                if (a1 != 0) { mem.WriteU32(a1, 0); mem.WriteU32(a1 + 4, 0); }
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
                return a2 != 0 ? a2 : 1UL;
            case "MapVirtualKeyA":
                return a1 & 0xFFUL;
            case "GetDoubleClickTime":
                return 500u;
            case "GetDeviceCaps":
                return unchecked((int)a2) switch {
                    8 => 1280,  // HORZRES
                    10 => 720,  // VERTRES
                    12 => 32,   // BITSPIXEL
                    88 => 96,   // LOGPIXELSX
                    90 => 96,   // LOGPIXELSY
                    _ => 0,
                };
            case "CreatePen":
                return env.AllocBrush(Win32SandboxEnvironment.ColorRefToArgb((uint)a3));
            case "SelectObject":
                return a2;
            case "CreateCompatibleDC":
                return a1 != 0 ? a1 : 0x10000UL;
            case "DeleteDC":
            case "MoveToEx":
            case "LineTo":
            case "BitBlt":
                return 1;
            case "Ellipse":
            case "RoundRect": {
                if (env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws?.Client is not null) {
                    int l = unchecked((int)a2), t = unchecked((int)a3), r = unchecked((int)a4), b = unchecked((int)a5);
                    ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.Rectangle, l, t, r - l, b - t, env.BkColorArgb, env.TextColorArgb, string.Empty, 0, true));
                }
                return 1;
            }

            // --- Windowing + Retained GDI ---
            case "RegisterClassExA":
            case "RegisterClassExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                ulong wndProc = mem.ReadU64(a1 + 8);
                ulong namePtr = mem.ReadU64(a1 + 64);
                string className = namePtr != 0
                    ? (wide ? mem.ReadUtf16Z(namePtr) : mem.ReadAsciiZ(namePtr))
                    : "Win32Class";
                env.WindowClasses[className] = wndProc;
                return 1;
            }
            case "CreateWindowExA":
            case "CreateWindowExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string cls = a2 != 0 && (a2 & 0xFFFF_FFFF_FFFF_0000UL) != 0
                    ? (wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2))
                    : "Win32Class";
                string title = a3 != 0
                    ? (wide ? mem.ReadUtf16Z(a3) : mem.ReadAsciiZ(a3))
                    : "Windows Application";
                int w = unchecked((int)a7);
                int h = unchecked((int)a8);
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
                if (env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws is not null && !ws.PaintedOnce && ws.WndProc != 0 && env.Cpu is not null) {
                    ws.PaintedOnce = true;
                    env.Cpu.InvokeCallback(mem, ws.WndProc, a1, WmPaint, 0, 0, env);
                }
                return 1;
            }
            case "DestroyWindow":
                env.Windows.Remove(a1);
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
                if (fn == "BeginPaint" && a2 != 0) {
                    mem.FillBytes(a2, 0, 72);
                    mem.WriteU64(a2, a1); // hdc = hwnd
                    mem.WriteU32(a2 + 8, 1); // fErase
                    mem.WriteU32(a2 + 20, 520);
                    mem.WriteU32(a2 + 24, 340);
                }
                return a1;
            case "ReleaseDC":
            case "EndPaint":
            case "DeleteObject":
                return 1;
            case "CreateSolidBrush":
                return env.AllocBrush(Win32SandboxEnvironment.ColorRefToArgb((uint)a1));
            case "GetStockObject":
                return unchecked((int)a1) switch {
                    0 => env.AllocBrush(0xFFFFFFFFu), // WHITE_BRUSH
                    1 => env.AllocBrush(0xFFC0C0C0u), // LTGRAY_BRUSH
                    2 => env.AllocBrush(0xFF808080u), // GRAY_BRUSH
                    3 => env.AllocBrush(0xFF404040u), // DKGRAY_BRUSH
                    4 => env.AllocBrush(0xFF000000u), // BLACK_BRUSH
                    _ => env.AllocBrush(0xFF20242Cu),
                };
            case "FillRect": {
                if (!env.Windows.TryGetValue(a1, out Win32WindowState? ws) || ws?.Client is null || a2 == 0) {
                    return 0;
                }
                int l = unchecked((int)mem.ReadU32(a2 + 0));
                int t = unchecked((int)mem.ReadU32(a2 + 4));
                int r = unchecked((int)mem.ReadU32(a2 + 8));
                int b = unchecked((int)mem.ReadU32(a2 + 12));
                uint argb = env.Brushes.TryGetValue(a3, out uint c) ? c : 0xFF0078D7u;
                ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.FillRect, l, t, r - l, b - t, argb, argb, string.Empty, 0, true));
                return 1;
            }
            case "Rectangle": {
                if (!env.Windows.TryGetValue(a1, out Win32WindowState? ws) || ws?.Client is null) {
                    return 0;
                }
                int l = unchecked((int)a2), t = unchecked((int)a3), r = unchecked((int)a4), b = unchecked((int)a5);
                ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.Rectangle, l, t, r - l, b - t, env.BkColorArgb, env.TextColorArgb, string.Empty, 0, true));
                return 1;
            }
            case "SetPixel": {
                if (env.Windows.TryGetValue(a1, out Win32WindowState? ws) && ws?.Client is not null) {
                    uint argb = Win32SandboxEnvironment.ColorRefToArgb((uint)a4);
                    ws.Client.AddCommand(new Win32GdiDrawCommand(Win32GdiCommandKind.SetPixel, unchecked((int)a2), unchecked((int)a3), 1, 1, argb, argb, string.Empty, 0, true));
                }
                return a4;
            }
            case "TextOutA":
            case "TextOutW": {
                if (!env.Windows.TryGetValue(a1, out Win32WindowState? ws) || ws?.Client is null) {
                    return 0;
                }
                int count = Math.Clamp(unchecked((int)a5), 0, 512);
                string text = fn == "TextOutW"
                    ? Encoding.Unicode.GetString(mem.ReadBytes(a4, count * 2))
                    : Encoding.UTF8.GetString(mem.ReadBytes(a4, count));
                ws.Client.AddCommand(new Win32GdiDrawCommand(
                    Win32GdiCommandKind.TextOut,
                    unchecked((int)a2),
                    unchecked((int)a3),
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
                env.TextColorArgb = Win32SandboxEnvironment.ColorRefToArgb((uint)a2);
                return prev;
            }
            case "SetBkColor": {
                uint prev = env.BkColorArgb;
                env.BkColorArgb = Win32SandboxEnvironment.ColorRefToArgb((uint)a2);
                return prev;
            }
            case "SetBkMode": {
                uint prev = env.TransparentBk ? 1u : 2u;
                env.TransparentBk = (uint)a2 == 1u;
                return prev;
            }

            // --- Shell / Path helpers ---
            case "PathFileExistsA":
            case "PathFileExistsW": {
                string p = fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(p, false, out string hostPath)) { return 0; }
                return (env.FileSystem.FileExists(hostPath) || env.FileSystem.DirectoryExists(hostPath)) ? 1UL : 0UL;
            }

            default:
                throw new Win32TrapException($"Unimplemented user32/gdi32/shell32 import '{fn}'.");
        }
    }

    public static ulong InvokeCrt(
        Win32SandboxEnvironment env,
        string fn,
        ulong a1,
        ulong a2,
        ulong a3,
        ulong a4,
        ulong a5,
        ulong a6,
        ulong a7
    ) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "malloc":
                return mem.AllocateHeap(unchecked((int)a1), false);
            case "calloc":
                return mem.AllocateHeap(unchecked((int)(a1 * a2)), true);
            case "realloc":
                return mem.AllocateHeap(unchecked((int)a2), false);
            case "free":
            case "_initterm":
            case "_initterm_e":
            case "atexit":
                return 0;
            case "memcpy":
            case "memmove": {
                int len = unchecked((int)a3);
                if (len > 0) {
                    byte[] tmp = mem.ReadBytes(a2, len);
                    mem.WriteBytes(a1, tmp, 0, len);
                }
                return a1;
            }
            case "memset":
                mem.FillBytes(a1, (byte)a2, unchecked((int)a3));
                return a1;
            case "memcmp": {
                int len = unchecked((int)a3);
                byte[] x = mem.ReadBytes(a1, len);
                byte[] y = mem.ReadBytes(a2, len);
                for (int i = 0; i < len; i++) {
                    if (x[i] != y[i]) { return unchecked((ulong)(long)(x[i] - y[i])); }
                }
                return 0;
            }
            case "memchr": {
                int len = unchecked((int)a3);
                byte target = (byte)a2;
                for (int i = 0; i < len; i++) {
                    if (mem.ReadU8(a1 + (ulong)i) == target) { return a1 + (ulong)i; }
                }
                return 0;
            }
            case "strlen":
                return (ulong)mem.ReadAsciiZ(a1).Length;
            case "strnlen":
                return (ulong)Math.Min(mem.ReadAsciiZ(a1, Math.Clamp(unchecked((int)a2), 0, 4096)).Length, unchecked((int)a2));
            case "wcslen":
                return (ulong)mem.ReadUtf16Z(a1).Length;
            case "strcpy":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a2));
                return a1;
            case "strncpy": {
                string s = mem.ReadAsciiZ(a2);
                int n = unchecked((int)a3);
                byte[] bytes = Encoding.UTF8.GetBytes(s);
                int copy = Math.Min(bytes.Length, n);
                if (copy > 0) { mem.WriteBytes(a1, bytes, 0, copy); }
                if (copy < n) { mem.FillBytes(a1 + (ulong)copy, 0, n - copy); }
                return a1;
            }
            case "strcat":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a1) + mem.ReadAsciiZ(a2));
                return a1;
            case "strcmp":
                return unchecked((ulong)(long)string.CompareOrdinal(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2)));
            case "strncmp": {
                string s1 = mem.ReadAsciiZ(a1), s2 = mem.ReadAsciiZ(a2);
                int n = unchecked((int)a3);
                if (s1.Length > n) { s1 = s1.Substring(0, n); }
                if (s2.Length > n) { s2 = s2.Substring(0, n); }
                return unchecked((ulong)(long)string.CompareOrdinal(s1, s2));
            }
            case "_stricmp":
                return unchecked((ulong)(long)string.Compare(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2), StringComparison.OrdinalIgnoreCase));
            case "strchr": {
                string s = mem.ReadAsciiZ(a1);
                int idx = s.IndexOf((char)(byte)a2);
                return idx >= 0 ? a1 + (ulong)idx : 0;
            }
            case "strrchr": {
                string s = mem.ReadAsciiZ(a1);
                int idx = s.LastIndexOf((char)(byte)a2);
                return idx >= 0 ? a1 + (ulong)idx : 0;
            }
            case "strstr": {
                string hay = mem.ReadAsciiZ(a1), needle = mem.ReadAsciiZ(a2);
                int idx = hay.IndexOf(needle, StringComparison.Ordinal);
                return idx >= 0 ? a1 + (ulong)idx : 0;
            }
            case "wcscpy":
                mem.WriteUtf16Z(a1, mem.ReadUtf16Z(a2));
                return a1;
            case "wcscmp":
                return unchecked((ulong)(long)string.CompareOrdinal(mem.ReadUtf16Z(a1), mem.ReadUtf16Z(a2)));
            case "puts":
                env.AppendStdout(mem.ReadAsciiZ(a1) + "\n");
                return 1;
            case "putchar":
                env.AppendStdout(((char)(byte)a1).ToString());
                return (byte)a1;
            case "fputs": {
                string t = mem.ReadAsciiZ(a1);
                if (a2 == env.IobArrayVa + 2 * 48) { env.AppendStderr(t); } else { env.AppendStdout(t); }
                return 1;
            }
            case "printf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a1), a2, a3, a4, a5);
                env.AppendStdout(s);
                return (ulong)s.Length;
            }
            case "fprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a2), a3, a4, a5, a6);
                if (a1 == env.IobArrayVa + 2 * 48) { env.AppendStderr(s); } else { env.AppendStdout(s); }
                return (ulong)s.Length;
            }
            case "sprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a2), a3, a4, a5, a6);
                return (ulong)mem.WriteAsciiZ(a1, s);
            }
            case "snprintf":
            case "_snprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a3), a4, a5, a6, a7);
                mem.WriteAsciiZBounded(a1, s, unchecked((int)a2));
                return (ulong)s.Length;
            }
            case "atoi":
            case "atol": {
                string s = mem.ReadAsciiZ(a1).Trim();
                return long.TryParse(s, out long v) ? unchecked((ulong)v) : 0UL;
            }
            case "strtol":
            case "strtoul": {
                string s = mem.ReadAsciiZ(a1).Trim();
                if (long.TryParse(s, out long v)) { return unchecked((ulong)v); }
                return 0;
            }
            case "abs": {
                int v = unchecked((int)a1);
                return (uint)(v < 0 ? -v : v);
            }
            case "rand":
                return env.NextRandomU32() & 0x7FFFu;
            case "srand":
                env.SeedRng((uint)a1);
                return 0;
            case "time":
            case "_time64": {
                ulong sec = env.GetCurrentEpochMs() / 1000UL;
                if (a1 != 0) { mem.WriteU64(a1, sec); }
                return sec;
            }
            case "__acrt_iob_func":
                if (env.IobArrayVa == 0) {
                    env.IobArrayVa = mem.AllocateHeap(48 * 4, true);
                }
                return env.IobArrayVa + (a1 & 3UL) * 48UL;
            case "__p___argc":
                if (env.ArgcVa == 0) {
                    env.ArgcVa = mem.AllocateHeap(16, true);
                    mem.WriteU32(env.ArgcVa, 1u);
                }
                return env.ArgcVa;
            case "__p___argv":
                if (env.ArgvVa == 0) {
                    env.ArgvVa = mem.AllocateHeap(32, true);
                    ulong strPtr = mem.AllocateHeap(env.AppFileName.Length + 4, true);
                    mem.WriteAsciiZ(strPtr, env.AppFileName);
                    mem.WriteU64(env.ArgvVa, strPtr);
                }
                return env.ArgvVa;
            case "exit":
            case "_exit":
                throw new Win32ExitException(unchecked((int)a1));
            case "abort":
                throw new Win32ExitException(3);

            // --- Wave G: Sandboxed FILE* I/O, ctype, wide strings & POSIX-ish CRT ---
            case "fopen": {
                string path = mem.ReadAsciiZ(a1);
                string mode = mem.ReadAsciiZ(a2);
                bool write = mode.IndexOf('w') >= 0 || mode.IndexOf('a') >= 0 || mode.IndexOf('+') >= 0;
                uint disp = mode.IndexOf('w') >= 0 ? Win32SandboxEnvironment.CreateAlways
                    : (mode.IndexOf('a') >= 0 ? Win32SandboxEnvironment.OpenAlways : Win32SandboxEnvironment.OpenExisting);
                uint acc = Win32SandboxEnvironment.GenericRead | (write ? Win32SandboxEnvironment.GenericWrite : 0u);
                ulong h = env.OpenSandboxedFile(path, acc, disp);
                if (h == Win32SandboxEnvironment.InvalidHandleValue || !env.Handles.TryGetValue(h, out OpenWin32File? file)) {
                    return 0;
                }
                env.Handles.Remove(h);
                if (mode.IndexOf('a') >= 0 && env.FileSystem.FileExists(file.HostPath)) {
                    file.Position = (int)Math.Min(int.MaxValue, env.FileSystem.GetFileLength(file.HostPath));
                }
                ulong fp = mem.AllocateHeap(48, true);
                if (fp == 0) { return 0; }
                env.CrtFiles[fp] = file;
                return fp;
            }
            case "fclose":
                return env.CrtFiles.Remove(a1) ? 0UL : unchecked((ulong)(-1L));
            case "fwrite": {
                int sz = unchecked((int)(a2 * a3));
                if (sz <= 0) { return 0; }
                byte[] bytes = mem.ReadBytes(a1, sz);
                if (!env.CrtFiles.TryGetValue(a4, out OpenWin32File? file)) {
                    if (a4 == env.IobArrayVa + 2 * 48) { env.AppendStderr(Encoding.UTF8.GetString(bytes)); }
                    else { env.AppendStdout(Encoding.UTF8.GetString(bytes)); }
                    return a3;
                }
                ulong tmp = mem.AllocateHeap(8, true);
                env.WriteToSandboxedFile(file, bytes, tmp);
                uint written = mem.ReadU32(tmp);
                return a2 > 0 ? written / a2 : 0;
            }
            case "fread": {
                int sz = unchecked((int)(a2 * a3));
                if (sz <= 0 || !env.CrtFiles.TryGetValue(a4, out OpenWin32File? file)) { return 0; }
                ulong tmp = mem.AllocateHeap(8, true);
                env.ReadFromSandboxedFile(file, a1, sz, tmp);
                uint read = mem.ReadU32(tmp);
                if (read == 0) { file.IsEof = true; }
                return a2 > 0 ? read / a2 : 0;
            }
            case "fseek": {
                if (!env.CrtFiles.TryGetValue(a1, out OpenWin32File? file)) { return unchecked((ulong)(-1L)); }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                long next = unchecked((int)a3) switch {
                    0 => unchecked((long)a2),
                    1 => file.Position + unchecked((long)a2),
                    2 => len + unchecked((long)a2),
                    _ => -1,
                };
                if (next < 0) { return unchecked((ulong)(-1L)); }
                file.Position = (int)Math.Min(int.MaxValue, next);
                file.IsEof = false;
                return 0;
            }
            case "ftell":
                return env.CrtFiles.TryGetValue(a1, out OpenWin32File? tf) ? (ulong)tf.Position : unchecked((ulong)(-1L));
            case "fflush":
                return 0;
            case "feof":
                return env.CrtFiles.TryGetValue(a1, out OpenWin32File? ef) && ef.IsEof ? 1UL : 0UL;
            case "ferror":
                return 0;
            case "fgetc": {
                if (!env.CrtFiles.TryGetValue(a1, out OpenWin32File? gf)) { return unchecked((ulong)(-1L)); }
                ulong buf = mem.AllocateHeap(8, true);
                ulong cnt = mem.AllocateHeap(8, true);
                env.ReadFromSandboxedFile(gf, buf, 1, cnt);
                if (mem.ReadU32(cnt) == 0) { gf.IsEof = true; return unchecked((ulong)(-1L)); }
                return mem.ReadU8(buf);
            }
            case "fputc": {
                if (!env.CrtFiles.TryGetValue(a2, out OpenWin32File? pf)) {
                    env.AppendStdout(((char)(byte)a1).ToString());
                    return (byte)a1;
                }
                env.WriteToSandboxedFile(pf, new byte[] { (byte)a1 }, 0);
                return (byte)a1;
            }
            case "remove":
                return Win32Kernel32Api.Invoke(env, "DeleteFileA", a1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "rename":
                return Win32Kernel32Api.Invoke(env, "MoveFileA", a1, a2, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "isalpha": { char c = (char)(byte)a1; return ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) ? 1UL : 0UL; }
            case "isdigit": { char c = (char)(byte)a1; return (c >= '0' && c <= '9') ? 1UL : 0UL; }
            case "isalnum": { char c = (char)(byte)a1; return ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) ? 1UL : 0UL; }
            case "isspace": { char c = (char)(byte)a1; return (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\v' || c == '\f') ? 1UL : 0UL; }
            case "isupper": { char c = (char)(byte)a1; return (c >= 'A' && c <= 'Z') ? 1UL : 0UL; }
            case "islower": { char c = (char)(byte)a1; return (c >= 'a' && c <= 'z') ? 1UL : 0UL; }
            case "toupper": { char c = (char)(byte)a1; return (c >= 'a' && c <= 'z') ? (ulong)(c - 32) : (byte)a1; }
            case "tolower": { char c = (char)(byte)a1; return (c >= 'A' && c <= 'Z') ? (ulong)(c + 32) : (byte)a1; }
            case "wcsncmp": {
                string s1 = mem.ReadUtf16Z(a1), s2 = mem.ReadUtf16Z(a2);
                int n = unchecked((int)a3);
                if (s1.Length > n) { s1 = s1.Substring(0, n); }
                if (s2.Length > n) { s2 = s2.Substring(0, n); }
                return unchecked((ulong)(long)string.CompareOrdinal(s1, s2));
            }
            case "_wcsicmp":
                return unchecked((ulong)(long)string.Compare(mem.ReadUtf16Z(a1), mem.ReadUtf16Z(a2), StringComparison.OrdinalIgnoreCase));
            case "wcscat":
                mem.WriteUtf16Z(a1, mem.ReadUtf16Z(a1) + mem.ReadUtf16Z(a2));
                return a1;
            case "wcschr": {
                string s = mem.ReadUtf16Z(a1);
                int idx = s.IndexOf((char)(ushort)a2);
                return idx >= 0 ? a1 + (ulong)(idx * 2) : 0;
            }
            case "wcsrchr": {
                string s = mem.ReadUtf16Z(a1);
                int idx = s.LastIndexOf((char)(ushort)a2);
                return idx >= 0 ? a1 + (ulong)(idx * 2) : 0;
            }
            case "wcsstr": {
                string h = mem.ReadUtf16Z(a1), n = mem.ReadUtf16Z(a2);
                int idx = h.IndexOf(n, StringComparison.Ordinal);
                return idx >= 0 ? a1 + (ulong)(idx * 2) : 0;
            }
            case "_errno":
                if (env.CrtErrnoVa == 0) { env.CrtErrnoVa = mem.AllocateHeap(16, true); }
                return env.CrtErrnoVa;
            case "getenv": {
                string k = mem.ReadAsciiZ(a1);
                if (!env.Env.TryGetValue(k, out string? v) || v is null) { return 0; }
                ulong p = mem.AllocateHeap(v.Length + 4, true);
                if (p != 0) { mem.WriteAsciiZ(p, v); }
                return p;
            }
            case "_getcwd":
                mem.WriteAsciiZBounded(a1, env.CurrentDir, Math.Max(4, unchecked((int)a2)));
                return a1;
            case "_chdir":
                return Win32Kernel32Api.Invoke(env, "SetCurrentDirectoryA", a1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_mkdir":
                return Win32Kernel32Api.Invoke(env, "CreateDirectoryA", a1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_rmdir":
                return Win32Kernel32Api.Invoke(env, "RemoveDirectoryA", a1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_access":
                return Win32Kernel32Api.Invoke(env, "GetFileAttributesA", a1, 0, 0, 0, 0, 0, 0) != 0xFFFF_FFFFu ? 0UL : unchecked((ulong)(-1L));

            default:
                throw new Win32TrapException($"Unimplemented CRT import '{fn}'.");
        }
    }

    private static string FormatSimplePrintf(X64VirtualMemory mem, string fmt, ulong p1, ulong p2, ulong p3, ulong p4) {
        ulong[] args = { p1, p2, p3, p4 };
        int ai = 0;
        StringBuilder sb = new();
        for (int i = 0; i < fmt.Length; i++) {
            if (fmt[i] != '%' || i + 1 >= fmt.Length) {
                sb.Append(fmt[i]);
                continue;
            }
            i++;
            if (fmt[i] == '%') { sb.Append('%'); continue; }
            bool isLong = false;
            if (fmt[i] == 'l') {
                isLong = true;
                i++;
                if (i < fmt.Length && fmt[i] == 'l') { i++; }
            }
            if (i >= fmt.Length) { break; }
            char spec = fmt[i];
            ulong arg = ai < args.Length ? args[ai++] : 0UL;
            switch (spec) {
                case 'd':
                case 'i':
                    sb.Append(isLong ? unchecked((long)arg).ToString() : unchecked((int)arg).ToString());
                    break;
                case 'u':
                    sb.Append(isLong ? arg.ToString() : ((uint)arg).ToString());
                    break;
                case 'x':
                    sb.Append(isLong ? arg.ToString("x") : ((uint)arg).ToString("x"));
                    break;
                case 'X':
                    sb.Append(isLong ? arg.ToString("X") : ((uint)arg).ToString("X"));
                    break;
                case 'p':
                    sb.Append("0x").Append(arg.ToString("X16"));
                    break;
                case 's':
                    sb.Append(arg != 0 ? mem.ReadAsciiZ(arg) : "(null)");
                    break;
                case 'c':
                    sb.Append((char)(byte)arg);
                    break;
                default:
                    sb.Append('%').Append(spec);
                    break;
            }
        }
        return sb.ToString();
    }
}
