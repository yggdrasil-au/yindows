#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public enum NetworkFlyoutHitTarget {
    None,
    ToggleEnabled,
    RenewDhcp,
    PingGateway,
    OpenSettings,
}

/// <summary>
/// Interactive Windows 10-style taskbar network popup flyout anchored bottom-right
/// above the taskbar. Displays adapter status, IPv4/mask/gateway/DNS/MAC, quick actions
/// (Enable/Disable, Renew DHCP, Ping Gateway), and a link to Network Settings.
/// </summary>
public sealed class NetworkFlyoutController {
    private const uint FlyoutBackgroundArgb = 0xFF202020u;
    private const uint FlyoutBorderArgb = 0xFF3A3A3Au;
    private const uint SectionDividerArgb = 0xFF333333u;
    private const uint CardSurfaceArgb = 0xFF28282Du;
    private const uint ButtonSurfaceArgb = 0xFF2E2E35u;
    private const uint ButtonHoverArgb = 0xFF3D3D46u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint ConnectedGreenArgb = 0xFF6CCB5Fu;
    private const uint ConfiguringAmberArgb = 0xFFF2C94Cu;
    private const uint DisconnectedRedArgb = 0xFFFF6B6Bu;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFC8C8CEu;
    private const uint TextDimmedArgb = 0xFF8A8A92u;
    private const uint LinkBlueArgb = 0xFF4CC2FFu;

    private NetworkFlyoutHitTarget _hoveredTarget = NetworkFlyoutHitTarget.None;
    private string _statusMessage = string.Empty;
    private uint _statusColor = TextSecondaryArgb;

    public bool IsOpen { get; private set; }

    public UiRect GetBounds(DesktopLayout desktopLayout) {
        return NetworkFlyoutLayout.Create(desktopLayout).FlyoutRect;
    }

    public void Open(DesktopLayout desktopLayout, ICompositor? compositor) {
        IsOpen = true;
        _hoveredTarget = NetworkFlyoutHitTarget.None;
        _statusMessage = string.Empty;
        InvalidateFlyoutAndIcon(desktopLayout, compositor);
    }

    public void Close(DesktopLayout desktopLayout, ICompositor? compositor) {
        if (!IsOpen) {
            return;
        }
        IsOpen = false;
        _hoveredTarget = NetworkFlyoutHitTarget.None;
        InvalidateFlyoutAndIcon(desktopLayout, compositor);
    }

    public void Toggle(DesktopLayout desktopLayout, ICompositor? compositor) {
        if (IsOpen) {
            Close(desktopLayout, compositor);
        } else {
            Open(desktopLayout, compositor);
        }
    }

    public bool Update(
        UiInputSnapshot input,
        DesktopLayout desktopLayout,
        INetworkService? network,
        IRegistryService? registry,
        Action? onOpenSettings,
        ICompositor? compositor
    ) {
        if (!IsOpen) {
            return false;
        }

        NetworkFlyoutLayout layout = NetworkFlyoutLayout.Create(desktopLayout);
        NetworkFlyoutHitTarget nextHover = HitTest(input.MouseX, input.MouseY, layout);
        if (nextHover != _hoveredTarget) {
            _hoveredTarget = nextHover;
            compositor?.Invalidate(layout.FlyoutRect);
        }

        for (int i = 0; i < input.Keys.Count; i++) {
            if (input.Keys[i].Key == ConsoleKey.Escape) {
                Close(desktopLayout, compositor);
                return true;
            }
        }

        if (input.LeftJustPressed) {
            if (!layout.FlyoutRect.Contains(input.MouseX, input.MouseY)) {
                if (!desktopLayout.TrayNetworkRect.Contains(input.MouseX, input.MouseY)
                    && !desktopLayout.TrayClockRect.Contains(input.MouseX, input.MouseY)
                    && !desktopLayout.StartButtonRect.Contains(input.MouseX, input.MouseY)) {
                    Close(desktopLayout, compositor);
                }
                return true;
            }

            ExecuteTarget(nextHover, desktopLayout, network, registry, onOpenSettings, compositor);
        }

        return true;
    }

