#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.BootSplash;

/// <summary>
/// Windows 10-style graphical boot loading screen that runs cooperative boot
/// tasks (drive space scanning &amp; asset warming) behind a centered Windows logo
/// and dotted spinner using host segoe_slboot.ttf (with vector fallback), plus
/// an Esc/Tab toggle for the Linux-style verbose boot log overlay.
/// </summary>
public sealed class BootSplashView : IUiScreen {
    private const uint BackgroundArgb = 0xFF000000u;
    private const uint WindowsBlueArgb = 0xFF0078D7u;
    private const uint SpinnerArgb = 0xFFFFFFFFu;
    private const uint StatusTextArgb = 0xFFB0B0B0u;
    private const uint HintTextArgb = 0xFF666666u;
    private const uint LogPanelBgArgb = 0xE610141Au;
    private const uint LogPanelBorderArgb = 0xFF334155u;
    private const uint LogHeaderArgb = 0xFF7DD3FCu;
    private const uint LogInfoArgb = 0xFFE2E8F0u;
    private const uint LogWarnArgb = 0xFFFCD34Du;
    private const uint LogErrorArgb = 0xFFFCA5A5u;

    private const int SpinnerFrameCount = 122;
    private const long SpinnerFrameIntervalTicks = 33L * TimeSpan.TicksPerMillisecond;
    private const int MaxLogOverlayLines = 22;

    private enum BootStage {
        StartDriveScan = 0,
        PumpDriveScan = 1,
        WarmLockWallpaper = 2,
        WarmDesktopWallpaper = 3,
        Ready = 4,
    }

    private readonly IAssetService _assetService;
    private readonly ISystemVolumeService? _volumes;
    private readonly IKernelLog? _log;
    private readonly int _minimumDisplayMs;

    private int[]? _logoPixels;
    private int _logoWidth;
    private int _logoHeight;

    private BootStage _stage = BootStage.StartDriveScan;
    private DateTime _enteredUtc = DateTime.MinValue;
    private DateTime _lastSpinnerTickUtc = DateTime.MinValue;
    private int _spinnerFrame;
    private bool _showBootLog;
    private string _statusText = "Starting Yindows...";
    private int _screenWidth = 1280;
    private int _screenHeight = 720;
    private int _scalePercent = 100;
    private bool _fullRedrawPending = true;

    public BootSplashView(
        IAssetService assetService,
        ISystemVolumeService? volumes = null,
        IKernelLog? log = null,
        int minimumDisplayMs = 1200
    ) {
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _volumes = volumes;
        _log = log;
        _minimumDisplayMs = Math.Max(0, minimumDisplayMs);
    }

    public bool IsBootLogVisible => _showBootLog;
    public string StatusText => _statusText;
    public int SpinnerFrame => _spinnerFrame;

    public void OnEnter(ICompositor compositor) {
        _screenWidth = Math.Max(1, compositor.Width);
        _screenHeight = Math.Max(1, compositor.Height);
        _scalePercent = compositor.ScalePercent;
        _stage = BootStage.StartDriveScan;
        _enteredUtc = DateTime.MinValue;
        _lastSpinnerTickUtc = DateTime.MinValue;
        _spinnerFrame = 0;
        _showBootLog = false;
        _statusText = "Scanning drives...";
        _fullRedrawPending = true;

        AssetLoadResult logoAsset = _assetService.LoadStartLogoImage();
        if (logoAsset.LoadedFromDisk
            && logoAsset.ArgbPixels is { Length: > 0 } pixels
            && logoAsset.Width > 0
            && logoAsset.Height > 0
            && pixels.Length >= logoAsset.Width * logoAsset.Height) {
            _logoPixels = pixels;
            _logoWidth = logoAsset.Width;
            _logoHeight = logoAsset.Height;
        } else {
            _logoPixels = null;
            _logoWidth = 0;
            _logoHeight = 0;
        }

        compositor.InvalidateAll();
    }

