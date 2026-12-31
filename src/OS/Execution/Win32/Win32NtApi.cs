#nullable enable
using System;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements common ntdll.dll Native NT APIs used by MSVC/Rust/Go/MinGW runtimes
/// and system utilities (modeled after ReactOS / Windows NT references).
/// </summary>
internal static class Win32NtApi {
    private const uint StatusSuccess = 0x0000_0000u;
    private const uint StatusInvalidParameter = 0xC000_000Du;

    public static ulong Invoke(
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
            case "RtlGetVersion":
                if (a1 == 0) { return StatusInvalidParameter; }
                mem.WriteU32(a1 + 4, 10u);    // dwMajorVersion
                mem.WriteU32(a1 + 8, 0u);     // dwMinorVersion
                mem.WriteU32(a1 + 12, 19045u);// dwBuildNumber
                mem.WriteU32(a1 + 16, 2u);    // VER_PLATFORM_WIN32_NT
                return StatusSuccess;

            case "NtQuerySystemInformation": {
                uint infoClass = (uint)a1;
                if (a2 != 0 && a3 >= 64) {
                    mem.FillBytes(a2, 0, Math.Min(unchecked((int)a3), 64));
                    if (infoClass == 0) { // SystemBasicInformation
                        mem.WriteU32(a2 + 8, 4096u); // PageSize
                        mem.WriteU8(a2 + 40, 1);     // NumberOfProcessors
                    }
                }
                if (a4 != 0) { mem.WriteU32(a4, Math.Min(unchecked((uint)a3), 64u)); }
                return StatusSuccess;
            }

            case "NtQueryInformationProcess": {
                uint infoClass = (uint)a2;
                int len = unchecked((int)a4);
                if (a3 != 0 && len > 0) {
                    mem.FillBytes(a3, 0, Math.Min(len, 64));
                    if (infoClass == 0 && len >= 48) { // ProcessBasicInformation
                        mem.WriteU64(a3 + 8, X64VirtualMemory.TebBase + 0x200UL); // PebBaseAddress
                        mem.WriteU64(a3 + 32, (ulong)env.Pid); // UniqueProcessId
                    }
                }
                if (a5 != 0) { mem.WriteU32(a5, (uint)Math.Min(len, 64)); }
                return StatusSuccess;
            }

            case "NtClose":
                return Win32Kernel32Api.Invoke(env, "CloseHandle", a1, 0, 0, 0, 0, 0, 0) != 0
                    ? StatusSuccess
                    : 0xC000_0008u; // STATUS_INVALID_HANDLE

            case "NtQueryPerformanceCounter":
                if (a1 != 0) { mem.WriteU64(a1, env.GetCurrentEpochMs() * 1000UL); }
                if (a2 != 0) { mem.WriteU64(a2, 1_000_000UL); }
                return StatusSuccess;

            case "NtYieldExecution":
            case "NtDelayExecution":
                return StatusSuccess;

            case "RtlInitAnsiString": {
                if (a1 == 0) { return 0; }
                string s = a2 != 0 ? mem.ReadAsciiZ(a2) : string.Empty;
                mem.WriteU16(a1 + 0, (ushort)s.Length);
                mem.WriteU16(a1 + 2, (ushort)(s.Length + (a2 != 0 ? 1 : 0)));
                mem.WriteU64(a1 + 8, a2);
                return 0;
            }

            case "RtlInitUnicodeString": {
                if (a1 == 0) { return 0; }
                string s = a2 != 0 ? mem.ReadUtf16Z(a2) : string.Empty;
                ushort bytes = (ushort)(s.Length * 2);
                mem.WriteU16(a1 + 0, bytes);
                mem.WriteU16(a1 + 2, (ushort)(bytes + (a2 != 0 ? 2 : 0)));
                mem.WriteU64(a1 + 8, a2);
                return 0;
            }

            case "RtlNtStatusToDosError":
                return (uint)a1 switch {
                    0 => 0u,
                    0xC000_0008u => 6u,
                    0xC000_000Du => 87u,
                    0xC000_0022u => 5u,
                    0xC000_0034u => 2u,
                    _ => 317u,
                };

            case "RtlAllocateHeap":
                return mem.AllocateHeap(unchecked((int)a3), (a2 & 0x08u) != 0);
            case "RtlReAllocateHeap":
                return mem.AllocateHeap(unchecked((int)a4), (a2 & 0x08u) != 0);
            case "RtlFreeHeap":
                return 1;
            case "RtlSizeHeap":
                return 64;

            case "RtlCaptureStackBackTrace":
                return 0;

            case "RtlRandomEx": {
                uint seed = a1 != 0 ? mem.ReadU32(a1) : env.NextRandomU32();
                seed = unchecked(seed * 1103515245u + 12345u) & 0x7FFF_FFFFu;
                if (a1 != 0) { mem.WriteU32(a1, seed); }
                return seed;
            }

            default:
                // Fall back to kernel32 for shared RtlMoveMemory/RtlCopyMemory/RtlZeroMemory/RtlFillMemory.
                return Win32Kernel32Api.Invoke(env, fn, a1, a2, a3, a4, a5, a6, a7);
        }
    }
}
