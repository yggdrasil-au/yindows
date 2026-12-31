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
using yggdrasilKernel.OS.Execution.Win32;
using yggdrasilKernel.OS.Execution.X64;
using yggdrasilKernel.OS.PowerShell;

namespace Yggdrasil.Core.Tests;

public sealed class Phase3Win32SandboxTests {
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
        public FakeFileSystem(string[]? listedFiles = null) {
            _listedFiles = listedFiles;
        }
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => true;
        public void EnsureDirectory(string path) { }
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
        public void DeleteDirectory(string path, bool recursive = false) { }
        public string[] GetFiles(string path, string searchPattern = "*") => _listedFiles ?? Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class FakeCompositor : ICompositor {
        public int Width => 1280;
        public int Height => 720;
        public bool IsDirty => true;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool HasTrueTypeFont => false;
        public int ScalePercent => 100;
        public int? CustomScalePercent => 100;
        public int RectCount { get; private set; }
        public int CircleCount { get; private set; }
        public List<string> DrawnTexts { get; } = new();
        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => Math.Max(11, logicalPx);
        public void SetClipRect(UiRect? clipRect) { }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) { }
        public void InvalidateAll() { }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) => RectCount++;
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) => RectCount++;
        public void FillCircle(int centerX, int centerY, int radius, uint argb) => CircleCount++;
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) => DrawnTexts.Add(text);
        public int MeasureTextWidth(string text, int fontSize) => text.Length * 6;
        public int MeasureTextHeight(int fontSize) => 14;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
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
        public List<int> Closed { get; } = new();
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
        public bool CloseWindow(int windowId) {
            Closed.Add(windowId);
            return true;
        }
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

    private static string FindSamplePath(string fileName) {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null) {
            string marker = Path.Combine(dir.FullName, "yggdrasilKernel.csproj");
            if (File.Exists(marker)) {
                string sample = Path.Combine(dir.FullName, "Samples", "win", "bin", fileName);
                Assert.True(File.Exists(sample), $"Expected built sample at '{sample}'.");
                return sample;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root containing yggdrasilKernel.csproj.");
    }

    [Fact]
    public void HelloWinExe_ExecutesInWin32SandboxAndPrintsExpectedOutput() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("hello_win.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\hello_win.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessState.Exited, res.Process.State);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Hello from a REAL Windows PE32+ (.exe)!", res.StandardOutput);
        Assert.Contains("Sum 1..10 = 55", res.StandardOutput);
        Assert.True(res.Process.InstructionsExecuted > 0);
    }

    [Fact]
    public void SandboxIoExe_RedirectsWritesToCompatPrefixWithoutTouchingWindowsDir() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("sandbox_io.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\sandbox_io.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessState.Exited, res.Process.State);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Sandboxed Win32 file I/O works!", res.StandardOutput);
        Assert.Contains(@"C:\Yindows\Compat\Windows\sandbox_io\drive_c\Windows\win_test.txt", fs.Files.Keys);
        Assert.DoesNotContain(@"C:\Windows\win_test.txt", fs.Files.Keys);
    }

    [Fact]
    public void MsgBoxWinExe_OpensWin32DialogWindow_RendersAndCanBeKilled() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("msgbox_win.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeWindowManager wm = new();
        const string guestPath = @"C:\Yindows\Samples\Win\msgbox_win.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector, wm);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\", AllowGui: true));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessKind.Gui, res.Process.Kind);
        Assert.Equal(ProcessState.Running, res.Process.State);
        Assert.Single(wm.Opened);
        Assert.StartsWith("yggdrasil.win32.", wm.Opened[0].Desc.AppId, StringComparison.Ordinal);

        Win32DialogWindowClient dialog = Assert.IsType<Win32DialogWindowClient>(wm.Opened[0].Client);
        Assert.Equal("Yggdrasil Win32 Sandbox", dialog.Caption);

        FakeCompositor comp = new();
        dialog.Render(comp, new UiRect(0, 0, 460, 220), isFocused: true);
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Hello from a real Windows GUI .exe!", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Win32 Sandbox:", StringComparison.Ordinal));

        Assert.True(pm.KillProcess(res.Process.Pid, out _));
        Assert.Equal(ProcessState.Terminated, pm.GetProcess(res.Process.Pid)!.State);
        Assert.Contains(res.Process.WindowId!.Value, wm.Closed);
    }

    [Fact]
    public void FileExplorer_OpenConsoleWin32Exe_LaunchesSinglePidInPowerShell() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("hello_win.exe"));
        const string guestPath = @"C:\Yindows\Samples\Win\hello_win.exe";
        FakeFileSystem fs = new(new[] { guestPath });
        fs.Files[guestPath] = exe;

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
        explorer.NavigateTo(@"C:\Yindows\Samples\Win\");
        Assert.Single(explorer.Items);
        explorer.OpenItemAt(0);

        Assert.Single(wm.Opened);
        Assert.Equal("yggdrasil.terminal", wm.Opened[0].Desc.AppId);
        Assert.Contains("PowerShell", explorer.StatusText, StringComparison.Ordinal);
        TerminalClient term = Assert.IsType<TerminalClient>(wm.Opened[0].Client);
        Assert.Contains(term.OutputLines, l => l.Text.Contains("Sum 1..10 = 55", StringComparison.Ordinal));
        Assert.Single(pm.GetProcesses());
    }

    [Fact]
    public void X64CpuEmulator_TrapsOnInfiniteLoopFuelCapAndUnmappedMemory() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();

        // 1. Infinite loop: EB FE (jmp -2)
        const ulong imgBase = 0x1_4000_0000UL;
        X64VirtualMemory loopMem = new(imgBase, new byte[0x1000]);
        loopMem.WriteBytes(imgBase, new byte[] { 0xEB, 0xFE }, 0, 2);
        Pe32PlusImage loopImg = new(imgBase, imgBase, 0x1000, 3, loopMem, new Dictionary<ulong, (string Dll, string Func)>());
        Win32SandboxEnvironment loopSandbox = new(900, "loop", string.Empty, loopMem, fs, vols, clock, image: loopImg);
        X64CpuEmulator loopCpu = new();
        X64TrapException loopEx = Assert.Throws<X64TrapException>(() => loopCpu.Run(loopMem, imgBase, loopMem.InitialRsp, loopSandbox, true, 250));
        Assert.Contains("fuel", loopEx.Message, StringComparison.OrdinalIgnoreCase);

        // 2. Unmapped memory read: 48 8B 04 25 00 00 00 00 (mov rax, [0x0])
        X64VirtualMemory avMem = new(imgBase, new byte[0x1000]);
        avMem.WriteBytes(imgBase, new byte[] { 0x48, 0x8B, 0x04, 0x25, 0x00, 0x00, 0x00, 0x00 }, 0, 8);
        Pe32PlusImage avImg = new(imgBase, imgBase, 0x1000, 3, avMem, new Dictionary<ulong, (string Dll, string Func)>());
        Win32SandboxEnvironment avSandbox = new(901, "av", string.Empty, avMem, fs, vols, clock, image: avImg);
        X64CpuEmulator avCpu = new();
        X64TrapException avEx = Assert.Throws<X64TrapException>(() => avCpu.Run(avMem, imgBase, avMem.InitialRsp, avSandbox, true, 250));
        Assert.Contains("Access violation", avEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WinSysInfoExe_ExercisesRegistryEnvSystemInfoFindAndGetProcAddress() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("win_sysinfo.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\win_sysinfo.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessState.Exited, res.Process.State);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Computer: YGGDRASIL", res.StandardOutput);
        Assert.Contains("User: SYSTEM", res.StandardOutput);
        Assert.Contains("PageSize: 4096", res.StandardOutput);
        Assert.Contains("Env[YGG_WIN_TEST]: OK_ENV", res.StandardOutput);
        Assert.Contains("Registry: RegIsolatedOK", res.StandardOutput);
        Assert.Contains($"Dynamic GetCurrentProcessId: {res.Process.Pid}", res.StandardOutput);
        Assert.Contains("HeapAlloc byte[0]: 90", res.StandardOutput);
        Assert.Contains(@"C:\Yindows\Compat\Windows\win_sysinfo\reg\sandbox.reg", fs.Files.Keys);
        Assert.Contains(@"C:\Yindows\Compat\Windows\win_sysinfo\drive_c\Temp\probe.txt", fs.Files.Keys);
    }

    [Fact]
    public void WinCanvasExe_OpensGdiWindowAndRecordsDrawCommands() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("win_canvas.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeWindowManager wm = new();
        const string guestPath = @"C:\Yindows\Samples\Win\win_canvas.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector, wm);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\", AllowGui: true));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessKind.Gui, res.Process.Kind);
        Assert.Equal(ProcessState.Running, res.Process.State);
        Assert.Single(wm.Opened);

        Win32AppWindowClient client = Assert.IsType<Win32AppWindowClient>(wm.Opened[0].Client);
        Assert.Equal("Win32 GDI Canvas Demo", client.Title);
        Assert.True(client.CommandCount >= 8);

        FakeCompositor comp = new();
        client.Render(comp, new UiRect(0, 0, 520, 320), isFocused: true);
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Hello from real Win32 GDI", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("kernel32 + advapi32", StringComparison.Ordinal));
    }

    [Fact]
    public void Win32Sandbox_BlocksDotDotPathTraversal() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        X64VirtualMemory mem = new(0x1_4000_0000UL, new byte[4096]);
        Win32SandboxEnvironment env = new(200, "escape", string.Empty, mem, fs, vols, clock);

        Assert.False(env.TryResolveSandboxPath(@"C:\..\..\Windows\System32\cmd.exe", false, out _));
        Assert.True(env.TryResolveSandboxPath(@"C:\Windows\win_test.txt", true, out string host));
        Assert.StartsWith(@"C:\Yindows\Compat\Windows\escape\drive_c\", host, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WinExtrasExe_ExercisesShlwapiShell32WinmmOle32Ws2AndMemStats() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("win_extras.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\win_extras.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("FileName: win_extras.exe, Ext: .exe", res.StandardOutput);
        Assert.Contains(@"Combined: C:\Windows\System32\kernel32.dll", res.StandardOutput);
        Assert.Contains(@"Profile: C:\Users\SYSTEM, Admin: 1", res.StandardOutput);
        Assert.Contains(@"Expanded: C:\Windows\Temp", res.StandardOutput);
        Assert.Contains("TotalPhys MiB: 512", res.StandardOutput);
        Assert.Contains("CoTaskMem byte: 119", res.StandardOutput);
        Assert.Contains("WS2 Hostname: YGGDRASIL, htons(0x1234): 13330", res.StandardOutput);
    }

    [Fact]
    public void WinNtCrtExe_ExercisesNtdllAndGdiDeviceCaps() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("win_nt_crt.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\win_nt_crt.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("NT Version: 10.0.19045", res.StandardOutput);
        Assert.Contains("ANSI_STRING len: 11", res.StandardOutput);
        Assert.Contains($"NtQueryInfo PID: {res.Process.Pid}", res.StandardOutput);
        Assert.Contains("RtlHeap byte: 66", res.StandardOutput);
        Assert.Contains(@"Drives: C:\", res.StandardOutput);
        Assert.Contains("TZ char0: 85", res.StandardOutput); // 'U'
        Assert.Contains("GDI DPI=96 BPP=32 DblClick=500 MapVK=65", res.StandardOutput);
    }

    [Fact]
    public void WinCrtFileMapExe_ExercisesPipeFileMappingCrtFileAndTokenApis() {
        byte[] exe = File.ReadAllBytes(FindSamplePath("win_crt_filemap.exe"));
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        const string guestPath = @"C:\Yindows\Samples\Win\win_crt_filemap.exe";
        fs.Files[guestPath] = exe;

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(guestPath, Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Pipe: win32-pipe-ok", res.StandardOutput);
        Assert.Contains("CRT FILE*: crt-file-stream-ok", res.StandardOutput);
        Assert.Contains("MapView: crt-file-stream-ok", res.StandardOutput);
        Assert.Contains("toupper('y')=Y isdigit('7')=1 _stricmp=0", res.StandardOutput);
        Assert.Contains("RegGetValue: YggdrasilOS Win32 Sandbox", res.StandardOutput);
        Assert.Contains("TokenElevation=1", res.StandardOutput);
    }
}
