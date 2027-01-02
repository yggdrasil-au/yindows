#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.OS;

public enum RegistryValueType {
    String,
    Int32,
    Boolean,
}

public sealed record RegistryEntry(
    string Key,
    RegistryValueType ValueType,
    string RawValue
);

public interface IRegistryService {
    bool IsVolatileFallback { get; }
    long Sequence { get; }
    bool Load();
    bool Save();
    bool TryGetEntry(string key, out RegistryEntry? entry);
    string GetString(string key, string defaultValue = "");
    int GetInt(string key, int defaultValue = 0);
    bool GetBool(string key, bool defaultValue = false);
    void SetString(string key, string value);
    void SetInt(string key, int value);
    void SetBool(string key, bool value);
    bool DeleteKey(string key);
    IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null);
}

public enum PrivilegeLevel {
    System,
    Admin,
    Standard,
}

public sealed record UserAccount(
    string AccountId,
    string Username,
    PrivilegeLevel PrivilegeLevel,
    bool IsInteractive,
    string PasswordSaltHex,
    string PasswordHashHex,
    int Pbkdf2Iterations
) {
    public bool HasPassword => Pbkdf2Iterations > 0 && !string.IsNullOrEmpty(PasswordHashHex);
}

public sealed record AuthResult(
    bool Succeeded,
    UserAccount? Account,
    string Message
);

public interface IAccountService {
    bool IsVolatileFallback { get; }
    bool Load();
    bool Save();
    IReadOnlyList<UserAccount> ListAccounts();
    UserAccount? FindByUsername(string username);
    UserAccount GetDefaultAccount();
    AuthResult Authenticate(string username, string? password);
    bool CreateAccount(
        string username,
        string? password,
        PrivilegeLevel privilegeLevel,
        bool isInteractive,
        out string error
    );
    bool SetPassword(string username, string? newPassword, out string error);
    bool DeleteAccount(string username, out string error);
    bool VerifyCredentials(string username, string? password, out UserAccount? account, out string error);
    bool UpdateAccount(string username, PrivilegeLevel privilegeLevel, bool isInteractive, out string error);
}

public enum SessionState {
    SignedOut,
    Locked,
    Active,
}

public interface ISessionManager {
    SessionState State { get; }
    UserAccount? ActiveAccount { get; }
    void SignIn(UserAccount account);
    void Lock();
    void Unlock();
    void SignOut();
}

public sealed record TimeZoneSummary(
    string Id,
    string DisplayName
);

public interface ITimeService {
    string CurrentTimeZoneId { get; }
    string CurrentTimeZoneDisplayName { get; }
    bool Use24HourClock { get; }
    IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones();
    DateTime GetUtcNow();
    DateTime GetLocalNow();
    DateTime ConvertUtcToLocal(DateTime utcTime);
    string FormatTime(DateTime localTime, bool includeSeconds = false);
    bool TrySetTimeZone(string timeZoneId, out string error);
    bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error);
    bool TrySetUse24HourClock(bool use24Hour, out string error);
    void InitializeFromRegistry();
}

public enum BackgroundMode {
    Image,
    SolidColor,
    DynamicTimeOfDay,
    LiveAnimated,
}

public enum LiveDesktopBehavior {
    SettleOnUnlock,
    AlwaysAnimate,
}

public enum LiveBackgroundKind {
    ProceduralLive,
    DynamicTimeOfDay,
    YbgLoop,
}

public sealed record LiveBackgroundPackInfo(
    string Id,
    string DisplayName,
    LiveBackgroundKind Kind,
    string? FilePath = null
);

public sealed record BackgroundSettings(
    BackgroundMode Mode,
    uint SolidColorArgb,
    string WallpaperPath,
    string LivePackId = "procedural.aurora",
    LiveDesktopBehavior DesktopBehavior = LiveDesktopBehavior.SettleOnUnlock,
    int TargetFps = 15
);

public enum UiAssetKind {
    Font,
    BootSpinnerFont,
    DesktopWallpaper,
    LockWallpaper,
    Cursor,
    StartLogo,
}

