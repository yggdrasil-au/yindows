#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.PowerShell;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.WindowManager;

namespace Yggdrasil.Core.Tests;

public sealed class PowerShellEngineTests {
    [Fact]
    public void PsLexerAndParser_HandlesQuotesExpansionOperatorsAndPipelines() {
        Assert.True(PsParser.TryParse("Get-ChildItem C:\\Windows | Where-Object { $_.Length -gt 500 } | Select-Object Name, Length", out PsScriptBlockAst ast, out string err));
        Assert.Equal(string.Empty, err);
        Assert.Single(ast.Statements);
        PsPipelineAst pipe = Assert.IsType<PsPipelineAst>(ast.Statements[0]);
        Assert.Equal(3, pipe.Elements.Count);

        Assert.True(PsParser.TryParse("$greeting = \"Hi $name, $($a + 2)\"; 'literal''s' | echo", out PsScriptBlockAst ast2, out string err2));
        Assert.Equal(string.Empty, err2);
        Assert.Equal(2, ast2.Statements.Count);
        Assert.IsType<PsAssignmentAst>(ast2.Statements[0]);

        Assert.False(PsParser.TryParse("\"unclosed", out _, out string badErr));
        Assert.Contains("TerminatorExpected", badErr, StringComparison.Ordinal);
    }

    [Fact]
    public void PsEvaluator_VariablesExpressionsOperatorsAndAutomaticVariables() {
        (PowerShellEngine engine, _, _, _, _, _) = CreateTestHarness();
        IPowerShellSession ps = engine.CreateSession();

        PsExecutionResult math = ps.Execute("$a = 6; $b = 7; $a * $b");
        Assert.True(math.Succeeded);
        Assert.Equal("42", math.Output[0].Text);

        PsExecutionResult exp = ps.Execute("$name = 'Yggdrasil'; \"Hello $name ($($a + 1))\"");
        Assert.True(exp.Succeeded);
        Assert.Equal("Hello Yggdrasil (7)", exp.Output[0].Text);

        PsExecutionResult cmp = ps.Execute("('readme.txt' -like '*.txt') -and (10 -gt 3) -and -not ($false)");
        Assert.True(cmp.Succeeded);
        Assert.Equal("True", cmp.Output[0].Text);

        PsExecutionResult ver = ps.Execute("$PSVersionTable.PSVersion");
        Assert.True(ver.Succeeded);
        Assert.Equal(PowerShellEngine.EngineVersion, ver.Output[0].Text);

        PsExecutionResult env = ps.Execute("$env:USERNAME");
        Assert.True(env.Succeeded);
        Assert.Equal("SYSTEM", env.Output[0].Text);
    }

    [Fact]
    public void PsPipeline_WhereSelectSortForEachMeasureAndFormatting() {
        (PowerShellEngine engine, PsTestFs fs, _, _, _, _) = CreateTestHarness();
        fs.WriteAllBytes(@"C:\small.txt", new byte[100]);
        fs.WriteAllBytes(@"C:\medium.log", new byte[800]);
        fs.WriteAllBytes(@"C:\large.bin", new byte[2400]);

        IPowerShellSession ps = engine.CreateSession();

        // Simplified Where-Object + Sort-Object + Select-Object
        PsExecutionResult res = ps.Execute("Get-ChildItem | Where-Object Length -gt 500 | Sort-Object Length -Descending | Select-Object Name, Length");
        Assert.True(res.Succeeded);
        Assert.Contains(res.Output, l => l.Text.Contains("Name", StringComparison.Ordinal) && l.Text.Contains("Length", StringComparison.Ordinal));
        int largeIdx = FindLineIndex(res.Output, "large.bin");
        int medIdx = FindLineIndex(res.Output, "medium.log");
        Assert.True(largeIdx >= 0 && medIdx > largeIdx);
        Assert.DoesNotContain(res.Output, l => l.Text.Contains("small.txt", StringComparison.Ordinal));

        // Script-block Where-Object + Measure-Object
        PsExecutionResult meas = ps.Execute("Get-ChildItem | Where-Object { $_.IsDirectory -eq $false } | Measure-Object Length -Sum -Average | Format-List");
        Assert.True(meas.Succeeded);
        Assert.Contains(meas.Output, l => l.Text.Contains("Count", StringComparison.Ordinal) && l.Text.Contains("3", StringComparison.Ordinal));
        Assert.Contains(meas.Output, l => l.Text.Contains("Sum", StringComparison.Ordinal) && l.Text.Contains("3300", StringComparison.Ordinal));

        // ForEach-Object expression transformation
        PsExecutionResult fe = ps.Execute("1, 2, 3 | ForEach-Object { $_ * 10 }");
        Assert.True(fe.Succeeded);
        Assert.Equal(new[] { "10", "20", "30" }, new[] { fe.Output[0].Text, fe.Output[1].Text, fe.Output[2].Text });
    }

