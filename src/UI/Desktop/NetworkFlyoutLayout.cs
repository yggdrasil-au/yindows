#nullable enable
using System;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public sealed class NetworkFlyoutLayout {
    private NetworkFlyoutLayout(
        int scalePercent,
        UiRect flyoutRect,
        UiRect headerRect,
        UiRect detailsCardRect,
        UiRect toggleButtonRect,
        UiRect renewDhcpButtonRect,
        UiRect pingGatewayButtonRect,
        UiRect statusBannerRect,
        UiRect footerRect,
        UiRect openSettingsButtonRect,
        int titleFontSize,
        int bodyFontSize,
        int smallFontSize
    ) {
        ScalePercent = scalePercent;
        FlyoutRect = flyoutRect;
        HeaderRect = headerRect;
        DetailsCardRect = detailsCardRect;
        ToggleButtonRect = toggleButtonRect;
        RenewDhcpButtonRect = renewDhcpButtonRect;
        PingGatewayButtonRect = pingGatewayButtonRect;
        StatusBannerRect = statusBannerRect;
        FooterRect = footerRect;
        OpenSettingsButtonRect = openSettingsButtonRect;
        TitleFontSize = titleFontSize;
        BodyFontSize = bodyFontSize;
        SmallFontSize = smallFontSize;
    }

    public int ScalePercent { get; }
    public UiRect FlyoutRect { get; }
    public UiRect HeaderRect { get; }
    public UiRect DetailsCardRect { get; }
    public UiRect ToggleButtonRect { get; }
    public UiRect RenewDhcpButtonRect { get; }
    public UiRect PingGatewayButtonRect { get; }
    public UiRect StatusBannerRect { get; }
    public UiRect FooterRect { get; }
    public UiRect OpenSettingsButtonRect { get; }
    public int TitleFontSize { get; }
    public int BodyFontSize { get; }
    public int SmallFontSize { get; }

    public static NetworkFlyoutLayout Create(DesktopLayout desktopLayout) {
        int scale = desktopLayout.ScalePercent;
        int maxW = Math.Max(220, desktopLayout.ScreenBounds.Width);
        int maxH = Math.Max(220, desktopLayout.TaskbarRect.Y);
        int width = Math.Min(UiScaling.Scale(344, scale), maxW);
        int height = Math.Min(UiScaling.Scale(360, scale), maxH);
        int x = Math.Max(0, desktopLayout.ScreenBounds.Width - width);
        int y = Math.Max(0, desktopLayout.TaskbarRect.Y - height);
        UiRect flyoutRect = new(x, y, width, height);

        int pad = UiScaling.Scale(16, scale);
        int innerW = Math.Max(120, width - pad * 2);

        int headerH = UiScaling.Scale(58, scale);
        int footerH = UiScaling.Scale(44, scale);
        UiRect headerRect = new(x, y, width, headerH);
        UiRect footerRect = new(x, flyoutRect.Bottom - footerH, width, footerH);

        int btnH = UiScaling.Scale(28, scale);
        int bannerH = UiScaling.Scale(26, scale);
        int gap = UiScaling.Scale(8, scale);

        UiRect statusBannerRect = new(x + pad, footerRect.Y - gap - bannerH, innerW, bannerH);
        int btnY = statusBannerRect.Y - gap - btnH;
        int btnGap = UiScaling.Scale(6, scale);
        int btnW = Math.Max(48, (innerW - btnGap * 2) / 3);
        UiRect toggleButtonRect = new(x + pad, btnY, btnW, btnH);
        UiRect renewDhcpButtonRect = new(toggleButtonRect.Right + btnGap, btnY, btnW, btnH);
        UiRect pingGatewayButtonRect = new(renewDhcpButtonRect.Right + btnGap, btnY, Math.Max(48, x + pad + innerW - (renewDhcpButtonRect.Right + btnGap)), btnH);

        int detailsTop = headerRect.Bottom + gap;
        int detailsH = Math.Max(72, btnY - gap - detailsTop);
        UiRect detailsCardRect = new(x + pad, detailsTop, innerW, detailsH);

        UiRect openSettingsButtonRect = new(x + pad, footerRect.Y + Math.Max(4, (footerH - btnH) / 2), innerW, Math.Min(btnH, footerH - 8));

        return new NetworkFlyoutLayout(
            scale,
            flyoutRect,
            headerRect,
            detailsCardRect,
            toggleButtonRect,
            renewDhcpButtonRect,
            pingGatewayButtonRect,
            statusBannerRect,
            footerRect,
            openSettingsButtonRect,
            UiScaling.ScaleFont(16, scale),
            UiScaling.ScaleFont(12, scale),
            UiScaling.ScaleFont(11, scale)
        );
    }
}
