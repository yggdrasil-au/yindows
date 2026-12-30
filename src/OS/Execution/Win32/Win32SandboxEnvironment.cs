#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Compatibility sandbox for a single Windows PE32+ (x86-64) process.
/// Redirects all filesystem accesses into C:\Yindows\Compat\Windows\&lt;SandboxId&gt;\drive_c\,
/// enforces MS x64 ABI calling convention, and exposes essential kernel32/user32 APIs.
/// </summary>
public sealed class Win32SandboxEnvironment {
    public const ulong StdInputHandle = unchecked((ulong)(-10L));
    public const ulong StdOutputHandle = unchecked((ulong)(-11L));
    public const ulong StdErrorHandle = unchecked((ulong)(-12L));
    public const ulong InvalidHandleValue = unchecked((ulong)(-1L));

    private const uint GenericRead = 0x8000_0000u;
    private const uint GenericWrite = 0x4000_0000u;
    private const uint CreateAlways = 2u;
    private const uint OpenExisting = 3u;
    private const uint OpenAlways = 4u;
    private const uint TruncateExisting = 5u;
    private const int MaxStdioBytes = 64 * 1024;
    private const int MaxFileBytes = 512 * 1024;

    private sealed class OpenWin32File {
        public OpenWin32File(string hostPath, bool canRead, bool canWrite) {
            HostPath = hostPath;
            CanRead = canRead;
            CanWrite = canWrite;
        }
        public string HostPath { get; }
        public bool CanRead { get; }
        public bool CanWrite { get; }
        public int Position { get; set; }
    }

    private readonly int _pid;
    private readonly string _sandboxId;
    private readonly string _sandboxRoot;
    private readonly string _driveCRoot;
    private readonly string _commandLine;
    private readonly Win32VirtualMemory _memory;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly IWindowManager? _windowManager;
    private readonly bool _allowGui;
    private readonly Action<ProcessState, int, string>? _onGuiClosed;

    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly Dictionary<ulong, OpenWin32File> _handles = new();
    private ulong _nextHandle = 0x100UL;
    private uint _lastError;
    private ulong _commandLineVa;
    private readonly ulong _startTickMs;

    public Win32SandboxEnvironment(
        int pid,
        string appName,
        string commandLine,
        Win32VirtualMemory memory,
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock,
        IWindowManager? windowManager = null,
        bool allowGui = true,
        Action<ProcessState, int, string>? onGuiClosed = null
    ) {
        _pid = pid;
        _sandboxId = SanitizeSandboxId(appName);
        _sandboxRoot = $@"C:\Yindows\Compat\Windows\{_sandboxId}\";
        _driveCRoot = $@"C:\Yindows\Compat\Windows\{_sandboxId}\drive_c\";
        _commandLine = commandLine ?? string.Empty;
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _windowManager = windowManager;
        _allowGui = allowGui;
        _onGuiClosed = onGuiClosed;
        _startTickMs = GetCurrentEpochMs();
    }

    public string SandboxId => _sandboxId;
    public string SandboxRoot => _sandboxRoot;
    public string DriveCRoot => _driveCRoot;
    public string StandardOutput => _stdout.ToString();
    public string StandardError => _stderr.ToString();
    public int? OpenedWindowId { get; private set; }

    public ulong InvokeImport(string dllName, string funcName, ulong[] regs, ulong rsp) {
        ulong a1 = regs[1];  // RCX
        ulong a2 = regs[2];  // RDX
        ulong a3 = regs[8];  // R8
        ulong a4 = regs[9];  // R9
        ulong a5 = SafeReadStackArg(rsp, 0x28);
        ulong a6 = SafeReadStackArg(rsp, 0x30);
        ulong a7 = SafeReadStackArg(rsp, 0x38);

        string dll = dllName.ToLowerInvariant();
        if (dll.StartsWith("kernel32", StringComparison.Ordinal) || dll.StartsWith("kernelbase", StringComparison.Ordinal)) {
            return InvokeKernel32(funcName, a1, a2, a3, a4, a5, a6, a7);
        }
        if (dll.StartsWith("user32", StringComparison.Ordinal)) {
            return InvokeUser32(funcName, a1, a2, a3, a4);
        }

        throw new Win32TrapException($"Unsupported Win32 import '{dllName}!{funcName}'.");
    }