    public void Render(ICompositor compositor, DesktopLayout desktopLayout, INetworkService? network) {
        if (!IsOpen) {
            return;
        }

        NetworkFlyoutLayout layout = NetworkFlyoutLayout.Create(desktopLayout);
        compositor.FillRect(layout.FlyoutRect, FlyoutBackgroundArgb);
        compositor.DrawRectOutline(layout.FlyoutRect, FlyoutBorderArgb, 1);

        NetworkStatusSummary status = network?.GetStatus() ?? new NetworkStatusSummary(
            IsStackAvailable: false,
            State: NetworkConnectionState.Unavailable,
            PrimaryAdapterName: "None",
            MacAddress: "00:00:00:00:00:00",
            Mode: NetworkConfigMode.Dhcp,
            IpAddress: "0.0.0.0",
            SubnetMask: "0.0.0.0",
            DefaultGateway: "0.0.0.0",
            DnsServers: Array.Empty<string>(),
            HostName: "yggdrasil",
            AdapterCount: 0,
            LastMessage: "Network service unavailable."
        );

        RenderHeader(compositor, layout, status);
        DrawDivider(compositor, layout.FlyoutRect, layout.HeaderRect.Bottom);
        RenderDetails(compositor, layout, status);

        bool canToggle = network is not null && status.IsStackAvailable;
        bool isDisabled = status.State == NetworkConnectionState.Disconnected && status.IpAddress == "0.0.0.0";
        DrawButton(compositor, layout.ToggleButtonRect, isDisabled ? "Enable" : "Disable", layout.SmallFontSize, _hoveredTarget == NetworkFlyoutHitTarget.ToggleEnabled, canToggle);
        DrawButton(compositor, layout.RenewDhcpButtonRect, "Renew", layout.SmallFontSize, _hoveredTarget == NetworkFlyoutHitTarget.RenewDhcp, canToggle);
        DrawButton(compositor, layout.PingGatewayButtonRect, "Ping GW", layout.SmallFontSize, _hoveredTarget == NetworkFlyoutHitTarget.PingGateway, canToggle && status.DefaultGateway != "0.0.0.0");

        string banner = _statusMessage.Length > 0 ? _statusMessage : status.LastMessage;
        uint bannerColor = _statusMessage.Length > 0 ? _statusColor : TextDimmedArgb;
        compositor.DrawText(ClipText(compositor, banner, layout.SmallFontSize, layout.StatusBannerRect.Width), layout.StatusBannerRect.X, layout.StatusBannerRect.Y + 4, layout.SmallFontSize, bannerColor);

        DrawDivider(compositor, layout.FlyoutRect, layout.FooterRect.Y);
        if (_hoveredTarget == NetworkFlyoutHitTarget.OpenSettings) {
            compositor.FillRect(layout.OpenSettingsButtonRect, ButtonHoverArgb);
        }
        int linkH = compositor.MeasureTextHeight(layout.BodyFontSize);
        int linkY = layout.OpenSettingsButtonRect.Y + Math.Max(0, (layout.OpenSettingsButtonRect.Height - linkH) / 2);
        compositor.DrawText("Network & Internet settings", layout.OpenSettingsButtonRect.X + 4, linkY, layout.BodyFontSize, LinkBlueArgb);
    }