    [Fact]
    public void PsProviders_FileSystemAndRegistryDrives_AndReadOnlyGuard() {
        (PowerShellEngine engine, PsTestFs fs, PsTestRegistry reg, PsTestSession session, _, _) = CreateTestHarness();
        reg.SetString(@"HKLM\System\Display\Mode", "Auto");
        reg.SetInt(@"HKLM\Boot\TimeoutSeconds", 10);

        IPowerShellSession ps = engine.CreateSession();

        PsExecutionResult drives = ps.Execute("Get-PSDrive");
        Assert.True(drives.Succeeded);
        Assert.Contains(drives.Output, l => l.Text.Contains("HKLM", StringComparison.Ordinal));

        // Registry navigation & queries
        Assert.True(ps.Execute(@"Set-Location HKLM:\System").Succeeded);
        Assert.Equal(@"HKLM:\System", ps.CurrentLocation);
        PsExecutionResult keys = ps.Execute("Get-ChildItem");
        Assert.Contains(keys.Output, l => l.Text.Contains("Display", StringComparison.Ordinal));

        PsExecutionResult props = ps.Execute(@"Get-ItemProperty HKLM:\System\Display");
        Assert.Contains(props.Output, l => l.Text.Contains("Auto", StringComparison.Ordinal));

        // Admin (SYSTEM) can write registry property
        Assert.True(ps.Execute(@"Set-ItemProperty -Path HKLM:\System\Display -Name Width -Value 2560 -Type Int32").Succeeded);
        Assert.Equal(2560, reg.GetInt(@"HKLM\System\Display\Width"));

        // Standard user blocked from mutating HKLM:\
        session.SignIn(new UserAccount("00000002", "sam", PrivilegeLevel.Standard, true, "", "", 0));
        PsExecutionResult denied = ps.Execute(@"Set-ItemProperty -Path HKLM:\System\Display -Name Width -Value 800");
        Assert.False(denied.Succeeded);
        Assert.Contains(denied.Output, l => l.Kind == PsStreamKind.Error);

        // Switch back to C:\ for FileSystem provider ops
        Assert.True(ps.Execute(@"Set-Location C:\").Succeeded);
        Assert.True(ps.Execute("New-Item Docs -ItemType Directory").Succeeded);
        Assert.True(fs.DirectoryExists(@"C:\Docs"));
        Assert.True(ps.Execute("\"first line\" | Set-Content C:\\Docs\\note.txt").Succeeded);
        Assert.True(ps.Execute("Add-Content C:\\Docs\\note.txt \"second line\"").Succeeded);

        PsExecutionResult cat = ps.Execute(@"Get-Content C:\Docs\note.txt");
        Assert.Equal(2, cat.Output.Count);
        Assert.Equal("second line", cat.Output[1].Text);

        Assert.Equal("True", ps.Execute(@"Test-Path C:\Docs\note.txt").Output[0].Text);
        Assert.True(ps.Execute(@"Copy-Item C:\Docs\note.txt C:\Docs\copy.txt").Succeeded);
        Assert.True(ps.Execute(@"Move-Item C:\Docs\copy.txt C:\Docs\moved.txt").Succeeded);
        Assert.True(ps.Execute(@"Remove-Item C:\Docs\moved.txt").Succeeded);
        Assert.False(fs.FileExists(@"C:\Docs\moved.txt"));

        // Read-only drive rejection
        PsExecutionResult roFail = ps.Execute(@"New-Item E:\ShouldFail -ItemType Directory");
        Assert.False(roFail.Succeeded);
        Assert.Contains(roFail.Output, l => l.Kind == PsStreamKind.Error && l.Text.Contains("read-only", StringComparison.OrdinalIgnoreCase));

        // Protected SYSTEM file rejection
        fs.WriteAllText(@"C:\.metaDisk", "YVMETA");
        fs.WriteAllText(@"C:\Yindows\Config\system.reg.a", "# YREG01");
        PsExecutionResult delMetaFail = ps.Execute(@"Remove-Item C:\.metaDisk");
        Assert.False(delMetaFail.Succeeded);
        Assert.Contains(delMetaFail.Output, l => l.Kind == PsStreamKind.Error && l.Text.Contains("protected", StringComparison.OrdinalIgnoreCase));
        PsExecutionResult writeMetaFail = ps.Execute(@"Set-Content C:\.metaDisk hacked");
        Assert.False(writeMetaFail.Succeeded);
        Assert.Contains(writeMetaFail.Output, l => l.Kind == PsStreamKind.Error && l.Text.Contains("protected", StringComparison.OrdinalIgnoreCase));
        PsExecutionResult delRegFail = ps.Execute(@"Remove-Item C:\Yindows\Config\system.reg.a");
        Assert.False(delRegFail.Succeeded);
        Assert.Contains(delRegFail.Output, l => l.Kind == PsStreamKind.Error && l.Text.Contains("protected", StringComparison.OrdinalIgnoreCase));
        Assert.True(fs.FileExists(@"C:\.metaDisk"));
        Assert.True(fs.FileExists(@"C:\Yindows\Config\system.reg.a"));
    }

    [Fact]
    public void PsYggdrasilCmdlets_WindowsKernelLogDisplayAndInspect() {
        (PowerShellEngine engine, PsTestFs fs, _, _, PsTestLog log, WindowManagerService wm) = CreateTestHarness();
        log.Info("Boot", "Initialized.");
        log.Warning("VFS", "CDROM unformatted.");
        log.Error("Test", "Simulated fault.");

        int winId = wm.OpenApp(new DummyDescriptor("app.sample", "Sample App"));
        IPowerShellSession ps = engine.CreateSession();

        PsExecutionResult logFilter = ps.Execute("Get-KernelLog | Where-Object Level -eq Error");
        Assert.True(logFilter.Succeeded);
        Assert.Contains(logFilter.Output, l => l.Text.Contains("Simulated fault.", StringComparison.Ordinal));
        Assert.DoesNotContain(logFilter.Output, l => l.Text.Contains("Initialized.", StringComparison.Ordinal));

        PsExecutionResult wins = ps.Execute("Get-Window");
        Assert.Contains(wins.Output, l => l.Text.Contains("Sample App", StringComparison.Ordinal));

        Assert.True(ps.Execute($"Stop-Window {winId}").Succeeded);
        Assert.Empty(wm.GetWindows());

        Assert.True(ps.Execute("Get-Display").Output.Count > 0);
        Assert.True(ps.Execute("Get-Date").Output.Count > 0);
        Assert.True(ps.Execute("Get-LocalUser").Output.Count > 0);
        Assert.True(ps.Execute("Get-Command *Window*").Output.Count >= 2);
        Assert.True(ps.Execute("Get-Alias gci").Output.Count >= 2);
        Assert.True(ps.Execute("Get-Help Select-Object").Output.Count > 0);
        Assert.True(ps.Execute("Clear-Host").ClearRequested);
        Assert.True(ps.Execute("Exit-Session").ExitRequested);
    }

    private static int FindLineIndex(IReadOnlyList<PsOutputLine> lines, string fragment) {
        for (int i = 0; i < lines.Count; i++) {
            if (lines[i].Text.Contains(fragment, StringComparison.Ordinal)) {
                return i;
            }
        }
        return -1;
    }

    private static (PowerShellEngine, PsTestFs, PsTestRegistry, PsTestSession, PsTestLog, WindowManagerService) CreateTestHarness() {
        PsTestFs fs = new();
        PsTestRegistry reg = new();
        PsTestAccounts acc = new();
        PsTestSession sess = new(acc.GetDefaultAccount());
        PsTestTime time = new();
        PsTestDisplay disp = new();
        PsTestLog log = new();
        IExecutableDispatcher exec = new ExecutableDispatcher(new BinaryHeaderDetector(fs), new IOsPersonality[] { new WindowsPePersonality() });
        WindowManagerService wm = new(new PsTestCompositor(), log);

        PowerShellEngine engine = new(fs, fs, reg, acc, sess, time, disp, exec, wm, log);
        return (engine, fs, reg, sess, log, wm);
    }

    private sealed class DummyDescriptor : IAppDescriptor {
        public DummyDescriptor(string id, string name) {
            AppId = id;
            DisplayName = name;
        }
        public string AppId { get; }
        public string DisplayName { get; }
        public string Category => "Test";
        public bool AllowMultipleInstances => true;
        public int DefaultWidth => 480;
        public int DefaultHeight => 320;
        public int MinWidth => 360;
        public int MinHeight => 260;
        public IWindowClient CreateClient() => new DummyClient();
    }

    private sealed class DummyClient : IWindowClient {
        public void OnOpen(IWindowHost host, UiRect initialClientBounds) { }
        public void OnClose() { }
        public void OnResized(UiRect newClientBounds) { }
        public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) { }
        public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) { }
    }

