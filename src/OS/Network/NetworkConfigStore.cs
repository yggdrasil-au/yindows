#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Network;

/// <summary>
/// Persists and restores OS networking configuration (DHCP/Static IPv4, DNS, hostname,
/// enabled flag) via OsRegistry. Pure managed (zero Cosmos dependencies).
/// </summary>
public static class NetworkConfigStore {
    private const string LogSource = "NetworkConfig";

    public static void LoadAndApply(IRegistryService registry, INetworkService network, IKernelLog? log = null) {
        if (registry is null) {
            throw new ArgumentNullException(nameof(registry));
        }
        if (network is null) {
            throw new ArgumentNullException(nameof(network));
        }

        bool enabled = registry.GetBool(OsRegistryKeys.NetworkEnabled, true);
        string modeRaw = registry.GetString(OsRegistryKeys.NetworkMode, "Dhcp");
        NetworkConfigMode mode = string.Equals(modeRaw, "Static", StringComparison.OrdinalIgnoreCase)
            ? NetworkConfigMode.Static
            : NetworkConfigMode.Dhcp;
        string ip = registry.GetString(OsRegistryKeys.NetworkIpAddress, string.Empty);
        string mask = registry.GetString(OsRegistryKeys.NetworkSubnetMask, "255.255.255.0");
        string gw = registry.GetString(OsRegistryKeys.NetworkGateway, string.Empty);
        string dnsCsv = registry.GetString(OsRegistryKeys.NetworkDnsServers, string.Empty);
        string hostName = registry.GetString(OsRegistryKeys.NetworkHostName, "yggdrasil");
        string[] dns = NetworkProtocolHelpers.ParseDnsServerList(dnsCsv);

        log?.Info(LogSource, $"Applying network config: Enabled={enabled}, Mode={mode}, Host={hostName}.");
        network.InitializeFromSavedConfig(mode, ip, mask, gw, dns, hostName, enabled);
    }

    public static void SaveDhcpMode(IRegistryService registry) {
        registry.SetString(OsRegistryKeys.NetworkMode, "Dhcp");
        registry.SetBool(OsRegistryKeys.NetworkEnabled, true);
        PersistIfWritable(registry);
    }

    public static void SaveStaticConfig(
        IRegistryService registry,
        string ipAddress,
        string subnetMask,
        string gateway,
        string[] dnsServers
    ) {
        registry.SetBool(OsRegistryKeys.NetworkEnabled, true);
        registry.SetString(OsRegistryKeys.NetworkMode, "Static");
        registry.SetString(OsRegistryKeys.NetworkIpAddress, ipAddress.Trim());
        registry.SetString(OsRegistryKeys.NetworkSubnetMask, string.IsNullOrWhiteSpace(subnetMask) ? "255.255.255.0" : subnetMask.Trim());
        registry.SetString(OsRegistryKeys.NetworkGateway, (gateway ?? string.Empty).Trim());
        if (dnsServers is { Length: > 0 }) {
            registry.SetString(OsRegistryKeys.NetworkDnsServers, string.Join(",", dnsServers));
        }
        PersistIfWritable(registry);
    }

    public static void SaveDnsServers(IRegistryService registry, string[] dnsServers) {
        registry.SetString(OsRegistryKeys.NetworkDnsServers, dnsServers is { Length: > 0 } ? string.Join(",", dnsServers) : string.Empty);
        PersistIfWritable(registry);
    }

    public static void SaveEnabled(IRegistryService registry, bool enabled) {
        registry.SetBool(OsRegistryKeys.NetworkEnabled, enabled);
        PersistIfWritable(registry);
    }

    public static void SaveHostName(IRegistryService registry, string hostName) {
        registry.SetString(OsRegistryKeys.NetworkHostName, (hostName ?? string.Empty).Trim());
        PersistIfWritable(registry);
    }

    private static void PersistIfWritable(IRegistryService registry) {
        if (!registry.IsVolatileFallback) {
            registry.Save();
        }
    }
}
