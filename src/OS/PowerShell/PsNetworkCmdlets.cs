#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.PowerShell;

/// <summary>
/// Built-in PowerShell networking cmdlets and familiar CLI aliases (ipconfig, ping,
/// nslookup, dhcp, curl, tnc, hostname, netadapter, netctl, set-ip, set-dns).
/// Strictly isolated to Contracts.* and OS.PowerShell.
/// </summary>
internal static class PsNetworkCmdlets {
    private const string NetEnabledKey = @"HKLM\System\Network\Enabled";
    private const string NetModeKey = @"HKLM\System\Network\Mode";
    private const string NetIpKey = @"HKLM\System\Network\IpAddress";
    private const string NetMaskKey = @"HKLM\System\Network\SubnetMask";
    private const string NetGwKey = @"HKLM\System\Network\Gateway";
    private const string NetDnsKey = @"HKLM\System\Network\DnsServers";
    private const string NetHostKey = @"HKLM\System\Network\HostName";

    internal static void Register(PsCmdletRegistry r) {
        r.Register("Get-NetAdapter", "Network", "Get-NetAdapter", "Lists attached network adapters and link status.", HandleGetNetAdapter, "netadapter");
        r.Register("Get-NetIPConfiguration", "Network", "Get-NetIPConfiguration", "Displays IPv4, gateway, DNS, MAC, and hostname configuration.", HandleGetNetIpConfig, "ipconfig", "ifconfig", "get-netip");
        r.Register("Request-DhcpLease", "Network", "Request-DhcpLease [-Release]", "Requests or releases a DHCP IPv4 lease.", HandleRequestDhcp, "dhcp", "renew-ip");
        r.Register("Set-NetIPAddress", "Network", "Set-NetIPAddress -IPAddress <ip> [-SubnetMask <mask>] [-Gateway <gw>] [-Dns <dns>] | -Dhcp", "Configures static IPv4 or DHCP mode (Admin/System).", HandleSetNetIp, "set-ip");
        r.Register("Set-NetDnsServer", "Network", "Set-NetDnsServer <ip[,ip...]>", "Configures DNS server addresses (Admin/System).", HandleSetDns, "set-dns");
        r.Register("Set-NetAdapterState", "Network", "Set-NetAdapterState [-Enable | -Disable]", "Enables or disables networking (Admin/System).", HandleSetAdapterState, "netctl");
        r.Register("Get-HostName", "Network", "Get-HostName [-Set <name>]", "Displays or updates the system hostname.", HandleHostName, "hostname");
        r.Register("Test-Connection", "Network", "Test-Connection <host> [-Count <1..10>] [-Timeout <ms>]", "Sends ICMP echo requests (ping).", HandlePing, "ping");
        r.Register("Resolve-DnsName", "Network", "Resolve-DnsName <host> [-Server <dnsIp>]", "Resolves a hostname to IPv4 addresses via DNS.", HandleResolveDns, "nslookup", "dig");
        r.Register("Test-NetConnection", "Network", "Test-NetConnection <host> [-Port <1..65535>] [-Timeout <ms>]", "Tests TCP port reachability or ICMP ping.", HandleTestNetConnection, "tnc", "nc");
        r.Register("Invoke-WebRequest", "Network", "Invoke-WebRequest <http://url> [-OutFile <path>]", "Performs an HTTP/1.1 GET request.", HandleInvokeWebRequest, "curl", "wget", "iwr");
    }

    private static List<PsObject> HandleGetNetAdapter(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        IReadOnlyList<NetworkAdapterInfo> adapters = net.GetAdapters();
        if (adapters.Count == 0) {
            ctx.WriteImmediate("No network adapters detected.", PsStreamKind.Warning);
            return new List<PsObject>();
        }
        List<PsObject> rows = new(adapters.Count);
        for (int i = 0; i < adapters.Count; i++) {
            NetworkAdapterInfo a = adapters[i];
            rows.Add(PsObject.Create(
                "NetAdapter",
                new[] { "Index", "Name", "Mac", "Link", "Enabled", "Primary", "Mode", "IPv4" },
                ("Index", (long)a.Index),
                ("Name", a.Name),
                ("Mac", a.MacAddress),
                ("Link", a.LinkUp ? "Up" : "Down"),
                ("Enabled", a.IsEnabled),
                ("Primary", a.IsPrimary),
                ("Mode", a.Mode.ToString()),
                ("IPv4", a.IpAddress)
            ));
        }
        return rows;
    }

