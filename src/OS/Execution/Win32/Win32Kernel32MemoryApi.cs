#nullable enable
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements kernel32 heap, virtual memory, TLS/FLS, and Rtl memory-copy APIs.
/// </summary>
internal static class Win32Kernel32MemoryApi {
    internal static bool TryInvoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a, out ulong result) {
        X64VirtualMemory mem = env.Memory;
        ulong a1 = a.A1;
        ulong a2 = a.A2;
        ulong a3 = a.A3;
        ulong a4 = a.A4;
        result = 0;

        switch (fn) {
            case "GetProcessHeap":
            case "HeapCreate":
                result = X64VirtualMemory.DefaultHeapBase;
                return true;
            case "HeapDestroy":
            case "HeapFree":
            case "HeapValidate":
            case "GlobalUnlock":
                result = 1;
                return true;
            case "HeapAlloc":
                result = mem.AllocateHeap(unchecked((int)a3), (a2 & 0x08u) != 0);
                return true;
            case "HeapReAlloc":
                result = mem.AllocateHeap(unchecked((int)a4), (a2 & 0x08u) != 0);
                return true;
            case "HeapSize":
                result = 64;
                return true;
            case "VirtualAlloc": {
                ulong va = mem.MapRegion(a1, unchecked((int)a2), "VirtualAlloc", true);
                result = va != 0 ? va : mem.AllocateHeap(unchecked((int)a2), true);
                return true;
            }
            case "VirtualFree":
                if (a1 != 0 && a2 != 0) { mem.UnmapRegion(a1, unchecked((int)a2)); }
                result = 1;
                return true;
            case "VirtualProtect":
                if (a4 != 0) { mem.WriteU32(a4, 0x40u); } // PAGE_EXECUTE_READWRITE
                result = 1;
                return true;
            case "VirtualQuery":
                if (a2 != 0 && mem.TryGetRegionInfo(a1, out ulong rBase, out int rSize, out _)) {
                    mem.FillBytes(a2, 0, 48);
                    mem.WriteU64(a2 + 0, rBase);
                    mem.WriteU64(a2 + 8, rBase);
                    mem.WriteU32(a2 + 16, 0x04u);
                    mem.WriteU64(a2 + 24, (ulong)rSize);
                    mem.WriteU32(a2 + 32, 0x1000u); // MEM_COMMIT
                    mem.WriteU32(a2 + 36, 0x04u);   // PAGE_READWRITE
                    result = 48;
                } else {
                    result = 0;
                }
                return true;
            case "LocalAlloc":
            case "GlobalAlloc":
                result = mem.AllocateHeap(unchecked((int)a2), (a1 & 0x40u) != 0);
                return true;
            case "LocalFree":
            case "GlobalFree":
                result = 0;
                return true;
            case "GlobalLock":
                result = a1;
                return true;
            case "TlsAlloc":
            case "FlsAlloc":
                for (int i = 0; i < env.TlsUsed.Length; i++) {
                    if (!env.TlsUsed[i]) {
                        env.TlsUsed[i] = true;
                        env.TlsSlots[i] = 0;
                        result = (ulong)i;
                        return true;
                    }
                }
                result = 0xFFFF_FFFFUL;
                return true;
            case "TlsFree":
            case "FlsFree":
                if (a1 < (ulong)env.TlsUsed.Length) {
                    env.TlsUsed[a1] = false;
                    env.TlsSlots[a1] = 0;
                    result = 1;
                } else {
                    result = 0;
                }
                return true;
            case "TlsGetValue":
            case "FlsGetValue":
                env.LastError = 0;
                result = a1 < (ulong)env.TlsSlots.Length ? env.TlsSlots[a1] : 0UL;
                return true;
            case "TlsSetValue":
            case "FlsSetValue":
                if (a1 < (ulong)env.TlsSlots.Length) {
                    env.TlsSlots[a1] = a2;
                    result = 1;
                } else {
                    result = 0;
                }
                return true;
            case "RtlMoveMemory":
            case "RtlCopyMemory": {
                int len = unchecked((int)a3);
                if (len > 0) {
                    byte[] tmp = mem.ReadBytes(a2, len);
                    mem.WriteBytes(a1, tmp, 0, len);
                }
                result = a1;
                return true;
            }
            case "RtlZeroMemory":
                mem.FillBytes(a1, 0, unchecked((int)a2));
                result = a1;
                return true;
            case "RtlFillMemory":
                mem.FillBytes(a1, (byte)a3, unchecked((int)a2));
                result = a1;
                return true;
            default:
                return false;
        }
    }
}
