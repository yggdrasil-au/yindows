#nullable enable

namespace yggdrasilKernel.Contracts.OS;

public enum InstallTargetKind {
    ExistingVolume = 0,
    UnformattedPhysicalDisk = 1
}

public sealed record InstallTargetInfo(
    string Id,
    InstallTargetKind Kind,
    string? DriveLetter,
    int? DiskIndex,
    string DeviceName,
    ulong TotalBytes,
    ulong FreeBytes,
    bool HasExistingInstall,
    bool RequiresFormat,
    bool IsRecommended,
    string Description);

public sealed record InstallRequest(
    InstallTargetKind TargetKind,
    string? TargetDriveLetter,
    int? TargetDiskIndex,
    string ConfirmationText,
    bool CopyEmbeddedAssets,
    bool CreateDefaultConfig,
    string InitialUserName,
    string InitialPassword,
    string TimezoneId,
    bool Use24HourTime,
    bool OverwriteExisting,
    bool CleanFormatDisk = false);

public sealed record InstallResult(
    bool Success,
    string? InstalledDriveLetter,
    int FilesDeployed,
    bool FormattedDisk,
    string Summary,
    string[] LogLines);

public interface IOsInstallerService {
    InstallTargetInfo[] DiscoverTargets();
    InstallResult Install(InstallRequest request);
}
