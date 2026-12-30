#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using Yggdrasil.AssetSeeder;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.SystemMonitor;
using yggdrasilKernel.Apps.Terminal;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Execution.Wasm;
using yggdrasilKernel.OS.PowerShell;

namespace Yggdrasil.Core.Tests;

public sealed class Phase3WasmExecutionTests {
    private sealed class FakeClock : IClock {
        private DateTime _now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        public DateTime GetUtcNow() => _now;
        public string GetFormattedUtcTime() => _now.ToString("O");
    }

    private sealed class FakeVolumeService : ISystemVolumeService {
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 1024; freeBytes = 512; return true; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { totalBytes = 1024; freeBytes = 512; isScanning = false; return true; }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    private sealed class FakeFileSystem : IFileSystemService {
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
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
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

    private sealed class FakeWindowManager : IWindowManager {
        private int _nextId = 1;
        public List<(int Id, IAppDescriptor Desc, IWindowClient Client)> Opened { get; } = new();
        public List<int> Closed { get; } = new();
        public bool HasOpenWindows => Opened.Count > 0;
        public int? FocusedWindowId => Opened.Count > 0 ? Opened[0].Id : null;
        public IReadOnlyList<WindowSnapshot> GetWindows() => Array.Empty<WindowSnapshot>();
        public void SetWorkArea(UiRect workArea) { }
        public int OpenApp(IAppDescriptor descriptor) {
            int id = _nextId++;
            IWindowClient client = descriptor.CreateClient();
            Opened.Add((id, descriptor, client));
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

    private sealed class FakeWindowHost : IWindowHost {
        public int WindowId => 1;
        public string Title { get; private set; } = string.Empty;
        public void Invalidate() { }
        public void SetTitle(string title) => Title = title;
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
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

    [Fact]
    public void BinaryHeaderDetector_IdentifiesValidTruncatedAndBadVersionWasm() {
        BinaryHeaderDetector detector = new();

        byte[] valid = WasmSampleBuilder.BuildHelloWasm();
        ExecutableProbeInfo pValid = detector.InspectHeader("hello.wasm", valid);
        Assert.Equal(ExecutableFormat.Wasm, pValid.Format);
        Assert.Equal("wasm32", pValid.TargetArchitecture);
        Assert.True(pValid.IsValidHeader);

        ExecutableProbeInfo pTrunc = detector.InspectHeader("tiny.wasm", new byte[] { 0x00, 0x61, 0x73, 0x6D });
        Assert.Equal(ExecutableFormat.Wasm, pTrunc.Format);
        Assert.False(pTrunc.IsValidHeader);

        ExecutableProbeInfo pBadVer = detector.InspectHeader("v2.wasm", new byte[] { 0x00, 0x61, 0x73, 0x6D, 0x02, 0x00, 0x00, 0x00 });
        Assert.Equal(ExecutableFormat.Wasm, pBadVer.Format);
        Assert.False(pBadVer.IsValidHeader);
    }

    [Fact]
    public void HelloWasm_ExecutesLoopAndPrintsPidAndFibonacci55() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        fs.Files[@"C:\Yindows\Samples\hello.wasm"] = WasmSampleBuilder.BuildHelloWasm();

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(@"C:\Yindows\Samples\hello.wasm", Array.Empty<string>(), @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessState.Exited, res.Process.State);
        Assert.Equal(0, res.Process.ExitCode);
        Assert.Contains("Hello from Yggdrasil WebAssembly!", res.StandardOutput);
        Assert.Contains($"PID: {res.Process.Pid}", res.StandardOutput);
        Assert.Contains("Fibonacci(10) = 55", res.StandardOutput);
        Assert.True(res.Process.InstructionsExecuted > 50);
    }

    [Fact]
    public void SysInfoWasm_ReadsArgsAndFileViaSyscall() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        fs.Files[@"C:\Yindows\Samples\sysinfo.wasm"] = WasmSampleBuilder.BuildSysInfoWasm();
        fs.Files[@"C:\test.txt"] = Encoding.UTF8.GetBytes("HELLO_WASM_FS");

        ProcessManager pm = new(fs, vols, clock, detector);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(@"C:\Yindows\Samples\sysinfo.wasm", new[] { @"C:\test.txt" }, @"C:\"));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Contains("Args: 1", res.StandardOutput);
        Assert.Contains(@"Target: C:\test.txt", res.StandardOutput);
        Assert.Contains("HELLO_WASM_FS", res.StandardOutput);
    }

    [Fact]
    public void BounceGuiWasm_LaunchesWindow_UpdatesAndRenders_AndCanBeKilled() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeWindowManager wm = new();
        fs.Files[@"C:\Yindows\Samples\bounce.wasm"] = WasmSampleBuilder.BuildBounceGuiWasm();

        ProcessManager pm = new(fs, vols, clock, detector, wm);
        ProcessExecutionResult res = pm.Launch(new ProcessStartRequest(@"C:\Yindows\Samples\bounce.wasm", Array.Empty<string>(), @"C:\", AllowGui: true));

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.Equal(ProcessKind.Gui, res.Process.Kind);
        Assert.Equal(ProcessState.Running, res.Process.State);
        Assert.Single(wm.Opened);
        Assert.Equal("WASM Bounce Demo", wm.Opened[0].Desc.DisplayName);

        IWindowClient client = wm.Opened[0].Client;
        FakeWindowHost host = new();
        FakeCompositor comp = new();
        client.OnOpen(host, new UiRect(0, 0, 520, 340));
        client.Update(new UiInputSnapshot(100, 100, false, false, false, false, 0, false, Array.Empty<UiKeyPress>()), DateTime.UtcNow, true);
        client.Render(comp, new UiRect(0, 0, 520, 340), true);

        Assert.True(comp.RectCount >= 2);
        Assert.True(comp.CircleCount >= 2);
        Assert.Contains(comp.DrawnTexts, t => t.Contains("WebAssembly 1.0", StringComparison.Ordinal));

        Assert.True(pm.KillProcess(res.Process.Pid, out _));
        Assert.Equal(ProcessState.Terminated, pm.GetProcess(res.Process.Pid)!.State);
        Assert.Contains(res.Process.WindowId!.Value, wm.Closed);
    }

    [Fact]
    public void WasmInterpreter_TrapsOnInfiniteLoop_DivideByZero_AndOobMemory() {
        // 1. Infinite loop hits fuel cap cleanly.
        byte[] infLoop = new byte[] {
            0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
            0x01, 0x04, 0x01, 0x60, 0x00, 0x00,
            0x03, 0x02, 0x01, 0x00,
            0x07, 0x0A, 0x01, 0x06, (byte)'_', (byte)'s', (byte)'t', (byte)'a', (byte)'r', (byte)'t', 0x00, 0x00,
            0x0A, 0x09, 0x01, 0x07, 0x00, 0x03, 0x40, 0x0C, 0x00, 0x0B, 0x0B
        };
        WasmModule mLoop = WasmBinaryDecoder.Decode(infLoop);
        WasmInstance iLoop = new(mLoop, Array.Empty<Func<WasmInstance, WasmValue[], WasmValue[]>>());
        WasmInterpreter vm = new();
        WasmTrapException loopEx = Assert.Throws<WasmTrapException>(() => vm.Invoke(iLoop, 0, Array.Empty<WasmValue>(), maxFuel: 200));
        Assert.Contains("fuel", loopEx.Message, StringComparison.OrdinalIgnoreCase);

        // 2. Integer divide by zero traps cleanly.
        byte[] divZero = new byte[] {
            0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
            0x01, 0x05, 0x01, 0x60, 0x00, 0x01, 0x7F,
            0x03, 0x02, 0x01, 0x00,
            0x0A, 0x09, 0x01, 0x07, 0x00, 0x41, 0x0A, 0x41, 0x00, 0x6D, 0x0B
        };
        WasmModule mDiv = WasmBinaryDecoder.Decode(divZero);
        WasmInstance iDiv = new(mDiv, Array.Empty<Func<WasmInstance, WasmValue[], WasmValue[]>>());
        WasmTrapException divEx = Assert.Throws<WasmTrapException>(() => vm.Invoke(iDiv, 0, Array.Empty<WasmValue>(), maxFuel: 100));
        Assert.Contains("divide by zero", divEx.Message, StringComparison.OrdinalIgnoreCase);

        // 3. Out-of-bounds memory read traps cleanly.
        byte[] oobMem = new byte[] {
            0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
            0x01, 0x05, 0x01, 0x60, 0x00, 0x01, 0x7F,
            0x03, 0x02, 0x01, 0x00,
            0x05, 0x03, 0x01, 0x00, 0x01,
            0x0A, 0x0B, 0x01, 0x09, 0x00, 0x41, 0x80, 0x80, 0x04, 0x28, 0x02, 0x00, 0x0B
        };
        WasmModule mOob = WasmBinaryDecoder.Decode(oobMem);
        WasmInstance iOob = new(mOob, Array.Empty<Func<WasmInstance, WasmValue[], WasmValue[]>>());
        WasmTrapException oobEx = Assert.Throws<WasmTrapException>(() => vm.Invoke(iOob, 0, Array.Empty<WasmValue>(), maxFuel: 100));
        Assert.Contains("Out-of-bounds", oobEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PowerShell_RunsWasmDirectlyAndTracksProcessesInSysMon() {
        FakeFileSystem fs = new();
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

        fs.Files[@"C:\Yindows\Samples\hello.wasm"] = WasmSampleBuilder.BuildHelloWasm();
        ExecutableDispatcher dispatcher = new(detector, null, log);
        ProcessManager pm = new(fs, vols, clock, detector, wm, log);
        PowerShellEngine engine = new(vols, fs, reg, accounts, session, time, display, dispatcher, wm, log, null, pm);
        IPowerShellSession ps = engine.CreateSession(@"C:\");

        PsExecutionResult runRes = ps.Execute(@"C:\Yindows\Samples\hello.wasm");
        Assert.True(runRes.Succeeded);
        Assert.Contains(runRes.Output, line => line.Text.Contains("Fibonacci(10) = 55", StringComparison.Ordinal));

        PsExecutionResult listRes = ps.Execute("Get-Process");
        Assert.True(listRes.Succeeded);
        Assert.Contains(listRes.Output, line => line.Text.Contains("hello.wasm", StringComparison.Ordinal));

        SystemMonitorClient sysMon = new(clock, log, vols, display, session, reg, wm, null, pm);
        FakeWindowHost host = new();
        FakeCompositor comp = new();
        sysMon.OnOpen(host, new UiRect(0, 0, 860, 540));
        sysMon.SelectTab(SystemMonitorTab.Processes);
        sysMon.Render(comp, new UiRect(0, 0, 860, 540), isFocused: true);
        Assert.Contains(comp.DrawnTexts, t => t.Contains("External Processes", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("hello.wasm", StringComparison.Ordinal));
    }

    private sealed class ImmediateOpenWindowManager : IWindowManager {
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

    private sealed class SampleListingFileSystem : IFileSystemService {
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
        public string[] GetFiles(string path, string searchPattern = "*") => new[] { @"C:\Yindows\Samples\hello.wasm" };
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    [Fact]
    public void ConsoleWasm_WithSpawnConsoleHost_LaunchesSinglePidInTerminalWindow() {
        FakeFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeLog log = new();
        ImmediateOpenWindowManager wm = new();
        FakeDisplay display = new();
        FakeRegistry reg = new();
        FakeAccounts accounts = new();
        FakeSession session = new();
        FakeTime time = new();

        fs.Files[@"C:\Yindows\Samples\hello.wasm"] = WasmSampleBuilder.BuildHelloWasm();
        ExecutableDispatcher dispatcher = new(detector, null, log);
        ProcessManager pm = new(fs, vols, clock, detector, wm, log);
        PowerShellEngine engine = new(vols, fs, reg, accounts, session, time, display, dispatcher, wm, log, null, pm);
        TerminalConsoleHostLauncher launcher = new(wm, engine, log);
        pm.SetConsoleHostLauncher(launcher);

        ProcessExecutionResult res = pm.Launch(
            new ProcessStartRequest(@"C:\Yindows\Samples\hello.wasm", Array.Empty<string>(), @"C:\Yindows\Samples\", SpawnConsoleHost: true)
        );

        Assert.True(res.Succeeded, res.DiagnosticMessage);
        Assert.NotNull(res.Process.WindowId);
        Assert.Single(wm.Opened);
        Assert.Equal("yggdrasil.terminal", wm.Opened[0].Desc.AppId);
        TerminalClient term = Assert.IsType<TerminalClient>(wm.Opened[0].Client);
        Assert.Contains(term.OutputLines, l => l.Text.Contains("Fibonacci(10) = 55", StringComparison.Ordinal));
        // Exactly one process entry created (no duplicate PID).
        Assert.Single(pm.GetProcesses());
    }

    [Fact]
    public void FileExplorer_OpenConsoleWasm_LaunchesInTerminalInsteadOfTextPreview() {
        SampleListingFileSystem fs = new();
        FakeVolumeService vols = new();
        FakeClock clock = new();
        BinaryHeaderDetector detector = new(fs);
        FakeLog log = new();
        ImmediateOpenWindowManager wm = new();
        FakeDisplay display = new();
        FakeRegistry reg = new();
        FakeAccounts accounts = new();
        FakeSession session = new();
        FakeTime time = new();

        fs.Files[@"C:\Yindows\Samples\hello.wasm"] = WasmSampleBuilder.BuildHelloWasm();
        ExecutableDispatcher dispatcher = new(detector, null, log);
        ProcessManager pm = new(fs, vols, clock, detector, wm, log);
        PowerShellEngine engine = new(vols, fs, reg, accounts, session, time, display, dispatcher, wm, log, null, pm);
        pm.SetConsoleHostLauncher(new TerminalConsoleHostLauncher(wm, engine, log));

        FileExplorerClient explorer = new(vols, fs, dispatcher, log, null, null, pm);
        explorer.OnOpen(new FakeWindowHost(), new UiRect(0, 0, 960, 600));
        explorer.NavigateTo(@"C:\Yindows\Samples\");
        Assert.Single(explorer.Items);
        explorer.OpenItemAt(0);

        Assert.Single(wm.Opened);
        Assert.Equal("yggdrasil.terminal", wm.Opened[0].Desc.AppId);
        Assert.Contains("PowerShell", explorer.StatusText, StringComparison.Ordinal);
        TerminalClient term = Assert.IsType<TerminalClient>(wm.Opened[0].Client);
        Assert.Contains(term.OutputLines, l => l.Text.Contains("Fibonacci(10) = 55", StringComparison.Ordinal));
        Assert.Single(pm.GetProcesses());
    }
}
