#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements kernel32 process, module, environment, locale, version, and scheduling APIs.
/// </summary>
internal static class Win32Kernel32ProcessApi {
    internal static bool TryInvoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a, out ulong result) {
        X64VirtualMemory mem = env.Memory;
        ulong a1 = a.A1;
        ulong a2 = a.A2;
        ulong a3 = a.A3;
        result = 0;

        switch (fn) {
            case "ExitProcess":
            case "TerminateProcess":
                throw new Win32ExitException(unchecked((int)a1));
            case "GetCurrentProcess":
                result = Win32SandboxEnvironment.PseudoCurrentProcess;
                return true;
            case "GetCurrentProcessId":
                result = (uint)env.Pid;
                return true;
            case "GetCurrentThread":
                result = Win32SandboxEnvironment.PseudoCurrentThread;
                return true;
            case "GetCurrentThreadId":
                result = (uint)(env.Pid + 1);
                return true;
            case "GetCommandLineA":
                if (env.CommandLineVaA == 0) {
                    env.CommandLineVaA = mem.AllocateHeap(env.CommandLine.Length + 8, true);
                    if (env.CommandLineVaA != 0) { mem.WriteAsciiZ(env.CommandLineVaA, env.CommandLine); }
                }
                result = env.CommandLineVaA;
                return true;
            case "GetCommandLineW":
                if (env.CommandLineVaW == 0) {
                    env.CommandLineVaW = mem.AllocateHeap((env.CommandLine.Length + 4) * 2, true);
                    if (env.CommandLineVaW != 0) { mem.WriteUtf16Z(env.CommandLineVaW, env.CommandLine); }
                }
                result = env.CommandLineVaW;
                return true;
            case "GetEnvironmentVariableA":
            case "GetEnvironmentVariableW": {
                bool wide = fn == "GetEnvironmentVariableW";
                string key = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.Env.TryGetValue(key, out string? val) || val is null) {
                    env.LastError = 203; // ERROR_ENVVAR_NOT_FOUND
                    result = 0;
                    return true;
                }
                if (a3 == 0) {
                    result = (ulong)(val.Length + 1);
                    return true;
                }
                result = (ulong)(wide
                    ? mem.WriteUtf16ZBounded(a2, val, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, val, unchecked((int)a3)));
                return true;
            }
            case "SetEnvironmentVariableA":
            case "SetEnvironmentVariableW": {
                bool wide = fn == "SetEnvironmentVariableW";
                string key = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (a2 == 0) {
                    env.Env.Remove(key);
                } else {
                    env.Env[key] = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                }
                result = 1;
                return true;
            }
            case "ExpandEnvironmentStringsA":
            case "ExpandEnvironmentStringsW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string src = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                string expanded = ExpandEnvVars(env, src);
                if (a3 == 0) {
                    result = (ulong)(expanded.Length + 1);
                    return true;
                }
                int written = wide
                    ? mem.WriteUtf16ZBounded(a2, expanded, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, expanded, unchecked((int)a3));
                result = (ulong)(written + 1);
                return true;
            }
            case "GetEnvironmentStrings":
                result = AllocateEnvBlock(env, mem, wide: false);
                return true;
            case "GetEnvironmentStringsW":
                result = AllocateEnvBlock(env, mem, wide: true);
                return true;
            case "FreeEnvironmentStringsA":
            case "FreeEnvironmentStringsW":
            case "FreeLibrary":
            case "SetPriorityClass":
            case "SetThreadPriority":
            case "SwitchToThread":
            case "RemoveVectoredExceptionHandler":
            case "VerifyVersionInfoW":
                result = 1;
                return true;
            case "GetModuleHandleA":
            case "GetModuleHandleW": {
                if (a1 == 0) {
                    result = mem.ImageBase;
                    return true;
                }
                string mod = fn == "GetModuleHandleW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                result = env.AllocModuleHandle(mod);
                return true;
            }
            case "GetModuleHandleExA":
            case "GetModuleHandleExW": {
                ulong modBase = a2 == 0
                    ? mem.ImageBase
                    : env.AllocModuleHandle(fn == "GetModuleHandleExW" ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2));
                if (a3 != 0) { mem.WriteU64(a3, modBase); }
                result = 1;
                return true;
            }
            case "LoadLibraryA":
            case "LoadLibraryW":
            case "LoadLibraryExA":
            case "LoadLibraryExW": {
                bool wide = fn.StartsWith("LoadLibraryW", StringComparison.Ordinal) || fn.StartsWith("LoadLibraryExW", StringComparison.Ordinal);
                string mod = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                result = env.AllocModuleHandle(mod);
                return true;
            }
            case "GetProcAddress": {
                if (env.Image is null || a2 == 0) {
                    env.LastError = 127;
                    result = 0;
                    return true;
                }
                if (!env.LoadedModules.TryGetValue(a1, out string? modName)) {
                    modName = "kernel32.dll";
                }
                string procName = (a2 & 0xFFFF_FFFF_FFFF_0000UL) == 0
                    ? $"Ordinal#{a2}"
                    : mem.ReadAsciiZ(a2);
                ulong thunk = env.Image.RegisterDynamicThunk(modName, procName);
                if (thunk == 0) {
                    env.LastError = 127;
                }
                result = thunk;
                return true;
            }
            case "GetModuleFileNameA":
            case "GetModuleFileNameW": {
                string full = $@"C:\Yindows\Samples\Win\{env.AppFileName}";
                result = (ulong)(fn == "GetModuleFileNameW"
                    ? mem.WriteUtf16ZBounded(a2, full, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, full, unchecked((int)a3)));
                return true;
            }
            case "GetStartupInfoA":
            case "GetStartupInfoW":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 104);
                    mem.WriteU32(a1, 104);
                }
                result = 0;
                return true;
            case "GetVersion":
                result = 0x4A65_000Au; // Win10 build 19045, v10.0
                return true;
            case "GetVersionExA":
            case "GetVersionExW":
                if (a1 != 0) {
                    mem.WriteU32(a1 + 4, 10u);
                    mem.WriteU32(a1 + 8, 0u);
                    mem.WriteU32(a1 + 12, 19045u);
                    mem.WriteU32(a1 + 16, 2u); // VER_PLATFORM_WIN32_NT
                }
                result = 1;
                return true;
            case "VerSetConditionMask":
                result = a1;
                return true;
            case "GetSystemInfo":
            case "GetNativeSystemInfo":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 48);
                    mem.WriteU16(a1 + 0, 9); // PROCESSOR_ARCHITECTURE_AMD64
                    mem.WriteU32(a1 + 4, 4096); // dwPageSize
                    mem.WriteU64(a1 + 8, 0x1_0000UL);
                    mem.WriteU64(a1 + 16, 0x7FFF_FFFF_0000UL);
                    mem.WriteU64(a1 + 24, 1UL); // ActiveProcessorMask
                    mem.WriteU32(a1 + 32, 1u); // NumberOfProcessors
                    mem.WriteU32(a1 + 36, 8664u); // AMD64
                    mem.WriteU32(a1 + 40, 65536u); // AllocationGranularity
                }
                result = 0;
                return true;
            case "GlobalMemoryStatusEx":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 64);
                    mem.WriteU32(a1 + 0, 64u);
                    mem.WriteU32(a1 + 4, 42u);
                    mem.WriteU64(a1 + 8, 512UL * 1024 * 1024);  // ullTotalPhys
                    mem.WriteU64(a1 + 16, 296UL * 1024 * 1024); // ullAvailPhys
                    mem.WriteU64(a1 + 24, 512UL * 1024 * 1024); // ullTotalPageFile
                    mem.WriteU64(a1 + 32, 296UL * 1024 * 1024); // ullAvailPageFile
                    mem.WriteU64(a1 + 40, 0x7FFF_FFFF_0000UL);  // ullTotalVirtual
                    mem.WriteU64(a1 + 48, 0x7FFE_FFFF_0000UL);  // ullAvailVirtual
                }
                result = 1;
                return true;
            case "GetComputerNameA":
            case "GetComputerNameW": {
                const string comp = "YGGDRASIL";
                uint cap = a2 != 0 ? mem.ReadU32(a2) : 0;
                int written = fn == "GetComputerNameW"
                    ? mem.WriteUtf16ZBounded(a1, comp, (int)cap)
                    : mem.WriteAsciiZBounded(a1, comp, (int)cap);
                if (a2 != 0) { mem.WriteU32(a2, (uint)written); }
                result = 1;
                return true;
            }
            case "IsDebuggerPresent":
            case "SetUnhandledExceptionFilter":
                result = 0;
                return true;
            case "IsProcessorFeaturePresent":
                result = (a1 == 6 || a1 == 10 || a1 == 12) ? 1UL : 0UL; // SSE/SSE2/CMPXCHG8B
                return true;
            case "OutputDebugStringA":
                env.AppendStderr(mem.ReadAsciiZ(a1));
                result = 0;
                return true;
            case "OutputDebugStringW":
                env.AppendStderr(mem.ReadUtf16Z(a1));
                result = 0;
                return true;
            case "GetLastError":
                result = env.LastError;
                return true;
            case "SetLastError":
                env.LastError = (uint)a1;
                result = 0;
                return true;
            case "GetExitCodeProcess":
                if (a2 != 0) { mem.WriteU32(a2, 259u); } // STILL_ACTIVE
                result = 1;
                return true;
            case "GetProcessHandleCount":
                if (a2 != 0) { mem.WriteU32(a2, (uint)(env.Handles.Count + 3)); }
                result = 1;
                return true;
            case "GetPriorityClass":
                result = 0x20u; // NORMAL_PRIORITY_CLASS
                return true;
            case "GetThreadPriority":
                result = 0;
                return true;
            case "GetUserDefaultLCID":
            case "GetSystemDefaultLCID":
                result = 0x0409u; // en-US
                return true;
            case "GetLocaleInfoA":
                result = (ulong)mem.WriteAsciiZBounded(a3, "en-US", Math.Max(8, unchecked((int)a.A4)));
                return true;
            case "GetLocaleInfoW":
                result = (ulong)mem.WriteUtf16ZBounded(a3, "en-US", Math.Max(8, unchecked((int)a.A4)));
                return true;
            case "GetThreadLocale":
                result = env.ThreadLocale;
                return true;
            case "SetThreadLocale":
                env.ThreadLocale = (uint)a1;
                result = 1;
                return true;
            case "AddVectoredExceptionHandler":
                result = 0x1000UL;
                return true;
            default:
                return false;
        }
    }

    private static string ExpandEnvVars(Win32SandboxEnvironment env, string src) {
        StringBuilder sb = new();
        int idx = 0;
        while (idx < src.Length) {
            if (src[idx] == '%') {
                int end = src.IndexOf('%', idx + 1);
                if (end > idx + 1) {
                    string key = src.Substring(idx + 1, end - idx - 1);
                    if (env.Env.TryGetValue(key, out string? v) && v is not null) {
                        sb.Append(v);
                        idx = end + 1;
                        continue;
                    }
                }
            }
            sb.Append(src[idx++]);
        }
        return sb.ToString();
    }

    private static ulong AllocateEnvBlock(Win32SandboxEnvironment env, X64VirtualMemory mem, bool wide) {
        StringBuilder sb = new();
        foreach (KeyValuePair<string, string> kv in env.Env) {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');
        byte[] bytes = wide ? Encoding.Unicode.GetBytes(sb.ToString()) : Encoding.UTF8.GetBytes(sb.ToString());
        ulong ptr = mem.AllocateHeap(bytes.Length, true);
        if (ptr != 0) { mem.WriteBytes(ptr, bytes, 0, bytes.Length); }
        if (wide) {
            env.EnvBlockVaW = ptr;
        } else {
            env.EnvBlockVaA = ptr;
        }
        return ptr;
    }
}
