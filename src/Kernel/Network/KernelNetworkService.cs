#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cosmos.Kernel.System.Network;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.Network;

/// <summary>
/// Kernel-backed networking service built on Cosmos Gen 3 (3.0.111) NetworkManager,
/// DHCP, ICMP, DNS, and System.Net.Sockets.TcpClient plugs.
/// </summary>
public sealed class KernelNetworkService : INetworkService {
    private const string LogSource = "Network";
    private const string DefaultFallbackHostName = "yggdrasil";
    private const string UnassignedIp = "0.0.0.0";

    private readonly IClock _clock;
    private readonly IKernelLog? _log;
    private bool _enabled = true;
    private NetworkConfigMode _mode = NetworkConfigMode.Dhcp;
    private string _lastMessage = "Network not initialized.";
    private ushort _pingSequenceId = 0x5947;

    public KernelNetworkService(IClock clock, IKernelLog? log = null) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log;
    }

    public void InitializeFromSavedConfig(
        NetworkConfigMode mode,
        string ipAddress,
        string subnetMask,
        string gateway,
        string[] dnsServers,
        string hostName,
        bool enabled
    ) {
        _enabled = enabled;
        _mode = mode;

        string safeHost = string.IsNullOrWhiteSpace(hostName) ? DefaultFallbackHostName : hostName.Trim();
        try {
            DnsConfig.HostName = safeHost;
        } catch (InvalidOperationException ex) {
            _log?.Warning(LogSource, $"Failed to set hostname: {ex.Message}");
        }

        if (dnsServers is { Length: > 0 }) {
            ApplyDnsList(dnsServers);
        }

        if (!NetworkManager.IsEnabled || NetworkManager.DeviceCount <= 0) {
            _lastMessage = "No network adapter detected.";
            _log?.Info(LogSource, _lastMessage);
            return;
        }

        if (!enabled) {
            _lastMessage = "Networking is disabled by configuration.";
            _log?.Info(LogSource, _lastMessage);
            return;
        }

        if (mode == NetworkConfigMode.Static
            && NetworkProtocolHelpers.TryParseIpv4(ipAddress, out _, out _, out _, out _)) {
            string dnsCsv = dnsServers is { Length: > 0 } ? string.Join(",", dnsServers) : string.Empty;
            ConfigureStaticIpv4(ipAddress, subnetMask, gateway, dnsCsv, out _);
            return;
        }

        NetworkAdapter primary = NetworkManager.Primary;
        if (primary.IsValid && primary.LinkUp) {
            RenewDhcp(out _);
        } else {
            _lastMessage = "Network adapter link is down.";
            _log?.Info(LogSource, _lastMessage);
        }
    }

    public NetworkStatusSummary GetStatus() {
        bool stackAvailable = NetworkManager.IsEnabled && NetworkManager.IsInitialized;
        int count = stackAvailable ? NetworkManager.DeviceCount : 0;
        string hostName = SafeGetHostName();
        string[] dns = SnapshotDnsServers();

        if (!stackAvailable || count <= 0) {
            return new NetworkStatusSummary(
                IsStackAvailable: false,
                State: NetworkConnectionState.Unavailable,
                PrimaryAdapterName: "None",
                MacAddress: "00:00:00:00:00:00",
                Mode: _mode,
                IpAddress: UnassignedIp,
                SubnetMask: UnassignedIp,
                DefaultGateway: UnassignedIp,
                DnsServers: dns,
                HostName: hostName,
                AdapterCount: 0,
                LastMessage: _lastMessage
            );
        }

        NetworkAdapter primary = NetworkManager.Primary;
        if (!primary.IsValid) {
            primary = NetworkManager.GetAdapter(0);
        }

        string ip = FormatAddress(primary.IPConfig?.Address);
        string mask = FormatAddress(primary.IPConfig?.SubnetMask);
        string gw = FormatAddress(primary.IPConfig?.DefaultGateway);
        bool hasIp = ip != UnassignedIp;

        NetworkConnectionState state = !_enabled || !primary.LinkUp
            ? NetworkConnectionState.Disconnected
            : hasIp
                ? NetworkConnectionState.Connected
                : NetworkConnectionState.Configuring;

        return new NetworkStatusSummary(
            IsStackAvailable: true,
            State: state,
            PrimaryAdapterName: string.IsNullOrWhiteSpace(primary.Name) ? $"eth{primary.Index}" : primary.Name,
            MacAddress: primary.MacAddress.ToString(),
            Mode: _mode,
            IpAddress: ip,
            SubnetMask: mask,
            DefaultGateway: gw,
            DnsServers: dns,
            HostName: hostName,
            AdapterCount: count,
            LastMessage: _lastMessage
        );
    }

    public IReadOnlyList<NetworkAdapterInfo> GetAdapters() {
        if (!NetworkManager.IsEnabled || !NetworkManager.IsInitialized) {
            return Array.Empty<NetworkAdapterInfo>();
        }

        int count = NetworkManager.DeviceCount;
        List<NetworkAdapterInfo> result = new(count);
        NetworkAdapter primary = NetworkManager.Primary;
        string[] dns = SnapshotDnsServers();

        for (int i = 0; i < count; i++) {
            NetworkAdapter adapter = NetworkManager.GetAdapter(i);
            if (!adapter.IsValid) {
                continue;
            }
            bool isPrimary = primary.IsValid && primary.Index == adapter.Index;
            string name = string.IsNullOrWhiteSpace(adapter.Name) ? $"eth{adapter.Index}" : adapter.Name;
            result.Add(new NetworkAdapterInfo(
                Index: adapter.Index,
                Name: name,
                MacAddress: adapter.MacAddress.ToString(),
                LinkUp: adapter.LinkUp,
                IsEnabled: _enabled && adapter.Ready,
                IsPrimary: isPrimary,
                Mode: _mode,
                IpAddress: FormatAddress(adapter.IPConfig?.Address),
                SubnetMask: FormatAddress(adapter.IPConfig?.SubnetMask),
                DefaultGateway: FormatAddress(adapter.IPConfig?.DefaultGateway),
                DnsServers: dns,
                LinkLocalIpv6: adapter.LinkLocalAddress?.ToString() ?? string.Empty
            ));
        }
        return result;
    }

    public bool SetPrimaryAdapter(int adapterIndex, out string message) {
        if (!TryGetAdapterByIndex(adapterIndex, out NetworkAdapter adapter, out message)) {
            return false;
        }
        NetworkManager.Primary = adapter;
        message = $"Primary adapter set to {adapter.Name} (index {adapter.Index}).";
        _lastMessage = message;
        _log?.Info(LogSource, message);
        return true;
    }

    public bool SetEnabled(bool enabled, out string message) {
        _enabled = enabled;
        if (!enabled) {
            try {
                NetworkStack.RemoveAllConfigIP();
            } catch (InvalidOperationException ex) {
                _log?.Warning(LogSource, $"RemoveAllConfigIP warning: {ex.Message}");
            }
            message = "Networking disabled.";
            _lastMessage = message;
            _log?.Info(LogSource, message);
            return true;
        }

        if (!NetworkManager.IsEnabled || NetworkManager.DeviceCount <= 0) {
            message = "Networking enabled, but no network adapter is attached.";
            _lastMessage = message;
            return false;
        }

        if (_mode == NetworkConfigMode.Dhcp) {
            return RenewDhcp(out message);
        }
        message = "Networking enabled.";
        _lastMessage = message;
        return true;
    }

    public bool RenewDhcp(out string message) {
        if (!TryGetActivePrimary(out NetworkAdapter adapter, out message)) {
            _lastMessage = message;
            return false;
        }
        if (!_enabled) {
            message = "Networking is disabled. Enable it before requesting DHCP.";
            _lastMessage = message;
            return false;
        }

        try {
            _mode = NetworkConfigMode.Dhcp;
            using DhcpClient client = new(adapter);
            int rc = client.SendDiscoverPacket();
            if (rc >= 0) {
                string ip = FormatAddress(adapter.IPConfig?.Address);
                message = $"DHCP lease acquired: {ip} ({adapter.Name}).";
                _lastMessage = message;
                _log?.Info(LogSource, message);
                return true;
            }
            message = $"DHCP discovery failed (code {rc}).";
            _lastMessage = message;
            _log?.Warning(LogSource, message);
            return false;
        } catch (IOException ex) {
            message = $"DHCP I/O error: {ex.Message}";
        } catch (InvalidOperationException ex) {
            message = $"DHCP failed: {ex.Message}";
        } catch (TimeoutException ex) {
            message = $"DHCP timed out: {ex.Message}";
        }
        _lastMessage = message;
        _log?.Warning(LogSource, message);
        return false;
    }

    public bool ReleaseDhcp(out string message) {
        if (!TryGetActivePrimary(out NetworkAdapter adapter, out message)) {
            _lastMessage = message;
            return false;
        }

        try {
            using DhcpClient client = new(adapter);
            client.SendReleasePacket();
            NetworkStack.RemoveAllConfigIP();
            message = $"Released DHCP lease on {adapter.Name}.";
            _lastMessage = message;
            _log?.Info(LogSource, message);
            return true;
        } catch (IOException ex) {
            message = $"DHCP release I/O error: {ex.Message}";
        } catch (InvalidOperationException ex) {
            message = $"DHCP release failed: {ex.Message}";
        }
        _lastMessage = message;
        _log?.Warning(LogSource, message);
        return false;
    }

    public bool ConfigureStaticIpv4(
        string ipAddress,
        string subnetMask,
        string gateway,
        string? dnsServer,
        out string message
    ) {
        if (!TryGetActivePrimary(out NetworkAdapter adapter, out message)) {
            _lastMessage = message;
            return false;
        }

        if (!TryCreateAddress4(ipAddress, out Address4? ipAddr) || ipAddr is null) {
            message = $"Invalid IPv4 address: '{ipAddress}'.";
            _lastMessage = message;
            return false;
        }

        string effectiveMask = string.IsNullOrWhiteSpace(subnetMask) ? "255.255.255.0" : subnetMask;
        if (!TryCreateAddress4(effectiveMask, out Address4? maskAddr) || maskAddr is null) {
            message = $"Invalid subnet mask: '{effectiveMask}'.";
            _lastMessage = message;
            return false;
        }

        Address4 gwAddr = new(0, 0, 0, 0);
        if (!string.IsNullOrWhiteSpace(gateway) && (!TryCreateAddress4(gateway, out Address4? parsedGw) || parsedGw is null)) {
            message = $"Invalid default gateway: '{gateway}'.";
            _lastMessage = message;
            return false;
        } else if (!string.IsNullOrWhiteSpace(gateway)) {
            TryCreateAddress4(gateway, out Address4? parsed);
            if (parsed is not null) {
                gwAddr = parsed;
            }
        }

        try {
            bool ok = IPConfig.Enable(adapter, ipAddr, maskAddr, gwAddr);
            if (!ok) {
                message = $"Failed applying static IPv4 {ipAddr} to {adapter.Name}.";
                _lastMessage = message;
                return false;
            }
            _enabled = true;
            _mode = NetworkConfigMode.Static;
            if (!string.IsNullOrWhiteSpace(dnsServer)) {
                ApplyDnsList(NetworkProtocolHelpers.ParseDnsServerList(dnsServer));
            }
            message = $"Configured static IPv4 {ipAddr} / {maskAddr} (gw {gwAddr}) on {adapter.Name}.";
            _lastMessage = message;
            _log?.Info(LogSource, message);
            return true;
        } catch (InvalidOperationException ex) {
            message = $"Static IPv4 configuration error: {ex.Message}";
            _lastMessage = message;
            _log?.Warning(LogSource, message);
            return false;
        }
    }

    public bool SetDnsServers(string[] dnsServers, out string message) {
        string[] cleaned = dnsServers ?? Array.Empty<string>();
        List<string> valid = new(cleaned.Length);
        for (int i = 0; i < cleaned.Length; i++) {
            if (!NetworkProtocolHelpers.TryParseIpv4(cleaned[i], out byte a, out byte b, out byte c, out byte d)) {
                message = $"Invalid DNS server IPv4 address: '{cleaned[i]}'.";
                _lastMessage = message;
                return false;
            }
            valid.Add(NetworkProtocolHelpers.FormatIpv4(a, b, c, d));
        }
        ApplyDnsList(valid.ToArray());
        message = valid.Count > 0 ? $"DNS servers set to: {string.Join(", ", valid)}" : "Cleared DNS servers.";
        _lastMessage = message;
        _log?.Info(LogSource, message);
        return true;
    }

    public bool SetHostName(string hostName, out string message) {
        string trimmed = (hostName ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > 63 || trimmed.IndexOf(' ') >= 0) {
            message = "Hostname must be 1..63 characters without spaces.";
            return false;
        }
        DnsConfig.HostName = trimmed;
        message = $"Hostname set to '{trimmed}'.";
        _lastMessage = message;
        _log?.Info(LogSource, message);
        return true;
    }

    public NetworkPingReply PingOnce(string targetHostOrIp, int sequence = 1, int timeoutMs = 2000) {
        if (!TryResolveTargetIpv4(targetHostOrIp, out Address4? targetAddr, out string resolvedIp, out string err) || targetAddr is null) {
            return new NetworkPingReply(false, targetHostOrIp, string.Empty, sequence, -1, err);
        }

        try {
            ushort id = _pingSequenceId++;
            using IcmpClient client = new();
            client.Connect(targetAddr);
            client.SendEcho(id, unchecked((ushort)sequence));
            Cosmos.Kernel.System.Network.EndPoint src = new(targetAddr, 0);
            int rttMs = client.Receive(ref src, Math.Clamp(timeoutMs, 250, 10000));
            if (rttMs >= 0) {
                return new NetworkPingReply(true, targetHostOrIp, resolvedIp, sequence, rttMs, $"Reply from {resolvedIp}: time={rttMs}ms");
            }
            return new NetworkPingReply(false, targetHostOrIp, resolvedIp, sequence, -1, $"Request timed out ({resolvedIp}).");
        } catch (IOException ex) {
            return new NetworkPingReply(false, targetHostOrIp, resolvedIp, sequence, -1, $"Ping I/O error: {ex.Message}");
        } catch (InvalidOperationException ex) {
            return new NetworkPingReply(false, targetHostOrIp, resolvedIp, sequence, -1, $"Ping failed: {ex.Message}");
        }
    }

    public NetworkDnsResult ResolveHost(string hostName, string? dnsServerOverride = null, int timeoutMs = 3000) {
        string target = (hostName ?? string.Empty).Trim();
        if (target.Length == 0) {
            return new NetworkDnsResult(false, string.Empty, Array.Empty<string>(), string.Empty, "Hostname cannot be empty.");
        }

        if (NetworkProtocolHelpers.TryParseIpv4(target, out byte a, out byte b, out byte c, out byte d)) {
            string literal = NetworkProtocolHelpers.FormatIpv4(a, b, c, d);
            return new NetworkDnsResult(true, target, new[] { literal }, "literal", $"Resolved literal IPv4 {literal}.");
        }

        Address? serverAddr = ResolveDnsServerAddress(dnsServerOverride, out string serverText);
        if (serverAddr is null) {
            return new NetworkDnsResult(false, target, Array.Empty<string>(), string.Empty, "No DNS server configured.");
        }

        try {
            using DnsClient client = new();
            client.Connect(serverAddr);
            client.SendQuery(target, 1);
            List<Address>? answers = client.ReceiveAll(Math.Clamp(timeoutMs, 500, 10000));
            List<string> results = new();
            if (answers is not null) {
                for (int i = 0; i < answers.Count; i++) {
                    string text = FormatAddress(answers[i]);
                    if (text != UnassignedIp && !results.Contains(text)) {
                        results.Add(text);
                    }
                }
            }
            if (results.Count > 0) {
                return new NetworkDnsResult(true, target, results.ToArray(), serverText, $"Resolved {target} via {serverText}.");
            }
            return new NetworkDnsResult(false, target, Array.Empty<string>(), serverText, $"No A records returned for '{target}' from {serverText}.");
        } catch (IOException ex) {
            return new NetworkDnsResult(false, target, Array.Empty<string>(), serverText, $"DNS I/O error: {ex.Message}");
        } catch (InvalidOperationException ex) {
            return new NetworkDnsResult(false, target, Array.Empty<string>(), serverText, $"DNS lookup failed: {ex.Message}");
        }
    }

    public NetworkTcpTestResult TestTcpConnection(string hostOrIp, int port, int timeoutMs = 3000) {
        if (port < 1 || port > 65535) {
            return new NetworkTcpTestResult(false, hostOrIp, string.Empty, port, -1, "Port must be between 1 and 65535.");
        }
        if (!TryResolveTargetIpv4(hostOrIp, out _, out string resolvedIp, out string err)) {
            return new NetworkTcpTestResult(false, hostOrIp, string.Empty, port, -1, err);
        }

        DateTime start = _clock.GetUtcNow();
        try {
            using TcpClient tcp = new();
            tcp.ReceiveTimeout = Math.Clamp(timeoutMs, 500, 15000);
            tcp.SendTimeout = Math.Clamp(timeoutMs, 500, 15000);
            tcp.Connect(IPAddress.Parse(resolvedIp), port);
            int elapsed = (int)Math.Max(0, (_clock.GetUtcNow() - start).TotalMilliseconds);
            return new NetworkTcpTestResult(true, hostOrIp, resolvedIp, port, elapsed, $"TCP connection succeeded to {resolvedIp}:{port} ({elapsed}ms).");
        } catch (SocketException ex) {
            return new NetworkTcpTestResult(false, hostOrIp, resolvedIp, port, -1, $"TCP connect failed ({resolvedIp}:{port}): {ex.Message}");
        } catch (IOException ex) {
            return new NetworkTcpTestResult(false, hostOrIp, resolvedIp, port, -1, $"TCP I/O error: {ex.Message}");
        } catch (InvalidOperationException ex) {
            return new NetworkTcpTestResult(false, hostOrIp, resolvedIp, port, -1, $"TCP error: {ex.Message}");
        }
    }

    public NetworkHttpResult HttpGet(string url, int maxBodyBytes = 16384, int timeoutMs = 5000) {
        if (!NetworkProtocolHelpers.TryParseHttpUrl(url, out string host, out int port, out string path, out string parseErr)) {
            return new NetworkHttpResult(false, 0, string.Empty, url ?? string.Empty, string.Empty, string.Empty, string.Empty, 0, parseErr);
        }
        if (!TryResolveTargetIpv4(host, out _, out string resolvedIp, out string err)) {
            return new NetworkHttpResult(false, 0, string.Empty, url, string.Empty, string.Empty, string.Empty, 0, err);
        }

        int cap = Math.Clamp(maxBodyBytes, 512, 65536);
        try {
            using TcpClient tcp = new();
            tcp.ReceiveTimeout = Math.Clamp(timeoutMs, 500, 15000);
            tcp.SendTimeout = Math.Clamp(timeoutMs, 500, 15000);
            tcp.Connect(IPAddress.Parse(resolvedIp), port);
            using NetworkStream stream = tcp.GetStream();

            string hostHeader = port == 80 ? host : $"{host}:{port}";
            string reqText = $"GET {path} HTTP/1.1\r\nHost: {hostHeader}\r\nUser-Agent: YggdrasilOS/1.0\r\nConnection: close\r\n\r\n";
            byte[] reqBytes = Encoding.ASCII.GetBytes(reqText);
            stream.Write(reqBytes, 0, reqBytes.Length);
            stream.Flush();

            byte[] buf = new byte[cap];
            int total = 0;
            while (total < buf.Length) {
                int read = stream.Read(buf, total, buf.Length - total);
                if (read <= 0) {
                    break;
                }
                total += read;
            }

            NetworkProtocolHelpers.ParseHttpResponse(buf, total, out int statusCode, out string statusText, out string contentType, out string body);
            bool ok = statusCode > 0;
            return new NetworkHttpResult(ok, statusCode, statusText, url, resolvedIp, contentType, body, total, ok ? string.Empty : "Empty or invalid HTTP response.");
        } catch (SocketException ex) {
            return new NetworkHttpResult(false, 0, string.Empty, url, resolvedIp, string.Empty, string.Empty, 0, $"HTTP socket error: {ex.Message}");
        } catch (IOException ex) {
            return new NetworkHttpResult(false, 0, string.Empty, url, resolvedIp, string.Empty, string.Empty, 0, $"HTTP I/O error: {ex.Message}");
        } catch (InvalidOperationException ex) {
            return new NetworkHttpResult(false, 0, string.Empty, url, resolvedIp, string.Empty, string.Empty, 0, $"HTTP error: {ex.Message}");
        }
    }

    private bool TryGetActivePrimary(out NetworkAdapter adapter, out string error) {
        adapter = default;
        if (!NetworkManager.IsEnabled || !NetworkManager.IsInitialized || NetworkManager.DeviceCount <= 0) {
            error = "No network adapter detected.";
            return false;
        }
        adapter = NetworkManager.Primary;
        if (!adapter.IsValid) {
            adapter = NetworkManager.GetAdapter(0);
        }
        if (!adapter.IsValid) {
            error = "Primary network adapter is unavailable.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool TryGetAdapterByIndex(int adapterIndex, out NetworkAdapter adapter, out string error) {
        adapter = default;
        if (!NetworkManager.IsEnabled || !NetworkManager.IsInitialized) {
            error = "Network stack is unavailable.";
            return false;
        }
        for (int i = 0; i < NetworkManager.DeviceCount; i++) {
            NetworkAdapter candidate = NetworkManager.GetAdapter(i);
            if (candidate.IsValid && candidate.Index == adapterIndex) {
                adapter = candidate;
                error = string.Empty;
                return true;
            }
        }
        error = $"Network adapter index {adapterIndex} not found.";
        return false;
    }

    private bool TryResolveTargetIpv4(string targetHostOrIp, out Address4? address, out string resolvedIp, out string error) {
        address = null;
        resolvedIp = string.Empty;
        if (string.IsNullOrWhiteSpace(targetHostOrIp)) {
            error = "Target host or IPv4 address cannot be empty.";
            return false;
        }
        if (TryCreateAddress4(targetHostOrIp, out address) && address is not null) {
            resolvedIp = address.ToString();
            error = string.Empty;
            return true;
        }
        NetworkDnsResult dns = ResolveHost(targetHostOrIp);
        if (!dns.Succeeded || dns.Addresses.Length == 0) {
            error = dns.Message;
            return false;
        }
        if (TryCreateAddress4(dns.Addresses[0], out address) && address is not null) {
            resolvedIp = address.ToString();
            error = string.Empty;
            return true;
        }
        error = $"Resolved address '{dns.Addresses[0]}' is not a valid IPv4 address.";
        return false;
    }

    private static Address? ResolveDnsServerAddress(string? overrideText, out string serverText) {
        if (!string.IsNullOrWhiteSpace(overrideText) && TryCreateAddress4(overrideText, out Address4? over) && over is not null) {
            serverText = over.ToString();
            return over;
        }
        IReadOnlyList<Address> existing = DnsConfig.Nameservers;
        for (int i = 0; i < existing.Count; i++) {
            Address ns = existing[i];
            if (ns is not null && !ns.IsZero) {
                serverText = FormatAddress(ns);
                return ns;
            }
        }
        NetworkAdapter primary = NetworkManager.Primary;
        if (primary.IsValid && primary.IPConfig?.DefaultGateway is Address gw && !gw.IsZero) {
            serverText = FormatAddress(gw);
            return gw;
        }
        serverText = string.Empty;
        return null;
    }

    private static void ApplyDnsList(string[] servers) {
        IReadOnlyList<Address> existing = DnsConfig.Nameservers;
        List<Address> toRemove = new(existing.Count);
        for (int i = 0; i < existing.Count; i++) {
            toRemove.Add(existing[i]);
        }
        for (int i = 0; i < toRemove.Count; i++) {
            DnsConfig.Remove(toRemove[i]);
        }
        for (int i = 0; i < servers.Length; i++) {
            if (TryCreateAddress4(servers[i], out Address4? addr) && addr is not null) {
                DnsConfig.Add(addr);
            }
        }
    }

    private static string[] SnapshotDnsServers() {
        IReadOnlyList<Address> ns = DnsConfig.Nameservers;
        List<string> result = new(ns.Count);
        for (int i = 0; i < ns.Count; i++) {
            string text = FormatAddress(ns[i]);
            if (text != UnassignedIp) {
                result.Add(text);
            }
        }
        return result.ToArray();
    }

    private static string SafeGetHostName() {
        string? name = DnsConfig.HostName;
        return string.IsNullOrWhiteSpace(name) ? DefaultFallbackHostName : name;
    }

    private static bool TryCreateAddress4(string? text, out Address4? addr) {
        addr = null;
        if (!NetworkProtocolHelpers.TryParseIpv4(text, out byte a, out byte b, out byte c, out byte d)) {
            return false;
        }
        addr = new Address4(a, b, c, d);
        return true;
    }

    private static string FormatAddress(Address? addr) {
        return addr is null || addr.IsZero ? UnassignedIp : addr.ToString();
    }
}
