#nullable enable
using System;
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

    private AssetLoadResult? _cachedFont;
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
        ILiveAssetProvider? liveAssets = null
    ) {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log;
        _liveAssets = liveAssets;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Background Settings :: START :: */

    public BackgroundSettings GetDesktopBackgroundSettings() {
        return ReadBackgroundSettings(
            OsRegistryKeys.DesktopBackgroundMode,
            OsRegistryKeys.DesktopBackgroundColor,
            OsRegistryKeys.DesktopWallpaperPath,
            DefaultDesktopColorArgb,
            OsPaths.DesktopWallpaperPath
        );
    }

    public BackgroundSettings GetLockScreenBackgroundSettings() {
        return ReadBackgroundSettings(
            OsRegistryKeys.LockBackgroundMode,
            OsRegistryKeys.LockBackgroundColor,
            OsRegistryKeys.LockWallpaperPath,
            DefaultLockColorArgb,
            OsPaths.LockWallpaperPath
        );
    }

    public bool SetDesktopBackgroundImage(string path, out string error) {
        _cachedDesktopWallpaperPath = null;
        _cachedDesktopWallpaper = null;
        return SetBackgroundImage(
            OsRegistryKeys.DesktopBackgroundMode,
            OsRegistryKeys.DesktopWallpaperPath,
            path,
            "desktop",
            out error
        );
    }

    public bool SetDesktopBackgroundColor(string hexColor, out string error) {
        _cachedDesktopWallpaperPath = null;
        _cachedDesktopWallpaper = null;
        return SetBackgroundColor(
            OsRegistryKeys.DesktopBackgroundMode,
            OsRegistryKeys.DesktopBackgroundColor,
            hexColor,
            "desktop",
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

    /* :: :: Background Settings :: END :: */
    // //
    /* :: :: Asset Loading :: START :: */

    public AssetLoadResult LoadFontBytes() {
        if (_cachedFont is not null) {
            return _cachedFont;
        }

        string fontPath = ResolveSystemAssetPath(OsPaths.FontPath);
        if (!_volumeService.HasSystemVolume) {
            if (TryLoadLiveFont(out AssetLoadResult liveNoVol)) {
                _cachedFont = liveNoVol;
                return liveNoVol;
            }
            return Fallback(UiAssetKind.Font, fontPath, "No system volume mounted; using built-in fallback font.");
        }

        try {
            if (!_fileSystem.FileExists(fontPath)) {
                if (TryLoadLiveFont(out AssetLoadResult liveMissing)) {
                    _cachedFont = liveMissing;
                    return liveMissing;
                }
                _log?.Info(LogSource, $"Font '{fontPath}' not found; using fallback font.");
                _cachedFont = Fallback(UiAssetKind.Font, fontPath, "Font file not found on disk.");
                return _cachedFont;
            }

            long length = _fileSystem.GetFileLength(fontPath);
            if (length <= 0 || length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' size ({length} bytes) exceeds limits (1..{MaxAssetFileBytes}).";
                _log?.Warning(LogSource, msg);
                if (TryLoadLiveFont(out AssetLoadResult liveSize)) {
                    _cachedFont = liveSize;
                    return liveSize;
                }
                return Fallback(UiAssetKind.Font, fontPath, msg);
            }

            byte[] bytes = _fileSystem.ReadAllBytes(fontPath);
            if (bytes.Length < 12 || bytes.Length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' payload length ({bytes.Length} bytes) is invalid.";
                _log?.Warning(LogSource, msg);
                if (TryLoadLiveFont(out AssetLoadResult liveLen)) {
                    _cachedFont = liveLen;
                    return liveLen;
                }
                return Fallback(UiAssetKind.Font, fontPath, msg);
            }

            _log?.Info(LogSource, $"Loaded font '{fontPath}' ({bytes.Length} bytes).");
            _cachedFont = new AssetLoadResult(
                UiAssetKind.Font,
                true,
                fontPath,
                bytes,
                0,
                0,
                null,
                "Loaded TrueType font from disk."
            );
            return _cachedFont;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error loading font '{fontPath}': {exception.Message}");
            if (TryLoadLiveFont(out AssetLoadResult liveIo)) {
                return liveIo;
            }
            return Fallback(UiAssetKind.Font, fontPath, exception.Message);
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied loading font '{fontPath}': {exception.Message}");
            if (TryLoadLiveFont(out AssetLoadResult liveAccess)) {
                return liveAccess;
            }
            return Fallback(UiAssetKind.Font, fontPath, exception.Message);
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

    private bool TryLoadLiveFont(out AssetLoadResult result) {
        string relPath = ExtractRelativeAssetPath(OsPaths.FontPath);
        if (_liveAssets is not null && _liveAssets.TryReadAsset(relPath, out byte[] bytes) && bytes.Length >= 12) {
            string liveUri = $"live://{relPath.Replace('\\', '/')}";
            _log?.Info(LogSource, $"Loaded font '{liveUri}' from Live ISO backup ({bytes.Length} bytes).");
            result = new AssetLoadResult(
                UiAssetKind.Font,
                true,
                liveUri,
                bytes,
                0,
                0,
                null,
                "Loaded TrueType font from Live ISO backup."
            );
            return true;
        }

        result = Fallback(UiAssetKind.Font, OsPaths.FontPath, "Live backup font unavailable.");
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

    private BackgroundSettings ReadBackgroundSettings(
        string modeKey,
        string colorKey,
        string pathKey,
        uint defaultColor,
        string defaultPath
    ) {
        string modeRaw = _registry.GetString(modeKey, "Image");
        BackgroundMode mode = string.Equals(modeRaw, "SolidColor", StringComparison.OrdinalIgnoreCase)
            ? BackgroundMode.SolidColor
            : BackgroundMode.Image;

        string colorRaw = _registry.GetString(colorKey, string.Empty);
        uint colorArgb = TryParseHexColor(colorRaw, out uint parsedArgb, out _) ? parsedArgb : defaultColor;

        string wallpaperPath = _registry.GetString(pathKey, defaultPath);
        if (string.IsNullOrWhiteSpace(wallpaperPath)) {
            wallpaperPath = defaultPath;
        }

        return new BackgroundSettings(mode, colorArgb, wallpaperPath.Trim());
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
