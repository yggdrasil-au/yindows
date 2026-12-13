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
        IKernelLog? log = null
    ) {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log;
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
            return Fallback(UiAssetKind.Font, fontPath, "No system volume mounted; using built-in fallback font.");
        }

        try {
            if (!_fileSystem.FileExists(fontPath)) {
                _log?.Info(LogSource, $"Font '{fontPath}' not found; using fallback font.");
                _cachedFont = Fallback(UiAssetKind.Font, fontPath, "Font file not found on disk.");
                return _cachedFont;
            }

            long length = _fileSystem.GetFileLength(fontPath);
            if (length <= 0 || length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' size ({length} bytes) exceeds limits (1..{MaxAssetFileBytes}).";
                _log?.Warning(LogSource, msg);
                return Fallback(UiAssetKind.Font, fontPath, msg);
            }

            byte[] bytes = _fileSystem.ReadAllBytes(fontPath);
            if (bytes.Length < 12 || bytes.Length > MaxAssetFileBytes) {
                string msg = $"Font '{fontPath}' payload length ({bytes.Length} bytes) is invalid.";
                _log?.Warning(LogSource, msg);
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
            return Fallback(UiAssetKind.Font, fontPath, exception.Message);
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied loading font '{fontPath}': {exception.Message}");
            return Fallback(UiAssetKind.Font, fontPath, exception.Message);
        }
    }

    public AssetLoadResult LoadCursorImage() {
        if (_cachedCursor is not null) {
            return _cachedCursor;
        }

        AssetLoadResult result = LoadPngAsset(UiAssetKind.Cursor, ResolveSystemAssetPath(OsPaths.CursorPath));
        if (_volumeService.HasSystemVolume) {
            _cachedCursor = result;
        }
        return result;
    }

    public AssetLoadResult LoadStartLogoImage() {
        if (_cachedStartLogo is not null) {
            return _cachedStartLogo;
        }

        AssetLoadResult result = LoadPngAsset(UiAssetKind.StartLogo, ResolveSystemAssetPath(OsPaths.StartLogoPath));
        if (_volumeService.HasSystemVolume) {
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
        if (_volumeService.HasSystemVolume && result.LoadedFromDisk) {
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

    private AssetLoadResult LoadPngAsset(UiAssetKind kind, string path) {
        if (!_volumeService.HasSystemVolume) {
            return Fallback(kind, path, "No system volume mounted; using fallback visual.");
        }

        try {
            if (!_fileSystem.FileExists(path)) {
                _log?.Info(LogSource, $"Asset '{path}' ({kind}) not found; using fallback visual.");
                return Fallback(kind, path, "Asset file not found on disk.");
            }

            long length = _fileSystem.GetFileLength(path);
            if (length < PngHeaderLength || length > MaxAssetFileBytes) {
                string msg = $"Asset '{path}' size ({length} bytes) outside allowed range ({PngHeaderLength}..{MaxAssetFileBytes}).";
                _log?.Warning(LogSource, msg);
                return Fallback(kind, path, msg);
            }

            byte[] header = _fileSystem.ReadHeaderBytes(path, PngHeaderLength);
            if (!TryValidatePngHeader(header, out int headerWidth, out int headerHeight, out string headerError)) {
                _log?.Warning(LogSource, $"Rejected PNG '{path}': {headerError}");
                return Fallback(kind, path, headerError);
            }

            byte[] bytes = _fileSystem.ReadAllBytes(path);
            if (bytes.Length < PngHeaderLength || bytes.Length > MaxAssetFileBytes) {
                string msg = $"Asset '{path}' byte length ({bytes.Length}) exceeds safety limit.";
                _log?.Warning(LogSource, msg);
                return Fallback(kind, path, msg);
            }

            Png decoded = new(bytes);
            if (decoded.Width <= 0
                || decoded.Height <= 0
                || decoded.Width > MaxImageWidth
                || decoded.Height > MaxImageHeight
                || decoded.RawData is null
                || decoded.RawData.Length != decoded.Width * decoded.Height) {
                string msg = $"Decoded PNG '{path}' dimensions ({decoded.Width}x{decoded.Height}) or buffer invalid.";
                _log?.Warning(LogSource, msg);
                return Fallback(kind, path, msg);
            }

            _log?.Info(
                LogSource,
                $"Loaded PNG '{path}' ({kind}, {decoded.Width}x{decoded.Height}, header={headerWidth}x{headerHeight})."
            );
            return new AssetLoadResult(
                kind,
                true,
                path,
                bytes,
                decoded.Width,
                decoded.Height,
                decoded.RawData,
                "Loaded PNG from disk."
            );
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error loading PNG '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied loading PNG '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (ArgumentException exception) {
            _log?.Warning(LogSource, $"Invalid PNG data in '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (InvalidDataException exception) {
            _log?.Warning(LogSource, $"Corrupt PNG stream in '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (InvalidOperationException exception) {
            _log?.Warning(LogSource, $"PNG decode failed for '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (NotSupportedException exception) {
            _log?.Warning(LogSource, $"Unsupported PNG encoding in '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
        } catch (IndexOutOfRangeException exception) {
            _log?.Warning(LogSource, $"Truncated PNG structure in '{path}': {exception.Message}");
            return Fallback(kind, path, exception.Message);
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
