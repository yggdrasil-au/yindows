#nullable enable
using System;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements kernel32 time, synchronization, string, character-conversion, and formatting APIs.
/// </summary>
internal static class Win32Kernel32SystemApi {
    private const ulong FileTimeUnixEpochOffset = 116_444_736_000_000_000UL;

    internal static bool TryInvoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a, out ulong result) {
        X64VirtualMemory mem = env.Memory;
        ulong a1 = a.A1;
        ulong a2 = a.A2;
        ulong a3 = a.A3;
        ulong a4 = a.A4;
        ulong a5 = a.A5;
        ulong a6 = a.A6;
        result = 0;

        switch (fn) {
            case "GetTickCount":
                result = (uint)Math.Max(1UL, env.GetCurrentEpochMs() - env.StartTickMs + 1000UL);
                return true;
            case "GetTickCount64":
                result = Math.Max(1UL, env.GetCurrentEpochMs() - env.StartTickMs + 1000UL);
                return true;
            case "QueryPerformanceCounter":
                if (a1 != 0) { mem.WriteU64(a1, env.GetCurrentEpochMs() * 1000UL); }
                result = 1;
                return true;
            case "QueryPerformanceFrequency":
                if (a1 != 0) { mem.WriteU64(a1, 1_000_000UL); }
                result = 1;
                return true;
            case "GetSystemTime":
            case "GetLocalTime":
                WriteSystemTime(mem, a1, env.Clock.GetUtcNow());
                result = 0;
                return true;
            case "GetSystemTimeAsFileTime":
            case "GetSystemTimePreciseAsFileTime":
                WriteFileTime(mem, a1, env.GetCurrentEpochMs());
                result = 0;
                return true;
            case "FileTimeToSystemTime": {
                ulong ft = mem.ReadU64(a1);
                long unixMs = (long)((ft - FileTimeUnixEpochOffset) / 10_000UL);
                DateTime dt = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, unixMs)).UtcDateTime;
                WriteSystemTime(mem, a2, dt);
                result = 1;
                return true;
            }
            case "SystemTimeToFileTime":
                result = SystemTimeToFileTime(mem, a1, a2);
                return true;
            case "GetTimeZoneInformation":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 172);
                    mem.WriteUtf16ZBounded(a1 + 4, "UTC", 32);
                    mem.WriteUtf16ZBounded(a1 + 88, "UTC", 32);
                }
                result = 0; // TIME_ZONE_ID_UNKNOWN
                return true;
            case "GetProcessTimes":
            case "GetThreadTimes":
                if (a2 != 0) { mem.WriteU64(a2, 0); }
                if (a3 != 0) { mem.WriteU64(a3, 0); }
                if (a4 != 0) { mem.WriteU64(a4, 0); }
                if (a5 != 0) { mem.WriteU64(a5, 10_000UL); }
                result = 1;
                return true;
            case "GetSystemTimes":
                if (a1 != 0) { mem.WriteU64(a1, 100_000UL); }
                if (a2 != 0) { mem.WriteU64(a2, 10_000UL); }
                if (a3 != 0) { mem.WriteU64(a3, 10_000UL); }
                result = 1;
                return true;
            case "QueryUnbiasedInterruptTime":
                if (a1 != 0) { mem.WriteU64(a1, (env.GetCurrentEpochMs() - env.StartTickMs + 1000UL) * 10_000UL); }
                result = 1;
                return true;
            case "Sleep":
            case "SleepEx":
            case "InitializeCriticalSection":
            case "InitializeCriticalSectionAndSpinCount":
            case "InitializeCriticalSectionEx":
            case "EnterCriticalSection":
            case "LeaveCriticalSection":
            case "DeleteCriticalSection":
            case "TryEnterCriticalSection":
            case "InitializeSRWLock":
            case "AcquireSRWLockExclusive":
            case "ReleaseSRWLockExclusive":
            case "AcquireSRWLockShared":
            case "ReleaseSRWLockShared":
            case "InitOnceComplete":
            case "SetEvent":
            case "ResetEvent":
            case "ReleaseMutex":
            case "ReleaseSemaphore":
                result = 1;
                return true;
            case "InitOnceBeginInitialize":
                if (a3 != 0) { mem.WriteU32(a3, 1u); } // pending=TRUE
                result = 1;
                return true;
            case "CreateEventA":
            case "CreateEventW":
            case "CreateMutexA":
            case "CreateMutexW":
            case "CreateSemaphoreA":
            case "CreateSemaphoreW":
                result = env.AllocSyncHandle();
                return true;
            case "WaitForSingleObject":
            case "WaitForSingleObjectEx":
            case "WaitForMultipleObjects":
                result = 0; // WAIT_OBJECT_0
                return true;
            case "EncodePointer":
            case "DecodePointer":
                result = a1;
                return true;
            case "lstrlenA":
                result = (ulong)mem.ReadAsciiZ(a1).Length;
                return true;
            case "lstrlenW":
                result = (ulong)mem.ReadUtf16Z(a1).Length;
                return true;
            case "lstrcpyA":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a2));
                result = a1;
                return true;
            case "lstrcpyW":
                mem.WriteUtf16Z(a1, mem.ReadUtf16Z(a2));
                result = a1;
                return true;
            case "lstrcpynA":
                mem.WriteAsciiZBounded(a1, mem.ReadAsciiZ(a2), unchecked((int)a3));
                result = a1;
                return true;
            case "lstrcatA":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a1) + mem.ReadAsciiZ(a2));
                result = a1;
                return true;
            case "lstrcmpA":
                result = unchecked((ulong)(long)string.CompareOrdinal(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2)));
                return true;
            case "lstrcmpiA":
                result = unchecked((ulong)(long)string.Compare(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2), StringComparison.OrdinalIgnoreCase));
                return true;
            case "MultiByteToWideChar": {
                int inLen = unchecked((int)a4);
                string s = inLen < 0 ? mem.ReadAsciiZ(a3) : Encoding.UTF8.GetString(mem.ReadBytes(a3, inLen));
                int needed = inLen < 0 ? s.Length + 1 : s.Length;
                if (a6 == 0) {
                    result = (ulong)needed;
                    return true;
                }
                int copy = Math.Min(s.Length, unchecked((int)a6));
                for (int i = 0; i < copy; i++) { mem.WriteU16(a5 + (ulong)(i * 2), s[i]); }
                if (inLen < 0 && copy < unchecked((int)a6)) {
                    mem.WriteU16(a5 + (ulong)(copy * 2), 0);
                    result = (ulong)(copy + 1);
                } else {
                    result = (ulong)copy;
                }
                return true;
            }
            case "WideCharToMultiByte": {
                int inChars = unchecked((int)a4);
                string s = inChars < 0 ? mem.ReadUtf16Z(a3) : Encoding.Unicode.GetString(mem.ReadBytes(a3, inChars * 2));
                byte[] utf8 = Encoding.UTF8.GetBytes(s);
                int needed = inChars < 0 ? utf8.Length + 1 : utf8.Length;
                if (a6 == 0) {
                    result = (ulong)needed;
                    return true;
                }
                int copy = Math.Min(utf8.Length, unchecked((int)a6));
                if (copy > 0) { mem.WriteBytes(a5, utf8, 0, copy); }
                if (inChars < 0 && copy < unchecked((int)a6)) {
                    mem.WriteU8(a5 + (ulong)copy, 0);
                    result = (ulong)(copy + 1);
                } else {
                    result = (ulong)copy;
                }
                return true;
            }
            case "FormatMessageA": {
                string msg = $"Error code 0x{a3:X}";
                result = (ulong)mem.WriteAsciiZBounded(a5, msg, Math.Max(32, unchecked((int)a6)));
                return true;
            }
            default:
                return false;
        }
    }

    internal static void WriteFileTime(X64VirtualMemory mem, ulong addr, ulong unixMs) {
        if (addr == 0) { return; }
        ulong ft = FileTimeUnixEpochOffset + unixMs * 10_000UL;
        mem.WriteU64(addr, ft);
    }

    private static ulong SystemTimeToFileTime(X64VirtualMemory mem, ulong sysPtr, ulong ftPtr) {
        int y = mem.ReadU16(sysPtr + 0);
        int mo = mem.ReadU16(sysPtr + 2);
        int d = mem.ReadU16(sysPtr + 6);
        int h = mem.ReadU16(sysPtr + 8);
        int mi = mem.ReadU16(sysPtr + 10);
        int s = mem.ReadU16(sysPtr + 12);
        int ms = mem.ReadU16(sysPtr + 14);
        try {
            DateTime dt = new(
                Math.Max(1970, y),
                Math.Clamp(mo, 1, 12),
                Math.Clamp(d, 1, 28),
                Math.Clamp(h, 0, 23),
                Math.Clamp(mi, 0, 59),
                Math.Clamp(s, 0, 59),
                Math.Clamp(ms, 0, 999),
                DateTimeKind.Utc
            );
            ulong unixMs = (ulong)new DateTimeOffset(dt).ToUnixTimeMilliseconds();
            WriteFileTime(mem, ftPtr, unixMs);
            return 1;
        } catch (ArgumentOutOfRangeException) {
            return 0;
        }
    }

    private static void WriteSystemTime(X64VirtualMemory mem, ulong addr, DateTime dt) {
        if (addr == 0) { return; }
        mem.WriteU16(addr + 0, (ushort)dt.Year);
        mem.WriteU16(addr + 2, (ushort)dt.Month);
        mem.WriteU16(addr + 4, (ushort)dt.DayOfWeek);
        mem.WriteU16(addr + 6, (ushort)dt.Day);
        mem.WriteU16(addr + 8, (ushort)dt.Hour);
        mem.WriteU16(addr + 10, (ushort)dt.Minute);
        mem.WriteU16(addr + 12, (ushort)dt.Second);
        mem.WriteU16(addr + 14, (ushort)dt.Millisecond);
    }
}
