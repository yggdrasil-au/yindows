#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.Terminal;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Execution.Linux;
using yggdrasilKernel.OS.Execution.X64;
using yggdrasilKernel.OS.PowerShell;

namespace Yggdrasil.Core.Tests;

public sealed class Phase3LinuxElfSandboxTests {
    private sealed class FakeClock : IClock {
        private readonly DateTime _now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        public DateTime GetUtcNow() => _now;
        public string GetFormattedUtcTime() => _now.ToString("O");
    }

    private sealed class FakeVolumeService : ISystemVolumeService {
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 1024 * 1024; freeBytes = 512 * 1024; return true; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { totalBytes = 1024 * 1024; freeBytes = 512 * 1024; isScanning = false; return true; }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    private sealed class FakeFileSystem : IFileSystemService {
        private readonly string[]? _listedFiles;
        public FakeFileSystem(string[]? listedFiles = null) { _listedFiles = listedFiles; }
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => _listedFiles is not null || Dirs.Contains(path.TrimEnd('\\')) || path.EndsWith(@":\", StringComparison.Ordinal);
        public void EnsureDirectory(string path) => Dirs.Add(path.TrimEnd('\\'));
        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(Files[path]);
        public void WriteAllText(string path, string content) => Files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => Files[path];
        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] all = Files[path];
            int take = Math.Min(all.Length, maxBytes);
            byte[] slice = new byte[take];
            Array.Copy(all, slice, take);
            return slice;
        }
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => Files[destinationPath] = Files[sourcePath];
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { Files[destinationPath] = Files[sourcePath]; Files.Remove(sourcePath); }
        public void DeleteFile(string path) => Files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) => Dirs.Remove(path.TrimEnd('\\'));
        public string[] GetFiles(string path, string searchPattern = "*") {
            if (_listedFiles is not null) { return _listedFiles; }
            string prefix = path.TrimEnd('\\') + "\\";
            List<string> matches = new();
            foreach (string key in Files.Keys) {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    string rem = key.Substring(prefix.Length);
                    if (rem.IndexOf('\\') < 0) { matches.Add(key); }
                }
            }
            return matches.ToArray();
        }
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class FakeWindowHost : IWindowHost {
        public int WindowId => 1;
        public string Title { get; private set; } = string.Empty;
        public void Invalidate() { }
        public void SetTitle(string title) => Title = title;
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }

    private sealed class FakeWindowManager : IWindowManager {
        private int _nextId = 1;
        public List<(int Id, IAppDescriptor Desc, IWindowClient Client)> Opened { get; } = new();
        public bool HasOpenWindows => Opened.Count > 0;
        public int? FocusedWindowId => Opened.Count > 0 ? Opened[Opened.Count - 1].Id : null;
        public IReadOnlyList<WindowSnapshot> GetWindows() => Array.Empty<WindowSnapshot>();
        public void SetWorkArea(UiRect workArea) { }
        public int OpenApp(IAppDescriptor descriptor) {
            int id = _nextId++;
            IWindowClient client = descriptor.CreateClient();
            Opened.Add((id, descriptor, client));
            client.OnOpen(new FakeWindowHost(), new UiRect(0, 0, descriptor.DefaultWidth, descriptor.DefaultHeight));
            return id;
        }
        public bool CloseWindow(int windowId) => true;
        public bool FocusWindow(int windowId) => true;
        public bool ToggleMinimize(int windowId) => true;
        public bool ToggleMaximize(int windowId) => true;
        public void ClearFocus() { }
        public void CloseAll() => Opened.Clear();
        public bool ConsumeDisplayRefreshRequest() => false;
        public bool ConsumeBackgroundRefreshRequest() => false;
        public bool Update(UiInputSnapshot input, DateTime localNow) => false;
        public void Render(ICompositor compositor) { }
    }

    private sealed class FakeLog : IKernelLog {
        public void Log(LogLevel level, string source, string message) { }
        public void Debug(string source, string message) { }
        public void Info(string source, string message) { }
        public void Warning(string source, string message) { }
        public void Error(string source, string message) { }
        public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 512) => Array.Empty<LogEntry>();
        public void AttachSink(IKernelLogSink sink) { }
        public void DetachSink() { }
    }

    private sealed class FakeDisplay : IDisplayModeController {
        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1280;
        public int ScreenHeight => 720;
        public DisplayInfo GetDisplayInfo() => new("Test", "Test", 1280, 720, 32, false, false, null, null);
        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() => Array.Empty<DisplayResolution>();
        public void ConfigurePreferredResolution(int? width, int? height) { }
        public bool TrySelectResolution(int width, int height, out string message) { message = string.Empty; return true; }
        public void ClearPreferredResolution() { }
        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
    }

    private sealed class FakeRegistry : IRegistryService {
        public bool IsVolatileFallback => true;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public bool TryGetEntry(string key, out RegistryEntry? entry) { entry = null; return false; }
        public string GetString(string key, string defaultValue = "") => defaultValue;
        public int GetInt(string key, int defaultValue = 0) => defaultValue;
        public bool GetBool(string key, bool defaultValue = false) => defaultValue;
        public void SetString(string key, string value) { }
        public void SetInt(string key, int value) { }
        public void SetBool(string key, bool value) { }
        public bool DeleteKey(string key) => false;
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) => Array.Empty<RegistryEntry>();
    }

    private sealed class FakeAccounts : IAccountService {
        private readonly UserAccount _sys = new("sys", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        public bool IsVolatileFallback => true;
        public bool Load() => true;
        public bool Save() => true;
        public IReadOnlyList<UserAccount> ListAccounts() => new[] { _sys };
        public UserAccount? FindByUsername(string username) => _sys;
        public UserAccount GetDefaultAccount() => _sys;
        public AuthResult Authenticate(string username, string? password) => new(true, _sys, "OK");
        public bool CreateAccount(string username, string? password, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
        public bool SetPassword(string username, string? newPassword, out string error) { error = string.Empty; return true; }
        public bool DeleteAccount(string username, out string error) { error = string.Empty; return true; }
        public bool VerifyCredentials(string username, string? password, out UserAccount? account, out string error) { account = _sys; error = string.Empty; return true; }
        public bool UpdateAccount(string username, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
    }

    private sealed class FakeSession : ISessionManager {
        public SessionState State => SessionState.Active;
        public UserAccount? ActiveAccount => new("sys", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        public void SignIn(UserAccount account) { }
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() { }
    }

    private sealed class FakeTime : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "UTC";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => Array.Empty<TimeZoneSummary>();
        public DateTime GetUtcNow() => DateTime.UtcNow;
        public DateTime GetLocalNow() => DateTime.UtcNow;
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => "12:00";
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    private sealed class StubHost : IX64ExecutionHost {
        public ulong HandleThunkCall(ulong thunkVa, ulong[] regs, ulong rsp) => 0;
        public long HandleSyscall(ulong[] regs) => 42;
    }

    private static string FindLinuxSamplePath(string fileName) {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null) {
            if (File.Exists(Path.Combine(dir.FullName, "yggdrasilKernel.csproj"))) {
                string sample = Path.Combine(dir.FullName, "Samples", "linux", "bin", fileName);
                Assert.True(File.Exists(sample), $"Expected built sample at '{sample}'.");
                return sample;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    [Fact]
    public void HelloLinuxElf_ExecutesUnamePidClockRandomAndPrimes() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("hello_linux.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\hello_linux.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal("Linux ELF64", res.Process.PersonalityName);
        Assert.Equal(ProcessState.Exited, res.Process.State);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Hello from a REAL Linux x86-64 ELF64 binary!", res.StandardOutput);
        Assert.Contains("uname: Linux yggdrasil 6.6.0-yggdrasil x86_64", res.StandardOutput);
        Assert.Contains($"PID: {res.Process.Pid}", res.StandardOutput);
        Assert.Contains("Primes <= 100: 25", res.StandardOutput);
    }

    [Fact]
    public void LinuxFsElf_IsolatesRootfsAndClampsTraversalAndReadsProc() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("linux_fs.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\linux_fs.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("getcwd: /", res.StandardOutput);
        Assert.Contains("/etc/hostname: yggdrasil", res.StandardOutput);
        Assert.Contains("Yggdrasil X64 Sandbox CPU", res.StandardOutput);
        Assert.Contains("Sandboxed Linux ELF64 file I/O works!", res.StandardOutput);
        Assert.Contains("getdents64(/tmp): ", res.StandardOutput);
        Assert.Contains("hello.txt", res.StandardOutput);
        Assert.Contains(@"C:\Yindows\Compat\Linux\linux_fs\rootfs\tmp\hello.txt", fs.Files.Keys);
        // Traversal "/../../../Windows/win_escape.txt" must be clamped inside rootfs, never touching C:\Windows\
        Assert.DoesNotContain(@"C:\Windows\win_escape.txt", fs.Files.Keys);
        Assert.Contains(@"C:\Yindows\Compat\Linux\linux_fs\rootfs\Windows\win_escape.txt", fs.Files.Keys);
    }

    [Fact]
    public void LinuxMemElf_ExecutesBrkMmapArchPrctlWritevPipeSysinfoAndSse2() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("linux_mem.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\linux_mem.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("brk delta: 4096", res.StandardOutput);
        Assert.Contains("mmap value: 0x1122334455667788", res.StandardOutput);
        Assert.Contains("FS TLS[1]: 0xCAFEBABE12345678 (OK)", res.StandardOutput);
        Assert.Contains("writev: scatter-gather works!", res.StandardOutput);
        Assert.Contains("pipe: pipe-ok", res.StandardOutput);
        Assert.Contains("sysinfo RAM MiB: 512", res.StandardOutput);
        Assert.Contains("SSE2 (12.5+3)*2 = 31", res.StandardOutput);
    }

    [Fact]
    public void FileExplorer_OpenLinuxElf_LaunchesSinglePidInPowerShell() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("hello_linux.elf"));
        const string guestPath = @"C:\Yindows\Samples\Linux\hello_linux.elf";
        FakeFileSystem fs = new(new[] { guestPath });
        fs.Files[guestPath] = elf;

        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeLog log = new();
        FakeWindowManager wm = new();
        FakeDisplay display = new();
        FakeRegistry reg = new();
        FakeAccounts accounts = new();
        FakeSession session = new();
        FakeTime time = new();

        ExecutableDispatcher dispatcher = new(detector, null, log);
        ProcessManager pm = new(fs, vols, clock, detector, wm, log);
        PowerShellEngine engine = new(vols, fs, reg, accounts, session, time, display, dispatcher, wm, log, null, pm);
        pm.SetConsoleHostLauncher(new TerminalConsoleHostLauncher(wm, engine, log));

        FileExplorerClient explorer = new(vols, fs, dispatcher, log, null, null, pm);
        explorer.OnOpen(new FakeWindowHost(), new UiRect(0, 0, 960, 600));
        explorer.NavigateTo(@"C:\Yindows\Samples\Linux\");
        Assert.Single(explorer.Items);
        explorer.OpenItemAt(0);

        Assert.Single(wm.Opened);
        Assert.Equal("yggdrasil.terminal", wm.Opened[0].Desc.AppId);
        TerminalClient term = Assert.IsType<TerminalClient>(wm.Opened[0].Client);
        Assert.Contains(term.OutputLines, l => l.Text.Contains("Primes <= 100: 25", StringComparison.Ordinal));
        Assert.Single(pm.GetProcesses());
    }

    [Fact]
    public void X64CpuEmulator_SupportsExpandedInstructions() {
        // ENDBR64 (F3 0F 1E FA), BSWAP EAX (0F C8), SYSCALL (0F 05 -> returns 42), RET (C3)
        byte[] code = new byte[] {
            0xF3, 0x0F, 0x1E, 0xFA,
            0xB8, 0x01, 0x02, 0x03, 0x04,
            0x0F, 0xC8,
            0x0F, 0x05,
            0xC3,
        };
        X64VirtualMemory mem = new(0x400000UL, new byte[4096]);
        mem.WriteBytes(0x400000UL, code, 0, code.Length);
        X64CpuEmulator cpu = new();
        int ret = cpu.Run(mem, 0x400000UL, mem.InitialRsp, new StubHost(), pushReturnSentinel: true, 100);
        Assert.Equal(42, ret);
    }

    [Fact]
    public void LinuxSysExtElf_ExercisesStatfsPrctlGetcpuMemfdAndProcVirtualFiles() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("linux_sys_ext.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\linux_sys_ext.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("prctl name: ygg-ext-test", res.StandardOutput);
        Assert.Contains("statfs bsize=4096 blocks=262144", res.StandardOutput);
        Assert.Contains("getcpu: cpu=0 node=0", res.StandardOutput);
        Assert.Contains("getrusage rc=0", res.StandardOutput);
        Assert.Contains("memfd: memfd-data-ok", res.StandardOutput);
        Assert.Contains("ID=yggdrasil", res.StandardOutput);
        Assert.Contains("MemTotal:", res.StandardOutput);
    }

    [Fact]
    public void LinuxPipeCopyElf_ExercisesSendfileCopyFileRangeEventfdAndRenameat2() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("linux_pipe_copy.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\linux_pipe_copy.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("sendfile bytes=28 new_off=28", res.StandardOutput);
        Assert.Contains("cfr bytes=28 text=copied-via-sendfile-and-cfr!", res.StandardOutput);
        Assert.Contains("faccessat2 moved rc=0", res.StandardOutput);
        Assert.Contains("eventfd2 val=7", res.StandardOutput);
        Assert.Contains("mlock=0 syncfs=0 futex=0", res.StandardOutput);
        Assert.Contains(@"C:\Yindows\Compat\Linux\linux_pipe_copy\rootfs\tmp\dst1_moved.txt", fs.Files.Keys);
    }

    [Fact]
    public void LinuxPieArgsElf_LoadsEtDynPieWithArgvAndTestsSchedFlockLink() {
        byte[] elf = File.ReadAllBytes(FindLinuxSamplePath("linux_pie_args.elf"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Linux\linux_pie_args.elf";
        fs.Files[guestPath] = elf;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, new[] { "alpha", "beta" }, @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("argc=3", res.StandardOutput);
        Assert.Contains("argv[1]=alpha", res.StandardOutput);
        Assert.Contains("argv[2]=beta", res.StandardOutput);
        Assert.Contains("personality=0", res.StandardOutput);
        Assert.Contains("sched_affinity rc=8 mask=1", res.StandardOutput);
        Assert.Contains("pread_after_trunc=HELLO_PIE", res.StandardOutput);
        Assert.Contains("link+unlink=ok", res.StandardOutput);
        Assert.Contains(@"C:\Yindows\Compat\Linux\linux_pie_args\rootfs\tmp\pie_hardlink.txt", fs.Files.Keys);
    }

    [Fact]
    public void LinuxSyscalls_EnforceMprotect_FdChecks_NanosleepValidation_AndExplicitEnosys() {
        X64VirtualMemory mem = new(0x40_0000UL, new byte[4096]);
        FakeFileSystem fs = new();
        LinuxSandboxEnvironment env = new(123, "syscall_test", "/bin/test", null, mem, fs, new FakeVolumeService(), new FakeClock());

        ulong[] Call(ulong nr, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0) {
            ulong[] r = new ulong[16];
            r[X64CpuEmulator.RAX] = nr;
            r[X64CpuEmulator.RDI] = a1;
            r[X64CpuEmulator.RSI] = a2;
            r[X64CpuEmulator.RDX] = a3;
            r[X64CpuEmulator.R10] = a4;
            return r;
        }

        // mprotect: unaligned -> EINVAL, unmapped -> ENOMEM, valid read-only -> traps write.
        ulong page = mem.MapRegion(0, 4096, "prot-page", writable: true);
        Assert.Equal(-22L, env.HandleSyscall(Call(10, page + 1, 4096, 1)));
        Assert.Equal(-12L, env.HandleSyscall(Call(10, 0x1000_0000UL, 4096, 1)));
        Assert.Equal(0L, env.HandleSyscall(Call(10, page, 4096, 1))); // PROT_READ
        Assert.Throws<X64TrapException>(() => mem.WriteU8(page, 0x42));
        Assert.Equal(0L, env.HandleSyscall(Call(10, page, 4096, 3))); // PROT_READ | PROT_WRITE
        mem.WriteU8(page, 0x42);

        // fd checks on fsync (74) and flock (73).
        Assert.Equal(-9L, env.HandleSyscall(Call(74, 999)));
        Assert.Equal(-9L, env.HandleSyscall(Call(73, 999, 2)));
        Assert.Equal(0L, env.HandleSyscall(Call(74, 1)));

        // nanosleep (35) validation.
        Assert.Equal(-14L, env.HandleSyscall(Call(35, 0, 0))); // EFAULT
        mem.WriteU64(page, 0);
        mem.WriteU64(page + 8, 1_500_000_000UL); // invalid tv_nsec
        Assert.Equal(-22L, env.HandleSyscall(Call(35, page, 0)));
        mem.WriteU64(page + 8, 1000UL);
        Assert.Equal(0L, env.HandleSyscall(Call(35, page, 0)));

        // getpgid (121) & setuid (105).
        Assert.Equal(123L, env.HandleSyscall(Call(121, 0)));
        Assert.Equal(-3L, env.HandleSyscall(Call(121, 9999))); // ESRCH
        Assert.Equal(-1L, env.HandleSyscall(Call(105, 0)));    // EPERM
        Assert.Equal(0L, env.HandleSyscall(Call(105, 1000)));

        // Unsupported subsystems explicitly return -ENOSYS (-38).
        Assert.Equal(-38L, env.HandleSyscall(Call(232))); // epoll_wait
        Assert.Equal(-38L, env.HandleSyscall(Call(233))); // epoll_ctl
        Assert.Equal(-38L, env.HandleSyscall(Call(270))); // pselect6
        Assert.Equal(-38L, env.HandleSyscall(Call(271))); // ppoll
        Assert.Equal(-38L, env.HandleSyscall(Call(237))); // mbind
    }
}
