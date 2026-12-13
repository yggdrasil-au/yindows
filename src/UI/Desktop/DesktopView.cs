#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public sealed class DesktopView : IUiScreen {
    /* :: :: Constants :: START :: */

    private const uint StartMenuBorderArgb = 0xFF3A3A3Au;
    private const uint RailButtonSurfaceArgb = 0xFF2B2B2Bu;
    private const uint RailButtonHoverArgb = 0xFF3A3A3Au;
    private const uint PlaceholderTileBorderArgb = 0xFF3C3C3Cu;
    private const uint UserBadgeCircleArgb = 0xFF0078D7u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ISessionManager _sessionManager;
    private readonly IAssetService _assetService;
    private readonly IKernelLog? _log;

    private ICompositor? _compositor;
    private int[] _startLogoPixels = FallbackAssets.StartLogoPixels;
    private int _startLogoWidth = FallbackAssets.StartLogoWidth;
    private int _startLogoHeight = FallbackAssets.StartLogoHeight;

    private bool _fullRedrawNeeded = true;
    private bool _isStartMenuOpen;
    private DesktopHitTarget _hoveredTarget = DesktopHitTarget.None;
    private int _lastYear = -1;
    private int _lastMonth = -1;
    private int _lastDay = -1;
    private int _lastHour = -1;
    private int _lastMinute = -1;
    private string _trayTimeText = "00:00";
    private string _trayDateText = "2026-12-12";

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public DesktopView(
        ISessionManager sessionManager,
        IAssetService assetService,
        IKernelLog? log = null
    ) {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _log = log;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IUiScreen :: START :: */

    public void OnEnter(ICompositor compositor) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _fullRedrawNeeded = true;
        _isStartMenuOpen = false;
        _hoveredTarget = DesktopHitTarget.None;
        _lastYear = -1;
        _lastMonth = -1;
        _lastDay = -1;
        _lastHour = -1;
        _lastMinute = -1;

        ApplyDesktopBackground(compositor);
        LoadStartLogo();

        compositor.InvalidateAll();
        _log?.Info(
            "Desktop",
            $"Entered Desktop as '{_sessionManager.ActiveAccount?.Username ?? "SYSTEM"}'."
        );
    }

    public void OnExit() {
        _isStartMenuOpen = false;
        _hoveredTarget = DesktopHitTarget.None;
        _compositor = null;
        _log?.Info("Desktop", "Exited Desktop.");
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        int screenWidth = _compositor?.Width ?? 1920;
        int screenHeight = _compositor?.Height ?? 1080;
        DesktopLayout layout = DesktopLayout.Create(screenWidth, screenHeight);

        if (HasTrayClockChanged(localNow)) {
            _lastYear = localNow.Year;
            _lastMonth = localNow.Month;
            _lastDay = localNow.Day;
            _lastHour = localNow.Hour;
            _lastMinute = localNow.Minute;
            _trayTimeText = FallbackAssets.FormatTimeHm(localNow);
            _trayDateText = FallbackAssets.FormatTrayDate(localNow);
            _compositor?.Invalidate(layout.TrayClockRect);
        }

        DesktopHitTarget hover = layout.HitTest(input.MouseX, input.MouseY, _isStartMenuOpen);
        DesktopHitTarget normalizedHover = IsHoverableTarget(hover) ? hover : DesktopHitTarget.None;
        if (normalizedHover != _hoveredTarget) {
            InvalidateTarget(layout, _hoveredTarget);
            InvalidateTarget(layout, normalizedHover);
            _hoveredTarget = normalizedHover;
        }

        for (int index = 0; index < input.Keys.Count; index++) {
            UiKeyPress key = input.Keys[index];
            if (key.IsWinKey || key.Key == ConsoleKey.LeftWindows || key.Key == ConsoleKey.RightWindows) {
                ToggleStartMenu(layout);
            } else if (key.Key == ConsoleKey.Escape && _isStartMenuOpen) {
                CloseStartMenu(layout);
            }
        }

        if (input.LeftJustPressed) {
            switch (hover) {
                case DesktopHitTarget.StartButton:
                    ToggleStartMenu(layout);
                    break;
                case DesktopHitTarget.LockAction:
                    _isStartMenuOpen = false;
                    return new UiTransitionRequest(UiTransitionIntent.ShowLock, "Start menu Lock");
                case DesktopHitTarget.SignOutAction:
                    _isStartMenuOpen = false;
                    return new UiTransitionRequest(UiTransitionIntent.ShowLogin, "Start menu Sign Out");
                case DesktopHitTarget.ReturnToPreOsAction:
                    _isStartMenuOpen = false;
                    return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "Start menu Return to PreOs");
                case DesktopHitTarget.ShutdownAction:
                    _isStartMenuOpen = false;
                    return new UiTransitionRequest(UiTransitionIntent.Shutdown, "Start menu Shutdown");
                case DesktopHitTarget.OutsideStartMenu:
                    CloseStartMenu(layout);
                    break;
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        DesktopLayout layout = DesktopLayout.Create(compositor.Width, compositor.Height);

        if (_fullRedrawNeeded) {
            compositor.DrawBackground(layout.ScreenBounds);
            RenderTaskbar(compositor, layout);
            if (_isStartMenuOpen) {
                RenderStartMenu(compositor, layout);
            }
            _fullRedrawNeeded = false;
            return;
        }

        UiRect dirty = compositor.DirtyBounds;
        if (dirty.Width <= 0 || dirty.Height <= 0) {
            return;
        }

        // Only restore wallpaper pixels for portions of the dirty rect above the taskbar
        // when the Start menu closed or partially uncovered wallpaper.
        if (!_isStartMenuOpen && dirty.Y < layout.TaskbarRect.Y) {
            int bgHeight = Math.Min(dirty.Bottom, layout.TaskbarRect.Y) - dirty.Y;
            if (bgHeight > 0) {
                compositor.DrawBackground(new UiRect(dirty.X, dirty.Y, dirty.Width, bgHeight));
            }
        }

        if (dirty.Intersects(layout.TaskbarRect)) {
            if (dirty.X == layout.TrayClockRect.X && dirty.Width == layout.TrayClockRect.Width && dirty.Y >= layout.TaskbarRect.Y) {
                RenderTrayClock(compositor, layout, drawBackground: true);
            } else if (dirty.X == layout.StartButtonRect.X && dirty.Width == layout.StartButtonRect.Width && dirty.Y >= layout.TaskbarRect.Y) {
                RenderStartButton(compositor, layout, drawBackground: true);
            } else {
                RenderTaskbar(compositor, layout);
            }
        }

        if (_isStartMenuOpen && dirty.Intersects(layout.StartMenuRect)) {
            RenderStartMenu(compositor, layout);
        }
    }

    /* :: :: IUiScreen :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderTaskbar(ICompositor compositor, DesktopLayout layout) {
        compositor.FillRect(layout.TaskbarRect, FallbackAssets.TaskbarBackgroundArgb);
        RenderStartButton(compositor, layout, drawBackground: false);
        RenderTrayClock(compositor, layout, drawBackground: false);
    }

    private void RenderStartButton(ICompositor compositor, DesktopLayout layout, bool drawBackground) {
        if (_isStartMenuOpen || _hoveredTarget == DesktopHitTarget.StartButton) {
            compositor.FillRect(layout.StartButtonRect, FallbackAssets.StartButtonHoverArgb);
        } else if (drawBackground) {
            compositor.FillRect(layout.StartButtonRect, FallbackAssets.TaskbarBackgroundArgb);
        }

        int logoSize = layout.StartLogoSize;
        int logoX = layout.StartButtonRect.X + Math.Max(0, (layout.StartButtonRect.Width - logoSize) / 2);
        int logoY = layout.StartButtonRect.Y + Math.Max(0, (layout.StartButtonRect.Height - logoSize) / 2);
        compositor.DrawScaledArgbImage(
            logoX,
            logoY,
            logoSize,
            logoSize,
            _startLogoWidth,
            _startLogoHeight,
            _startLogoPixels
        );
    }

    private void RenderTrayClock(ICompositor compositor, DesktopLayout layout, bool drawBackground) {
        if (drawBackground) {
            compositor.FillRect(layout.TrayClockRect, FallbackAssets.TaskbarBackgroundArgb);
        }

        int timeW = compositor.MeasureTextWidth(_trayTimeText, layout.TrayTimeFontSize);
        int dateW = compositor.MeasureTextWidth(_trayDateText, layout.TrayDateFontSize);
        int timeH = compositor.MeasureTextHeight(layout.TrayTimeFontSize);
        int dateH = compositor.MeasureTextHeight(layout.TrayDateFontSize);
        int lineGap = UiScaling.Scale(2, layout.ScalePercent);

        int rightEdge = layout.TrayClockRect.Right - layout.TrayRightMargin;
        int totalTextH = timeH + dateH + lineGap;
        int topY = layout.TrayClockRect.Y + Math.Max(2, (layout.TrayClockRect.Height - totalTextH) / 2);

        compositor.DrawText(
            _trayTimeText,
            rightEdge - timeW,
            topY,
            layout.TrayTimeFontSize,
            FallbackAssets.TextPrimaryArgb
        );
        compositor.DrawText(
            _trayDateText,
            rightEdge - dateW,
            topY + timeH + lineGap,
            layout.TrayDateFontSize,
            FallbackAssets.TextSecondaryArgb
        );
    }

    private void RenderStartMenu(ICompositor compositor, DesktopLayout layout) {
        compositor.FillRect(layout.StartMenuRect, FallbackAssets.StartMenuBackgroundArgb);
        compositor.FillRect(layout.AppsPlaceholderRect, FallbackAssets.StartMenuAppsPanelArgb);
        compositor.DrawRectOutline(layout.StartMenuRect, StartMenuBorderArgb, 1);

        string activeUsername = _sessionManager.ActiveAccount?.Username ?? "SYSTEM";
        int badgeCenterX = layout.UserBadgeRect.X + UiScaling.Scale(18, layout.ScalePercent);
        int badgeCenterY = layout.UserBadgeRect.Y + layout.UserBadgeRect.Height / 2;
        compositor.FillCircle(badgeCenterX, badgeCenterY, layout.UserBadgeRadius, UserBadgeCircleArgb);

        string badgeChar = activeUsername.Length > 0
            ? activeUsername.Substring(0, 1).ToUpperInvariant()
            : "S";
        int charW = compositor.MeasureTextWidth(badgeChar, layout.TrayTimeFontSize);
        int charH = compositor.MeasureTextHeight(layout.TrayTimeFontSize);
        compositor.DrawText(
            badgeChar,
            badgeCenterX - charW / 2,
            badgeCenterY - charH / 2,
            layout.TrayTimeFontSize,
            FallbackAssets.TextPrimaryArgb
        );

        int nameH = compositor.MeasureTextHeight(layout.HeaderFontSize);
        int nameY = layout.UserBadgeRect.Y + (layout.UserBadgeRect.Height - nameH) / 2;
        compositor.DrawText(
            activeUsername,
            layout.UserBadgeRect.X + UiScaling.Scale(40, layout.ScalePercent),
            nameY,
            layout.HeaderFontSize,
            FallbackAssets.TextPrimaryArgb
        );

        int textPadX = UiScaling.Scale(12, layout.ScalePercent);
        DrawRailButton(compositor, layout.LockButtonRect, "Lock", layout.RailFontSize, textPadX, _hoveredTarget == DesktopHitTarget.LockAction);
        DrawRailButton(compositor, layout.SignOutButtonRect, "Sign Out", layout.RailFontSize, textPadX, _hoveredTarget == DesktopHitTarget.SignOutAction);
        DrawRailButton(compositor, layout.ReturnToPreOsButtonRect, "Return to PreOs", layout.RailFontSize, textPadX, _hoveredTarget == DesktopHitTarget.ReturnToPreOsAction);
        DrawRailButton(compositor, layout.ShutdownButtonRect, "Shutdown", layout.RailFontSize, textPadX, _hoveredTarget == DesktopHitTarget.ShutdownAction);

        int pad = UiScaling.Scale(18, layout.ScalePercent);
        compositor.DrawText(
            "Applications (Phase 2+)",
            layout.AppsPlaceholderRect.X + pad,
            layout.AppsPlaceholderRect.Y + pad,
            layout.HeaderFontSize,
            FallbackAssets.TextSecondaryArgb
        );

        int tileWidth = Math.Max(48, (layout.AppsPlaceholderRect.Width - pad * 3) / 2);
        int tileHeight = UiScaling.Scale(76, layout.ScalePercent);
        int tileTop = layout.AppsPlaceholderRect.Y + pad + compositor.MeasureTextHeight(layout.HeaderFontSize) + UiScaling.Scale(14, layout.ScalePercent);
        for (int row = 0; row < 2; row++) {
            for (int col = 0; col < 2; col++) {
                UiRect tileRect = new(
                    layout.AppsPlaceholderRect.X + pad + col * (tileWidth + pad),
                    tileTop + row * (tileHeight + pad),
                    tileWidth,
                    tileHeight
                );
                if (tileRect.Right <= layout.AppsPlaceholderRect.Right - 8 &&
                    tileRect.Bottom <= layout.AppsPlaceholderRect.Bottom - 8) {
                    compositor.DrawRectOutline(tileRect, PlaceholderTileBorderArgb, 1);
                }
            }
        }
    }

    private static void DrawRailButton(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        int textPadX,
        bool isHovered
    ) {
        compositor.FillRect(rect, isHovered ? RailButtonHoverArgb : RailButtonSurfaceArgb);
        compositor.DrawRectOutline(rect, StartMenuBorderArgb, 1);
        int textH = compositor.MeasureTextHeight(fontSize);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        compositor.DrawText(label, rect.X + textPadX, textY, fontSize, FallbackAssets.TextPrimaryArgb);
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: Asset & State Helpers :: START :: */

    private static bool IsHoverableTarget(DesktopHitTarget target) {
        return target == DesktopHitTarget.StartButton
            || target == DesktopHitTarget.LockAction
            || target == DesktopHitTarget.SignOutAction
            || target == DesktopHitTarget.ReturnToPreOsAction
            || target == DesktopHitTarget.ShutdownAction;
    }

    private void InvalidateTarget(DesktopLayout layout, DesktopHitTarget target) {
        if (_compositor is null) {
            return;
        }

        switch (target) {
            case DesktopHitTarget.StartButton:
                _compositor.Invalidate(layout.StartButtonRect);
                break;
            case DesktopHitTarget.LockAction:
                _compositor.Invalidate(layout.LockButtonRect);
                break;
            case DesktopHitTarget.SignOutAction:
                _compositor.Invalidate(layout.SignOutButtonRect);
                break;
            case DesktopHitTarget.ReturnToPreOsAction:
                _compositor.Invalidate(layout.ReturnToPreOsButtonRect);
                break;
            case DesktopHitTarget.ShutdownAction:
                _compositor.Invalidate(layout.ShutdownButtonRect);
                break;
        }
    }

    private void ToggleStartMenu(DesktopLayout layout) {
        _isStartMenuOpen = !_isStartMenuOpen;
        _compositor?.Invalidate(layout.StartMenuRect);
        _compositor?.Invalidate(layout.StartButtonRect);
    }

    private void CloseStartMenu(DesktopLayout layout) {
        _isStartMenuOpen = false;
        _hoveredTarget = DesktopHitTarget.None;
        _compositor?.Invalidate(layout.StartMenuRect);
        _compositor?.Invalidate(layout.StartButtonRect);
    }

    private bool HasTrayClockChanged(DateTime localNow) {
        return localNow.Minute != _lastMinute
            || localNow.Hour != _lastHour
            || localNow.Day != _lastDay
            || localNow.Month != _lastMonth
            || localNow.Year != _lastYear;
    }

    private void ApplyDesktopBackground(ICompositor compositor) {
        BackgroundSettings settings = _assetService.GetDesktopBackgroundSettings();
        uint fallbackColor = settings.SolidColorArgb != 0
            ? settings.SolidColorArgb
            : FallbackAssets.DesktopBackgroundArgb;

        if (settings.Mode == BackgroundMode.Image && !string.IsNullOrWhiteSpace(settings.WallpaperPath)) {
            AssetLoadResult asset = _assetService.LoadWallpaperImage(UiAssetKind.DesktopWallpaper, settings.WallpaperPath);
            if (SharedCompositor.TryDecodeAssetImage(asset, out int[] pixels, out int width, out int height, _log)) {
                compositor.SetWallpaper(pixels, width, height);
                return;
            }
            _log?.Info("Desktop", $"Using solid color fallback for Desktop: {asset.DiagnosticMessage}");
        }

        compositor.SetSolidBackground(fallbackColor);
    }

    private void LoadStartLogo() {
        AssetLoadResult logoAsset = _assetService.LoadStartLogoImage();
        if (SharedCompositor.TryDecodeAssetImage(logoAsset, out int[] pixels, out int width, out int height, _log)) {
            _startLogoPixels = pixels;
            _startLogoWidth = width;
            _startLogoHeight = height;
            return;
        }

        _startLogoPixels = FallbackAssets.StartLogoPixels;
        _startLogoWidth = FallbackAssets.StartLogoWidth;
        _startLogoHeight = FallbackAssets.StartLogoHeight;
    }

    /* :: :: Asset & State Helpers :: END :: */
}