#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Cosmos.Kernel.System.Graphics;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Assets;

public sealed class AssetService : IAssetService {
    public const long MaxAssetFileBytes = 16L * 1024L * 1024L;
    public const int MaxImageWidth = 3840;
    public const int MaxImageHeight = 2160;
    public const uint DefaultDesktopColorArgb = 0xFF005A9Eu;
    public const uint DefaultLockColorArgb = 0xFF004275u;

    private const string LogSource = "AssetService";
    private const int PngHeaderLength = 24;

    private readonly IRegistryService _registry;
    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly IKernelLog? _log;
    private readonly ILiveAssetProvider? _liveAssets;
    private readonly ISessionManager? _sessionManager;

    private AssetLoadResult? _cachedFont;
    private AssetLoadResult? _cachedBootSpinnerFont;
    private AssetLoadResult? _cachedCursor;
    private AssetLoadResult? _cachedStartLogo;
    private string? _cachedLockWallpaperPath;
    private AssetLoadResult? _cachedLockWallpaper;
    private string? _cachedDesktopWallpaperPath;
    private AssetLoadResult? _cachedDesktopWallpaper;

    /* :: :: Constructors :: START :: */

    public AssetService(
        IRegistryService registry,
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        IKernelLog? log = null,
        ILiveAssetProvider? liveAssets = null,
        ISessionManager? sessionManager = null
    ) {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log;
        _liveAssets = liveAssets;
        _sessionManager = sessionManager;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Background Settings :: START :: */

    public BackgroundSettings GetDesktopBackgroundSettings() {
        string? userPrefix = GetActiveUserDesktopKeyPrefix();
        return ReadBackgroundSettings(
            userPrefix is not null ? userPrefix + "BackgroundMode" : OsRegistryKeys.DesktopBackgroundMode,
            userPrefix is not null ? userPrefix + "BackgroundColor" : OsRegistryKeys.DesktopBackgroundColor,
            userPrefix is not null ? userPrefix + "WallpaperPath" : OsRegistryKeys.DesktopWallpaperPath,
            userPrefix is not null ? userPrefix + "LivePackId" : OsRegistryKeys.DesktopLivePackId,
            DefaultDesktopColorArgb,
            OsPaths.DesktopWallpaperPath,
            OsRegistryKeys.DesktopBackgroundMode,
            OsRegistryKeys.DesktopBackgroundColor,
            OsRegistryKeys.DesktopWallpaperPath,
            OsRegistryKeys.DesktopLivePackId
        );
    }

    public BackgroundSettings GetLockScreenBackgroundSettings() {
        return ReadBackgroundSettings(
            OsRegistryKeys.LockBackgroundMode,
            OsRegistryKeys.LockBackgroundColor,
            OsRegistryKeys.LockWallpaperPath,
            OsRegistryKeys.LockLivePackId,
            DefaultLockColorArgb,
            OsPaths.LockWallpaperPath
        );
    }

    public bool SetDesktopBackgroundImage(string path, out string error) {
        _cachedDesktopWallpaperPath = null;
        _cachedDesktopWallpaper = null;
        string? userPrefix = GetActiveUserDesktopKeyPrefix();
        string targetName = userPrefix is not null ? $"desktop ({GetActiveAccountIdForLog()})" : "desktop";
        return SetBackgroundImage(
            userPrefix is not null ? userPrefix + "BackgroundMode" : OsRegistryKeys.DesktopBackgroundMode,
            userPrefix is not null ? userPrefix + "WallpaperPath" : OsRegistryKeys.DesktopWallpaperPath,
            path,
            targetName,
            out error
        );
    }

    public bool SetDesktopBackgroundColor(string hexColor, out string error) {
        _cachedDesktopWallpaperPath = null;
        _cachedDesktopWallpaper = null;
        string? userPrefix = GetActiveUserDesktopKeyPrefix();
        string targetName = userPrefix is not null ? $"desktop ({GetActiveAccountIdForLog()})" : "desktop";
        return SetBackgroundColor(
            userPrefix is not null ? userPrefix + "BackgroundMode" : OsRegistryKeys.DesktopBackgroundMode,
            userPrefix is not null ? userPrefix + "BackgroundColor" : OsRegistryKeys.DesktopBackgroundColor,
            hexColor,
            targetName,
            out error
        );
    }

    public bool SetLockBackgroundImage(string path, out string error) {
        _cachedLockWallpaperPath = null;
        _cachedLockWallpaper = null;
        return SetBackgroundImage(
            OsRegistryKeys.LockBackgroundMode,
            OsRegistryKeys.LockWallpaperPath,
            path,
            "lock",
            out error
        );
    }

    public bool SetLockBackgroundColor(string hexColor, out string error) {
        _cachedLockWallpaperPath = null;
        _cachedLockWallpaper = null;
        return SetBackgroundColor(
            OsRegistryKeys.LockBackgroundMode,
            OsRegistryKeys.LockBackgroundColor,
            hexColor,
            "lock",
            out error
        );
    }

    public bool SetDesktopLiveBackground(string packId, BackgroundMode mode, out string error) {
        _cachedDesktopWallpaperPath = null;
        _cachedDesktopWallpaper = null;
        string? userPrefix = GetActiveUserDesktopKeyPrefix();
        string targetName = userPrefix is not null ? $"desktop ({GetActiveAccountIdForLog()})" : "desktop";
        return SetLiveBackground(
            userPrefix is not null ? userPrefix + "BackgroundMode" : OsRegistryKeys.DesktopBackgroundMode,
            userPrefix is not null ? userPrefix + "LivePackId" : OsRegistryKeys.DesktopLivePackId,
            packId,
            mode,
            targetName,
            out error
        );
    }

    public bool SetLockLiveBackground(string packId, BackgroundMode mode, out string error) {
        _cachedLockWallpaperPath = null;
        _cachedLockWallpaper = null;
        return SetLiveBackground(
            OsRegistryKeys.LockBackgroundMode,
            OsRegistryKeys.LockLivePackId,
            packId,
            mode,
            "lock",
            out error
        );
    }

    public bool SetLiveDesktopBehavior(LiveDesktopBehavior behavior, out string error) {
        string value = behavior == LiveDesktopBehavior.AlwaysAnimate ? "AlwaysAnimate" : "SettleOnUnlock";
        _registry.SetString(OsRegistryKeys.LiveDesktopBehavior, value);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Updated live desktop behavior to '{value}' in memory, but failed to persist registry.");
        } else {
            _log?.Info(LogSource, $"Set live desktop behavior to '{value}'.");
        }
        error = string.Empty;
        return true;
    }

