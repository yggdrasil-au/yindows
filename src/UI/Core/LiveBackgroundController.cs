#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

/// <summary>
/// Shared live/dynamic background coordinator owned by UiSessionHost.
/// Keeps LockScreen, LoginScreen, and Desktop completely isolated while sharing
/// one reusable pixel buffer, easing state, and loaded Tier 2 / Tier 3 pack cache.
/// </summary>
public sealed class LiveBackgroundController {
    /* :: :: Fields :: START :: */

    private readonly IKernelLog? _log;
    private readonly LiveBackgroundSessionState _state = new();
    private readonly int[] _proceduralBuffer = new int[LiveBackgroundRenderer.DefaultRenderWidth * LiveBackgroundRenderer.DefaultRenderHeight];

    private IAssetService? _assetService;
    private BackgroundSettings? _activeSettings;
    private uint _tintOverlayArgb;
    private bool _isActive;

    // Tier 2 disk manifest cache
    private string? _loadedDynamicPackId;
    private List<DynamicKeyframeRef>? _dynamicKeyframes;
    private string? _cachedKeyPathA;
    private int[]? _cachedKeyPixelsA;
    private int _cachedKeyWidthA;
    private int _cachedKeyHeightA;
    private string? _cachedKeyPathB;
    private int[]? _cachedKeyPixelsB;
    private int _cachedKeyWidthB;
    private int _cachedKeyHeightB;
    private int[]? _dynamicBlendBuffer;

