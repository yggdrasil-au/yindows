#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

public sealed class Win32PipeBuffer {
    public List<byte> Data { get; } = new();
}

public sealed class Win32FileMapping {
    public Win32FileMapping(string? hostPath, int size) {
        HostPath = hostPath;
        Size = Math.Max(4096, size);
    }

    public string? HostPath { get; }
    public int Size { get; }
    public ulong MappedVa { get; set; }
}

public sealed class OpenWin32File {
    public OpenWin32File(string hostPath, bool canRead, bool canWrite, Win32PipeBuffer? pipe = null) {
        HostPath = hostPath;
        CanRead = canRead;
        CanWrite = canWrite;
        Pipe = pipe;
    }

    public string HostPath { get; }
    public bool CanRead { get; }
    public bool CanWrite { get; }
    public int Position { get; set; }
    public bool IsEof { get; set; }
    public Win32PipeBuffer? Pipe { get; }
}

public sealed class Win32FindEntry {
    public Win32FindEntry(string name, bool isDirectory, long sizeBytes) {
        Name = name;
        IsDirectory = isDirectory;
        SizeBytes = sizeBytes;
    }

    public string Name { get; }
    public bool IsDirectory { get; }
    public long SizeBytes { get; }
}

public sealed class Win32FindHandle {
    public Win32FindHandle(List<Win32FindEntry> entries) {
        Entries = entries;
    }

    public List<Win32FindEntry> Entries { get; }
    public int Cursor { get; set; }
}

public sealed class Win32WindowState {
    public Win32WindowState(ulong hwnd, string title, int width, int height, ulong wndProc, Win32AppWindowClient? client) {
        Hwnd = hwnd;
        Title = title;
        Width = width;
        Height = height;
        WndProc = wndProc;
        Client = client;
    }

    public ulong Hwnd { get; }
    public string Title { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public ulong WndProc { get; }
    public Win32AppWindowClient? Client { get; }
    public bool PaintedOnce { get; set; }
}

/// <summary>
/// Compatibility sandbox for a single Windows PE32+ (x86-64) process.
/// Redirects all filesystem accesses into C:\Yindows\Compat\Windows\&lt;SandboxId&gt;\drive_c\,
/// isolates Registry writes in C:\Yindows\Compat\Windows\&lt;SandboxId&gt;\reg\sandbox.reg,
/// and dispatches a broad surface of kernel32/kernelbase/ntdll/advapi32/bcrypt/user32/gdi32/crt APIs.
/// </summary>
public sealed class Win32SandboxEnvironment : IX64ExecutionHost {
    public const ulong StdInputHandle = unchecked((ulong)(-10L));
    public const ulong StdOutputHandle = unchecked((ulong)(-11L));
    public const ulong StdErrorHandle = unchecked((ulong)(-12L));
    public const ulong InvalidHandleValue = unchecked((ulong)(-1L));
    public const ulong PseudoCurrentProcess = unchecked((ulong)(-1L));
    public const ulong PseudoCurrentThread = unchecked((ulong)(-2L));

    public const uint GenericRead = 0x8000_0000u;
    public const uint GenericWrite = 0x4000_0000u;
    public const uint CreateNew = 1u;
    public const uint CreateAlways = 2u;
    public const uint OpenExisting = 3u;
    public const uint OpenAlways = 4u;
    public const uint TruncateExisting = 5u;

    public const int MaxStdioBytes = 64 * 1024;
    public const int MaxFileBytes = 512 * 1024;

    private readonly int _pid;
    private readonly string _sandboxId;
    private readonly string _sandboxRoot;
    private readonly string _driveCRoot;
    private readonly string _commandLine;
    private readonly string _appFileName;
    private readonly X64VirtualMemory _memory;
    private readonly Pe32PlusImage? _image;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly IWindowManager? _windowManager;
    private readonly bool _allowGui;
    private readonly Action<ProcessState, int, string>? _onGuiClosed;
    private readonly Win32SandboxRegistry _registry;

    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly Dictionary<ulong, OpenWin32File> _handles = new();
    private readonly Dictionary<ulong, Win32FileMapping> _mappings = new();
    private readonly Dictionary<ulong, OpenWin32File> _crtFiles = new();
    private readonly Dictionary<ulong, Win32FindHandle> _findHandles = new();
    private readonly HashSet<ulong> _syncHandles = new();
    private readonly Dictionary<ulong, string> _loadedModules = new();
    private readonly Dictionary<string, string> _env = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ulong> _windowClasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, Win32WindowState> _windows = new();
    private readonly Dictionary<ulong, uint> _brushes = new();
    private readonly ulong[] _tlsSlots = new ulong[64];
    private readonly bool[] _tlsUsed = new bool[64];

