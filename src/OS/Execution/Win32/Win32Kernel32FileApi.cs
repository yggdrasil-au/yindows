#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements kernel32 file, directory, enumeration, path, and volume APIs.
/// </summary>
internal static class Win32Kernel32FileApi {
    private const uint FileAttrDirectory = 0x10u;
    private const uint FileAttrArchive = 0x20u;
    private const uint InvalidFileAttributes = 0xFFFF_FFFFu;

    internal static bool TryInvoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a, out ulong result) {
        X64VirtualMemory mem = env.Memory;
        ulong a1 = a.A1;
        ulong a2 = a.A2;
        ulong a3 = a.A3;
        ulong a4 = a.A4;
        ulong a5 = a.A5;
        ulong a6 = a.A6;
        ulong a7 = a.A7;
        result = 0;

        switch (fn) {
            case "CreateFileA":
                result = env.OpenSandboxedFile(mem.ReadAsciiZ(a1), (uint)a2, (uint)a5);
                return true;
            case "CreateFileW":
                result = env.OpenSandboxedFile(mem.ReadUtf16Z(a1), (uint)a2, (uint)a5);
                return true;
            case "CloseHandle":
                result = CloseHandle(env, a1);
                return true;
            case "DeleteFileA":
            case "DeleteFileW":
                result = DeleteFile(env, fn == "DeleteFileW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1));
                return true;
            case "MoveFileA":
            case "MoveFileW":
            case "MoveFileExA":
            case "MoveFileExW":
                result = MoveFile(env, mem, fn, a1, a2, a3);
                return true;
            case "CopyFileA":
            case "CopyFileW":
                result = CopyFile(env, mem, fn.EndsWith("W", StringComparison.Ordinal), a1, a2, a3);
                return true;
            case "CreateDirectoryA":
            case "CreateDirectoryW":
                result = CreateDirectory(env, fn == "CreateDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1));
                return true;
            case "RemoveDirectoryA":
            case "RemoveDirectoryW":
                result = RemoveDirectory(env, fn == "RemoveDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1));
                return true;
            case "GetFileAttributesA":
            case "GetFileAttributesW":
                result = GetFileAttributes(env, fn == "GetFileAttributesW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1));
                return true;
            case "SetFileAttributesA":
            case "SetFileAttributesW":
            case "SetFileTime":
            case "LockFile":
            case "UnlockFile":
                result = 1;
                return true;
            case "GetFileAttributesExA":
            case "GetFileAttributesExW":
                result = GetFileAttributesEx(env, mem, fn == "GetFileAttributesExW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1), a3);
                return true;
            case "GetFileSize": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file)) {
                    env.LastError = 6;
                    result = 0xFFFF_FFFFUL;
                    return true;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                if (a2 != 0) { mem.WriteU32(a2, (uint)(len >> 32)); }
                result = (uint)len;
                return true;
            }
            case "GetFileSizeEx": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || a2 == 0) {
                    env.LastError = 6;
                    result = 0;
                    return true;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                mem.WriteU64(a2, unchecked((ulong)len));
                result = 1;
                return true;
            }
            case "SetFilePointer":
                result = SetFilePointer(env, mem, a1, a2, 0, a4, extended: false);
                return true;
            case "SetFilePointerEx":
                result = SetFilePointer(env, mem, a1, a2, a3, a4, extended: true);
                return true;
            case "SetEndOfFile":
                result = SetEndOfFile(env, a1);
                return true;
            case "GetFileInformationByHandle": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || a2 == 0) {
                    env.LastError = 6;
                    result = 0;
                    return true;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                mem.FillBytes(a2, 0, 52);
                mem.WriteU32(a2 + 0, FileAttrArchive);
                mem.WriteU32(a2 + 32, (uint)(len >> 32));
                mem.WriteU32(a2 + 36, (uint)len);
                mem.WriteU32(a2 + 40, 1); // nNumberOfLinks
                result = 1;
                return true;
            }
            case "FindFirstFileA":
            case "FindFirstFileW":
                result = FindFirstFile(env, mem, fn == "FindFirstFileW", a1, a2);
                return true;
            case "FindNextFileA":
            case "FindNextFileW":
                result = FindNextFile(env, mem, fn == "FindNextFileW", a1, a2);
                return true;
            case "FindClose":
                result = env.FindHandles.Remove(a1) ? 1UL : 0UL;
                return true;
            case "GetCurrentDirectoryA":
                result = (ulong)mem.WriteAsciiZBounded(a2, env.CurrentDir, unchecked((int)a1));
                return true;
            case "GetCurrentDirectoryW":
                result = (ulong)mem.WriteUtf16ZBounded(a2, env.CurrentDir, unchecked((int)a1));
                return true;
            case "SetCurrentDirectoryA":
            case "SetCurrentDirectoryW": {
                string next = fn == "SetCurrentDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(next, false, out string _)) {
                    env.LastError = 3;
                    result = 0;
                    return true;
                }
                env.CurrentDir = next.Replace('/', '\\').TrimEnd('\\') + "\\";
                result = 1;
                return true;
            }
            case "GetFullPathNameA":
            case "GetFullPathNameW": {
                bool wide = fn == "GetFullPathNameW";
                string p = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                string full = p.Length >= 2 && p[1] == ':' ? p.Replace('/', '\\') : env.CurrentDir + p.Replace('/', '\\').TrimStart('\\');
                int written = wide
                    ? mem.WriteUtf16ZBounded(a3, full, unchecked((int)a2))
                    : mem.WriteAsciiZBounded(a3, full, unchecked((int)a2));
                if (a4 != 0) { mem.WriteU64(a4, 0); }
                result = (ulong)written;
                return true;
            }
            case "GetTempPathA":
                result = (ulong)mem.WriteAsciiZBounded(a2, @"C:\Temp\", unchecked((int)a1));
                return true;
            case "GetTempPathW":
                result = (ulong)mem.WriteUtf16ZBounded(a2, @"C:\Temp\", unchecked((int)a1));
                return true;
            case "GetTempFileNameA": {
                string dir = mem.ReadAsciiZ(a1).TrimEnd('\\');
                string prefix = mem.ReadAsciiZ(a2);
                if (prefix.Length > 3) { prefix = prefix.Substring(0, 3); }
                uint num = (uint)a3 != 0 ? (uint)a3 : (env.NextRandomU32() & 0xFFFFu);
                string name = $"{dir}\\{prefix}{num:X4}.tmp";
                mem.WriteAsciiZBounded(a4, name, 260);
                result = num;
                return true;
            }
            case "GetWindowsDirectoryA":
            case "GetSystemWindowsDirectoryA":
                result = (ulong)mem.WriteAsciiZBounded(a1, @"C:\Windows", unchecked((int)a2));
                return true;
            case "GetWindowsDirectoryW":
            case "GetSystemWindowsDirectoryW":
                result = (ulong)mem.WriteUtf16ZBounded(a1, @"C:\Windows", unchecked((int)a2));
                return true;
            case "GetSystemDirectoryA":
                result = (ulong)mem.WriteAsciiZBounded(a1, @"C:\Windows\System32", unchecked((int)a2));
                return true;
            case "GetSystemDirectoryW":
                result = (ulong)mem.WriteUtf16ZBounded(a1, @"C:\Windows\System32", unchecked((int)a2));
                return true;
            case "GetDriveTypeA":
            case "GetDriveTypeW":
                result = 3u; // DRIVE_FIXED
                return true;
            case "GetLogicalDrives":
                result = 1u << 2; // C:\
                return true;
            case "GetLogicalDriveStringsA": {
                byte[] drives = new byte[] { (byte)'C', (byte)':', (byte)'\\', 0, 0 };
                if (a2 != 0 && unchecked((int)a1) >= drives.Length) {
                    mem.WriteBytes(a2, drives, 0, drives.Length);
                }
                result = 4;
                return true;
            }
            case "GetLogicalDriveStringsW": {
                byte[] drives = Encoding.Unicode.GetBytes("C:\\\0\0");
                if (a2 != 0 && unchecked((int)a1) >= 5) {
                    mem.WriteBytes(a2, drives, 0, drives.Length);
                }
                result = 4;
                return true;
            }
            case "GetDiskFreeSpaceExA":
            case "GetDiskFreeSpaceExW": {
                ulong avail = 512UL * 1024 * 1024;
                ulong total = 1024UL * 1024 * 1024;
                if (env.Volumes.TryGetDriveSpace(@"C:\", out ulong t, out ulong f)) {
                    total = t;
                    avail = f;
                }
                if (a2 != 0) { mem.WriteU64(a2, avail); }
                if (a3 != 0) { mem.WriteU64(a3, total); }
                if (a4 != 0) { mem.WriteU64(a4, avail); }
                result = 1;
                return true;
            }
            case "GetVolumeInformationA":
                if (a2 != 0) { mem.WriteAsciiZBounded(a2, "Yggdrasil", unchecked((int)a3)); }
                if (a4 != 0) { mem.WriteU32(a4, 0x5947_4731u); }
                if (a5 != 0) { mem.WriteU32(a5, 255u); }
                if (a6 != 0) { mem.WriteU32(a6, 0x03u); }
                if (a7 != 0) { mem.WriteAsciiZBounded(a7, "FAT32", 16); }
                result = 1;
                return true;
            case "GetFileTime":
                if (a2 != 0) { Win32Kernel32SystemApi.WriteFileTime(mem, a2, env.GetCurrentEpochMs()); }
                if (a3 != 0) { Win32Kernel32SystemApi.WriteFileTime(mem, a3, env.GetCurrentEpochMs()); }
                if (a4 != 0) { Win32Kernel32SystemApi.WriteFileTime(mem, a4, env.GetCurrentEpochMs()); }
                result = 1;
                return true;
            case "CompareFileTime": {
                ulong t1 = a1 != 0 ? mem.ReadU64(a1) : 0;
                ulong t2 = a2 != 0 ? mem.ReadU64(a2) : 0;
                result = t1 < t2 ? unchecked((ulong)(-1L)) : (t1 > t2 ? 1UL : 0UL);
                return true;
            }
            case "GetShortPathNameA":
            case "GetLongPathNameA":
                result = (ulong)mem.WriteAsciiZBounded(a2, mem.ReadAsciiZ(a1), unchecked((int)a3));
                return true;
            case "GetShortPathNameW":
            case "GetLongPathNameW":
                result = (ulong)mem.WriteUtf16ZBounded(a2, mem.ReadUtf16Z(a1), unchecked((int)a3));
                return true;
            default:
                return false;
        }
    }

    private static ulong CloseHandle(Win32SandboxEnvironment env, ulong handle) {
        if (handle == Win32SandboxEnvironment.StdInputHandle
            || handle == Win32SandboxEnvironment.StdOutputHandle
            || handle == Win32SandboxEnvironment.StdErrorHandle
            || handle == Win32SandboxEnvironment.PseudoCurrentProcess
            || handle == Win32SandboxEnvironment.PseudoCurrentThread) {
            return 1;
        }
        if (env.Handles.Remove(handle) || env.Mappings.Remove(handle) || env.SyncHandles.Remove(handle) || env.FindHandles.Remove(handle)) {
            return 1;
        }
        return 0;
    }

    private static ulong DeleteFile(Win32SandboxEnvironment env, string path) {
        if (!env.TryResolveSandboxPath(path, true, out string hostPath)) {
            env.LastError = 5;
            return 0;
        }
        try {
            if (env.FileSystem.FileExists(hostPath)) {
                env.FileSystem.DeleteFile(hostPath);
                return 1;
            }
            env.LastError = 2;
            return 0;
        } catch (IOException) {
            env.LastError = 5;
            return 0;
        }
    }

    private static ulong MoveFile(Win32SandboxEnvironment env, X64VirtualMemory mem, string fn, ulong a1, ulong a2, ulong a3) {
        bool wide = fn.EndsWith("W", StringComparison.Ordinal);
        string src = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
        string dst = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
        if (!env.TryResolveSandboxPath(src, true, out string hSrc)
            || !env.TryResolveSandboxPath(dst, true, out string hDst)) {
            env.LastError = 5;
            return 0;
        }
        try {
            bool overwrite = fn.StartsWith("MoveFileEx", StringComparison.Ordinal) && (a3 & 1u) != 0;
            env.FileSystem.MoveFile(hSrc, hDst, overwrite);
            return 1;
        } catch (IOException) {
            env.LastError = 2;
            return 0;
        }
    }

    private static ulong CopyFile(Win32SandboxEnvironment env, X64VirtualMemory mem, bool wide, ulong a1, ulong a2, ulong a3) {
        string src = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
        string dst = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
        if (!env.TryResolveSandboxPath(src, false, out string hSrc)
            || !env.TryResolveSandboxPath(dst, true, out string hDst)) {
            env.LastError = 5;
            return 0;
        }
        try {
            string parent = Win32SandboxEnvironment.GetParentDirectory(hDst);
            if (parent.Length > 0) { env.FileSystem.EnsureDirectory(parent); }
            env.FileSystem.CopyFile(hSrc, hDst, overwrite: a3 == 0);
            return 1;
        } catch (IOException) {
            env.LastError = 2;
            return 0;
        }
    }

    private static ulong CreateDirectory(Win32SandboxEnvironment env, string path) {
        if (!env.TryResolveSandboxPath(path, true, out string hostPath)) {
            env.LastError = 5;
            return 0;
        }
        try {
            env.FileSystem.EnsureDirectory(hostPath);
            return 1;
        } catch (IOException) {
            env.LastError = 5;
            return 0;
        }
    }

    private static ulong RemoveDirectory(Win32SandboxEnvironment env, string path) {
        if (!env.TryResolveSandboxPath(path, true, out string hostPath)) {
            env.LastError = 5;
            return 0;
        }
        try {
            env.FileSystem.DeleteDirectory(hostPath, recursive: false);
            return 1;
        } catch (IOException) {
            env.LastError = 2;
            return 0;
        }
    }

    private static ulong GetFileAttributes(Win32SandboxEnvironment env, string path) {
        if (!env.TryResolveSandboxPath(path, false, out string hostPath)) {
            env.LastError = 5;
            return InvalidFileAttributes;
        }
        if (env.FileSystem.DirectoryExists(hostPath)) { return FileAttrDirectory; }
        if (env.FileSystem.FileExists(hostPath)) { return FileAttrArchive; }
        env.LastError = 2;
        return InvalidFileAttributes;
    }

    private static ulong GetFileAttributesEx(Win32SandboxEnvironment env, X64VirtualMemory mem, string path, ulong outPtr) {
        if (outPtr == 0 || !env.TryResolveSandboxPath(path, false, out string hostPath)) {
            env.LastError = 5;
            return 0;
        }
        bool isDir = env.FileSystem.DirectoryExists(hostPath);
        bool isFile = !isDir && env.FileSystem.FileExists(hostPath);
        if (!isDir && !isFile) {
            env.LastError = 2;
            return 0;
        }
        long len = isFile ? env.FileSystem.GetFileLength(hostPath) : 0;
        mem.FillBytes(outPtr, 0, 36);
        mem.WriteU32(outPtr, isDir ? FileAttrDirectory : FileAttrArchive);
        mem.WriteU32(outPtr + 28, (uint)(len >> 32));
        mem.WriteU32(outPtr + 32, (uint)len);
        return 1;
    }

    private static ulong SetFilePointer(Win32SandboxEnvironment env, X64VirtualMemory mem, ulong handle, ulong distRaw, ulong newPosPtr, ulong methodRaw, bool extended) {
        if (!env.Handles.TryGetValue(handle, out OpenWin32File? file)) {
            env.LastError = 6;
            return extended ? 0UL : 0xFFFF_FFFFUL;
        }
        long dist = extended ? unchecked((long)distRaw) : unchecked((int)distRaw);
        long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
        long next = (uint)methodRaw switch {
            0 => dist,
            1 => file.Position + dist,
            2 => len + dist,
            _ => file.Position,
        };
        file.Position = (int)Math.Clamp(next, 0, int.MaxValue);
        if (extended) {
            if (newPosPtr != 0) { mem.WriteU64(newPosPtr, unchecked((ulong)file.Position)); }
            return 1;
        }
        return (uint)file.Position;
    }

    private static ulong SetEndOfFile(Win32SandboxEnvironment env, ulong handle) {
        if (!env.Handles.TryGetValue(handle, out OpenWin32File? file) || !file.CanWrite) {
            env.LastError = 6;
            return 0;
        }
        try {
            byte[] existing = env.FileSystem.FileExists(file.HostPath)
                ? env.FileSystem.ReadAllBytes(file.HostPath)
                : Array.Empty<byte>();
            byte[] trimmed = new byte[Math.Max(0, file.Position)];
            Array.Copy(existing, 0, trimmed, 0, Math.Min(existing.Length, trimmed.Length));
            env.FileSystem.WriteAllBytes(file.HostPath, trimmed);
            return 1;
        } catch (IOException) {
            env.LastError = 5;
            return 0;
        }
    }

    private static ulong FindFirstFile(Win32SandboxEnvironment env, X64VirtualMemory mem, bool wide, ulong patternPtr, ulong dataPtr) {
        string pattern = wide ? mem.ReadUtf16Z(patternPtr) : mem.ReadAsciiZ(patternPtr);
        if (dataPtr == 0) {
            env.LastError = 87;
            return Win32SandboxEnvironment.InvalidHandleValue;
        }

        string clean = pattern.Replace('/', '\\');
        int lastSlash = clean.LastIndexOf('\\');
        string dirPart = lastSlash >= 0 ? clean.Substring(0, lastSlash + 1) : env.CurrentDir;
        string mask = lastSlash >= 0 ? clean.Substring(lastSlash + 1) : clean;
        if (string.IsNullOrEmpty(mask)) { mask = "*"; }

        if (!env.TryResolveSandboxPath(dirPart, false, out string hostDir)) {
            env.LastError = 3;
            return Win32SandboxEnvironment.InvalidHandleValue;
        }

        List<Win32FindEntry> matches = BuildFindEntries(env, hostDir, mask);
        if (matches.Count == 0) {
            env.LastError = 2;
            return Win32SandboxEnvironment.InvalidHandleValue;
        }

        Win32FindHandle fh = new(matches);
        WriteFindData(mem, dataPtr, matches[0], wide);
        fh.Cursor = 1;
        env.LastError = 0;
        return env.AllocFindHandle(fh);
    }

    private static ulong FindNextFile(Win32SandboxEnvironment env, X64VirtualMemory mem, bool wide, ulong handle, ulong dataPtr) {
        if (!env.FindHandles.TryGetValue(handle, out Win32FindHandle? fh) || fh is null) {
            env.LastError = 6;
            return 0;
        }
        if (fh.Cursor >= fh.Entries.Count) {
            env.LastError = 18; // ERROR_NO_MORE_FILES
            return 0;
        }
        WriteFindData(mem, dataPtr, fh.Entries[fh.Cursor++], wide);
        env.LastError = 0;
        return 1;
    }

    private static List<Win32FindEntry> BuildFindEntries(Win32SandboxEnvironment env, string hostDir, string mask) {
        List<Win32FindEntry> matches = new();
        try {
            if (!env.FileSystem.DirectoryExists(hostDir)) {
                return matches;
            }
            string[] dirs = env.FileSystem.GetDirectories(hostDir, "*");
            for (int i = 0; i < dirs.Length; i++) {
                string name = ExtractName(dirs[i]);
                if (MatchesWildcard(name, mask)) {
                    matches.Add(new Win32FindEntry(name, true, 0));
                }
            }
            string[] files = env.FileSystem.GetFiles(hostDir, "*");
            for (int i = 0; i < files.Length; i++) {
                string name = ExtractName(files[i]);
                if (MatchesWildcard(name, mask)) {
                    matches.Add(new Win32FindEntry(name, false, TryGetFileLength(env, files[i])));
                }
            }
        } catch (IOException) {
        }
        return matches;
    }

    private static long TryGetFileLength(Win32SandboxEnvironment env, string filePath) {
        try {
            return env.FileSystem.GetFileLength(filePath);
        } catch (IOException) {
            return 0;
        }
    }

    private static void WriteFindData(X64VirtualMemory mem, ulong addr, Win32FindEntry entry, bool wide) {
        int totalSize = wide ? 592 : 320;
        mem.FillBytes(addr, 0, totalSize);
        mem.WriteU32(addr + 0, entry.IsDirectory ? FileAttrDirectory : FileAttrArchive);
        mem.WriteU32(addr + 28, (uint)(entry.SizeBytes >> 32));
        mem.WriteU32(addr + 32, (uint)entry.SizeBytes);
        if (wide) {
            mem.WriteUtf16ZBounded(addr + 44, entry.Name, 260);
        } else {
            mem.WriteAsciiZBounded(addr + 44, entry.Name, 260);
        }
    }

    private static string ExtractName(string path) {
        string n = path.Replace('/', '\\').TrimEnd('\\');
        int idx = n.LastIndexOf('\\');
        return idx >= 0 ? n.Substring(idx + 1) : n;
    }

    private static bool MatchesWildcard(string name, string pattern) {
        if (pattern == "*" || pattern == "*.*") { return true; }
        int ni = 0;
        int pi = 0;
        int starIdx = -1;
        int matchIdx = 0;
        while (ni < name.Length) {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToLowerInvariant(pattern[pi]) == char.ToLowerInvariant(name[ni]))) {
                ni++;
                pi++;
            } else if (pi < pattern.Length && pattern[pi] == '*') {
                starIdx = pi++;
                matchIdx = ni;
            } else if (starIdx != -1) {
                pi = starIdx + 1;
                ni = ++matchIdx;
            } else {
                return false;
            }
        }
        while (pi < pattern.Length && pattern[pi] == '*') { pi++; }
        return pi == pattern.Length;
    }
}
