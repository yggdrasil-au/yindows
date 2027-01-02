#nullable enable
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

/// <summary>
/// Shared Linux errno/flag constants and top-level syscall router for
/// LinuxSandboxEnvironment (System V AMD64: RAX=nr, RDI, RSI, RDX, R10, R8, R9).
/// </summary>
internal static class LinuxSyscallDispatcher {
    internal const long ENOENT = -2;
    internal const long EBADF = -9;
    internal const long ENOMEM = -12;
    internal const long EACCES = -13;
    internal const long EEXIST = -17;
    internal const long ENOTDIR = -20;
    internal const long EISDIR = -21;
    internal const long EINVAL = -22;
    internal const long ERANGE = -34;
    internal const long ENOSYS = -38;

    internal const uint O_ACCMODE = 3u;
    internal const uint O_WRONLY = 1u;
    internal const uint O_RDWR = 2u;
    internal const uint O_CREAT = 0x40u;
    internal const uint O_EXCL = 0x80u;
    internal const uint O_TRUNC = 0x200u;
    internal const uint O_APPEND = 0x400u;
    internal const uint O_DIRECTORY = 0x10000u;

    internal static long Dispatch(LinuxSandboxEnvironment env, ulong[] regs) {
        ulong nr = regs[X64CpuEmulator.RAX];
        if (LinuxFileSyscalls.TryDispatch(env, nr, regs, out long result)) {
            return result;
        }
        if (LinuxProcessMemorySyscalls.TryDispatch(env, nr, regs, out result)) {
            return result;
        }
        return ENOSYS;
    }
}
