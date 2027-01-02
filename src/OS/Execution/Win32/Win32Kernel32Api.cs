#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements the broad surface of kernel32 / kernelbase / ntdll Win32 APIs
/// inside Win32SandboxEnvironment.
/// </summary>
internal static class Win32Kernel32Api {
    private const uint FileAttrDirectory = 0x10u;
    private const uint FileAttrArchive = 0x20u;
    private const uint InvalidFileAttributes = 0xFFFF_FFFFu;
    private const ulong FileTimeUnixEpochOffset = 116_444_736_000_000_000UL;

    internal static ulong Invoke(
        Win32SandboxEnvironment env,
        string fn,
        ulong a1,
        ulong a2,
        ulong a3,
        ulong a4,
        ulong a5,
        ulong a6,
        ulong a7
    ) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            // --- Console / Stdio ---
            case "GetStdHandle":
                return unchecked((int)a1) switch {
                    -10 => env.StdinHandle,
                    -11 => env.StdoutHandle,
                    -12 => env.StderrHandle,
                    _ => Win32SandboxEnvironment.InvalidHandleValue,
                };
            case "SetStdHandle":
                switch (unchecked((int)a1)) {
                    case -10: env.StdinHandle = a2; return 1;
                    case -11: env.StdoutHandle = a2; return 1;
                    case -12: env.StderrHandle = a2; return 1;
                    default: env.LastError = 6; return 0;
                }
            case "WriteFile":
            case "WriteConsoleA": {
                int count = unchecked((int)a3);
                if (count < 0 || count > Win32SandboxEnvironment.MaxFileBytes) {
                    env.LastError = 87;
                    return 0;
                }
                byte[] bytes = mem.ReadBytes(a2, count);
                if (a1 == env.StdoutHandle || a1 == Win32SandboxEnvironment.StdOutputHandle) {
                    env.AppendStdout(Encoding.UTF8.GetString(bytes));
                    if (a4 != 0) { mem.WriteU32(a4, (uint)bytes.Length); }
                    return 1;
                }
                if (a1 == env.StderrHandle || a1 == Win32SandboxEnvironment.StdErrorHandle) {
                    env.AppendStderr(Encoding.UTF8.GetString(bytes));
                    if (a4 != 0) { mem.WriteU32(a4, (uint)bytes.Length); }
                    return 1;
                }
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || !file.CanWrite) {
                    env.LastError = 6;
                    return 0;
                }
                if (file.Pipe is not null) {
                    if (file.Pipe.Data.Count + bytes.Length <= Win32SandboxEnvironment.MaxFileBytes) {
                        file.Pipe.Data.AddRange(bytes);
                    }
                    if (a4 != 0) { mem.WriteU32(a4, (uint)bytes.Length); }
                    return 1;
                }
                return env.WriteToSandboxedFile(file, bytes, a4);
            }
            case "WriteConsoleW": {
                int chars = unchecked((int)a3);
                if (chars < 0 || chars > Win32SandboxEnvironment.MaxFileBytes / 2) {
                    env.LastError = 87;
                    return 0;
                }
                byte[] raw = mem.ReadBytes(a2, chars * 2);
                string text = Encoding.Unicode.GetString(raw);
                if (a1 == env.StderrHandle || a1 == Win32SandboxEnvironment.StdErrorHandle) {
                    env.AppendStderr(text);
                } else {
                    env.AppendStdout(text);
                }
                if (a4 != 0) { mem.WriteU32(a4, (uint)chars); }
                return 1;
            }
            case "ReadFile": {
                int count = unchecked((int)a3);
                if (count < 0 || count > Win32SandboxEnvironment.MaxFileBytes) {
                    env.LastError = 87;
                    return 0;
                }
                if (a1 == env.StdinHandle || a1 == Win32SandboxEnvironment.StdInputHandle) {
                    if (a4 != 0) { mem.WriteU32(a4, 0); }
                    return 1;
                }
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || !file.CanRead) {
                    env.LastError = 6;
                    return 0;
                }
                if (file.Pipe is not null) {
                    int take = Math.Min(count, file.Pipe.Data.Count);
                    if (take > 0) {
                        byte[] chunk = new byte[take];
                        file.Pipe.Data.CopyTo(0, chunk, 0, take);
                        file.Pipe.Data.RemoveRange(0, take);
                        mem.WriteBytes(a2, chunk, 0, take);
                    }
                    if (a4 != 0) { mem.WriteU32(a4, (uint)take); }
                    return 1;
                }
                return env.ReadFromSandboxedFile(file, a2, count, a4);
            }
            case "ReadConsoleA":
            case "ReadConsoleW":
                if (a4 != 0) { mem.WriteU32(a4, 0); }
                return 1;
            case "GetConsoleMode":
                if (a2 != 0) { mem.WriteU32(a2, env.ConsoleMode); }
                return 1;
            case "SetConsoleMode":
                env.ConsoleMode = (uint)a2;
                return 1;
            case "GetConsoleScreenBufferInfo":
                if (a2 != 0) {
                    mem.FillBytes(a2, 0, 22);
                    mem.WriteU16(a2 + 0, 80); // dwSize.X
                    mem.WriteU16(a2 + 2, 25); // dwSize.Y
                    mem.WriteU16(a2 + 8, 7);  // wAttributes
                    mem.WriteU16(a2 + 14, 79);
                    mem.WriteU16(a2 + 16, 24);
                    mem.WriteU16(a2 + 18, 80);
                    mem.WriteU16(a2 + 20, 25);
                }
                return 1;
            case "SetConsoleTextAttribute":
            case "SetConsoleTitleA":
            case "SetConsoleTitleW":
            case "FlushFileBuffers":
            case "AllocConsole":
            case "FreeConsole":
                return 1;
            case "GetConsoleCP":
            case "GetConsoleOutputCP":
            case "GetACP":
            case "GetOEMCP":
                return 65001u; // UTF-8
            case "GetFileType":
                if (a1 == env.StdinHandle || a1 == env.StdoutHandle || a1 == env.StderrHandle) {
                    return 2u; // FILE_TYPE_CHAR
                }
                return env.Handles.ContainsKey(a1) ? 1u : 0u; // FILE_TYPE_DISK

            // --- Files & Directories ---
            case "CreateFileA":
                return env.OpenSandboxedFile(mem.ReadAsciiZ(a1), (uint)a2, (uint)a5);
            case "CreateFileW":
                return env.OpenSandboxedFile(mem.ReadUtf16Z(a1), (uint)a2, (uint)a5);
            case "CloseHandle":
                if (a1 == Win32SandboxEnvironment.StdInputHandle
                    || a1 == Win32SandboxEnvironment.StdOutputHandle
                    || a1 == Win32SandboxEnvironment.StdErrorHandle
                    || a1 == Win32SandboxEnvironment.PseudoCurrentProcess
                    || a1 == Win32SandboxEnvironment.PseudoCurrentThread) {
                    return 1;
                }
                if (env.Handles.Remove(a1) || env.Mappings.Remove(a1) || env.SyncHandles.Remove(a1) || env.FindHandles.Remove(a1)) {
                    return 1;
                }
                return 0;
            case "DeleteFileA":
            case "DeleteFileW": {
                string path = fn == "DeleteFileW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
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
            case "MoveFileA":
            case "MoveFileW":
            case "MoveFileExA":
            case "MoveFileExW": {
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
            case "CopyFileA":
            case "CopyFileW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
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
            case "CreateDirectoryA":
            case "CreateDirectoryW": {
                string path = fn == "CreateDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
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
            case "RemoveDirectoryA":
            case "RemoveDirectoryW": {
                string path = fn == "RemoveDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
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
            case "GetFileAttributesA":
            case "GetFileAttributesW": {
                string path = fn == "GetFileAttributesW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(path, false, out string hostPath)) {
                    env.LastError = 5;
                    return InvalidFileAttributes;
                }
                if (env.FileSystem.DirectoryExists(hostPath)) { return FileAttrDirectory; }
                if (env.FileSystem.FileExists(hostPath)) { return FileAttrArchive; }
                env.LastError = 2;
                return InvalidFileAttributes;
            }
            case "SetFileAttributesA":
            case "SetFileAttributesW":
                return 1;
            case "GetFileAttributesExA":
            case "GetFileAttributesExW": {
                string path = fn == "GetFileAttributesExW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (a3 == 0 || !env.TryResolveSandboxPath(path, false, out string hostPath)) {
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
                mem.FillBytes(a3, 0, 36);
                mem.WriteU32(a3, isDir ? FileAttrDirectory : FileAttrArchive);
                mem.WriteU32(a3 + 28, (uint)(len >> 32));
                mem.WriteU32(a3 + 32, (uint)len);
                return 1;
            }
            case "GetFileSize": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file)) {
                    env.LastError = 6;
                    return 0xFFFF_FFFFUL;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                if (a2 != 0) { mem.WriteU32(a2, (uint)(len >> 32)); }
                return (uint)len;
            }
            case "GetFileSizeEx": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || a2 == 0) {
                    env.LastError = 6;
                    return 0;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                mem.WriteU64(a2, unchecked((ulong)len));
                return 1;
            }
            case "SetFilePointer": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file)) {
                    env.LastError = 6;
                    return 0xFFFF_FFFFUL;
                }
                int dist = unchecked((int)a2);
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                long next = (uint)a4 switch {
                    0 => dist,
                    1 => file.Position + dist,
                    2 => len + dist,
                    _ => file.Position,
                };
                file.Position = (int)Math.Clamp(next, 0, int.MaxValue);
                return (uint)file.Position;
            }
            case "SetFilePointerEx": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file)) {
                    env.LastError = 6;
                    return 0;
                }
                long dist = unchecked((long)a2);
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                long next = (uint)a4 switch {
                    0 => dist,
                    1 => file.Position + dist,
                    2 => len + dist,
                    _ => file.Position,
                };
                file.Position = (int)Math.Clamp(next, 0, int.MaxValue);
                if (a3 != 0) { mem.WriteU64(a3, unchecked((ulong)file.Position)); }
                return 1;
            }
            case "SetEndOfFile": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || !file.CanWrite) {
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
            case "GetFileInformationByHandle": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? file) || a2 == 0) {
                    env.LastError = 6;
                    return 0;
                }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                mem.FillBytes(a2, 0, 52);
                mem.WriteU32(a2 + 0, FileAttrArchive);
                mem.WriteU32(a2 + 32, (uint)(len >> 32));
                mem.WriteU32(a2 + 36, (uint)len);
                mem.WriteU32(a2 + 40, 1); // nNumberOfLinks
                return 1;
            }
            case "FindFirstFileA":
            case "FindFirstFileW": {
                bool wide = fn == "FindFirstFileW";
                string pattern = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (a2 == 0) { env.LastError = 87; return Win32SandboxEnvironment.InvalidHandleValue; }

                string clean = pattern.Replace('/', '\\');
                int lastSlash = clean.LastIndexOf('\\');
                string dirPart = lastSlash >= 0 ? clean.Substring(0, lastSlash + 1) : env.CurrentDir;
                string mask = lastSlash >= 0 ? clean.Substring(lastSlash + 1) : clean;
                if (string.IsNullOrEmpty(mask)) { mask = "*"; }

                if (!env.TryResolveSandboxPath(dirPart, false, out string hostDir)) {
                    env.LastError = 3;
                    return Win32SandboxEnvironment.InvalidHandleValue;
                }

                List<Win32FindEntry> matches = new();
                try {
                    if (env.FileSystem.DirectoryExists(hostDir)) {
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
                                long sz = 0;
                                try { sz = env.FileSystem.GetFileLength(files[i]); } catch (IOException) { }
                                matches.Add(new Win32FindEntry(name, false, sz));
                            }
                        }
                    }
                } catch (IOException) { }

                if (matches.Count == 0) {
                    env.LastError = 2;
                    return Win32SandboxEnvironment.InvalidHandleValue;
                }

                Win32FindHandle fh = new(matches);
                WriteFindData(mem, a2, matches[0], wide);
                fh.Cursor = 1;
                env.LastError = 0;
                return env.AllocFindHandle(fh);
            }
            case "FindNextFileA":
            case "FindNextFileW": {
                bool wide = fn == "FindNextFileW";
                if (!env.FindHandles.TryGetValue(a1, out Win32FindHandle? fh) || fh is null) {
                    env.LastError = 6;
                    return 0;
                }
                if (fh.Cursor >= fh.Entries.Count) {
                    env.LastError = 18; // ERROR_NO_MORE_FILES
                    return 0;
                }
                WriteFindData(mem, a2, fh.Entries[fh.Cursor++], wide);
                env.LastError = 0;
                return 1;
            }
            case "FindClose":
                return env.FindHandles.Remove(a1) ? 1UL : 0UL;
            case "GetCurrentDirectoryA":
                return (ulong)mem.WriteAsciiZBounded(a2, env.CurrentDir, unchecked((int)a1));
            case "GetCurrentDirectoryW":
                return (ulong)mem.WriteUtf16ZBounded(a2, env.CurrentDir, unchecked((int)a1));
            case "SetCurrentDirectoryA":
            case "SetCurrentDirectoryW": {
                string next = fn == "SetCurrentDirectoryW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.TryResolveSandboxPath(next, false, out string _)) {
                    env.LastError = 3;
                    return 0;
                }
                env.CurrentDir = next.Replace('/', '\\').TrimEnd('\\') + "\\";
                return 1;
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
                return (ulong)written;
            }
            case "GetTempPathA":
                return (ulong)mem.WriteAsciiZBounded(a2, @"C:\Temp\", unchecked((int)a1));
            case "GetTempPathW":
                return (ulong)mem.WriteUtf16ZBounded(a2, @"C:\Temp\", unchecked((int)a1));
            case "GetTempFileNameA": {
                string dir = mem.ReadAsciiZ(a1).TrimEnd('\\');
                string prefix = mem.ReadAsciiZ(a2);
                if (prefix.Length > 3) { prefix = prefix.Substring(0, 3); }
                uint num = (uint)a3 != 0 ? (uint)a3 : (env.NextRandomU32() & 0xFFFFu);
                string name = $"{dir}\\{prefix}{num:X4}.tmp";
                mem.WriteAsciiZBounded(a4, name, 260);
                return num;
            }
            case "GetWindowsDirectoryA":
                return (ulong)mem.WriteAsciiZBounded(a1, @"C:\Windows", unchecked((int)a2));
            case "GetWindowsDirectoryW":
                return (ulong)mem.WriteUtf16ZBounded(a1, @"C:\Windows", unchecked((int)a2));
            case "GetSystemDirectoryA":
                return (ulong)mem.WriteAsciiZBounded(a1, @"C:\Windows\System32", unchecked((int)a2));
            case "GetSystemDirectoryW":
                return (ulong)mem.WriteUtf16ZBounded(a1, @"C:\Windows\System32", unchecked((int)a2));
            case "GetDriveTypeA":
            case "GetDriveTypeW":
                return 3u; // DRIVE_FIXED
            case "GetLogicalDrives":
                return 1u << 2; // C:\
            case "GlobalMemoryStatusEx":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 64);
                    mem.WriteU32(a1 + 0, 64u);
                    mem.WriteU32(a1 + 4, 42u);
                    mem.WriteU64(a1 + 8, 512UL * 1024 * 1024);  // ullTotalPhys
                    mem.WriteU64(a1 + 16, 296UL * 1024 * 1024); // ullAvailPhys
                    mem.WriteU64(a1 + 24, 512UL * 1024 * 1024); // ullTotalPageFile
                    mem.WriteU64(a1 + 32, 296UL * 1024 * 1024); // ullAvailPageFile
                    mem.WriteU64(a1 + 40, 0x7FFF_FFFF_0000UL);  // ullTotalVirtual
                    mem.WriteU64(a1 + 48, 0x7FFE_FFFF_0000UL);  // ullAvailVirtual
                }
                return 1;
            case "GetDiskFreeSpaceExA":
            case "GetDiskFreeSpaceExW": {
                ulong avail = 512UL * 1024 * 1024;
                ulong total = 1024UL * 1024 * 1024;
                if (env.Volumes.TryGetDriveSpace(@"C:\", out ulong t, out ulong f)) {
                    total = t; avail = f;
                }
                if (a2 != 0) { mem.WriteU64(a2, avail); }
                if (a3 != 0) { mem.WriteU64(a3, total); }
                if (a4 != 0) { mem.WriteU64(a4, avail); }
                return 1;
            }
            case "GetVolumeInformationA":
                if (a2 != 0) { mem.WriteAsciiZBounded(a2, "Yggdrasil", unchecked((int)a3)); }
                if (a4 != 0) { mem.WriteU32(a4, 0x5947_4731u); }
                if (a5 != 0) { mem.WriteU32(a5, 255u); }
                if (a6 != 0) { mem.WriteU32(a6, 0x03u); }
                if (a7 != 0) { mem.WriteAsciiZBounded(a7, "FAT32", 16); }
                return 1;
            case "ExpandEnvironmentStringsA":
            case "ExpandEnvironmentStringsW": {
                bool wide = fn.EndsWith("W", StringComparison.Ordinal);
                string src = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                StringBuilder sb = new();
                int idx = 0;
                while (idx < src.Length) {
                    if (src[idx] == '%') {
                        int end = src.IndexOf('%', idx + 1);
                        if (end > idx + 1) {
                            string key = src.Substring(idx + 1, end - idx - 1);
                            if (env.Env.TryGetValue(key, out string? v) && v is not null) {
                                sb.Append(v);
                                idx = end + 1;
                                continue;
                            }
                        }
                    }
                    sb.Append(src[idx++]);
                }
                string expanded = sb.ToString();
                if (a3 == 0) { return (ulong)(expanded.Length + 1); }
                int written = wide
                    ? mem.WriteUtf16ZBounded(a2, expanded, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, expanded, unchecked((int)a3));
                return (ulong)(written + 1);
            }
            case "GetUserDefaultLCID":
            case "GetSystemDefaultLCID":
                return 0x0409u; // en-US
            case "GetExitCodeProcess":
                if (a2 != 0) { mem.WriteU32(a2, 259u); } // STILL_ACTIVE
                return 1;
            case "GetLogicalDriveStringsA": {
                byte[] drives = new byte[] { (byte)'C', (byte)':', (byte)'\\', 0, 0 };
                if (a2 != 0 && unchecked((int)a1) >= drives.Length) {
                    mem.WriteBytes(a2, drives, 0, drives.Length);
                }
                return 4;
            }
            case "GetLogicalDriveStringsW": {
                byte[] drives = Encoding.Unicode.GetBytes("C:\\\0\0");
                if (a2 != 0 && unchecked((int)a1) >= 5) {
                    mem.WriteBytes(a2, drives, 0, drives.Length);
                }
                return 4;
            }
            case "GetTimeZoneInformation":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 172);
                    mem.WriteUtf16ZBounded(a1 + 4, "UTC", 32);
                    mem.WriteUtf16ZBounded(a1 + 88, "UTC", 32);
                }
                return 0; // TIME_ZONE_ID_UNKNOWN
            case "GetConsoleWindow":
                return 0x0010_0001UL;
            case "AttachConsole":
            case "SetConsoleCtrlHandler":
            case "FlushConsoleInputBuffer":
            case "InitOnceComplete":
                return 1;
            case "GetNumberOfConsoleInputEvents":
                if (a2 != 0) { mem.WriteU32(a2, 0u); }
                return 1;
            case "InitOnceBeginInitialize":
                if (a3 != 0) { mem.WriteU32(a3, 1u); } // pending=TRUE
                return 1;
            case "AddVectoredExceptionHandler":
                return 0x1000UL;
            case "RemoveVectoredExceptionHandler":
                return 1;
            case "GetProcessTimes":
            case "GetThreadTimes":
                if (a2 != 0) { mem.WriteU64(a2, 0); }
                if (a3 != 0) { mem.WriteU64(a3, 0); }
                if (a4 != 0) { mem.WriteU64(a4, 0); }
                if (a5 != 0) { mem.WriteU64(a5, 10_000UL); }
                return 1;
            case "VerSetConditionMask":
                return a1;
            case "VerifyVersionInfoW":
                return 1;

            // --- Wave G: Pipes, FileMappings, Locale, Scheduling ---
            case "CreatePipe": {
                Win32PipeBuffer pipe = new();
                ulong hRead = env.AllocFileHandle(new OpenWin32File("pipe:", true, false, pipe));
                ulong hWrite = env.AllocFileHandle(new OpenWin32File("pipe:", false, true, pipe));
                if (a1 != 0) { mem.WriteU64(a1, hRead); }
                if (a2 != 0) { mem.WriteU64(a2, hWrite); }
                return 1;
            }
            case "PeekNamedPipe": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? f) || f.Pipe is null) {
                    env.LastError = 6;
                    return 0;
                }
                int avail = f.Pipe.Data.Count;
                int copy = Math.Min(avail, Math.Max(0, unchecked((int)a3)));
                if (a2 != 0 && copy > 0) {
                    byte[] tmp = new byte[copy];
                    f.Pipe.Data.CopyTo(0, tmp, 0, copy);
                    mem.WriteBytes(a2, tmp, 0, copy);
                }
                if (a4 != 0) { mem.WriteU32(a4, (uint)copy); }
                if (a5 != 0) { mem.WriteU32(a5, (uint)avail); }
                return 1;
            }
            case "CreateFileMappingA":
            case "CreateFileMappingW": {
                string? hostPath = null;
                int size = unchecked((int)a5);
                if (a1 != 0 && a1 != Win32SandboxEnvironment.InvalidHandleValue && env.Handles.TryGetValue(a1, out OpenWin32File? hf)) {
                    hostPath = hf.HostPath;
                    if (size <= 0 && env.FileSystem.FileExists(hostPath)) {
                        size = (int)Math.Min(Win32SandboxEnvironment.MaxFileBytes, env.FileSystem.GetFileLength(hostPath));
                    }
                }
                return env.AllocMappingHandle(new Win32FileMapping(hostPath, Math.Max(4096, size)));
            }
            case "MapViewOfFile": {
                if (!env.Mappings.TryGetValue(a1, out Win32FileMapping? m)) {
                    env.LastError = 6;
                    return 0;
                }
                int req = unchecked((int)a5) > 0 ? unchecked((int)a5) : m.Size;
                ulong va = mem.MapRegion(0, req, "MapViewOfFile", true);
                if (va == 0) { return 0; }
                m.MappedVa = va;
                if (m.HostPath is not null && env.FileSystem.FileExists(m.HostPath)) {
                    byte[] content = env.FileSystem.ReadAllBytes(m.HostPath);
                    int copy = Math.Min(content.Length, req);
                    if (copy > 0) { mem.WriteBytes(va, content, 0, copy); }
                }
                return va;
            }
            case "UnmapViewOfFile":
                if (a1 != 0) { mem.UnmapRegion(a1, 4096); }
                return 1;
            case "GetFileTime":
                if (a2 != 0) { WriteFileTime(mem, a2, env.GetCurrentEpochMs()); }
                if (a3 != 0) { WriteFileTime(mem, a3, env.GetCurrentEpochMs()); }
                if (a4 != 0) { WriteFileTime(mem, a4, env.GetCurrentEpochMs()); }
                return 1;
            case "SetFileTime":
            case "LockFile":
            case "UnlockFile":
            case "SetPriorityClass":
            case "SetThreadPriority":
            case "SwitchToThread":
            case "ReleaseSemaphore":
                return 1;
            case "CompareFileTime": {
                ulong t1 = a1 != 0 ? mem.ReadU64(a1) : 0;
                ulong t2 = a2 != 0 ? mem.ReadU64(a2) : 0;
                return t1 < t2 ? unchecked((ulong)(-1L)) : (t1 > t2 ? 1UL : 0UL);
            }
            case "GetShortPathNameA":
            case "GetLongPathNameA": {
                string s = mem.ReadAsciiZ(a1);
                return (ulong)mem.WriteAsciiZBounded(a2, s, unchecked((int)a3));
            }
            case "GetShortPathNameW":
            case "GetLongPathNameW": {
                string s = mem.ReadUtf16Z(a1);
                return (ulong)mem.WriteUtf16ZBounded(a2, s, unchecked((int)a3));
            }
            case "GetSystemWindowsDirectoryA":
                return (ulong)mem.WriteAsciiZBounded(a1, @"C:\Windows", unchecked((int)a2));
            case "GetSystemWindowsDirectoryW":
                return (ulong)mem.WriteUtf16ZBounded(a1, @"C:\Windows", unchecked((int)a2));
            case "IsValidCodePage":
                return (a1 == 65001 || a1 == 1252 || a1 == 437) ? 1UL : 0UL;
            case "GetLocaleInfoA":
                return (ulong)mem.WriteAsciiZBounded(a3, "en-US", Math.Max(8, unchecked((int)a4)));
            case "GetLocaleInfoW":
                return (ulong)mem.WriteUtf16ZBounded(a3, "en-US", Math.Max(8, unchecked((int)a4)));
            case "GetThreadLocale":
                return env.ThreadLocale;
            case "SetThreadLocale":
                env.ThreadLocale = (uint)a1;
                return 1;
            case "GetSystemTimes":
                if (a1 != 0) { mem.WriteU64(a1, 100_000UL); }
                if (a2 != 0) { mem.WriteU64(a2, 10_000UL); }
                if (a3 != 0) { mem.WriteU64(a3, 10_000UL); }
                return 1;
            case "QueryUnbiasedInterruptTime":
                if (a1 != 0) { mem.WriteU64(a1, (env.GetCurrentEpochMs() - env.StartTickMs + 1000UL) * 10_000UL); }
                return 1;
            case "GetProcessHandleCount":
                if (a2 != 0) { mem.WriteU32(a2, (uint)(env.Handles.Count + 3)); }
                return 1;
            case "GetPriorityClass":
                return 0x20u; // NORMAL_PRIORITY_CLASS
            case "GetThreadPriority":
                return 0;
            case "CreateSemaphoreA":
            case "CreateSemaphoreW":
                return env.AllocSyncHandle();
            case "WaitForMultipleObjects":
                return 0; // WAIT_OBJECT_0

            // --- Process / Module / Environment ---
            case "ExitProcess":
            case "TerminateProcess":
                throw new Win32ExitException(unchecked((int)a1));
            case "GetCurrentProcess":
                return Win32SandboxEnvironment.PseudoCurrentProcess;
            case "GetCurrentProcessId":
                return (uint)env.Pid;
            case "GetCurrentThread":
                return Win32SandboxEnvironment.PseudoCurrentThread;
            case "GetCurrentThreadId":
                return (uint)(env.Pid + 1);
            case "GetCommandLineA":
                if (env.CommandLineVaA == 0) {
                    env.CommandLineVaA = mem.AllocateHeap(env.CommandLine.Length + 8, true);
                    if (env.CommandLineVaA != 0) { mem.WriteAsciiZ(env.CommandLineVaA, env.CommandLine); }
                }
                return env.CommandLineVaA;
            case "GetCommandLineW":
                if (env.CommandLineVaW == 0) {
                    env.CommandLineVaW = mem.AllocateHeap((env.CommandLine.Length + 4) * 2, true);
                    if (env.CommandLineVaW != 0) { mem.WriteUtf16Z(env.CommandLineVaW, env.CommandLine); }
                }
                return env.CommandLineVaW;
            case "GetEnvironmentVariableA":
            case "GetEnvironmentVariableW": {
                bool wide = fn == "GetEnvironmentVariableW";
                string key = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (!env.Env.TryGetValue(key, out string? val) || val is null) {
                    env.LastError = 203; // ERROR_ENVVAR_NOT_FOUND
                    return 0;
                }
                if (a3 == 0) { return (ulong)(val.Length + 1); }
                return (ulong)(wide
                    ? mem.WriteUtf16ZBounded(a2, val, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, val, unchecked((int)a3)));
            }
            case "SetEnvironmentVariableA":
            case "SetEnvironmentVariableW": {
                bool wide = fn == "SetEnvironmentVariableW";
                string key = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                if (a2 == 0) {
                    env.Env.Remove(key);
                } else {
                    env.Env[key] = wide ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2);
                }
                return 1;
            }
            case "GetEnvironmentStrings": {
                StringBuilder sb = new();
                foreach (KeyValuePair<string, string> kv in env.Env) {
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                }
                sb.Append('\0');
                byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
                ulong ptr = mem.AllocateHeap(bytes.Length, true);
                if (ptr != 0) { mem.WriteBytes(ptr, bytes, 0, bytes.Length); }
                env.EnvBlockVaA = ptr;
                return ptr;
            }
            case "GetEnvironmentStringsW": {
                StringBuilder sb = new();
                foreach (KeyValuePair<string, string> kv in env.Env) {
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                }
                sb.Append('\0');
                byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
                ulong ptr = mem.AllocateHeap(bytes.Length, true);
                if (ptr != 0) { mem.WriteBytes(ptr, bytes, 0, bytes.Length); }
                env.EnvBlockVaW = ptr;
                return ptr;
            }
            case "FreeEnvironmentStringsA":
            case "FreeEnvironmentStringsW":
                return 1;
            case "GetModuleHandleA":
            case "GetModuleHandleW": {
                if (a1 == 0) { return mem.ImageBase; }
                string mod = fn == "GetModuleHandleW" ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                return env.AllocModuleHandle(mod);
            }
            case "GetModuleHandleExA":
            case "GetModuleHandleExW": {
                ulong modBase = a2 == 0
                    ? mem.ImageBase
                    : env.AllocModuleHandle(fn == "GetModuleHandleExW" ? mem.ReadUtf16Z(a2) : mem.ReadAsciiZ(a2));
                if (a3 != 0) { mem.WriteU64(a3, modBase); }
                return 1;
            }
            case "LoadLibraryA":
            case "LoadLibraryW":
            case "LoadLibraryExA":
            case "LoadLibraryExW": {
                bool wide = fn.StartsWith("LoadLibraryW", StringComparison.Ordinal) || fn.StartsWith("LoadLibraryExW", StringComparison.Ordinal);
                string mod = wide ? mem.ReadUtf16Z(a1) : mem.ReadAsciiZ(a1);
                return env.AllocModuleHandle(mod);
            }
            case "FreeLibrary":
                return 1;
            case "GetProcAddress": {
                if (env.Image is null || a2 == 0) {
                    env.LastError = 127;
                    return 0;
                }
                if (!env.LoadedModules.TryGetValue(a1, out string? modName)) {
                    modName = "kernel32.dll";
                }
                string procName = (a2 & 0xFFFF_FFFF_FFFF_0000UL) == 0
                    ? $"Ordinal#{a2}"
                    : mem.ReadAsciiZ(a2);
                ulong thunk = env.Image.RegisterDynamicThunk(modName, procName);
                if (thunk == 0) {
                    env.LastError = 127;
                }
                return thunk;
            }
            case "GetModuleFileNameA":
            case "GetModuleFileNameW": {
                string full = $@"C:\Yindows\Samples\Win\{env.AppFileName}";
                return (ulong)(fn == "GetModuleFileNameW"
                    ? mem.WriteUtf16ZBounded(a2, full, unchecked((int)a3))
                    : mem.WriteAsciiZBounded(a2, full, unchecked((int)a3)));
            }
            case "GetStartupInfoA":
            case "GetStartupInfoW":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 104);
                    mem.WriteU32(a1, 104);
                }
                return 0;
            case "GetVersion":
                return 0x4A65_000Au; // Win10 build 19045, v10.0
            case "GetVersionExA":
            case "GetVersionExW":
                if (a1 != 0) {
                    mem.WriteU32(a1 + 4, 10u);
                    mem.WriteU32(a1 + 8, 0u);
                    mem.WriteU32(a1 + 12, 19045u);
                    mem.WriteU32(a1 + 16, 2u); // VER_PLATFORM_WIN32_NT
                }
                return 1;
            case "GetSystemInfo":
            case "GetNativeSystemInfo":
                if (a1 != 0) {
                    mem.FillBytes(a1, 0, 48);
                    mem.WriteU16(a1 + 0, 9); // PROCESSOR_ARCHITECTURE_AMD64
                    mem.WriteU32(a1 + 4, 4096); // dwPageSize
                    mem.WriteU64(a1 + 8, 0x1_0000UL);
                    mem.WriteU64(a1 + 16, 0x7FFF_FFFF_0000UL);
                    mem.WriteU64(a1 + 24, 1UL); // ActiveProcessorMask
                    mem.WriteU32(a1 + 32, 1u); // NumberOfProcessors
                    mem.WriteU32(a1 + 36, 8664u); // AMD64
                    mem.WriteU32(a1 + 40, 65536u); // AllocationGranularity
                }
                return 0;
            case "GetComputerNameA":
            case "GetComputerNameW": {
                const string comp = "YGGDRASIL";
                uint cap = a2 != 0 ? mem.ReadU32(a2) : 0;
                int written = fn == "GetComputerNameW"
                    ? mem.WriteUtf16ZBounded(a1, comp, (int)cap)
                    : mem.WriteAsciiZBounded(a1, comp, (int)cap);
                if (a2 != 0) { mem.WriteU32(a2, (uint)written); }
                return 1;
            }
            case "IsDebuggerPresent":
                return 0;
            case "IsProcessorFeaturePresent":
                return (a1 == 6 || a1 == 10 || a1 == 12) ? 1UL : 0UL; // SSE/SSE2/CMPXCHG8B
            case "OutputDebugStringA":
                env.AppendStderr(mem.ReadAsciiZ(a1));
                return 0;
            case "OutputDebugStringW":
                env.AppendStderr(mem.ReadUtf16Z(a1));
                return 0;
            case "GetLastError":
                return env.LastError;
            case "SetLastError":
                env.LastError = (uint)a1;
                return 0;

            // --- Memory / Heap / TLS / FLS ---
            case "GetProcessHeap":
            case "HeapCreate":
                return X64VirtualMemory.DefaultHeapBase;
            case "HeapDestroy":
                return 1;
            case "HeapAlloc":
                return mem.AllocateHeap(unchecked((int)a3), (a2 & 0x08u) != 0);
            case "HeapReAlloc":
                return mem.AllocateHeap(unchecked((int)a4), (a2 & 0x08u) != 0);
            case "HeapFree":
            case "HeapValidate":
                return 1;
            case "HeapSize":
                return 64;
            case "VirtualAlloc": {
                ulong va = mem.MapRegion(a1, unchecked((int)a2), "VirtualAlloc", true);
                return va != 0 ? va : mem.AllocateHeap(unchecked((int)a2), true);
            }
            case "VirtualFree":
                if (a1 != 0 && a2 != 0) { mem.UnmapRegion(a1, unchecked((int)a2)); }
                return 1;
            case "VirtualProtect":
                if (a4 != 0) { mem.WriteU32(a4, 0x40u); } // PAGE_EXECUTE_READWRITE
                return 1;
            case "VirtualQuery":
                if (a2 != 0 && mem.TryGetRegionInfo(a1, out ulong rBase, out int rSize, out _)) {
                    mem.FillBytes(a2, 0, 48);
                    mem.WriteU64(a2 + 0, rBase);
                    mem.WriteU64(a2 + 8, rBase);
                    mem.WriteU32(a2 + 16, 0x04u);
                    mem.WriteU64(a2 + 24, (ulong)rSize);
                    mem.WriteU32(a2 + 32, 0x1000u); // MEM_COMMIT
                    mem.WriteU32(a2 + 36, 0x04u);   // PAGE_READWRITE
                    return 48;
                }
                return 0;
            case "LocalAlloc":
            case "GlobalAlloc":
                return mem.AllocateHeap(unchecked((int)a2), (a1 & 0x40u) != 0);
            case "LocalFree":
            case "GlobalFree":
                return 0;
            case "GlobalLock":
                return a1;
            case "GlobalUnlock":
                return 1;
            case "TlsAlloc":
            case "FlsAlloc":
                for (int i = 0; i < env.TlsUsed.Length; i++) {
                    if (!env.TlsUsed[i]) {
                        env.TlsUsed[i] = true;
                        env.TlsSlots[i] = 0;
                        return (ulong)i;
                    }
                }
                return 0xFFFF_FFFFUL;
            case "TlsFree":
            case "FlsFree":
                if (a1 < (ulong)env.TlsUsed.Length) { env.TlsUsed[a1] = false; env.TlsSlots[a1] = 0; return 1; }
                return 0;
            case "TlsGetValue":
            case "FlsGetValue":
                env.LastError = 0;
                return a1 < (ulong)env.TlsSlots.Length ? env.TlsSlots[a1] : 0UL;
            case "TlsSetValue":
            case "FlsSetValue":
                if (a1 < (ulong)env.TlsSlots.Length) { env.TlsSlots[a1] = a2; return 1; }
                return 0;
            case "RtlMoveMemory":
            case "RtlCopyMemory": {
                int len = unchecked((int)a3);
                if (len > 0) {
                    byte[] tmp = mem.ReadBytes(a2, len);
                    mem.WriteBytes(a1, tmp, 0, len);
                }
                return a1;
            }
            case "RtlZeroMemory":
                mem.FillBytes(a1, 0, unchecked((int)a2));
                return a1;
            case "RtlFillMemory":
                mem.FillBytes(a1, (byte)a3, unchecked((int)a2));
                return a1;

            // --- Time / Sync ---
            case "GetTickCount":
                return (uint)Math.Max(1UL, env.GetCurrentEpochMs() - env.StartTickMs + 1000UL);
            case "GetTickCount64":
                return Math.Max(1UL, env.GetCurrentEpochMs() - env.StartTickMs + 1000UL);
            case "QueryPerformanceCounter":
                if (a1 != 0) { mem.WriteU64(a1, env.GetCurrentEpochMs() * 1000UL); }
                return 1;
            case "QueryPerformanceFrequency":
                if (a1 != 0) { mem.WriteU64(a1, 1_000_000UL); }
                return 1;
            case "GetSystemTime":
            case "GetLocalTime":
                WriteSystemTime(mem, a1, env.Clock.GetUtcNow());
                return 0;
            case "GetSystemTimeAsFileTime":
            case "GetSystemTimePreciseAsFileTime":
                WriteFileTime(mem, a1, env.GetCurrentEpochMs());
                return 0;
            case "FileTimeToSystemTime": {
                ulong ft = mem.ReadU64(a1);
                long unixMs = (long)((ft - FileTimeUnixEpochOffset) / 10_000UL);
                DateTime dt = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, unixMs)).UtcDateTime;
                WriteSystemTime(mem, a2, dt);
                return 1;
            }
            case "SystemTimeToFileTime": {
                int y = mem.ReadU16(a1 + 0);
                int mo = mem.ReadU16(a1 + 2);
                int d = mem.ReadU16(a1 + 6);
                int h = mem.ReadU16(a1 + 8);
                int mi = mem.ReadU16(a1 + 10);
                int s = mem.ReadU16(a1 + 12);
                int ms = mem.ReadU16(a1 + 14);
                try {
                    DateTime dt = new(Math.Max(1970, y), Math.Clamp(mo, 1, 12), Math.Clamp(d, 1, 28), Math.Clamp(h, 0, 23), Math.Clamp(mi, 0, 59), Math.Clamp(s, 0, 59), Math.Clamp(ms, 0, 999), DateTimeKind.Utc);
                    ulong unixMs = (ulong)new DateTimeOffset(dt).ToUnixTimeMilliseconds();
                    WriteFileTime(mem, a2, unixMs);
                    return 1;
                } catch (ArgumentOutOfRangeException) {
                    return 0;
                }
            }
            case "Sleep":
            case "SleepEx":
            case "InitializeCriticalSection":
            case "InitializeCriticalSectionAndSpinCount":
            case "InitializeCriticalSectionEx":
            case "EnterCriticalSection":
            case "LeaveCriticalSection":
            case "DeleteCriticalSection":
            case "InitializeSRWLock":
            case "AcquireSRWLockExclusive":
            case "ReleaseSRWLockExclusive":
            case "AcquireSRWLockShared":
            case "ReleaseSRWLockShared":
            case "SetEvent":
            case "ResetEvent":
            case "ReleaseMutex":
                return 1;
            case "TryEnterCriticalSection":
                return 1;
            case "CreateEventA":
            case "CreateEventW":
            case "CreateMutexA":
            case "CreateMutexW":
                return env.AllocSyncHandle();
            case "WaitForSingleObject":
            case "WaitForSingleObjectEx":
                return 0; // WAIT_OBJECT_0
            case "EncodePointer":
            case "DecodePointer":
                return a1;
            case "SetUnhandledExceptionFilter":
                return 0;

            // --- Strings & Codepage ---
            case "lstrlenA":
                return (ulong)mem.ReadAsciiZ(a1).Length;
            case "lstrlenW":
                return (ulong)mem.ReadUtf16Z(a1).Length;
            case "lstrcpyA":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a2));
                return a1;
            case "lstrcpyW":
                mem.WriteUtf16Z(a1, mem.ReadUtf16Z(a2));
                return a1;
            case "lstrcpynA":
                mem.WriteAsciiZBounded(a1, mem.ReadAsciiZ(a2), unchecked((int)a3));
                return a1;
            case "lstrcatA":
                mem.WriteAsciiZ(a1, mem.ReadAsciiZ(a1) + mem.ReadAsciiZ(a2));
                return a1;
            case "lstrcmpA":
                return unchecked((ulong)(long)string.CompareOrdinal(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2)));
            case "lstrcmpiA":
                return unchecked((ulong)(long)string.Compare(mem.ReadAsciiZ(a1), mem.ReadAsciiZ(a2), StringComparison.OrdinalIgnoreCase));
            case "MultiByteToWideChar": {
                int inLen = unchecked((int)a4);
                string s = inLen < 0 ? mem.ReadAsciiZ(a3) : Encoding.UTF8.GetString(mem.ReadBytes(a3, inLen));
                int needed = inLen < 0 ? s.Length + 1 : s.Length;
                if (a6 == 0) { return (ulong)needed; }
                int copy = Math.Min(s.Length, unchecked((int)a6));
                for (int i = 0; i < copy; i++) { mem.WriteU16(a5 + (ulong)(i * 2), s[i]); }
                if (inLen < 0 && copy < unchecked((int)a6)) { mem.WriteU16(a5 + (ulong)(copy * 2), 0); return (ulong)(copy + 1); }
                return (ulong)copy;
            }
            case "WideCharToMultiByte": {
                int inChars = unchecked((int)a4);
                string s = inChars < 0 ? mem.ReadUtf16Z(a3) : Encoding.Unicode.GetString(mem.ReadBytes(a3, inChars * 2));
                byte[] utf8 = Encoding.UTF8.GetBytes(s);
                int needed = inChars < 0 ? utf8.Length + 1 : utf8.Length;
                if (a6 == 0) { return (ulong)needed; }
                int copy = Math.Min(utf8.Length, unchecked((int)a6));
                if (copy > 0) { mem.WriteBytes(a5, utf8, 0, copy); }
                if (inChars < 0 && copy < unchecked((int)a6)) { mem.WriteU8(a5 + (ulong)copy, 0); return (ulong)(copy + 1); }
                return (ulong)copy;
            }
            case "GetCPInfo":
                if (a2 != 0) {
                    mem.FillBytes(a2, 0, 20);
                    mem.WriteU32(a2, 1);
                    mem.WriteU8(a2 + 4, (byte)'?');
                }
                return 1;
            case "FormatMessageA": {
                string msg = $"Error code 0x{a3:X}";
                return (ulong)mem.WriteAsciiZBounded(a5, msg, Math.Max(32, unchecked((int)a6)));
            }

            default:
                throw new Win32TrapException($"Unimplemented kernel32 import '{fn}'.");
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

    private static void WriteFileTime(X64VirtualMemory mem, ulong addr, ulong unixMs) {
        if (addr == 0) { return; }
        ulong ft = FileTimeUnixEpochOffset + unixMs * 10_000UL;
        mem.WriteU64(addr, ft);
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
        int ni = 0, pi = 0, starIdx = -1, matchIdx = 0;
        while (ni < name.Length) {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToLowerInvariant(pattern[pi]) == char.ToLowerInvariant(name[ni]))) {
                ni++; pi++;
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
