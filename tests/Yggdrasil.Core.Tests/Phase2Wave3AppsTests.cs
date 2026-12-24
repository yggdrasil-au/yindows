#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.SystemMonitor;
using yggdrasilKernel.Apps.Terminal;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.PowerShell;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.WindowManager;

namespace Yggdrasil.Core.Tests;

public sealed class Phase2Wave3AppsTests {
    /* :: :: File Explorer Actions & Preview :: START :: */

    [Fact]
    public void FileExplorerClient_CreateFolderRenameDeleteAndReadOnlyGuard() {
        MemoryFs fs = new();
        fs.WriteAllText(@"C:\hello.txt", "line1\nline2");

        FileExplorerClient explorer = new(fs, fs);
        TestWindowHost host = new();
        explorer.OnOpen(host, new UiRect(0, 0, 800, 520));

        // On This PC, folder creation is blocked.
        Assert.False(explorer.CreateFolder("Blocked"));

        // Navigate into C:\ and create folder.
        explorer.NavigateTo(@"C:\");
        Assert.True(explorer.CreateFolder("Work"));
        Assert.True(fs.DirectoryExists(@"C:\Work"));

        // Select hello.txt and rename it.
        int helloIndex = FindIndex(explorer.Items, "hello.txt");
        Assert.True(helloIndex >= 0);
        explorer.Update(new UiInputSnapshot(0, 0, false, false, false, false, 0, false, Array.Empty<UiKeyPress>()), DateTime.UtcNow, true);
        // Select via direct navigation + Item index check: simulate clicking row or selecting item via Arrow keys.
        SelectItemByArrow(explorer, helloIndex);
        Assert.True(explorer.RenameSelectedFile("renamed.txt"));
        Assert.False(fs.FileExists(@"C:\hello.txt"));
        Assert.True(fs.FileExists(@"C:\renamed.txt"));

        // Delete renamed.txt.
        int renamedIndex = FindIndex(explorer.Items, "renamed.txt");
        Assert.True(renamedIndex >= 0);
        SelectItemByArrow(explorer, renamedIndex);
        Assert.True(explorer.DeleteSelectedItem());
        Assert.False(fs.FileExists(@"C:\renamed.txt"));

        // Delete Work folder.
        int workIndex = FindIndex(explorer.Items, "Work");
        Assert.True(workIndex >= 0);
        SelectItemByArrow(explorer, workIndex);
        Assert.True(explorer.DeleteSelectedItem());
        Assert.False(fs.DirectoryExists(@"C:\Work"));

        // Protected SYSTEM files (.metaDisk, OS config registry) reject Rename/Delete and show "System File".
        fs.WriteAllText(@"C:\.metaDisk", "YVMETA");
        fs.WriteAllText(@"C:\Yindows\Config\system.reg.a", "# YREG01");
        Assert.True(ProtectedSystemPaths.IsVfsProtected(@"C:\.metaDisk"));
        Assert.True(ProtectedSystemPaths.IsProtectedSystemFile(@"C:\Yindows\Config\system.reg.a"));
        explorer.NavigateTo(@"C:\");
        int metaIndex = FindIndex(explorer.Items, ".metaDisk");
        Assert.True(metaIndex >= 0);
        SelectItemByArrow(explorer, metaIndex);
        Assert.False(explorer.DeleteSelectedItem());
        Assert.False(explorer.RenameSelectedFile("not-meta"));
        Assert.True(fs.FileExists(@"C:\.metaDisk"));

        // Read-only E:\ rejects create/rename/delete.
        explorer.NavigateTo(@"E:\");
        Assert.False(explorer.CreateFolder("Nope"));
    }

    [Fact]
    public void FileExplorerClient_OpensTextPreviewAndInspectsBinary() {
        MemoryFs fs = new();
        fs.WriteAllText(@"C:\readme.txt", "First line\r\nSecond line\nThird line");

        byte[] peBytes = new byte[512];
        peBytes[0] = (byte)'M';
        peBytes[1] = (byte)'Z';
        peBytes[0x3C] = 0x80;
        peBytes[0x80] = (byte)'P';
        peBytes[0x81] = (byte)'E';
        peBytes[0x82] = 0;
        peBytes[0x83] = 0;
        peBytes[0x84] = 0x64;
        peBytes[0x85] = 0x86;
        peBytes[0x80 + 20] = 240; // SizeOfOptionalHeader
        peBytes[0x80 + 24] = 0x0B; // PE32+ magic 0x020B
        peBytes[0x80 + 25] = 0x02;
        fs.WriteAllBytes(@"C:\app.exe", peBytes);

        IExecutableDispatcher dispatcher = new ExecutableDispatcher(
            new BinaryHeaderDetector(fs),
            new IOsPersonality[] {
                new WindowsPePersonality(),
                new LinuxElfPersonality(),
                new YggdrasilNativePersonality(),
            }
        );

        FileExplorerClient explorer = new(fs, fs, dispatcher);
        TestWindowHost host = new();
        explorer.OnOpen(host, new UiRect(0, 0, 800, 520));
        explorer.NavigateTo(@"C:\");

        int txtIndex = FindIndex(explorer.Items, "readme.txt");
        Assert.True(txtIndex >= 0);
        explorer.OpenItemAt(txtIndex);
        Assert.True(explorer.IsPreviewOpen);
        Assert.Equal(3, explorer.PreviewLines.Count);
        Assert.Equal("Second line", explorer.PreviewLines[1]);

        explorer.ClosePreview();
        Assert.False(explorer.IsPreviewOpen);

        int exeIndex = FindIndex(explorer.Items, "app.exe");
        Assert.True(exeIndex >= 0);
        explorer.OpenItemAt(exeIndex);
        Assert.False(explorer.IsPreviewOpen);
        Assert.Contains("Pe32Plus", explorer.StatusText);
    }

    /* :: :: File Explorer Actions & Preview :: END :: */
    // //
    /* :: :: System Monitor Tests :: START :: */

    [Fact]
    public void SystemMonitorClient_TabsWindowActionsLogFilterAndMinSizeLayout() {
        TestClock clock = new();
        MemoryLog log = new();
        log.Info("Boot", "Kernel started.");
        log.Warning("VFS", "Mount failed for cdrom0p0.");
        log.Error("Test", "Sample error entry.");

        MemoryFs fs = new();
        TestDisplay display = new();
        TestSession session = new();
        TestRegistry registry = new();
        TestCompositor compositor = new(1280, 720);
        WindowManagerService wm = new(compositor, log);
        wm.SetWorkArea(new UiRect(0, 0, 1280, 686));

        int dummyWinId = wm.OpenApp(new SimpleDescriptor("test.dummy", "Dummy", 420, 320));
        Assert.Single(wm.GetWindows());

        SystemMonitorClient sysmon = new(clock, log, fs, display, session, registry, wm);
        TestWindowHost host = new();
        UiRect minClient = new(100, 80, 640, 388);
        sysmon.OnOpen(host, minClient);

        // Verify all 4 tabs lay out cleanly within min bounds without sidebar overlap.
        int sidebarRight = minClient.X + Math.Min(compositor.Scale(188), minClient.Width / 2);
        foreach (SystemMonitorTab tab in Enum.GetValues<SystemMonitorTab>()) {
            sysmon.SelectTab(tab);
            sysmon.Render(compositor, minClient, true);
            IReadOnlyList<UiRect> rects = sysmon.GetButtonBoundsSnapshot();
            Assert.True(rects.Count >= 4);
            for (int i = 0; i < 4; i++) {
                Assert.True(rects[i].X >= minClient.X);
                Assert.True(rects[i].Right <= sidebarRight);
            }
            for (int i = 4; i < rects.Count; i++) {
                Assert.True(rects[i].X >= sidebarRight, $"Tab {tab} button {i} overflowed into sidebar.");
                Assert.True(rects[i].Right <= minClient.Right, $"Tab {tab} button {i} overflowed right.");
                Assert.True(rects[i].Bottom <= minClient.Bottom, $"Tab {tab} button {i} overflowed bottom.");
            }
        }

        // KernelLog filter verification.
        sysmon.SelectTab(SystemMonitorTab.KernelLog);
        int totalBefore = sysmon.GetFilteredLogEntries().Count;
        sysmon.SetLogFilter(LogLevel.Error);
        IReadOnlyList<LogEntry> errorsOnly = sysmon.GetFilteredLogEntries();
        Assert.True(errorsOnly.Count < totalBefore);
        Assert.All(errorsOnly, e => Assert.Equal(LogLevel.Error, e.Level));

        // Window management via Windows tab.
        sysmon.SelectTab(SystemMonitorTab.Windows);
        Assert.True(sysmon.CloseSelectedWindow());
        Assert.DoesNotContain(wm.GetWindows(), w => w.WindowId == dummyWinId);
    }

    /* :: :: System Monitor Tests :: END :: */
    // //
    /* :: :: Terminal Tests :: START :: */

    [Fact]
    public void TerminalClient_FileCommandsSystemCommandsHistoryAndExit() {
        MemoryFs fs = new();
        TestRegistry registry = new();
        registry.SetString(@"HKLM\System\TimeZone", "UTC");
        TestAccountService accounts = new();
        TestSession session = new();
        TestTimeService time = new();
        TestDisplay display = new();
        MemoryLog log = new();
        log.Info("Boot", "Booted OK.");
        IExecutableDispatcher dispatcher = new ExecutableDispatcher(
            new BinaryHeaderDetector(fs),
            new IOsPersonality[] { new WindowsPePersonality() }
        );

        PowerShellEngine engine = new(fs, fs, registry, accounts, session, time, display, dispatcher, null, log);
        TerminalClient terminal = new(engine, log);
        TestWindowHost host = new();
        terminal.OnOpen(host, new UiRect(0, 0, 860, 488));

        Assert.Equal(@"C:\", terminal.CurrentLocation);
        Assert.Equal(@"PS C:\> ", terminal.Prompt);

        terminal.ExecuteCommand("mkdir \"My Folder\"");
        Assert.True(fs.DirectoryExists(@"C:\My Folder"));

        terminal.ExecuteCommand("cd \"My Folder\"");
        Assert.Equal(@"C:\My Folder", terminal.CurrentLocation);

        terminal.ExecuteCommand("\"hello powershell\" | Set-Content hello.txt");
        Assert.Equal("hello powershell", fs.ReadAllText(@"C:\My Folder\hello.txt"));

        terminal.ExecuteCommand("cat hello.txt");
        Assert.Contains(terminal.OutputLines, l => l.Text == "hello powershell");

        terminal.ExecuteCommand("cp hello.txt copy.txt");
        Assert.True(fs.FileExists(@"C:\My Folder\copy.txt"));

        terminal.ExecuteCommand("mv copy.txt moved.txt");
        Assert.False(fs.FileExists(@"C:\My Folder\copy.txt"));
        Assert.True(fs.FileExists(@"C:\My Folder\moved.txt"));

        terminal.ExecuteCommand("ls | Measure-Object | Out-String");
        Assert.Contains(terminal.OutputLines, l => l.Text.Contains("Count", StringComparison.Ordinal));

        terminal.ExecuteCommand("rm moved.txt");
        Assert.False(fs.FileExists(@"C:\My Folder\moved.txt"));

        terminal.ExecuteCommand("cd ..");
        terminal.ExecuteCommand("rmdir \"My Folder\"");
        Assert.False(fs.DirectoryExists(@"C:\My Folder"));

        // Read-only drive E:\ must reject writes.
        terminal.ExecuteCommand(@"Set-Content E:\blocked.txt test");
        Assert.Contains(terminal.OutputLines, l => l.Kind == PsStreamKind.Error && l.Text.Contains("read-only", StringComparison.OrdinalIgnoreCase));

        // System cmdlets & Registry queries.
        terminal.ExecuteCommand("whoami");
        Assert.Contains(terminal.OutputLines, l => l.Text.Contains("SYSTEM", StringComparison.Ordinal));
        terminal.ExecuteCommand(@"Get-ItemProperty HKLM:\System");
        Assert.Contains(terminal.OutputLines, l => l.Text.Contains("UTC", StringComparison.Ordinal));
        terminal.ExecuteCommand("klog 5");
        Assert.Contains(terminal.OutputLines, l => l.Text.Contains("Booted OK.", StringComparison.Ordinal));

        // Up/Down history recall via keyboard.
        terminal.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] { new UiKeyPress(ConsoleKey.UpArrow, '\0', false, false, false, false) }),
            DateTime.UtcNow,
            true
        );
        Assert.Equal("klog 5", terminal.InputText);

        // Exit requests window close.
        terminal.ExecuteCommand("exit");
        Assert.True(host.CloseRequested);
    }

    /* :: :: Terminal Tests :: END :: */
    // //
    /* :: :: Helpers & Test Doubles :: START :: */

    private static int FindIndex(IReadOnlyList<ExplorerEntry> items, string name) {
        for (int i = 0; i < items.Count; i++) {
            if (string.Equals(items[i].Name, name, StringComparison.OrdinalIgnoreCase)) {
                return i;
            }
        }
        return -1;
    }

    private static void SelectItemByArrow(FileExplorerClient explorer, int targetIndex) {
        // Navigate selection down from -1/0 via DownArrow keys cleanly.
        UiKeyPress[] keys = new UiKeyPress[targetIndex + 1];
        for (int i = 0; i < keys.Length; i++) {
            keys[i] = new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false);
        }
        // Reset selection index by going up repeatedly first so targetIndex presses land accurately.
        UiKeyPress[] upKeys = new UiKeyPress[explorer.Items.Count + 1];
        for (int i = 0; i < upKeys.Length; i++) {
            upKeys[i] = new UiKeyPress(ConsoleKey.UpArrow, '\0', false, false, false, false);
        }
        explorer.Update(new UiInputSnapshot(0, 0, false, false, false, false, 0, false, upKeys), DateTime.UtcNow, true);
        if (targetIndex > 0) {
            UiKeyPress[] downKeys = new UiKeyPress[targetIndex];
            for (int i = 0; i < downKeys.Length; i++) {
                downKeys[i] = new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false);
            }
            explorer.Update(new UiInputSnapshot(0, 0, false, false, false, false, 0, false, downKeys), DateTime.UtcNow, true);
        }
        Assert.Equal(targetIndex, explorer.SelectedIndex);
    }

