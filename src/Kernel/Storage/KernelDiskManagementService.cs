#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Storage;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Vfs;

namespace yggdrasilKernel.Kernel.Storage;

/// <summary>
/// Kernel-backed disk discovery, Windows 10-style bootable GPT partitioning, Limine UEFI/BIOS bootloader
/// deployment, bootable-drive probing, and centralized .metaDisk management.
/// </summary>
public sealed class KernelDiskManagementService : IDiskManagementService {
    private const string LogSource = "KernelDiskMgmt";
    private const string LimineHddResourceName = "Yggdrasil.Bootloader.limine-bios-hdd.bin";
    private const string TempEspMountPoint = "/Device/InstallEsp";
    private const string TempProbeMountPoint = "/Device/BootProbe";
    private const ulong MinInstallDiskSectors = 8192; // 4 MiB legacy floor
    private const ulong MinBootableDiskBytes = 256UL * 1024UL * 1024UL; // 256 MiB for ESP + BIOS Boot + Meta + Data
    private const int CopyBufferBytes = 65536;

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
        return PrepareAndFormatBootableDisk(diskIndex, out assignedDriveLetter, out bool _, out message);
    }

    public bool PrepareAndFormatBootableDisk(
        int diskIndex,
        out string? assignedDriveLetter,
        out bool bootloaderInstalled,
        out string message
    ) {
        bool ok = PrepareAndFormatBootableDisk(diskIndex, out assignedDriveLetter, out BootDeploymentStatus bootStatus, out message);
        bootloaderInstalled = bootStatus.IsAnyBootable;
        return ok;
    }

    public bool PrepareAndFormatBootableDisk(
        int diskIndex,
        out string? assignedDriveLetter,
        out BootDeploymentStatus bootStatus,
        out string message
    ) {
        assignedDriveLetter = null;
        bootStatus = new BootDeploymentStatus(false, false, false, false, false, "Boot files not deployed.");

        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        if (diskIndex < 0 || diskIndex >= devices.Count) {
            message = $"Disk {diskIndex} does not exist.";
            return false;
        }

        IBlockDevice disk = devices[diskIndex];
        ulong totalBytes = disk.BlockCount * disk.BlockSize;
        if (disk.BlockSize != 512 || disk.BlockCount < MinInstallDiskSectors) {
            message = $"Disk {diskIndex} ({disk.Name}) has unsupported sector size ({disk.BlockSize} B) or is too small.";
            return false;
        }

        if (totalBytes < MinBootableDiskBytes) {
            message = $"Disk {diskIndex} ({disk.Name}) must be at least 256 MiB for bootable Windows 10-style partitioning.";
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

        if (!DiskFormatter.TryCreateWindows10BootableLayout(
                disk,
                out Partition? espPartition,
                out Partition? biosBootPartition,
                out Partition? metadataPartition,
                out Partition? dataPartition,
                out string layoutError)
            || espPartition is null
            || biosBootPartition is null
            || metadataPartition is null
            || dataPartition is null) {
            message = string.IsNullOrEmpty(layoutError)
                ? $"Failed to create Windows 10-style GPT layout on Disk {diskIndex}."
                : layoutError;
            _log?.Warning(LogSource, message);
            return false;
        }

        YVolumeManager.RegisterMetadataPartition(metadataPartition);
        ulong dataVolumeKey = YVolumeManager.ComputePartitionIdentityKey(dataPartition);

        // Install Legacy BIOS Limine stage 1 + stage 2 into LBA 0 and BIOS Boot partition.
        bool biosOk = false;
        byte[]? limineHdd = LoadEmbeddedLimineBiosHdd();
        if (limineHdd is not null && limineHdd.Length > 512) {
            biosOk = DiskFormatter.TryInstallLimineBiosBootSector(disk, biosBootPartition, limineHdd, out string biosErr);
            if (!biosOk) {
                _log?.Warning(LogSource, biosErr);
            }
        } else {
            _log?.Warning(LogSource, $"Embedded resource '{LimineHddResourceName}' was not found; skipping BIOS MBR boot sector.");
        }

        // Copy UEFI + BIOS Limine payloads and kernel ELF from the mounted Live ISO into the new ESP.
        DeployBootFilesToEsp(
            espPartition,
            dataVolumeKey,
            out bool copiedEfi,
            out bool copiedSys,
            out bool copiedKernel,
            out bool wroteConfig,
            out string espMsg);
        if (!copiedEfi || !copiedKernel || !wroteConfig) {
            _log?.Warning(LogSource, espMsg);
        }

        bootStatus = new BootDeploymentStatus(
            KernelCopied: copiedKernel,
            ConfigWritten: wroteConfig,
            EfiLoaderCopied: copiedEfi,
            BiosStageWritten: biosOk,
            BiosSysCopied: copiedSys,
            DiagnosticMessage: espMsg);

        string driveName = !YVolumeManager.TryGetVolumePath("C", out _)
            ? "C"
            : YVolumeManager.GetNextAvailableDriveLetter();
        if (driveName.Length == 0) {
            message = $"Disk {diskIndex} was formatted, but no drive letter is available.";
            _log?.Warning(LogSource, message);
            return false;
        }

        int volumeNumber = YVolumeManager.GetNextMountNumber();
        string dataMountPath = $"/Device/HarddiskVolume{volumeNumber}";
        if (!YVolumeManager.MountVolume(dataPartition, dataMountPath, driveName)) {
            message = $"Disk {diskIndex} was formatted, but mounting as {driveName}:\\ failed.";
            _log?.Warning(LogSource, message);
            return false;
        }

        // Always preset SELF|C|<key> so this disk identifies as C:\ when booted standalone.
        YVolumeManager.WriteInitialSelfTag(dataMountPath, "C", dataVolumeKey);
        SystemVolumeService.InvalidateDriveSpaceCache($"{driveName}:\\");
        assignedDriveLetter = driveName;

        string bootSummary = (bootStatus.IsUefiBootable, bootStatus.IsBiosBootable) switch {
            (true, true) => "UEFI+BIOS bootloader installed",
            (true, false) => "UEFI bootloader installed (BIOS incomplete)",
            (false, true) => "BIOS bootloader installed (UEFI incomplete)",
            _ => $"bootloader NOT bootable ({espMsg})"
        };
        message = $"Disk {diskIndex} ({disk.Name}) formatted (ESP+BIOS+Meta+Data), mounted as {driveName}:\\, {bootSummary}.";
        _log?.Info(LogSource, message);
        return true;
    }

    public BootableDriveInfo[] DiscoverBootableDrives() {
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        List<BootableDriveInfo> results = new(devices.Count);

        for (int diskIndex = 0; diskIndex < devices.Count; diskIndex++) {
            IBlockDevice disk = devices[diskIndex];
            string devName = string.IsNullOrWhiteSpace(disk.Name) ? $"Disk {diskIndex}" : disk.Name;
            ulong totalBytes = disk.BlockCount * disk.BlockSize;
            bool isOptical = disk.BlockSize == 2048 || devName.StartsWith("cdrom", StringComparison.OrdinalIgnoreCase);

            if (isOptical) {
                results.Add(ProbeOpticalDrive(diskIndex, disk, devName, totalBytes));
                continue;
            }

            results.Add(ProbeFixedOrRemovableDrive(diskIndex, disk, devName, totalBytes));
        }

        return results.ToArray();
    }

    public DiskDetailInfo[] GetDetailedDiskInventory() {
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        List<DiskDetailInfo> result = new(devices.Count);

        for (int diskIndex = 0; diskIndex < devices.Count; diskIndex++) {
            IBlockDevice disk = devices[diskIndex];
            string devName = string.IsNullOrWhiteSpace(disk.Name) ? $"Disk {diskIndex}" : disk.Name;
            uint blockSize = (uint)disk.BlockSize;
            ulong blockCount = disk.BlockCount;
            ulong totalBytes = blockCount * blockSize;
            bool isOptical = blockSize == 2048 || devName.StartsWith("cdrom", StringComparison.OrdinalIgnoreCase);
            bool isRemovable = isOptical || YVolumeManager.IsRemovableDevice(disk);
            string mediaType = isOptical ? "Optical" : (isRemovable ? "Removable" : "Basic");
            string tableType = isOptical
                ? "ISO9660"
                : blockSize == 512 && Gpt.IsGpt(disk)
                    ? "GPT"
                    : blockSize == 512 && Mbr.IsMbr(disk)
                        ? "MBR"
                        : "RAW";

            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
            List<PartitionDetailInfo> detailParts = new(partitions.Count + 1);
            ulong allocatedBytes = 0;
            bool hasInstall = false;
            bool diskReadOnly = isOptical;

            // Sort by StartSector so graphical unallocated gaps match physical disk layout.
            List<Partition> sortedParts = new(partitions.Count);
            for (int i = 0; i < partitions.Count; i++) {
                sortedParts.Add(partitions[i]);
            }
            sortedParts.Sort((a, b) => a.StartSector.CompareTo(b.StartSector));

            ulong cursorSector = blockSize == 512 ? 2048UL : 0UL;
            for (int p = 0; p < sortedParts.Count; p++) {
                Partition part = sortedParts[p];
                ulong partBytes = part.BlockCount * blockSize;
                allocatedBytes += partBytes;

                if (!isOptical && part.StartSector > cursorSector && (part.StartSector - cursorSector) * blockSize >= 1024UL * 1024UL) {
                    ulong gapSectors = part.StartSector - cursorSector;
                    detailParts.Add(new PartitionDetailInfo(
                        PartitionIndex: -1,
                        Name: "Unallocated",
                        Role: "Unallocated",
                        FileSystem: string.Empty,
                        DriveLetter: null,
                        VolumeLabel: string.Empty,
                        Status: "Unallocated",
                        StartSector: cursorSector,
                        SectorCount: gapSectors,
                        TotalBytes: gapSectors * blockSize,
                        FreeBytes: gapSectors * blockSize,
                        IsReadOnly: false,
                        IsBootable: false,
                        IsSystem: false,
                        IsUnallocated: true,
                        RegionTypeId: 0
                    ));
                }

                string? mountPoint = YVolumeManager.GetMountPointForPartition(part);
                string? driveLetter = null;
                bool isReadOnly = isOptical;
                ulong freeBytes = 0;
                string fsLabel = isOptical ? "CDFS" : "RAW";
                string volLabel = string.Empty;
                string status = "Healthy";
                string role = "Primary";
                bool isSystem = false;
                bool isBootable = false;
                int regionTypeId = 1; // Primary partition (Blob[6] navy #000080)

                if (DiskFormatter.IsEfiSystemPartition(part)) {
                    role = "EFI System";
                    fsLabel = "FAT32";
                    status = "Healthy (EFI System Partition)";
                    isSystem = true;
                    isBootable = true;
                    regionTypeId = 4; // Logical / blue highlight to distinguish system partition
                } else if (DiskFormatter.IsBiosBootPartition(part)) {
                    role = "BIOS Boot";
                    fsLabel = "RAW";
                    status = "Healthy (BIOS Boot)";
                    isSystem = true;
                    isBootable = true;
                    regionTypeId = 2;
                } else if (YVolumeManager.IsMetadataPartition(part)) {
                    role = "Yggdrasil Meta";
                    fsLabel = "YVMETA";
                    status = "Healthy (Metadata Partition)";
                    isSystem = true;
                    regionTypeId = 22; // Purple
                } else if (!string.IsNullOrEmpty(mountPoint)) {
                    string rawLetter = YVolumeManager.GetDriveLetterForMount(mountPoint);
                    if (rawLetter.Length > 0) {
                        driveLetter = rawLetter;
                        string root = $"{rawLetter}:\\";
                        isReadOnly = isOptical || _volumes.IsDriveReadOnly(root);
                        if (isReadOnly) {
                            diskReadOnly = diskReadOnly || isOptical;
                        }
                        DriveSpaceInfo spaceInfo = _volumes.GetDriveSpaceInfo(root);
                        if (spaceInfo.State == DriveSpaceState.Known) {
                            freeBytes = spaceInfo.FreeBytes;
                            if (spaceInfo.TotalBytes > 0) {
                                partBytes = spaceInfo.TotalBytes;
                            }
                        }
                        fsLabel = isOptical ? "CDFS" : "FAT32";
                        if (_fileSystem.FileExists(root + @"Yindows\install.meta")
                            || _fileSystem.FileExists(root + @"Yindows\Config\system.reg.a")) {
                            hasInstall = true;
                            isBootable = true;
                            volLabel = "Yindows";
                            status = isReadOnly ? "Healthy (Live Media)" : "Healthy (Boot, Primary)";
                        } else if (isReadOnly) {
                            volLabel = "Live ISO";
                            status = "Healthy (Read-Only)";
                        } else {
                            volLabel = "Local Disk";
                            status = "Healthy (Primary Partition)";
                        }
                    } else {
                        fsLabel = isOptical ? "CDFS" : "FAT32";
                        status = "Healthy (Unmounted)";
                    }
                } else {
                    status = "Healthy (Unmounted)";
                    regionTypeId = 21;
                }

                // Original index within StorageManager.GetPartitions(disk) for actions.
                int originalIndex = -1;
                for (int oi = 0; oi < partitions.Count; oi++) {
                    if (ReferenceEquals(partitions[oi], part)) {
                        originalIndex = oi;
                        break;
                    }
                }

                detailParts.Add(new PartitionDetailInfo(
                    PartitionIndex: originalIndex,
                    Name: string.IsNullOrWhiteSpace(part.Name) ? $"{devName}p{Math.Max(0, originalIndex)}" : part.Name,
                    Role: role,
                    FileSystem: fsLabel,
                    DriveLetter: driveLetter,
                    VolumeLabel: volLabel,
                    Status: status,
                    StartSector: part.StartSector,
                    SectorCount: part.BlockCount,
                    TotalBytes: partBytes,
                    FreeBytes: freeBytes,
                    IsReadOnly: isReadOnly,
                    IsBootable: isBootable,
                    IsSystem: isSystem,
                    IsUnallocated: false,
                    RegionTypeId: regionTypeId
                ));

                ulong endSector = part.StartSector + part.BlockCount;
                if (endSector > cursorSector) {
                    cursorSector = endSector;
                }
            }

            if (!isOptical && blockCount > cursorSector && (blockCount - cursorSector) * blockSize >= 1024UL * 1024UL) {
                ulong tailSectors = blockCount - cursorSector;
                detailParts.Add(new PartitionDetailInfo(
                    PartitionIndex: -1,
                    Name: "Unallocated",
                    Role: "Unallocated",
                    FileSystem: string.Empty,
                    DriveLetter: null,
                    VolumeLabel: string.Empty,
                    Status: "Unallocated",
                    StartSector: cursorSector,
                    SectorCount: tailSectors,
                    TotalBytes: tailSectors * blockSize,
                    FreeBytes: tailSectors * blockSize,
                    IsReadOnly: false,
                    IsBootable: false,
                    IsSystem: false,
                    IsUnallocated: true,
                    RegionTypeId: 0
                ));
            } else if (sortedParts.Count == 0 && totalBytes > 0) {
                detailParts.Add(new PartitionDetailInfo(
                    PartitionIndex: -1,
                    Name: "Unallocated",
                    Role: "Unallocated",
                    FileSystem: string.Empty,
                    DriveLetter: null,
                    VolumeLabel: string.Empty,
                    Status: "Not Initialized",
                    StartSector: 0,
                    SectorCount: blockCount,
                    TotalBytes: totalBytes,
                    FreeBytes: totalBytes,
                    IsReadOnly: isOptical,
                    IsBootable: false,
                    IsSystem: false,
                    IsUnallocated: true,
                    RegionTypeId: 0
                ));
            }

            ulong unallocatedBytes = totalBytes >= allocatedBytes ? totalBytes - allocatedBytes : 0;
            result.Add(new DiskDetailInfo(
                DiskIndex: diskIndex,
                DeviceName: devName,
                MediaType: mediaType,
                PartitionTable: tableType,
                Status: isOptical ? "Online (Read-Only)" : "Online",
                BlockSize: blockSize,
                BlockCount: blockCount,
                TotalBytes: totalBytes,
                AllocatedBytes: allocatedBytes,
                UnallocatedBytes: unallocatedBytes,
                IsRemovable: isRemovable,
                IsReadOnly: diskReadOnly,
                IsOnline: true,
                HasYindowsInstall: hasInstall,
                Partitions: detailParts.ToArray()
            ));
        }

        return result.ToArray();
    }

    public bool TryAssignDriveLetter(int diskIndex, int partitionIndex, string newDriveLetter, out string message) {
        if (!YVolumeManager.TryNormalizeDriveName(newDriveLetter, out string normalized)) {
            message = "Drive letter must be 1-2 ASCII letters (e.g. E or G).";
            return false;
        }

        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        if (diskIndex < 0 || diskIndex >= devices.Count) {
            message = $"Disk {diskIndex} does not exist.";
            return false;
        }

        IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(devices[diskIndex]);
        if (partitionIndex < 0 || partitionIndex >= partitions.Count) {
            message = $"Partition {partitionIndex} on Disk {diskIndex} does not exist.";
            return false;
        }

        Partition part = partitions[partitionIndex];
        if (DiskFormatter.IsEfiSystemPartition(part)
            || DiskFormatter.IsBiosBootPartition(part)
            || YVolumeManager.IsMetadataPartition(part)) {
            message = "Protected system/metadata partitions cannot be assigned a drive letter.";
            return false;
        }

        string? mountPoint = YVolumeManager.GetMountPointForPartition(part);
        if (string.IsNullOrEmpty(mountPoint)) {
            int volNum = YVolumeManager.GetNextMountNumber();
            string newMount = $"/Device/HarddiskVolume{volNum}";
            if (!YVolumeManager.MountVolume(part, newMount, normalized)) {
                message = $"Failed to mount partition {diskIndex}:{partitionIndex} as {normalized}:\\.";
                return false;
            }
            message = $"Mounted and assigned {normalized}:\\ to Disk {diskIndex} partition {partitionIndex}.";
            _log?.Info(LogSource, message);
            return true;
        }

        YVolumeManager.AssignDriveLetter(normalized, mountPoint);
        SystemVolumeService.InvalidateDriveSpaceCache($"{normalized}:\\");
        message = $"Assigned drive letter {normalized}:\\ to Disk {diskIndex} partition {partitionIndex}.";
        _log?.Info(LogSource, message);
        return true;
    }

    public bool TryFormatPartition(int diskIndex, int partitionIndex, string fileSystem, out string message) {
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        if (diskIndex < 0 || diskIndex >= devices.Count) {
            message = $"Disk {diskIndex} does not exist.";
            return false;
        }

        IBlockDevice disk = devices[diskIndex];
        if (disk.BlockSize == 2048 || disk.Name.StartsWith("cdrom", StringComparison.OrdinalIgnoreCase)) {
            message = "Optical/read-only media cannot be formatted.";
            return false;
        }

        IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
        if (partitionIndex < 0 || partitionIndex >= partitions.Count) {
            message = $"Partition {partitionIndex} on Disk {diskIndex} does not exist.";
            return false;
        }

        Partition part = partitions[partitionIndex];
        if (DiskFormatter.IsEfiSystemPartition(part)
            || DiskFormatter.IsBiosBootPartition(part)
            || YVolumeManager.IsMetadataPartition(part)) {
            message = "Refusing to format a protected system/EFI/metadata partition.";
            return false;
        }

        string? mountPoint = YVolumeManager.GetMountPointForPartition(part);
        string existingLetter = string.IsNullOrEmpty(mountPoint) ? string.Empty : YVolumeManager.GetDriveLetterForMount(mountPoint);
        if (existingLetter.Length > 0 && _volumes.IsDriveReadOnly($"{existingLetter}:\\")) {
            message = $"Volume {existingLetter}:\\ is read-only and cannot be formatted.";
            return false;
        }

        if (!string.IsNullOrEmpty(mountPoint)) {
            VfsManager.TryUnmount(mountPoint);
        }

        string fs = string.IsNullOrWhiteSpace(fileSystem) ? DiskFormatter.FatFilesystemName : fileSystem.Trim();
        if (!DiskFormatter.TryFormatNewVolume(part, fs)) {
            message = $"Formatting Disk {diskIndex} partition {partitionIndex} as {fs} failed.";
            _log?.Warning(LogSource, message);
            return false;
        }

        YVolumeManager.RefreshMetadataAfterFormat(part);
        string assignLetter = existingLetter.Length > 0 ? existingLetter : YVolumeManager.GetNextAvailableDriveLetter();
        string targetMount = !string.IsNullOrEmpty(mountPoint) ? mountPoint : $"/Device/HarddiskVolume{YVolumeManager.GetNextMountNumber()}";
        if (assignLetter.Length > 0 && YVolumeManager.MountVolume(part, targetMount, assignLetter)) {
            SystemVolumeService.InvalidateDriveSpaceCache($"{assignLetter}:\\");
            message = $"Formatted Disk {diskIndex} partition {partitionIndex} as {fs} and mounted as {assignLetter}:\\.";
        } else {
            message = $"Formatted Disk {diskIndex} partition {partitionIndex} as {fs}.";
        }
        _log?.Info(LogSource, message);
        return true;
    }

    public void RescanDisks() {
        _log?.Info(LogSource, "Rescanning disk inventory and invalidating space cache.");
        SystemVolumeService.InvalidateDriveSpaceCache();
    }

    public PersistedDriveMapping[] GetPersistedDriveMappings() => YVolumeManager.GetPersistedDriveMappings();

    public bool RemovePersistedDriveMapping(string letterOrKey, out string message) =>
        YVolumeManager.RemovePersistedDriveMapping(letterOrKey, out message);

    public int PruneOfflineDriveMappings(out string message) =>
        YVolumeManager.PruneOfflineDriveMappings(out message);

    public bool SwitchBootedOsDrive(string driveRoot, out string message) =>
        YVolumeManager.SwitchBootedOsVolume(driveRoot, out message);

    private static BootableDriveInfo ProbeOpticalDrive(int diskIndex, IBlockDevice disk, string devName, ulong totalBytes) {
        IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
        string? dataLetter = null;
        bool hasEfi = false;
        bool hasBiosSys = false;
        bool hasKernel = false;

        for (int p = 0; p < partitions.Count; p++) {
            string? mountPoint = YVolumeManager.GetMountPointForPartition(partitions[p]);
            if (string.IsNullOrEmpty(mountPoint)) {
                continue;
            }

            string letter = YVolumeManager.GetDriveLetterForMount(mountPoint);
            if (letter.Length > 0) {
                dataLetter = letter;
            }

            string root = mountPoint.TrimEnd('/');
            hasEfi |= SafeFileExists(root + "/EFI/BOOT/BOOTX64.EFI");
            hasBiosSys |= SafeFileExists(root + "/boot/limine/limine-bios.sys") || SafeFileExists(root + "/boot/limine/limine-bios-cd.bin");
            hasKernel |= SafeFileExists(root + "/boot/yggdrasilKernel.elf");
        }

        bool hasBoot = hasEfi || hasBiosSys;
        string bootLabel = (hasEfi, hasBiosSys) switch {
            (true, true) => "Limine (UEFI+BIOS)",
            (true, false) => "Limine (UEFI)",
            (false, true) => "Limine (BIOS)",
            _ => "None"
        };

        return new BootableDriveInfo(
            DiskIndex: diskIndex,
            DeviceName: devName,
            MediaType: "Optical",
            PartitionTable: "ISO9660",
            DataDriveLetter: dataLetter,
            HasOs: hasKernel,
            OsLabel: hasKernel ? "Yggdrasil (Live)" : "None",
            HasPreOs: hasKernel,
            HasBootloader: hasBoot,
            BootloaderLabel: bootLabel,
            HasMetadataPartition: false,
            TotalBytes: totalBytes);
    }

    private BootableDriveInfo ProbeFixedOrRemovableDrive(int diskIndex, IBlockDevice disk, string devName, ulong totalBytes) {
        string mediaType = YVolumeManager.IsRemovableDevice(disk) ? "Removable" : "Fixed";
        string tableType = disk.BlockSize == 512 && Gpt.IsGpt(disk)
            ? "GPT"
            : disk.BlockSize == 512 && Mbr.IsMbr(disk)
                ? "MBR"
                : "RAW";

        bool hasBiosLimineSector = false;
        bool hasMbrSig = false;
        if (disk.BlockSize == 512 && disk.BlockCount >= 1) {
            try {
                byte[] lba0 = new byte[512];
                disk.ReadBlock(0, 1, lba0);
                hasMbrSig = lba0[510] == 0x55 && lba0[511] == 0xAA;
                hasBiosLimineSector = hasMbrSig
                    && lba0[3] == (byte)'L'
                    && lba0[4] == (byte)'I'
                    && lba0[5] == (byte)'M'
                    && lba0[6] == (byte)'I'
                    && lba0[7] == (byte)'N'
                    && lba0[8] == (byte)'E';
            } catch (Exception) {
                hasBiosLimineSector = false;
            }
        }

        IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
        bool hasMeta = false;
        bool hasEfiLoader = false;
        bool hasForeignEfi = false;
        bool hasBiosSys = false;
        bool hasKernel = false;
        bool hasYggOs = false;
        bool hasForeignWin = false;
        bool hasForeignLinux = false;
        string? dataLetter = null;

        for (int p = 0; p < partitions.Count; p++) {
            Partition part = partitions[p];
            if (YVolumeManager.IsMetadataPartition(part)) {
                hasMeta = true;
                continue;
            }

            if (DiskFormatter.IsBiosBootPartition(part)) {
                continue;
            }

            if (DiskFormatter.IsEfiSystemPartition(part)) {
                ProbeEspPartition(part, ref hasEfiLoader, ref hasForeignEfi, ref hasBiosSys, ref hasKernel);
                continue;
            }

            string? mountPoint = YVolumeManager.GetMountPointForPartition(part);
            if (string.IsNullOrEmpty(mountPoint)) {
                continue;
            }

            string letter = YVolumeManager.GetDriveLetterForMount(mountPoint);
            if (letter.Length > 0 && dataLetter is null) {
                dataLetter = letter;
            }

            string root = mountPoint.TrimEnd('/');
            if (SafeFileExists(root + "/Yindows/install.meta")
                || SafeFileExists(root + "/Yindows/Config/system.reg.a")
                || SafeFileExists(root + "/Yindows/Config/system.reg.b")) {
                hasYggOs = true;
            } else if (SafeFileExists(root + "/Windows/System32/ntoskrnl.exe")
                || SafeFileExists(root + "/Windows/System32/winload.efi")
                || SafeFileExists(root + "/Windows/explorer.exe")) {
                hasForeignWin = true;
            } else if (SafeFileExists(root + "/boot/vmlinuz")
                || SafeFileExists(root + "/etc/os-release")) {
                hasForeignLinux = true;
            }

            if (!hasKernel && SafeFileExists(root + "/boot/yggdrasilKernel.elf")) {
                hasKernel = true;
            }
            if (!hasEfiLoader && SafeFileExists(root + "/EFI/BOOT/BOOTX64.EFI")) {
                hasEfiLoader = true;
            }
        }

        bool uefiBootable = hasEfiLoader && hasKernel;
        bool biosBootable = hasBiosLimineSector && hasBiosSys && hasKernel;
        bool hasBootloader = uefiBootable || biosBootable || hasForeignEfi;
        string bootLabel;
        if (uefiBootable && biosBootable) {
            bootLabel = "Limine (UEFI+BIOS)";
        } else if (uefiBootable) {
            bootLabel = "Limine (UEFI)";
        } else if (biosBootable) {
            bootLabel = "Limine (BIOS)";
        } else if (hasEfiLoader || hasBiosLimineSector) {
            bootLabel = hasBiosLimineSector && !hasBiosSys && !hasEfiLoader
                ? "Limine (BIOS MBR only)"
                : "Limine (Incomplete)";
        } else if (hasForeignEfi) {
            bootLabel = "External (EFI)";
        } else if (hasMbrSig && partitions.Count > 0) {
            bootLabel = "None (MBR sig only)";
        } else {
            bootLabel = "None";
        }

        bool hasOs = hasYggOs || hasForeignWin || hasForeignLinux;
        string osLabel = hasYggOs
            ? "Yggdrasil"
            : hasForeignWin
                ? "Windows [External]"
                : hasForeignLinux
                    ? "Linux [External]"
                    : "None";

        return new BootableDriveInfo(
            DiskIndex: diskIndex,
            DeviceName: devName,
            MediaType: mediaType,
            PartitionTable: tableType,
            DataDriveLetter: dataLetter,
            HasOs: hasOs,
            OsLabel: osLabel,
            HasPreOs: hasYggOs || hasKernel,
            HasBootloader: hasBootloader,
            BootloaderLabel: bootLabel,
            HasMetadataPartition: hasMeta,
            TotalBytes: totalBytes);
    }

    private static void ProbeEspPartition(
        Partition esp,
        ref bool hasEfiLoader,
        ref bool hasForeignEfi,
        ref bool hasBiosSys,
        ref bool hasKernel
    ) {
        string? existingMount = YVolumeManager.GetMountPointForPartition(esp);
        bool mountedTemp = false;
        string root;

        if (!string.IsNullOrEmpty(existingMount)) {
            root = existingMount.TrimEnd('/');
        } else {
            if (!VfsManager.TryMount(DiskFormatter.FatFilesystemName, esp, MountFlags.ReadOnly, TempProbeMountPoint, out _)) {
                return;
            }
            mountedTemp = true;
            root = TempProbeMountPoint;
        }

        try {
            if (SafeFileExists(root + "/EFI/BOOT/BOOTX64.EFI")) {
                hasEfiLoader = true;
            }
            if (SafeFileExists(root + "/EFI/Microsoft/Boot/bootmgfw.efi")
                || SafeFileExists(root + "/EFI/ubuntu/grubx64.efi")
                || SafeFileExists(root + "/EFI/fedora/grubx64.efi")) {
                hasForeignEfi = true;
            }
            if (SafeFileExists(root + "/boot/limine/limine-bios.sys") || SafeFileExists(root + "/limine-bios.sys")) {
                hasBiosSys = true;
            }
            if (SafeFileExists(root + "/boot/yggdrasilKernel.elf")) {
                hasKernel = true;
            }
        } finally {
            if (mountedTemp) {
                VfsManager.TryUnmount(TempProbeMountPoint);
            }
        }
    }

    private bool DeployBootFilesToEsp(
        Partition espPartition,
        ulong dataVolumeKey,
        out bool copiedEfi,
        out bool copiedSys,
        out bool copiedKernel,
        out bool wroteConfig,
        out string statusMessage
    ) {
        copiedEfi = false;
        copiedSys = false;
        copiedKernel = false;
        wroteConfig = false;

        string? liveRoot = FindLiveBootMediaMount();
        if (string.IsNullOrEmpty(liveRoot)) {
            statusMessage = "No mounted ISO/source media containing /boot/yggdrasilKernel.elf or /EFI/BOOT/BOOTX64.EFI was found.";
            return false;
        }

        if (!VfsManager.TryMount(DiskFormatter.FatFilesystemName, espPartition, MountFlags.None, TempEspMountPoint, out _)) {
            statusMessage = "Could not mount newly formatted EFI System Partition.";
            return false;
        }

        try {
            EnsureVfsDirectory(TempEspMountPoint + "/EFI");
            EnsureVfsDirectory(TempEspMountPoint + "/EFI/BOOT");
            EnsureVfsDirectory(TempEspMountPoint + "/boot");
            EnsureVfsDirectory(TempEspMountPoint + "/boot/limine");

            copiedEfi = TryStreamCopy(liveRoot + "/EFI/BOOT/BOOTX64.EFI", TempEspMountPoint + "/EFI/BOOT/BOOTX64.EFI");
            copiedSys = TryStreamCopy(liveRoot + "/boot/limine/limine-bios.sys", TempEspMountPoint + "/boot/limine/limine-bios.sys");
            copiedKernel = TryStreamCopy(liveRoot + "/boot/yggdrasilKernel.elf", TempEspMountPoint + "/boot/yggdrasilKernel.elf");

            string limineConf =
                "timeout: 0\n\n"
                + "/yggdrasilKernel\n"
                + "    protocol: limine\n"
                + $"    cmdline: yggdrasil.boot=installed yggdrasil.root={dataVolumeKey.ToString("X16", CultureInfo.InvariantCulture)}\n"
                + "    path: boot():/boot/yggdrasilKernel.elf\n";
            File.WriteAllText(TempEspMountPoint + "/boot/limine/limine.conf", limineConf);
            File.WriteAllText(TempEspMountPoint + "/limine.conf", limineConf);
            wroteConfig = true;

            if (!copiedEfi || !copiedKernel || !copiedSys) {
                statusMessage = $"BOOTX64.EFI={copiedEfi}, limine-bios.sys={copiedSys}, kernel={copiedKernel}, config={wroteConfig}.";
                return copiedEfi && copiedKernel && wroteConfig;
            }

            statusMessage = "Deployed UEFI/BIOS Limine files, config, and kernel ELF to ESP.";
            return true;
        } catch (IOException ex) {
            statusMessage = $"Failed copying boot files to ESP (I/O): {ex.Message}";
            return false;
        } catch (UnauthorizedAccessException ex) {
            statusMessage = $"Failed copying boot files to ESP (access denied): {ex.Message}";
            return false;
        } catch (InvalidOperationException ex) {
            statusMessage = $"Failed copying boot files to ESP: {ex.Message}";
            return false;
        } finally {
            VfsManager.TryUnmount(TempEspMountPoint);
        }
    }

    private static string? FindLiveBootMediaMount() {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        for (int i = 0; i < mounts.Count; i++) {
            string root = mounts[i].MountPoint.TrimEnd('/');
            if (SafeFileExists(root + "/boot/yggdrasilKernel.elf")
                || SafeFileExists(root + "/EFI/BOOT/BOOTX64.EFI")) {
                return root;
            }
        }
        return null;
    }

    private static void EnsureVfsDirectory(string path) {
        if (!Directory.Exists(path)) {
            Directory.CreateDirectory(path);
        }
    }

    private static bool TryStreamCopy(string sourcePath, string destinationPath) {
        if (!SafeFileExists(sourcePath)) {
            return false;
        }

        try {
            byte[] buffer = new byte[CopyBufferBytes];
            long totalCopied = 0;
            using FileStream input = File.OpenRead(sourcePath);
            using FileStream output = File.Create(destinationPath);
            while (true) {
                int read = input.Read(buffer, 0, buffer.Length);
                if (read <= 0) {
                    break;
                }
                output.Write(buffer, 0, read);
                totalCopied += read;
            }
            output.Flush();
            return totalCopied > 0;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private static byte[]? LoadEmbeddedLimineBiosHdd() {
        Assembly asm = typeof(KernelDiskManagementService).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(LimineHddResourceName);
        if (stream is null) {
            return null;
        }

        using MemoryStream ms = new();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static bool SafeFileExists(string path) {
        try {
            return File.Exists(path);
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }
}
