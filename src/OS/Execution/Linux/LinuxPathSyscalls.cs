#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

/// <summary>
/// Implements Linux x86-64 stat/statx/statfs, directory enumeration, and
/// path-mutation syscall helpers inside LinuxSandboxEnvironment.
/// </summary>
internal static class LinuxPathSyscalls {
    internal static long SysStatFs(X64VirtualMemory mem, ulong outPtr) {
        if (outPtr != 0) {
            mem.FillBytes(outPtr, 0, 120);
            mem.WriteU64(outPtr + 0, 0x4D44UL);      // MSDOS/FAT32 magic
            mem.WriteU64(outPtr + 8, 4096UL);        // f_bsize
            mem.WriteU64(outPtr + 16, 262144UL);     // f_blocks (1 GiB)
            mem.WriteU64(outPtr + 24, 131072UL);     // f_bfree (512 MiB)
            mem.WriteU64(outPtr + 32, 131072UL);     // f_bavail
            mem.WriteU64(outPtr + 40, 65536UL);      // f_files
            mem.WriteU64(outPtr + 48, 32768UL);      // f_ffree
            mem.WriteU64(outPtr + 64, 255UL);        // f_namelen
            mem.WriteU64(outPtr + 72, 4096UL);       // f_frsize
        }
        return 0;
    }

