#nullable enable
using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Storage;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Vfs;

namespace yggdrasilKernel.Kernel.Storage;

/// <summary>
/// Kernel-backed disk discovery and destructive formatting service implementing <see cref="IDiskManagementService"/>.
/// </summary>
public sealed class KernelDiskManagementService : IDiskManagementService {
    private const string LogSource = "KernelDiskMgmt";
    private const ulong MinInstallDiskSectors = 8192; // 4 MiB at 512 bytes/sector

    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IKernelLog? _log;

    public KernelDiskManagementService(
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IKernelLog? log = null
    ) {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _log = log;
    }

    public PhysicalDiskInfo[] GetPhysicalDisks() {
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        List<PhysicalDiskInfo> result = new(devices.Count);

        for (int diskIndex = 0; diskIndex < devices.Count; diskIndex++) {
            IBlockDevice disk = devices[diskIndex];
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
            List<string> driveLetters = new();
            bool hasInstall = false;

            for (int partIndex = 0; partIndex < partitions.Count; partIndex++) {
                Partition partition = partitions[partIndex];
                string? mountPoint = YVolumeManager.GetMountPointForPartition(partition);
                if (string.IsNullOrEmpty(mountPoint)) {
                    continue;
                }

                string drive = YVolumeManager.GetDriveLetterForMount(mountPoint);
                if (drive.Length == 0) {
                    continue;
                }

                driveLetters.Add(drive);
                string root = $"{drive}:\\";
                if (_fileSystem.FileExists(root + @"Yindows\install.meta")
                    || _fileSystem.FileExists(root + @"Yindows\Config\system.reg.a")) {
                    hasInstall = true;
                }
            }

            result.Add(new PhysicalDiskInfo(
                DiskIndex: diskIndex,
                DeviceName: string.IsNullOrWhiteSpace(disk.Name) ? $"Disk {diskIndex}" : disk.Name,
                BlockCount: disk.BlockCount,
                BlockSize: (uint)disk.BlockSize,
                TotalBytes: disk.BlockCount * disk.BlockSize,
                PartitionCount: partitions.Count,
                IsRemovable: YVolumeManager.IsRemovableDevice(disk),
                MountedDriveLetters: driveLetters.ToArray(),
                HasYindowsInstall: hasInstall));
        }

        return result.ToArray();
    }

    public bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message) {
        assignedDriveLetter = null;

        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        if (diskIndex < 0 || diskIndex >= devices.Count) {
            message = $"Disk {diskIndex} does not exist.";
            return false;
        }

        IBlockDevice disk = devices[diskIndex];
        if (disk.BlockSize != 512 || disk.BlockCount < MinInstallDiskSectors) {
            message = $"Disk {diskIndex} ({disk.Name}) has unsupported sector size ({disk.BlockSize} B) or is too small.";
            return false;
        }

        IReadOnlyList<Partition> existing = StorageManager.GetPartitions(disk);
        for (int index = 0; index < existing.Count; index++) {
            string? mountPoint = YVolumeManager.GetMountPointForPartition(existing[index]);
            if (string.IsNullOrEmpty(mountPoint)) {
                continue;
            }

            string drive = YVolumeManager.GetDriveLetterForMount(mountPoint);
            if (drive.Length > 0 && _volumes.IsDriveReadOnly($"{drive}:\\")) {
                message = $"Disk {diskIndex} ({drive}:\\) is read-only / optical media and cannot be formatted.";
                return false;
            }
        }

        if (!YVolumeManager.PrepareDiskForDestructiveOperation(disk)) {
            message = $"Disk {diskIndex} could not be prepared for destructive partitioning.";
            return false;
        }

        bool reserveMetadata = !YVolumeManager.IsRemovableDevice(disk);
        Partition? metadataPartition = null;
        Partition? dataPartition = null;

        bool layoutOk = existing.Count == 0
            ? DiskFormatter.TryInitializeDisk(disk, reserveMetadata, out metadataPartition, out dataPartition)
            : DiskFormatter.TryResetDisk(disk, reserveMetadata, out metadataPartition, out dataPartition);

        if (!layoutOk && existing.Count == 0) {
            layoutOk = DiskFormatter.TryResetDisk(disk, reserveMetadata, out metadataPartition, out dataPartition);
        }

        if (metadataPartition is not null) {
            YVolumeManager.RegisterMetadataPartition(metadataPartition);
        }

        if (!layoutOk || dataPartition is null) {
            message = $"Failed to partition Disk {diskIndex} ({disk.Name}).";
            _log?.Warning(LogSource, message);
            return false;
        }

        if (!DiskFormatter.TryFormatNewVolume(dataPartition)) {
            message = $"Disk {diskIndex} was partitioned, but FAT formatting failed.";
            _log?.Warning(LogSource, message);
            return false;
        }

        string driveName = !YVolumeManager.TryGetVolumePath("C", out _)
            ? "C"
            : YVolumeManager.GetNextAvailableDriveLetter();
        if (driveName.Length == 0) {
            message = $"Disk {diskIndex} was formatted, but no drive letter is available.";
            _log?.Warning(LogSource, message);
            return false;
        }

        int volumeNumber = YVolumeManager.GetNextMountNumber();
        if (!YVolumeManager.MountVolume(dataPartition, volumeNumber, driveName)) {
            message = $"Disk {diskIndex} was formatted, but mounting as {driveName}:\\ failed.";
            _log?.Warning(LogSource, message);
            return false;
        }

        SystemVolumeService.InvalidateDriveSpaceCache($"{driveName}:\\");
        assignedDriveLetter = driveName;
        message = $"Disk {diskIndex} ({disk.Name}) partitioned, formatted FAT, and mounted as {driveName}:\\.";
        _log?.Info(LogSource, message);
        return true;
    }
}
