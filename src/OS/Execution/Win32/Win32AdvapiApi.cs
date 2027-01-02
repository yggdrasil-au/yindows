#nullable enable
using System;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements advapi32.dll (Registry, token elevation, SID, user name, RtlGenRandom)
/// and bcrypt.dll (BCryptGenRandom) inside Win32SandboxEnvironment.
/// </summary>
internal static class Win32AdvapiApi {
    internal static ulong Invoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "RegOpenKeyExA":
            case "RegOpenKeyExW":
            case "RegOpenKeyA":
            case "RegOpenKeyW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                ulong outPtr = fn.Contains("Ex", StringComparison.Ordinal) ? a.A5 : a.A3;
                uint err = env.Registry.OpenKey(a.A1, subKey, out ulong h);
                if (err == 0 && outPtr != 0) { mem.WriteU64(outPtr, h); }
                return err;
            }
            case "RegCreateKeyExA":
            case "RegCreateKeyExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                uint err = env.Registry.CreateKey(a.A1, subKey, out ulong h, out uint disp);
                if (err == 0) {
                    if (a.A8 != 0) { mem.WriteU64(a.A8, h); }
                    if (a.A9 != 0) { mem.WriteU32(a.A9, disp); }
                }
                return err;
            }
            case "RegSetValueExA":
            case "RegSetValueExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string name = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                uint regType = (uint)a.A4;
                int cbData = unchecked((int)a.A6);
                byte[] data = cbData > 0 && a.A5 != 0 ? mem.ReadBytes(a.A5, Math.Min(cbData, 65536)) : Array.Empty<byte>();
                return env.Registry.SetValue(a.A1, name, regType, data);
            }
            case "RegQueryValueExA":
            case "RegQueryValueExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string name = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                uint err = env.Registry.QueryValue(a.A1, name, out uint regType, out byte[] data);
                if (err != 0) { return err; }
                if (a.A4 != 0) { mem.WriteU32(a.A4, regType); }
                if (a.A6 != 0) {
                    uint cap = mem.ReadU32(a.A6);
                    mem.WriteU32(a.A6, (uint)data.Length);
                    if (a.A5 != 0) {
                        if (cap < (uint)data.Length) { return 234u; } // ERROR_MORE_DATA
                        if (data.Length > 0) { mem.WriteBytes(a.A5, data, 0, data.Length); }
                    }
                }
                return 0;
            }
            case "RegDeleteValueA":
            case "RegDeleteValueW":
                return env.Registry.DeleteValue(a.A1, fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2));
            case "RegDeleteKeyA":
            case "RegDeleteKeyW":
                return env.Registry.DeleteKey(a.A1, fn.EndsWith("W", StringComparison.Ordinal) ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2));
            case "RegEnumKeyExA":
            case "RegEnumKeyExW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                uint err = env.Registry.EnumKey(a.A1, (uint)a.A2, out string subName);
                if (err != 0) { return err; }
                uint cap = a.A4 != 0 ? mem.ReadU32(a.A4) : 0;
                int written = wide
                    ? mem.WriteUtf16ZBounded(a.A3, subName, (int)cap)
                    : mem.WriteAsciiZBounded(a.A3, subName, (int)cap);
                if (a.A4 != 0) { mem.WriteU32(a.A4, (uint)written); }
                return 0;
            }
            case "RegEnumValueA":
            case "RegEnumValueW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                uint err = env.Registry.EnumValue(a.A1, (uint)a.A2, out string valName, out uint regType, out byte[] data);
                if (err != 0) { return err; }
                uint nameCap = a.A4 != 0 ? mem.ReadU32(a.A4) : 0;
                int written = wide
                    ? mem.WriteUtf16ZBounded(a.A3, valName, (int)nameCap)
                    : mem.WriteAsciiZBounded(a.A3, valName, (int)nameCap);
                if (a.A4 != 0) { mem.WriteU32(a.A4, (uint)written); }
                if (a.A6 != 0) { mem.WriteU32(a.A6, regType); }
                if (a.A8 != 0) {
                    uint dataCap = mem.ReadU32(a.A8);
                    mem.WriteU32(a.A8, (uint)data.Length);
                    if (a.A7 != 0 && dataCap >= (uint)data.Length && data.Length > 0) {
                        mem.WriteBytes(a.A7, data, 0, data.Length);
                    }
                }
                return 0;
            }
            case "RegCloseKey":
                return env.Registry.CloseKey(a.A1);
            case "RegFlushKey":
                return 0;
            case "RegQueryInfoKeyA":
            case "RegQueryInfoKeyW":
                if (a.A4 != 0) { mem.WriteU32(a.A4, 0u); }
                if (a.A5 != 0) { mem.WriteU32(a.A5, 64u); }
                if (a.A7 != 0) { mem.WriteU32(a.A7, 0u); }
                if (a.A8 != 0) { mem.WriteU32(a.A8, 64u); }
                if (a.A9 != 0) { mem.WriteU32(a.A9, 256u); }
                return 0;
            case "RegGetValueA":
            case "RegGetValueW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string subKey = wide ? mem.ReadUtf16Z(a.A2) : mem.ReadAsciiZ(a.A2);
                string valName = wide ? mem.ReadUtf16Z(a.A3) : mem.ReadAsciiZ(a.A3);
                uint openErr = env.Registry.OpenKey(a.A1, subKey, out ulong h);
                if (openErr != 0) { return openErr; }
                uint qErr = env.Registry.QueryValue(h, valName, out uint regType, out byte[] data);
                env.Registry.CloseKey(h);
                if (qErr != 0) { return qErr; }
                if (a.A5 != 0) { mem.WriteU32(a.A5, regType); }
                if (a.A7 != 0) {
                    uint cap = mem.ReadU32(a.A7);
                    mem.WriteU32(a.A7, (uint)data.Length);
                    if (a.A6 != 0 && cap >= (uint)data.Length && data.Length > 0) {
                        mem.WriteBytes(a.A6, data, 0, data.Length);
                    }
                }
                return 0;
            }
            case "OpenProcessToken":
                if (a.A3 != 0) { mem.WriteU64(a.A3, env.AllocSyncHandle()); }
                return 1;
            case "GetTokenInformation":
                if (a.A3 != 0 && a.A4 >= 4) {
                    mem.FillBytes(a.A3, 0, Math.Min(unchecked((int)a.A4), 32));
                    if (a.A2 == 20) { mem.WriteU32(a.A3, 1u); } // TokenElevation = 1
                }
                if (a.A5 != 0) { mem.WriteU32(a.A5, 4u); }
                return 1;
            case "AllocateAndInitializeSid":
                if (a.A9 != 0) { mem.WriteU64(a.A9, mem.AllocateHeap(16, true)); }
                return 1;
            case "CheckTokenMembership":
                if (a.A3 != 0) { mem.WriteU32(a.A3, 1u); } // TRUE
                return 1;
            case "FreeSid":
                return 0;

            case "GetUserNameA":
            case "GetUserNameW": {
                const string user = "SYSTEM";
                uint cap = a.A2 != 0 ? mem.ReadU32(a.A2) : 0;
                int written = fn == "GetUserNameW"
                    ? mem.WriteUtf16ZBounded(a.A1, user, (int)cap)
                    : mem.WriteAsciiZBounded(a.A1, user, (int)cap);
                if (a.A2 != 0) { mem.WriteU32(a.A2, (uint)(written + 1)); }
                return 1;
            }
            case "SystemFunction036": { // RtlGenRandom(buf, len)
                int len = Math.Clamp(unchecked((int)a.A2), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a.A1 + (ulong)i, (byte)env.NextRandomU32()); }
                return 1;
            }
            case "BCryptGenRandom": { // (hAlg, pbBuffer, cbBuffer, dwFlags)
                int len = Math.Clamp(unchecked((int)a.A3), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a.A2 + (ulong)i, (byte)env.NextRandomU32()); }
                return 0; // STATUS_SUCCESS
            }

            default:
                throw new Win32TrapException($"Unimplemented advapi32/bcrypt import '{fn}'.");
        }
    }
}