    public bool SetLiveTargetFps(int fps, out string error) {
        int clamped = Math.Clamp(fps, 5, 30);
        _registry.SetInt(OsRegistryKeys.LiveTargetFps, clamped);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Updated live target FPS to {clamped} in memory, but failed to persist registry.");
        } else {
            _log?.Info(LogSource, $"Set live target FPS to {clamped}.");
        }
        error = string.Empty;
        return true;
    }

    public IReadOnlyList<LiveBackgroundPackInfo> GetAvailableLiveBackgrounds() {
        List<LiveBackgroundPackInfo> packs = new() {
            new LiveBackgroundPackInfo("procedural.aurora", "Northern Aurora", LiveBackgroundKind.ProceduralLive),
            new LiveBackgroundPackInfo("procedural.ocean", "Pacific Drift", LiveBackgroundKind.ProceduralLive),
            new LiveBackgroundPackInfo("procedural.cosmos", "Deep Starfield", LiveBackgroundKind.ProceduralLive),
            new LiveBackgroundPackInfo("procedural.solar", "Dynamic Horizon", LiveBackgroundKind.DynamicTimeOfDay),
        };

        if (!_volumeService.HasSystemVolume) {
            return packs;
        }

        try {
            string dynamicDir = ResolveSystemAssetPath(OsPaths.DynamicWallpapersDirectory);
            if (_fileSystem.DirectoryExists(dynamicDir)) {
                string[] subDirs = _fileSystem.GetDirectories(dynamicDir);
                for (int i = 0; i < subDirs.Length; i++) {
                    string folder = subDirs[i];
                    string manifestPath = folder.TrimEnd('\\', '/') + @"\manifest.txt";
                    if (_fileSystem.FileExists(manifestPath)) {
                        string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
                        if (!string.IsNullOrWhiteSpace(name)) {
                            packs.Add(new LiveBackgroundPackInfo(
                                $"dynamic.{name}",
                                name,
                                LiveBackgroundKind.DynamicTimeOfDay,
                                manifestPath
                            ));
                        }
                    }
                }
            }
        } catch (IOException ex) {
            _log?.Warning(LogSource, $"Failed enumerating dynamic wallpapers: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning(LogSource, $"Access denied enumerating dynamic wallpapers: {ex.Message}");
        }

        try {
            string liveDir = ResolveSystemAssetPath(OsPaths.LiveWallpapersDirectory);
            if (_fileSystem.DirectoryExists(liveDir)) {
                string[] files = _fileSystem.GetFiles(liveDir, "*.ybg");
                for (int i = 0; i < files.Length; i++) {
                    string file = files[i];
                    string stem = Path.GetFileNameWithoutExtension(file);
                    if (!string.IsNullOrWhiteSpace(stem)) {
                        packs.Add(new LiveBackgroundPackInfo(
                            $"ybg.{stem}",
                            stem,
                            LiveBackgroundKind.YbgLoop,
                            file
                        ));
                    }
                }
            }
        } catch (IOException ex) {
            _log?.Warning(LogSource, $"Failed enumerating live .ybg wallpapers: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning(LogSource, $"Access denied enumerating live .ybg wallpapers: {ex.Message}");
        }

        return packs;
    }

    public bool TryReadTextAsset(string path, out string content) {
        content = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) {
            return false;
        }

        string trimmed = path.Trim();
        if (_volumeService.HasSystemVolume) {
            string resolved = ResolveSystemAssetPath(trimmed);
            try {
                if (_fileSystem.FileExists(resolved)) {
                    long len = _fileSystem.GetFileLength(resolved);
                    if (len > 0 && len <= 128 * 1024) {
                        content = _fileSystem.ReadAllText(resolved);
                        return true;
                    }
                }
            } catch (IOException ex) {
                _log?.Warning(LogSource, $"I/O error reading text asset '{resolved}': {ex.Message}");
            } catch (UnauthorizedAccessException ex) {
                _log?.Warning(LogSource, $"Access denied reading text asset '{resolved}': {ex.Message}");
            }
        }

        string relPath = ExtractRelativeAssetPath(trimmed);
        if (_liveAssets is not null && relPath.Length > 0 && _liveAssets.TryReadAsset(relPath, out byte[] liveBytes) && liveBytes.Length > 0 && liveBytes.Length <= 128 * 1024) {
            content = System.Text.Encoding.UTF8.GetString(liveBytes);
            return true;
        }

        return false;
    }

    public bool TryReadBinaryAsset(string path, long maxBytes, out byte[] bytes, out string error) {
        bytes = Array.Empty<byte>();
        error = string.Empty;
        if (!_volumeService.HasSystemVolume) {
            error = "No system volume mounted.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(path)) {
            error = "Asset path is empty.";
            return false;
        }

        long limit = maxBytes > 0 ? Math.Min(maxBytes, MaxAssetFileBytes) : MaxAssetFileBytes;
        string resolved = ResolveSystemAssetPath(path.Trim());
        try {
            if (!_fileSystem.FileExists(resolved)) {
                error = $"Asset '{resolved}' not found.";
                return false;
            }
            long len = _fileSystem.GetFileLength(resolved);
            if (len <= 0 || len > limit) {
                error = $"Asset '{resolved}' size ({len} bytes) outside allowed range (1..{limit}).";
                return false;
            }
            bytes = _fileSystem.ReadAllBytes(resolved);
            return true;
        } catch (IOException ex) {
            error = ex.Message;
            _log?.Warning(LogSource, $"I/O error reading binary asset '{resolved}': {ex.Message}");
            return false;
        } catch (UnauthorizedAccessException ex) {
            error = ex.Message;
            _log?.Warning(LogSource, $"Access denied reading binary asset '{resolved}': {ex.Message}");
            return false;
        }
    }

    /* :: :: Background Settings :: END :: */
    // //
    /* :: :: Asset Loading :: START :: */

    public AssetLoadResult LoadFontBytes() {
        return LoadFontAssetInternal(UiAssetKind.Font, OsPaths.FontPath, "UI", ref _cachedFont);
    }

    public AssetLoadResult LoadBootSpinnerFontBytes() {
        return LoadFontAssetInternal(UiAssetKind.BootSpinnerFont, OsPaths.BootSpinnerFontPath, "boot spinner", ref _cachedBootSpinnerFont);
    }

    private AssetLoadResult LoadFontAssetInternal(
        UiAssetKind kind,
        string canonicalPath,
        string label,
        ref AssetLoadResult? cacheSlot
    ) {
        if (cacheSlot is not null) {
            return cacheSlot;
        }

        string fontPath = ResolveSystemAssetPath(canonicalPath);
        if (!_volumeService.HasSystemVolume) {
            if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveNoVol)) {
                cacheSlot = liveNoVol;
                return liveNoVol;
            }
            return Fallback(kind, fontPath, $"No system volume mounted; using built-in {label} fallback.");
        }

        try {
            if (!_fileSystem.FileExists(fontPath)) {
                if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveMissing)) {
                    cacheSlot = liveMissing;
                    return liveMissing;
                }
                _log?.Info(LogSource, $"Font '{fontPath}' not found; using {label} fallback.");
                cacheSlot = Fallback(kind, fontPath, "Font file not found on disk.");
                return cacheSlot;
            }

            long length = _fileSystem.GetFileLength(fontPath);
            if (length <= 0 || length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' size ({length} bytes) exceeds limits (1..{MaxAssetFileBytes}).";
                _log?.Warning(LogSource, msg);
                if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveSize)) {
                    cacheSlot = liveSize;
                    return liveSize;
                }
                return Fallback(kind, fontPath, msg);
            }

            byte[] bytes = _fileSystem.ReadAllBytes(fontPath);
            if (bytes.Length < 12 || bytes.Length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' payload length ({bytes.Length} bytes) is invalid.";
                _log?.Warning(LogSource, msg);
                if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveLen)) {
                    cacheSlot = liveLen;
                    return liveLen;
                }
                return Fallback(kind, fontPath, msg);
            }

            _log?.Info(LogSource, $"Loaded {label} font '{fontPath}' ({bytes.Length} bytes).");
            cacheSlot = new AssetLoadResult(kind, true, fontPath, bytes, 0, 0, null, $"Loaded {label} TrueType font from disk.");
            return cacheSlot;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error loading {label} font '{fontPath}': {exception.Message}");
            if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveIo)) {
                return liveIo;
            }
            return Fallback(kind, fontPath, exception.Message);
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied loading {label} font '{fontPath}': {exception.Message}");
            if (TryLoadLiveFontAsset(kind, canonicalPath, label, out AssetLoadResult liveAccess)) {
                return liveAccess;
            }
            return Fallback(kind, fontPath, exception.Message);
        }
    }

    public AssetLoadResult LoadCursorImage() {
        if (_cachedCursor is not null) {
            return _cachedCursor;
        }

        AssetLoadResult result = LoadPngAsset(UiAssetKind.Cursor, ResolveSystemAssetPath(OsPaths.CursorPath));
        if (_volumeService.HasSystemVolume || result.LoadedFromDisk) {
            _cachedCursor = result;
        }
        return result;
    }

    public AssetLoadResult LoadStartLogoImage() {
        if (_cachedStartLogo is not null) {
            return _cachedStartLogo;
        }

        AssetLoadResult result = LoadPngAsset(UiAssetKind.StartLogo, ResolveSystemAssetPath(OsPaths.StartLogoPath));
        if (_volumeService.HasSystemVolume || result.LoadedFromDisk) {
            _cachedStartLogo = result;
        }
        return result;
    }

    public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return Fallback(kind, string.Empty, "Wallpaper path is empty.");
        }

        string resolvedPath = ResolveSystemAssetPath(path.Trim());
        if (kind == UiAssetKind.LockWallpaper &&
            _cachedLockWallpaper is not null &&
            string.Equals(_cachedLockWallpaperPath, resolvedPath, StringComparison.OrdinalIgnoreCase)) {
            return _cachedLockWallpaper;
        }
        if (kind == UiAssetKind.DesktopWallpaper &&
            _cachedDesktopWallpaper is not null &&
            string.Equals(_cachedDesktopWallpaperPath, resolvedPath, StringComparison.OrdinalIgnoreCase)) {
            return _cachedDesktopWallpaper;
        }

        AssetLoadResult result = LoadPngAsset(kind, resolvedPath);
        if (result.LoadedFromDisk) {
            if (kind == UiAssetKind.LockWallpaper) {
                _cachedLockWallpaperPath = resolvedPath;
                _cachedLockWallpaper = result;
            } else if (kind == UiAssetKind.DesktopWallpaper) {
                _cachedDesktopWallpaperPath = resolvedPath;
                _cachedDesktopWallpaper = result;
            }
        }
        return result;
    }

    /* :: :: Asset Loading :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private bool TryLoadLiveFontAsset(UiAssetKind kind, string canonicalPath, string label, out AssetLoadResult result) {
        string relPath = ExtractRelativeAssetPath(canonicalPath);
        if (_liveAssets is not null && _liveAssets.TryReadAsset(relPath, out byte[] bytes) && bytes.Length >= 12) {
            string liveUri = $"live://{relPath.Replace('\\', '/')}";
            _log?.Info(LogSource, $"Loaded {label} font '{liveUri}' from Live ISO backup ({bytes.Length} bytes).");
            result = new AssetLoadResult(kind, true, liveUri, bytes, 0, 0, null, $"Loaded {label} TrueType font from Live ISO backup.");
            return true;
        }

        result = Fallback(kind, canonicalPath, $"Live backup {label} font unavailable.");
        return false;
    }

    private bool TryLoadLivePng(UiAssetKind kind, string diskPath, out AssetLoadResult result) {
        string relPath = ExtractRelativeAssetPath(diskPath);
        if (_liveAssets is not null && relPath.Length > 0 && _liveAssets.TryReadAsset(relPath, out byte[] liveBytes)) {
            string liveUri = $"live://{relPath.Replace('\\', '/')}";
            if (TryDecodePngPayload(kind, liveUri, liveBytes, out result)) {
                return true;
            }
        }

        result = Fallback(kind, diskPath, "Live backup image unavailable.");
        return false;
    }

    private static string ExtractRelativeAssetPath(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return string.Empty;
        }
        string trimmed = path.Trim().Replace('/', '\\');
        int colonIdx = trimmed.IndexOf(':');
        if (colonIdx >= 0 && colonIdx + 1 < trimmed.Length) {
            trimmed = trimmed.Substring(colonIdx + 1);
        }
        return trimmed.TrimStart('\\');
    }

    private AssetLoadResult LoadPngAsset(UiAssetKind kind, string path) {
        if (!_volumeService.HasSystemVolume) {
            if (TryLoadLivePng(kind, path, out AssetLoadResult liveNoVol)) {
                return liveNoVol;
            }
            return Fallback(kind, path, "No system volume mounted; using fallback visual.");
        }

        try {
            if (!_fileSystem.FileExists(path)) {
                if (TryLoadLivePng(kind, path, out AssetLoadResult liveMissing)) {
                    return liveMissing;
                }
                _log?.Info(LogSource, $"Asset '{path}' ({kind}) not found; using fallback visual.");
                return Fallback(kind, path, "Asset file not found on disk.");
            }

            long length = _fileSystem.GetFileLength(path);
            if (length < PngHeaderLength || length > MaxAssetFileBytes) {
                string msg = $"Asset '{path}' size ({length} bytes) outside allowed range ({PngHeaderLength}..{MaxAssetFileBytes}).";
                _log?.Warning(LogSource, msg);
                return TryLoadLivePng(kind, path, out AssetLoadResult liveSize) ? liveSize : Fallback(kind, path, msg);
            }

            byte[] header = _fileSystem.ReadHeaderBytes(path, PngHeaderLength);
            if (!TryValidatePngHeader(header, out _, out _, out string headerError)) {
                _log?.Warning(LogSource, $"Rejected PNG '{path}': {headerError}");
                return TryLoadLivePng(kind, path, out AssetLoadResult liveHeader) ? liveHeader : Fallback(kind, path, headerError);
            }

            byte[] bytes = _fileSystem.ReadAllBytes(path);
            if (TryDecodePngPayload(kind, path, bytes, out AssetLoadResult diskResult)) {
                return diskResult;
            }
            return TryLoadLivePng(kind, path, out AssetLoadResult liveDecode) ? liveDecode : diskResult;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error loading PNG '{path}': {exception.Message}");
            return TryLoadLivePng(kind, path, out AssetLoadResult liveIo) ? liveIo : Fallback(kind, path, exception.Message);
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied loading PNG '{path}': {exception.Message}");
            return TryLoadLivePng(kind, path, out AssetLoadResult liveAccess) ? liveAccess : Fallback(kind, path, exception.Message);
        }
    }

    private bool TryDecodePngPayload(UiAssetKind kind, string sourcePath, byte[] bytes, out AssetLoadResult result) {
        if (bytes.Length < PngHeaderLength || bytes.Length > MaxAssetFileBytes) {
            string msg = $"Asset '{sourcePath}' byte length ({bytes.Length}) exceeds safety limit.";
            _log?.Warning(LogSource, msg);
            result = Fallback(kind, sourcePath, msg);
            return false;
        }

        if (!TryValidatePngHeader(bytes, out int headerWidth, out int headerHeight, out string headerError)) {
            _log?.Warning(LogSource, $"Rejected PNG '{sourcePath}': {headerError}");
            result = Fallback(kind, sourcePath, headerError);
            return false;
        }

        try {
            Png decoded = new(bytes);
            if (decoded.Width <= 0
                || decoded.Height <= 0
                || decoded.Width > MaxImageWidth
                || decoded.Height > MaxImageHeight
                || decoded.RawData is null
                || decoded.RawData.Length != decoded.Width * decoded.Height) {
                string msg = $"Decoded PNG '{sourcePath}' dimensions ({decoded.Width}x{decoded.Height}) or buffer invalid.";
                _log?.Warning(LogSource, msg);
                result = Fallback(kind, sourcePath, msg);
                return false;
            }

            _log?.Info(
                LogSource,
                $"Loaded PNG '{sourcePath}' ({kind}, {decoded.Width}x{decoded.Height}, header={headerWidth}x{headerHeight})."
            );
            result = new AssetLoadResult(
                kind,
                true,
                sourcePath,
                bytes,
                decoded.Width,
                decoded.Height,
                decoded.RawData,
                "Loaded PNG."
            );
            return true;
        } catch (ArgumentException exception) {
            _log?.Warning(LogSource, $"Invalid PNG data in '{sourcePath}': {exception.Message}");
            result = Fallback(kind, sourcePath, exception.Message);
            return false;
        } catch (InvalidDataException exception) {
            _log?.Warning(LogSource, $"Corrupt PNG stream in '{sourcePath}': {exception.Message}");
            result = Fallback(kind, sourcePath, exception.Message);
            return false;
        } catch (InvalidOperationException exception) {
            _log?.Warning(LogSource, $"PNG decode failed for '{sourcePath}': {exception.Message}");
            result = Fallback(kind, sourcePath, exception.Message);
            return false;
        } catch (NotSupportedException exception) {
            _log?.Warning(LogSource, $"Unsupported PNG encoding in '{sourcePath}': {exception.Message}");
            result = Fallback(kind, sourcePath, exception.Message);
            return false;
        } catch (IndexOutOfRangeException exception) {
            _log?.Warning(LogSource, $"Truncated PNG structure in '{sourcePath}': {exception.Message}");
            result = Fallback(kind, sourcePath, exception.Message);
            return false;
        }
    }

    private static bool TryValidatePngHeader(
        byte[] header,
        out int width,
        out int height,
        out string error
    ) {
        width = 0;
        height = 0;
        error = string.Empty;

        if (header.Length < PngHeaderLength) {
            error = "PNG header is truncated.";
            return false;
        }

        if (header[0] != 0x89
            || header[1] != 0x50
            || header[2] != 0x4E
            || header[3] != 0x47
            || header[4] != 0x0D
            || header[5] != 0x0A
            || header[6] != 0x1A
            || header[7] != 0x0A) {
            error = "Invalid PNG file signature.";
            return false;
        }

        uint ihdrLen = ReadBigEndianUInt32(header, 8);
        if (ihdrLen != 13
            || header[12] != (byte)'I'
            || header[13] != (byte)'H'
            || header[14] != (byte)'D'
            || header[15] != (byte)'R') {
            error = "Missing PNG IHDR chunk.";
            return false;
        }

        uint rawWidth = ReadBigEndianUInt32(header, 16);
        uint rawHeight = ReadBigEndianUInt32(header, 20);
        if (rawWidth == 0 || rawHeight == 0 || rawWidth > MaxImageWidth || rawHeight > MaxImageHeight) {
            error = $"PNG dimensions {rawWidth}x{rawHeight} exceed maximum {MaxImageWidth}x{MaxImageHeight}.";
            return false;
        }

        width = (int)rawWidth;
        height = (int)rawHeight;
        return true;
    }

    private static uint ReadBigEndianUInt32(byte[] data, int offset) {
        return ((uint)data[offset] << 24)
            | ((uint)data[offset + 1] << 16)
            | ((uint)data[offset + 2] << 8)
            | data[offset + 3];
    }

    private string? GetActiveUserDesktopKeyPrefix() {
        string? accountId = _sessionManager?.ActiveAccount?.AccountId;
        if (string.IsNullOrWhiteSpace(accountId)) {
            return null;
        }
        return $@"HKCU\{accountId.Trim()}\Desktop\";
    }

    private string GetActiveAccountIdForLog() {
        return _sessionManager?.ActiveAccount?.Username ?? _sessionManager?.ActiveAccount?.AccountId ?? "user";
    }

    private string GetStringWithFallback(string primaryKey, string? fallbackKey, string defaultValue) {
        if (_registry.TryGetEntry(primaryKey, out RegistryEntry? primaryEntry) && primaryEntry is not null) {
            return primaryEntry.RawValue;
        }
        if (!string.IsNullOrEmpty(fallbackKey) && _registry.TryGetEntry(fallbackKey, out RegistryEntry? fallbackEntry) && fallbackEntry is not null) {
            return fallbackEntry.RawValue;
        }
        return defaultValue;
    }

    private BackgroundSettings ReadBackgroundSettings(
        string modeKey,
        string colorKey,
        string pathKey,
        string livePackKey,
        uint defaultColor,
        string defaultPath,
        string? fallbackModeKey = null,
        string? fallbackColorKey = null,
        string? fallbackPathKey = null,
        string? fallbackLivePackKey = null
    ) {
        string modeRaw = GetStringWithFallback(modeKey, fallbackModeKey, "Image");
        BackgroundMode mode;
        if (string.Equals(modeRaw, "SolidColor", StringComparison.OrdinalIgnoreCase)) {
            mode = BackgroundMode.SolidColor;
        } else if (string.Equals(modeRaw, "DynamicTimeOfDay", StringComparison.OrdinalIgnoreCase)) {
            mode = BackgroundMode.DynamicTimeOfDay;
        } else if (string.Equals(modeRaw, "LiveAnimated", StringComparison.OrdinalIgnoreCase)) {
            mode = BackgroundMode.LiveAnimated;
        } else {
            mode = BackgroundMode.Image;
        }

        string colorRaw = GetStringWithFallback(colorKey, fallbackColorKey, string.Empty);
        uint colorArgb = TryParseHexColor(colorRaw, out uint parsedArgb, out _) ? parsedArgb : defaultColor;

        string wallpaperPath = GetStringWithFallback(pathKey, fallbackPathKey, defaultPath);
        if (string.IsNullOrWhiteSpace(wallpaperPath)) {
            wallpaperPath = defaultPath;
        }

        string livePackId = GetStringWithFallback(livePackKey, fallbackLivePackKey, "procedural.aurora");
        if (string.IsNullOrWhiteSpace(livePackId)) {
            livePackId = mode == BackgroundMode.DynamicTimeOfDay ? "procedural.solar" : "procedural.aurora";
        }

        string behaviorRaw = _registry.GetString(OsRegistryKeys.LiveDesktopBehavior, "SettleOnUnlock");
        LiveDesktopBehavior behavior = string.Equals(behaviorRaw, "AlwaysAnimate", StringComparison.OrdinalIgnoreCase)
            ? LiveDesktopBehavior.AlwaysAnimate
            : LiveDesktopBehavior.SettleOnUnlock;

        int targetFps = Math.Clamp(_registry.GetInt(OsRegistryKeys.LiveTargetFps, 15), 5, 30);

        return new BackgroundSettings(mode, colorArgb, wallpaperPath.Trim(), livePackId.Trim(), behavior, targetFps);
    }

    private bool SetLiveBackground(
        string modeKey,
        string livePackKey,
        string packId,
        BackgroundMode mode,
        string targetName,
        out string error
    ) {
        if (mode != BackgroundMode.LiveAnimated && mode != BackgroundMode.DynamicTimeOfDay) {
            error = "Live background mode must be LiveAnimated or DynamicTimeOfDay.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(packId)) {
            error = "Live background pack ID cannot be empty.";
            return false;
        }

        string trimmed = packId.Trim();
        string modeValue = mode == BackgroundMode.DynamicTimeOfDay ? "DynamicTimeOfDay" : "LiveAnimated";
        _registry.SetString(modeKey, modeValue);
        _registry.SetString(livePackKey, trimmed);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Updated {targetName} live background in memory, but failed to persist registry.");
        } else {
            _log?.Info(LogSource, $"Set {targetName} background to {modeValue} ('{trimmed}').");
        }

        error = string.Empty;
        return true;
    }

    private bool SetBackgroundImage(
        string modeKey,
        string pathKey,
        string path,
        string targetName,
        out string error
    ) {
        if (string.IsNullOrWhiteSpace(path)) {
            error = "Wallpaper path cannot be empty.";
            return false;
        }

        string trimmed = path.Trim();
        _registry.SetString(modeKey, "Image");
        _registry.SetString(pathKey, trimmed);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Updated {targetName} wallpaper in memory, but failed to persist registry.");
        } else {
            _log?.Info(LogSource, $"Set {targetName} wallpaper to '{trimmed}'.");
        }

        error = string.Empty;
        return true;
    }

    private bool SetBackgroundColor(
        string modeKey,
        string colorKey,
        string hexColor,
        string targetName,
        out string error
    ) {
        if (!TryParseHexColor(hexColor, out _, out string normalizedHex)) {
            error = "Color must be formatted as #RRGGBB or #AARRGGBB.";
            return false;
        }

        _registry.SetString(modeKey, "SolidColor");
        _registry.SetString(colorKey, normalizedHex);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Updated {targetName} color in memory, but failed to persist registry.");
        } else {
            _log?.Info(LogSource, $"Set {targetName} background color to '{normalizedHex}'.");
        }

        error = string.Empty;
        return true;
    }

    private string ResolveSystemAssetPath(string path) {
        if (path.StartsWith(OsPaths.SystemDriveRoot, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(_volumeService.SystemDriveRoot)) {
            return OsPaths.RebaseToDrive(path, _volumeService.SystemDriveRoot);
        }
        return path;
    }

    private static bool TryParseHexColor(string? input, out uint argb, out string normalizedHex) {
        argb = 0;
        normalizedHex = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) {
            return false;
        }

        string hex = input.Trim();
        if (hex.StartsWith('#')) {
            hex = hex.Substring(1);
        }

        if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)) {
            argb = 0xFF000000u | rgb;
            normalizedHex = "#" + hex.ToUpperInvariant();
            return true;
        }

        if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint fullArgb)) {
            argb = fullArgb;
            normalizedHex = "#" + hex.ToUpperInvariant();
            return true;
        }

        return false;
    }

    private static AssetLoadResult Fallback(UiAssetKind kind, string sourcePath, string message) {
        return new AssetLoadResult(kind, false, sourcePath, null, 0, 0, null, message);
    }

    /* :: :: Helpers :: END :: */
}
