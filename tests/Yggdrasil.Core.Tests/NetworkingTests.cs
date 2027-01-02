#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using yggdrasilKernel.Apps.Settings;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Network;
using yggdrasilKernel.OS.PowerShell;
using yggdrasilKernel.OS.Registry;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.Desktop;
using yggdrasilKernel.UI.WindowManager;

namespace Yggdrasil.Core.Tests;

public sealed class NetworkingTests {
    /* :: :: NetworkProtocolHelpers Tests :: START :: */

    [Theory]
    [InlineData("10.0.2.15", true, 10, 0, 2, 15)]
    [InlineData(" 192.168.1.1 ", true, 192, 168, 1, 1)]
    [InlineData("255.255.255.0", true, 255, 255, 255, 0)]
    [InlineData("256.0.0.1", false, 0, 0, 0, 0)]
    [InlineData("10.0.2", false, 0, 0, 0, 0)]
    [InlineData("example.com", false, 0, 0, 0, 0)]
    [InlineData("", false, 0, 0, 0, 0)]
    public void TryParseIpv4_ValidatesCorrectly(string input, bool expected, byte a, byte b, byte c, byte d) {
        bool ok = NetworkProtocolHelpers.TryParseIpv4(input, out byte oa, out byte ob, out byte oc, out byte od);
        Assert.Equal(expected, ok);
        if (expected) {
            Assert.Equal((a, b, c, d), (oa, ob, oc, od));
            Assert.Equal($"{a}.{b}.{c}.{d}", NetworkProtocolHelpers.FormatIpv4(oa, ob, oc, od));
        }
    }

    [Fact]
    public void ParseDnsServerList_DeduplicatesAndSkipsInvalidEntries() {
        string[] servers = NetworkProtocolHelpers.ParseDnsServerList("10.0.2.3, invalid; 1.1.1.1  10.0.2.3\n8.8.8.8");
        Assert.Equal(new[] { "10.0.2.3", "1.1.1.1", "8.8.8.8" }, servers);
        Assert.Empty(NetworkProtocolHelpers.ParseDnsServerList("bad, nope"));
    }