    private ulong _nextHandle = 0x100UL;
    private ulong _nextFindHandle = 0x2000UL;
    private ulong _nextSyncHandle = 0x3000UL;
    private ulong _nextModuleBase = 0x1_8000_0000UL;
    private ulong _nextHwnd = 0x10_0000UL;
    private ulong _nextBrush = 0x20_0000UL;
    private uint _lastError;
    private uint _consoleMode = 0x0007u;
    private uint _rngState = 0x1357_2468u;
    private ulong _stdinHandle = StdInputHandle;
    private ulong _stdoutHandle = StdOutputHandle;
    private ulong _stderrHandle = StdErrorHandle;
    private ulong _commandLineVaA;
    private ulong _commandLineVaW;
    private ulong _envBlockVaA;
    private ulong _envBlockVaW;
    private ulong _iobArrayVa;
    private ulong _argcVa;
    private ulong _argvVa;
    private ulong _crtErrnoVa;
    private ulong _nextMapHandle = 0x5000UL;
    private uint _threadLocale = 0x0409u;
    private string _currentDir = @"C:\";
    private uint _textColorArgb = 0xFFFFFFFFu;
    private uint _bkColorArgb = 0xFF1F232Bu;
    private bool _transparentBk = true;
    private readonly ulong _startTickMs;
    private readonly IHandleTable? _handleTable;
    private readonly Dictionary<ulong, int> _trackedHandles = new();
    private IExecutionCallbackInvoker? _callbackInvoker;

    public Win32SandboxEnvironment(
        int pid,
        string appName,
        string commandLine,
        X64VirtualMemory memory,
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock,
        IWindowManager? windowManager = null,
        bool allowGui = true,
        Action<ProcessState, int, string>? onGuiClosed = null,
        Pe32PlusImage? image = null,
        IHandleTable? handleTable = null
    ) {
        _pid = pid;
        _appFileName = string.IsNullOrWhiteSpace(appName) ? "app.exe" : appName;
        _sandboxId = SanitizeSandboxId(_appFileName);
        _sandboxRoot = $@"C:\Yindows\Compat\Windows\{_sandboxId}\";
        _driveCRoot = $@"C:\Yindows\Compat\Windows\{_sandboxId}\drive_c\";
        _commandLine = commandLine ?? string.Empty;
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _image = image;
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _windowManager = windowManager;
        _allowGui = allowGui;
        _onGuiClosed = onGuiClosed;
        _handleTable = handleTable;
        _registry = new Win32SandboxRegistry(_sandboxRoot, fileSystem, volumes);
        _startTickMs = GetCurrentEpochMs();
        _rngState = unchecked((uint)(_startTickMs ^ (ulong)(pid * 2654435761L)));

        SeedDefaultEnvironment();
        if (_image is not null) {
            _loadedModules[_image.ImageBase] = _appFileName;
        }
    }