    public void OnExit() {
        _logoPixels = null;
        _logoWidth = 0;
        _logoHeight = 0;
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        if (_enteredUtc == DateTime.MinValue) {
            _enteredUtc = localNow;
            _lastSpinnerTickUtc = localNow;
        }

        HandleInput(input);
        AdvanceSpinner(localNow);
        AdvanceBootStage();

        long elapsedMs = Math.Max(0L, (localNow - _enteredUtc).Ticks / TimeSpan.TicksPerMillisecond);
        if (_stage == BootStage.Ready && elapsedMs >= _minimumDisplayMs) {
            _log?.Info("BootSplash", $"Boot splash complete ({elapsedMs} ms). Transitioning to LockScreen.");
            return new UiTransitionRequest(UiTransitionIntent.ShowLock, "Boot loading complete");
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        _screenWidth = Math.Max(1, compositor.Width);
        _screenHeight = Math.Max(1, compositor.Height);
        _scalePercent = compositor.ScalePercent;

        compositor.SetClipRect(null);
        compositor.FillRect(new UiRect(0, 0, _screenWidth, _screenHeight), BackgroundArgb);

        int centerX = _screenWidth / 2;
        int logoSize = compositor.Scale(96);
        int logoX = centerX - logoSize / 2;
        int logoY = (_screenHeight * 38) / 100 - logoSize / 2;

        if (_logoPixels is not null && _logoWidth > 0 && _logoHeight > 0) {
            compositor.DrawScaledArgbImage(logoX, logoY, logoSize, logoSize, _logoWidth, _logoHeight, _logoPixels);
        } else {
            DrawVectorWindowsLogo(compositor, logoX, logoY, logoSize);
        }

        int spinnerCenterY = (_screenHeight * 67) / 100;
        if (compositor.HasBootSpinnerFont) {
            compositor.DrawBootSpinnerGlyph(_spinnerFrame, centerX, spinnerCenterY, compositor.ScaleFont(42), SpinnerArgb);
        } else {
            DrawVectorSpinner(compositor, centerX, spinnerCenterY, compositor.Scale(20), compositor.Scale(3), _spinnerFrame);
        }

        int statusFont = compositor.ScaleFont(13);
        int statusW = compositor.MeasureTextWidth(_statusText, statusFont);
        int statusY = spinnerCenterY + compositor.Scale(38);
        compositor.DrawText(_statusText, centerX - statusW / 2, statusY, statusFont, StatusTextArgb);

        string hint = _showBootLog
            ? "Press Esc or Tab to hide boot log"
            : "Press Esc or Tab for boot log";
        int hintFont = compositor.ScaleFont(11);
        int hintW = compositor.MeasureTextWidth(hint, hintFont);
        compositor.DrawText(hint, centerX - hintW / 2, _screenHeight - compositor.Scale(32), hintFont, HintTextArgb);

        if (_showBootLog) {
            RenderBootLogOverlay(compositor);
        }

        _fullRedrawPending = false;
    }

    private void HandleInput(UiInputSnapshot input) {
        for (int i = 0; i < input.Keys.Count; i++) {
            ConsoleKey key = input.Keys[i].Key;
            if (key == ConsoleKey.Escape || key == ConsoleKey.Tab) {
                _showBootLog = !_showBootLog;
                _fullRedrawPending = true;
            }
        }
    }

    private void AdvanceSpinner(DateTime now) {
        long deltaTicks = Math.Max(0L, (now - _lastSpinnerTickUtc).Ticks);
        int steps = deltaTicks >= SpinnerFrameIntervalTicks
            ? Math.Clamp((int)(deltaTicks / SpinnerFrameIntervalTicks), 1, 6)
            : 0;
        if (steps > 0) {
            _spinnerFrame = (_spinnerFrame + steps) % SpinnerFrameCount;
            _lastSpinnerTickUtc = now;
            _fullRedrawPending = true;
        }
    }

    private void AdvanceBootStage() {
        switch (_stage) {
            case BootStage.StartDriveScan:
                _statusText = "Scanning drives...";
                _volumes?.RequestDriveSpaceScan(driveRoot: null, forceRefresh: false);
                _stage = BootStage.PumpDriveScan;
                break;

            case BootStage.PumpDriveScan:
                if (_volumes is not null && _volumes.HasPendingDriveSpaceScans) {
                    _volumes.PumpDriveSpaceScanStep(maxChunks: 4);
                    string nextStatus = _volumes.GetActiveDriveSpaceScanStatus() ?? "Scanning drives...";
                    if (!string.Equals(nextStatus, _statusText, StringComparison.Ordinal)) {
                        _statusText = nextStatus;
                        _fullRedrawPending = true;
                    }
                } else {
                    _statusText = "Loading visual assets...";
                    _fullRedrawPending = true;
                    _stage = BootStage.WarmLockWallpaper;
                }
                break;

            case BootStage.WarmLockWallpaper: {
                BackgroundSettings lockSettings = _assetService.GetLockScreenBackgroundSettings();
                if (lockSettings.Mode == BackgroundMode.Image && !string.IsNullOrWhiteSpace(lockSettings.WallpaperPath)) {
                    _assetService.LoadWallpaperImage(UiAssetKind.LockWallpaper, lockSettings.WallpaperPath);
                }
                _stage = BootStage.WarmDesktopWallpaper;
                break;
            }

            case BootStage.WarmDesktopWallpaper: {
                BackgroundSettings desktopSettings = _assetService.GetDesktopBackgroundSettings();
                if (desktopSettings.Mode == BackgroundMode.Image && !string.IsNullOrWhiteSpace(desktopSettings.WallpaperPath)) {
                    _assetService.LoadWallpaperImage(UiAssetKind.DesktopWallpaper, desktopSettings.WallpaperPath);
                }
                _statusText = "Starting Yindows...";
                _fullRedrawPending = true;
                _stage = BootStage.Ready;
                break;
            }

            case BootStage.Ready:
                break;
        }
    }

    private void RenderBootLogOverlay(ICompositor compositor) {
        int marginX = compositor.Scale(48);
        int marginTop = compositor.Scale(36);
        int marginBottom = compositor.Scale(56);
        UiRect panel = new(
            marginX,
            marginTop,
            Math.Max(100, _screenWidth - marginX * 2),
            Math.Max(100, _screenHeight - marginTop - marginBottom)
        );
        compositor.FillRect(panel, LogPanelBgArgb);
        compositor.DrawRectOutline(panel, LogPanelBorderArgb, 1);

        int pad = compositor.Scale(14);
        int headerFont = compositor.ScaleFont(13);
        compositor.DrawText("YggdrasilOS Boot Log (Live)", panel.X + pad, panel.Y + pad, headerFont, LogHeaderArgb);

        int lineFont = compositor.ScaleFont(11);
        int lineH = Math.Max(compositor.Scale(15), compositor.MeasureTextHeight(lineFont) + 2);
        int y = panel.Y + pad + compositor.Scale(26);
        int maxLines = Math.Max(1, Math.Min(MaxLogOverlayLines, (panel.Bottom - y - pad) / lineH));

        IReadOnlyList<LogEntry>? entries = _log?.GetRecentEntries(maxLines);
        if (entries is null || entries.Count == 0) {
            compositor.DrawText("No boot log entries recorded.", panel.X + pad, y, lineFont, StatusTextArgb);
            return;
        }

        compositor.SetClipRect(new UiRect(panel.X + pad, y, Math.Max(1, panel.Width - pad * 2), Math.Max(1, panel.Bottom - y - pad)));
        for (int i = 0; i < entries.Count; i++) {
            LogEntry entry = entries[i];
            uint color = entry.Level switch {
                LogLevel.Error => LogErrorArgb,
                LogLevel.Warning => LogWarnArgb,
                _ => LogInfoArgb,
            };
            string line = $"[{entry.Level}] [{entry.Source}] {entry.Message}";
            compositor.DrawText(line, panel.X + pad, y + i * lineH, lineFont, color);
        }
        compositor.SetClipRect(null);
    }

    private static void DrawVectorWindowsLogo(ICompositor compositor, int x, int y, int size) {
        int gap = Math.Max(2, size / 18);
        int cell = Math.Max(4, (size - gap) / 2);
        compositor.FillRect(new UiRect(x, y, cell, cell), WindowsBlueArgb);
        compositor.FillRect(new UiRect(x + cell + gap, y, cell, cell), WindowsBlueArgb);
        compositor.FillRect(new UiRect(x, y + cell + gap, cell, cell), WindowsBlueArgb);
        compositor.FillRect(new UiRect(x + cell + gap, y + cell + gap, cell, cell), WindowsBlueArgb);
    }

    private static void DrawVectorSpinner(ICompositor compositor, int cx, int cy, int orbitRadius, int dotRadius, int frame) {
        // Pure-managed integer/lookup approximation (no float Math.Sin/Cos dependency).
        int[] cosLut = { 1000, 966, 866, 707, 500, 259, 0, -259, -500, -707, -866, -966, -1000, -966, -866, -707, -500, -259, 0, 259, 500, 707, 866, 966 };
        int[] sinLut = { 0, 259, 500, 707, 866, 966, 1000, 966, 866, 707, 500, 259, 0, -259, -500, -707, -866, -966, -1000, -966, -866, -707, -500, -259 };
        int baseIdx = (frame * 24) / SpinnerFrameCount;

        for (int dot = 0; dot < 5; dot++) {
            int idx = (baseIdx - dot * 2 + 240) % 24;
            int dx = (orbitRadius * cosLut[idx]) / 1000;
            int dy = (orbitRadius * sinLut[idx]) / 1000;
            int r = Math.Max(2, dotRadius - (dot >= 4 ? 1 : 0));
            compositor.FillCircle(cx + dx, cy + dy, r, SpinnerArgb);
        }
    }

    public bool HasPendingRedraw => _fullRedrawPending;
    public int ScalePercentSnapshot => _scalePercent;
}