public sealed record AssetLoadResult(
    UiAssetKind Kind,
    bool LoadedFromDisk,
    string SourcePath,
    byte[]? RawBytes,
    int Width,
    int Height,
    int[]? ArgbPixels,
    string DiagnosticMessage
);

public interface IAssetService {
    BackgroundSettings GetDesktopBackgroundSettings();
    BackgroundSettings GetLockScreenBackgroundSettings();
    bool SetDesktopBackgroundImage(string path, out string error);
    bool SetDesktopBackgroundColor(string hexColor, out string error);
    bool SetLockBackgroundImage(string path, out string error);
    bool SetLockBackgroundColor(string hexColor, out string error);
    bool SetDesktopLiveBackground(string packId, BackgroundMode mode, out string error) {
        error = "Live backgrounds are not supported by this asset service.";
        return false;
    }
    bool SetLockLiveBackground(string packId, BackgroundMode mode, out string error) {
        error = "Live backgrounds are not supported by this asset service.";
        return false;
    }
    bool SetLiveDesktopBehavior(LiveDesktopBehavior behavior, out string error) {
        error = "Live background behavior is not supported by this asset service.";
        return false;
    }
    bool SetLiveTargetFps(int fps, out string error) {
        error = "Live background FPS configuration is not supported by this asset service.";
        return false;
    }
    IReadOnlyList<LiveBackgroundPackInfo> GetAvailableLiveBackgrounds() => Array.Empty<LiveBackgroundPackInfo>();
    bool TryReadTextAsset(string path, out string content) {
        content = string.Empty;
        return false;
    }
    bool TryReadBinaryAsset(string path, long maxBytes, out byte[] bytes, out string error) {
        bytes = Array.Empty<byte>();
        error = "Binary asset reads are not supported by this asset service.";
        return false;
    }
    AssetLoadResult LoadFontBytes();
    AssetLoadResult LoadBootSpinnerFontBytes() => new(UiAssetKind.BootSpinnerFont, false, string.Empty, null, 0, 0, null, "Boot spinner font unavailable.");
    AssetLoadResult LoadCursorImage();
    AssetLoadResult LoadStartLogoImage();
    AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path);
}

public sealed record AssetSeedSummary(
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    string? SeedDriveRoot
);

public interface IAssetSeederService {
    AssetSeedSummary SeedMissingAssets();
}

public enum OsBootMode {
    Installed,
    LiveWithExistingInstall,
    LiveVolatile,
}

public sealed record BootEnvironmentInfo(
    OsBootMode Mode,
    bool IsLiveBootMedia,
    bool HasInstalledOsOnDisk,
    string? InstalledSystemDriveRoot,
    string KernelCmdline,
    int EmbeddedAssetCount
);

public enum BootEntryKind {
    YggdrasilInstalled = 0,
    YggdrasilLive = 1,
    PreOsShell = 2,
    ForeignWindows = 3,
    ForeignLinux = 4,
    BootablePreOsOnly = 5,
}

public sealed record BootEntry(
    string Id,
    string Title,
    string Description,
    BootEntryKind Kind,
    string? DriveRoot,
    bool IsBootable,
    bool IsDefault,
    bool HasOs = true,
    bool HasPreOs = true,
    bool HasBootloader = false,
    string BootloaderInfo = ""
);

public interface IBootEnvironmentService {
    BootEnvironmentInfo GetInfo();
    void Refresh();
    BootEntry? ActiveBootEntry { get; }
    IReadOnlyList<BootEntry> DiscoverBootEntries();
    BootEntry GetDefaultBootEntry();
    bool TrySelectBootEntry(string entryId, out string message);
    bool TrySetDefaultBootEntry(string? entryId, out string message);
}

public interface ILiveAssetProvider {
    bool HasEmbeddedAssets { get; }
    IReadOnlyList<string> GetAvailableRelativePaths();
    bool TryReadAsset(string relativePath, out byte[] bytes);
}
