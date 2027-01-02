#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

public enum LinuxFdKind {
    Stdin,
    Stdout,
    Stderr,
    RegularFile,
    Directory,
    VirtualFile,
    PipeRead,
    PipeWrite,
}

public sealed class LinuxPipeBuffer {
    public List<byte> Data { get; } = new();
    public bool WriteClosed { get; set; }
}

public sealed class LinuxFdEntry {
    public LinuxFdEntry(LinuxFdKind kind, string posixPath, string hostPath = "", bool canRead = true, bool canWrite = false, byte[]? virtualBytes = null, LinuxPipeBuffer? pipe = null) {
        Kind = kind;
        PosixPath = posixPath;
        HostPath = hostPath;
        CanRead = canRead;
        CanWrite = canWrite;
        VirtualBytes = virtualBytes;
        Pipe = pipe;
    }

    public LinuxFdKind Kind { get; }
    public string PosixPath { get; }
    public string HostPath { get; }
    public bool CanRead { get; }
    public bool CanWrite { get; }
    public int Position { get; set; }
    public uint Flags { get; set; }
    public byte[]? VirtualBytes { get; }
    public LinuxPipeBuffer? Pipe { get; }
    public int DirCursor { get; set; }
}

/// <summary>
/// Compatibility sandbox for a single Linux ELF64 (x86-64) process.
/// Maps POSIX root '/' strictly into C:\Yindows\Compat\Linux\&lt;SandboxId&gt;\rootfs\
/// and provides synthetic /dev/*, /proc/*, and /etc/hostname virtual files.
/// </summary>
public sealed class LinuxSandboxEnvironment : IX64ExecutionHost {
    public const int AtFdCwd = -100;
    public const int MaxStdioBytes = 64 * 1024;
    public const int MaxFileBytes = 512 * 1024;

    private readonly int _pid;
    private readonly string _appFileName;
    private readonly string _sandboxId;
    private readonly string _sandboxRoot;
    private readonly string _rootfsDir;
    private readonly string _executablePosixPath;
    private readonly string _commandLineJoined;
    private readonly X64VirtualMemory _memory;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly IHandleTable? _handleTable;
    private readonly Dictionary<int, int> _trackedFdHandles = new();
    private readonly Dictionary<int, LinuxFdEntry> _fds = new();
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly ulong _startEpochMs;
    private string _cwd = "/";
    private string _commName;
    private int _nextFd = 3;
    private uint _umask = 0x12u;
    private uint _rngState;

    public LinuxSandboxEnvironment(
        int pid,
        string appName,
        string executablePath,
        string[]? arguments,
        X64VirtualMemory memory,
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock,
        IHandleTable? handleTable = null
    ) {
        _pid = pid;
        _appFileName = string.IsNullOrWhiteSpace(appName) ? "linux_app" : appName;
        _sandboxId = SanitizeSandboxId(_appFileName);
        _sandboxRoot = $@"C:\Yindows\Compat\Linux\{_sandboxId}\";
        _rootfsDir = $@"C:\Yindows\Compat\Linux\{_sandboxId}\rootfs\";
        _executablePosixPath = string.IsNullOrWhiteSpace(executablePath) ? $"/bin/{_appFileName}" : executablePath;
        _commandLineJoined = arguments is { Length: > 0 }
            ? $"{_executablePosixPath}\0{string.Join("\0", arguments)}\0"
            : $"{_executablePosixPath}\0";
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _handleTable = handleTable;
        _startEpochMs = GetCurrentEpochMs();
        _rngState = unchecked((uint)(_startEpochMs ^ (ulong)(pid * 2654435761L)));
        _commName = _appFileName.Length > 15 ? _appFileName.Substring(0, 15) : _appFileName;

        _fds[0] = new LinuxFdEntry(LinuxFdKind.Stdin, "/dev/stdin", canRead: true, canWrite: false);
        _fds[1] = new LinuxFdEntry(LinuxFdKind.Stdout, "/dev/stdout", canRead: false, canWrite: true);
        _fds[2] = new LinuxFdEntry(LinuxFdKind.Stderr, "/dev/stderr", canRead: false, canWrite: true);
        TrackFdHandle(0, _fds[0]);
        TrackFdHandle(1, _fds[1]);
        TrackFdHandle(2, _fds[2]);
    }

