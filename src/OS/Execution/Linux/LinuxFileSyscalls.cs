#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

/// <summary>
/// Dispatches Linux x86-64 filesystem, file-descriptor, pipe, and scatter-gather I/O
/// syscalls inside LinuxSandboxEnvironment.
/// </summary>
internal static class LinuxFileSyscalls {
    internal static bool TryDispatch(LinuxSandboxEnvironment env, ulong nr, ulong[] regs, out long result) {
        ulong a1 = regs[X64CpuEmulator.RDI];
        ulong a2 = regs[X64CpuEmulator.RSI];
        ulong a3 = regs[X64CpuEmulator.RDX];
        ulong a4 = regs[X64CpuEmulator.R10];
        ulong a5 = regs[X64CpuEmulator.R8];
        X64VirtualMemory mem = env.Memory;
        result = 0;

        switch (nr) {
            case 0: result = SysRead(env, unchecked((int)a1), a2, unchecked((int)a3), -1); return true;
            case 1: result = SysWrite(env, unchecked((int)a1), a2, unchecked((int)a3), -1); return true;
            case 2: result = SysOpenAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), (uint)a2); return true;
            case 3: result = SysClose(env, unchecked((int)a1)); return true;
            case 4:
            case 6: result = LinuxPathSyscalls.SysStatPath(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), a2); return true;
            case 5: result = LinuxPathSyscalls.SysFstat(env, unchecked((int)a1), a2); return true;
            case 8: result = SysLseek(env, unchecked((int)a1), unchecked((long)a2), unchecked((int)a3)); return true;
            case 16: result = 0; return true; // ioctl
            case 17: result = SysRead(env, unchecked((int)a1), a2, unchecked((int)a3), unchecked((long)a4)); return true;
            case 18: result = SysWrite(env, unchecked((int)a1), a2, unchecked((int)a3), unchecked((long)a4)); return true;
            case 19:
            case 327: result = SysReadV(env, unchecked((int)a1), a2, unchecked((int)a3)); return true;
            case 20:
            case 328: result = SysWriteV(env, unchecked((int)a1), a2, unchecked((int)a3)); return true;
            case 21: result = LinuxPathSyscalls.SysAccess(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1)); return true;
            case 22:
            case 293: result = SysPipe(env, mem, a1); return true;
            case 32: result = SysDup(env, unchecked((int)a1)); return true;
            case 33:
            case 292: result = SysDup2(env, unchecked((int)a1), unchecked((int)a2)); return true;
            case 40:
            case 326: result = SysCopyRange(env, mem, nr, a1, a2, a3, a4, a5); return true;
            case 72: result = SysFcntl(env, unchecked((int)a1), unchecked((int)a2), a3); return true;
            case 76: result = LinuxPathSyscalls.SysTruncatePath(env, mem.ReadAsciiZ(a1), unchecked((long)a2)); return true;
            case 77: result = LinuxPathSyscalls.SysFtruncate(env, unchecked((int)a1), unchecked((long)a2)); return true;
            case 78:
            case 217: result = LinuxPathSyscalls.SysGetDents64(env, unchecked((int)a1), a2, unchecked((int)a3)); return true;
            case 79: result = SysGetCwd(env, mem, a1, unchecked((int)a2)); return true;
            case 80: result = LinuxPathSyscalls.SysChdir(env, mem.ReadAsciiZ(a1)); return true;
            case 81: result = SysFchdir(env, unchecked((int)a1)); return true;
            case 82: result = LinuxPathSyscalls.SysRenameAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a2)); return true;
            case 83: result = LinuxPathSyscalls.SysMkdirAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1)); return true;
            case 84: result = LinuxPathSyscalls.SysUnlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), isDir: true); return true;
            case 86: result = LinuxPathSyscalls.SysLinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a2)); return true;
            case 87: result = LinuxPathSyscalls.SysUnlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), isDir: false); return true;
            case 89: result = LinuxPathSyscalls.SysReadlinkAt(env, LinuxSandboxEnvironment.AtFdCwd, mem.ReadAsciiZ(a1), a2, unchecked((int)a3)); return true;
            case 137:
            case 138: result = LinuxPathSyscalls.SysStatFs(mem, a2); return true;
            case 213:
            case 291:
            case 254:
            case 294:
            case 284:
            case 290: result = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, "anon_inode:", canRead: true, canWrite: true, pipe: new LinuxPipeBuffer())); return true;
            case 255: result = 1; return true; // inotify_add_watch
            case 256: result = 0; return true; // inotify_rm_watch
            case 257: result = SysOpenAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), (uint)a3); return true;
            case 258: result = LinuxPathSyscalls.SysMkdirAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2)); return true;
            case 262: result = LinuxPathSyscalls.SysStatPath(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3); return true;
            case 263: result = LinuxPathSyscalls.SysUnlinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), (a3 & 0x200UL) != 0); return true;
            case 264:
            case 316: result = LinuxPathSyscalls.SysRenameAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), unchecked((int)a3), mem.ReadAsciiZ(a4)); return true;
            case 265: result = LinuxPathSyscalls.SysLinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), unchecked((int)a3), mem.ReadAsciiZ(a4)); return true;
            case 267: result = LinuxPathSyscalls.SysReadlinkAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3, unchecked((int)a4)); return true;
            case 269:
            case 439: result = LinuxPathSyscalls.SysAccess(env, unchecked((int)a1), mem.ReadAsciiZ(a2)); return true;
            case 285: result = 0; return true; // fallocate
            case 319: { // memfd_create
                string name = mem.ReadAsciiZ(a1);
                result = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, $"memfd:{name}", canRead: true, canWrite: true, pipe: new LinuxPipeBuffer()));
                return true;
            }
            case 332: result = LinuxPathSyscalls.SysStatx(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a5); return true;
            case 436: result = SysCloseRange(env, (uint)a1, (uint)a2); return true;
            case 437: result = SysOpenAt(env, unchecked((int)a1), mem.ReadAsciiZ(a2), a3 != 0 ? (uint)mem.ReadU64(a3) : 0u); return true;
            default: return false;
        }
    }

    private static long SetFdFlags(LinuxFdEntry e, uint flags) {
        e.Flags = flags;
        return 0;
    }

    private static long SysPipe(LinuxSandboxEnvironment env, X64VirtualMemory mem, ulong pipeFdPtr) {
        LinuxPipeBuffer pipe = new();
        int rfd = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeRead, "pipe:", canRead: true, canWrite: false, pipe: pipe));
        int wfd = env.AllocFd(new LinuxFdEntry(LinuxFdKind.PipeWrite, "pipe:", canRead: false, canWrite: true, pipe: pipe));
        mem.WriteU32(pipeFdPtr, (uint)rfd);
        mem.WriteU32(pipeFdPtr + 4, (uint)wfd);
        return 0;
    }

    private static long SysDup(LinuxSandboxEnvironment env, int oldFd) {
        if (!env.Fds.TryGetValue(oldFd, out LinuxFdEntry? src) || src is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
        return env.AllocFd(src);
    }

    private static long SysDup2(LinuxSandboxEnvironment env, int oldFd, int newFd) {
        if (!env.Fds.TryGetValue(oldFd, out LinuxFdEntry? src) || src is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
        if (newFd < 0 || newFd > 1024) {
            return LinuxSyscallDispatcher.EBADF;
        }
        env.Fds[newFd] = src;
        return newFd;
    }

    private static long SysFcntl(LinuxSandboxEnvironment env, int fd, int cmd, ulong arg) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
        return cmd switch {
            0 => env.AllocFd(e, Math.Max(3, unchecked((int)arg))),
            1 => 0,
            2 => 0,
            3 => e.Flags,
            4 => SetFdFlags(e, (uint)arg),
            _ => 0,
        };
    }

    private static long SysGetCwd(LinuxSandboxEnvironment env, X64VirtualMemory mem, ulong bufPtr, int size) {
        byte[] utf8 = Encoding.UTF8.GetBytes(env.Cwd);
        if (utf8.Length + 1 > size) {
            return LinuxSyscallDispatcher.ERANGE;
        }
        mem.WriteBytes(bufPtr, utf8, 0, utf8.Length);
        mem.WriteU8(bufPtr + (ulong)utf8.Length, 0);
        return utf8.Length + 1;
    }

    private static long SysFchdir(LinuxSandboxEnvironment env, int fd) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
        env.Cwd = e.PosixPath;
        return 0;
    }

    private static long SysCloseRange(LinuxSandboxEnvironment env, uint first, uint last) {
        List<int> toRemove = new();
        foreach (int fd in env.Fds.Keys) {
            if ((uint)fd >= first && (uint)fd <= last) {
                toRemove.Add(fd);
            }
        }
        for (int i = 0; i < toRemove.Count; i++) {
            env.Fds.Remove(toRemove[i]);
        }
        return 0;
    }

    private static long SysReadV(LinuxSandboxEnvironment env, int fd, ulong iovPtr, int iovCount) {
        long total = 0;
        int cnt = Math.Clamp(iovCount, 0, 1024);
        for (int i = 0; i < cnt; i++) {
            ulong basePtr = env.Memory.ReadU64(iovPtr + (ulong)(i * 16));
            int len = unchecked((int)env.Memory.ReadU64(iovPtr + (ulong)(i * 16 + 8)));
            if (len <= 0) { continue; }
            long r = SysRead(env, fd, basePtr, len, -1);
            if (r < 0) { return total > 0 ? total : r; }
            total += r;
            if (r < len) { break; }
        }
        return total;
    }

    private static long SysWriteV(LinuxSandboxEnvironment env, int fd, ulong iovPtr, int iovCount) {
        long total = 0;
        int cnt = Math.Clamp(iovCount, 0, 1024);
        for (int i = 0; i < cnt; i++) {
            ulong basePtr = env.Memory.ReadU64(iovPtr + (ulong)(i * 16));
            int len = unchecked((int)env.Memory.ReadU64(iovPtr + (ulong)(i * 16 + 8)));
            if (len <= 0) { continue; }
            long w = SysWrite(env, fd, basePtr, len, -1);
            if (w < 0) { return total > 0 ? total : w; }
            total += w;
        }
        return total;
    }

    private static long SysCopyRange(LinuxSandboxEnvironment env, X64VirtualMemory mem, ulong nr, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5) {
        int inFd = nr == 40 ? unchecked((int)a2) : unchecked((int)a1);
        int outFd = nr == 40 ? unchecked((int)a1) : unchecked((int)a3);
        ulong offInPtr = nr == 40 ? a3 : a2;
        ulong offOutPtr = nr == 40 ? 0UL : a4;
        int count = Math.Clamp(nr == 40 ? unchecked((int)a4) : unchecked((int)a5), 0, LinuxSandboxEnvironment.MaxFileBytes);
        if (!env.Fds.TryGetValue(inFd, out LinuxFdEntry? src) || src is null || !src.CanRead) {
            return LinuxSyscallDispatcher.EBADF;
        }
        if (!env.Fds.TryGetValue(outFd, out LinuxFdEntry? dst) || dst is null || !dst.CanWrite) {
            return LinuxSyscallDispatcher.EBADF;
        }
        long inOff = offInPtr != 0 ? unchecked((long)mem.ReadU64(offInPtr)) : -1;
        long outOff = offOutPtr != 0 ? unchecked((long)mem.ReadU64(offOutPtr)) : -1;
        ulong tmp = mem.AllocateHeap(Math.Max(16, count), false);
        if (tmp == 0) {
            return LinuxSyscallDispatcher.ENOMEM;
        }
        long read = SysRead(env, inFd, tmp, count, inOff);
        if (read <= 0) {
            return read;
        }
        long written = SysWrite(env, outFd, tmp, (int)read, outOff);
        if (written > 0) {
            if (offInPtr != 0) { mem.WriteU64(offInPtr, unchecked((ulong)(inOff + written))); }
            if (offOutPtr != 0) { mem.WriteU64(offOutPtr, unchecked((ulong)(outOff + written))); }
        }
        return written;
    }

    private static long SysRead(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count, long preadOffset) {
        if (count < 0 || count > LinuxSandboxEnvironment.MaxFileBytes) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanRead) {
            return LinuxSyscallDispatcher.EBADF;
        }
        return e.Kind switch {
            LinuxFdKind.Stdin => 0,
            LinuxFdKind.VirtualFile => ReadVirtualFile(env, e, bufPtr, count, preadOffset),
            LinuxFdKind.PipeRead => ReadPipe(env.Memory, e, bufPtr, count),
            LinuxFdKind.RegularFile => ReadRegularFile(env, e, bufPtr, count, preadOffset),
            _ => LinuxSyscallDispatcher.EISDIR,
        };
    }

    private static long ReadVirtualFile(LinuxSandboxEnvironment env, LinuxFdEntry e, ulong bufPtr, int count, long preadOffset) {
        if (e.PosixPath == "/dev/null") { return 0; }
        if (e.PosixPath == "/dev/zero") { env.Memory.FillBytes(bufPtr, 0, count); return count; }
        if (e.PosixPath == "/dev/urandom" || e.PosixPath == "/dev/random") {
            for (int i = 0; i < count; i++) { env.Memory.WriteU8(bufPtr + (ulong)i, (byte)env.NextRandomU32()); }
            return count;
        }
        return CopySliceToUser(env.Memory, e, e.VirtualBytes ?? Array.Empty<byte>(), bufPtr, count, preadOffset);
    }

    private static long ReadPipe(X64VirtualMemory mem, LinuxFdEntry e, ulong bufPtr, int count) {
        if (e.Pipe is null || e.Pipe.Data.Count == 0) { return 0; }
        int take = Math.Min(count, e.Pipe.Data.Count);
        byte[] chunk = new byte[take];
        e.Pipe.Data.CopyTo(0, chunk, 0, take);
        e.Pipe.Data.RemoveRange(0, take);
        mem.WriteBytes(bufPtr, chunk, 0, take);
        return take;
    }

    private static long ReadRegularFile(LinuxSandboxEnvironment env, LinuxFdEntry e, ulong bufPtr, int count, long preadOffset) {
        try {
            if (!env.FileSystem.FileExists(e.HostPath)) { return LinuxSyscallDispatcher.ENOENT; }
            byte[] all = env.FileSystem.ReadAllBytes(e.HostPath);
            return CopySliceToUser(env.Memory, e, all, bufPtr, count, preadOffset);
        } catch (IOException) {
            return LinuxSyscallDispatcher.EACCES;
        }
    }

    private static long CopySliceToUser(X64VirtualMemory mem, LinuxFdEntry e, byte[] src, ulong bufPtr, int count, long preadOffset) {
        int pos = preadOffset >= 0 ? (int)Math.Min(preadOffset, src.Length) : e.Position;
        int avail = Math.Max(0, src.Length - pos);
        int take = Math.Min(count, avail);
        if (take > 0) {
            mem.WriteBytes(bufPtr, src, pos, take);
            if (preadOffset < 0) { e.Position += take; }
        }
        return take;
    }

    private static long SysWrite(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count, long pwriteOffset) {
        if (count < 0 || count > LinuxSandboxEnvironment.MaxFileBytes) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanWrite) {
            return LinuxSyscallDispatcher.EBADF;
        }
        byte[] data = env.Memory.ReadBytes(bufPtr, count);

        switch (e.Kind) {
            case LinuxFdKind.Stdout: env.AppendStdout(Encoding.UTF8.GetString(data)); return count;
            case LinuxFdKind.Stderr: env.AppendStderr(Encoding.UTF8.GetString(data)); return count;
            case LinuxFdKind.VirtualFile: return count;
            case LinuxFdKind.PipeWrite:
            case LinuxFdKind.PipeRead:
                if (e.Pipe is not null && e.Pipe.Data.Count + data.Length <= LinuxSandboxEnvironment.MaxFileBytes) {
                    e.Pipe.Data.AddRange(data);
                }
                return count;
            case LinuxFdKind.RegularFile:
                return WriteRegularFile(env, e, data, pwriteOffset);
            default:
                return LinuxSyscallDispatcher.EBADF;
        }
    }

    private static long WriteRegularFile(LinuxSandboxEnvironment env, LinuxFdEntry e, byte[] data, long pwriteOffset) {
        try {
            byte[] existing = env.FileSystem.FileExists(e.HostPath)
                ? env.FileSystem.ReadAllBytes(e.HostPath)
                : Array.Empty<byte>();
            int pos = pwriteOffset >= 0
                ? (int)pwriteOffset
                : ((e.Flags & LinuxSyscallDispatcher.O_APPEND) != 0 ? existing.Length : e.Position);
            int newLen = Math.Max(existing.Length, pos + data.Length);
            if (newLen > LinuxSandboxEnvironment.MaxFileBytes) {
                return LinuxSyscallDispatcher.ENOMEM;
            }
            byte[] updated = new byte[newLen];
            if (existing.Length > 0) { Array.Copy(existing, 0, updated, 0, existing.Length); }
            if (data.Length > 0) { Array.Copy(data, 0, updated, pos, data.Length); }
            env.FileSystem.WriteAllBytes(e.HostPath, updated);
            if (pwriteOffset < 0) { e.Position = pos + data.Length; }
            return data.Length;
        } catch (IOException) {
            return LinuxSyscallDispatcher.EACCES;
        }
    }

    private static long SysOpenAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, uint flags) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        uint accMode = flags & LinuxSyscallDispatcher.O_ACCMODE;
        bool canRead = accMode == 0 || accMode == LinuxSyscallDispatcher.O_RDWR;
        bool canWrite = accMode == LinuxSyscallDispatcher.O_WRONLY || accMode == LinuxSyscallDispatcher.O_RDWR;

        if (env.TryGetVirtualFile(posix, out byte[] vBytes, out _)) {
            return env.AllocFd(new LinuxFdEntry(LinuxFdKind.VirtualFile, posix, canRead: canRead, canWrite: canWrite, virtualBytes: vBytes) { Flags = flags });
        }
        if (!env.TryResolveRootfsPath(posix, canWrite, out string hostPath)) {
            return LinuxSyscallDispatcher.EACCES;
        }

        bool isDir = env.FileSystem.DirectoryExists(hostPath);
        bool isFile = !isDir && env.FileSystem.FileExists(hostPath);
        if ((flags & LinuxSyscallDispatcher.O_DIRECTORY) != 0 || isDir) {
            if (!isDir && posix == "/") {
                env.FileSystem.EnsureDirectory(hostPath);
                isDir = true;
            }
            if (!isDir) { return LinuxSyscallDispatcher.ENOTDIR; }
            return env.AllocFd(new LinuxFdEntry(LinuxFdKind.Directory, posix, hostPath, canRead: true, canWrite: false) { Flags = flags });
        }

        if ((flags & LinuxSyscallDispatcher.O_CREAT) != 0 && (flags & LinuxSyscallDispatcher.O_EXCL) != 0 && isFile) {
            return LinuxSyscallDispatcher.EEXIST;
        }
        long initError = PrepareOpenFile(env, hostPath, isFile, canWrite, flags);
        if (initError != 0) { return initError; }
        return env.AllocFd(new LinuxFdEntry(LinuxFdKind.RegularFile, posix, hostPath, canRead, canWrite) { Flags = flags });
    }

    private static long PrepareOpenFile(LinuxSandboxEnvironment env, string hostPath, bool isFile, bool canWrite, uint flags) {
        if (!isFile) {
            if ((flags & LinuxSyscallDispatcher.O_CREAT) == 0) {
                return LinuxSyscallDispatcher.ENOENT;
            }
            try {
                string parent = LinuxSandboxEnvironment.GetParentDirectory(hostPath);
                if (parent.Length > 0) { env.FileSystem.EnsureDirectory(parent); }
                env.FileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
                return 0;
            } catch (IOException) {
                return LinuxSyscallDispatcher.EACCES;
            }
        }
        if (canWrite && (flags & LinuxSyscallDispatcher.O_TRUNC) != 0) {
            try {
                env.FileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
            } catch (IOException) {
                return LinuxSyscallDispatcher.EACCES;
            }
        }
        return 0;
    }

    private static long SysClose(LinuxSandboxEnvironment env, int fd) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
        if (e.Kind == LinuxFdKind.PipeWrite && e.Pipe is not null) {
            e.Pipe.WriteClosed = true;
        }
        env.Fds.Remove(fd);
        return 0;
    }

    private static long SysLseek(LinuxSandboxEnvironment env, int fd, long offset, int whence) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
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
        if (next < 0) { return LinuxSyscallDispatcher.EINVAL; }
        e.Position = (int)Math.Min(next, int.MaxValue);
        return e.Position;
    }
}