    internal int Pid => _pid;
    internal string AppFileName => _appFileName;
    internal string CommandLine => _commandLine;
    internal X64VirtualMemory Memory => _memory;
    internal Pe32PlusImage? Image => _image;
    internal IFileSystemService FileSystem => _fileSystem;
    internal ISystemVolumeService Volumes => _volumes;
    internal IClock Clock => _clock;
    internal IWindowManager? WindowManager => _windowManager;
    internal bool AllowGui => _allowGui;
    internal Win32SandboxRegistry Registry => _registry;
    internal Dictionary<ulong, OpenWin32File> Handles => _handles;
    internal Dictionary<ulong, Win32FileMapping> Mappings => _mappings;
    internal Dictionary<ulong, OpenWin32File> CrtFiles => _crtFiles;
    internal Dictionary<ulong, Win32FindHandle> FindHandles => _findHandles;
    internal HashSet<ulong> SyncHandles => _syncHandles;
    internal Dictionary<ulong, string> LoadedModules => _loadedModules;
    internal Dictionary<string, string> Env => _env;
    internal Dictionary<string, ulong> WindowClasses => _windowClasses;
    internal Dictionary<ulong, Win32WindowState> Windows => _windows;
    internal Dictionary<ulong, uint> Brushes => _brushes;
    internal ulong[] TlsSlots => _tlsSlots;
    internal bool[] TlsUsed => _tlsUsed;
    internal ulong StartTickMs => _startTickMs;
    internal uint LastError { get => _lastError; set => _lastError = value; }
    internal uint ConsoleMode { get => _consoleMode; set => _consoleMode = value; }
    internal ulong StdinHandle { get => _stdinHandle; set => _stdinHandle = value; }
    internal ulong StdoutHandle { get => _stdoutHandle; set => _stdoutHandle = value; }
    internal ulong StderrHandle { get => _stderrHandle; set => _stderrHandle = value; }
    internal string CurrentDir { get => _currentDir; set => _currentDir = value; }
    internal uint TextColorArgb { get => _textColorArgb; set => _textColorArgb = value; }
    internal uint BkColorArgb { get => _bkColorArgb; set => _bkColorArgb = value; }
    internal bool TransparentBk { get => _transparentBk; set => _transparentBk = value; }
    internal IExecutionCallbackInvoker? CallbackInvoker => _callbackInvoker;
    internal ulong CommandLineVaA { get => _commandLineVaA; set => _commandLineVaA = value; }
    internal ulong CommandLineVaW { get => _commandLineVaW; set => _commandLineVaW = value; }
    internal ulong EnvBlockVaA { get => _envBlockVaA; set => _envBlockVaA = value; }
    internal ulong EnvBlockVaW { get => _envBlockVaW; set => _envBlockVaW = value; }
    internal ulong IobArrayVa { get => _iobArrayVa; set => _iobArrayVa = value; }
    internal ulong ArgcVa { get => _argcVa; set => _argcVa = value; }
    internal ulong ArgvVa { get => _argvVa; set => _argvVa = value; }
    internal ulong CrtErrnoVa { get => _crtErrnoVa; set => _crtErrnoVa = value; }
    internal uint ThreadLocale { get => _threadLocale; set => _threadLocale = value; }

    public string SandboxId => _sandboxId;
    public string SandboxRoot => _sandboxRoot;
    public string DriveCRoot => _driveCRoot;
    public string StandardOutput => _stdout.ToString();
    public string StandardError => _stderr.ToString();
    public int? OpenedWindowId { get; internal set; }

    public void AttachCallbackInvoker(IExecutionCallbackInvoker invoker) {
        _callbackInvoker = invoker;
    }

    internal void NotifyGuiClosed(ProcessState state, int code, string message) {
        _onGuiClosed?.Invoke(state, code, message);
    }

    internal ulong AllocFileHandle(OpenWin32File file) {
        ulong h = _nextHandle++;
        _handles[h] = file;
        TrackOwnedHandle(h, file.Pipe is not null ? HandleKind.Pipe : HandleKind.File, file.HostPath, file);
        return h;
    }

    internal ulong AllocMappingHandle(Win32FileMapping mapping) {
        ulong h = _nextMapHandle++;
        _mappings[h] = mapping;
        TrackOwnedHandle(h, HandleKind.FileMapping, mapping.HostPath ?? "anonymous-mapping", mapping);
        return h;
    }

    internal ulong AllocFindHandle(Win32FindHandle handle) {
        ulong h = _nextFindHandle++;
        _findHandles[h] = handle;
        TrackOwnedHandle(h, HandleKind.Directory, "find-handle", handle);
        return h;
    }

    internal ulong AllocSyncHandle() {
        ulong h = _nextSyncHandle++;
        _syncHandles.Add(h);
        TrackOwnedHandle(h, HandleKind.SyncEvent, "sync-event", null);
        return h;
    }

    public void CloseAllResources() {
        _handles.Clear();
        _mappings.Clear();
        _crtFiles.Clear();
        _findHandles.Clear();
        _syncHandles.Clear();
        _windows.Clear();
        _brushes.Clear();
        if (_handleTable is not null) {
            foreach (KeyValuePair<ulong, int> kv in _trackedHandles) {
                _handleTable.TryClose(kv.Value);
            }
        }
        _trackedHandles.Clear();
    }

    private void TrackOwnedHandle(ulong winHandle, HandleKind kind, string description, object? payload) {
        if (_handleTable is null) {
            return;
        }
        int id = _handleTable.Allocate(kind, HandleRights.All, description, payload);
        if (id > 0) {
            _trackedHandles[winHandle] = id;
        }
    }

    internal ulong AllocModuleHandle(string moduleName) {
        foreach (KeyValuePair<ulong, string> kv in _loadedModules) {
            if (string.Equals(kv.Value, moduleName, StringComparison.OrdinalIgnoreCase)) {
                return kv.Key;
            }
        }
        ulong baseVa = _nextModuleBase;
        _nextModuleBase += 0x10_0000UL;
        _loadedModules[baseVa] = moduleName;
        return baseVa;
    }

    internal ulong AllocHwnd() => _nextHwnd++;