    private sealed class TestWindowHost : IWindowHost {
        public int WindowId => 1;
        public bool CloseRequested { get; private set; }
        public string Title { get; private set; } = string.Empty;
        public void Invalidate() { }
        public void SetTitle(string title) => Title = title;
        public void RequestClose() => CloseRequested = true;
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }

    private sealed class SimpleDescriptor : IAppDescriptor {
        public SimpleDescriptor(string appId, string name, int w, int h) {
            AppId = appId;
            DisplayName = name;
            DefaultWidth = w;
            DefaultHeight = h;
        }
        public string AppId { get; }
        public string DisplayName { get; }
        public string Category => "Test";
        public bool AllowMultipleInstances => true;
        public int DefaultWidth { get; }
        public int DefaultHeight { get; }
        public int MinWidth => 360;
        public int MinHeight => 260;
        public IWindowClient CreateClient() => new SimpleClient();
    }

    private sealed class SimpleClient : IWindowClient {
        public void OnOpen(IWindowHost host, UiRect initialClientBounds) { }
        public void OnClose() { }
        public void OnResized(UiRect newClientBounds) { }
        public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) { }
        public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) { }
    }

    private sealed class TestClock : IClock {
        public DateTime Now { get; set; } = new(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
        public DateTime GetUtcNow() => Now;
        public string GetFormattedUtcTime() => Now.ToString("HH:mm:ss");
    }

    private sealed class MemoryLog : IKernelLog {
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

    private sealed class MemoryFs : ISystemVolumeService, IFileSystemService {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase) { @"C:\", @"E:\" };

        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\", @"E:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => driveRootOrPath.StartsWith("E:", StringComparison.OrdinalIgnoreCase);

        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 1024UL * 1024 * 1024;
            freeBytes = 768UL * 1024 * 1024;
            return true;
        }

        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            isScanning = false;
            return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes);
        }

        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
        public bool FileExists(string path) => _files.ContainsKey(path.TrimEnd('\\'));
        public bool DirectoryExists(string path) => _dirs.Contains(NormalizeDir(path));
        public void EnsureDirectory(string path) => _dirs.Add(NormalizeDir(path));
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? d) ? d.Length : 0L;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));
        public void WriteAllText(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => _files.TryGetValue(path, out byte[]? d) ? d : throw new FileNotFoundException("Not found", path);

        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] data = ReadAllBytes(path);
            int len = Math.Min(maxBytes, data.Length);
            byte[] head = new byte[len];
            Array.Copy(data, 0, head, 0, len);
            return head;
        }

        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;

        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) {
            if (!overwrite && _files.ContainsKey(destinationPath)) {
                throw new IOException("Destination exists.");
            }
            _files[destinationPath] = ReadAllBytes(sourcePath);
        }

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) {
            CopyFile(sourcePath, destinationPath, overwrite);
            _files.Remove(sourcePath);
        }

        public void DeleteFile(string path) => _files.Remove(path);

        public void DeleteDirectory(string path, bool recursive = false) {
            string norm = NormalizeDir(path);
            if (!recursive) {
                foreach (string f in _files.Keys) {
                    if (f.StartsWith(norm + "\\", StringComparison.OrdinalIgnoreCase)) {
                        throw new IOException("Directory not empty.");
                    }
                }
            } else {
                List<string> toRemove = new();
                foreach (string f in _files.Keys) {
                    if (f.StartsWith(norm + "\\", StringComparison.OrdinalIgnoreCase)) {
                        toRemove.Add(f);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++) {
                    _files.Remove(toRemove[i]);
                }
            }
            _dirs.Remove(norm);
        }

        public string[] GetDirectories(string path, string searchPattern = "*") {
            string norm = NormalizeDir(path);
            string prefix = norm.EndsWith("\\", StringComparison.Ordinal) ? norm : norm + "\\";
            List<string> result = new();
            foreach (string d in _dirs) {
                if (d.Length > prefix.Length && d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    string rest = d.Substring(prefix.Length);
                    if (!rest.Contains('\\')) {
                        result.Add(d);
                    }
                }
            }
            return result.ToArray();
        }

        public string[] GetFiles(string path, string searchPattern = "*") {
            string norm = NormalizeDir(path);
            string prefix = norm.EndsWith("\\", StringComparison.Ordinal) ? norm : norm + "\\";
            List<string> result = new();
            foreach (string f in _files.Keys) {
                if (f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    string rest = f.Substring(prefix.Length);
                    if (!rest.Contains('\\')) {
                        result.Add(f);
                    }
                }
            }
            return result.ToArray();
        }

        private static string NormalizeDir(string path) {
            string trimmed = path.Trim().Replace('/', '\\');
            if (trimmed.Length == 3 && trimmed.EndsWith(":\\", StringComparison.Ordinal)) {
                return trimmed;
            }
            return trimmed.TrimEnd('\\');
        }
    }

    private sealed class TestRegistry : IRegistryService {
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
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) => new List<RegistryEntry>(_entries.Values);
    }

    private sealed class TestAccountService : IAccountService {
        private readonly UserAccount _system = new("00000001", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        public bool IsVolatileFallback => false;
        public bool Load() => true;
        public bool Save() => true;
        public IReadOnlyList<UserAccount> ListAccounts() => new[] { _system };
        public UserAccount? FindByUsername(string username) => string.Equals(username, "SYSTEM", StringComparison.OrdinalIgnoreCase) ? _system : null;
        public UserAccount GetDefaultAccount() => _system;
        public AuthResult Authenticate(string username, string? password) => new(true, _system, "OK");
        public bool CreateAccount(string username, string? password, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
        public bool SetPassword(string username, string? newPassword, out string error) { error = string.Empty; return true; }
        public bool DeleteAccount(string username, out string error) { error = string.Empty; return true; }
        public bool VerifyCredentials(string username, string? password, out UserAccount? account, out string error) { account = _system; error = string.Empty; return true; }
        public bool UpdateAccount(string username, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
    }

    private sealed class TestSession : ISessionManager {
        private readonly UserAccount _account = new("00000001", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        public SessionState State => SessionState.Active;
        public UserAccount? ActiveAccount => _account;
        public void SignIn(UserAccount account) { }
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() { }
    }

    private sealed class TestTimeService : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "(UTC) Coordinated Universal Time";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => new[] { new TimeZoneSummary("UTC", "(UTC) Coordinated Universal Time") };
        public DateTime GetUtcNow() => new(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => GetUtcNow();
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => includeSeconds ? localTime.ToString("hh:mm:ss tt") : localTime.ToString("hh:mm tt");
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    private sealed class TestDisplay : IDisplayModeController {
        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1280;
        public int ScreenHeight => 720;
        public DisplayInfo GetDisplayInfo() => new("Firmware", "QEMU VGA", 1280, 720, 32, true, false, null, null);
        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() => new[] { new DisplayResolution(1280, 720, 32, 0) };
        public void ConfigurePreferredResolution(int? width, int? height) { }
        public bool TrySelectResolution(int width, int height, out string message) { message = "Firmware"; return false; }
        public void ClearPreferredResolution() { }
        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
    }

    private sealed class TestCompositor : ICompositor {
        public TestCompositor(int width, int height) {
            Width = width;
            Height = height;
        }
        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => true;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool HasTrueTypeFont => true;
        public int? CustomScalePercent { get; private set; }
        public int ScalePercent => UiScaling.ResolveScalePercent(Width, Height, CustomScalePercent);
        public void SetScaleOverride(int? scalePercent) => CustomScalePercent = scalePercent;
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => UiScaling.Scale(logicalPx, ScalePercent);
        public int ScaleFont(int logicalPx) => UiScaling.ScaleFont(logicalPx, ScalePercent);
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

    /* :: :: Helpers & Test Doubles :: END :: */
}