    internal static long SysStatPath(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong statPtr) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (env.TryGetVirtualFile(posix, out byte[] vBytes, out bool isChar)) {
            WriteStat64(env.Memory, statPtr, isChar ? 0x21B6u : 0x8124u, vBytes.Length, 100UL, env.GetCurrentEpochMs());
            return 0;
        }
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) {
            return LinuxSyscallDispatcher.EACCES;
        }
        if (posix == "/" || env.FileSystem.DirectoryExists(hostPath)) {
            WriteStat64(env.Memory, statPtr, 0x41EDu, 4096, 1UL, env.GetCurrentEpochMs());
            return 0;
        }
        if (env.FileSystem.FileExists(hostPath)) {
            long sz = env.FileSystem.GetFileLength(hostPath);
            WriteStat64(env.Memory, statPtr, 0x81A4u, sz, (ulong)posix.GetHashCode() & 0xFFFFUL, env.GetCurrentEpochMs());
            return 0;
        }
        return LinuxSyscallDispatcher.ENOENT;
    }

    internal static long SysFstat(LinuxSandboxEnvironment env, int fd, ulong statPtr) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null) {
            return LinuxSyscallDispatcher.EBADF;
        }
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

    internal static long SysStatx(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong statxPtr) {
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
            return LinuxSyscallDispatcher.ENOENT;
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

    internal static long SysGetDents64(LinuxSandboxEnvironment env, int fd, ulong bufPtr, int count) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || e.Kind != LinuxFdKind.Directory) {
            return LinuxSyscallDispatcher.ENOTDIR;
        }
        List<(string Name, byte Type)> items = new() { (".", 4), ("..", 4) };
        try {
            if (env.FileSystem.DirectoryExists(e.HostPath)) {
                string[] dirs = env.FileSystem.GetDirectories(e.HostPath, "*");
                for (int i = 0; i < dirs.Length; i++) { items.Add((ExtractBaseName(dirs[i]), 4)); }
                string[] files = env.FileSystem.GetFiles(e.HostPath, "*");
                for (int i = 0; i < files.Length; i++) { items.Add((ExtractBaseName(files[i]), 8)); }
            }
        } catch (IOException) {
        }

        int written = 0;
        while (e.DirCursor < items.Count) {
            (string name, byte dtype) = items[e.DirCursor];
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            int reclen = (19 + nameBytes.Length + 1 + 7) & ~7;
            if (written + reclen > count) { break; }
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

    internal static long SysAccess(LinuxSandboxEnvironment env, int dirFd, string rawPath) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (env.TryGetVirtualFile(posix, out _, out _)) { return 0; }
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) { return LinuxSyscallDispatcher.EACCES; }
        return (posix == "/" || env.FileSystem.FileExists(hostPath) || env.FileSystem.DirectoryExists(hostPath)) ? 0 : LinuxSyscallDispatcher.ENOENT;
    }

    internal static long SysChdir(LinuxSandboxEnvironment env, string rawPath) {
        string posix = env.NormalizePosixPath(LinuxSandboxEnvironment.AtFdCwd, rawPath);
        if (!env.TryResolveRootfsPath(posix, false, out string hostPath)) { return LinuxSyscallDispatcher.EACCES; }
        if (posix == "/" || env.FileSystem.DirectoryExists(hostPath)) {
            env.Cwd = posix;
            return 0;
        }
        return LinuxSyscallDispatcher.ENOENT;
    }

    internal static long SysMkdirAt(LinuxSandboxEnvironment env, int dirFd, string rawPath) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath)) { return LinuxSyscallDispatcher.EACCES; }
        try {
            env.FileSystem.EnsureDirectory(hostPath);
            return 0;
        } catch (IOException) {
            return LinuxSyscallDispatcher.EACCES;
        }
    }

    internal static long SysUnlinkAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, bool isDir) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath)) { return LinuxSyscallDispatcher.EACCES; }
        try {
            if (isDir) {
                env.FileSystem.DeleteDirectory(hostPath, recursive: false);
                return 0;
            }
            if (env.FileSystem.FileExists(hostPath)) {
                env.FileSystem.DeleteFile(hostPath);
                return 0;
            }
            return LinuxSyscallDispatcher.ENOENT;
        } catch (IOException) {
            return LinuxSyscallDispatcher.EACCES;
        }
    }

    internal static long SysRenameAt(LinuxSandboxEnvironment env, int oldDirFd, string oldRaw, int newDirFd, string newRaw) {
        string oldPosix = env.NormalizePosixPath(oldDirFd, oldRaw);
        string newPosix = env.NormalizePosixPath(newDirFd, newRaw);
        if (!env.TryResolveRootfsPath(oldPosix, true, out string hOld)
            || !env.TryResolveRootfsPath(newPosix, true, out string hNew)) {
            return LinuxSyscallDispatcher.EACCES;
        }
        try {
            env.FileSystem.MoveFile(hOld, hNew, overwrite: true);
            return 0;
        } catch (IOException) {
            return LinuxSyscallDispatcher.ENOENT;
        }
    }

    internal static long SysLinkAt(LinuxSandboxEnvironment env, int oldDirFd, string oldRaw, int newDirFd, string newRaw) {
        string oldPosix = env.NormalizePosixPath(oldDirFd, oldRaw);
        string newPosix = env.NormalizePosixPath(newDirFd, newRaw);
        if (!env.TryResolveRootfsPath(oldPosix, false, out string hOld)
            || !env.TryResolveRootfsPath(newPosix, true, out string hNew)) {
            return LinuxSyscallDispatcher.EACCES;
        }
        try {
            if (!env.FileSystem.FileExists(hOld)) { return LinuxSyscallDispatcher.ENOENT; }
            string parent = LinuxSandboxEnvironment.GetParentDirectory(hNew);
            if (parent.Length > 0) { env.FileSystem.EnsureDirectory(parent); }
            env.FileSystem.CopyFile(hOld, hNew, overwrite: false);
            return 0;
        } catch (IOException) {
            return LinuxSyscallDispatcher.EEXIST;
        }
    }

    internal static long SysReadlinkAt(LinuxSandboxEnvironment env, int dirFd, string rawPath, ulong bufPtr, int bufSize) {
        string posix = env.NormalizePosixPath(dirFd, rawPath);
        if (posix == "/proc/self/exe") {
            byte[] utf8 = Encoding.UTF8.GetBytes(env.ExecutablePosixPath);
            int take = Math.Min(utf8.Length, Math.Max(0, bufSize));
            if (take > 0) { env.Memory.WriteBytes(bufPtr, utf8, 0, take); }
            return take;
        }
        return LinuxSyscallDispatcher.EINVAL;
    }

    internal static long SysTruncatePath(LinuxSandboxEnvironment env, string rawPath, long length) {
        string posix = env.NormalizePosixPath(LinuxSandboxEnvironment.AtFdCwd, rawPath);
        if (!env.TryResolveRootfsPath(posix, true, out string hostPath) || !env.FileSystem.FileExists(hostPath)) {
            return LinuxSyscallDispatcher.ENOENT;
        }
        return TrimHostFile(env, hostPath, length);
    }

    internal static long SysFtruncate(LinuxSandboxEnvironment env, int fd, long length) {
        if (!env.Fds.TryGetValue(fd, out LinuxFdEntry? e) || e is null || !e.CanWrite || e.Kind != LinuxFdKind.RegularFile) {
            return LinuxSyscallDispatcher.EBADF;
        }
        return TrimHostFile(env, e.HostPath, length);
    }

    private static void WriteStat64(X64VirtualMemory mem, ulong addr, uint mode, long size, ulong ino, ulong epochMs) {
        mem.FillBytes(addr, 0, 144);
        mem.WriteU64(addr + 0x00, 1UL);
        mem.WriteU64(addr + 0x08, ino);
        mem.WriteU64(addr + 0x10, 1UL);
        mem.WriteU32(addr + 0x18, mode);
        mem.WriteU32(addr + 0x1C, 1000u);
        mem.WriteU32(addr + 0x20, 1000u);
        mem.WriteU64(addr + 0x30, unchecked((ulong)size));
        mem.WriteU64(addr + 0x38, 4096UL);
        mem.WriteU64(addr + 0x40, unchecked((ulong)((size + 511) / 512)));
        ulong sec = epochMs / 1000UL;
        mem.WriteU64(addr + 0x48, sec);
        mem.WriteU64(addr + 0x58, sec);
        mem.WriteU64(addr + 0x68, sec);
    }

    private static long TrimHostFile(LinuxSandboxEnvironment env, string hostPath, long length) {
        if (length < 0 || length > LinuxSandboxEnvironment.MaxFileBytes) {
            return LinuxSyscallDispatcher.EINVAL;
        }
        try {
            byte[] existing = env.FileSystem.ReadAllBytes(hostPath);
            byte[] updated = new byte[(int)length];
            Array.Copy(existing, 0, updated, 0, Math.Min(existing.Length, updated.Length));
            env.FileSystem.WriteAllBytes(hostPath, updated);
            return 0;
        } catch (IOException) {
            return LinuxSyscallDispatcher.EACCES;
        }
    }

    private static string ExtractBaseName(string path) {
        string n = path.Replace('/', '\\').TrimEnd('\\');
        int idx = n.LastIndexOf('\\');
        return idx >= 0 ? n.Substring(idx + 1) : n;
    }
}
