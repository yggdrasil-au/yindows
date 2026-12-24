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
    private const uint DesktopIconHoverFillArgb = 0xFF23384Au;
    private const uint DesktopIconHoverBorderArgb = 0xFF4F82A8u;
    private const uint DesktopIconSelectedFillArgb = 0xFF1A4670u;
    private const uint DesktopIconSelectedBorderArgb = 0xFF60B4FFu;
    private const uint DesktopTextShadowArgb = 0xFF0A0D12u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ISessionManager _sessionManager;
    private readonly IAssetService _assetService;
    private readonly IKernelLog? _log;
    private readonly IAppRegistry? _appRegistry;
    private readonly IWindowManager? _windowManager;
    private readonly ITimeService? _timeService;
    private readonly IBootEnvironmentService? _bootEnvironment;

    private ICompositor? _compositor;
    private int[] _startLogoPixels = FallbackAssets.StartLogoPixels;
    private int _startLogoWidth = FallbackAssets.StartLogoWidth;
    private int _startLogoHeight = FallbackAssets.StartLogoHeight;

    private bool _fullRedrawNeeded = true;
    private bool _isStartMenuOpen;
    private DesktopHitTarget _hoveredTarget = DesktopHitTarget.None;
    private int _hoveredAppIndex = -1;
    private int _hoveredTaskbarIndex = -1;
    private int _hoveredDesktopIconIndex = -1;
    private int _selectedDesktopIconIndex = -1;
    private int _lastDesktopClickIndex = -1;
    private DateTime _lastDesktopClickTime = DateTime.MinValue;
    private int _lastYear = -1;
    private int _lastMonth = -1;
    private int _lastDay = -1;
    private int _lastHour = -1;
    private int _lastMinute = -1;
    private int _lastSecond = -1;
    private bool _lastUse24Hour;
    private string _trayTimeText = "12:00:00 AM";
    private string _trayDateText = "12/12/2026";
    private int _lastLayoutScalePercent = -1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public DesktopView(
        ISessionManager sessionManager,
        IAssetService assetService,
        IKernelLog? log = null,
        IAppRegistry? appRegistry = null,
        IWindowManager? windowManager = null,
        ITimeService? timeService = null,
        IBootEnvironmentService? bootEnvironment = null
    ) {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _log = log;
        _appRegistry = appRegistry;
        _windowManager = windowManager;
        _timeService = timeService;
        _bootEnvironment = bootEnvironment;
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
        _hoveredDesktopIconIndex = -1;
        _selectedDesktopIconIndex = -1;
        _lastDesktopClickIndex = -1;
        _lastDesktopClickTime = DateTime.MinValue;
        _lastYear = -1;
        _lastMonth = -1;
        _lastDay = -1;
        _lastHour = -1;
        _lastMinute = -1;
        _lastSecond = -1;
        _lastLayoutScalePercent = compositor.ScalePercent;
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
        _hoveredDesktopIconIndex = -1;
        _selectedDesktopIconIndex = -1;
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
        DesktopLayout layout = DesktopLayout.Create(screenWidth, screenHeight, _compositor?.ScalePercent);
        LastInputConsumedByChrome = false;

        if (HasTrayClockChanged(localNow)) {
            _lastYear = localNow.Year;
            _lastMonth = localNow.Month;
            _lastDay = localNow.Day;
            _lastHour = localNow.Hour;
            _lastMinute = localNow.Minute;
            _lastSecond = localNow.Second;
            _lastUse24Hour = _timeService?.Use24HourClock ?? false;
            _trayTimeText = _timeService is not null
                ? _timeService.FormatTime(localNow, includeSeconds: true)
                : FallbackAssets.FormatTimeHms(localNow);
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

        IReadOnlyList<IAppDescriptor> desktopApps = GetFilteredApps(desktopOnly: true);
        bool pointerOverDesktopArea = !_isStartMenuOpen
            && !layout.TaskbarRect.Contains(input.MouseX, input.MouseY)
            && !IsPointOverAnyOpenWindow(input.MouseX, input.MouseY);
        int newDesktopIconHover = pointerOverDesktopArea
            ? HitTestDesktopIconIndex(layout, desktopApps, input.MouseX, input.MouseY)
            : -1;
        if (newDesktopIconHover != _hoveredDesktopIconIndex) {
            InvalidateDesktopIconRect(layout, _hoveredDesktopIconIndex);
            InvalidateDesktopIconRect(layout, newDesktopIconHover);
            _hoveredDesktopIconIndex = newDesktopIconHover;
        }

        bool noWindowFocused = _windowManager is null || _windowManager.FocusedWindowId is null;
        for (int index = 0; index < input.Keys.Count; index++) {
            UiKeyPress key = input.Keys[index];
            if (key.IsWinKey || key.Key == ConsoleKey.LeftWindows || key.Key == ConsoleKey.RightWindows) {
                ToggleStartMenu(layout);
                LastInputConsumedByChrome = true;
            } else if (key.Key == ConsoleKey.Escape && _isStartMenuOpen) {
                CloseStartMenu(layout);
                LastInputConsumedByChrome = true;
            } else if (!_isStartMenuOpen
                && noWindowFocused
                && key.Key == ConsoleKey.Enter
                && _selectedDesktopIconIndex >= 0
                && _selectedDesktopIconIndex < desktopApps.Count
                && _windowManager is not null) {
                _windowManager.OpenApp(desktopApps[_selectedDesktopIconIndex]);
                _compositor?.Invalidate(GetTaskbarStripRect(layout));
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
                            IReadOnlyList<IAppDescriptor> apps = GetFilteredApps(desktopOnly: false);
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

            if (!_isStartMenuOpen && pointerOverDesktopArea) {
                if (newDesktopIconHover >= 0 && newDesktopIconHover < desktopApps.Count) {
                    bool isDoubleClick = _lastDesktopClickIndex == newDesktopIconHover
                        && Math.Abs((localNow - _lastDesktopClickTime).TotalMilliseconds) <= 550.0;
                    int prevSelected = _selectedDesktopIconIndex;
                    _selectedDesktopIconIndex = newDesktopIconHover;
                    InvalidateDesktopIconRect(layout, prevSelected);
                    InvalidateDesktopIconRect(layout, _selectedDesktopIconIndex);

                    if (isDoubleClick && _windowManager is not null) {
                        _windowManager.OpenApp(desktopApps[newDesktopIconHover]);
                        _lastDesktopClickIndex = -1;
                        _lastDesktopClickTime = DateTime.MinValue;
                        _compositor?.Invalidate(GetTaskbarStripRect(layout));
                    } else {
                        _lastDesktopClickIndex = newDesktopIconHover;
                        _lastDesktopClickTime = localNow;
                    }

                    LastInputConsumedByChrome = true;
                    return UiTransitionRequest.None;
                }

                if (_selectedDesktopIconIndex >= 0) {
                    int prevSelected = _selectedDesktopIconIndex;
                    _selectedDesktopIconIndex = -1;
                    _lastDesktopClickIndex = -1;
                    InvalidateDesktopIconRect(layout, prevSelected);
                }
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        RenderBackgroundOnly(compositor);
        RenderChromeOverlay(compositor);
    }

    public void RenderBackgroundOnly(ICompositor compositor) {
        if (compositor.ScalePercent != _lastLayoutScalePercent) {
            _lastLayoutScalePercent = compositor.ScalePercent;
            _fullRedrawNeeded = true;
        }
        DesktopLayout layout = DesktopLayout.Create(compositor.Width, compositor.Height, compositor.ScalePercent);
        if (_fullRedrawNeeded) {
            compositor.DrawBackground(layout.ScreenBounds);
            RenderDesktopIcons(compositor, layout, layout.ScreenBounds);
            return;
        }

        UiRect dirty = compositor.DirtyBounds;
        if (dirty.Width <= 0 || dirty.Height <= 0 || dirty.Y >= layout.TaskbarRect.Y) {
            return;
        }

        int bgHeight = Math.Min(dirty.Bottom, layout.TaskbarRect.Y) - dirty.Y;
        if (bgHeight > 0) {
            UiRect bgClip = new(dirty.X, dirty.Y, dirty.Width, bgHeight);
            compositor.DrawBackground(bgClip);
            RenderDesktopIcons(compositor, layout, bgClip);
        }
    }

    public void RenderChromeOverlay(ICompositor compositor) {
        if (compositor.ScalePercent != _lastLayoutScalePercent) {
            _lastLayoutScalePercent = compositor.ScalePercent;
            _fullRedrawNeeded = true;
        }
        DesktopLayout layout = DesktopLayout.Create(compositor.Width, compositor.Height, compositor.ScalePercent);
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

        int accentHeight = Math.Max(2, UiScaling.Scale(3, layout.ScalePercent));
        int iconSize = Math.Max(14, UiScaling.Scale(20, layout.ScalePercent));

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
            int barWidth = window.IsFocused
                ? btnRect.Width
                : Math.Max(8, btnRect.Width - UiScaling.Scale(14, layout.ScalePercent));
            int barX = btnRect.X + (btnRect.Width - barWidth) / 2;
            compositor.FillRect(
                new UiRect(barX, btnRect.Bottom - accentHeight, barWidth, accentHeight),
                accentArgb
            );

            int drawSize = Math.Min(iconSize, Math.Max(8, Math.Min(btnRect.Width, btnRect.Height - accentHeight) - UiScaling.Scale(6, layout.ScalePercent)));
            int iconX = btnRect.X + (btnRect.Width - drawSize) / 2;
            int iconY = btnRect.Y + (btnRect.Height - accentHeight - drawSize) / 2;
            RenderTaskbarAppIcon(compositor, new UiRect(iconX, iconY, drawSize, drawSize), window.AppId, window.State == WindowState.Minimized);
        }
    }

    private static void RenderTaskbarAppIcon(ICompositor compositor, UiRect iconRect, string appId, bool isMinimized) {
        uint dim = isMinimized ? 0xFFB0B0B8u : 0xFFFFFFFFu;
        if (string.Equals(appId, "yggdrasil.settings", StringComparison.OrdinalIgnoreCase)) {
            int cx = iconRect.X + iconRect.Width / 2;
            int cy = iconRect.Y + iconRect.Height / 2;
            int outerR = Math.Max(5, iconRect.Width * 7 / 20);
            int innerR = Math.Max(2, iconRect.Width * 3 / 20);
            int tooth = Math.Max(2, iconRect.Width / 6);
            uint gearColor = isMinimized ? 0xFF9CB4C8u : 0xFFD4E2F0u;
            compositor.FillCircle(cx, cy, outerR, gearColor);
            compositor.FillRect(new UiRect(cx - tooth / 2, iconRect.Y, tooth, iconRect.Height), gearColor);
            compositor.FillRect(new UiRect(iconRect.X, cy - tooth / 2, iconRect.Width, tooth), gearColor);
            compositor.FillCircle(cx, cy, innerR, FallbackAssets.TaskbarBackgroundArgb);
            return;
        }

        if (string.Equals(appId, "yggdrasil.fileexplorer", StringComparison.OrdinalIgnoreCase)) {
            int tabW = Math.Max(5, iconRect.Width * 2 / 5);
            int tabH = Math.Max(3, iconRect.Height / 5);
            uint folderGold = isMinimized ? 0xFFC29A2Au : 0xFFE8B931u;
            uint folderFront = isMinimized ? 0xFFD4AA3Cu : 0xFFF7CA44u;
            compositor.FillRect(new UiRect(iconRect.X, iconRect.Y + tabH / 2, tabW, tabH), folderGold);
            compositor.FillRect(new UiRect(iconRect.X, iconRect.Y + tabH, iconRect.Width, Math.Max(4, iconRect.Height - tabH)), folderFront);
            int clipW = Math.Max(4, iconRect.Width / 3);
            int clipH = Math.Max(3, iconRect.Height / 5);
            compositor.FillRect(new UiRect(iconRect.X + (iconRect.Width - clipW) / 2, iconRect.Bottom - clipH, clipW, clipH), 0xFF0078D7u);
            return;
        }

        if (string.Equals(appId, "yggdrasil.sysmon", StringComparison.OrdinalIgnoreCase)) {
            int screenH = Math.Max(8, iconRect.Height * 3 / 4);
            UiRect screen = new(iconRect.X, iconRect.Y + 1, iconRect.Width, screenH);
            compositor.FillRect(screen, 0xFF14181Du);
            compositor.DrawRectOutline(screen, dim, 1);
            int baseY = screen.Y + screen.Height / 2;
            int step = Math.Max(2, iconRect.Width / 5);
            uint pulse = isMinimized ? 0xFF4CA844u : 0xFF6CCB5Fu;
            compositor.FillRect(new UiRect(screen.X + 2, baseY, step, 2), pulse);
            compositor.FillRect(new UiRect(screen.X + 2 + step, baseY - step, 2, step + 2), pulse);
            compositor.FillRect(new UiRect(screen.X + 4 + step, baseY - step, step, 2), pulse);
            compositor.FillRect(new UiRect(screen.X + 4 + step * 2, baseY - step, 2, step * 2), pulse);
            compositor.FillRect(new UiRect(screen.X + 6 + step * 2, baseY + step - 2, Math.Max(2, screen.Right - (screen.X + 7 + step * 2)), 2), pulse);
            int standW = Math.Max(4, iconRect.Width / 3);
            compositor.FillRect(new UiRect(iconRect.X + (iconRect.Width - standW) / 2, screen.Bottom + 1, standW, Math.Max(2, iconRect.Bottom - screen.Bottom - 1)), dim);
            return;
        }

        if (string.Equals(appId, "yggdrasil.terminal", StringComparison.OrdinalIgnoreCase)) {
            int h = Math.Max(10, iconRect.Height * 4 / 5);
            UiRect box = new(iconRect.X, iconRect.Y + (iconRect.Height - h) / 2, iconRect.Width, h);
            compositor.FillRect(box, 0xFF012456u);
            compositor.DrawRectOutline(box, isMinimized ? 0xFF4E7BB0u : 0xFF4FA3FFu, 1);
            int pThick = Math.Max(2, iconRect.Width / 9);
            int lx = box.X + Math.Max(3, box.Width / 5);
            int cy = box.Y + box.Height / 2;
            compositor.FillRect(new UiRect(lx, cy - pThick * 2, pThick, pThick), dim);
            compositor.FillRect(new UiRect(lx + pThick, cy - pThick, pThick, pThick), dim);
            compositor.FillRect(new UiRect(lx, cy, pThick, pThick), dim);
            int underX = lx + pThick * 3;
            int underW = Math.Max(3, box.Right - underX - Math.Max(3, box.Width / 6));
            compositor.FillRect(new UiRect(underX, cy + pThick / 2, underW, pThick), dim);
            return;
        }

        if (string.Equals(appId, "yggdrasil.installer", StringComparison.OrdinalIgnoreCase)) {
            int baseH = Math.Max(4, iconRect.Height / 4);
            UiRect driveTray = new(iconRect.X + 1, iconRect.Bottom - baseH, Math.Max(6, iconRect.Width - 2), baseH);
            uint trayFill = isMinimized ? 0xFF3E4A56u : 0xFF2B3844u;
            uint accentArrow = isMinimized ? 0xFF3F8FD1u : 0xFF4CC2FFu;
            compositor.FillRect(driveTray, trayFill);
            compositor.DrawRectOutline(driveTray, dim, 1);
            int ledSize = Math.Max(2, baseH / 2);
            compositor.FillRect(new UiRect(driveTray.Right - ledSize - 2, driveTray.Y + Math.Max(1, (baseH - ledSize) / 2), ledSize, ledSize), 0xFF6CCB5Fu);

            int cx = iconRect.X + iconRect.Width / 2;
            int shaftW = Math.Max(3, iconRect.Width / 4);
            int shaftH = Math.Max(5, (iconRect.Height - baseH) * 3 / 5);
            compositor.FillRect(new UiRect(cx - shaftW / 2, iconRect.Y + 1, shaftW, shaftH), accentArrow);
            int headW = Math.Max(shaftW + 4, iconRect.Width * 3 / 5);
            int headY = iconRect.Y + 1 + shaftH - 1;
            int headH = Math.Max(3, driveTray.Y - headY - 1);
            for (int row = 0; row < headH; row++) {
                int w = Math.Max(2, headW - row * 2);
                compositor.FillRect(new UiRect(cx - w / 2, headY + row, w, 1), accentArrow);
            }
            return;
        }

        compositor.FillRect(iconRect, 0xFF28282Eu);
        compositor.DrawRectOutline(iconRect, dim, 1);
        compositor.FillRect(new UiRect(iconRect.X, iconRect.Y, iconRect.Width, Math.Max(3, iconRect.Height / 4)), AppTileAccentArgb);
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
        int lineGap = Math.Max(0, UiScaling.Scale(1, layout.ScalePercent));
        if (timeH + dateH + lineGap > layout.TrayClockRect.Height - 2) {
            lineGap = 0;
        }

        int rightEdge = layout.TrayClockRect.Right - layout.TrayRightMargin;
        int totalTextH = timeH + dateH + lineGap;
        int topY = layout.TrayClockRect.Y + Math.Max(0, (layout.TrayClockRect.Height - totalTextH) / 2);

        int timeX = Math.Max(layout.TrayClockRect.X + 2, rightEdge - timeW);
        int dateX = Math.Max(layout.TrayClockRect.X + 2, rightEdge - dateW);

        compositor.DrawText(
            _trayTimeText,
            timeX,
            topY,
            layout.TrayTimeFontSize,
            FallbackAssets.TextPrimaryArgb
        );
        compositor.DrawText(
            _trayDateText,
            dateX,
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
        int nameX = layout.UserBadgeRect.X + UiScaling.Scale(40, layout.ScalePercent);
        int nameMaxW = Math.Max(20, layout.UserBadgeRect.Right - nameX - 4);
        compositor.DrawText(
            ClipText(compositor, activeUsername, layout.HeaderFontSize, nameMaxW),
            nameX,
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

        if (_bootEnvironment is not null && _bootEnvironment.GetInfo().IsLiveBootMedia) {
            int badgeFont = UiScaling.ScaleFont(11, layout.ScalePercent);
            string liveTag = "LIVE";
            int tagW = compositor.MeasureTextWidth(liveTag, badgeFont) + UiScaling.Scale(12, layout.ScalePercent);
            int tagH = compositor.MeasureTextHeight(badgeFont) + UiScaling.Scale(4, layout.ScalePercent);
            int tagX = layout.AppsPlaceholderRect.Right - pad - tagW;
            int tagY = layout.AppsPlaceholderRect.Y + pad;
            UiRect badgeRect = new(tagX, tagY, tagW, tagH);
            compositor.FillRect(badgeRect, AppTileAccentArgb);
            compositor.DrawText(
                liveTag,
                tagX + UiScaling.Scale(6, layout.ScalePercent),
                tagY + UiScaling.Scale(2, layout.ScalePercent),
                badgeFont,
                FallbackAssets.TextPrimaryArgb
            );
        }

        IReadOnlyList<IAppDescriptor> apps = GetFilteredApps(desktopOnly: false);
        if (apps.Count == 0) {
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
        int maxW = Math.Max(20, rect.Width - textPadX * 2);
        compositor.DrawText(ClipText(compositor, label, fontSize, maxW), rect.X + textPadX, textY, fontSize, FallbackAssets.TextPrimaryArgb);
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
        int maxW = UiScaling.Scale(46, layout.ScalePercent);
        int minW = UiScaling.Scale(28, layout.ScalePercent);
        int availablePerButton = (strip.Width - gap * Math.Max(0, windowCount - 1)) / windowCount;
        int btnWidth = Math.Clamp(availablePerButton, Math.Min(minW, strip.Width), maxW);
        int btnHeight = layout.TaskbarRect.Height;
        int btnY = layout.TaskbarRect.Y;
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

        IReadOnlyList<IAppDescriptor> apps = GetFilteredApps(desktopOnly: false);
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

    private IReadOnlyList<IAppDescriptor> GetFilteredApps(bool desktopOnly) {
        if (_appRegistry is null) {
            return Array.Empty<IAppDescriptor>();
        }

        IReadOnlyList<IAppDescriptor> all = _appRegistry.GetAll();
        List<IAppDescriptor> filtered = new(all.Count);
        for (int index = 0; index < all.Count; index++) {
            IAppDescriptor app = all[index];
            if (desktopOnly ? app.ShowOnDesktop : app.ShowInStartMenu) {
                filtered.Add(app);
            }
        }
        return filtered;
    }

    private bool IsPointOverAnyOpenWindow(int x, int y) {
        if (_windowManager is null) {
            return false;
        }

        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        for (int index = 0; index < windows.Count; index++) {
            WindowSnapshot window = windows[index];
            if (window.State != WindowState.Minimized && window.Bounds.Contains(x, y)) {
                return true;
            }
        }
        return false;
    }

    private void RenderDesktopIcons(ICompositor compositor, DesktopLayout layout, UiRect clipRect) {
        IReadOnlyList<IAppDescriptor> apps = GetFilteredApps(desktopOnly: true);
        if (apps.Count == 0) {
            return;
        }

        int labelFont = UiScaling.ScaleFont(12, layout.ScalePercent);
        int iconSize = Math.Max(24, UiScaling.Scale(36, layout.ScalePercent));
        int topPad = Math.Max(4, UiScaling.Scale(6, layout.ScalePercent));
        int labelGap = Math.Max(3, UiScaling.Scale(5, layout.ScalePercent));
        int lineH = compositor.MeasureTextHeight(labelFont);

        for (int index = 0; index < apps.Count; index++) {
            UiRect tileRect = GetDesktopIconRect(layout, index);
            if (tileRect.Width <= 0 || tileRect.Bottom > layout.TaskbarRect.Y || !tileRect.Intersects(clipRect)) {
                continue;
            }

            bool isSelected = _selectedDesktopIconIndex == index;
            bool isHovered = _hoveredDesktopIconIndex == index;
            if (isSelected) {
                compositor.FillRect(tileRect, DesktopIconSelectedFillArgb);
                compositor.DrawRectOutline(tileRect, DesktopIconSelectedBorderArgb, 1);
            } else if (isHovered) {
                compositor.FillRect(tileRect, DesktopIconHoverFillArgb);
                compositor.DrawRectOutline(tileRect, DesktopIconHoverBorderArgb, 1);
            }

            IAppDescriptor app = apps[index];
            int iconX = tileRect.X + (tileRect.Width - iconSize) / 2;
            int iconY = tileRect.Y + topPad;
            RenderTaskbarAppIcon(compositor, new UiRect(iconX, iconY, iconSize, iconSize), app.AppId, isMinimized: false);

            int textMaxW = Math.Max(24, tileRect.Width - UiScaling.Scale(8, layout.ScalePercent));
            SplitDesktopLabel(compositor, app.DisplayName, labelFont, textMaxW, out string line1, out string line2);

            int textY = iconY + iconSize + labelGap;
            DrawDesktopCaptionLine(compositor, tileRect, textY, labelFont, line1);
            if (line2.Length > 0 && textY + lineH * 2 <= tileRect.Bottom - 2) {
                DrawDesktopCaptionLine(compositor, tileRect, textY + lineH + 1, labelFont, line2);
            }
        }
    }

    private static void DrawDesktopCaptionLine(ICompositor compositor, UiRect tileRect, int y, int fontSize, string line) {
        if (line.Length == 0) {
            return;
        }

        int lineW = compositor.MeasureTextWidth(line, fontSize);
        int textX = tileRect.X + Math.Max(2, (tileRect.Width - lineW) / 2);
        compositor.DrawText(line, textX + 1, y + 1, fontSize, DesktopTextShadowArgb);
        compositor.DrawText(line, textX, y, fontSize, FallbackAssets.TextPrimaryArgb);
    }

    private static void SplitDesktopLabel(ICompositor compositor, string text, int fontSize, int maxWidth, out string line1, out string line2) {
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            line1 = text;
            line2 = string.Empty;
            return;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2) {
            int split = 1;
            for (int i = 1; i < words.Length; i++) {
                string candidateFirst = string.Join(" ", words, 0, i);
                if (compositor.MeasureTextWidth(candidateFirst, fontSize) <= maxWidth) {
                    split = i;
                } else {
                    break;
                }
            }
            line1 = ClipText(compositor, string.Join(" ", words, 0, split), fontSize, maxWidth);
            line2 = ClipText(compositor, string.Join(" ", words, split, words.Length - split), fontSize, maxWidth);
            return;
        }

        line1 = ClipText(compositor, text, fontSize, maxWidth);
        line2 = string.Empty;
    }

    private static UiRect GetDesktopIconRect(DesktopLayout layout, int index) {
        int margin = Math.Max(10, UiScaling.Scale(16, layout.ScalePercent));
        int tileW = UiScaling.Scale(88, layout.ScalePercent);
        int tileH = UiScaling.Scale(84, layout.ScalePercent);
        int gap = Math.Max(8, UiScaling.Scale(12, layout.ScalePercent));
        int workHeight = Math.Max(tileH, layout.TaskbarRect.Y - margin * 2);
        int perCol = Math.Max(1, (workHeight + gap) / (tileH + gap));
        int col = index / perCol;
        int row = index % perCol;
        int x = margin + col * (tileW + gap);
        int y = margin + row * (tileH + gap);
        return new UiRect(x, y, tileW, tileH);
    }

    private int HitTestDesktopIconIndex(DesktopLayout layout, IReadOnlyList<IAppDescriptor> apps, int mouseX, int mouseY) {
        for (int index = 0; index < apps.Count; index++) {
            UiRect tileRect = GetDesktopIconRect(layout, index);
            if (tileRect.Bottom <= layout.TaskbarRect.Y && tileRect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private void InvalidateDesktopIconRect(DesktopLayout layout, int index) {
        if (index < 0 || _compositor is null) {
            return;
        }
        UiRect rect = GetDesktopIconRect(layout, index);
        if (rect.Width > 0 && rect.Height > 0 && rect.Bottom <= layout.TaskbarRect.Y) {
            _compositor.Invalidate(rect);
        }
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
            || localNow.Second != _lastSecond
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