    public static void RenderTaskbarNetworkIcon(ICompositor compositor, UiRect rect, NetworkConnectionState state) {
        int size = Math.Clamp(Math.Min(rect.Width, rect.Height) - UiScaling.Scale(22, 100), 14, 20);
        int x = rect.X + (rect.Width - size) / 2;
        int y = rect.Y + (rect.Height - size) / 2;

        if (state == NetworkConnectionState.Connected || state == NetworkConnectionState.Configuring) {
            uint accent = state == NetworkConnectionState.Connected ? TextPrimaryArgb : ConfiguringAmberArgb;
            UiRect monitor = new(x + 1, y + 1, size - 2, Math.Max(8, size * 2 / 3));
            compositor.DrawRectOutline(monitor, accent, 1);
            int standW = Math.Max(4, size / 3);
            compositor.FillRect(new UiRect(x + (size - standW) / 2, monitor.Bottom, standW, 2), accent);
            compositor.FillRect(new UiRect(x + 2, monitor.Bottom + 2, Math.Max(6, size - 4), 1), accent);
            // Status dot bottom-right
            uint dot = state == NetworkConnectionState.Connected ? ConnectedGreenArgb : ConfiguringAmberArgb;
            compositor.FillRect(new UiRect(monitor.Right - 4, monitor.Bottom - 4, 3, 3), dot);
            return;
        }

        // Disconnected / Unavailable: outline globe + red x badge.
        int r = Math.Max(6, size / 2 - 1);
        int cx = x + size / 2;
        int cy = y + size / 2;
        UiRect box = new(cx - r, cy - r, r * 2, r * 2);
        compositor.DrawRectOutline(box, TextDimmedArgb, 1);
        compositor.FillRect(new UiRect(box.X + 1, cy, box.Width - 2, 1), TextDimmedArgb);
        compositor.FillRect(new UiRect(cx, box.Y + 1, 1, box.Height - 2), TextDimmedArgb);
        compositor.FillRect(new UiRect(box.Right - 5, box.Bottom - 5, 5, 5), DisconnectedRedArgb);
    }

    private void ExecuteTarget(
        NetworkFlyoutHitTarget target,
        DesktopLayout desktopLayout,
        INetworkService? network,
        IRegistryService? registry,
        Action? onOpenSettings,
        ICompositor? compositor
    ) {
        if (target == NetworkFlyoutHitTarget.OpenSettings) {
            Close(desktopLayout, compositor);
            onOpenSettings?.Invoke();
            return;
        }
        if (network is null) {
            return;
        }

        switch (target) {
            case NetworkFlyoutHitTarget.ToggleEnabled: {
                NetworkStatusSummary s = network.GetStatus();
                bool nextEnable = s.State == NetworkConnectionState.Disconnected && s.IpAddress == "0.0.0.0";
                bool ok = network.SetEnabled(nextEnable, out string msg);
                registry?.SetBool(@"HKLM\System\Network\Enabled", nextEnable);
                if (registry is not null && !registry.IsVolatileFallback) {
                    registry.Save();
                }
                SetStatus(msg, ok ? ConnectedGreenArgb : ConfiguringAmberArgb);
                break;
            }
            case NetworkFlyoutHitTarget.RenewDhcp: {
                bool ok = network.RenewDhcp(out string msg);
                if (ok && registry is not null) {
                    registry.SetBool(@"HKLM\System\Network\Enabled", true);
                    registry.SetString(@"HKLM\System\Network\Mode", "Dhcp");
                    if (!registry.IsVolatileFallback) {
                        registry.Save();
                    }
                }
                SetStatus(msg, ok ? ConnectedGreenArgb : DisconnectedRedArgb);
                break;
            }
            case NetworkFlyoutHitTarget.PingGateway: {
                string gw = network.GetStatus().DefaultGateway;
                NetworkPingReply reply = network.PingOnce(gw, sequence: 1, timeoutMs: 1500);
                SetStatus(reply.Message, reply.Succeeded ? ConnectedGreenArgb : DisconnectedRedArgb);
                break;
            }
        }
        InvalidateFlyoutAndIcon(desktopLayout, compositor);
    }

    private void SetStatus(string msg, uint color) {
        _statusMessage = msg;
        _statusColor = color;
    }

    private static NetworkFlyoutHitTarget HitTest(int x, int y, NetworkFlyoutLayout layout) {
        if (layout.ToggleButtonRect.Contains(x, y)) {
            return NetworkFlyoutHitTarget.ToggleEnabled;
        }
        if (layout.RenewDhcpButtonRect.Contains(x, y)) {
            return NetworkFlyoutHitTarget.RenewDhcp;
        }
        if (layout.PingGatewayButtonRect.Contains(x, y)) {
            return NetworkFlyoutHitTarget.PingGateway;
        }
        if (layout.OpenSettingsButtonRect.Contains(x, y)) {
            return NetworkFlyoutHitTarget.OpenSettings;
        }
        return NetworkFlyoutHitTarget.None;
    }

