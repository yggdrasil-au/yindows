#nullable enable
using System;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

/// <summary>
/// Dispatches Linux x86-64 memory, TLS, process identity, scheduling,
/// time, signal-stub, and offline socket syscalls inside LinuxSandboxEnvironment.
/// </summary>
internal static class LinuxProcessMemorySyscalls {
    private const int ArchSetFs = 0x1002;
    private const int ArchGetFs = 0x1003;
    private const int ArchSetGs = 0x1001;
    private const int ArchGetGs = 0x1004;

    internal static bool TryDispatch(LinuxSandboxEnvironment env, ulong nr, ulong[] regs, out long result) {
        ulong a1 = regs[X64CpuEmulator.RDI];
        ulong a2 = regs[X64CpuEmulator.RSI];
        ulong a3 = regs[X64CpuEmulator.RDX];
        ulong a4 = regs[X64CpuEmulator.R10];
        X64VirtualMemory mem = env.Memory;
        result = 0;

        switch (nr) {
            case 9: { // mmap
                int len = unchecked((int)a2);
                if (len <= 0) {
                    result = LinuxSyscallDispatcher.EINVAL;
                    return true;
                }
                ulong va = mem.MapRegion(a1, len, "mmap", (a3 & 2UL) != 0 || a3 == 0);
                result = va != 0 ? unchecked((long)va) : LinuxSyscallDispatcher.ENOMEM;
                return true;
            }
            case 10: // mprotect
                result = HandleMprotect(mem, a1, a2, a3);
                return true;
            case 11: // munmap
                result = HandleMunmap(mem, a1, a2);
                return true;
            case 12: // brk
                result = unchecked((long)mem.SetBrk(a1));
                return true;
            case 25: { // mremap
                int newSize = unchecked((int)a3);
                ulong next = mem.MapRegion(0, newSize, "mremap", true);
                if (next == 0) {
                    result = LinuxSyscallDispatcher.ENOMEM;
                    return true;
                }
                int copyLen = Math.Min(unchecked((int)a2), newSize);
                if (copyLen > 0 && mem.IsMapped(a1, copyLen)) {
                    byte[] data = mem.ReadBytes(a1, copyLen);
                    mem.WriteBytes(next, data, 0, copyLen);
                }
                result = unchecked((long)next);
                return true;
            }
            case 39:  // getpid
            case 111: // getpgrp
            case 186: // gettid
            case 218: // set_tid_address
                result = env.Pid;
                return true;
            case 110: result = 1; return true; // getppid
            case 60:
            case 231: throw new LinuxExitException(unchecked((int)a1));
            case 63: // uname
                mem.FillBytes(a1, 0, 390);
                mem.WriteAsciiZBounded(a1 + 0, "Linux", 65);
                mem.WriteAsciiZBounded(a1 + 65, "yggdrasil", 65);
                mem.WriteAsciiZBounded(a1 + 130, "6.6.0-yggdrasil", 65);
                mem.WriteAsciiZBounded(a1 + 195, "#1 YggdrasilOS Linux ELF64 Sandbox", 65);
                mem.WriteAsciiZBounded(a1 + 260, "x86_64", 65);
                mem.WriteAsciiZBounded(a1 + 325, "localdomain", 65);
                result = 0;
                return true;
            case 95: { // umask
                uint prev = env.Umask;
                env.Umask = (uint)a1 & 0x1FFu;
                result = prev;
                return true;
            }
            case 96: { // gettimeofday
                ulong ms = env.GetCurrentEpochMs();
                if (a1 != 0) {
                    mem.WriteU64(a1 + 0, ms / 1000UL);
                    mem.WriteU64(a1 + 8, (ms % 1000UL) * 1000UL);
                }
                result = 0;
                return true;
            }
            case 97: // getrlimit
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, ulong.MaxValue);
                    mem.WriteU64(a2 + 8, ulong.MaxValue);
                }
                result = 0;
                return true;
            case 98: // getrusage
                if (a2 != 0) { mem.FillBytes(a2, 0, 144); }
                result = 0;
                return true;
            case 99: { // sysinfo
                mem.FillBytes(a1, 0, 112);
                ulong upSec = Math.Max(1UL, (env.GetCurrentEpochMs() - env.StartEpochMs) / 1000UL);
                mem.WriteU64(a1 + 0, upSec);
                mem.WriteU64(a1 + 32, 512UL * 1024 * 1024);
                mem.WriteU64(a1 + 40, 256UL * 1024 * 1024);
                mem.WriteU16(a1 + 80, 1);
                mem.WriteU32(a1 + 104, 1);
                result = 0;
                return true;
            }
            case 100: // times
                if (a1 != 0) { mem.FillBytes(a1, 0, 32); }
                result = (long)((env.GetCurrentEpochMs() - env.StartEpochMs) / 10UL);
                return true;
            case 102: // getuid
            case 104: // getgid
            case 107: // geteuid
            case 108: // getegid
                result = 1000;
                return true;
            case 115: // getgroups
                if (a1 > 0 && a2 != 0) { mem.WriteU32(a2, 1000u); }
                result = 1;
                return true;
            case 146: result = 99; return true; // sched_get_priority_max
            case 147: result = 1; return true;  // sched_get_priority_min
            case 157: { // prctl
                int opt = unchecked((int)a1);
                if (opt == 15) { env.CommName = mem.ReadAsciiZ(a2, 16); }
                else if (opt == 16) { mem.WriteAsciiZBounded(a2, env.CommName, 16); }
                result = 0;
                return true;
            }
            case 158: // arch_prctl
                result = unchecked((int)a1) switch {
                    ArchSetFs => SetFs(mem, a2),
                    ArchGetFs => GetFs(mem, a2),
                    ArchSetGs => SetGs(mem, a2),
                    ArchGetGs => GetGs(mem, a2),
                    _ => LinuxSyscallDispatcher.EINVAL,
                };
                return true;
            case 201: { // time
                ulong sec = env.GetCurrentEpochMs() / 1000UL;
                if (a1 != 0) { mem.WriteU64(a1, sec); }
                result = unchecked((long)sec);
                return true;
            }
            case 204: // sched_getaffinity
                if (a3 != 0 && a2 >= 8) {
                    mem.FillBytes(a3, 0, Math.Min(unchecked((int)a2), 128));
                    mem.WriteU64(a3, 1UL);
                    result = 8;
                } else {
                    result = LinuxSyscallDispatcher.EINVAL;
                }
                return true;
            case 228: { // clock_gettime
                ulong ms = env.GetCurrentEpochMs();
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, ms / 1000UL);
                    mem.WriteU64(a2 + 8, (ms % 1000UL) * 1_000_000UL);
                }
                result = 0;
                return true;
            }
            case 229: // clock_getres
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, 0);
                    mem.WriteU64(a2 + 8, 1_000_000UL);
                }
                result = 0;
                return true;
            case 302: // prlimit64
                if (a4 != 0) {
                    mem.WriteU64(a4 + 0, ulong.MaxValue);
                    mem.WriteU64(a4 + 8, ulong.MaxValue);
                }
                result = 0;
                return true;
            case 309: // getcpu
                if (a1 != 0) { mem.WriteU32(a1, 0u); }
                if (a2 != 0) { mem.WriteU32(a2, 0u); }
                result = 0;
                return true;
            case 318: { // getrandom
                int len = Math.Clamp(unchecked((int)a2), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a1 + (ulong)i, (byte)env.NextRandomU32()); }
                result = len;
                return true;
            }
            case 41: result = -97; return true;  // -EAFNOSUPPORT
            case 42: result = -101; return true; // -ENETUNREACH
            case 61:
            case 247: result = -10; return true; // -ECHILD
            case 161:
            case 272: result = -1; return true;  // -EPERM
            case 177:
            case 190: result = -61; return true; // -ENODATA
            case 200:
            case 234: result = -3; return true;  // -ESRCH
            case 299:
            case 307: result = -88; return true; // -ENOTSOCK
            case 434: result = LinuxSyscallDispatcher.ENOSYS; return true;
            case 35: // nanosleep
                result = HandleNanosleep(mem, a1, a2);
                return true;
            case 230: // clock_nanosleep
                result = HandleNanosleep(mem, a3, a4);
                return true;
            case 73:  // flock
            case 74:  // fsync
            case 75:  // fdatasync
            case 91:  // fchmod
            case 93:  // fchown
            case 306: // syncfs
                result = env.Fds.ContainsKey(unchecked((int)a1)) ? 0 : LinuxSyscallDispatcher.EBADF;
                return true;
            case 90:  // chmod
            case 92:  // chown
            case 94:  // lchown
            case 132: // utime
            case 235: // utimes
                result = ValidatePathExists(env, LinuxSandboxEnvironment.AtFdCwd, a1);
                return true;
            case 260: // fchownat
            case 261: // futimesat
            case 268: // fchmodat
            case 280: // utimensat
                result = ValidatePathExists(env, unchecked((int)a1), a2);
                return true;
            case 105: // setuid
            case 106: // setgid
                result = IsCurrentIdOrUnchanged(a1) ? 0 : -1;
                return true;
            case 113: // setreuid
            case 114: // setregid
                result = IsCurrentIdOrUnchanged(a1) && IsCurrentIdOrUnchanged(a2) ? 0 : -1;
                return true;
            case 117: // setresuid
            case 119: // setresgid
                result = IsCurrentIdOrUnchanged(a1) && IsCurrentIdOrUnchanged(a2) && IsCurrentIdOrUnchanged(a3) ? 0 : -1;
                return true;
            case 112: // setsid
                result = env.Pid;
                return true;
            case 121: // getpgid
            case 124: // getsid
                result = (a1 == 0 || unchecked((long)a1) == env.Pid) ? env.Pid : -3; // -ESRCH
                return true;
            case 135: // personality
                result = (a1 == 0 || a1 == 0xFFFF_FFFFUL) ? 0 : LinuxSyscallDispatcher.EINVAL;
                return true;
            case 202: // futex
                result = HandleFutex(mem, a1, a2, a3);
                return true;
            // Unsupported subsystems explicitly return -ENOSYS rather than fake success.
            case 232: // epoll_wait
            case 233: // epoll_ctl
            case 237: // mbind
            case 238: // set_mempolicy
            case 239: // get_mempolicy
            case 270: // pselect6
            case 271: // ppoll
            case 281: // epoll_pwait
            case 441: // epoll_pwait2
                result = LinuxSyscallDispatcher.ENOSYS;
                return true;
            // Documented safe single-process sandbox no-ops (approximated).
            case 13:  // rt_sigaction
            case 14:  // rt_sigprocmask
            case 24:  // sched_yield
            case 28:  // madvise
            case 131: // sigaltstack
            case 140: // getpriority
            case 141: // setpriority
            case 142: // sched_setparam
            case 143: // sched_getparam
            case 144: // sched_setscheduler
            case 145: // sched_getscheduler
            case 149: // mlock
            case 150: // munlock
            case 151: // mlockall
            case 152: // munlockall
            case 160: // setrlimit
            case 162: // sync
            case 203: // sched_setaffinity
            case 221: // fadvise64
            case 273: // set_robust_list
            case 324: // membarrier
            case 325: // mlock2
            case 334: // rseq
                result = 0;
                return true;
            default:
                return false;
        }
    }

    private static long HandleMprotect(X64VirtualMemory mem, ulong addr, ulong len, ulong prot) {
        if ((addr & 0xFFFUL) != 0 || unchecked((long)len) < 0) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        if (len == 0) {
            return 0;
        }
        bool writable = (prot & 2UL) != 0;
        return mem.TryProtectRegion(addr, unchecked((int)len), writable) ? 0 : LinuxSyscallDispatcher.ENOMEM;
    }

    private static long HandleMunmap(X64VirtualMemory mem, ulong addr, ulong len) {
        if ((addr & 0xFFFUL) != 0 || unchecked((long)len) <= 0) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        mem.UnmapRegion(addr, unchecked((int)len));
        return 0;
    }

    private static long HandleNanosleep(X64VirtualMemory mem, ulong reqPtr, ulong remPtr) {
        if (reqPtr == 0 || !mem.IsMapped(reqPtr, 16)) {
            return -14; // -EFAULT
        }
        long sec = unchecked((long)mem.ReadU64(reqPtr));
        long nsec = unchecked((long)mem.ReadU64(reqPtr + 8));
        if (sec < 0 || nsec < 0 || nsec >= 1_000_000_000L) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        if (remPtr != 0 && mem.IsMapped(remPtr, 16)) {
            mem.FillBytes(remPtr, 0, 16);
        }
        return 0;
    }

    private static long HandleFutex(X64VirtualMemory mem, ulong uaddr, ulong op, ulong val) {
        ulong cmd = op & 0x7FUL;
        if (cmd == 1UL) { // FUTEX_WAKE
            return 0;
        }
        if (cmd == 0UL) { // FUTEX_WAIT
            if (uaddr == 0 || !mem.IsMapped(uaddr, 4)) {
                return -14; // -EFAULT
            }
            return mem.ReadU32(uaddr) != unchecked((uint)val) ? -11 : LinuxSyscallDispatcher.ENOSYS; // -EAGAIN
        }
        return LinuxSyscallDispatcher.ENOSYS;
    }

    private static bool IsCurrentIdOrUnchanged(ulong id) {
        uint v = unchecked((uint)id);
        return v == 1000u || v == uint.MaxValue;
    }

    private static long ValidatePathExists(LinuxSandboxEnvironment env, int dirFd, ulong pathPtr) {
        if (dirFd != LinuxSandboxEnvironment.AtFdCwd && !env.Fds.ContainsKey(dirFd)) {
            return LinuxSyscallDispatcher.EBADF;
        }
        if (pathPtr == 0 || !env.Memory.IsMapped(pathPtr, 1)) {
            return -14; // -EFAULT
        }
        string raw = env.Memory.ReadAsciiZ(pathPtr, 1024);
        if (string.IsNullOrEmpty(raw)) {
            return LinuxSyscallDispatcher.ENOENT;
        }
        string norm = env.NormalizePosixPath(dirFd, raw);
        if (env.TryGetVirtualFile(norm, out _, out _)) {
            return 0;
        }
        if (!env.TryResolveRootfsPath(norm, forWrite: false, out string hostPath)) {
            return LinuxSyscallDispatcher.EACCES;
        }
        return env.FileSystem.FileExists(hostPath) || env.FileSystem.DirectoryExists(hostPath)
            ? 0
            : LinuxSyscallDispatcher.ENOENT;
    }

    private static long SetFs(X64VirtualMemory mem, ulong addr) {
        mem.FsBase = addr;
        return 0;
    }

    private static long GetFs(X64VirtualMemory mem, ulong outPtr) {
        if (outPtr != 0) { mem.WriteU64(outPtr, mem.FsBase); }
        return 0;
    }

    private static long SetGs(X64VirtualMemory mem, ulong addr) {
        mem.GsBase = addr;
        return 0;
    }

    private static long GetGs(X64VirtualMemory mem, ulong outPtr) {
        if (outPtr != 0) { mem.WriteU64(outPtr, mem.GsBase); }
        return 0;
    }
}
