#nullable enable
using System;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

public static class UiScaling {
    public const int BaselineWidth = 1280;
    public const int BaselineHeight = 720;
    public const int MinScalePercent = 75;
    public const int MaxScalePercent = 250;
    public const int MinCrispFontPx = 11;

    public static readonly int[] ScalePresets = { 100, 125, 150, 175, 200 };

    public static int ComputeAutoScalePercent(
        int screenWidth,
        int screenHeight,
        int? physicalWidthCm = null,
        int? physicalHeightCm = null
    ) {
        int safeWidth = Math.Max(320, screenWidth);
        int safeHeight = Math.Max(240, screenHeight);

        if (physicalWidthCm is > 0 && physicalHeightCm is > 0) {
            double ppiX = (safeWidth * 2.54) / physicalWidthCm.Value;
            double ppiY = (safeHeight * 2.54) / physicalHeightCm.Value;
            double ppi = (ppiX + ppiY) * 0.5;
            if (ppi < 108.0) {
                return 100;
            }
            if (ppi < 132.0) {
                return 125;
            }
            if (ppi < 168.0) {
                return 150;
            }
            if (ppi < 210.0) {
                return 175;
            }
            return 200;
        }

        if (safeWidth <= 1920 && safeHeight <= 1200) {
            return 100;
        }
        if (safeWidth <= 2560 && safeHeight <= 1600) {
            return 125;
        }
        if (safeWidth <= 3200 && safeHeight <= 2000) {
            return 150;
        }
        return 175;
    }

    public static int ComputeScalePercent(int screenWidth, int screenHeight) {
        return ComputeAutoScalePercent(screenWidth, screenHeight);
    }

    public static int ResolveScalePercent(
        int screenWidth,
        int screenHeight,
        int? customScalePercent,
        int? physicalWidthCm = null,
        int? physicalHeightCm = null
    ) {
        if (customScalePercent is > 0) {
            return Math.Clamp(customScalePercent.Value, MinScalePercent, MaxScalePercent);
        }
        return ComputeAutoScalePercent(screenWidth, screenHeight, physicalWidthCm, physicalHeightCm);
    }

    public static int Scale(int basePx, int scalePercent) {
        return Math.Max(1, (basePx * scalePercent + 50) / 100);
    }

    public static int ScaleFont(int basePx, int scalePercent) {
        return Math.Max(MinCrispFontPx, Scale(basePx, scalePercent));
    }
}

public readonly record struct LockScreenLayout(
    int ScalePercent,
    UiRect ScreenBounds,
    UiRect ClockRect,
    UiRect DateRect,
    UiRect HintRect,
    UiRect ClockAreaRect,
    int ClockFontSize,
    int DateFontSize,
    int HintFontSize
) {
    /* :: :: Factory :: START :: */

    public static LockScreenLayout Create(int screenWidth, int screenHeight, int? scalePercentOverride = null) {
        int safeWidth = Math.Max(320, screenWidth);
        int safeHeight = Math.Max(240, screenHeight);
        int scale = scalePercentOverride is > 0
            ? Math.Clamp(scalePercentOverride.Value, UiScaling.MinScalePercent, UiScaling.MaxScalePercent)
            : UiScaling.ComputeScalePercent(safeWidth, safeHeight);

        int horizontalMargin = Math.Min(UiScaling.Scale(56, scale), safeWidth / 12);
        int bottomMargin = UiScaling.Scale(48, scale);
        int elementGap = UiScaling.Scale(10, scale);

        int clockFontSize = UiScaling.ScaleFont(76, scale);
        int dateFontSize = UiScaling.ScaleFont(26, scale);
        int hintFontSize = UiScaling.ScaleFont(15, scale);

        int clockHeight = UiScaling.Scale(104, scale);
        int dateHeight = UiScaling.Scale(44, scale);
        int hintHeight = UiScaling.Scale(26, scale);
        int contentWidth = Math.Max(200, safeWidth - horizontalMargin * 2);

        int hintY = Math.Max(16, safeHeight - bottomMargin - hintHeight);
        int dateY = Math.Max(16, hintY - elementGap - dateHeight);
        int clockY = Math.Max(16, dateY - elementGap - clockHeight);

        UiRect screenBounds = new(0, 0, safeWidth, safeHeight);
        UiRect clockRect = new(horizontalMargin, clockY, Math.Min(UiScaling.Scale(640, scale), contentWidth), clockHeight);
        UiRect dateRect = new(horizontalMargin, dateY, Math.Min(UiScaling.Scale(760, scale), contentWidth), dateHeight);
        UiRect hintRect = new(horizontalMargin, hintY, Math.Min(UiScaling.Scale(560, scale), contentWidth), hintHeight);
        UiRect clockAreaRect = new(
            horizontalMargin,
            clockY,
            Math.Max(clockRect.Width, dateRect.Width),
            dateRect.Bottom - clockY
        );

        return new LockScreenLayout(
            scale,
            screenBounds,
            clockRect,
            dateRect,
            hintRect,
            clockAreaRect,
            clockFontSize,
            dateFontSize,
            hintFontSize
        );
    }

    /* :: :: Factory :: END :: */
}

