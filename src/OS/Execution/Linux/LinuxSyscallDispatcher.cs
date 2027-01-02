#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

/// <summary>
/// Dispatches 65+ Linux x86-64 syscalls inside LinuxSandboxEnvironment.
/// Follows System V AMD64 syscall register convention: RAX=nr, RDI, RSI, RDX, R10, R8, R9.
/// </summary>
internal static class LinuxSyscallDispatcher {
    private const long ENOENT = -2;
    private const long EBADF = -9;
    private const long ENOMEM = -12;
    private const long EACCES = -13;
    private const long EEXIST = -17;
    private const long ENOTDIR = -20;
    private const long EISDIR = -21;
    private const long EINVAL = -22;
    private const long ENOSYS = -38;
    private const long ERANGE = -34;

    private const uint O_ACCMODE = 3u;
    private const uint O_WRONLY = 1u;
    private const uint O_RDWR = 2u;
    private const uint O_CREAT = 0x40u;
    private const uint O_EXCL = 0x80u;
    private const uint O_TRUNC = 0x200u;
    private const uint O_APPEND = 0x400u;
    private const uint O_DIRECTORY = 0x10000u;

    private const int ArchSetFs = 0x1002;
    private const int ArchGetFs = 0x1003;
    private const int ArchSetGs = 0x1001;
    private const int ArchGetGs = 0x1004;

