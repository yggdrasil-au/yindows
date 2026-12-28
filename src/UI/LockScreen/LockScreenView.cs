#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.LockScreen;

public sealed class LockScreenView : IUiScreen {
    /* :: :: Constants :: START :: */

    private const string UnlockHintText = "Press any key or click to unlock";

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IAssetService _assetService;
    private readonly IKernelLog? _log;
    private readonly ITimeService? _timeService;
    private readonly LiveBackgroundController? _liveBackground;

    private ICompositor? _compositor;
    private bool _fullRedrawNeeded = true;
    private bool _isLiveBackground;
    private int _lastYear = -1;
    private int _lastMonth = -1;
    private int _lastDay = -1;
    private int _lastHour = -1;
    private int _lastMinute = -1;
    private bool _lastUse24Hour;
    private string _timeText = "12:00 AM";
    private string _dateText = "Saturday, December 12";

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public LockScreenView(
        IAssetService assetService,
        IKernelLog? log = null,
        ITimeService? timeService = null,
        LiveBackgroundController? liveBackground = null
    ) {
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _log = log;
        _timeService = timeService;
        _liveBackground = liveBackground;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IUiScreen :: START :: */

    public void OnEnter(ICompositor compositor) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _fullRedrawNeeded = true;
        _lastYear = -1;
        _lastMonth = -1;
        _lastDay = -1;
        _lastHour = -1;
        _lastMinute = -1;

        ApplyBackground(compositor);
        compositor.InvalidateAll();
        _log?.Info("LockScreen", "Entered LockScreen.");
    }

    public void OnExit() {
        _compositor = null;
        _log?.Info("LockScreen", "Exited LockScreen.");
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        if (input.Keys.Count > 0 || input.LeftJustPressed) {
            return new UiTransitionRequest(UiTransitionIntent.ShowLogin, "User dismissed LockScreen");
        }

        if (_isLiveBackground && _compositor is not null) {
            if (_liveBackground is not null && _liveBackground.Tick(localNow, _compositor)) {
                _fullRedrawNeeded = true;
            }
        }

        if (HasDisplayedClockChanged(localNow)) {
            _lastYear = localNow.Year;
            _lastMonth = localNow.Month;
            _lastDay = localNow.Day;
            _lastHour = localNow.Hour;
            _lastMinute = localNow.Minute;
            _lastUse24Hour = _timeService?.Use24HourClock ?? false;
            _timeText = _timeService is not null
                ? _timeService.FormatTime(localNow, includeSeconds: false)
                : FallbackAssets.FormatTimeHm(localNow);
            _dateText = FallbackAssets.FormatLockDate(localNow);

            if (_compositor is not null) {
                LockScreenLayout layout = LockScreenLayout.Create(_compositor.Width, _compositor.Height, _compositor.ScalePercent);
                _compositor.Invalidate(layout.ClockAreaRect);
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        LockScreenLayout layout = LockScreenLayout.Create(compositor.Width, compositor.Height, compositor.ScalePercent);
        int shadowOffset = Math.Max(2, UiScaling.Scale(2, layout.ScalePercent));

        if (_fullRedrawNeeded) {
            compositor.DrawBackground(layout.ScreenBounds);
            DrawShadowedText(
                compositor,
                UnlockHintText,
                layout.HintRect.X,
                layout.HintRect.Y,
                layout.HintFontSize,
                shadowOffset,
                FallbackAssets.TextSecondaryArgb
            );
            _fullRedrawNeeded = false;
        } else {
            compositor.DrawBackground(layout.ClockAreaRect);
        }

        DrawShadowedText(
            compositor,
            _timeText,
            layout.ClockRect.X,
            layout.ClockRect.Y,
            layout.ClockFontSize,
            shadowOffset,
            FallbackAssets.TextPrimaryArgb
        );

        DrawShadowedText(
            compositor,
            _dateText,
            layout.DateRect.X,
            layout.DateRect.Y,
            layout.DateFontSize,
            shadowOffset,
            FallbackAssets.TextPrimaryArgb
        );
    }

    /* :: :: IUiScreen :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private void ApplyBackground(ICompositor compositor) {
        BackgroundSettings settings = _assetService.GetLockScreenBackgroundSettings();
        DateTime localNow = _timeService?.GetLocalNow() ?? DateTime.UtcNow;

        if (_liveBackground is not null
            && _liveBackground.ConfigureForScreen(settings, isLockedOrLogin: true, localNow, _assetService, compositor, tintOverlayArgb: 0)) {
            _isLiveBackground = true;
            return;
        }
        _isLiveBackground = false;

        uint fallbackColor = settings.SolidColorArgb != 0
            ? settings.SolidColorArgb
            : FallbackAssets.LockBackgroundArgb;

        if (settings.Mode == BackgroundMode.Image && !string.IsNullOrWhiteSpace(settings.WallpaperPath)) {
            AssetLoadResult asset = _assetService.LoadWallpaperImage(UiAssetKind.LockWallpaper, settings.WallpaperPath);
            if (SharedCompositor.TryDecodeAssetImage(asset, out int[] pixels, out int width, out int height, _log)) {
                compositor.SetWallpaper(pixels, width, height);
                return;
            }
            _log?.Info("LockScreen", $"Using solid color fallback for LockScreen: {asset.DiagnosticMessage}");
        }

        compositor.SetSolidBackground(fallbackColor);
    }

    private bool HasDisplayedClockChanged(DateTime localNow) {
        bool use24Hour = _timeService?.Use24HourClock ?? false;
        return use24Hour != _lastUse24Hour
            || localNow.Minute != _lastMinute
            || localNow.Hour != _lastHour
            || localNow.Day != _lastDay
            || localNow.Month != _lastMonth
            || localNow.Year != _lastYear;
    }

    private static void DrawShadowedText(
        ICompositor compositor,
        string text,
        int x,
        int y,
        int fontSize,
        int shadowOffset,
        uint colorArgb
    ) {
        compositor.DrawText(text, x + shadowOffset, y + shadowOffset, fontSize, FallbackAssets.TextShadowArgb);
        compositor.DrawText(text, x, y, fontSize, colorArgb);
    }

    /* :: :: Helpers :: END :: */
}