    private ulong InvokeKernel32(string fn, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7) {
        switch (fn) {
            case "GetStdHandle": {
                int kind = unchecked((int)a1);
                return kind switch {
                    -10 => StdInputHandle,
                    -11 => StdOutputHandle,
                    -12 => StdErrorHandle,
                    _ => InvalidHandleValue,
                };
            }

            case "WriteFile":
            case "WriteConsoleA": {
                ulong handle = a1;
                ulong bufPtr = a2;
                int count = unchecked((int)a3);
                ulong writtenPtr = a4;
                if (count < 0 || count > MaxFileBytes) {
                    _lastError = 87; // ERROR_INVALID_PARAMETER
                    return 0;
                }
                byte[] bytes = _memory.ReadBytes(bufPtr, count);
                if (handle == StdOutputHandle) {
                    AppendCapped(_stdout, Encoding.UTF8.GetString(bytes));
                    if (writtenPtr != 0) {
                        _memory.WriteU32(writtenPtr, (uint)bytes.Length);
                    }
                    return 1;
                }
                if (handle == StdErrorHandle) {
                    AppendCapped(_stderr, Encoding.UTF8.GetString(bytes));
                    if (writtenPtr != 0) {
                        _memory.WriteU32(writtenPtr, (uint)bytes.Length);
                    }
                    return 1;
                }
                if (!_handles.TryGetValue(handle, out OpenWin32File? file) || !file.CanWrite) {
                    _lastError = 6; // ERROR_INVALID_HANDLE
                    return 0;
                }
                return WriteToSandboxedFile(file, bytes, writtenPtr);
            }

            case "ReadFile": {
                ulong handle = a1;
                ulong bufPtr = a2;
                int count = unchecked((int)a3);
                ulong readPtr = a4;
                if (count < 0 || count > MaxFileBytes) {
                    _lastError = 87;
                    return 0;
                }
                if (handle == StdInputHandle) {
                    if (readPtr != 0) {
                        _memory.WriteU32(readPtr, 0);
                    }
                    return 1;
                }
                if (!_handles.TryGetValue(handle, out OpenWin32File? file) || !file.CanRead) {
                    _lastError = 6;
                    return 0;
                }
                return ReadFromSandboxedFile(file, bufPtr, count, readPtr);
            }

            case "CreateFileA": {
                string guestPath = _memory.ReadAsciiZ(a1);
                return OpenSandboxedFile(guestPath, (uint)a2, (uint)a5);
            }

            case "CreateFileW": {
                string guestPath = _memory.ReadUtf16Z(a1);
                return OpenSandboxedFile(guestPath, (uint)a2, (uint)a5);
            }

            case "CloseHandle": {
                if (a1 == StdInputHandle || a1 == StdOutputHandle || a1 == StdErrorHandle) {
                    return 1;
                }
                return _handles.Remove(a1) ? 1UL : 0UL;
            }

            case "DeleteFileA": {
                string guestPath = _memory.ReadAsciiZ(a1);
                if (!TryResolveSandboxPath(guestPath, forWrite: true, out string hostPath)) {
                    _lastError = 5;
                    return 0;
                }
                try {
                    if (_fileSystem.FileExists(hostPath)) {
                        _fileSystem.DeleteFile(hostPath);
                        return 1;
                    }
                    _lastError = 2; // ERROR_FILE_NOT_FOUND
                    return 0;
                } catch (IOException) {
                    _lastError = 5;
                    return 0;
                }
            }

            case "GetFileSize": {
                if (!_handles.TryGetValue(a1, out OpenWin32File? file)) {
                    _lastError = 6;
                    return 0xFFFF_FFFFUL;
                }
                try {
                    long len = _fileSystem.FileExists(file.HostPath) ? _fileSystem.GetFileLength(file.HostPath) : 0;
                    if (a2 != 0) {
                        _memory.WriteU32(a2, (uint)(len >> 32));
                    }
                    return (uint)len;
                } catch (IOException) {
                    _lastError = 5;
                    return 0xFFFF_FFFFUL;
                }
            }

            case "SetFilePointer": {
                if (!_handles.TryGetValue(a1, out OpenWin32File? file)) {
                    _lastError = 6;
                    return 0xFFFF_FFFFUL;
                }
                int dist = unchecked((int)a2);
                uint method = (uint)a4;
                int len = 0;
                if (_fileSystem.FileExists(file.HostPath)) {
                    len = (int)Math.Min(int.MaxValue, _fileSystem.GetFileLength(file.HostPath));
                }
                int next = method switch {
                    0 => dist, // FILE_BEGIN
                    1 => file.Position + dist, // FILE_CURRENT
                    2 => len + dist, // FILE_END
                    _ => file.Position,
                };
                file.Position = Math.Max(0, next);
                return (uint)file.Position;
            }

            case "GetCommandLineA": {
                if (_commandLineVa == 0) {
                    _commandLineVa = _memory.AllocateHeap(_commandLine.Length + 8, true);
                    if (_commandLineVa != 0) {
                        _memory.WriteAsciiZ(_commandLineVa, _commandLine);
                    }
                }
                return _commandLineVa;
            }

            case "GetTickCount":
                return (uint)Math.Max(1UL, GetCurrentEpochMs() - _startTickMs + 1000UL);

            case "GetTickCount64":
                return Math.Max(1UL, GetCurrentEpochMs() - _startTickMs + 1000UL);

            case "QueryPerformanceCounter":
                if (a1 != 0) {
                    _memory.WriteU64(a1, GetCurrentEpochMs() * 1000UL);
                }
                return 1;

            case "QueryPerformanceFrequency":
                if (a1 != 0) {
                    _memory.WriteU64(a1, 1_000_000UL);
                }
                return 1;

            case "GetCurrentProcessId":
                return (uint)_pid;

            case "GetLastError":
                return _lastError;

            case "SetLastError":
                _lastError = (uint)a1;
                return 0;

            case "GetProcessHeap":
                return Win32VirtualMemory.DefaultHeapBase;

            case "HeapAlloc": {
                bool zero = (a2 & 0x08u) != 0; // HEAP_ZERO_MEMORY
                return _memory.AllocateHeap(unchecked((int)a3), zero);
            }

            case "HeapReAlloc": {
                int newSize = unchecked((int)a4);
                ulong next = _memory.AllocateHeap(newSize, (a2 & 0x08u) != 0);
                return next;
            }

            case "HeapFree":
                return 1;

            case "VirtualAlloc":
                return _memory.AllocateHeap(unchecked((int)a2), true);

            case "VirtualFree":
                return 1;

            case "GetModuleHandleA":
                return _memory.ImageBase;

            case "ExitProcess":
                throw new Win32ExitException(unchecked((int)a1));

            default:
                throw new Win32TrapException($"Unimplemented kernel32 import '{fn}'.");
        }
    }