    private sealed class PsTestLog : IKernelLog {
        private readonly List<LogEntry> _entries = new();
        public void Log(LogLevel level, string source, string message) => _entries.Add(new LogEntry(DateTime.UtcNow, level, source, message));
        public void Debug(string source, string message) => Log(LogLevel.Debug, source, message);
        public void Info(string source, string message) => Log(LogLevel.Info, source, message);
        public void Warning(string source, string message) => Log(LogLevel.Warning, source, message);
        public void Error(string source, string message) => Log(LogLevel.Error, source, message);
        public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 512) => _entries;
        public void AttachSink(IKernelLogSink sink) { }
        public void DetachSink() { }
    }

    private sealed class PsTestFs : ISystemVolumeService, IFileSystemService {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase) { @"C:\", @"E:\" };
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\", @"E:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => driveRootOrPath.StartsWith("E:", StringComparison.OrdinalIgnoreCase);
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 1024UL * 1024 * 1024; freeBytes = 768UL * 1024 * 1024; return true; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { isScanning = false; return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes); }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
        public bool FileExists(string path) => _files.ContainsKey(path.TrimEnd('\\'));
        public bool DirectoryExists(string path) => _dirs.Contains(NormDir(path));
        public void EnsureDirectory(string path) => _dirs.Add(NormDir(path));
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? d) ? d.Length : 0L;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));
        public void WriteAllText(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => _files.TryGetValue(path, out byte[]? d) ? d : throw new FileNotFoundException("Not found", path);
        public byte[] ReadHeaderBytes(string path, int maxBytes) { byte[] d = ReadAllBytes(path); int n = Math.Min(maxBytes, d.Length); byte[] b = new byte[n]; Array.Copy(d, 0, b, 0, n); return b; }
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;
        public void CopyFile(string src, string dst, bool overwrite = false) { if (!overwrite && _files.ContainsKey(dst)) { throw new IOException("Exists"); } _files[dst] = ReadAllBytes(src); }
        public void MoveFile(string src, string dst, bool overwrite = false) { CopyFile(src, dst, overwrite); _files.Remove(src); }
        public void DeleteFile(string path) => _files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) => _dirs.Remove(NormDir(path));
        public string[] GetDirectories(string path, string searchPattern = "*") {
            string p = NormDir(path); string pref = p.EndsWith("\\", StringComparison.Ordinal) ? p : p + "\\";
            List<string> r = new(); foreach (string d in _dirs) { if (d.Length > pref.Length && d.StartsWith(pref, StringComparison.OrdinalIgnoreCase) && !d.Substring(pref.Length).Contains('\\')) { r.Add(d); } }
            return r.ToArray();
        }
        public string[] GetFiles(string path, string searchPattern = "*") {
            string p = NormDir(path); string pref = p.EndsWith("\\", StringComparison.Ordinal) ? p : p + "\\";
            List<string> r = new(); foreach (string f in _files.Keys) { if (f.StartsWith(pref, StringComparison.OrdinalIgnoreCase) && !f.Substring(pref.Length).Contains('\\')) { r.Add(f); } }
            return r.ToArray();
        }
        private static string NormDir(string p) { string t = p.Trim().Replace('/', '\\'); return t.Length == 3 && t.EndsWith(":\\", StringComparison.Ordinal) ? t : t.TrimEnd('\\'); }
    }

    private sealed class PsTestRegistry : IRegistryService {
        private readonly Dictionary<string, RegistryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public bool TryGetEntry(string key, out RegistryEntry? entry) => _entries.TryGetValue(key, out entry);
        public string GetString(string key, string defaultValue = "") => _entries.TryGetValue(key, out RegistryEntry? e) ? e.RawValue : defaultValue;
        public int GetInt(string key, int defaultValue = 0) => _entries.TryGetValue(key, out RegistryEntry? e) && int.TryParse(e.RawValue, out int v) ? v : defaultValue;
        public bool GetBool(string key, bool defaultValue = false) => _entries.TryGetValue(key, out RegistryEntry? e) && bool.TryParse(e.RawValue, out bool v) ? v : defaultValue;
        public void SetString(string key, string value) => _entries[key] = new RegistryEntry(key, RegistryValueType.String, value);
        public void SetInt(string key, int value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Int32, value.ToString());
        public void SetBool(string key, bool value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Boolean, value.ToString());
        public bool DeleteKey(string key) => _entries.Remove(key);
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) {
            if (string.IsNullOrEmpty(prefix)) {
                return new List<RegistryEntry>(_entries.Values);
            }
            List<RegistryEntry> filtered = new();
            foreach (RegistryEntry e in _entries.Values) {
                if (e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    filtered.Add(e);
                }
            }
            return filtered;
        }
    }

    private sealed class PsTestAccounts : IAccountService {
        private readonly UserAccount _sys = new("00000001", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        public bool IsVolatileFallback => false;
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

    private sealed class PsTestSession : ISessionManager {
        public PsTestSession(UserAccount initial) { ActiveAccount = initial; }
        public SessionState State => SessionState.Active;
        public UserAccount? ActiveAccount { get; private set; }
        public void SignIn(UserAccount account) => ActiveAccount = account;
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() => ActiveAccount = null;
    }

    private sealed class PsTestTime : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "UTC";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => new[] { new TimeZoneSummary("UTC", "UTC") };
        public DateTime GetUtcNow() => new(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => GetUtcNow();
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => localTime.ToString("hh:mm:ss tt");
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    private sealed class PsTestDisplay : IDisplayModeController {
        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1920;
        public int ScreenHeight => 1080;
        public DisplayInfo GetDisplayInfo() => new("Firmware", "QEMU VGA", 1920, 1080, 32, true, false, null, null);
        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() => new[] { new DisplayResolution(1920, 1080, 32, 0) };
        public void ConfigurePreferredResolution(int? width, int? height) { }
        public bool TrySelectResolution(int width, int height, out string message) { message = "OK"; return true; }
        public void ClearPreferredResolution() { }
        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
    }

    private sealed class PsTestCompositor : ICompositor {
        public int Width => 1280;
        public int Height => 720;
        public bool IsDirty => false;
        public UiRect DirtyBounds => new(0, 0, 1280, 720);
        public bool HasTrueTypeFont => true;
        public int? CustomScalePercent { get; private set; }
        public int ScalePercent => CustomScalePercent ?? 100;
        public void SetScaleOverride(int? scalePercent) => CustomScalePercent = scalePercent;
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => logicalPx;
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
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) { }
        public int MeasureTextWidth(string text, int fontSize) => text.Length * (fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }
}