    private static void RenderHeader(ICompositor compositor, NetworkFlyoutLayout layout, NetworkStatusSummary status) {
        int pad = UiScaling.Scale(16, layout.ScalePercent);
        string stateLabel = status.State switch {
            NetworkConnectionState.Connected => "Connected",
            NetworkConnectionState.Configuring => "Configuring...",
            NetworkConnectionState.Disconnected => "Disconnected",
            _ => "No Adapter",
        };
        uint stateColor = status.State switch {
            NetworkConnectionState.Connected => ConnectedGreenArgb,
            NetworkConnectionState.Configuring => ConfiguringAmberArgb,
            _ => DisconnectedRedArgb,
        };
        compositor.DrawText(status.PrimaryAdapterName, layout.HeaderRect.X + pad, layout.HeaderRect.Y + UiScaling.Scale(10, layout.ScalePercent), layout.TitleFontSize, TextPrimaryArgb);
        compositor.DrawText(stateLabel, layout.HeaderRect.X + pad, layout.HeaderRect.Y + UiScaling.Scale(32, layout.ScalePercent), layout.BodyFontSize, stateColor);
    }

    private static void RenderDetails(ICompositor compositor, NetworkFlyoutLayout layout, NetworkStatusSummary status) {
        compositor.FillRect(layout.DetailsCardRect, CardSurfaceArgb);
        compositor.DrawRectOutline(layout.DetailsCardRect, SectionDividerArgb, 1);

        int pad = UiScaling.Scale(10, layout.ScalePercent);
        int maxW = Math.Max(40, layout.DetailsCardRect.Width - pad * 2);
        int lineH = compositor.MeasureTextHeight(layout.SmallFontSize) + UiScaling.Scale(5, layout.ScalePercent);
        int y = layout.DetailsCardRect.Y + pad;

        string dns = status.DnsServers.Length > 0 ? string.Join(", ", status.DnsServers) : "(none)";
        string[] lines = {
            $"IPv4:    {status.IpAddress}",
            $"Mask:    {status.SubnetMask}",
            $"Gateway: {status.DefaultGateway}",
            $"DNS:     {dns}",
            $"MAC:     {status.MacAddress}",
            $"Mode:    {status.Mode}  |  Host: {status.HostName}",
        };
        for (int i = 0; i < lines.Length && y + lineH <= layout.DetailsCardRect.Bottom - 2; i++) {
            compositor.DrawText(ClipText(compositor, lines[i], layout.SmallFontSize, maxW), layout.DetailsCardRect.X + pad, y, layout.SmallFontSize, i == 0 ? TextPrimaryArgb : TextSecondaryArgb);
            y += lineH;
        }
    }

    private static void DrawButton(ICompositor compositor, UiRect rect, string text, int fontSize, bool hovered, bool enabled) {
        uint fill = !enabled ? 0xFF242428u : hovered ? ButtonHoverArgb : ButtonSurfaceArgb;
        uint border = !enabled ? SectionDividerArgb : hovered ? AccentArgb : FlyoutBorderArgb;
        uint fg = enabled ? TextPrimaryArgb : TextDimmedArgb;
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, border, 1);
        int tw = compositor.MeasureTextWidth(text, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(text, rect.X + Math.Max(2, (rect.Width - tw) / 2), rect.Y + Math.Max(1, (rect.Height - th) / 2), fontSize, fg);
    }

    private static void DrawDivider(ICompositor compositor, UiRect rect, int y) {
        compositor.FillRect(new UiRect(rect.X + 1, y, Math.Max(0, rect.Width - 2), 1), SectionDividerArgb);
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (string.IsNullOrEmpty(text) || compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    private static void InvalidateFlyoutAndIcon(DesktopLayout desktopLayout, ICompositor? compositor) {
        if (compositor is null) {
            return;
        }
        compositor.Invalidate(NetworkFlyoutLayout.Create(desktopLayout).FlyoutRect);
        compositor.Invalidate(desktopLayout.TrayNetworkRect);
    }
}
