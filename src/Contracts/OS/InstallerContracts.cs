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

public sealed record InstallBootStatus(
    bool KernelCopied,
    bool ConfigWritten,
    bool EfiLoaderCopied,
    bool BiosStageWritten,
    bool BiosSysCopied,
    string DiagnosticMessage
) {
    public bool IsUefiBootable => KernelCopied && ConfigWritten && EfiLoaderCopied;
    public bool IsBiosBootable => KernelCopied && ConfigWritten && BiosStageWritten && BiosSysCopied;
    public bool IsAnyBootable => IsUefiBootable || IsBiosBootable;
    public string BootloaderLabel => (IsUefiBootable, IsBiosBootable) switch {
        (true, true) => "Limine(UEFI+BIOS)",
        (true, false) => "Limine(UEFI)",
        (false, true) => "Limine(BIOS)",
        _ => "None",
    };
}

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
    bool CleanFormatDisk = false,
    PrivilegeLevel InitialUserPrivilege = PrivilegeLevel.Standard,
    bool DisableSystemInteractiveLogin = true);

public sealed record InstallResult(
    bool Success,
    string? InstalledDriveLetter,
    int FilesDeployed,
    bool FormattedDisk,
    string Summary,
    string[] LogLines,
    InstallBootStatus? BootStatus = null,
    bool IsVolumePopulated = false);

public interface IOsInstallerService {
    InstallTargetInfo[] DiscoverTargets();
    InstallResult Install(InstallRequest request);
}