    internal int Pid => _pid;
    internal X64VirtualMemory Memory => _memory;
    internal IFileSystemService FileSystem => _fileSystem;
    internal ISystemVolumeService Volumes => _volumes;
    internal IClock Clock => _clock;
    internal Dictionary<int, LinuxFdEntry> Fds => _fds;
    internal string Cwd { get => _cwd; set => _cwd = value; }
    internal string CommName { get => _commName; set => _commName = value.Length > 15 ? value.Substring(0, 15) : value; }
    internal uint Umask { get => _umask; set => _umask = value; }
    internal ulong StartEpochMs => _startEpochMs;
    internal string ExecutablePosixPath => _executablePosixPath;

    public string SandboxId => _sandboxId;
    public string SandboxRoot => _sandboxRoot;
    public string RootfsDir => _rootfsDir;
    public string StandardOutput => _stdout.ToString();
    public string StandardError => _stderr.ToString();

    public ulong HandleThunkCall(ulong thunkVa, ulong[] regs, ulong rsp) {
        throw new LinuxTrapException($"Unexpected import thunk call at 0x{thunkVa:X16} in Linux ELF64 process.");
    }

    public long HandleSyscall(ulong[] regs) {
        return LinuxSyscallDispatcher.Dispatch(this, regs);
    }

    internal int AllocFd(LinuxFdEntry entry, int minFd = 3) {
        int fd = Math.Max(minFd, _nextFd);
        while (_fds.ContainsKey(fd)) {
            fd++;
        }
        _fds[fd] = entry;
        TrackFdHandle(fd, entry);
        if (fd >= _nextFd) {
            _nextFd = fd + 1;
        }
        return fd;
    }

    public void CloseAllResources() {
        _fds.Clear();
        if (_handleTable is not null) {
            foreach (KeyValuePair<int, int> kv in _trackedFdHandles) {
                _handleTable.TryClose(kv.Value);
            }
        }
        _trackedFdHandles.Clear();
    }

    private void TrackFdHandle(int fd, LinuxFdEntry entry) {
        if (_handleTable is null) {
            return;
        }
        HandleKind kind = entry.Kind switch {
            LinuxFdKind.Directory => HandleKind.Directory,
            LinuxFdKind.PipeRead or LinuxFdKind.PipeWrite => HandleKind.Pipe,
            _ => HandleKind.File,
        };
        HandleRights rights = HandleRights.Close | HandleRights.Duplicate;
        if (entry.CanRead) {
            rights |= HandleRights.Read;
        }
        if (entry.CanWrite) {
            rights |= HandleRights.Write;
        }
        int id = _handleTable.Allocate(kind, rights, entry.PosixPath, entry);
        if (id > 0) {
            _trackedFdHandles[fd] = id;
        }
    }

    internal void AppendStdout(string text) => AppendCapped(_stdout, text);
    internal void AppendStderr(string text) => AppendCapped(_stderr, text);

    internal uint NextRandomU32() {
        uint x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x == 0 ? 0x2468_1357u : x;
        return _rngState;
    }

    public string NormalizePosixPath(int dirFd, string rawPath) {
        string p = (rawPath ?? string.Empty).Replace('\\', '/');
        string baseDir = _cwd;
        if (!p.StartsWith("/", StringComparison.Ordinal)) {
            if (dirFd != AtFdCwd && _fds.TryGetValue(dirFd, out LinuxFdEntry? dfd) && dfd is not null) {
                baseDir = dfd.PosixPath;
            }
            p = baseDir.TrimEnd('/') + "/" + p;
        }

        string[] parts = p.Split('/');
        List<string> stack = new();
        for (int i = 0; i < parts.Length; i++) {
            string seg = parts[i];
            if (seg.Length == 0 || seg == ".") {
                continue;
            }
            if (seg == "..") {
                // Clamp strictly at virtual '/' so nothing escapes rootfs.
                if (stack.Count > 0) {
                    stack.RemoveAt(stack.Count - 1);
                }
                continue;
            }
            stack.Add(seg);
        }

        return stack.Count == 0 ? "/" : "/" + string.Join("/", stack);
    }