    internal ulong AllocBrush(uint argb) {
        ulong h = _nextBrush++;
        _brushes[h] = argb;
        return h;
    }

    internal uint NextRandomU32() {
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x == 0 ? 0x1357_2468u : x;
        return _rngState;
    }

    internal void SeedRng(uint seed) {
        _rngState = seed == 0 ? 1u : seed;
    }

    internal void AppendStdout(string text) => AppendCapped(_stdout, text);
    internal void AppendStderr(string text) => AppendCapped(_stderr, text);

    public ulong HandleThunkCall(ulong thunkVa, ulong[] regs, ulong rsp) {
        if (_image is null || !_image.ImportThunks.TryGetValue(thunkVa, out (string Dll, string Func) target)) {
            throw new Win32TrapException($"Invalid import thunk call at 0x{thunkVa:X16}.");
        }
        return InvokeImport(target.Dll, target.Func, regs, rsp);
    }

    public long HandleSyscall(ulong[] regs) {
        throw new Win32TrapException($"Direct SYSCALL (0x{regs[0]:X}) is not supported in Win32 mode.");
    }

    public ulong InvokeImport(string dllName, string funcName, ulong[] regs, ulong rsp) {
        Win32CallArgs call = new(
            regs[1],
            regs[2],
            regs[8],
            regs[9],
            SafeReadStackArg(rsp, 0x28),
            SafeReadStackArg(rsp, 0x30),
            SafeReadStackArg(rsp, 0x38),
            SafeReadStackArg(rsp, 0x40),
            SafeReadStackArg(rsp, 0x48)
        );

        string dll = dllName.ToLowerInvariant();
        if (dll.StartsWith("ntdll", StringComparison.Ordinal)) {
            return Win32NtApi.Invoke(this, funcName, in call);
        }
        if (dll.StartsWith("api-ms-win-core-registry", StringComparison.Ordinal)
            || dll.StartsWith("api-ms-win-security", StringComparison.Ordinal)
            || dll.StartsWith("advapi32", StringComparison.Ordinal)
            || dll.StartsWith("bcrypt", StringComparison.Ordinal)) {
            return Win32AdvapiApi.Invoke(this, funcName, in call);
        }
        if (dll.StartsWith("kernel32", StringComparison.Ordinal)
            || dll.StartsWith("kernelbase", StringComparison.Ordinal)
            || dll.StartsWith("api-ms-win-core-", StringComparison.Ordinal)) {
            return Win32Kernel32Api.Invoke(this, funcName, in call);
        }
        if (dll.StartsWith("shlwapi", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeShlwapi(this, funcName, call.A1, call.A2, call.A3, call.A4);
        }
        if (dll.StartsWith("shell32", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeShell32(this, funcName, call.A1, call.A2, call.A3, call.A4, call.A5);
        }
        if (dll.StartsWith("winmm", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeWinmm(this, funcName, call.A1, call.A2);
        }
        if (dll.StartsWith("ole32", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeOle32(this, funcName, call.A1, call.A2);
        }
        if (dll.StartsWith("version", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeVersion(this, funcName, call.A1, call.A2, call.A3, call.A4);
        }
        if (dll.StartsWith("psapi", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokePsapi(this, funcName, call.A1, call.A2, call.A3);
        }
        if (dll.StartsWith("ws2_32", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeWs2_32(this, funcName, call.A1, call.A2, call.A3);
        }
        if (dll.StartsWith("uxtheme", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeUxTheme(funcName);
        }
        if (dll.StartsWith("iphlpapi", StringComparison.Ordinal)) {
            return Win32ExtraApi.InvokeIpHlpApi(funcName);
        }
        if (dll.StartsWith("user32", StringComparison.Ordinal)
            || dll.StartsWith("gdi32", StringComparison.Ordinal)) {
            return Win32UserGdiApi.Invoke(this, funcName, in call);
        }
        if (dll.StartsWith("msvcrt", StringComparison.Ordinal)
            || dll.StartsWith("ucrtbase", StringComparison.Ordinal)
            || dll.StartsWith("vcruntime", StringComparison.Ordinal)
            || dll.StartsWith("api-ms-win-crt-", StringComparison.Ordinal)) {
            return Win32CrtApi.Invoke(this, funcName, in call);
        }

        throw new Win32TrapException($"Unsupported Win32 import '{dllName}!{funcName}'.");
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
        } else if (clean.StartsWith("\\", StringComparison.Ordinal)) {
            rel = clean.TrimStart('\\');
        } else {
            string baseRel = _currentDir.Length >= 3 ? _currentDir.Substring(3) : string.Empty;
            rel = baseRel.Length > 0 ? baseRel.TrimEnd('\\') + "\\" + clean : clean;
        }

        // Collapse "." segments and reject any ".." that escapes the sandbox root.
        string[] rawParts = rel.Split('\\');
        List<string> safeParts = new();
        for (int i = 0; i < rawParts.Length; i++) {
            string part = rawParts[i];
            if (part.Length == 0 || part == ".") {
                continue;
            }
            if (part == "..") {
                return false;
            }
            safeParts.Add(part);
        }

        string normalizedRel = safeParts.Count == 0 ? string.Empty : string.Join("\\", safeParts);
        string resolved = _driveCRoot + normalizedRel;
        if (ProtectedSystemPaths.IsProtectedSystemFile(resolved)) {
            return false;
        }
        if (forWrite && _volumes.IsDriveReadOnly(resolved)) {
            return false;
        }

        hostPath = resolved;
        return true;
    }

    internal ulong OpenSandboxedFile(string guestPath, uint access, uint disposition) {
        bool wantRead = (access & GenericRead) != 0 || access == 0;
        bool wantWrite = (access & GenericWrite) != 0;

        if (!TryResolveSandboxPath(guestPath, wantWrite, out string hostPath)) {
            _lastError = 5; // ERROR_ACCESS_DENIED
            return InvalidHandleValue;
        }

        try {
            bool exists = _fileSystem.FileExists(hostPath);
            if (disposition == CreateNew && exists) {
                _lastError = 80; // ERROR_FILE_EXISTS
                return InvalidHandleValue;
            }
            if (disposition == OpenExisting && !exists) {
                _lastError = 2; // ERROR_FILE_NOT_FOUND
                return InvalidHandleValue;
            }

            if (wantWrite) {
                string parent = GetParentDirectory(hostPath);
                if (parent.Length > 0) {
                    _fileSystem.EnsureDirectory(parent);
                }
                if (disposition == CreateAlways || disposition == CreateNew || disposition == TruncateExisting || (disposition == OpenAlways && !exists) || !exists) {
                    _fileSystem.WriteAllBytes(hostPath, Array.Empty<byte>());
                }
            }

            _lastError = 0;
            return AllocFileHandle(new OpenWin32File(hostPath, wantRead, wantWrite));
        } catch (IOException) {
            _lastError = 5;
            return InvalidHandleValue;
        } catch (UnauthorizedAccessException) {
            _lastError = 5;
            return InvalidHandleValue;
        }
    }

    internal ulong WriteToSandboxedFile(OpenWin32File file, byte[] data, ulong writtenPtr) {
        try {
            byte[] existing = _fileSystem.FileExists(file.HostPath)
                ? _fileSystem.ReadAllBytes(file.HostPath)
                : Array.Empty<byte>();
            int newLen = Math.Max(existing.Length, file.Position + data.Length);
            if (newLen > MaxFileBytes) {
                _lastError = 112;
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

    internal ulong ReadFromSandboxedFile(OpenWin32File file, ulong dstPtr, int count, ulong readPtr) {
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
        } catch (X64TrapException) {
            return 0;
        }
    }

    internal ulong GetCurrentEpochMs() {
        DateTime utc = _clock.GetUtcNow();
        long ms = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return ms > 0 ? (ulong)ms : 1UL;
    }

    internal static string GetParentDirectory(string path) {
        int idx = path.LastIndexOf('\\');
        return idx > 2 ? path.Substring(0, idx) : string.Empty;
    }

    internal static uint ColorRefToArgb(uint colorRef) {
        uint r = colorRef & 0xFFu;
        uint g = (colorRef >> 8) & 0xFFu;
        uint b = (colorRef >> 16) & 0xFFu;
        return 0xFF00_0000u | (r << 16) | (g << 8) | b;
    }

    private void SeedDefaultEnvironment() {
        _env["COMPUTERNAME"] = "YGGDRASIL";
        _env["USERNAME"] = "SYSTEM";
        _env["OS"] = "Windows_NT";
        _env["SystemRoot"] = @"C:\Windows";
        _env["WINDIR"] = @"C:\Windows";
        _env["SystemDrive"] = "C:";
        _env["TEMP"] = @"C:\Temp";
        _env["TMP"] = @"C:\Temp";
        _env["PATH"] = @"C:\Windows\System32;C:\Windows";
        _env["HOMEDRIVE"] = "C:";
        _env["HOMEPATH"] = @"\Users\SYSTEM";
        _env["PROCESSOR_ARCHITECTURE"] = "AMD64";
        _env["NUMBER_OF_PROCESSORS"] = "1";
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