    private static List<PsObject> HandleGetNetIpConfig(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        NetworkStatusSummary s = net.GetStatus();
        string dns = s.DnsServers.Length > 0 ? string.Join(", ", s.DnsServers) : "(none)";
        PsObject obj = PsObject.Create(
            "NetIPConfiguration",
            new[] { "Status", "Adapter", "HostName", "Mac", "Mode", "IPv4", "SubnetMask", "Gateway", "DnsServers", "Adapters" },
            ("Status", s.State.ToString()),
            ("Adapter", s.PrimaryAdapterName),
            ("HostName", s.HostName),
            ("Mac", s.MacAddress),
            ("Mode", s.Mode.ToString()),
            ("IPv4", s.IpAddress),
            ("SubnetMask", s.SubnetMask),
            ("Gateway", s.DefaultGateway),
            ("DnsServers", dns),
            ("Adapters", (long)s.AdapterCount)
        );
        return new List<PsObject> { obj };
    }

    private static List<PsObject> HandleRequestDhcp(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        if (inv.HasSwitch("Release")) {
            bool released = net.ReleaseDhcp(out string relMsg);
            if (released) {
                ctx.WriteImmediate(relMsg);
            } else {
                ctx.WriteError($"Request-DhcpLease: {relMsg}");
            }
            return new List<PsObject>();
        }

        bool ok = net.RenewDhcp(out string msg);
        if (ok) {
            ctx.Registry.SetBool(NetEnabledKey, true);
            ctx.Registry.SetString(NetModeKey, "Dhcp");
            PersistRegistry(ctx);
            ctx.WriteImmediate(msg, PsStreamKind.Accent);
        } else {
            ctx.WriteError($"Request-DhcpLease: {msg}");
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleSetNetIp(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!RequireAdmin(ctx, "Set-NetIPAddress") || !TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }

        if (inv.HasSwitch("Dhcp")) {
            bool ok = net.RenewDhcp(out string msg);
            if (ok) {
                ctx.Registry.SetBool(NetEnabledKey, true);
                ctx.Registry.SetString(NetModeKey, "Dhcp");
                PersistRegistry(ctx);
                ctx.WriteImmediate(msg, PsStreamKind.Accent);
            } else {
                ctx.WriteError($"Set-NetIPAddress: {msg}");
            }
            return new List<PsObject>();
        }

        string ip = GetStringParam(inv, "IPAddress", 0);
        string mask = GetStringParam(inv, "SubnetMask", 1);
        if (mask.Length == 0) {
            mask = "255.255.255.0";
        }
        string gw = GetStringParam(inv, "Gateway", 2);
        string dns = GetStringParam(inv, "Dns", 3);

        if (ip.Length == 0) {
            ctx.WriteError("Set-NetIPAddress: Specify -IPAddress <ip> or -Dhcp.");
            return new List<PsObject>();
        }

        if (!net.ConfigureStaticIpv4(ip, mask, gw, dns, out string resultMsg)) {
            ctx.WriteError($"Set-NetIPAddress: {resultMsg}");
            return new List<PsObject>();
        }

        ctx.Registry.SetBool(NetEnabledKey, true);
        ctx.Registry.SetString(NetModeKey, "Static");
        ctx.Registry.SetString(NetIpKey, ip);
        ctx.Registry.SetString(NetMaskKey, mask);
        ctx.Registry.SetString(NetGwKey, gw);
        if (dns.Length > 0) {
            string[] parsed = NetworkProtocolHelpers.ParseDnsServerList(dns);
            ctx.Registry.SetString(NetDnsKey, string.Join(",", parsed));
        }
        PersistRegistry(ctx);
        ctx.WriteImmediate(resultMsg, PsStreamKind.Accent);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleSetDns(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!RequireAdmin(ctx, "Set-NetDnsServer") || !TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }

        string raw = GetStringParam(inv, "Server", 0);
        string[] servers = NetworkProtocolHelpers.ParseDnsServerList(raw);
        if (servers.Length == 0 && !string.IsNullOrWhiteSpace(raw)) {
            ctx.WriteError($"Set-NetDnsServer: No valid IPv4 addresses in '{raw}'.");
            return new List<PsObject>();
        }
        if (!net.SetDnsServers(servers, out string msg)) {
            ctx.WriteError($"Set-NetDnsServer: {msg}");
            return new List<PsObject>();
        }
        ctx.Registry.SetString(NetDnsKey, servers.Length > 0 ? string.Join(",", servers) : string.Empty);
        PersistRegistry(ctx);
        ctx.WriteImmediate(msg, PsStreamKind.Accent);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleSetAdapterState(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!RequireAdmin(ctx, "Set-NetAdapterState") || !TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }

        bool enable = inv.HasSwitch("Enable");
        bool disable = inv.HasSwitch("Disable");
        if (enable == disable && inv.PositionalArguments.Count > 0) {
            string word = PsValueConverter.ToDisplayString(inv.PositionalArguments[0]).Trim();
            enable = string.Equals(word, "enable", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "on", StringComparison.OrdinalIgnoreCase);
            disable = string.Equals(word, "disable", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "off", StringComparison.OrdinalIgnoreCase);
        }
        if (enable == disable) {
            ctx.WriteError("Set-NetAdapterState: Specify -Enable or -Disable.");
            return new List<PsObject>();
        }

        bool target = enable;
        bool ok = net.SetEnabled(target, out string msg);
        ctx.Registry.SetBool(NetEnabledKey, target);
        PersistRegistry(ctx);
        if (ok) {
            ctx.WriteImmediate(msg, PsStreamKind.Accent);
        } else {
            ctx.WriteImmediate(msg, PsStreamKind.Warning);
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleHostName(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        string next = GetStringParam(inv, "Set", -1);
        if (next.Length == 0 && inv.PositionalArguments.Count > 0) {
            next = PsValueConverter.ToDisplayString(inv.PositionalArguments[0]).Trim();
        }
        if (next.Length == 0) {
            ctx.WriteImmediate(net.GetStatus().HostName);
            return new List<PsObject>();
        }
        if (!RequireAdmin(ctx, "Get-HostName -Set")) {
            return new List<PsObject>();
        }
        if (!net.SetHostName(next, out string msg)) {
            ctx.WriteError($"Get-HostName: {msg}");
            return new List<PsObject>();
        }
        ctx.Registry.SetString(NetHostKey, next);
        PersistRegistry(ctx);
        ctx.WriteImmediate(msg, PsStreamKind.Accent);
        return new List<PsObject>();
    }

    private static List<PsObject> HandlePing(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        string target = GetStringParam(inv, "ComputerName", 0);
        if (target.Length == 0) {
            ctx.WriteError("Test-Connection: Target host or IPv4 address is required.");
            return new List<PsObject>();
        }
        int count = Math.Clamp(GetIntParam(inv, "Count", 4), 1, 10);
        int timeout = Math.Clamp(GetIntParam(inv, "Timeout", 2000), 250, 10000);

        List<PsObject> results = new(count);
        int received = 0;
        for (int seq = 1; seq <= count; seq++) {
            NetworkPingReply reply = net.PingOnce(target, seq, timeout);
            if (reply.Succeeded) {
                received++;
            }
            ctx.WriteImmediate(reply.Message, reply.Succeeded ? PsStreamKind.Output : PsStreamKind.Warning);
            results.Add(PsObject.Create(
                "PingReply",
                new[] { "Target", "Address", "Seq", "Status", "TimeMs" },
                ("Target", reply.TargetHost),
                ("Address", reply.ResolvedIp),
                ("Seq", (long)reply.Sequence),
                ("Status", reply.Succeeded ? "Success" : "Timeout"),
                ("TimeMs", (long)reply.RoundTripMs)
            ));
        }
        ctx.WriteImmediate($"Ping statistics for {target}: Sent = {count}, Received = {received}, Lost = {count - received}.", PsStreamKind.Accent);
        return results;
    }

    private static List<PsObject> HandleResolveDns(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        string name = GetStringParam(inv, "Name", 0);
        if (name.Length == 0) {
            ctx.WriteError("Resolve-DnsName: Hostname is required.");
            return new List<PsObject>();
        }
        string server = GetStringParam(inv, "Server", 1);
        NetworkDnsResult res = net.ResolveHost(name, server.Length > 0 ? server : null);
        if (!res.Succeeded) {
            ctx.WriteError($"Resolve-DnsName: {res.Message}");
            return new List<PsObject>();
        }
        List<PsObject> rows = new(res.Addresses.Length);
        for (int i = 0; i < res.Addresses.Length; i++) {
            rows.Add(PsObject.Create(
                "DnsRecord",
                new[] { "Name", "Type", "IPAddress", "Server" },
                ("Name", res.HostName),
                ("Type", "A"),
                ("IPAddress", res.Addresses[i]),
                ("Server", res.DnsServer)
            ));
        }
        return rows;
    }

    private static List<PsObject> HandleTestNetConnection(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        string host = GetStringParam(inv, "ComputerName", 0);
        if (host.Length == 0) {
            ctx.WriteError("Test-NetConnection: Host or IPv4 address is required.");
            return new List<PsObject>();
        }
        int port = GetIntParam(inv, "Port", 0);
        if (port <= 0 && inv.PositionalArguments.Count >= 2) {
            int.TryParse(PsValueConverter.ToDisplayString(inv.PositionalArguments[1]), out port);
        }
        int timeout = Math.Clamp(GetIntParam(inv, "Timeout", 3000), 500, 15000);

        if (port > 0) {
            NetworkTcpTestResult tcp = net.TestTcpConnection(host, port, timeout);
            ctx.WriteImmediate(tcp.Message, tcp.Succeeded ? PsStreamKind.Accent : PsStreamKind.Warning);
            return new List<PsObject> {
                PsObject.Create(
                    "NetConnectionResult",
                    new[] { "Host", "RemoteAddress", "Port", "TcpSucceeded", "ElapsedMs" },
                    ("Host", tcp.Host),
                    ("RemoteAddress", tcp.ResolvedIp),
                    ("Port", (long)tcp.Port),
                    ("TcpSucceeded", tcp.Succeeded),
                    ("ElapsedMs", (long)tcp.ElapsedMs)
                )
            };
        }

        NetworkPingReply ping = net.PingOnce(host, 1, timeout);
        ctx.WriteImmediate(ping.Message, ping.Succeeded ? PsStreamKind.Accent : PsStreamKind.Warning);
        return new List<PsObject> {
            PsObject.Create(
                "NetConnectionResult",
                new[] { "Host", "RemoteAddress", "PingSucceeded", "TimeMs" },
                ("Host", ping.TargetHost),
                ("RemoteAddress", ping.ResolvedIp),
                ("PingSucceeded", ping.Succeeded),
                ("TimeMs", (long)ping.RoundTripMs)
            )
        };
    }

    private static List<PsObject> HandleInvokeWebRequest(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryGetNetwork(ctx, out INetworkService net)) {
            return new List<PsObject>();
        }
        string uri = GetStringParam(inv, "Uri", 0);
        if (uri.Length == 0) {
            ctx.WriteError("Invoke-WebRequest: -Uri <http://url> is required.");
            return new List<PsObject>();
        }
        NetworkHttpResult res = net.HttpGet(uri);
        if (!res.Succeeded) {
            ctx.WriteError($"Invoke-WebRequest: {res.ErrorMessage}");
            return new List<PsObject>();
        }

        string outFile = GetStringParam(inv, "OutFile", -1);
        if (outFile.Length > 0 && ctx.Providers.TryResolvePath(ctx.CurrentLocation, outFile, out PsResolvedPath target, out _)) {
            if (target.Provider == PsProviderKind.FileSystem && !ctx.Volumes.IsDriveReadOnly(target.DisplayPath)) {
                ctx.FileSystem.WriteAllText(target.DisplayPath, res.BodyPreview);
                ctx.WriteImmediate($"Saved {res.BodyPreview.Length} chars to '{target.DisplayPath}'.", PsStreamKind.Accent);
            }
        }

        string preview = res.BodyPreview.Length > 512 ? res.BodyPreview.Substring(0, 512) + "..." : res.BodyPreview;
        return new List<PsObject> {
            PsObject.Create(
                "WebResponse",
                new[] { "StatusCode", "StatusText", "ContentType", "Bytes", "Content" },
                ("StatusCode", (long)res.StatusCode),
                ("StatusText", res.StatusText),
                ("ContentType", res.ContentType),
                ("Bytes", (long)res.BytesReceived),
                ("Content", preview)
            )
        };
    }

    private static bool TryGetNetwork(PsCmdletContext ctx, out INetworkService net) {
        if (ctx.Network is null) {
            ctx.WriteError("Network service is unavailable.");
            net = default!;
            return false;
        }
        net = ctx.Network;
        return true;
    }

    private static bool RequireAdmin(PsCmdletContext ctx, string cmdletName) {
        UserAccount? active = ctx.SessionManager.ActiveAccount;
        if (active is not null && (active.PrivilegeLevel == PrivilegeLevel.System || active.PrivilegeLevel == PrivilegeLevel.Admin)) {
            return true;
        }
        ctx.WriteError($"{cmdletName}: Administrator privilege is required.");
        return false;
    }

    private static void PersistRegistry(PsCmdletContext ctx) {
        if (!ctx.Registry.IsVolatileFallback) {
            ctx.Registry.Save();
        }
    }

    private static string GetStringParam(PsCmdletInvocation inv, string name, int positionalIndex) {
        if (inv.TryGetNamed(name, out object? val) && val is not null) {
            return PsValueConverter.ToDisplayString(val).Trim();
        }
        if (positionalIndex >= 0 && positionalIndex < inv.PositionalArguments.Count && inv.PositionalArguments[positionalIndex] is not null) {
            return PsValueConverter.ToDisplayString(inv.PositionalArguments[positionalIndex]).Trim();
        }
        return string.Empty;
    }

    private static int GetIntParam(PsCmdletInvocation inv, string name, int fallback) {
        if (inv.TryGetNamed(name, out object? val) && val is not null && int.TryParse(PsValueConverter.ToDisplayString(val), out int parsed)) {
            return parsed;
        }
        return fallback;
    }
}