public enum LoginHitTarget {
    None,
    AccountItem,
    PasswordBox,
    SubmitPassword,
    SignInButton,
    ReturnToPreOs,
    Shutdown,
}

public sealed class LoginScreenLayout {
    /* :: :: Constants :: START :: */

    public const int MaxVisibleAccounts = 5;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    private LoginScreenLayout(
        int scalePercent,
        UiRect screenBounds,
        UiRect accountListRect,
        UiRect[] accountItemRects,
        UiRect centerCardRect,
        int avatarCenterX,
        int avatarCenterY,
        int avatarRadius,
        UiRect avatarBoundsRect,
        UiRect usernameRect,
        UiRect passwordBoxRect,
        UiRect passwordInputRect,
        UiRect passwordSubmitRect,
        UiRect signInButtonRect,
        UiRect capsLockWarningRect,
        UiRect errorTextRect,
        UiRect returnToPreOsButtonRect,
        UiRect shutdownButtonRect,
        int avatarTextFontSize,
        int usernameFontSize,
        int controlFontSize,
        int smallFontSize,
        int accountBadgeRadius
    ) {
        ScalePercent = scalePercent;
        ScreenBounds = screenBounds;
        AccountListRect = accountListRect;
        AccountItemRects = accountItemRects;
        CenterCardRect = centerCardRect;
        AvatarCenterX = avatarCenterX;
        AvatarCenterY = avatarCenterY;
        AvatarRadius = avatarRadius;
        AvatarBoundsRect = avatarBoundsRect;
        UsernameRect = usernameRect;
        PasswordBoxRect = passwordBoxRect;
        PasswordInputRect = passwordInputRect;
        PasswordSubmitRect = passwordSubmitRect;
        SignInButtonRect = signInButtonRect;
        CapsLockWarningRect = capsLockWarningRect;
        ErrorTextRect = errorTextRect;
        ReturnToPreOsButtonRect = returnToPreOsButtonRect;
        ShutdownButtonRect = shutdownButtonRect;
        AvatarTextFontSize = avatarTextFontSize;
        UsernameFontSize = usernameFontSize;
        ControlFontSize = controlFontSize;
        SmallFontSize = smallFontSize;
        AccountBadgeRadius = accountBadgeRadius;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public int ScalePercent { get; }
    public UiRect ScreenBounds { get; }
    public UiRect AccountListRect { get; }
    public UiRect[] AccountItemRects { get; }
    public UiRect CenterCardRect { get; }
    public int AvatarCenterX { get; }
    public int AvatarCenterY { get; }
    public int AvatarRadius { get; }
    public UiRect AvatarBoundsRect { get; }
    public UiRect UsernameRect { get; }
    public UiRect PasswordBoxRect { get; }
    public UiRect PasswordInputRect { get; }
    public UiRect PasswordSubmitRect { get; }
    public UiRect SignInButtonRect { get; }
    public UiRect CapsLockWarningRect { get; }
    public UiRect ErrorTextRect { get; }
    public UiRect ReturnToPreOsButtonRect { get; }
    public UiRect ShutdownButtonRect { get; }
    public int AvatarTextFontSize { get; }
    public int UsernameFontSize { get; }
    public int ControlFontSize { get; }
    public int SmallFontSize { get; }
    public int AccountBadgeRadius { get; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Factory & Hit Testing :: START :: */

    public static LoginScreenLayout Create(int screenWidth, int screenHeight, int accountCount, int? scalePercentOverride = null) {
        int safeWidth = Math.Max(640, screenWidth);
        int safeHeight = Math.Max(480, screenHeight);
        int scale = scalePercentOverride is > 0
            ? Math.Clamp(scalePercentOverride.Value, UiScaling.MinScalePercent, UiScaling.MaxScalePercent)
            : UiScaling.ComputeScalePercent(safeWidth, safeHeight);
        int visibleCount = Math.Clamp(accountCount, 1, MaxVisibleAccounts);

        int edgeMargin = UiScaling.Scale(36, scale);
        int accountItemWidth = UiScaling.Scale(228, scale);
        int accountItemHeight = UiScaling.Scale(46, scale);
        int accountItemGap = UiScaling.Scale(8, scale);
        int accountBadgeRadius = UiScaling.Scale(16, scale);

        int listTotalHeight = visibleCount * accountItemHeight + (visibleCount - 1) * accountItemGap;
        int listX = edgeMargin;
        int listY = Math.Max(edgeMargin, safeHeight - edgeMargin - listTotalHeight);
        UiRect accountListRect = new(listX, listY, accountItemWidth, listTotalHeight);
        UiRect[] itemRects = new UiRect[visibleCount];
        for (int index = 0; index < visibleCount; index++) {
            itemRects[index] = new UiRect(
                listX,
                listY + index * (accountItemHeight + accountItemGap),
                accountItemWidth,
                accountItemHeight
            );
        }

        int avatarRadius = UiScaling.Scale(56, scale);
        int passwordBoxWidth = UiScaling.Scale(264, scale);
        int passwordBoxHeight = UiScaling.Scale(36, scale);
        int passwordSubmitWidth = UiScaling.Scale(38, scale);
        int signInButtonWidth = UiScaling.Scale(144, scale);
        int signInButtonHeight = UiScaling.Scale(38, scale);
        int actionButtonHeight = UiScaling.Scale(38, scale);
        int returnButtonWidth = UiScaling.Scale(176, scale);
        int shutdownButtonWidth = UiScaling.Scale(124, scale);
        int actionButtonGap = UiScaling.Scale(12, scale);

        int centerX = safeWidth / 2;
        int centerY = safeHeight / 2;
        int avatarCenterX = centerX;
        int avatarCenterY = Math.Max(avatarRadius + UiScaling.Scale(28, scale), centerY - UiScaling.Scale(84, scale));
        UiRect avatarBoundsRect = new(
            avatarCenterX - avatarRadius,
            avatarCenterY - avatarRadius,
            avatarRadius * 2,
            avatarRadius * 2
        );

        int usernameWidth = UiScaling.Scale(420, scale);
        int usernameHeight = UiScaling.Scale(38, scale);
        int verticalGap = UiScaling.Scale(16, scale);
        UiRect usernameRect = new(centerX - usernameWidth / 2, avatarBoundsRect.Bottom + verticalGap, usernameWidth, usernameHeight);
        int inputY = usernameRect.Bottom + verticalGap;

        UiRect passwordBoxRect = new(
            centerX - passwordBoxWidth / 2,
            inputY,
            passwordBoxWidth,
            passwordBoxHeight
        );
        UiRect passwordInputRect = new(
            passwordBoxRect.X,
            passwordBoxRect.Y,
            passwordBoxWidth - passwordSubmitWidth,
            passwordBoxHeight
        );
        UiRect passwordSubmitRect = new(
            passwordBoxRect.Right - passwordSubmitWidth,
            passwordBoxRect.Y,
            passwordSubmitWidth,
            passwordBoxHeight
        );

        UiRect signInButtonRect = new(
            centerX - signInButtonWidth / 2,
            inputY,
            signInButtonWidth,
            signInButtonHeight
        );

        int capsWidth = UiScaling.Scale(360, scale);
        int capsHeight = UiScaling.Scale(24, scale);
        int errWidth = UiScaling.Scale(480, scale);
        int errHeight = UiScaling.Scale(28, scale);
        int controlsBottom = Math.Max(passwordBoxRect.Bottom, signInButtonRect.Bottom);
        UiRect capsLockWarningRect = new(centerX - capsWidth / 2, controlsBottom + UiScaling.Scale(10, scale), capsWidth, capsHeight);
        UiRect errorTextRect = new(centerX - errWidth / 2, capsLockWarningRect.Bottom + UiScaling.Scale(6, scale), errWidth, errHeight);

        int cardWidth = UiScaling.Scale(520, scale);
        int cardPad = UiScaling.Scale(16, scale);
        int cardLeft = centerX - cardWidth / 2;
        int cardTop = avatarBoundsRect.Y - cardPad;
        int cardHeight = errorTextRect.Bottom - cardTop + cardPad;
        UiRect centerCardRect = new(cardLeft, cardTop, cardWidth, cardHeight);

        int shutdownX = safeWidth - edgeMargin - shutdownButtonWidth;
        int actionY = safeHeight - edgeMargin - actionButtonHeight;
        int returnX = shutdownX - actionButtonGap - returnButtonWidth;
        UiRect returnToPreOsButtonRect = new(returnX, actionY, returnButtonWidth, actionButtonHeight);
        UiRect shutdownButtonRect = new(shutdownX, actionY, shutdownButtonWidth, actionButtonHeight);

        return new LoginScreenLayout(
            scale,
            new UiRect(0, 0, safeWidth, safeHeight),
            accountListRect,
            itemRects,
            centerCardRect,
            avatarCenterX,
            avatarCenterY,
            avatarRadius,
            avatarBoundsRect,
            usernameRect,
            passwordBoxRect,
            passwordInputRect,
            passwordSubmitRect,
            signInButtonRect,
            capsLockWarningRect,
            errorTextRect,
            returnToPreOsButtonRect,
            shutdownButtonRect,
            UiScaling.ScaleFont(38, scale),
            UiScaling.ScaleFont(24, scale),
            UiScaling.ScaleFont(15, scale),
            UiScaling.ScaleFont(14, scale),
            accountBadgeRadius
        );
    }

    public LoginHitTarget HitTest(int x, int y, bool hasPassword, out int accountIndex) {
        accountIndex = -1;

        for (int index = 0; index < AccountItemRects.Length; index++) {
            if (AccountItemRects[index].Contains(x, y)) {
                accountIndex = index;
                return LoginHitTarget.AccountItem;
            }
        }

        if (hasPassword) {
            if (PasswordSubmitRect.Contains(x, y)) {
                return LoginHitTarget.SubmitPassword;
            }
            if (PasswordInputRect.Contains(x, y)) {
                return LoginHitTarget.PasswordBox;
            }
        } else {
            if (SignInButtonRect.Contains(x, y)) {
                return LoginHitTarget.SignInButton;
            }
        }

        if (ReturnToPreOsButtonRect.Contains(x, y)) {
            return LoginHitTarget.ReturnToPreOs;
        }
        if (ShutdownButtonRect.Contains(x, y)) {
            return LoginHitTarget.Shutdown;
        }

        return LoginHitTarget.None;
    }

    /* :: :: Factory & Hit Testing :: END :: */
}

public enum DesktopHitTarget {
    None,
    StartButton,
    TrayNetwork,
    TrayClock,
    LockAction,
    SignOutAction,
    BootMenuAction,
    ReturnToPreOsAction,
    RestartAction,
    ShutdownAction,
    StartMenuBody,
    OutsideStartMenu,
}

public sealed class DesktopLayout {
    /* :: :: Constructor :: START :: */

    private DesktopLayout(
        int scalePercent,
        int taskbarHeight,
        int startButtonWidth,
        int startLogoSize,
        int trayTimeFontSize,
        int trayDateFontSize,
        int railFontSize,
        int headerFontSize,
        int trayRightMargin,
        int userBadgeRadius,
        int quickActionButtonSize,
        UiRect screenBounds,
        UiRect taskbarRect,
        UiRect startButtonRect,
        UiRect trayClockRect,
        UiRect startMenuRect,
        UiRect startHeaderRect,
        UiRect startFooterRect,
        UiRect startRailRect,
        UiRect userBadgeRect,
        UiRect lockButtonRect,
        UiRect signOutButtonRect,
        UiRect bootMenuButtonRect,
        UiRect returnToPreOsButtonRect,
        UiRect restartButtonRect,
        UiRect shutdownButtonRect,
        UiRect appsPlaceholderRect
    ) {
        ScalePercent = scalePercent;
        TaskbarHeight = taskbarHeight;
        StartButtonWidth = startButtonWidth;
        StartLogoSize = startLogoSize;
        TrayTimeFontSize = trayTimeFontSize;
        TrayDateFontSize = trayDateFontSize;
        RailFontSize = railFontSize;
        HeaderFontSize = headerFontSize;
        TrayRightMargin = trayRightMargin;
        UserBadgeRadius = userBadgeRadius;
        QuickActionButtonSize = quickActionButtonSize;
        ScreenBounds = screenBounds;
        TaskbarRect = taskbarRect;
        StartButtonRect = startButtonRect;
        TrayClockRect = trayClockRect;
        StartMenuRect = startMenuRect;
        StartHeaderRect = startHeaderRect;
        StartFooterRect = startFooterRect;
        StartRailRect = startRailRect;
        UserBadgeRect = userBadgeRect;
        LockButtonRect = lockButtonRect;
        SignOutButtonRect = signOutButtonRect;
        BootMenuButtonRect = bootMenuButtonRect;
        ReturnToPreOsButtonRect = returnToPreOsButtonRect;
        RestartButtonRect = restartButtonRect;
        ShutdownButtonRect = shutdownButtonRect;
        AppsPlaceholderRect = appsPlaceholderRect;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public int ScalePercent { get; }
    public int TaskbarHeight { get; }
    public int StartButtonWidth { get; }
    public int StartLogoSize { get; }
    public int TrayTimeFontSize { get; }
    public int TrayDateFontSize { get; }
    public int RailFontSize { get; }
    public int HeaderFontSize { get; }
    public int TrayRightMargin { get; }
    public int UserBadgeRadius { get; }
    public int QuickActionButtonSize { get; }
    public UiRect ScreenBounds { get; }
    public UiRect TaskbarRect { get; }
    public UiRect StartButtonRect { get; }
    public UiRect TrayClockRect { get; }
    public UiRect TrayNetworkRect => new(
        TrayClockRect.X - UiScaling.Scale(36, ScalePercent),
        TrayClockRect.Y,
        UiScaling.Scale(36, ScalePercent),
        TrayClockRect.Height
    );
    public UiRect StartMenuRect { get; }
    public UiRect StartHeaderRect { get; }
    public UiRect StartFooterRect { get; }
    public UiRect StartRailRect { get; }
    public UiRect UserBadgeRect { get; }
    public UiRect LockButtonRect { get; }
    public UiRect SignOutButtonRect { get; }
    public UiRect BootMenuButtonRect { get; }
    public UiRect ReturnToPreOsButtonRect { get; }
    public UiRect RestartButtonRect { get; }
    public UiRect ShutdownButtonRect { get; }
    public UiRect AppsPlaceholderRect { get; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Factory & Hit Testing :: START :: */

    public static DesktopLayout Create(int screenWidth, int screenHeight, int? scalePercentOverride = null) {
        int safeWidth = Math.Max(640, screenWidth);
        int safeHeight = Math.Max(480, screenHeight);
        int scale = scalePercentOverride is > 0
            ? Math.Clamp(scalePercentOverride.Value, UiScaling.MinScalePercent, UiScaling.MaxScalePercent)
            : UiScaling.ComputeScalePercent(safeWidth, safeHeight);

        int taskbarHeight = UiScaling.Scale(44, scale);
        int startButtonWidth = UiScaling.Scale(48, scale);
        int startLogoSize = UiScaling.Scale(20, scale);
        int trayWidth = UiScaling.Scale(156, scale);
        int trayRightMargin = UiScaling.Scale(14, scale);
        int startMenuWidth = UiScaling.Scale(560, scale);
        int startMenuHeight = UiScaling.Scale(490, scale);
        int pad = UiScaling.Scale(16, scale);
        int headerHeight = UiScaling.Scale(58, scale);
        int footerHeight = UiScaling.Scale(58, scale);
        int badgeHeight = UiScaling.Scale(40, scale);
        int userBadgeRadius = UiScaling.Scale(14, scale);

        int taskbarY = safeHeight - taskbarHeight;
        UiRect screenBounds = new(0, 0, safeWidth, safeHeight);
        UiRect taskbarRect = new(0, taskbarY, safeWidth, taskbarHeight);
        UiRect startButtonRect = new(0, taskbarY, startButtonWidth, taskbarHeight);
        UiRect trayClockRect = new(safeWidth - trayWidth, taskbarY, trayWidth, taskbarHeight);

        int menuWidth = Math.Min(startMenuWidth, safeWidth);
        int menuHeight = Math.Min(startMenuHeight, taskbarY);
        int menuY = taskbarY - menuHeight;
        UiRect startMenuRect = new(0, menuY, menuWidth, menuHeight);

        int clampedHeaderH = Math.Min(headerHeight, menuHeight / 3);
        int clampedFooterH = Math.Min(footerHeight, menuHeight / 3);
        UiRect startHeaderRect = new(0, menuY, menuWidth, clampedHeaderH);
        UiRect startFooterRect = new(0, startMenuRect.Bottom - clampedFooterH, menuWidth, clampedFooterH);
        UiRect startRailRect = startFooterRect;

        int resolvedBadgeH = Math.Min(badgeHeight, Math.Max(20, clampedHeaderH - UiScaling.Scale(8, scale)));
        UiRect userBadgeRect = new(
            pad,
            menuY + Math.Max(0, (clampedHeaderH - resolvedBadgeH) / 2),
            Math.Max(64, menuWidth - pad * 2),
            resolvedBadgeH
        );

        int btnGap = UiScaling.Scale(14, scale);
        int desiredBtnSize = UiScaling.Scale(40, scale);
        int maxBtnHeight = Math.Max(20, clampedFooterH - UiScaling.Scale(12, scale));
        int maxBtnWidth = Math.Max(20, (menuWidth - pad * 2 - btnGap * 5) / 6);
        int btnSize = Math.Min(desiredBtnSize, Math.Min(maxBtnHeight, maxBtnWidth));
        int totalRowWidth = btnSize * 6 + btnGap * 5;
        int startX = Math.Max(0, (menuWidth - totalRowWidth) / 2);
        int btnY = startFooterRect.Y + Math.Max(0, (clampedFooterH - btnSize) / 2);

        UiRect lockButtonRect = new(startX + (btnSize + btnGap) * 0, btnY, btnSize, btnSize);
        UiRect signOutButtonRect = new(startX + (btnSize + btnGap) * 1, btnY, btnSize, btnSize);
        UiRect bootMenuButtonRect = new(startX + (btnSize + btnGap) * 2, btnY, btnSize, btnSize);
        UiRect returnToPreOsButtonRect = new(startX + (btnSize + btnGap) * 3, btnY, btnSize, btnSize);
        UiRect restartButtonRect = new(startX + (btnSize + btnGap) * 4, btnY, btnSize, btnSize);
        UiRect shutdownButtonRect = new(startX + (btnSize + btnGap) * 5, btnY, btnSize, btnSize);

        UiRect appsPlaceholderRect = new(
            0,
            startHeaderRect.Bottom,
            menuWidth,
            Math.Max(0, startFooterRect.Y - startHeaderRect.Bottom)
        );

        return new DesktopLayout(
            scale,
            taskbarHeight,
            startButtonWidth,
            startLogoSize,
            UiScaling.ScaleFont(12, scale),
            UiScaling.ScaleFont(11, scale),
            UiScaling.ScaleFont(15, scale),
            UiScaling.ScaleFont(16, scale),
            trayRightMargin,
            userBadgeRadius,
            btnSize,
            screenBounds,
            taskbarRect,
            startButtonRect,
            trayClockRect,
            startMenuRect,
            startHeaderRect,
            startFooterRect,
            startRailRect,
            userBadgeRect,
            lockButtonRect,
            signOutButtonRect,
            bootMenuButtonRect,
            returnToPreOsButtonRect,
            restartButtonRect,
            shutdownButtonRect,
            appsPlaceholderRect
        );
    }

    public DesktopHitTarget HitTest(int x, int y, bool isStartMenuOpen) {
        if (StartButtonRect.Contains(x, y)) {
            return DesktopHitTarget.StartButton;
        }

        if (!isStartMenuOpen) {
            if (TrayClockRect.Contains(x, y)) {
                return DesktopHitTarget.TrayClock;
            }
            if (TrayNetworkRect.Contains(x, y)) {
                return DesktopHitTarget.TrayNetwork;
            }
            return DesktopHitTarget.None;
        }

        if (LockButtonRect.Contains(x, y)) {
            return DesktopHitTarget.LockAction;
        }
        if (SignOutButtonRect.Contains(x, y)) {
            return DesktopHitTarget.SignOutAction;
        }
        if (BootMenuButtonRect.Contains(x, y)) {
            return DesktopHitTarget.BootMenuAction;
        }
        if (ReturnToPreOsButtonRect.Contains(x, y)) {
            return DesktopHitTarget.ReturnToPreOsAction;
        }
        if (RestartButtonRect.Contains(x, y)) {
            return DesktopHitTarget.RestartAction;
        }
        if (ShutdownButtonRect.Contains(x, y)) {
            return DesktopHitTarget.ShutdownAction;
        }
        if (StartMenuRect.Contains(x, y)) {
            return DesktopHitTarget.StartMenuBody;
        }

        return DesktopHitTarget.OutsideStartMenu;
    }

    /* :: :: Factory & Hit Testing :: END :: */
}