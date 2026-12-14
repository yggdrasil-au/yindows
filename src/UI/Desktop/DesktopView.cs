#nullable enable
using System;
using System.Collections.Generic;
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
    private const uint AppTileSurfaceArgb = 0xFF262629u;
    private const uint AppTileHoverArgb = 0xFF37373Du;
    private const uint AppTileAccentArgb = 0xFF0078D7u;
    private const uint PlaceholderTileBorderArgb = 0xFF3C3C3Cu;
    private const uint UserBadgeCircleArgb = 0xFF0078D7u;
    private const uint TaskbarButtonFocusedArgb = 0xFF35353Au;
    private const uint TaskbarButtonOpenArgb = 0xFF242428u;
    private const uint TaskbarButtonHoverArgb = 0xFF3F3F46u;
    private const uint TaskbarInactiveAccentArgb = 0xFF6B6B72u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ISessionManager _sessionManager;
    private readonly IAssetService _assetService;
    private readonly IKernelLog? _log;
    private readonly IAppRegistry? _appRegistry;
    private readonly IWindowManager? _windowManager;
    private readonly ITimeService? _timeService;

    private ICompositor? _compositor;
    private int[] _startLogoPixels = FallbackAssets.StartLogoPixels;
    private int _startLogoWidth = FallbackAssets.StartLogoWidth;
    private int _startLogoHeight = FallbackAssets.StartLogoHeight;

    private bool _fullRedrawNeeded = true;
    private bool _isStartMenuOpen;
    private DesktopHitTarget _hoveredTarget = DesktopHitTarget.None;
    private int _hoveredAppIndex = -1;
    private int _hoveredTaskbarIndex = -1;
    private int _lastYear = -1;
    private int _lastMonth = -1;
    private int _lastDay = -1;
    private int _lastHour = -1;
    private int _lastMinute = -1;
    private bool _lastUse24Hour;
    private string _trayTimeText = "12:00 AM";
    private string _trayDateText = "2026-12-12";

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public DesktopView(
        ISessionManager sessionManager,
        IAssetService assetService,
        IKernelLog? log = null,
        IAppRegistry? appRegistry = null,
        IWindowManager? windowManager = null,
        ITimeService? timeService = null
    ) {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _log = log;
        _appRegistry = appRegistry;
        _windowManager = windowManager;
        _timeService = timeService;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public bool LastInputConsumedByChrome { get; private set; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IUiScreen :: START :: */

    public void OnEnter(ICompositor compositor) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _fullRedrawNeeded = true;
        _isStartMenuOpen = false;
        _hoveredTarget = DesktopHitTarget.None;
        _hoveredAppIndex = -1;
        _hoveredTaskbarIndex = -1;
        _lastYear = -1;
        _lastMonth = -1;
        _lastDay = -1;
        _lastHour = -1;
        _lastMinute = -1;
        LastInputConsumedByChrome = false;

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
        _hoveredAppIndex = -1;
        _hoveredTaskbarIndex = -1;
        LastInputConsumedByChrome = false;
        _compositor = null;
        _log?.Info("Desktop", "Exited Desktop.");
    }

    public void ReloadBackground(ICompositor compositor) {
        if (compositor is null) {
            return;
        }
        ApplyDesktopBackground(compositor);
        _fullRedrawNeeded = true;
        compositor.InvalidateAll();
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        int screenWidth = _compositor?.Width ?? 1920;
        int screenHeight = _compositor?.Height ?? 1080;
        DesktopLayout layout = DesktopLayout.Create(screenWidth, screenHeight);
        LastInputConsumedByChrome = false;

        if (HasTrayClockChanged(localNow)) {
            _lastYear = localNow.Year;
            _lastMonth = localNow.Month;
            _lastDay = localNow.Day;
            _lastHour = localNow.Hour;
            _lastMinute = localNow.Minute;
            _lastUse24Hour = _timeService?.Use24HourClock ?? false;
            _trayTimeText = _timeService is not null
                ? _timeService.FormatTime(localNow, includeSeconds: false)
                : FallbackAssets.FormatTimeHm(localNow);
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

        int newAppHover = _isStartMenuOpen ? HitTestStartMenuAppIndex(layout, input.MouseX, input.MouseY) : -1;
        if (newAppHover != _hoveredAppIndex) {
            _hoveredAppIndex = newAppHover;
            _compositor?.Invalidate(layout.AppsPlaceholderRect);
        }

        int newTaskbarHover = HitTestTaskbarWindowIndex(layout, input.MouseX, input.MouseY);
        if (newTaskbarHover != _hoveredTaskbarIndex) {
            _hoveredTaskbarIndex = newTaskbarHover;
            _compositor?.Invalidate(GetTaskbarStripRect(layout));
        }

        for (int index = 0; index < input.Keys.Count; index++) {
            UiKeyPress key = input.Keys[index];
            if (key.IsWinKey || key.Key == ConsoleKey.LeftWindows || key.Key == ConsoleKey.RightWindows) {
                ToggleStartMenu(layout);
                LastInputConsumedByChrome = true;
            } else if (key.Key == ConsoleKey.Escape && _isStartMenuOpen) {
                CloseStartMenu(layout);
                LastInputConsumedByChrome = true;
            }
        }

        if (_isStartMenuOpen) {
            LastInputConsumedByChrome = true;
        }

        if (input.LeftJustPressed) {
            if (hover == DesktopHitTarget.StartButton) {
                ToggleStartMenu(layout);
                LastInputConsumedByChrome = true;
                return UiTransitionRequest.None;
            }

            if (_isStartMenuOpen) {
                switch (hover) {
                    case DesktopHitTarget.LockAction:
                        _isStartMenuOpen = false;
                        LastInputConsumedByChrome = true;
                        return new UiTransitionRequest(UiTransitionIntent.ShowLock, "Start menu Lock");
                    case DesktopHitTarget.SignOutAction:
                        _isStartMenuOpen = false;
                        LastInputConsumedByChrome = true;
                        return new UiTransitionRequest(UiTransitionIntent.ShowLogin, "Start menu Sign Out");
                    case DesktopHitTarget.ReturnToPreOsAction:
                        _isStartMenuOpen = false;
                        LastInputConsumedByChrome = true;
                        return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "Start menu Return to PreOs");
                    case DesktopHitTarget.ShutdownAction:
                        _isStartMenuOpen = false;
                        LastInputConsumedByChrome = true;
                        return new UiTransitionRequest(UiTransitionIntent.Shutdown, "Start menu Shutdown");
                    case DesktopHitTarget.StartMenuBody:
                        if (newAppHover >= 0 && _appRegistry is not null && _windowManager is not null) {
                            IReadOnlyList<IAppDescriptor> apps = _appRegistry.GetAll();
                            if (newAppHover < apps.Count) {
                                _windowManager.OpenApp(apps[newAppHover]);
                                CloseStartMenu(layout);
                                _compositor?.Invalidate(GetTaskbarStripRect(layout));
                            }
                        }
                        LastInputConsumedByChrome = true;
                        return UiTransitionRequest.None;
                    case DesktopHitTarget.OutsideStartMenu:
                        CloseStartMenu(layout);
                        LastInputConsumedByChrome = true;
                        return UiTransitionRequest.None;
                }
            }

            if (layout.TaskbarRect.Contains(input.MouseX, input.MouseY)) {
                LastInputConsumedByChrome = true;
                if (newTaskbarHover >= 0 && _windowManager is not null) {
                    IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
                    if (newTaskbarHover < windows.Count) {
                        WindowSnapshot clickedWindow = windows[newTaskbarHover];
                        if (clickedWindow.IsFocused && clickedWindow.State != WindowState.Minimized) {
                            _windowManager.ToggleMinimize(clickedWindow.WindowId);
                        } else {
                            _windowManager.FocusWindow(clickedWindow.WindowId);
                        }
                        _compositor?.Invalidate(GetTaskbarStripRect(layout));
                    }
                }
                return UiTransitionRequest.None;
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        RenderBackgroundOnly(compositor);
        RenderChromeOverlay(compositor);
    }

    public void RenderBackgroundOnly(ICompositor compositor) {
        DesktopLayout layout = DesktopLayout.Create(compositor.Width, compositor.Height);
        if (_fullRedrawNeeded) {
            compositor.DrawBackground(layout.ScreenBounds);
            return;
        }

        UiRect dirty = compositor.DirtyBounds;
        if (dirty.Width <= 0 || dirty.Height <= 0 || dirty.Y >= layout.TaskbarRect.Y) {
            return;
        }

        int bgHeight = Math.Min(dirty.Bottom, layout.TaskbarRect.Y) - dirty.Y;
        if (bgHeight > 0) {
            compositor.DrawBackground(new UiRect(dirty.X, dirty.Y, dirty.Width, bgHeight));
        }
    }

    public void RenderChromeOverlay(ICompositor compositor) {
        DesktopLayout layout = DesktopLayout.Create(compositor.Width, compositor.Height);
        if (_fullRedrawNeeded) {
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
        RenderTaskbarWindowStrip(compositor, layout);
        RenderTrayClock(compositor, layout, drawBackground: false);
    }

    private void RenderTaskbarWindowStrip(ICompositor compositor, DesktopLayout layout) {
        if (_windowManager is null) {
            return;
        }

        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        if (windows.Count == 0) {
            return;
        }

        int fontSize = UiScaling.ScaleFont(13, layout.ScalePercent);
        int textPad = UiScaling.Scale(10, layout.ScalePercent);
        int accentHeight = Math.Max(2, UiScaling.Scale(3, layout.ScalePercent));
        int textH = compositor.MeasureTextHeight(fontSize);

        for (int index = 0; index < windows.Count; index++) {
            UiRect btnRect = GetTaskbarWindowButtonRect(layout, index, windows.Count);
            if (btnRect.Width <= 8) {
                break;
            }

            WindowSnapshot window = windows[index];
            uint fillArgb = window.IsFocused
                ? TaskbarButtonFocusedArgb
                : _hoveredTaskbarIndex == index
                    ? TaskbarButtonHoverArgb
                    : TaskbarButtonOpenArgb;

            compositor.FillRect(btnRect, fillArgb);

            uint accentArgb = window.IsFocused ? AppTileAccentArgb : TaskbarInactiveAccentArgb;
            compositor.FillRect(
                new UiRect(btnRect.X, btnRect.Bottom - accentHeight, btnRect.Width, accentHeight),
                accentArgb
            );

            int maxTitleWidth = Math.Max(12, btnRect.Width - textPad * 2);
            string label = ClipText(compositor, window.Title, fontSize, maxTitleWidth);
            int textY = btnRect.Y + Math.Max(0, (btnRect.Height - accentHeight - textH) / 2);
            uint textArgb = window.State == WindowState.Minimized
                ? FallbackAssets.TextSecondaryArgb
                : FallbackAssets.TextPrimaryArgb;

            compositor.DrawText(label, btnRect.X + textPad, textY, fontSize, textArgb);
        }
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
            "Applications",
            layout.AppsPlaceholderRect.X + pad,
            layout.AppsPlaceholderRect.Y + pad,
            layout.HeaderFontSize,
            FallbackAssets.TextSecondaryArgb
        );

        IReadOnlyList<IAppDescriptor>? apps = _appRegistry?.GetAll();
        if (apps is null || apps.Count == 0) {
            int emptyTileW = Math.Max(48, (layout.AppsPlaceholderRect.Width - pad * 3) / 2);
            int emptyTileH = UiScaling.Scale(76, layout.ScalePercent);
            int emptyTileTop = layout.AppsPlaceholderRect.Y + pad + compositor.MeasureTextHeight(layout.HeaderFontSize) + UiScaling.Scale(14, layout.ScalePercent);
            for (int row = 0; row < 2; row++) {
                for (int col = 0; col < 2; col++) {
                    UiRect emptyRect = new(
                        layout.AppsPlaceholderRect.X + pad + col * (emptyTileW + pad),
                        emptyTileTop + row * (emptyTileH + pad),
                        emptyTileW,
                        emptyTileH
                    );
                    if (emptyRect.Right <= layout.AppsPlaceholderRect.Right - 8
                        && emptyRect.Bottom <= layout.AppsPlaceholderRect.Bottom - 8) {
                        compositor.DrawRectOutline(emptyRect, PlaceholderTileBorderArgb, 1);
                    }
                }
            }
            return;
        }

        int nameFont = UiScaling.ScaleFont(15, layout.ScalePercent);
        int catFont = UiScaling.ScaleFont(13, layout.ScalePercent);
        int innerPad = UiScaling.Scale(10, layout.ScalePercent);
        int barHeight = Math.Max(3, UiScaling.Scale(4, layout.ScalePercent));
        int nameHeight = compositor.MeasureTextHeight(nameFont);

        for (int index = 0; index < apps.Count; index++) {
            UiRect tileRect = GetStartMenuAppTileRect(layout, compositor, index);
            if (tileRect.Width <= 0 || tileRect.Right > layout.AppsPlaceholderRect.Right - 8
                || tileRect.Bottom > layout.AppsPlaceholderRect.Bottom - 8) {
                continue;
            }

            bool isHovered = _hoveredAppIndex == index;
            compositor.FillRect(tileRect, isHovered ? AppTileHoverArgb : AppTileSurfaceArgb);
            compositor.DrawRectOutline(tileRect, isHovered ? AppTileAccentArgb : StartMenuBorderArgb, 1);
            compositor.FillRect(new UiRect(tileRect.X, tileRect.Y, tileRect.Width, barHeight), AppTileAccentArgb);

            IAppDescriptor app = apps[index];
            string title = ClipText(compositor, app.DisplayName, nameFont, Math.Max(16, tileRect.Width - innerPad * 2));
            string category = ClipText(compositor, app.Category, catFont, Math.Max(16, tileRect.Width - innerPad * 2));

            compositor.DrawText(title, tileRect.X + innerPad, tileRect.Y + barHeight + innerPad, nameFont, FallbackAssets.TextPrimaryArgb);
            compositor.DrawText(category, tileRect.X + innerPad, tileRect.Y + barHeight + innerPad + nameHeight + UiScaling.Scale(4, layout.ScalePercent), catFont, FallbackAssets.TextSecondaryArgb);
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
    /* :: :: Layout & Hit Helpers :: START :: */

    private UiRect GetTaskbarStripRect(DesktopLayout layout) {
        int gap = UiScaling.Scale(8, layout.ScalePercent);
        int startX = layout.StartButtonRect.Right + gap;
        int endX = layout.TrayClockRect.X - gap;
        return new UiRect(startX, layout.TaskbarRect.Y, Math.Max(0, endX - startX), layout.TaskbarRect.Height);
    }

    private UiRect GetTaskbarWindowButtonRect(DesktopLayout layout, int index, int windowCount) {
        UiRect strip = GetTaskbarStripRect(layout);
        if (windowCount <= 0 || strip.Width <= 0) {
            return new UiRect(0, 0, 0, 0);
        }

        int gap = UiScaling.Scale(4, layout.ScalePercent);
        int maxW = UiScaling.Scale(184, layout.ScalePercent);
        int minW = UiScaling.Scale(44, layout.ScalePercent);
        int availablePerButton = (strip.Width - gap * Math.Max(0, windowCount - 1)) / windowCount;
        int btnWidth = Math.Clamp(availablePerButton, Math.Min(minW, strip.Width), maxW);
        int btnHeight = Math.Max(8, layout.TaskbarRect.Height - UiScaling.Scale(4, layout.ScalePercent));
        int btnY = layout.TaskbarRect.Y + UiScaling.Scale(2, layout.ScalePercent);
        int btnX = strip.X + index * (btnWidth + gap);
        if (btnX + btnWidth > strip.Right) {
            return new UiRect(0, 0, 0, 0);
        }
        return new UiRect(btnX, btnY, btnWidth, btnHeight);
    }

    private int HitTestTaskbarWindowIndex(DesktopLayout layout, int mouseX, int mouseY) {
        if (_windowManager is null || !layout.TaskbarRect.Contains(mouseX, mouseY)) {
            return -1;
        }

        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        for (int index = 0; index < windows.Count; index++) {
            UiRect rect = GetTaskbarWindowButtonRect(layout, index, windows.Count);
            if (rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private UiRect GetStartMenuAppTileRect(DesktopLayout layout, ICompositor? compositor, int index) {
        int pad = UiScaling.Scale(18, layout.ScalePercent);
        int headerH = compositor is not null ? compositor.MeasureTextHeight(layout.HeaderFontSize) : UiScaling.ScaleFont(16, layout.ScalePercent);
        int tileWidth = Math.Max(48, (layout.AppsPlaceholderRect.Width - pad * 3) / 2);
        int tileHeight = UiScaling.Scale(76, layout.ScalePercent);
        int tileTop = layout.AppsPlaceholderRect.Y + pad + headerH + UiScaling.Scale(14, layout.ScalePercent);

        int row = index / 2;
        int col = index % 2;
        return new UiRect(
            layout.AppsPlaceholderRect.X + pad + col * (tileWidth + pad),
            tileTop + row * (tileHeight + pad),
            tileWidth,
            tileHeight
        );
    }

    private int HitTestStartMenuAppIndex(DesktopLayout layout, int mouseX, int mouseY) {
        if (!_isStartMenuOpen || _appRegistry is null || !layout.AppsPlaceholderRect.Contains(mouseX, mouseY)) {
            return -1;
        }

        IReadOnlyList<IAppDescriptor> apps = _appRegistry.GetAll();
        for (int index = 0; index < apps.Count; index++) {
            UiRect tileRect = GetStartMenuAppTileRect(layout, _compositor, index);
            if (tileRect.Right <= layout.AppsPlaceholderRect.Right - 8
                && tileRect.Bottom <= layout.AppsPlaceholderRect.Bottom - 8
                && tileRect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }

        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    /* :: :: Layout & Hit Helpers :: END :: */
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
        _hoveredAppIndex = -1;
        _compositor?.Invalidate(layout.StartMenuRect);
        _compositor?.Invalidate(layout.StartButtonRect);
    }

    private void CloseStartMenu(DesktopLayout layout) {
        _isStartMenuOpen = false;
        _hoveredTarget = DesktopHitTarget.None;
        _hoveredAppIndex = -1;
        _compositor?.Invalidate(layout.StartMenuRect);
        _compositor?.Invalidate(layout.StartButtonRect);
    }

    private bool HasTrayClockChanged(DateTime localNow) {
        bool use24Hour = _timeService?.Use24HourClock ?? false;
        return use24Hour != _lastUse24Hour
            || localNow.Minute != _lastMinute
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