    // Tier 3 .ybg loop cache
    private string? _loadedYbgPackId;
    private YbgLoopContainer? _ybgLoop;
    private int[]? _ybgFrameBuffer;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public LiveBackgroundController(IKernelLog? log = null) {
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public LiveBackgroundSessionState State => _state;
    public bool IsActive => _isActive;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Public API :: START :: */

    public bool ConfigureForScreen(
        BackgroundSettings settings,
        bool isLockedOrLogin,
        DateTime localNow,
        IAssetService assetService,
        ICompositor compositor,
        uint tintOverlayArgb = 0,
        bool forcePreviewSettle = false
    ) {
        _assetService = assetService;
        _activeSettings = settings;
        _tintOverlayArgb = tintOverlayArgb;

        if (settings.Mode != BackgroundMode.LiveAnimated && settings.Mode != BackgroundMode.DynamicTimeOfDay) {
            _isActive = false;
            return false;
        }

        _isActive = true;
        string packId = string.IsNullOrWhiteSpace(settings.LivePackId)
            ? (settings.Mode == BackgroundMode.DynamicTimeOfDay ? "procedural.solar" : "procedural.aurora")
            : settings.LivePackId.Trim();

        if (isLockedOrLogin) {
            _state.EnterLockedOrLogin(packId, settings.Mode, localNow);
        } else {
            _state.EnterDesktop(packId, settings.Mode, settings.DesktopBehavior, localNow, forcePreviewSettle);
        }

        PrepareDiskPackIfNeeded(packId, settings.Mode, assetService);

        _state.Advance(localNow, settings.TargetFps, isDesktopOccluded: false);
        RenderCurrentFrame(localNow, compositor);
        return true;
    }

    public bool Tick(DateTime localNow, ICompositor compositor, bool isDesktopOccluded = false) {
        if (!_isActive || _activeSettings is null) {
            return false;
        }

        bool shouldRender = _state.Advance(localNow, _activeSettings.TargetFps, isDesktopOccluded);
        if (!shouldRender) {
            return false;
        }

        RenderCurrentFrame(localNow, compositor);
        return true;
    }

    /* :: :: Public API :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderCurrentFrame(DateTime localNow, ICompositor compositor) {
        string packId = _state.ActivePackId;

        if (_state.ActiveMode == BackgroundMode.DynamicTimeOfDay
            && _dynamicKeyframes is { Count: > 0 }
            && string.Equals(_loadedDynamicPackId, packId, StringComparison.OrdinalIgnoreCase)
            && TryRenderDynamicDiskFrame(localNow, compositor)) {
            return;
        }

        if (_ybgLoop is not null
            && _ybgFrameBuffer is not null
            && string.Equals(_loadedYbgPackId, packId, StringComparison.OrdinalIgnoreCase)) {
            int frameIdx = (int)(_state.PhaseSeconds * _ybgLoop.Fps);
            if (_ybgLoop.DecodeFrame(frameIdx, _ybgFrameBuffer)) {
                compositor.SetDynamicWallpaperFrame(_ybgFrameBuffer, _ybgLoop.Width, _ybgLoop.Height, _tintOverlayArgb);
                return;
            }
        }

        string proceduralId = packId;
        if (_state.ActiveMode == BackgroundMode.DynamicTimeOfDay && !packId.StartsWith("procedural.", StringComparison.OrdinalIgnoreCase)) {
            proceduralId = "procedural.solar";
        } else if (!packId.StartsWith("procedural.", StringComparison.OrdinalIgnoreCase)) {
            proceduralId = "procedural.aurora";
        }

        double localHour24 = LiveBackgroundSessionState.ComputeLocalHour24(localNow);
        LiveBackgroundRenderer.RenderProcedural(
            proceduralId,
            _state.PhaseSeconds,
            localHour24,
            _proceduralBuffer,
            LiveBackgroundRenderer.DefaultRenderWidth,
            LiveBackgroundRenderer.DefaultRenderHeight
        );
        compositor.SetDynamicWallpaperFrame(
            _proceduralBuffer,
            LiveBackgroundRenderer.DefaultRenderWidth,
            LiveBackgroundRenderer.DefaultRenderHeight,
            _tintOverlayArgb
        );
    }

    private void PrepareDiskPackIfNeeded(string packId, BackgroundMode mode, IAssetService assetService) {
        if (packId.StartsWith("procedural.", StringComparison.OrdinalIgnoreCase)) {
            return;
        }

        if (packId.StartsWith("ybg.", StringComparison.OrdinalIgnoreCase) && mode == BackgroundMode.LiveAnimated) {
            if (string.Equals(_loadedYbgPackId, packId, StringComparison.OrdinalIgnoreCase) && _ybgLoop is not null) {
                return;
            }

            _loadedYbgPackId = packId;
            _ybgLoop = null;
            _ybgFrameBuffer = null;

            string? path = FindPackPath(assetService, packId);
            if (string.IsNullOrWhiteSpace(path)) {
                _log?.Warning("LiveBg", $"Live .ybg pack '{packId}' not found; falling back to procedural.aurora.");
                return;
            }

            if (!assetService.TryReadBinaryAsset(path, YbgLoopContainer.MaxFileBytes, out byte[] bytes, out string readErr)) {
                _log?.Warning("LiveBg", $"Failed reading .ybg pack '{path}': {readErr}; falling back to procedural.aurora.");
                return;
            }

            if (!YbgLoopContainer.TryParse(bytes, out YbgLoopContainer? parsed, out string parseErr) || parsed is null) {
                _log?.Warning("LiveBg", $"Rejected .ybg pack '{path}': {parseErr}; falling back to procedural.aurora.");
                return;
            }

            _ybgLoop = parsed;
            _ybgFrameBuffer = new int[parsed.Width * parsed.Height];
            _log?.Info("LiveBg", $"Loaded .ybg loop '{packId}' ({parsed.Width}x{parsed.Height}, {parsed.FrameCount} frames @ {parsed.Fps} FPS).");
            return;
        }

        if (packId.StartsWith("dynamic.", StringComparison.OrdinalIgnoreCase) && mode == BackgroundMode.DynamicTimeOfDay) {
            if (string.Equals(_loadedDynamicPackId, packId, StringComparison.OrdinalIgnoreCase) && _dynamicKeyframes is not null) {
                return;
            }

            _loadedDynamicPackId = packId;
            _dynamicKeyframes = null;
            _cachedKeyPathA = null;
            _cachedKeyPixelsA = null;
            _cachedKeyPathB = null;
            _cachedKeyPixelsB = null;

            string? manifestPath = FindPackPath(assetService, packId);
            if (string.IsNullOrWhiteSpace(manifestPath) || !assetService.TryReadTextAsset(manifestPath, out string manifestText)) {
                _log?.Warning("LiveBg", $"Dynamic pack manifest '{packId}' unavailable; falling back to procedural.solar.");
                return;
            }

            if (!LiveBackgroundRenderer.TryParseDynamicManifest(manifestText, out List<DynamicKeyframeRef> keyframes)) {
                _log?.Warning("LiveBg", $"Dynamic pack manifest '{manifestPath}' contained no valid keyframes; falling back to procedural.solar.");
                return;
            }

            string baseDir = manifestPath.Replace('/', '\\');
            int slash = baseDir.LastIndexOf('\\');
            string dirPrefix = slash >= 0 ? baseDir.Substring(0, slash + 1) : string.Empty;
            for (int i = 0; i < keyframes.Count; i++) {
                string rel = keyframes[i].RelativePath.Replace('/', '\\').TrimStart('\\');
                keyframes[i] = new DynamicKeyframeRef(keyframes[i].Hour, dirPrefix + rel);
            }

            _dynamicKeyframes = keyframes;
            _log?.Info("LiveBg", $"Loaded dynamic pack '{packId}' ({keyframes.Count} keyframes).");
        }
    }

    private bool TryRenderDynamicDiskFrame(DateTime localNow, ICompositor compositor) {
        if (_assetService is null || _dynamicKeyframes is null || _dynamicKeyframes.Count == 0) {
            return false;
        }

        double h = LiveBackgroundSessionState.ComputeLocalHour24(localNow) % 24.0;
        List<DynamicKeyframeRef> frames = _dynamicKeyframes;
        DynamicKeyframeRef kfA = frames[frames.Count - 1];
        DynamicKeyframeRef kfB = frames[0];
        double span = (24.0 - kfA.Hour) + kfB.Hour;
        double offset = h >= kfA.Hour ? h - kfA.Hour : (24.0 - kfA.Hour) + h;

        for (int i = 0; i < frames.Count - 1; i++) {
            if (h >= frames[i].Hour && h < frames[i + 1].Hour) {
                kfA = frames[i];
                kfB = frames[i + 1];
                span = Math.Max(0.001, kfB.Hour - kfA.Hour);
                offset = h - kfA.Hour;
                break;
            }
        }

        int weight256 = Math.Clamp((int)((offset * 256.0) / span), 0, 256);
        if (!TryLoadCachedKeyframe(kfA.RelativePath, slotA: true, out int[] pixA, out int wA, out int hA)) {
            return false;
        }
        if (string.Equals(kfA.RelativePath, kfB.RelativePath, StringComparison.OrdinalIgnoreCase)
            || weight256 <= 2
            || !TryLoadCachedKeyframe(kfB.RelativePath, slotA: false, out int[] pixB, out int wB, out int hB)
            || wA != wB
            || hA != hB) {
            compositor.SetDynamicWallpaperFrame(pixA, wA, hA, _tintOverlayArgb);
            return true;
        }

        int len = wA * hA;
        if (_dynamicBlendBuffer is null || _dynamicBlendBuffer.Length != len) {
            _dynamicBlendBuffer = new int[len];
        }
        LiveBackgroundRenderer.BlendFrames(pixA, pixB, weight256, _dynamicBlendBuffer);
        compositor.SetDynamicWallpaperFrame(_dynamicBlendBuffer, wA, hA, _tintOverlayArgb);
        return true;
    }

    private bool TryLoadCachedKeyframe(string path, bool slotA, out int[] pixels, out int width, out int height) {
        if (slotA && _cachedKeyPixelsA is not null && string.Equals(_cachedKeyPathA, path, StringComparison.OrdinalIgnoreCase)) {
            pixels = _cachedKeyPixelsA;
            width = _cachedKeyWidthA;
            height = _cachedKeyHeightA;
            return true;
        }
        if (!slotA && _cachedKeyPixelsB is not null && string.Equals(_cachedKeyPathB, path, StringComparison.OrdinalIgnoreCase)) {
            pixels = _cachedKeyPixelsB;
            width = _cachedKeyWidthB;
            height = _cachedKeyHeightB;
            return true;
        }

        pixels = Array.Empty<int>();
        width = 0;
        height = 0;
        if (_assetService is null) {
            return false;
        }

        AssetLoadResult asset = _assetService.LoadWallpaperImage(
            _state.IsLockedOrLogin ? UiAssetKind.LockWallpaper : UiAssetKind.DesktopWallpaper,
            path
        );
        if (!SharedCompositor.TryDecodeAssetImage(asset, out pixels, out width, out height, _log)) {
            return false;
        }

        if (slotA) {
            _cachedKeyPathA = path;
            _cachedKeyPixelsA = pixels;
            _cachedKeyWidthA = width;
            _cachedKeyHeightA = height;
        } else {
            _cachedKeyPathB = path;
            _cachedKeyPixelsB = pixels;
            _cachedKeyWidthB = width;
            _cachedKeyHeightB = height;
        }
        return true;
    }

    private static string? FindPackPath(IAssetService assetService, string packId) {
        IReadOnlyList<LiveBackgroundPackInfo> packs = assetService.GetAvailableLiveBackgrounds();
        for (int i = 0; i < packs.Count; i++) {
            if (string.Equals(packs[i].Id, packId, StringComparison.OrdinalIgnoreCase)) {
                return packs[i].FilePath;
            }
        }
        return null;
    }

    /* :: :: Rendering Helpers :: END :: */
}
