#nullable enable
using System;

namespace yggdrasilKernel.OS.Paths;

public static class OsPaths {
    public const string SystemDriveRoot = @"C:\";
    public const string WindowsDirectory = @"C:\Windows";
    public const string YindowsDirectory = @"C:\Yindows";
    public const string ConfigDirectory = @"C:\Yindows\Config";
    public const string UsersDirectory = @"C:\Yindows\Users";
    public const string WallpapersDirectory = @"C:\Yindows\Wallpapers";
    public const string DynamicWallpapersDirectory = @"C:\Yindows\Wallpapers\Dynamic";
    public const string LiveWallpapersDirectory = @"C:\Yindows\Wallpapers\Live";
    public const string PackagesDirectory = @"C:\Yindows\Packages";
    public const string CompatDirectory = @"C:\Yindows\Compat";

    public const string FontPath = @"C:\Windows\Fonts\segoeui.ttf";
    public const string BootSpinnerFontPath = @"C:\Windows\Boot\Fonts\segoe_slboot.ttf";
    public const string DesktopWallpaperPath = @"C:\Windows\Web\Wallpaper\Windows\img0.png";
    public const string LockWallpaperPath = @"C:\Windows\Web\Screen\img100.png";
    public const string CursorPath = @"C:\Windows\Cursors\aero_arrow.png";
    public const string StartLogoPath = @"C:\Windows\System32\start_logo.png";
    public const string DiskMgmtMscPath = @"C:\Windows\System32\diskmgmt.msc";

    public const string SystemRegistrySlotA = @"C:\Yindows\Config\system.reg.a";
    public const string SystemRegistrySlotB = @"C:\Yindows\Config\system.reg.b";
    public const string AccountsRegistrySlotA = @"C:\Yindows\Config\accounts.reg.a";
    public const string AccountsRegistrySlotB = @"C:\Yindows\Config\accounts.reg.b";

    public const string LegacyTimeZonePath = @"C:\System\Settings\timezone.txt";

    public const string SeedManifestFileName = ".yggdrasil-seed-manifest.txt";
    public const string SeedManifestPath = @"\.yggdrasil-seed-manifest.txt";

    public static string RebaseToDrive(string canonicalPath, string? driveRoot) {
        if (string.IsNullOrWhiteSpace(canonicalPath) || string.IsNullOrWhiteSpace(driveRoot)) {
            return canonicalPath;
        }

        string normalizedRoot = driveRoot.Trim().Replace('/', '\\');
        if (!normalizedRoot.EndsWith('\\')) {
            normalizedRoot += "\\";
        }

        if (canonicalPath.StartsWith(SystemDriveRoot, StringComparison.OrdinalIgnoreCase)) {
            return normalizedRoot + canonicalPath.Substring(SystemDriveRoot.Length);
        }

        if (canonicalPath.StartsWith('\\')) {
            return normalizedRoot + canonicalPath.TrimStart('\\');
        }

        return canonicalPath;
    }

    public static string CombineDriveRelative(string driveRoot, string relativePath) {
        string normalizedRoot = driveRoot.Trim().Replace('/', '\\');
        if (!normalizedRoot.EndsWith('\\')) {
            normalizedRoot += "\\";
        }

        string normalizedRelative = relativePath.Trim().Replace('/', '\\').TrimStart('\\');
        return normalizedRoot + normalizedRelative;
    }

    public static string GetParentDirectory(string windowsPath) {
        if (string.IsNullOrWhiteSpace(windowsPath)) {
            return string.Empty;
        }

        string normalized = windowsPath.Replace('/', '\\').TrimEnd('\\');
        int lastSlash = normalized.LastIndexOf('\\');
        if (lastSlash <= 0) {
            return string.Empty;
        }

        if (lastSlash == 2 && normalized[1] == ':') {
            return normalized.Substring(0, 3);
        }

        return normalized.Substring(0, lastSlash);
    }
}
