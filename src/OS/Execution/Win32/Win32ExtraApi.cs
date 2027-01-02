#nullable enable
using System;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements broad simple helper APIs across shlwapi, shell32, winmm, ole32,
/// version, psapi, and offline ws2_32 stubs inside Win32SandboxEnvironment.
/// </summary>
internal static class Win32ExtraApi {
    private const uint InvalidSocket = 0xFFFF_FFFFu;
    private const uint WsaEAfNoSupport = 10047u;

    internal static ulong InvokeShlwapi(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2, ulong a3, ulong a4) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "PathFileExistsA":
            case "PathFileExistsW": {
                string p = fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(p, false, out string hostPath)) { return 0; }
                return (env.FileSystem.FileExists(hostPath) || env.FileSystem.DirectoryExists(hostPath)) ? 1UL : 0UL;
            }
            case "PathIsDirectoryA":
            case "PathIsDirectoryW": {
                string p = fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(p, false, out string hostPath)) { return 0; }
                return env.FileSystem.DirectoryExists(hostPath) ? 1UL : 0UL;
            }
            case "PathFindFileNameA": {
                string p = mem.ReadAsciiZ(a1);
                int idx = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                return idx >= 0 && idx + 1 < p.Length ? a1 + (ulong)(idx + 1) : a1;
            }
            case "PathFindFileNameW": {
                string p = mem.ReadUtf16Z(a1);
                int idx = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                return idx >= 0 && idx + 1 < p.Length ? a1 + (ulong)((idx + 1) * 2) : a1;
            }
            case "PathFindExtensionA": {
                string p = mem.ReadAsciiZ(a1);
                int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                int dot = p.LastIndexOf('.');
                return dot > slash ? a1 + (ulong)dot : a1 + (ulong)p.Length;
            }
            case "PathFindExtensionW": {
                string p = mem.ReadUtf16Z(a1);
                int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                int dot = p.LastIndexOf('.');
                return dot > slash ? a1 + (ulong)(dot * 2) : a1 + (ulong)(p.Length * 2);
            }
            case "PathRemoveFileSpecA": {
                string p = mem.ReadAsciiZ(a1);
                int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                if (slash >= 0) {
                    int cut = slash == 2 && p.Length >= 3 && p[1] == ':' ? 3 : slash;
                    mem.WriteU8(a1 + (ulong)cut, 0);
                    return 1;
                }
                return 0;
            }
            case "PathCombineA": {
                string dir = mem.ReadAsciiZ(a2).TrimEnd('\\', '/');
                string more = mem.ReadAsciiZ(a3).TrimStart('\\', '/');
                string combined = more.Length == 0 ? dir : (dir.Length == 0 ? more : $"{dir}\\{more}");
                mem.WriteAsciiZBounded(a1, combined, 260);
                return a1;
            }
            case "PathCombineW": {
                string dir = mem.ReadUtf16Z(a2).TrimEnd('\\', '/');
                string more = mem.ReadUtf16Z(a3).TrimStart('\\', '/');
                string combined = more.Length == 0 ? dir : (dir.Length == 0 ? more : $"{dir}\\{more}");
                mem.WriteUtf16ZBounded(a1, combined, 260);
                return a1;
            }
            case "PathAppendA": {
                string cur = mem.ReadAsciiZ(a1).TrimEnd('\\', '/');
                string more = mem.ReadAsciiZ(a2).TrimStart('\\', '/');
                string combined = cur.Length == 0 ? more : $"{cur}\\{more}";
                mem.WriteAsciiZBounded(a1, combined, 260);
                return 1;
            }
            case "StrStrIA": {
                string hay = mem.ReadAsciiZ(a1);
                string needle = mem.ReadAsciiZ(a2);
                int idx = hay.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? a1 + (ulong)idx : 0;
            }
            case "StrCmpIA":
                return unchecked((ulong)(long)string.Compare(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2), StringComparison.OrdinalIgnoreCase));
            case "StrCmpNIA": {
                string s1 = mem.ReadAsciiZ(a1), s2 = mem.ReadAsciiZ(a2);
                int n = unchecked((int)a3);
                if (s1.Length > n) { s1 = s1.Substring(0, n); }
                if (s2.Length > n) { s2 = s2.Substring(0, n); }
                return unchecked((ulong)(long)string.Compare(s1, s2, StringComparison.OrdinalIgnoreCase));
            }
            case "StrToIntA": {
                string s = mem.ReadAsciiZ(a1).Trim();
                return int.TryParse(s, out int v) ? unchecked((ulong)(long)v) : 0UL;
            }
            default:
                throw new Win32TrapException($"Unimplemented shlwapi import '{fn}'.");
        }
    }

    internal static ulong InvokeShell32(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "SHGetFolderPathA":
            case "SHGetFolderPathW": {
                int csidl = unchecked((int)(a2 & 0xFFUL));
                string? folder = csidl switch {
                    0x0005 => @"C:\Users\SYSTEM\Documents", // CSIDL_PERSONAL
                    0x0010 => @"C:\Users\SYSTEM\Desktop",   // CSIDL_DESKTOPDIRECTORY
                    0x001A => @"C:\Users\SYSTEM\AppData\Roaming", // CSIDL_APPDATA
                    0x001C => @"C:\Users\SYSTEM\AppData\Local",   // CSIDL_LOCAL_APPDATA
                    0x0024 => @"C:\Windows",                // CSIDL_WINDOWS
                    0x0025 => @"C:\Windows\System32",       // CSIDL_SYSTEM
                    0x0026 => @"C:\Program Files",          // CSIDL_PROGRAM_FILES
                    0x0028 => @"C:\Users\SYSTEM",           // CSIDL_PROFILE
                    0x0029 => @"C:\Windows\SysWOW64",       // CSIDL_SYSTEMX86
                    0x003E => @"C:\Users",                  // CSIDL_PROFILES
                    _ => null,
                };
                if (folder is null || a5 == 0) {
                    return 0x8007_0057u; // E_INVALIDARG
                }
                if (fn.EndsWith("W", StringComparison.Ordinal)) {
                    mem.WriteUtf16ZBounded(a5, folder, 260);
                } else {
                    mem.WriteAsciiZBounded(a5, folder, 260);
                }
                return 0; // S_OK
            }
            case "IsUserAnAdmin":
                return 1; // SYSTEM sandbox runs elevated within its isolated prefix.
            default:
                throw new Win32TrapException($"Unimplemented shell32 import '{fn}'.");
        }
    }

    internal static ulong InvokeWinmm(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2) {
        return fn switch {
            "timeGetTime" => (uint)Math.Max(1UL, env.GetCurrentEpochMs() - env.StartTickMs + 1000UL),
            "timeBeginPeriod" => 0,
            "timeEndPeriod" => 0,
            "PlaySoundA" => 0,
            "Beep" => 1,
            _ => throw new Win32TrapException($"Unimplemented winmm import '{fn}'."),
        };
    }

    internal static ulong InvokeOle32(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2) {
        return fn switch {
            "CoInitialize" => 0,
            "CoInitializeEx" => 0,
            "CoUninitialize" => 0,
            "CoTaskMemAlloc" => env.Memory.AllocateHeap(unchecked((int)a1), true),
            "CoTaskMemFree" => 0,
            _ => throw new Win32TrapException($"Unimplemented ole32 import '{fn}'."),
        };
    }

    internal static ulong InvokeVersion(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2, ulong a3, ulong a4) {
        return fn switch {
            "GetFileVersionInfoSizeA" => 0,
            "GetFileVersionInfoSizeW" => 0,
            "GetFileVersionInfoA" => 0,
            "GetFileVersionInfoW" => 0,
            "VerQueryValueA" => 0,
            "VerQueryValueW" => 0,
            _ => throw new Win32TrapException($"Unimplemented version import '{fn}'."),
        };
    }

    internal static ulong InvokePsapi(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2, ulong a3) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "GetProcessMemoryInfo":
                if (a2 != 0 && a3 >= 72) {
                    mem.FillBytes(a2, 0, 72);
                    mem.WriteU32(a2 + 0, 72u);
                    ulong bytes = (ulong)mem.TotalAllocatedBytes;
                    mem.WriteU64(a2 + 12, bytes);
                    mem.WriteU64(a2 + 20, bytes);
                }
                return 1;
            default:
                throw new Win32TrapException($"Unimplemented psapi import '{fn}'.");
        }
    }

    internal static ulong InvokeWs2_32(Win32SandboxEnvironment env, string fn, ulong a1, ulong a2, ulong a3) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "WSAStartup":
                if (a2 != 0) {
                    mem.FillBytes(a2, 0, 32);
                    mem.WriteU16(a2 + 0, (ushort)a1);
                    mem.WriteU16(a2 + 2, 0x0202);
                    mem.WriteAsciiZBounded(a2 + 4, "WinSock 2.0 (Offline Sandbox)", 256);
                }
                return 0;
            case "WSACleanup":
                return 0;
            case "WSAGetLastError":
                return env.LastError;
            case "gethostname":
                mem.WriteAsciiZBounded(a1, "YGGDRASIL", unchecked((int)a2));
                return 0;
            case "htons":
            case "ntohs": {
                ushort v = (ushort)a1;
                return (ushort)((v >> 8) | (v << 8));
            }
            case "htonl":
            case "ntohl": {
                uint v = (uint)a1;
                return ((v & 0x0000_00FFu) << 24)
                    | ((v & 0x0000_FF00u) << 8)
                    | ((v & 0x00FF_0000u) >> 8)
                    | ((v & 0xFF00_0000u) >> 24);
            }
            case "inet_addr": {
                string ip = mem.ReadAsciiZ(a1);
                string[] parts = ip.Split('.');
                if (parts.Length != 4) { return 0xFFFF_FFFFu; }
                uint res = 0;
                for (int i = 0; i < 4; i++) {
                    if (!byte.TryParse(parts[i], out byte b)) { return 0xFFFF_FFFFu; }
                    res |= (uint)b << (i * 8);
                }
                return res;
            }
            case "socket":
                env.LastError = WsaEAfNoSupport;
                return InvalidSocket;
            default:
                throw new Win32TrapException($"Unimplemented ws2_32 import '{fn}'.");
        }
    }

    internal static ulong InvokeUxTheme(string fn) {
        return fn switch {
            "IsThemeActive" => 0,
            "IsAppThemed" => 0,
            "SetWindowTheme" => 0,
            _ => 0,
        };
    }

    internal static ulong InvokeIpHlpApi(string fn) {
        return fn switch {
            "GetAdaptersInfo" => 232u, // ERROR_NO_DATA
            "GetAdaptersAddresses" => 232u,
            _ => 50u, // ERROR_NOT_SUPPORTED
        };
    }
}