    internal static long Dispatch(LinuxSandboxEnvironment env, ulong[] regs) {
        ulong nr = regs[X64CpuEmulator.RAX];
        ulong a1 = regs[X64CpuEmulator.RDI];
        ulong a2 = regs[X64CpuEmulator.RSI];
        ulong a3 = regs[X64CpuEmulator.RDX];
        ulong a4 = regs[X64CpuEmulator.R10];
        ulong a5 = regs[X64CpuEmulator.R8];
        ulong a6 = regs[X64CpuEmulator.R9];
        X64VirtualMemory mem = env.Memory;

        switch (nr) {
            case 0: // read(fd, buf, count)
                return SysRead(env, unchecked((int)a1), a2, unchecked((int)a3), -1);
            case 1: // write(fd, buf, count)
                return SysWrite(env, unchecked((int)a1), a2, unchecked((int)a3), -1);
            case 2: // open(path, flags, mode)
                return SysOpenAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), (uint)a2);
            case 3: // close(fd)
                return SysClose(env, unchecked((int)a1));
            case 4: // stat(path, statbuf)
            case 6: // lstat(path, statbuf)
                return SysStatPath(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), a2);
            case 5: // fstat(fd, statbuf)
                return SysFstat(env, unchecked((int)a1), a2);
            case 8: // lseek(fd, offset, whence)
                return SysLseek(env, unchecked((int)a1), unchecked((long)a2), unchecked((int)a3));
            case 9: { // mmap(addr, len, prot, flags, fd, off)
                int len = unchecked((int)a2);
                if (len <= 0) { return EINVAL; }
                ulong va = mem.MapRegion(a1, len, "mmap", (a3 & 2UL) != 0 || a3 == 0);
                return va != 0 ? unchecked((long)va) : ENOMEM;
            }
            case 10: // mprotect
            case 24: // sched_yield
            case 28: // madvise
            case 74: // fsync
            case 75: // fdatasync
            case 90: // chmod
            case 91: // fchmod
            case 13: // rt_sigaction
            case 14: // rt_sigprocmask
            case 35: // nanosleep
            case 131: // sigaltstack
            case 230: // clock_nanosleep
            case 273: // set_robust_list
            case 334: // rseq
                return 0;
            case 11: // munmap(addr, len)
                mem.UnmapRegion(a1, unchecked((int)a2));
                return 0;
            case 12: // brk(addr)
                return unchecked((long)mem.SetBrk(a1));
            case 16: // ioctl
                return 0;
            case 17: // pread64(fd, buf, count, offset)
                return SysRead(env, unchecked((int)a1), a2, unchecked((int)a3), unchecked((long)a4));
            case 18: // pwrite64(fd, buf, count, offset)
                return SysWrite(env, unchecked((int)a1), a2, unchecked((int)a3), unchecked((long)a4));
            case 19: { // readv(fd, iov, iovcnt)
                long total = 0;
                int cnt = Math.Clamp(unchecked((int)a3), 0, 1024);
                for (int i = 0; i < cnt; i++) {
                    ulong basePtr = mem.ReadU64(a2 + (ulong)(i * 16));
                    int len = unchecked((int)mem.ReadU64(a2 + (ulong)(i * 16 + 8)));
                    if (len <= 0) { continue; }
                    long r = SysRead(env, unchecked((int)a1), basePtr, len, -1);
                    if (r < 0) { return total > 0 ? total : r; }
                    total += r;
                    if (r < len) { break; }
                }
                return total;
            }
            case 20: { // writev(fd, iov, iovcnt)
                long total = 0;
                int cnt = Math.Clamp(unchecked((int)a3), 0, 1024);
                for (int i = 0; i < cnt; i++) {
                    ulong basePtr = mem.ReadU64(a2 + (ulong)(i * 16));
                    int len = unchecked((int)mem.ReadU64(a2 + (ulong)(i * 16 + 8)));
                    if (len <= 0) { continue; }
                    long w = SysWrite(env, unchecked((int)a1), basePtr, len, -1);
                    if (w < 0) { return total > 0 ? total : w; }
                    total += w;
                }
                return total;
            }
            case 21: // access(path, mode)
                return SysAccess(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1));
            case 22: // pipe(pipefd)
            case 293: { // pipe2(pipefd, flags)
                LinuxPipeBuffer pipe = new();
                int rfd = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, "pipe:", canRead: true, canWrite: false, pipe: pipe));
                int wfd = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeWrite, "pipe:", canRead: false, canWrite: true, pipe: pipe));
                mem.WriteU32(a1, (uint)rfd);
                mem.WriteU32(a1 + 4, (uint)wfd);
                return 0;
            }
            case 25: { // mremap
                int newSize = unchecked((int)a3);
                ulong next = mem.MapRegion(0, newSize, "mremap", true);
                if (next == 0) { return ENOMEM; }
                int copyLen = Math.Min(unchecked((int)a2), newSize);
                if (copyLen > 0 && mem.IsMapped(a1, copyLen)) {
                    byte[] data = mem.ReadBytes(a1, copyLen);
                    mem.WriteBytes(next, data, 0, copyLen);
                }
                return unchecked((long)next);
            }
            case 32: { // dup(oldfd)
                if (!env.Fds.TryGetValue(unchecked((int)a1), out LinuxFdEntry? src) || src is null) { return EBADF; }
                return env.AllocFd(src);
            }
            case 33: // dup2(oldfd, newfd)
            case 292: { // dup3(oldfd, newfd, flags)
                int oldFd = unchecked((int)a1);
                int newFd = unchecked((int)a2);
                if (!env.Fds.TryGetValue(oldFd, out LinuxFdEntry? src) || src is null) { return EBADF; }
                if (newFd < 0 || newFd > 1024) { return EBADF; }
                env.Fds[newFd] = src;
                return newFd;
            }
            case 39: // getpid
            case 186: // gettid
            case 111: // getpgrp
                return env.Pid;
            case 110: // getppid
                return 1;
            case 60:  // exit
            case 231: // exit_group
                throw new LinuxExitException(unchecked((int)a1));
            case 63: { // uname(buf)
                mem.FillBytes(a1, 0, 390);
                mem.WriteAsciiZBounded(a1 + 0, "Linux", 65);
                mem.WriteAsciiZBounded(a1 + 65, "yggdrasil", 65);
                mem.WriteAsciiZBounded(a1 + 130, "6.6.0-yggdrasil", 65);
                mem.WriteAsciiZBounded(a1 + 195, "#1 YggdrasilOS Linux ELF64 Sandbox", 65);
                mem.WriteAsciiZBounded(a1 + 260, "x86_64", 65);
                mem.WriteAsciiZBounded(a1 + 325, "localdomain", 65);
                return 0;
            }
            case 72: { // fcntl(fd, cmd, arg)
                int fd = unchecked((int)a1);
                if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) { return EBADF; }
                return (int)a2 switch {
                    0 => env.AllocFd(e, Math.Max(3, unchecked((int)a3))), // F_DUPFD
                    1 => 0,                                               // F_GETFD
                    2 => 0,                                               // F_SETFD
                    3 => e.Flags,                                         // F_GETFL
                    4 => SetFdFlags(e, (uint)a3),                         // F_SETFL
                    _ => 0,
                };
            }
            case 76: // truncate(path, length)
                return SysTruncatePath(env, mem.ReadAsciiZ(a1), unchecked((long)a2));
            case 77: // ftruncate(fd, length)
                return SysFtruncate(env, unchecked((int)a1), unchecked((long)a2));
            case 78: // getdents (32-bit dirent)
            case 217: // getdents64
                return SysGetDents64(env, unchecked((int)a1), a2, unchecked((int)a3));
            case 79: { // getcwd(buf, size)
                int size = unchecked((int)a2);
                byte[] utf8 = Encoding.UTF8.GetBytes(env.Cwd);
                if (utf8.Length + 1 > size) { return ERANGE; }
                mem.WriteBytes(a1, utf8, 0, utf8.Length);
                mem.WriteU8(a1 + (ulong)utf8.Length, 0);
                return utf8.Length + 1;
            }
            case 80: // chdir(path)
                return SysChdir(env, mem.ReadAsciiZ(a1));
            case 81: { // fchdir(fd)
                if (!env.Fds.TryGetValue(unchecked((int)a1), out LinuxFdEntry? e) || e is null) { return EBADF; }
                env.Cwd = e.PosixPath;
                return 0;
            }
            case 82: // rename(old, new)
                return SysRenameAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a2));
            case 83: // mkdir(path, mode)
                return SysMkdirAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1));
            case 84: // rmdir(path)
                return SysUnlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), isDir: true);
            case 87: // unlink(path)
                return SysUnlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), isDir: false);
            case 89: // readlink(path, buf, bufsiz)
                return SysReadlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), a2, unchecked((int)a3));
            case 95: { // umask(mask)
                uint prev = env.Umask;
                env.Umask = (uint)a1 & 0x1FFu;
                return prev;
            }
            case 96: { // gettimeofday(tv, tz)
                ulong ms = env.GetCurrentEpochMs();
                if (a1 != 0) {
                    mem.WriteU64(a1 + 0, ms / 1000UL);
                    mem.WriteU64(a1 + 8, (ms % 1000UL) * 1000UL);
                }
                return 0;
            }
            case 99: { // sysinfo(info)
                mem.FillBytes(a1, 0, 112);
                ulong upSec = Math.Max(1UL, (env.GetCurrentEpochMs() - env.StartEpochMs) / 1000UL);
                mem.WriteU64(a1 + 0, upSec);               // uptime
                mem.WriteU64(a1 + 32, 512UL * 1024 * 1024);// totalram
                mem.WriteU64(a1 + 40, 256UL * 1024 * 1024);// freeram
                mem.WriteU16(a1 + 80, 1);                  // procs
                mem.WriteU32(a1 + 104, 1);                 // mem_unit
                return 0;
            }
            case 102: // getuid
            case 104: // getgid
            case 107: // geteuid
            case 108: // getegid
                return 1000;
            case 158: { // arch_prctl(code, addr)
                return unchecked((int)a1) switch {
                    ArchSetFs => SetFs(mem, a2),
                    ArchGetFs => GetFs(mem, a2),
                    ArchSetGs => SetGs(mem, a2),
                    ArchGetGs => GetGs(mem, a2),
                    _ => EINVAL,
                };
            }
            case 201: { // time(tloc)
                ulong sec = env.GetCurrentEpochMs() / 1000UL;
                if (a1 != 0) { mem.WriteU64(a1, sec); }
                return unchecked((long)sec);
            }
            case 218: // set_tid_address(tidptr)
                return env.Pid;
            case 228: { // clock_gettime(clk_id, tp)
                ulong ms = env.GetCurrentEpochMs();
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, ms / 1000UL);
                    mem.WriteU64(a2 + 8, (ms % 1000UL) * 1_000_000UL);
                }
                return 0;
            }
            case 229: // clock_getres
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, 0);
                    mem.WriteU64(a2 + 8, 1_000_000UL);
                }
                return 0;
            case 257: // openat(dirfd, path, flags, mode)
                return SysOpenAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), (uint)a3);
            case 258: // mkdirat(dirfd, path, mode)
                return SysMkdirAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2));
            case 262: // newfstatat(dirfd, path, statbuf, flags)
                return SysStatPath(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3);
            case 263: // unlinkat(dirfd, path, flags)
                return SysUnlinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), (a3 & 0x200UL) != 0);
            case 264: // renameat(olddirfd, oldpath, newdirfd, newpath)
                return SysRenameAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), unchecked((int)a3), mem.ReadAsciiZ(a4));
            case 267: // readlinkat(dirfd, path, buf, bufsiz)
                return SysReadlinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3, unchecked((int)a4));
            case 269: // faccessat(dirfd, path, mode, flags)
                return SysAccess(env, unchecked((int)a1), mem.ReadAsciiZ(a2));
            case 302: // prlimit64
                if (a4 != 0) {
                    mem.WriteU64(a4 + 0, ulong.MaxValue);
                    mem.WriteU64(a4 + 8, ulong.MaxValue);
                }
                return 0;
            case 318: { // getrandom(buf, buflen, flags)
                int len = Math.Clamp(unchecked((int)a2), 0, 65536);
                for (int i = 0; i < len; i++) { mem.WriteU8(a1 + (ulong)i, (byte)env.NextRandomU32()); }
                return len;
            }
            case 332: { // statx(dirfd, path, flags, mask, buf)
                string p = mem.ReadAsciiZ(a2);
                return SysStatx(env, unchecked((int)a1), p, a5);
            }

            // --- Wave E: Extra high-frequency Linux syscalls ---
            case 41: // socket (offline)
                return -97; // -EAFNOSUPPORT
            case 42: // connect (offline)
                return -101; // -ENETUNREACH
            case 61: // wait4
            case 247: // waitid
                return -10; // -ECHILD
            case 92: // chown
            case 93: // fchown
            case 94: // lchown
            case 140: // getpriority
            case 141: // setpriority
            case 160: // setrlimit
            case 162: // sync
            case 260: // fchownat
            case 268: // fchmodat
            case 270: // pselect6
            case 271: // ppoll
            case 280: // utimensat
            case 324: // membarrier
                return 0;
            case 97: // getrlimit
                if (a2 != 0) {
                    mem.WriteU64(a2 + 0, ulong.MaxValue);
                    mem.WriteU64(a2 + 8, ulong.MaxValue);
                }
                return 0;
            case 98: // getrusage
                if (a2 != 0) { mem.FillBytes(a2, 0, 144); }
                return 0;
            case 100: // times
                if (a1 != 0) { mem.FillBytes(a1, 0, 32); }
                return (long)((env.GetCurrentEpochMs() - env.StartEpochMs) / 10UL);
            case 105: // setuid
            case 106: // setgid
            case 112: // setsid
            case 113: // setreuid
            case 114: // setregid
            case 117: // setresuid
            case 119: // setresgid
            case 121: // getpgid
            case 124: // getsid
                return 0;
            case 115: // getgroups
                if (a1 > 0 && a2 != 0) { mem.WriteU32(a2, 1000u); return 1; }
                return 1;
            case 137: // statfs
            case 138: // fstatfs
                if (a2 != 0) {
                    mem.FillBytes(a2, 0, 120);
                    mem.WriteU64(a2 + 0, 0x4D44UL);      // MSDOS/FAT32 magic
                    mem.WriteU64(a2 + 8, 4096UL);        // f_bsize
                    mem.WriteU64(a2 + 16, 262144UL);     // f_blocks (1 GiB)
                    mem.WriteU64(a2 + 24, 131072UL);     // f_bfree (512 MiB)
                    mem.WriteU64(a2 + 32, 131072UL);     // f_bavail
                    mem.WriteU64(a2 + 40, 65536UL);      // f_files
                    mem.WriteU64(a2 + 48, 32768UL);      // f_ffree
                    mem.WriteU64(a2 + 64, 255UL);        // f_namelen
                    mem.WriteU64(a2 + 72, 4096UL);       // f_frsize
                }
                return 0;
            case 157: { // prctl(option, arg2, ...)
                int opt = unchecked((int)a1);
                if (opt == 15) { // PR_SET_NAME
                    env.CommName = mem.ReadAsciiZ(a2, 16);
                    return 0;
                }
                if (opt == 16) { // PR_GET_NAME
                    mem.WriteAsciiZBounded(a2, env.CommName, 16);
                    return 0;
                }
                return 0;
            }
            case 161: // chroot
                return -1; // -EPERM
            case 177: // getxattr
            case 190: // listxattr
                return -61; // -ENODATA
            case 200: // tkill
            case 234: // tgkill
                return -3; // -ESRCH
            case 309: // getcpu
                if (a1 != 0) { mem.WriteU32(a1, 0u); }
                if (a2 != 0) { mem.WriteU32(a2, 0u); }
                return 0;
            case 319: { // memfd_create(name, flags)
                string name = mem.ReadAsciiZ(a1);
                LinuxPipeBuffer buf = new();
                return env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, $"memfd:{name}", canRead: true, canWrite: true, pipe: buf));
            }
            case 436: { // close_range(first, last, flags)
                uint first = (uint)a1;
                uint last = (uint)a2;
                List<int> toRemove = new();
                foreach (int fd in env.Fds.Keys) {
                    if ((uint)fd >= first && (uint)fd <= last) { toRemove.Add(fd); }
                }
                for (int i = 0; i < toRemove.Count; i++) { env.Fds.Remove(toRemove[i]); }
                return 0;
            }

            // --- Wave F: High-frequency Linux I/O & runtime syscalls ---
            case 40: // sendfile(out_fd, in_fd, offset, count)
            case 326: { // copy_file_range(fd_in, off_in, fd_out, off_out, len, flags)
                int inFd = nr == 40 ? unchecked((int)a2) : unchecked((int)a1);
                int outFd = nr == 40 ? unchecked((int)a1) : unchecked((int)a3);
                ulong offInPtr = nr == 40 ? a3 : a2;
                ulong offOutPtr = nr == 40 ? 0UL : a4;
                int count = Math.Clamp(nr == 40 ? unchecked((int)a4) : unchecked((int)a5), 0, LinuxSandboxEnvironment.MaxFileBytes);
                if (!env.Fds.TryGetValue(inFd, out LinuxFdEntry? src) || src is null || !src.CanRead) { return EBADF; }
                if (!env.Fds.TryGetValue(outFd, out LinuxFdEntry? dst) || dst is null || !dst.CanWrite) { return EBADF; }
                long inOff = offInPtr != 0 ? unchecked((long)mem.ReadU64(offInPtr)) : -1;
                long outOff = offOutPtr != 0 ? unchecked((long)mem.ReadU64(offOutPtr)) : -1;
                ulong tmp = mem.AllocateHeap(Math.Max(16, count), false);
                if (tmp == 0) { return ENOMEM; }
                long read = SysRead(env, inFd, tmp, count, inOff);
                if (read <= 0) { return read; }
                long written = SysWrite(env, outFd, tmp, (int)read, outOff);
                if (written > 0) {
                    if (offInPtr != 0) { mem.WriteU64(offInPtr, unchecked((ulong)(inOff + written))); }
                    if (offOutPtr != 0) { mem.WriteU64(offOutPtr, unchecked((ulong)(outOff + written))); }
                }
                return written;
            }
            case 149: // mlock
            case 150: // munlock
            case 151: // mlockall
            case 152: // munlockall
            case 221: // fadvise64
            case 233: // epoll_ctl
            case 232: // epoll_wait
            case 281: // epoll_pwait
            case 306: // syncfs
            case 325: // mlock2
            case 441: // epoll_pwait2
                return 0;
            case 202: // futex
                return 0;
            case 213: // epoll_create
            case 291: // epoll_create1
            case 254: // inotify_init
            case 294: // inotify_init1
            case 284: // eventfd
            case 290: { // eventfd2
                LinuxPipeBuffer buf = new();
                return env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, "anon_inode:", canRead: true, canWrite: true, pipe: buf));
            }
            case 255: // inotify_add_watch
                return 1;
            case 256: // inotify_rm_watch
                return 0;
            case 307: // sendmmsg
            case 299: // recvmmsg
                return -88; // -ENOTSOCK
            case 316: // renameat2
                return SysRenameAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), unchecked((int)a3), mem.ReadAsciiZ(a4));
            case 437: // openat2
                return SysOpenAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3 != 0 ? (uint)mem.ReadU64(a3) : 0u);
            case 439: // faccessat2
                return SysAccess(env, unchecked((int)a1), mem.ReadAsciiZ(a2));

            // --- Wave G: Scheduling, links, fallocate, affinity, personality ---
            case 73:  // flock
            case 132: // utime
            case 135: // personality (0 = PER_LINUX)
            case 142: // sched_setparam
            case 143: // sched_getparam
            case 144: // sched_setscheduler
            case 145: // sched_getscheduler
            case 203: // sched_setaffinity
            case 235: // utimes
            case 237: // mbind
            case 238: // set_mempolicy
            case 239: // get_mempolicy
            case 261: // futimesat
            case 285: // fallocate
                return 0;
            case 146: // sched_get_priority_max
                return 99;
            case 147: // sched_get_priority_min
                return 1;
            case 204: // sched_getaffinity(pid, cpusetsize, mask)
                if (a3 != 0 && a2 >= 8) {
                    mem.FillBytes(a3, 0, Math.Min(unchecked((int)a2), 128));
                    mem.WriteU64(a3, 1UL); // CPU 0 online
                    return 8;
                }
                return EINVAL;
            case 86:  // link(old, new)
                return SysLinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a2));
            case 265: // linkat(olddirfd, old, newdirfd, new, flags)
                return SysLinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), unchecked((int)a3), mem.ReadAsciiZ(a4));
            case 272: // unshare
                return -1; // -EPERM
            case 327: { // preadv2
                ulong[] fwd = new ulong[16];
                fwd[X64CpuEmulator.RAX] = 19;
                fwd[X64CpuEmulator.RDI] = a1;
                fwd[X64CpuEmulator.RSI] = a2;
                fwd[X64CpuEmulator.RDX] = a3;
                return Dispatch(env, fwd);
            }
            case 328: { // pwritev2
                ulong[] fwd = new ulong[16];
                fwd[X64CpuEmulator.RAX] = 20;
                fwd[X64CpuEmulator.RDI] = a1;
                fwd[X64CpuEmulator.RSI] = a2;
                fwd[X64CpuEmulator.RDX] = a3;
                return Dispatch(env, fwd);
            }
            case 434: // pidfd_open
                return ENOSYS;

            default:
                return ENOSYS;
        }
    }

    private static long SetFs(X64VirtualMemory mem, ulong addr) { mem.FsBase = addr; return 0; }
    private static long GetFs(X64VirtualMemory mem, ulong outPtr) { if (outPtr != 0) { mem.WriteU64(outPtr, mem.FsBase); } return 0; }
    private static long SetGs(X64VirtualMemory mem, ulong addr) { mem.GsBase = addr; return 0; }
    private static long GetGs(X64VirtualMemory mem, ulong outPtr) { if (outPtr != 0) { mem.WriteU64(outPtr, mem.GsBase); } return 0; }
    private static long SetFdFlags(LinuxFdEntry e, uint flags) { e.Flags = flags; return 0; }

    private static long SysRead(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count, long preadOffset) {
        if (count < 0 || count > LinuxSandboxEnvironment.MaxFileBytes) { return EINVAL; }
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanRead) { return EBADF; }

        switch (e.Kind) {
            case LinuxFdKind.Stdin:
                return 0;
            case LinuxFdKind.VirtualFile: {
                if (e.PosixPath == "/dev/null") { return 0; }
                if (e.PosixPath == "/dev/zero") { env.Memory.FillBytes(bufPtr, 0, count); return count; }
                if (e.PosixPath == "/dev/urandom" || e.PosixPath == "/dev/random") {
                    for (int i = 0; i < count; i++) { env.Memory.WriteU8(bufPtr + (ulong)i, (byte)env.NextRandomU32()); }
                    return count;
                }
                byte[] src = e.VirtualBytes ?? Array.Empty<byte>();
                int pos = preadOffset >= 0 ? (int)Math.Min(preadOffset, src.Length) : e.Position;
                int avail = Math.Max(0, src.Length - pos);
                int take = Math.Min(count, avail);
                if (take > 0) {
                    env.Memory.WriteBytes(bufPtr, src, pos, take);
                    if (preadOffset < 0) { e.Position += take; }
                }
                return take;
            }
            case LinuxFdKind.PipeRead: {
                if (e.Pipe is null || e.Pipe.Data.Count == 0) { return 0; }
                int take = Math.Min(count, e.Pipe.Data.Count);
                byte[] chunk = new byte[take];
                e.Pipe.Data.CopyTo(0, chunk, 0, take);
                e.Pipe.Data.RemoveRange(0, take);
                env.Memory.WriteBytes(bufPtr, chunk, 0, take);
                return take;
            }
            case LinuxFdKind.RegularFile: {
                try {
                    if (!env.FileSystem.FileExists(e.HostPath)) { return ENOENT; }
                    byte[] all = env.FileSystem.ReadAllBytes(e.HostPath);
                    int pos = preadOffset >= 0 ? (int)Math.Min(preadOffset, all.Length) : e.Position;
                    int avail = Math.Max(0, all.Length - pos);
                    int take = Math.Min(count, avail);
                    if (take > 0) {
                        env.Memory.WriteBytes(bufPtr, all, pos, take);
                        if (preadOffset < 0) { e.Position += take; }
                    }
                    return take;
                } catch (IOException) {
                    return EACCES;
                }
            }
            default:
                return EISDIR;
        }
    }

    private static long SysWrite(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count, long pwriteOffset) {
        if (count < 0 || count > LinuxSandboxEnvironment.MaxFileBytes) { return EINVAL; }
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanWrite) { return EBADF; }
        byte[] data = env.Memory.ReadBytes(bufPtr, count);

        switch (e.Kind) {
            case LinuxFdKind.Stdout:
                env.AppendStdout(Encoding.UTF8.GetString(data));
                return count;
            case LinuxFdKind.Stderr:
                env.AppendStderr(Encoding.UTF8.GetString(data));
                return count;
            case LinuxFdKind.VirtualFile:
                return count; // /dev/null discards
            case LinuxFdKind.PipeWrite:
            case LinuxFdKind.PipeRead:
                if (e.Pipe is not null && e.Pipe.Data.Count + data.Length <= LinuxSandboxEnvironment.MaxFileBytes) {
                    e.Pipe.Data.AddRange(data);
                }
                return count;
            case LinuxFdKind.RegularFile: {
                try {
                    byte[] existing = env.FileSystem.FileExists(e.HostPath)
                        ? env.FileSystem.ReadAllBytes(e.HostPath)
                        : Array.Empty<byte>();
                    int pos = pwriteOffset >= 0 ? (int)pwriteOffset : ((e.Flags & O_APPEND) != 0 ? existing.Length : e.Position);
                    int newLen = Math.Max(existing.Length, pos + data.Length);
                    if (newLen > LinuxSandboxEnvironment.MaxFileBytes) { return ENOMEM; }
                    byte[] updated = new byte[newLen];
                    if (existing.Length > 0) { Array.Copy(existing, 0, updated, 0, existing.Length); }
                    if (data.Length > 0) { Array.Copy(data, 0, updated, pos, data.Length); }
                    env.FileSystem.WriteAllBytes(e.HostPath, updated);
                    if (pwriteOffset < 0) { e.Position = pos + data.Length; }
                    return data.Length;
                } catch (IOException) {
                    return EACCES;
                }
            }
            default:
                return EBADF;
        }
    }

    private static long SysOpenAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, uint flags) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        uint accMode = flags & O_ACCMODE;
        bool canRead = accMode == 0 || accMode == O_RDWR;
        bool canWrite = accMode == O_WRONLY || accMode == O_RDWR;

        if (env.TryGetVirtualFile(posix, out byte[] vBytes, out _)) {
            return env.AllocFd(new LinuxFdEntry(LinuxFdKind.VirtualFile, posix, canRead: canRead, canWrite: canWrite, virtualBytes: vBytes) { Flags = flags });
        }

        if (!env.TryResolveRootfsPath(posix, canWrite, out string hostPath)) {
            return EACCES;
        }

        bool isDir = env.FileSystem.DirectoryExists(hostPath);
        bool isFile = !isDir && env.FileSystem.FileExists(hostPath);

        if ((flags & O_DIRECTORY) != 0 || isDir) {
            if (!isDir && (posix == "/")) {
                env.FileSystem.EnsureDirectory(hostPath);
                isDir = true;
            }
            if (!isDir) { return ENOTDIR; }
            return env.AllocFd(new LinuxFdEntry(LinuxFdKind.Directory, posix, hostPath, canRead: true, canWrite: false) { Flags = flags });
        }

        if ((flags & O_CREAT) != 0 && (flags & O_EXCL) != 0 && isFile) {
            return EEXIST;
        }
        if (!isFile) {
            if ((flags & O_CREAT) == 0) { return ENOENT; }
            try {
                string parent = LinuxSandboxEnvironment.GetParentDirectory(hostPath);
                if (parent.Length > 0) { env.FileSystem.EnsureDirectory(parent); }
                env.FileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
            } catch (IOException) {
                return EACCES;
            }
        } else if (canWrite && (flags & O_TRUNC) != 0) {
            try {
                env.FileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
            } catch (IOException) {
                return EACCES;
            }
        }

        return env.AllocFd(new LinuxFdEntry(LinuxFdKind.RegularFile, posix, hostPath, canRead, canWrite) { Flags = flags });
    }

    private static long SysClose(LinuxSandboxEnvironment env, int fd) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) { return EBADF; }
        if (e.Kind == LinuxFdKind.PipeWrite && e.Pipe is not null) { e.Pipe.WriteClosed = true; }
        env.Fds.Remove(fd);
        return 0;
    }

    private static long SysLseek(LinuxSandboxEnvironment env, int fd, long offset, int whence) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) { return EBADF; }
        long len = e.Kind switch {
            LinuxFdKind.RegularFile => env.FileSystem.FileExists(e.HostPath) ? env.FileSystem.GetFileLength(e.HostPath) : 0,
            LinuxFdKind.VirtualFile => e.VirtualBytes?.Length ?? 0,
            _ => 0,
        };
        long next = whence switch {
            0 => offset,
            1 => e.Position + offset,
            2 => len + offset,
            _ => -1,
        };
        if (next < 0) { return EINVAL; }
        e.Position = (int)Math.Min(next, int.MaxValue);
        return e.Position;
    }

    private static long SysStatPath(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong statPtr) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (env.TryGetVirtualFile(posix, out byte[] vBytes, out bool isChar)) {
            WriteStat64(env.Memory, statPtr, isChar ? 0x21B6u : 0x8124u, vBytes.Length, 100UL, env.GetCurrentEpochMs());
            return 0;
        }
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) { return EACCES; }
        if (posix == "/" || env.FileSystem.DirectoryExists(hostPath)) {
            WriteStat64(env.Memory, statPtr, 0x41EDu, 4096, 1UL, env.GetCurrentEpochMs());
            return 0;
        }
        if (env.FileSystem.FileExists(hostPath)) {
            long sz = env.FileSystem.GetFileLength(hostPath);
            WriteStat64(env.Memory, statPtr, 0x81A4u, sz, (ulong)posix.GetHashCode() & 0xFFFFUL, env.GetCurrentEpochMs());
            return 0;
        }
        return ENOENT;
    }

    private static long SysFstat(LinuxSandboxEnvironment env, int fd, ulong statPtr) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) { return EBADF; }
        switch (e.Kind) {
            case LinuxFdKind.Stdin:
            case LinuxFdKind.Stdout:
            case LinuxFdKind.Stderr:
                WriteStat64(env.Memory, statPtr, 0x2190u, 0, (ulong)fd + 1UL, env.GetCurrentEpochMs());
                return 0;
            case LinuxFdKind.Directory:
                WriteStat64(env.Memory, statPtr, 0x41EDu, 4096, (ulong)fd + 10UL, env.GetCurrentEpochMs());
                return 0;
            case LinuxFdKind.VirtualFile:
                WriteStat64(env.Memory, statPtr, 0x8124u, e.VirtualBytes?.Length ?? 0, (ulong)fd + 20UL, env.GetCurrentEpochMs());
                return 0;
            case LinuxFdKind.RegularFile: {
                long sz = env.FileSystem.FileExists(e.HostPath) ? env.FileSystem.GetFileLength(e.HostPath) : 0;
                WriteStat64(env.Memory, statPtr, 0x81A4u, sz, (ulong)fd + 30UL, env.GetCurrentEpochMs());
                return 0;
            }
            default:
                WriteStat64(env.Memory, statPtr, 0x1180u, 0, (ulong)fd + 40UL, env.GetCurrentEpochMs());
                return 0;
        }
    }

    private static long SysStatx(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong statxPtr) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        uint mode;
        long size;
        if (env.TryGetVirtualFile(posix, out byte[] vBytes, out bool isChar)) {
            mode = isChar ? 0x21B6u : 0x8124u;
            size = vBytes.Length;
        } else if (env.TryResolveRootfsPath(posix, false, out string hostPath) && (posix == "/" || env.FileSystem.DirectoryExists(hostPath))) {
            mode = 0x41EDu;
            size = 4096;
        } else if (env.TryResolveRootfsPath(posix, false, out hostPath) && env.FileSystem.FileExists(hostPath)) {
            mode = 0x81A4u;
            size = env.FileSystem.GetFileLength(hostPath);
        } else {
            return ENOENT;
        }
        X64VirtualMemory mem = env.Memory;
        mem.FillBytes(statxPtr, 0, 256);
        mem.WriteU32(statxPtr + 0x00, 0x7FFu); // STATX_BASIC_STATS
        mem.WriteU32(statxPtr + 0x04, 4096u);
        mem.WriteU32(statxPtr + 0x10, 1u);
        mem.WriteU32(statxPtr + 0x14, 1000u);
        mem.WriteU32(statxPtr + 0x18, 1000u);
        mem.WriteU16(statxPtr + 0x1C, (ushort)mode);
        mem.WriteU64(statxPtr + 0x20, 1UL);
        mem.WriteU64(statxPtr + 0x28, unchecked((ulong)size));
        mem.WriteU64(statxPtr + 0x30, unchecked((ulong)((size + 511) / 512)));
        return 0;
    }

    private static void WriteStat64(X64VirtualMemory mem, ulong addr, uint mode, long size, ulong ino, ulong epochMs) {
        mem.FillBytes(addr, 0, 144);
        mem.WriteU64(addr + 0x00, 1UL); // st_dev
        mem.WriteU64(addr + 0x08, ino);
        mem.WriteU64(addr + 0x10, 1UL); // st_nlink
        mem.WriteU32(addr + 0x18, mode);
        mem.WriteU32(addr + 0x1C, 1000u); // st_uid
        mem.WriteU32(addr + 0x20, 1000u); // st_gid
        mem.WriteU64(addr + 0x30, unchecked((ulong)size));
        mem.WriteU64(addr + 0x38, 4096UL);
        mem.WriteU64(addr + 0x40, unchecked((ulong)((size + 511) / 512)));
        ulong sec = epochMs / 1000UL;
        mem.WriteU64(addr + 0x48, sec);
        mem.WriteU64(addr + 0x58, sec);
        mem.WriteU64(addr + 0x68, sec);
    }

    private static long SysGetDents64(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || e.Kind != LinuxFdKind.Directory) {
            return ENOTDIR;
        }
        List<(string Name, byte Type)> items = new() { (".", 4), ("..", 4) };
        try {
            if (env.FileSystem.DirectoryExists(e.HostPath)) {
                string[] dirs = env.FileSystem.GetDirectories(e.HostPath, "*");
                for (int i = 0; i < dirs.Length; i++) { items.Add((ExtractBaseName(dirs[i]), 4)); }
                string[] files = env.FileSystem.GetFiles(e.HostPath, "*");
                for (int i = 0; i < files.Length; i++) { items.Add((ExtractBaseName(files[i]), 8)); }
            }
        } catch (IOException) { }

        int written = 0;
        while (e.DirCursor < items.Count) {
            (string name, byte dtype) = items[e.DirCursor];
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            int reclen = (19 + nameBytes.Length + 1 + 7) & ~7;
            if (written + reclen > count) {
                break;
            }
            ulong entryAddr = bufPtr + (ulong)written;
            env.Memory.FillBytes(entryAddr, 0, reclen);
            env.Memory.WriteU64(entryAddr + 0, (ulong)(e.DirCursor + 1));
            env.Memory.WriteU64(entryAddr + 8, (ulong)(e.DirCursor + 1));
            env.Memory.WriteU16(entryAddr + 16, (ushort)reclen);
            env.Memory.WriteU8(entryAddr + 18, dtype);
            env.Memory.WriteBytes(entryAddr + 19, nameBytes, 0, nameBytes.Length);
            env.Memory.WriteU8(entryAddr + 19 + (ulong)nameBytes.Length, 0);
            written += reclen;
            e.DirCursor++;
        }
        return written;
    }

    private static long SysAccess(LinuxSandboxEnvironment env, int dirFd, string rawPath) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (env.TryGetVirtualFile(posix, out _, out _)) { return 0; }
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) { return EACCES; }
        return (posix == "/" || env.FileSystem.FileExists(hostPath) || env.FileSystem.DirectoryExists(hostPath)) ? 0 : ENOENT;
    }

    private static long SysChdir(LinuxSandboxEnvironment env, string rawPath) {
        string posix = env.NormalizePosixPath(LinuxSandboxEnvironment.AtFdCwd, rawPath);
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) { return EACCES; }
        if (posix == "/" || env.FileSystem.DirectoryExists(hostPath)) {
            env.Cwd = posix;
            return 0;
        }
        return ENOENT;
    }

    private static long SysMkdirAt(LinuxSandboxEnvironment env, int dirFd, string rawPath) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath)) { return EACCES; }
        try {
            env.FileSystem.EnsureDirectory(hostPath);
            return 0;
        } catch (IOException) {
            return EACCES;
        }
    }

    private static long SysUnlinkAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, bool isDir) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath)) { return EACCES; }
        try {
            if (isDir) {
                env.FileSystem.DeleteDirectory(hostPath, recursive: false);
                return 0;
            }
            if (env.FileSystem.FileExists(hostPath)) {
                env.FileSystem.DeleteFile(hostPath);
                return 0;
            }
            return ENOENT;
        } catch (IOException) {
            return EACCES;
        }
    }

    private static long SysRenameAt(LinuxSandboxEnvironment env, int oldDirFd, string oldRaw, int newDirFd, string newRaw) {
        string oldPosix = env.NormalizePosixPath(oldDirFd, oldRaw);
        string newPosix = env.NormalizePosixPath(newDirFd, newRaw);
        if (!env.TryResolveRootfsPath(oldPosix, true, out string hOld)
            || !env.TryResolveRootfsPath(newPosix, true, out string hNew)) {
            return EACCES;
        }
        try {
            env.FileSystem.MoveFile(hOld, hNew, overwrite: true);
            return 0;
        } catch (IOException) {
            return ENOENT;
        }
    }

    private static long SysLinkAt(LinuxSandboxEnvironment env, int oldDirFd, string oldRaw, int newDirFd, string newRaw) {
        string oldPosix = env.NormalizePosixPath(oldDirFd, oldRaw);
        string newPosix = env.NormalizePosixPath(newDirFd, newRaw);
        if (!env.TryResolveRootfsPath(oldPosix, false, out string hOld)
            || !env.TryResolveRootfsPath(newPosix, true, out string hNew)) {
            return EACCES;
        }
        try {
            if (!env.FileSystem.FileExists(hOld)) { return ENOENT; }
            string parent = LinuxSandboxEnvironment.GetParentDirectory(hNew);
            if (parent.Length > 0) { env.FileSystem.EnsureDirectory(parent); }
            env.FileSystem.CopyFile(hOld, hNew, overwrite: false);
            return 0;
        } catch (IOException) {
            return EEXIST;
        }
    }

    private static long SysReadlinkAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong bufPtr, int bufSize) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (posix == "/proc/self/exe") {
            byte[] utf8 = Encoding.UTF8.GetBytes(env.ExecutablePosixPath);
            int take = Math.Min(utf8.Length, Math.Max(0, bufSize));
            if (take > 0) { env.Memory.WriteBytes(bufPtr, utf8, 0, take); }
            return take;
        }
        return EINVAL;
    }

    private static long SysTruncatePath(LinuxSandboxEnvironment env, string rawPath, long length) {
        string posix = env.NormalizePosixPath(LinuxSandboxEnvironment.AtFdCwd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath) || !env.FileSystem.FileExists(hostPath)) {
            return ENOENT;
        }
        return TrimHostFile(env, hostPath, length);
    }

    private static long SysFtruncate(LinuxSandboxEnvironment env, int fd, long length) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanWrite || e.Kind != LinuxFdKind.RegularFile) {
            return EBADF;
        }
        return TrimHostFile(env, e.HostPath, length);
    }

    private static long TrimHostFile(LinuxSandboxEnvironment env, string hostPath, long length) {
        if (length < 0 || length > LinuxSandboxEnvironment.MaxFileBytes) { return EINVAL; }
        try {
            byte[] existing = env.FileSystem.ReadAllBytes(hostPath);
            byte[] updated = new byte[(int)length];
            Array.Copy(existing, 0, updated, 0, Math.Min(existing.Length, updated.Length));
            env.FileSystem.WriteAllBytes(hostPath, updated);
            return 0;
        } catch (IOException) {
            return EACCES;
        }
    }

    private static string ExtractBaseName(string path) {
        string n = path.Replace('/', '\\').TrimEnd('\\');
        int idx = n.LastIndexOf('\\');
        return idx >= 0 ? n.Substring(idx + 1) : n;
    }
}
