#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.Kernel;

public enum LogLevel {
    Debug,
    Info,
    Warning,
    Error,
}

public sealed record LogEntry(
    DateTime TimestampUtc,
    LogLevel Level,
    string Source,
    string Message
);

public interface IKernelLogSink {
    void Write(LogEntry entry, string formattedLine);
}

public interface IKernelLog {
    void Log(LogLevel level, string source, string message);
    void Debug(string source, string message);
    void Info(string source, string message);
    void Warning(string source, string message);
    void Error(string source, string message);
    IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 512);
    void AttachSink(IKernelLogSink sink);
    void DetachSink();
}

public interface IClock {
    DateTime GetUtcNow();
    string GetFormattedUtcTime();
}

public interface IPowerService {
    bool IsShutdownSupported { get; }
    void Shutdown();
    void Reboot();
    void Halt();
}

public enum DriveSpaceState {
    Unknown = 0,
    Scanning = 1,
    Known = 2,
    Failed = 3,
}

public sealed record DriveSpaceInfo(
    DriveSpaceState State,
    ulong TotalBytes,
    ulong FreeBytes
);

public interface ISystemVolumeService {
    bool HasSystemVolume { get; }
    bool IsSystemVolumeReadOnly { get; }
    string? SystemDriveRoot { get; }
    IReadOnlyList<string> GetMountedDriveRoots();
    bool IsDriveReadOnly(string driveRootOrPath);
    bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes);
    bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning);
    DriveSpaceInfo GetDriveSpaceInfo(string driveRoot) {
        if (TryGetCachedDriveSpace(driveRoot, out ulong total, out ulong free, out bool isScanning)) {
            if (isScanning) {
                return new DriveSpaceInfo(DriveSpaceState.Scanning, total, 0);
            }
            return new DriveSpaceInfo(DriveSpaceState.Known, total, free);
        }
        return new DriveSpaceInfo(DriveSpaceState.Unknown, 0, 0);
    }
    void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false);
    bool HasPendingDriveSpaceScans => false;
    bool PumpDriveSpaceScanStep(int maxChunks = 2) => false;
    string? GetActiveDriveSpaceScanStatus() => null;
    string ResolveToVfsPath(string path);
    string ToDisplayPath(string path);
    void SetPreferredSystemDrive(string? driveRoot) { }
}

public interface IFileSystemService {
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void EnsureDirectory(string path);
    long GetFileLength(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string content);
    byte[] ReadAllBytes(string path);
    byte[] ReadHeaderBytes(string path, int maxBytes);
    void WriteAllBytes(string path, byte[] bytes);
    void CopyFile(string sourcePath, string destinationPath, bool overwrite = false);
    void MoveFile(string sourcePath, string destinationPath, bool overwrite = false);
    void DeleteFile(string path);
    void DeleteDirectory(string path, bool recursive = false);
    string[] GetFiles(string path, string searchPattern = "*");
    string[] GetDirectories(string path, string searchPattern = "*");
}

public sealed record PhysicalDiskInfo(
    int DiskIndex,
    string DeviceName,
    ulong BlockCount,
    uint BlockSize,
    ulong TotalBytes,
    int PartitionCount,
    bool IsRemovable,
    string[] MountedDriveLetters,
    bool HasYindowsInstall);

public sealed record BootableDriveInfo(
    int DiskIndex,
    string DeviceName,
    string MediaType,
    string PartitionTable,
    string? DataDriveLetter,
    bool HasOs,
    string OsLabel,
    bool HasPreOs,
    bool HasBootloader,
    string BootloaderLabel,
    bool HasMetadataPartition,
    ulong TotalBytes
);

public sealed record PartitionDetailInfo(
    int PartitionIndex,
    string Name,
    string Role,
    string FileSystem,
    string? DriveLetter,
    string VolumeLabel,
    string Status,
    ulong StartSector,
    ulong SectorCount,
    ulong TotalBytes,
    ulong FreeBytes,
    bool IsReadOnly,
    bool IsBootable,
    bool IsSystem,
    bool IsUnallocated,
    int RegionTypeId
);

public sealed record DiskDetailInfo(
    int DiskIndex,
    string DeviceName,
    string MediaType,
    string PartitionTable,
    string Status,
    uint BlockSize,
    ulong BlockCount,
    ulong TotalBytes,
    ulong AllocatedBytes,
    ulong UnallocatedBytes,
    bool IsRemovable,
    bool IsReadOnly,
    bool IsOnline,
    bool HasYindowsInstall,
    PartitionDetailInfo[] Partitions
);

public sealed record BootDeploymentStatus(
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

public interface IDiskManagementService {
    PhysicalDiskInfo[] GetPhysicalDisks();
    DiskDetailInfo[] GetDetailedDiskInventory() => Array.Empty<DiskDetailInfo>();
    bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message);
    bool PrepareAndFormatBootableDisk(int diskIndex, out string? assignedDriveLetter, out bool bootloaderInstalled, out string message) {
        bootloaderInstalled = false;
        return PrepareAndFormatDisk(diskIndex, out assignedDriveLetter, out message);
    }
    bool PrepareAndFormatBootableDisk(
        int diskIndex,
        out string? assignedDriveLetter,
        out BootDeploymentStatus bootStatus,
        out string message
    ) {
        bool ok = PrepareAndFormatBootableDisk(diskIndex, out assignedDriveLetter, out bool installed, out message);
        bootStatus = installed
            ? new BootDeploymentStatus(true, true, true, true, true, message)
            : new BootDeploymentStatus(false, false, false, false, false, message);
        return ok;
    }
    bool TryAssignDriveLetter(int diskIndex, int partitionIndex, string newDriveLetter, out string message) {
        message = "Drive letter reassignment is unavailable.";
        return false;
    }
    bool TryFormatPartition(int diskIndex, int partitionIndex, string fileSystem, out string message) {
        message = "Partition formatting is unavailable.";
        return false;
    }
    void RescanDisks() { }
    BootableDriveInfo[] DiscoverBootableDrives() => Array.Empty<BootableDriveInfo>();
    PersistedDriveMapping[] GetPersistedDriveMappings() => Array.Empty<PersistedDriveMapping>();
    bool RemovePersistedDriveMapping(string letterOrKey, out string message) {
        message = "Drive mapping service is unavailable.";
        return false;
    }
    int PruneOfflineDriveMappings(out string message) {
        message = "Drive mapping service is unavailable.";
        return 0;
    }
    bool SwitchBootedOsDrive(string driveRoot, out string message) {
        message = "Drive switch service is unavailable.";
        return false;
    }
}

public interface IEntropyProvider {
    bool IsHardwareBacked { get; }
    void FillBytes(Span<byte> destination);
    void StirEntropy(ulong sample);
}