    public bool TryResolveRootfsPath(string posixPath, bool forWrite, out string hostPath) {
        hostPath = string.Empty;
        string norm = NormalizePosixPath(AtFdCwd, posixPath);
        string rel = norm.TrimStart('/').Replace('/', '\\');
        string resolved = _rootfsDir + rel;
        if (ProtectedSystemPaths.IsProtectedSystemFile(resolved)) {
            return false;
        }
        if (forWrite && _volumes.IsDriveReadOnly(resolved)) {
            return false;
        }
        hostPath = resolved;
        return true;
    }

    internal bool TryGetVirtualFile(string posixPath, out byte[] bytes, out bool isCharDev) {
        isCharDev = false;
        switch (posixPath) {
            case "/dev/null":
                isCharDev = true;
                bytes = Array.Empty<byte>();
                return true;
            case "/dev/zero":
                isCharDev = true;
                bytes = new byte[4096];
                return true;
            case "/dev/urandom":
            case "/dev/random": {
                isCharDev = true;
                bytes = new byte[64];
                for (int i = 0; i < bytes.Length; i++) { bytes[i] = (byte)NextRandomU32(); }
                return true;
            }
            case "/etc/hostname":
                bytes = Encoding.UTF8.GetBytes("yggdrasil\n");
                return true;
            case "/proc/self/cmdline":
                bytes = Encoding.UTF8.GetBytes(_commandLineJoined);
                return true;
            case "/proc/self/exe":
                bytes = Encoding.UTF8.GetBytes(_executablePosixPath + "\n");
                return true;
            case "/proc/cpuinfo":
                bytes = Encoding.UTF8.GetBytes(
                    "processor\t: 0\n" +
                    "vendor_id\t: YggdrasilOS\n" +
                    "model name\t: Yggdrasil X64 Sandbox CPU\n" +
                    "flags\t\t: fpu sse sse2 cmov bswap syscall\n\n"
                );
                return true;
            case "/proc/uptime": {
                ulong upMs = GetCurrentEpochMs() - _startEpochMs + 1000UL;
                bytes = Encoding.UTF8.GetBytes($"{upMs / 1000UL}.{(upMs % 1000UL) / 10UL:D2} 0.00\n");
                return true;
            }
            case "/proc/version":
                bytes = Encoding.UTF8.GetBytes("Linux version 6.6.0-yggdrasil (yggdrasil@localdomain) #1 YggdrasilOS ELF64 Sandbox\n");
                return true;
            case "/proc/meminfo":
                bytes = Encoding.UTF8.GetBytes(
                    "MemTotal:         524288 kB\n" +
                    "MemFree:          262144 kB\n" +
                    "MemAvailable:     262144 kB\n"
                );
                return true;
            case "/proc/loadavg":
                bytes = Encoding.UTF8.GetBytes("0.05 0.02 0.00 1/1 100\n");
                return true;
            case "/proc/mounts":
                bytes = Encoding.UTF8.GetBytes("rootfs / fat32 rw 0 0\nproc /proc proc ro 0 0\n");
                return true;
            case "/etc/os-release":
                bytes = Encoding.UTF8.GetBytes(
                    "NAME=\"YggdrasilOS Linux Sandbox\"\n" +
                    "ID=yggdrasil\n" +
                    "VERSION_ID=\"6.6\"\n" +
                    "PRETTY_NAME=\"YggdrasilOS Linux ELF64 Sandbox\"\n"
                );
                return true;
            case "/etc/passwd":
                bytes = Encoding.UTF8.GetBytes("root:x:0:0:root:/root:/bin/sh\nuser:x:1000:1000:user:/home/user:/bin/sh\n");
                return true;
            case "/etc/group":
                bytes = Encoding.UTF8.GetBytes("root:x:0:\nuser:x:1000:\n");
                return true;
            default:
                bytes = Array.Empty<byte>();
                return false;
        }
    }

    internal ulong GetCurrentEpochMs() {
        DateTime utc = _clock.GetUtcNow();
        long ms = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return ms > 0 ? (ulong)ms : 1UL;
    }

    internal static string GetParentDirectory(string path) {
        int idx = path.TrimEnd('\\').LastIndexOf('\\');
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
        return sb.Length > 0 ? sb.ToString() : "linux_app";
    }

    private static void AppendCapped(StringBuilder sb, string text) {
        if (string.IsNullOrEmpty(text) || sb.Length >= MaxStdioBytes) {
            return;
        }
        int rem = MaxStdioBytes - sb.Length;
        sb.Append(text.Length <= rem ? text : text.Substring(0, rem));
    }
}