    [Fact]
    public void TryParseHttpUrl_ParsesHttpAndRejectsHttpsAndBadPorts() {
        Assert.True(NetworkProtocolHelpers.TryParseHttpUrl("http://example.com:8080/hello?a=1", out string host, out int port, out string path, out string err));
        Assert.Equal("example.com", host);
        Assert.Equal(8080, port);
        Assert.Equal("/hello?a=1", path);
        Assert.Equal(string.Empty, err);

        Assert.True(NetworkProtocolHelpers.TryParseHttpUrl("example.org", out string host2, out int port2, out string path2, out _));
        Assert.Equal("example.org", host2);
        Assert.Equal(80, port2);
        Assert.Equal("/", path2);

        Assert.False(NetworkProtocolHelpers.TryParseHttpUrl("https://example.com/", out _, out _, out _, out string tlsErr));
        Assert.Contains("HTTPS", tlsErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(NetworkProtocolHelpers.TryParseHttpUrl("http://example.com:99999/", out _, out _, out _, out _));
        Assert.False(NetworkProtocolHelpers.TryParseHttpUrl("ftp://example.com/", out _, out _, out _, out _));
    }

    [Fact]
    public void ParseHttpResponse_ExtractsStatusContentTypeAndBody() {
        byte[] raw = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 11\r\n\r\nhello world");
        NetworkProtocolHelpers.ParseHttpResponse(raw, raw.Length, out int code, out string text, out string ctype, out string body);
        Assert.Equal(200, code);
        Assert.Equal("OK", text);
        Assert.Equal("text/plain", ctype);
        Assert.Equal("hello world", body);
    }

    /* :: :: NetworkProtocolHelpers Tests :: END :: */
    // //
    /* :: :: NetworkConfigStore Tests :: START :: */

    [Fact]
    public void NetworkConfigStore_RoundTripsStaticAndDhcpConfig() {
        FakeRegistry reg = new();
        FakeNetworkService net = new();

        NetworkConfigStore.SaveStaticConfig(reg, "10.0.2.42", "255.255.255.0", "10.0.2.2", new[] { "10.0.2.3", "1.1.1.1" });
        NetworkConfigStore.SaveHostName(reg, "ygg-box");
        NetworkConfigStore.LoadAndApply(reg, net);

        Assert.Equal(NetworkConfigMode.Static, net.Mode);
        Assert.Equal("10.0.2.42", net.IpAddress);
        Assert.Equal("255.255.255.0", net.SubnetMask);
        Assert.Equal("10.0.2.2", net.Gateway);
        Assert.Equal(new[] { "10.0.2.3", "1.1.1.1" }, net.DnsServers);
        Assert.Equal("ygg-box", net.HostName);
        Assert.True(net.Enabled);

        NetworkConfigStore.SaveDhcpMode(reg);
        NetworkConfigStore.SaveEnabled(reg, false);
        NetworkConfigStore.LoadAndApply(reg, net);
        Assert.Equal(NetworkConfigMode.Dhcp, net.Mode);
        Assert.False(net.Enabled);
        Assert.Equal("Dhcp", reg.GetString(OsRegistryKeys.NetworkMode));
    }

    /* :: :: NetworkConfigStore Tests :: END :: */
    // //
    /* :: :: PowerShell Networking Cmdlets Tests :: START :: */

    [Fact]
    public void PowerShell_NetworkCmdletsAndAliases_ExecuteAndRespectElevation() {
        UserAccount admin = new("00000001", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        UserAccount standard = new("00000002", "guest", PrivilegeLevel.Standard, true, "", "", 0);
        FakeFs fs = new();
        FakeRegistry reg = new();
        FakeNetworkService net = new();
        FakeSession session = new(admin);
        PowerShellEngine engine = CreatePowerShellEngine(fs, reg, session, net);
        IPowerShellSession ps = engine.CreateSession();

        Assert.True(ps.Execute("Get-NetAdapter").Output.Count >= 2);
        Assert.Contains(ps.Execute("ipconfig").Output, l => l.Text.Contains("10.0.2.15", StringComparison.Ordinal));
        Assert.True(ps.Execute("dhcp").Succeeded);
        Assert.Contains(ps.Execute("ping 10.0.2.2 -Count 2").Output, l => l.Text.Contains("Ping statistics for 10.0.2.2", StringComparison.Ordinal) && l.Text.Contains("Received = 2", StringComparison.Ordinal));
        Assert.Contains(ps.Execute("nslookup example.com").Output, l => l.Text.Contains("93.184.216.34", StringComparison.Ordinal));
        Assert.Contains(ps.Execute("tnc 10.0.2.2 -Port 80").Output, l => l.Text.Contains("True", StringComparison.OrdinalIgnoreCase));
        Assert.True(ps.Execute("curl http://example.com/hello -OutFile C:\\page.txt").Succeeded);
        Assert.True(fs.FileExists(@"C:\page.txt"));
        Assert.Equal("hello world", Encoding.UTF8.GetString(fs.ReadAllBytes(@"C:\page.txt")));

        Assert.True(ps.Execute("Set-NetIPAddress -IPAddress 10.0.2.50 -SubnetMask 255.255.255.0 -Gateway 10.0.2.2 -Dns 1.1.1.1").Succeeded);
        Assert.Equal("10.0.2.50", net.IpAddress);
        Assert.Equal("Static", reg.GetString(OsRegistryKeys.NetworkMode));

        Assert.True(ps.Execute("hostname test-node").Succeeded);
        Assert.Equal("test-node", net.HostName);

        // Standard user must be denied admin network mutations.
        session.SignIn(standard);
        PsExecutionResult denied = ps.Execute("Set-NetIPAddress -IPAddress 10.0.2.99");
        Assert.False(denied.Succeeded);
        Assert.NotEqual("10.0.2.99", net.IpAddress);
        Assert.False(ps.Execute("netctl -Disable").Succeeded);
        Assert.True(net.Enabled);
    }

    /* :: :: PowerShell Networking Cmdlets Tests :: END :: */
    // //
    /* :: :: Taskbar Icon & Flyout Tests :: START :: */

    [Theory]
    [InlineData(800, 600, 100)]
    [InlineData(1024, 768, 125)]
    [InlineData(1920, 1080, 150)]
    public void NetworkFlyoutLayout_AndTrayIcon_FitWithinScreenWithoutOverlap(int width, int height, int scale) {
        DesktopLayout desktop = DesktopLayout.Create(width, height, scale);
        Assert.True(desktop.TrayNetworkRect.Right <= desktop.TrayClockRect.X);
        Assert.True(desktop.TrayNetworkRect.X >= desktop.TaskbarRect.X);
        Assert.Equal(DesktopHitTarget.TrayNetwork, desktop.HitTest(desktop.TrayNetworkRect.X + 4, desktop.TrayNetworkRect.Y + 4, isStartMenuOpen: false));

        NetworkFlyoutLayout layout = NetworkFlyoutLayout.Create(desktop);
        Assert.True(layout.FlyoutRect.X >= 0 && layout.FlyoutRect.Right <= width);
        Assert.True(layout.FlyoutRect.Y >= 0 && layout.FlyoutRect.Bottom <= desktop.TaskbarRect.Y);
        Assert.True(layout.ToggleButtonRect.Right <= layout.RenewDhcpButtonRect.X);
        Assert.True(layout.RenewDhcpButtonRect.Right <= layout.PingGatewayButtonRect.X);
        Assert.True(layout.DetailsCardRect.Bottom <= layout.ToggleButtonRect.Y);
        Assert.True(layout.OpenSettingsButtonRect.Y >= layout.FooterRect.Y);
    }

    [Fact]
    public void NetworkFlyoutController_HandlesActionsDismissAndRender() {
        DesktopLayout desktop = DesktopLayout.Create(1024, 768, 100);
        FakeCompositor compositor = new(1024, 768);
        FakeNetworkService net = new();
        FakeRegistry reg = new();
        NetworkFlyoutController flyout = new();
        bool settingsOpened = false;

        flyout.Toggle(desktop, compositor);
        Assert.True(flyout.IsOpen);
        flyout.Render(compositor, desktop, net);
        Assert.True(compositor.DrawTextCalls > 0);

        NetworkFlyoutLayout layout = NetworkFlyoutLayout.Create(desktop);
        flyout.Update(ClickAt(layout.PingGatewayButtonRect), desktop, net, reg, () => settingsOpened = true, compositor);
        Assert.Equal(1, net.PingCalls);

        flyout.Update(ClickAt(layout.RenewDhcpButtonRect), desktop, net, reg, () => settingsOpened = true, compositor);
        Assert.Equal(1, net.RenewCalls);

        flyout.Update(ClickAt(layout.ToggleButtonRect), desktop, net, reg, () => settingsOpened = true, compositor);
        Assert.False(net.Enabled);

        flyout.Update(ClickAt(layout.OpenSettingsButtonRect), desktop, net, reg, () => settingsOpened = true, compositor);
        Assert.True(settingsOpened);
        Assert.False(flyout.IsOpen);

        flyout.Open(desktop, compositor);
        flyout.Update(KeyInput(ConsoleKey.Escape), desktop, net, reg, null, compositor);
        Assert.False(flyout.IsOpen);

        flyout.Open(desktop, compositor);
        flyout.Update(ClickAt(new UiRect(10, 10, 10, 10)), desktop, net, reg, null, compositor);
        Assert.False(flyout.IsOpen);
    }

    /* :: :: Taskbar Icon & Flyout Tests :: END :: */
    // //
    /* :: :: Settings Network Page Tests :: START :: */

    [Fact]
    public void SettingsAppDescriptor_AndNetworkTab_OpenPageApplyStaticAndRunDiagnostics() {
        FakeRegistry reg = new();
        FakeNetworkService net = new();
        UserAccount admin = new("00000001", "SYSTEM", PrivilegeLevel.System, true, "", "", 0);
        FakeSession session = new(admin);
        FakeDisplay display = new();
        FakeTime time = new();
        FakeAssets assets = new();
        FakeAccounts accounts = new(admin);

        SettingsAppDescriptor descriptor = new(display, reg, assets, time, accounts, session, network: net);
        descriptor.RequestInitialPage(SettingsPage.Network);
        SettingsClient client = Assert.IsType<SettingsClient>(descriptor.CreateClient());
        Assert.Equal(SettingsPage.Network, client.ActivePage);

        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(0, 0, 880, 560));
        Assert.True(client.IsOpen);

        FakeCompositor compositor = new(880, 560);
        client.Render(compositor, new UiRect(0, 0, 880, 560), isFocused: true);
        Assert.True(compositor.DrawTextCalls > 0);

        client.NetworkTab.IpEdit.SetText("10.0.2.77");
        client.NetworkTab.MaskEdit.SetText("255.255.255.0");
        client.NetworkTab.GatewayEdit.SetText("10.0.2.2");
        client.NetworkTab.DnsEdit.SetText("10.0.2.3,1.1.1.1");

        client.NetworkTab.SetEditMode(NetworkConfigMode.Static);
        Assert.True(client.NetworkTab.ApplyAndSaveConfig());
        Assert.Equal("10.0.2.77", net.IpAddress);
        Assert.Equal("Static", reg.GetString(OsRegistryKeys.NetworkMode));

        client.NetworkTab.DiagTargetEdit.SetText("10.0.2.2");
        Assert.True(client.NetworkTab.RunPing().Succeeded);
        Assert.Contains("reply", client.NetworkTab.DiagnosticResult, StringComparison.OrdinalIgnoreCase);

        client.NetworkTab.DiagTargetEdit.SetText("example.com");
        Assert.True(client.NetworkTab.RunDnsLookup().Succeeded);
        Assert.Contains("93.184.216.34", client.NetworkTab.DiagnosticResult, StringComparison.Ordinal);

        // RequestInitialPage while open switches existing client directly.
        client.SelectPage(SettingsPage.Display);
        descriptor.RequestInitialPage(SettingsPage.Network);
        Assert.Equal(SettingsPage.Network, client.ActivePage);

        // Standard user cannot mutate network settings.
        session.SignIn(new UserAccount("00000002", "guest", PrivilegeLevel.Standard, true, "", "", 0));
        Assert.False(client.NetworkTab.ToggleAdapterEnabled());
    }

    /* :: :: Settings Network Page Tests :: END :: */
    // //
    /* :: :: Fakes :: START :: */

    private static UiInputSnapshot ClickAt(UiRect rect) {
        return new UiInputSnapshot(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, true, true, false, false, 0, false, Array.Empty<UiKeyPress>());
    }

    private static UiInputSnapshot KeyInput(ConsoleKey key) {
        return new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] { new UiKeyPress(key, '\0', false, false, false, false) });
    }

    private static PowerShellEngine CreatePowerShellEngine(FakeFs fs, FakeRegistry reg, FakeSession session, FakeNetworkService net) {
        FakeAccounts acc = new(session.ActiveAccount!);
        FakeTime time = new();
        FakeDisplay disp = new();
        FakeLog log = new();
        IExecutableDispatcher exec = new ExecutableDispatcher(new BinaryHeaderDetector(fs), new IOsPersonality[] { new WindowsPePersonality() });
        WindowManagerService wm = new(new FakeCompositor(1280, 720));
        return new PowerShellEngine(fs, fs, reg, acc, session, time, disp, exec, wm, log, network: net);
    }

    private sealed class FakeNetworkService : INetworkService {
        public bool Enabled { get; private set; } = true;
        public NetworkConfigMode Mode { get; private set; } = NetworkConfigMode.Dhcp;
        public string IpAddress { get; private set; } = "10.0.2.15";
        public string SubnetMask { get; private set; } = "255.255.255.0";
        public string Gateway { get; private set; } = "10.0.2.2";
        public string[] DnsServers { get; private set; } = { "10.0.2.3" };
        public string HostName { get; private set; } = "yggdrasil";
        public int RenewCalls { get; private set; }
        public int PingCalls { get; private set; }

        public NetworkStatusSummary GetStatus() {
            NetworkConnectionState state = Enabled ? NetworkConnectionState.Connected : NetworkConnectionState.Disconnected;
            return new NetworkStatusSummary(true, state, "e1000e-0", "52:54:00:12:34:56", Mode, Enabled ? IpAddress : string.Empty, SubnetMask, Enabled ? Gateway : string.Empty, DnsServers, HostName, 1, "OK");
        }

        public IReadOnlyList<NetworkAdapterInfo> GetAdapters() => new[] {
            new NetworkAdapterInfo(0, "e1000e-0", "52:54:00:12:34:56", true, Enabled, true, Mode, Enabled ? IpAddress : string.Empty, SubnetMask, Gateway, DnsServers, "fe80::1"),
        };

        public bool SetPrimaryAdapter(int adapterIndex, out string message) { message = "OK"; return adapterIndex == 0; }
        public bool SetEnabled(bool enabled, out string message) { Enabled = enabled; message = enabled ? "Enabled." : "Disabled."; return true; }
        public bool RenewDhcp(out string message) { RenewCalls++; Enabled = true; Mode = NetworkConfigMode.Dhcp; IpAddress = "10.0.2.15"; message = "DHCP lease acquired: 10.0.2.15"; return true; }
        public bool ReleaseDhcp(out string message) { IpAddress = string.Empty; message = "DHCP lease released."; return true; }

        public bool ConfigureStaticIpv4(string ipAddress, string subnetMask, string gateway, string? dnsServer, out string message) {
            if (!NetworkProtocolHelpers.TryParseIpv4(ipAddress, out _, out _, out _, out _)) {
                message = "Invalid IPv4.";
                return false;
            }
            Enabled = true;
            Mode = NetworkConfigMode.Static;
            IpAddress = ipAddress.Trim();
            SubnetMask = string.IsNullOrWhiteSpace(subnetMask) ? "255.255.255.0" : subnetMask.Trim();
            Gateway = gateway.Trim();
            if (!string.IsNullOrWhiteSpace(dnsServer)) {
                DnsServers = new[] { dnsServer.Trim() };
            }
            message = $"Configured static IPv4 {IpAddress}.";
            return true;
        }

        public bool SetDnsServers(string[] dnsServers, out string message) { DnsServers = dnsServers; message = "DNS updated."; return true; }
        public bool SetHostName(string hostName, out string message) { HostName = hostName.Trim(); message = $"Hostname set to {HostName}."; return true; }
        public NetworkPingReply PingOnce(string targetHostOrIp, int sequence = 1, int timeoutMs = 2000) {
            PingCalls++;
            return new NetworkPingReply(true, targetHostOrIp, targetHostOrIp, sequence, 2, "OK");
        }
        public NetworkDnsResult ResolveHost(string hostName, string? dnsServerOverride = null, int timeoutMs = 3000) =>
            new(true, hostName, new[] { "93.184.216.34" }, "10.0.2.3", "OK");
        public NetworkTcpTestResult TestTcpConnection(string hostOrIp, int port, int timeoutMs = 3000) =>
            new(true, hostOrIp, hostOrIp, port, 1, "Connected");
        public NetworkHttpResult HttpGet(string url, int maxBodyBytes = 16384, int timeoutMs = 5000) =>
            new(true, 200, "OK", url, "93.184.216.34", "text/plain", "hello world", 11, string.Empty);

        public void InitializeFromSavedConfig(NetworkConfigMode mode, string ipAddress, string subnetMask, string gateway, string[] dnsServers, string hostName, bool enabled) {
            Mode = mode;
            IpAddress = ipAddress;
            SubnetMask = subnetMask;
            Gateway = gateway;
            DnsServers = dnsServers;
            HostName = hostName;
            Enabled = enabled;
        }
    }

    private sealed class FakeRegistry : IRegistryService {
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

    private sealed class FakeFs : ISystemVolumeService, IFileSystemService {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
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
        public bool FileExists(string path) => _files.ContainsKey(path);
        public bool DirectoryExists(string path) => path == @"C:\";
        public void EnsureDirectory(string path) { }
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));
        public void WriteAllText(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => _files.TryGetValue(path, out byte[]? b) ? b : Array.Empty<byte>();
        public byte[] ReadHeaderBytes(string path, int maxBytes) => ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void DeleteFile(string path) => _files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) { }
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class FakeAccounts : IAccountService {
        private readonly UserAccount _sys;
        public FakeAccounts(UserAccount sys) { _sys = sys; }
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

    private sealed class FakeSession : ISessionManager {
        public FakeSession(UserAccount initial) { ActiveAccount = initial; }
        public SessionState State => SessionState.Active;
        public UserAccount? ActiveAccount { get; private set; }
        public void SignIn(UserAccount account) => ActiveAccount = account;
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() => ActiveAccount = null;
    }

    private sealed class FakeTime : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "UTC";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => new[] { new TimeZoneSummary("UTC", "UTC") };
        public DateTime GetUtcNow() => new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => GetUtcNow();
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => localTime.ToString("hh:mm tt");
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    private sealed class FakeDisplay : IDisplayModeController {
        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1024;
        public int ScreenHeight => 768;
        public DisplayInfo GetDisplayInfo() => new("Firmware", "QEMU VGA", 1024, 768, 32, true, false, null, null);
        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() => new[] { new DisplayResolution(1024, 768, 32, 0) };
        public void ConfigurePreferredResolution(int? width, int? height) { }
        public bool TrySelectResolution(int width, int height, out string message) { message = "OK"; return true; }
        public void ClearPreferredResolution() { }
        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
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

    private sealed class FakeAssets : IAssetService {
        private static readonly BackgroundSettings DefaultBg = new(BackgroundMode.SolidColor, 0xFF005A9Eu, string.Empty);
        public BackgroundSettings GetDesktopBackgroundSettings() => DefaultBg;
        public BackgroundSettings GetLockScreenBackgroundSettings() => DefaultBg;
        public bool SetDesktopBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetDesktopBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public AssetLoadResult LoadFontBytes() => new(UiAssetKind.Font, false, string.Empty, null, 0, 0, null, "Unavailable");
        public AssetLoadResult LoadCursorImage() => new(UiAssetKind.Cursor, false, string.Empty, null, 0, 0, null, "Unavailable");
        public AssetLoadResult LoadStartLogoImage() => new(UiAssetKind.StartLogo, false, string.Empty, null, 0, 0, null, "Unavailable");
        public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) => new(kind, false, path, null, 0, 0, null, "Unavailable");
    }

    private sealed class FakeWindowHost : IWindowHost {
        public int WindowId => 1;
        public void SetTitle(string title) { }
        public void Invalidate() { }
        public void RequestDesktopBackgroundRefresh() { }
        public void RequestDisplayRefresh() { }
        public void RequestClose() { }
    }

    private sealed class FakeCompositor : ICompositor {
        public FakeCompositor(int width, int height) { Width = width; Height = height; }
        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => false;
        public UiRect DirtyBounds => default;
        public bool HasTrueTypeFont => false;
        public int ScalePercent => 100;
        public int? CustomScalePercent => 100;
        public int DrawTextCalls { get; private set; }
        public void SetScaleOverride(int? scalePercent) { }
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
        public void DrawText(string text, int x, int y, int fontSize, uint argb) => DrawTextCalls++;
        public int MeasureTextWidth(string text, int fontSize) => (text?.Length ?? 0) * Math.Max(6, fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize + 2;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    /* :: :: Fakes :: END :: */
}