    private ulong InvokeUser32(string fn, ulong a1, ulong a2, ulong a3, ulong a4) {
        switch (fn) {
            case "MessageBoxA":
            case "MessageBoxW": {
                string text = fn == "MessageBoxW" ? _memory.ReadUtf16Z(a2) : _memory.ReadAsciiZ(a2);
                string caption = fn == "MessageBoxW" ? _memory.ReadUtf16Z(a3) : _memory.ReadAsciiZ(a3);

                if (_allowGui && _windowManager is not null) {
                    Win32DialogWindowClient dialog = new(
                        caption,
                        text,
                        _sandboxRoot,
                        (state, code, msg) => _onGuiClosed?.Invoke(state, code, msg)
                    );
                    Win32DialogAppDescriptor desc = new(_pid, caption, dialog);
                    OpenedWindowId = _windowManager.OpenApp(desc);
                    return 1; // IDOK
                }

                AppendCapped(_stdout, $"[{caption}] {text}\n");
                return 1;
            }

            default:
                throw new Win32TrapException($"Unimplemented user32 import '{fn}'.");
        }
    }

    public bool TryResolveSandboxPath(string guestPath, bool forWrite, out string hostPath) {
        hostPath = string.Empty;
        if (string.IsNullOrWhiteSpace(guestPath)) {
            return false;
        }

        string clean = guestPath.Trim().Replace('/', '\\');
        if (clean.StartsWith(@"\\?\", StringComparison.Ordinal)) {
            clean = clean.Substring(4);
        }

        string rel;
        if (clean.Length >= 3 && char.IsLetter(clean[0]) && clean[1] == ':' && clean[2] == '\\') {
            rel = clean.Substring(3);
        } else if (clean.Length >= 2 && char.IsLetter(clean[0]) && clean[1] == ':') {
            rel = clean.Substring(2).TrimStart('\\');
        } else {
            rel = clean.TrimStart('\\');
        }

        // Prevent escaping the sandbox prefix via "..".
        if (rel.IndexOf("..", StringComparison.Ordinal) >= 0) {
            return false;
        }

        string resolved = _driveCRoot + rel;
        if (ProtectedSystemPaths.IsProtectedSystemFile(resolved)) {
            return false;
        }
        if (forWrite && _volumes.IsDriveReadOnly(resolved)) {
            return false;
        }

        hostPath = resolved;
        return true;
    }

    private ulong OpenSandboxedFile(string guestPath, uint access, uint disposition) {
        bool wantRead = (access & GenericRead) != 0 || access == 0;
        bool wantWrite = (access & GenericWrite) != 0;

        if (!TryResolveSandboxPath(guestPath, wantWrite, out string hostPath)) {
            _lastError = 5; // ERROR_ACCESS_DENIED
            return InvalidHandleValue;
        }

        try {
            bool exists = _fileSystem.FileExists(hostPath);
            if (disposition == OpenExisting && !exists) {
                _lastError = 2;
                return InvalidHandleValue;
            }

            if (wantWrite) {
                string parent = GetParentDirectory(hostPath);
                if (parent.Length > 0) {
                    _fileSystem.EnsureDirectory(parent);
                }
                if (disposition == CreateAlways || disposition == TruncateExisting || (disposition == OpenAlways && !exists) || !exists) {
                    _fileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
                }
            }

            ulong handle = _nextHandle++;
            _handles[handle] = new OpenWin32File(hostPath, wantRead, wantWrite);
            _lastError = 0;
            return handle;
        } catch (IOException) {
            _lastError = 5;
            return InvalidHandleValue;
        } catch (UnauthorizedAccessException) {
            _lastError = 5;
            return InvalidHandleValue;
        }
    }

    private ulong WriteToSandboxedFile(OpenWin32File file, byte[] data, ulong writtenPtr) {
        try {
            byte[] existing = _fileSystem.FileExists(file.HostPath)
                ? _fileSystem.ReadAllBytes(file.HostPath)
                : Array.Empty<byte>();
            int newLen = Math.Max(existing.Length, file.Position + data.Length);
            if (newLen > MaxFileBytes) {
                _lastError = 112; // ERROR_DISK_FULL
                return 0;
            }
            byte[] updated = new byte[newLen];
            if (existing.Length > 0) {
                Array.Copy(existing, 0, updated, 0, existing.Length);
            }
            if (data.Length > 0) {
                Array.Copy(data, 0, updated, file.Position, data.Length);
            }
            _fileSystem.WriteAllBytes(file.HostPath, updated);
            file.Position += data.Length;
            if (writtenPtr != 0) {
                _memory.WriteU32(writtenPtr, (uint)data.Length);
            }
            return 1;
        } catch (IOException) {
            _lastError = 5;
            return 0;
        }
    }

    private ulong ReadFromSandboxedFile(OpenWin32File file, ulong dstPtr, int count, ulong readPtr) {
        try {
            if (!_fileSystem.FileExists(file.HostPath)) {
                _lastError = 2;
                return 0;
            }
            byte[] all = _fileSystem.ReadAllBytes(file.HostPath);
            int avail = Math.Max(0, all.Length - file.Position);
            int take = Math.Min(count, avail);
            if (take > 0) {
                _memory.WriteBytes(dstPtr, all, file.Position, take);
                file.Position += take;
            }
            if (readPtr != 0) {
                _memory.WriteU32(readPtr, (uint)take);
            }
            return 1;
        } catch (IOException) {
            _lastError = 5;
            return 0;
        }
    }

    private ulong SafeReadStackArg(ulong rsp, ulong offset) {
        try {
            return _memory.ReadU64(rsp + offset);
        } catch (Win32TrapException) {
            return 0;
        }
    }

    private ulong GetCurrentEpochMs() {
        DateTime utc = _clock.GetUtcNow();
        long ms = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return ms > 0 ? (ulong)ms : 1UL;
    }

    private static string GetParentDirectory(string path) {
        int idx = path.LastIndexOf('\\');
        return idx > 2 ? path.Substring(0, idx) : string.Empty;
    }

    private static string SanitizeSandboxId(string name) {
        string stem = name;
        int dot = stem.LastIndexOf('.');
        if (dot > 0) {
            stem = stem.Substring(0, dot);
        }
        StringBuilder sb = new(stem.Length);
        for (int i = 0; i < stem.Length && sb.Length < 40; i++) {
            char c = stem[i];
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-') {
                sb.Append(c);
            } else {
                sb.Append('_');
            }
        }
        return sb.Length > 0 ? sb.ToString() : "app";
    }

    private static void AppendCapped(StringBuilder sb, string text) {
        if (string.IsNullOrEmpty(text) || sb.Length >= MaxStdioBytes) {
            return;
        }
        int rem = MaxStdioBytes - sb.Length;
        sb.Append(text.Length <= rem ? text : text.Substring(0, rem));
    }
}
