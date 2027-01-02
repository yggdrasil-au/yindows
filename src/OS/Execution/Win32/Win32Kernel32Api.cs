#nullable enable

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Routes kernel32 / kernelbase imports across focused subsystem handlers:
/// I/O, files, process/environment, memory/TLS, and system/time/strings.
/// </summary>
internal static class Win32Kernel32Api {
    internal static ulong Invoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a) {
        if (Win32Kernel32IoApi.TryInvoke(env, fn, in a, out ulong result)) {
            return result;
        }
        if (Win32Kernel32FileApi.TryInvoke(env, fn, in a, out result)) {
            return result;
        }
        if (Win32Kernel32ProcessApi.TryInvoke(env, fn, in a, out result)) {
            return result;
        }
        if (Win32Kernel32MemoryApi.TryInvoke(env, fn, in a, out result)) {
            return result;
        }
        if (Win32Kernel32SystemApi.TryInvoke(env, fn, in a, out result)) {
            return result;
        }
        throw new Win32TrapException($"Unsupported Win32 import 'kernel32!{fn}'.");
    }
}
