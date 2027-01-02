#nullable enable
using System;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements kernel32 console, stdio, pipe, file-mapping, and codepage APIs.
/// </summary>
internal static class Win32Kernel32IoApi {
    internal static bool TryInvoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a, out ulong result) {
        X64VirtualMemory mem = env.Memory;
        ulong a1 = a.A1;
        ulong a2 = a.A2;
        ulong a3 = a.A3;
        ulong a4 = a.A4;
        ulong a5 = a.A5;
        result = 0;

        switch (fn) {
            case "GetStdHandle":
                result = unchecked((int)a1) switch {
                    -10 => env.StdinHandle,
                    -11 => env.StdoutHandle,
                    -12 => env.StderrHandle,
                    _ => Win32SandboxEnvironment.InvalidHandleValue,
                };
                return true;
            case "SetStdHandle":
                switch (unchecked((int)a1)) {
                    case -10: env.StdinHandle = a2; result = 1; return true;
                    case -11: env.StdoutHandle = a2; result = 1; return true;
                    case -12: env.StderrHandle = a2; result = 1; return true;
                    default: env.LastError = 6; result = 0; return true;
                }
            case "WriteFile":
            case "WriteConsoleA":
                result = WriteBytesOrConsole(env, mem, a1, a2, a3, a4);
                return true;
            case "WriteConsoleW": {
                int chars = unchecked((int)a3);
                if (chars < 0 || chars > Win32SandboxEnvironment.MaxFileBytes / 2) {
                    env.LastError = 87;
                    result = 0;
                    return true;
                }
                byte[] raw = mem.ReadBytes(a2, chars * 2);
                string text = Encoding.Unicode.GetString(raw);
                if (a1 == env.StderrHandle || a1 == Win32SandboxEnvironment.StdErrorHandle) {
                    env.AppendStderr(text);
                } else {
                    env.AppendStdout(text);
                }
                if (a4 != 0) { mem.WriteU32(a4, (uint)chars); }
                result = 1;
                return true;
            }
            case "ReadFile":
                result = ReadBytesOrPipe(env, mem, a1, a2, a3, a4);
                return true;
            case "ReadConsoleA":
            case "ReadConsoleW":
                if (a4 != 0) { mem.WriteU32(a4, 0); }
                result = 1;
                return true;
            case "GetConsoleMode":
                if (a2 != 0) { mem.WriteU32(a2, env.ConsoleMode); }
                result = 1;
                return true;
            case "SetConsoleMode":
                env.ConsoleMode = (uint)a2;
                result = 1;
                return true;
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
                result = 1;
                return true;
            case "SetConsoleTextAttribute":
            case "SetConsoleTitleA":
            case "SetConsoleTitleW":
            case "FlushFileBuffers":
            case "AllocConsole":
            case "FreeConsole":
            case "AttachConsole":
            case "SetConsoleCtrlHandler":
            case "FlushConsoleInputBuffer":
                result = 1;
                return true;
            case "GetConsoleCP":
            case "GetConsoleOutputCP":
            case "GetACP":
            case "GetOEMCP":
                result = 65001u; // UTF-8
                return true;
            case "GetFileType":
                if (a1 == env.StdinHandle || a1 == env.StdoutHandle || a1 == env.StderrHandle) {
                    result = 2u; // FILE_TYPE_CHAR
                } else {
                    result = env.Handles.ContainsKey(a1) ? 1u : 0u; // FILE_TYPE_DISK
                }
                return true;
            case "GetConsoleWindow":
                result = 0x0010_0001UL;
                return true;
            case "GetNumberOfConsoleInputEvents":
                if (a2 != 0) { mem.WriteU32(a2, 0u); }
                result = 1;
                return true;
            case "CreatePipe": {
                Win32PipeBuffer pipe = new();
                ulong hRead = env.AllocFileHandle(new OpenWin32File("pipe:", true, false, pipe));
                ulong hWrite = env.AllocFileHandle(new OpenWin32File("pipe:", false, true, pipe));
                if (a1 != 0) { mem.WriteU64(a1, hRead); }
                if (a2 != 0) { mem.WriteU64(a2, hWrite); }
                result = 1;
                return true;
            }
            case "PeekNamedPipe": {
                if (!env.Handles.TryGetValue(a1, out OpenWin32File? f) || f.Pipe is null) {
                    env.LastError = 6;
                    result = 0;
                    return true;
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
                result = 1;
                return true;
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
                result = env.AllocMappingHandle(new Win32FileMapping(hostPath, Math.Max(4096, size)));
                return true;
            }
            case "MapViewOfFile": {
                if (!env.Mappings.TryGetValue(a1, out Win32FileMapping? m)) {
                    env.LastError = 6;
                    result = 0;
                    return true;
                }
                int req = unchecked((int)a5) > 0 ? unchecked((int)a5) : m.Size;
                ulong va = mem.MapRegion(0, req, "MapViewOfFile", true);
                if (va == 0) {
                    result = 0;
                    return true;
                }
                m.MappedVa = va;
                if (m.HostPath is not null && env.FileSystem.FileExists(m.HostPath)) {
                    byte[] content = env.FileSystem.ReadAllBytes(m.HostPath);
                    int copy = Math.Min(content.Length, req);
                    if (copy > 0) { mem.WriteBytes(va, content, 0, copy); }
                }
                result = va;
                return true;
            }
            case "UnmapViewOfFile":
                if (a1 != 0) { mem.UnmapRegion(a1, 4096); }
                result = 1;
                return true;
            case "IsValidCodePage":
                result = (a1 == 65001 || a1 == 1252 || a1 == 437) ? 1UL : 0UL;
                return true;
            case "GetCPInfo":
                if (a2 != 0) {
                    mem.FillBytes(a2, 0, 20);
                    mem.WriteU32(a2, 1);
                    mem.WriteU8(a2 + 4, (byte)'?');
                }
                result = 1;
                return true;
            default:
                return false;
        }
    }

    private static ulong WriteBytesOrConsole(Win32SandboxEnvironment env, X64VirtualMemory mem, ulong handle, ulong bufPtr, ulong countRaw, ulong writtenPtr) {
        int count = unchecked((int)countRaw);
        if (count < 0 || count > Win32SandboxEnvironment.MaxFileBytes) {
            env.LastError = 87;
            return 0;
        }
        byte[] bytes = mem.ReadBytes(bufPtr, count);
        if (handle == env.StdoutHandle || handle == Win32SandboxEnvironment.StdOutputHandle) {
            env.AppendStdout(Encoding.UTF8.GetString(bytes));
            if (writtenPtr != 0) { mem.WriteU32(writtenPtr, (uint)bytes.Length); }
            return 1;
        }
        if (handle == env.StderrHandle || handle == Win32SandboxEnvironment.StdErrorHandle) {
            env.AppendStderr(Encoding.UTF8.GetString(bytes));
            if (writtenPtr != 0) { mem.WriteU32(writtenPtr, (uint)bytes.Length); }
            return 1;
        }
        if (!env.Handles.TryGetValue(handle, out OpenWin32File? file) || !file.CanWrite) {
            env.LastError = 6;
            return 0;
        }
        if (file.Pipe is not null) {
            if (file.Pipe.Data.Count + bytes.Length <= Win32SandboxEnvironment.MaxFileBytes) {
                file.Pipe.Data.AddRange(bytes);
            }
            if (writtenPtr != 0) { mem.WriteU32(writtenPtr, (uint)bytes.Length); }
            return 1;
        }
        return env.WriteToSandboxedFile(file, bytes, writtenPtr);
    }

    private static ulong ReadBytesOrPipe(Win32SandboxEnvironment env, X64VirtualMemory mem, ulong handle, ulong bufPtr, ulong countRaw, ulong readPtr) {
        int count = unchecked((int)countRaw);
        if (count < 0 || count > Win32SandboxEnvironment.MaxFileBytes) {
            env.LastError = 87;
            return 0;
        }
        if (handle == env.StdinHandle || handle == Win32SandboxEnvironment.StdInputHandle) {
            if (readPtr != 0) { mem.WriteU32(readPtr, 0); }
            return 1;
        }
        if (!env.Handles.TryGetValue(handle, out OpenWin32File? file) || !file.CanRead) {
            env.LastError = 6;
            return 0;
        }
        if (file.Pipe is not null) {
            int take = Math.Min(count, file.Pipe.Data.Count);
            if (take > 0) {
                byte[] chunk = new byte[take];
                file.Pipe.Data.CopyTo(0, chunk, 0, take);
                file.Pipe.Data.RemoveRange(0, take);
                mem.WriteBytes(bufPtr, chunk, 0, take);
            }
            if (readPtr != 0) { mem.WriteU32(readPtr, (uint)take); }
            return 1;
        }
        return env.ReadFromSandboxedFile(file, bufPtr, count, readPtr);
    }
}
