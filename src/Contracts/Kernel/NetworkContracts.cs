#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.Contracts.Kernel;

public enum NetworkConnectionState {
    Unavailable = 0,
    Disconnected = 1,
    Configuring = 2,
    Connected = 3,
}

public enum NetworkConfigMode {
    Dhcp = 0,
    Static = 1,
}

public sealed record NetworkAdapterInfo(
    int Index,
    string Name,
    string MacAddress,
    bool LinkUp,
    bool IsEnabled,
    bool IsPrimary,
    NetworkConfigMode Mode,
    string IpAddress,
    string SubnetMask,
    string DefaultGateway,
    string[] DnsServers,
    string LinkLocalIpv6
);

public sealed record NetworkStatusSummary(
    bool IsStackAvailable,
    NetworkConnectionState State,
    string PrimaryAdapterName,
    string MacAddress,
    NetworkConfigMode Mode,
    string IpAddress,
    string SubnetMask,
    string DefaultGateway,
    string[] DnsServers,
    string HostName,
    int AdapterCount,
    string LastMessage
);

public sealed record NetworkPingReply(
    bool Succeeded,
    string TargetHost,
    string ResolvedIp,
    int Sequence,
    int RoundTripMs,
    string Message
);

public sealed record NetworkDnsResult(
    bool Succeeded,
    string HostName,
    string[] Addresses,
    string DnsServer,
    string Message
);

public sealed record NetworkTcpTestResult(
    bool Succeeded,
    string Host,
    string ResolvedIp,
    int Port,
    int ElapsedMs,
    string Message
);

public sealed record NetworkHttpResult(
    bool Succeeded,
    int StatusCode,
    string StatusText,
    string Url,
    string ResolvedIp,
    string ContentType,
    string BodyPreview,
    int BytesReceived,
    string ErrorMessage
);

public interface INetworkService {
    NetworkStatusSummary GetStatus();
    IReadOnlyList<NetworkAdapterInfo> GetAdapters();
    bool SetPrimaryAdapter(int adapterIndex, out string message);
    bool SetEnabled(bool enabled, out string message);
    bool RenewDhcp(out string message);
    bool ReleaseDhcp(out string message);
    bool ConfigureStaticIpv4(string ipAddress, string subnetMask, string gateway, string? dnsServer, out string message);
    bool SetDnsServers(string[] dnsServers, out string message);
    bool SetHostName(string hostName, out string message);
    NetworkPingReply PingOnce(string targetHostOrIp, int sequence = 1, int timeoutMs = 2000);
    NetworkDnsResult ResolveHost(string hostName, string? dnsServerOverride = null, int timeoutMs = 3000);
    NetworkTcpTestResult TestTcpConnection(string hostOrIp, int port, int timeoutMs = 3000);
    NetworkHttpResult HttpGet(string url, int maxBodyBytes = 16384, int timeoutMs = 5000);
    void InitializeFromSavedConfig(
        NetworkConfigMode mode,
        string ipAddress,
        string subnetMask,
        string gateway,
        string[] dnsServers,
        string hostName,
        bool enabled
    );
}

/// <summary>
/// Pure managed IPv4, DNS list, and HTTP/1.1 URL/response parsing helpers.
/// Zero Cosmos dependencies, zero LINQ, zero reflection.
/// </summary>
public static class NetworkProtocolHelpers {
    public static bool TryParseIpv4(string? text, out byte a, out byte b, out byte c, out byte d) {
        a = 0;
        b = 0;
        c = 0;
        d = 0;
        if (string.IsNullOrWhiteSpace(text)) {
            return false;
        }

        string trimmed = text.Trim();
        string[] parts = trimmed.Split('.');
        if (parts.Length != 4) {
            return false;
        }

        if (!TryParseOctet(parts[0], out a)
            || !TryParseOctet(parts[1], out b)
            || !TryParseOctet(parts[2], out c)
            || !TryParseOctet(parts[3], out d)) {
            return false;
        }
        return true;
    }

    public static string FormatIpv4(byte a, byte b, byte c, byte d) {
        return $"{a}.{b}.{c}.{d}";
    }

    public static string[] ParseDnsServerList(string? rawCsv) {
        if (string.IsNullOrWhiteSpace(rawCsv)) {
            return Array.Empty<string>();
        }

        string[] tokens = rawCsv.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        List<string> valid = new(tokens.Length);
        for (int i = 0; i < tokens.Length; i++) {
            if (TryParseIpv4(tokens[i], out byte a, out byte b, out byte c, out byte d)) {
                string normalized = FormatIpv4(a, b, c, d);
                if (!ContainsIgnoreCase(valid, normalized)) {
                    valid.Add(normalized);
                }
            }
        }
        return valid.ToArray();
    }

    public static bool TryParseHttpUrl(
        string? url,
        out string host,
        out int port,
        out string path,
        out string error
    ) {
        host = string.Empty;
        port = 80;
        path = "/";
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(url)) {
            error = "URL cannot be empty.";
            return false;
        }

        string trimmed = url.Trim();
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
            error = "HTTPS/TLS is not implemented yet; use http://.";
            return false;
        }

        string rest = trimmed;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) {
            rest = trimmed.Substring(7);
        } else if (trimmed.IndexOf("://", StringComparison.Ordinal) >= 0) {
            error = "Only http:// URLs are supported.";
            return false;
        }

        int slashIdx = rest.IndexOf('/');
        string authority = slashIdx >= 0 ? rest.Substring(0, slashIdx) : rest;
        path = slashIdx >= 0 ? rest.Substring(slashIdx) : "/";
        if (path.Length == 0) {
            path = "/";
        }

        if (string.IsNullOrWhiteSpace(authority)) {
            error = "URL is missing a hostname.";
            return false;
        }

        int colonIdx = authority.LastIndexOf(':');
        if (colonIdx > 0 && colonIdx + 1 < authority.Length) {
            host = authority.Substring(0, colonIdx).Trim();
            if (!int.TryParse(authority.Substring(colonIdx + 1), out port) || port < 1 || port > 65535) {
                error = "URL port must be between 1 and 65535.";
                return false;
            }
        } else if (colonIdx == authority.Length - 1) {
            error = "URL port is missing after ':'.";
            return false;
        } else {
            host = authority.Trim();
            port = 80;
        }

        if (host.Length == 0 || host.IndexOf(' ') >= 0) {
            error = "URL hostname is invalid.";
            return false;
        }
        return true;
    }

    public static void ParseHttpResponse(
        byte[] rawBytes,
        int length,
        out int statusCode,
        out string statusText,
        out string contentType,
        out string bodyPreview
    ) {
        statusCode = 0;
        statusText = string.Empty;
        contentType = string.Empty;
        bodyPreview = string.Empty;

        if (rawBytes is null || length <= 0) {
            return;
        }

        int clamped = Math.Min(length, rawBytes.Length);
        string text = Encoding.UTF8.GetString(rawBytes, 0, clamped);
        int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        int bodyStart = headerEnd >= 0 ? headerEnd + 4 : text.IndexOf("\n\n", StringComparison.Ordinal);
        if (headerEnd < 0 && bodyStart >= 0) {
            headerEnd = bodyStart;
            bodyStart += 2;
        }

        string headerBlock = headerEnd >= 0 ? text.Substring(0, headerEnd) : text;
        bodyPreview = bodyStart >= 0 && bodyStart <= text.Length ? text.Substring(bodyStart) : string.Empty;

        string[] lines = headerBlock.Replace("\r\n", "\n").Split('\n');
        if (lines.Length > 0) {
            ParseStatusLine(lines[0], out statusCode, out statusText);
        }

        for (int i = 1; i < lines.Length; i++) {
            string line = lines[i];
            if (line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)) {
                contentType = line.Substring(13).Trim();
                break;
            }
        }
    }

    private static void ParseStatusLine(string statusLine, out int statusCode, out string statusText) {
        statusCode = 0;
        statusText = string.Empty;
        int firstSpace = statusLine.IndexOf(' ');
        if (firstSpace < 0 || firstSpace + 1 >= statusLine.Length) {
            return;
        }
        string rest = statusLine.Substring(firstSpace + 1).Trim();
        int secondSpace = rest.IndexOf(' ');
        string codePart = secondSpace >= 0 ? rest.Substring(0, secondSpace) : rest;
        if (int.TryParse(codePart, out int parsed)) {
            statusCode = parsed;
            statusText = secondSpace >= 0 ? rest.Substring(secondSpace + 1).Trim() : string.Empty;
        }
    }

    private static bool TryParseOctet(string text, out byte value) {
        value = 0;
        if (text.Length == 0 || text.Length > 3) {
            return false;
        }
        for (int i = 0; i < text.Length; i++) {
            char ch = text[i];
            if (ch < '0' || ch > '9') {
                return false;
            }
        }
        if (!int.TryParse(text, out int parsed) || parsed < 0 || parsed > 255) {
            return false;
        }
        value = (byte)parsed;
        return true;
    }

    private static bool ContainsIgnoreCase(List<string> list, string target) {
        for (int i = 0; i < list.Count; i++) {
            if (string.Equals(list[i], target, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }
        return false;
    }
}
