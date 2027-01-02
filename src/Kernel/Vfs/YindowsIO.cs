#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Timers;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Storage;

namespace yggdrasilKernel.Kernel.Vfs;

public static class YVolumeManager {
    public const int MaxDriveNameLength = 2;
    private const ulong MinimumFixedDiskBytes = 1024UL * 1024 * 1024;
    private const ulong MinimumMetadataFileBytes = 500UL * 1024 * 1024;
    private const int RegistryCopies = 2;
    private const int RegistryHeaderSize = 28;
    private const uint RegistryVersion = 3;
    private static readonly int RegistryRecordSize = 25 + MaxDriveNameLength;
    private static readonly int MaximumRegistryRecords = GetDriveNameCapacity(MaxDriveNameLength);
    private static readonly int RegistryCopySectors = (RegistryHeaderSize + MaximumRegistryRecords * RegistryRecordSize + 511) / 512;
    private const string RegistryMagic = "YVMETA01";
    private const string RegistryFileName = "/.metaDisk";
    private const string SeedManifestFileName = "/.yggdrasil-seed-manifest.txt";

    private static readonly Dictionary<string, string> _driveLinks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> _currentDirectories = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> _readOnlyMounts = new(StringComparer.OrdinalIgnoreCase);
    private static Partition? _metadataPartition;
    private static ulong _bootedOsVolumeKey;
    private static IKernelLog? _log;

    public static string CurrentDrive { get; private set; } = "C";

    public static void ConfigureLog(IKernelLog? log) {
        _log = log;
    }

    private static void LogMessage(LogLevel level, string message) {
        if (_log is not null) {
            _log.Log(level, "YVolumeManager", message);
            return;
        }
        Cosmos.Kernel.System.Diagnostics.Log.WriteString($"[YVolumeManager] {message}\n");
    }

    public static bool IsMountReadOnly(string mountPoint) {
        string normalized = mountPoint.TrimEnd('/');
        if (_readOnlyMounts.Contains(normalized)) {
            return true;
        }
        try {
            if (File.Exists(normalized + SeedManifestFileName)) {
                _readOnlyMounts.Add(normalized);
                return true;
            }
        } catch (UnauthorizedAccessException) {
            _readOnlyMounts.Add(normalized);
            return true;
        } catch (IOException exception) {
            LogMessage(LogLevel.Debug, $"Seed manifest check on {normalized} failed: {exception.Message}");
        }
        return false;
    }

    public static void InitializeStorage(ulong bootedRootVolumeKey = 0) {
        _bootedOsVolumeKey = bootedRootVolumeKey;
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        if (devices.Count == 0) {
            LogMessage(LogLevel.Warning, "No storage devices found.");
            return;
        }

        _metadataPartition = FindMetadataPartition();
        for (int index = 0; index < devices.Count; index++) {
            IBlockDevice device = devices[index];
            if (StorageManager.GetPartitions(device).Count != 0) {
                continue;
            }

            bool removable = IsRemovableDevice(device);
            if (removable) {
                LogMessage(LogLevel.Info, $"{device.Name}: under 1 GiB; treating as removable and not creating a metadata partition.");
            }

            bool initialized = DiskFormatter.TryInitializeDisk(device, !removable && _metadataPartition is null,
                out Partition? metadata, out Partition? data);
            if (metadata is not null) {
                _metadataPartition = metadata;
                InitializeMetadataPartition(metadata);
            }
            if (!initialized) {
                LogMessage(LogLevel.Warning, $"{device.Name}: no partitions initialized; disk is not blank, unsupported, or too small.");
                continue;
            }

            if (data is not null && !DiskFormatter.TryFormatNewVolume(data)) {
                LogMessage(LogLevel.Error, $"{device.Name}: formatting the new data partition failed.");
            }
        }

        _metadataPartition = FindMetadataPartition();
        if (_metadataPartition is null) {
            for (int index = 0; index < devices.Count; index++) {
                IBlockDevice device = devices[index];
                if (IsRemovableDevice(device)) {
                    continue;
                }

                if (DiskFormatter.TryCreateMetadataPartition(device, out Partition? created)) {
                    _metadataPartition = created;
                    if (_metadataPartition is not null) {
                        InitializeMetadataPartition(_metadataPartition);
                    }
                    break;
                }
            }
        }

        if (_metadataPartition is null) {
            LogMessage(LogLevel.Warning, "No fixed-disk metadata partition is available; drive letters may not be persistent.");
        }

        List<Partition> volumes = new();
        devices = StorageManager.Devices;
        for (int deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++) {
            IBlockDevice device = devices[deviceIndex];
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(device);
            for (int partitionIndex = 0; partitionIndex < partitions.Count; partitionIndex++) {
                Partition partition = partitions[partitionIndex];
                if (ReferenceEquals(partition, _metadataPartition)
                    || IsMetadataPartition(partition)
                    || DiskFormatter.IsEfiSystemPartition(partition)
                    || DiskFormatter.IsBiosBootPartition(partition)) {
                    continue;
                }
                volumes.Add(partition);
            }
        }

        List<string> mountPaths = new();
        bool[] mounted = new bool[volumes.Count];
        bool[] isOptical = new bool[volumes.Count];
        int volumeNumber = 1;
        for (int index = 0; index < volumes.Count; index++) {
            Partition partition = volumes[index];
            string mountPath = $"/Device/HarddiskVolume{volumeNumber++}";
            mountPaths.Add(mountPath);

            bool opticalCandidate = IsOpticalPartition(partition);
            if (opticalCandidate) {
                if (VfsManager.TryMount(DiskFormatter.Iso9660FilesystemName, partition, MountFlags.ReadOnly, mountPath, out VfsMount? isoMount)) {
                    mounted[index] = true;
                    isOptical[index] = true;
                    _readOnlyMounts.Add(mountPath.TrimEnd('/'));
                    LogMessage(LogLevel.Info, $"Mounted ISO9660 {partition.Name} at {isoMount.MountPoint} (read-only)");
                    continue;
                }
            }

            if (VfsManager.TryMount(DiskFormatter.FatFilesystemName, partition, MountFlags.None, mountPath, out VfsMount? mount)) {
                mounted[index] = true;
                LogMessage(LogLevel.Info, $"Mounted {partition.Name} at {mount.MountPoint}");
                continue;
            }

            if (!opticalCandidate && VfsManager.TryMount(DiskFormatter.Iso9660FilesystemName, partition, MountFlags.ReadOnly, mountPath, out VfsMount? fallbackIso)) {
                mounted[index] = true;
                isOptical[index] = true;
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
                LogMessage(LogLevel.Info, $"Mounted ISO9660 {partition.Name} at {fallbackIso.MountPoint} (read-only fallback)");
                continue;
            }

            LogMessage(LogLevel.Warning, $"Mount failed for {partition.Name} at {mountPath}; it was not formatted.");
        }

        ulong[] volumeKeys = new ulong[volumes.Count];
        ulong[] legacyKeys = new ulong[volumes.Count];
        for (int index = 0; index < volumes.Count; index++) {
            if (!mounted[index]) {
                continue;
            }
            volumeKeys[index] = GetPartitionIdentityKey(volumes[index]);
            legacyKeys[index] = GetLegacyDeviceKey(volumes[index].Host);
        }

        string?[] selfLetters = ReadSelfLetters(mountPaths, mounted, volumes, volumeKeys);
        int bootedIndex = FindBootedOsVolumeIndex(mountPaths, mounted, isOptical, volumeKeys, selfLetters, _bootedOsVolumeKey);
        if (bootedIndex >= 0 && _bootedOsVolumeKey == 0) {
            _bootedOsVolumeKey = volumeKeys[bootedIndex];
        }

        List<PersistedDriveMapping> centralRecords = ReadCentralMappings(mountPaths, mounted, bootedIndex);
        List<DriveRecord> records = ConvertMappingsToRecords(centralRecords);

        VolumeAssignmentResult assignment = ResolveWithPolicy(volumes, mounted, isOptical, volumeKeys, legacyKeys, selfLetters, bootedIndex, centralRecords);
        string[] driveNames = assignment.AssignedLetters;
        records = ConvertMappingsToRecords(assignment.UpdatedCentralRecords);

        for (int index = 0; index < volumes.Count; index++) {
            string driveName = driveNames[index];
            if (!mounted[index]) {
                continue;
            }
            if (driveName.Length == 0) {
                LogMessage(LogLevel.Warning, $"Skipping {volumes[index].Name}: no drive letters remain.");
                continue;
            }

            AssignDriveLetterInternal(driveName, mountPaths[index], persistImmediately: false);
            LogMessage(LogLevel.Info, $"{driveName}:\\ -> {mountPaths[index]} ({volumes[index].Name})");
        }

        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }
        SaveCentralAndSelfMetadata(mountPaths, mounted, isOptical, volumes, volumeKeys, driveNames, assignment.PreserveOriginalSelfTag, bootedIndex, records);

        if (!SetCurrentDrive("C")) {
            foreach (KeyValuePair<string, string> drive in _driveLinks) {
                SetCurrentDrive(drive.Key);
                break;
            }
        }
    }

    private static bool IsOpticalPartition(Partition partition) {
        return partition.BlockSize == 2048
            || partition.Host.BlockSize == 2048
            || partition.Host.Name.StartsWith("cdrom", StringComparison.OrdinalIgnoreCase);
    }

    private static string?[] ReadSelfLetters(
        List<string> mountPaths,
        bool[] mounted,
        IReadOnlyList<Partition> partitions,
        ulong[] volumeKeys
    ) {
        string?[] selfLetters = new string?[mountPaths.Count];
        for (int mountIndex = 0; mountIndex < mountPaths.Count; mountIndex++) {
            if (!mounted[mountIndex]) {
                continue;
            }
            ulong ownKey = mountIndex < volumeKeys.Length ? volumeKeys[mountIndex] : GetPartitionIdentityKey(partitions[mountIndex]);
            List<DriveRecord> temp = new();
            if (TryReadRegistryFile(mountPaths[mountIndex] + RegistryFileName, temp, out string? selfLetter, out ulong selfKey)
                && !string.IsNullOrEmpty(selfLetter)
                && (selfKey == ownKey || selfKey == 0)) {
                selfLetters[mountIndex] = selfLetter;
            }
        }
        return selfLetters;
    }

    private static int FindBootedOsVolumeIndex(
        List<string> mountPaths,
        bool[] mounted,
        bool[] isOptical,
        ulong[] volumeKeys,
        string?[] selfLetters,
        ulong preferredBootKey
    ) {
        if (preferredBootKey != 0) {
            for (int i = 0; i < mountPaths.Count; i++) {
                if (mounted[i] && !isOptical[i] && volumeKeys[i] == preferredBootKey) {
                    return i;
                }
            }
        }

        int firstInstalled = -1;
        for (int i = 0; i < mountPaths.Count; i++) {
            if (!mounted[i] || isOptical[i] || IsMountReadOnly(mountPaths[i])) {
                continue;
            }
            if (!MountHasOsInstall(mountPaths[i])) {
                continue;
            }
            if (string.Equals(selfLetters[i], "C", StringComparison.OrdinalIgnoreCase)) {
                return i;
            }
            if (firstInstalled < 0) {
                firstInstalled = i;
            }
        }

        return firstInstalled;
    }

    private static bool MountHasOsInstall(string mountPath) {
        string root = mountPath.TrimEnd('/');
        try {
            return File.Exists(root + "/Yindows/install.meta")
                || File.Exists(root + "/Yindows/Config/system.reg.a")
                || File.Exists(root + "/Yindows/Config/system.reg.b");
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private static List<PersistedDriveMapping> ReadCentralMappings(
        List<string> mountPaths,
        bool[] mounted,
        int bootedIndex
    ) {
        List<DriveRecord> centralRecords = new();
        if (bootedIndex >= 0 && bootedIndex < mountPaths.Count && mounted[bootedIndex]) {
            TryReadRegistryFile(mountPaths[bootedIndex] + RegistryFileName, centralRecords, out _, out _);
        }

        if (centralRecords.Count == 0 && _metadataPartition is not null) {
            List<DriveRecord> metaRecords = ReadRegistry(_metadataPartition, out _, out int activeSlot);
            if (activeSlot >= 0) {
                centralRecords = metaRecords;
            }
        }

        List<PersistedDriveMapping> mappings = new(centralRecords.Count);
        for (int i = 0; i < centralRecords.Count; i++) {
            DriveRecord rec = centralRecords[i];
            if (rec.StartSector == 0 || rec.SectorCount == 0) {
                continue;
            }
            mappings.Add(new PersistedDriveMapping(rec.DeviceKey, rec.StartSector, rec.SectorCount, rec.Letter, IsOnline: false, IsBootedOs: false));
        }
        return mappings;
    }

    private static VolumeAssignmentResult ResolveWithPolicy(
        List<Partition> volumes,
        bool[] mounted,
        bool[] isOptical,
        ulong[] volumeKeys,
        ulong[] legacyKeys,
        string?[] selfLetters,
        int bootedIndex,
        IReadOnlyList<PersistedDriveMapping> centralRecords
    ) {
        List<VolumeAssignmentInput> inputs = new(volumes.Count);
        List<int> mapToOriginal = new(volumes.Count);
        for (int i = 0; i < volumes.Count; i++) {
            if (!mounted[i]) {
                continue;
            }
            Partition p = volumes[i];
            inputs.Add(new VolumeAssignmentInput(
                VolumeKey: volumeKeys[i],
                LegacyKey: legacyKeys[i],
                StartSector: p.StartSector,
                SectorCount: p.BlockCount,
                SelfLetter: selfLetters[i],
                IsReadOnly: isOptical[i],
                IsOptical: isOptical[i],
                IsBootedOs: i == bootedIndex));
            mapToOriginal.Add(i);
        }

        VolumeAssignmentResult compact = DriveLetterPolicy.Resolve(inputs, centralRecords);
        string[] fullAssigned = new string[volumes.Count];
        bool[] fullPreserve = new bool[volumes.Count];
        for (int i = 0; i < fullAssigned.Length; i++) {
            fullAssigned[i] = string.Empty;
        }
        for (int k = 0; k < mapToOriginal.Count; k++) {
            int orig = mapToOriginal[k];
            fullAssigned[orig] = compact.AssignedLetters[k];
            fullPreserve[orig] = compact.PreserveOriginalSelfTag[k];
        }
        return new VolumeAssignmentResult(fullAssigned, compact.UpdatedCentralRecords, fullPreserve);
    }

    private static List<DriveRecord> ConvertMappingsToRecords(IReadOnlyList<PersistedDriveMapping> mappings) {
        List<DriveRecord> records = new(mappings.Count);
        for (int i = 0; i < mappings.Count; i++) {
            PersistedDriveMapping m = mappings[i];
            records.Add(new DriveRecord(m.VolumeKey, m.StartSector, m.SectorCount, m.Letter));
        }
        return records;
    }

    private static void SaveCentralAndSelfMetadata(
        List<string> mountPaths,
        bool[] mounted,
        bool[] isOptical,
        IReadOnlyList<Partition> partitions,
        ulong[] volumeKeys,
        string[] driveLetters,
        bool[] preserveSelfTag,
        int bootedIndex,
        List<DriveRecord> centralRecords
    ) {
        StringBuilder bodyBuilder = new();
        for (int index = 0; index < centralRecords.Count; index++) {
            DriveRecord record = centralRecords[index];
            bodyBuilder.Append(record.DeviceKey.ToString("X16", CultureInfo.InvariantCulture)).Append('|')
                .Append(record.StartSector.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(record.SectorCount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(record.Letter).Append('\n');
        }
        string recordLines = bodyBuilder.ToString();

        for (int mountIndex = 0; mountIndex < mountPaths.Count; mountIndex++) {
            string mountPath = mountPaths[mountIndex];
            if (!mounted[mountIndex]
                || isOptical[mountIndex]
                || !ShouldPersistMetadataFile(partitions[mountIndex])
                || IsMountReadOnly(mountPath)) {
                continue;
            }

            bool isCentralOsDrive = mountIndex == bootedIndex
                || (bootedIndex < 0 && string.Equals(driveLetters[mountIndex], "C", StringComparison.OrdinalIgnoreCase));

            if (!isCentralOsDrive && preserveSelfTag[mountIndex]) {
                // Keep secondary OS drive's own SELF|C|<key> intact without mutating it.
                continue;
            }

            string letter = mountIndex < driveLetters.Length ? driveLetters[mountIndex] : string.Empty;
            ulong key = mountIndex < volumeKeys.Length ? volumeKeys[mountIndex] : 0;
            StringBuilder perVolume = new();
            perVolume.Append(RegistryMagic).Append('\n');
            if (!string.IsNullOrEmpty(letter) && key != 0) {
                perVolume.Append(VolumeIdentity.FormatSelfTag(letter, key)).Append('\n');
            }
            if (isCentralOsDrive) {
                perVolume.Append(recordLines);
            }

            try {
                File.WriteAllText(mountPath + RegistryFileName, perVolume.ToString());
            } catch (UnauthorizedAccessException) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
            } catch (NotSupportedException) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
            } catch (IOException exception) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
                LogMessage(LogLevel.Debug, $"Skipped drive-letter metadata on {mountPath}: {exception.Message}");
            }
        }
    }

    public static ulong ComputePartitionIdentityKey(Partition partition) => GetPartitionIdentityKey(partition);

    public static void WriteInitialSelfTag(string mountPath, string letter, ulong volumeKey) {
        if (string.IsNullOrWhiteSpace(mountPath) || string.IsNullOrWhiteSpace(letter) || volumeKey == 0) {
            return;
        }

        string path = mountPath.TrimEnd('/') + RegistryFileName;
        string content = RegistryMagic + "\n" + VolumeIdentity.FormatSelfTag(letter.Trim().ToUpperInvariant(), volumeKey) + "\n";
        try {
            File.WriteAllText(path, content);
        } catch (IOException ex) {
            LogMessage(LogLevel.Warning, $"Could not write initial SELF tag to {path}: {ex.Message}");
        }
    }

    public static PersistedDriveMapping[] GetPersistedDriveMappings() {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new();
        List<Partition> partitions = new();
        List<bool> isOpticalList = new();
        for (int i = 0; i < mounts.Count; i++) {
            VfsMount m = mounts[i];
            if (m.Partition is null) {
                continue;
            }
            mountPaths.Add(m.MountPoint);
            partitions.Add(m.Partition);
            isOpticalList.Add(IsOpticalPartition(m.Partition));
        }

        bool[] mounted = new bool[mountPaths.Count];
        ulong[] keys = new ulong[mountPaths.Count];
        for (int i = 0; i < mountPaths.Count; i++) {
            mounted[i] = true;
            keys[i] = GetPartitionIdentityKey(partitions[i]);
        }

        bool[] isOptical = isOpticalList.ToArray();
        string?[] selfLetters = ReadSelfLetters(mountPaths, mounted, partitions, keys);
        int bootedIndex = FindBootedOsVolumeIndex(mountPaths, mounted, isOptical, keys, selfLetters, _bootedOsVolumeKey);
        List<PersistedDriveMapping> records = ReadCentralMappings(mountPaths, mounted, bootedIndex);

        List<PersistedDriveMapping> result = new(records.Count);
        for (int r = 0; r < records.Count; r++) {
            PersistedDriveMapping rec = records[r];
            bool online = false;
            bool isBooted = false;
            for (int i = 0; i < partitions.Count; i++) {
                if (!isOptical[i] && keys[i] == rec.VolumeKey
                    && partitions[i].StartSector == rec.StartSector
                    && partitions[i].BlockCount == rec.SectorCount) {
                    online = true;
                    isBooted = i == bootedIndex;
                    break;
                }
            }
            result.Add(rec with { IsOnline = online, IsBootedOs = isBooted });
        }
        return result.ToArray();
    }

    public static bool RemovePersistedDriveMapping(string letterOrKey, out string message) {
        if (string.IsNullOrWhiteSpace(letterOrKey)) {
            message = "Specify a drive letter or 16-hex-digit volume key.";
            return false;
        }

        string token = letterOrKey.Trim().TrimEnd(':', '\\', '/');
        PersistedDriveMapping[] current = GetPersistedDriveMappings();
        int removeIndex = -1;
        for (int i = 0; i < current.Length; i++) {
            PersistedDriveMapping m = current[i];
            if (string.Equals(m.Letter, token, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.VolumeKey.ToString("X16", CultureInfo.InvariantCulture), token, StringComparison.OrdinalIgnoreCase)) {
                removeIndex = i;
                break;
            }
        }

        if (removeIndex < 0) {
            message = $"No persisted drive entry matched '{token}'.";
            return false;
        }

        if (current[removeIndex].IsBootedOs) {
            message = $"Cannot remove active booted OS entry '{current[removeIndex].Letter}:\\'.";
            return false;
        }

        List<DriveRecord> updated = new(current.Length);
        for (int i = 0; i < current.Length; i++) {
            if (i != removeIndex) {
                updated.Add(new DriveRecord(current[i].VolumeKey, current[i].StartSector, current[i].SectorCount, current[i].Letter));
            }
        }

        PersistCentralRecordsOnly(updated);
        message = $"Removed persisted drive entry '{current[removeIndex].Letter}:\\' ({current[removeIndex].VolumeKey:X16}).";
        return true;
    }

    public static int PruneOfflineDriveMappings(out string message) {
        PersistedDriveMapping[] current = GetPersistedDriveMappings();
        List<DriveRecord> kept = new(current.Length);
        int removed = 0;
        for (int i = 0; i < current.Length; i++) {
            if (current[i].IsOnline || current[i].IsBootedOs) {
                kept.Add(new DriveRecord(current[i].VolumeKey, current[i].StartSector, current[i].SectorCount, current[i].Letter));
            } else {
                removed++;
            }
        }

        if (removed > 0) {
            PersistCentralRecordsOnly(kept);
        }
        message = removed == 0 ? "No offline persisted drive entries to prune." : $"Pruned {removed} offline persisted drive entry(s).";
        return removed;
    }

    public static bool SwitchBootedOsVolume(string driveRoot, out string message) {
        if (!TryNormalizeDriveName(driveRoot, out string letter) || !_driveLinks.TryGetValue(letter, out string? mountPath)) {
            message = $"Drive '{driveRoot}' is not currently mounted.";
            return false;
        }

        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new();
        List<Partition> partitions = new();
        List<bool> isOpticalList = new();
        int targetIndex = -1;
        for (int i = 0; i < mounts.Count; i++) {
            VfsMount m = mounts[i];
            if (m.Partition is null) {
                continue;
            }
            if (string.Equals(m.MountPoint.TrimEnd('/'), mountPath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) {
                targetIndex = mountPaths.Count;
            }
            mountPaths.Add(m.MountPoint);
            partitions.Add(m.Partition);
            isOpticalList.Add(IsOpticalPartition(m.Partition));
        }

        if (targetIndex < 0 || isOpticalList[targetIndex]) {
            message = $"Drive '{letter}:\\' cannot be selected as the booted OS volume.";
            return false;
        }

        bool[] mounted = new bool[mountPaths.Count];
        ulong[] keys = new ulong[mountPaths.Count];
        ulong[] legacyKeys = new ulong[mountPaths.Count];
        for (int i = 0; i < mountPaths.Count; i++) {
            mounted[i] = true;
            keys[i] = GetPartitionIdentityKey(partitions[i]);
            legacyKeys[i] = GetLegacyDeviceKey(partitions[i].Host);
        }

        bool[] isOptical = isOpticalList.ToArray();
        _bootedOsVolumeKey = keys[targetIndex];
        string?[] selfLetters = ReadSelfLetters(mountPaths, mounted, partitions, keys);
        List<PersistedDriveMapping> central = ReadCentralMappings(mountPaths, mounted, targetIndex);
        VolumeAssignmentResult assignment = ResolveWithPolicy(partitions, mounted, isOptical, keys, legacyKeys, selfLetters, targetIndex, central);

        _driveLinks.Clear();
        _currentDirectories.Clear();
        for (int i = 0; i < mountPaths.Count; i++) {
            string assigned = assignment.AssignedLetters[i];
            if (assigned.Length == 0) {
                continue;
            }
            _driveLinks[assigned] = mountPaths[i].TrimEnd('/');
            _currentDirectories[assigned] = mountPaths[i].TrimEnd('/');
        }
        SetCurrentDrive("C");

        List<DriveRecord> records = ConvertMappingsToRecords(assignment.UpdatedCentralRecords);
        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }
        SaveCentralAndSelfMetadata(mountPaths, mounted, isOptical, partitions, keys, assignment.AssignedLetters, assignment.PreserveOriginalSelfTag, targetIndex, records);
        SystemVolumeService.InvalidateDriveSpaceCache(null);

        message = $"Switched booted OS volume to {mountPath} as C:\\ (other drives preserved with backup letters).";
        LogMessage(LogLevel.Info, message);
        return true;
    }

    private static void PersistCentralRecordsOnly(List<DriveRecord> records) {
        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }

        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new();
        List<Partition> partitions = new();
        List<bool> isOpticalList = new();
        for (int i = 0; i < mounts.Count; i++) {
            VfsMount m = mounts[i];
            if (m.Partition is null) {
                continue;
            }
            mountPaths.Add(m.MountPoint);
            partitions.Add(m.Partition);
            isOpticalList.Add(IsOpticalPartition(m.Partition));
        }

        bool[] mounted = new bool[mountPaths.Count];
        ulong[] keys = new ulong[mountPaths.Count];
        string[] letters = new string[mountPaths.Count];
        bool[] preserve = new bool[mountPaths.Count];
        for (int i = 0; i < mountPaths.Count; i++) {
            mounted[i] = true;
            keys[i] = GetPartitionIdentityKey(partitions[i]);
            letters[i] = GetDriveLetterForMount(mountPaths[i]);
        }

        bool[] isOptical = isOpticalList.ToArray();
        string?[] selfLetters = ReadSelfLetters(mountPaths, mounted, partitions, keys);
        int bootedIndex = FindBootedOsVolumeIndex(mountPaths, mounted, isOptical, keys, selfLetters, _bootedOsVolumeKey);
        if (bootedIndex >= 0) {
            SaveCentralAndSelfMetadata(mountPaths, mounted, isOptical, partitions, keys, letters, preserve, bootedIndex, records);
        }
    }

    public static bool MountVolume(Partition partition, int volumeNumber, char driveLetter) {
        return MountVolume(partition, volumeNumber, driveLetter.ToString());
    }

    public static bool MountVolume(Partition partition, int volumeNumber, string driveName) {
        string mountPath = $"/Device/HarddiskVolume{volumeNumber}";
        return MountVolume(partition, mountPath, driveName);
    }

    public static bool MountVolume(Partition partition, string mountPath, char driveLetter) {
        return MountVolume(partition, mountPath, driveLetter.ToString());
    }

    public static bool MountVolume(Partition partition, string mountPath, string driveName) {
        string? existingMount = GetMountPointForPartition(partition);
        if (existingMount is not null) {
            if (!string.Equals(existingMount, mountPath, StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            AssignDriveLetter(driveName, existingMount);
            return true;
        }

        if (!VfsManager.TryMount(DiskFormatter.FatFilesystemName, partition, MountFlags.None, mountPath, out _)) {
            return false;
        }
        AssignDriveLetter(driveName, mountPath);
        return true;
    }

    public static void AssignDriveLetter(char driveLetter, string ntDevicePath) {
        AssignDriveLetter(driveLetter.ToString(), ntDevicePath);
    }

    public static void AssignDriveLetter(string driveName, string ntDevicePath) {
        AssignDriveLetterInternal(driveName, ntDevicePath, persistImmediately: true);
    }

    private static void AssignDriveLetterInternal(string driveName, string ntDevicePath, bool persistImmediately) {
        if (!TryNormalizeDriveName(driveName, out string normalizedDriveName)) {
            throw new ArgumentException($"Drive name must contain 1 to {MaxDriveNameLength} ASCII letters.", nameof(driveName));
        }
        string root = ntDevicePath.TrimEnd('/');

        List<string> oldDriveNames = new();
        foreach (KeyValuePair<string, string> drive in _driveLinks) {
            if (!string.Equals(drive.Key, normalizedDriveName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(drive.Value, root, StringComparison.OrdinalIgnoreCase)) {
                oldDriveNames.Add(drive.Key);
            }
        }
        for (int index = 0; index < oldDriveNames.Count; index++) {
            _driveLinks.Remove(oldDriveNames[index]);
            _currentDirectories.Remove(oldDriveNames[index]);
        }

        if (_driveLinks.TryGetValue(normalizedDriveName, out string? previousRoot)
            && !string.Equals(previousRoot, root, StringComparison.OrdinalIgnoreCase)) {
            _currentDirectories.Remove(normalizedDriveName);
        }
        _driveLinks[normalizedDriveName] = root;
        if (!_currentDirectories.TryGetValue(normalizedDriveName, out string? currentDirectory)
            || !(currentDirectory.Equals(root, StringComparison.OrdinalIgnoreCase)
                || currentDirectory.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))) {
            _currentDirectories[normalizedDriveName] = root;
        }
        if (!string.Equals(CurrentDrive, normalizedDriveName, StringComparison.OrdinalIgnoreCase)
            && oldDriveNames.Exists(oldDriveName => string.Equals(oldDriveName, CurrentDrive, StringComparison.OrdinalIgnoreCase))) {
            CurrentDrive = normalizedDriveName;
        }
        if (CurrentDrive.Length == 0) {
            SetCurrentDrive(normalizedDriveName);
        }
        if (persistImmediately) {
            PersistDriveAssignment(normalizedDriveName, root);
        }
    }

    public static bool TryGetVolumePath(char driveLetter, out string ntDevicePath) {
        return TryGetVolumePath(driveLetter.ToString(), out ntDevicePath);
    }

    public static bool TryGetVolumePath(string driveName, out string ntDevicePath) {
        if (TryNormalizeDriveName(driveName, out string normalizedDriveName)) {
            return _driveLinks.TryGetValue(normalizedDriveName, out ntDevicePath!);
        }
        ntDevicePath = string.Empty;
        return false;
    }

    public static IReadOnlyDictionary<string, string> GetDrives() => _driveLinks;

    public static string GetDriveLetterForMount(string mountPoint) {
        string normalized = mountPoint.TrimEnd('/');
        foreach (KeyValuePair<string, string> drive in _driveLinks) {
            if (string.Equals(drive.Value, normalized, StringComparison.OrdinalIgnoreCase)) {
                return drive.Key;
            }
        }
        return string.Empty;
    }

    public static string? GetMountPointForPartition(Partition partition) {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        for (int index = 0; index < mounts.Count; index++) {
            if (ReferenceEquals(mounts[index].Partition, partition)) {
                return mounts[index].MountPoint;
            }
        }
        return null;
    }

    public static string GetNextAvailableDriveLetter() {
        return NextAvailableDriveName(new HashSet<string>(_driveLinks.Keys, StringComparer.OrdinalIgnoreCase));
    }

    public static int GetNextMountNumber() {
        int number = 1;
        while (VfsManager.TryGetMount($"/Device/HarddiskVolume{number}", out _)) {
            number++;
        }
        return number;
    }

    public static void RegisterMetadataPartition(Partition partition) {
        if (IsRemovableDevice(partition.Host)) {
            return;
        }
        if (!IsMetadataPartition(partition)) {
            InitializeMetadataPartition(partition);
        }
        if (IsMetadataPartition(partition)
            && (_metadataPartition is null || ReferenceEquals(_metadataPartition, partition))) {
            _metadataPartition = partition;
            PersistCurrentDriveAssignments();
        }
    }

    public static void RefreshMetadataAfterFormat(Partition formattedPartition) {
        if (_metadataPartition is null || !IsSamePartition(_metadataPartition, formattedPartition)) {
            return;
        }

        Partition? replacement = FindMetadataPartition();
        _metadataPartition = replacement is not null && IsSamePartition(replacement, formattedPartition)
            ? null
            : replacement;
    }

    public static bool PrepareDiskForDestructiveOperation(IBlockDevice device) {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<VfsMount> targetMounts = new();
        List<string> allMountPaths = new();
        List<Partition> allPartitions = new();
        List<bool> allMounted = new();
        List<ulong> allVolumeKeys = new();
        for (int index = 0; index < mounts.Count; index++) {
            VfsMount mount = mounts[index];
            if (mount.Partition is null) {
                continue;
            }

            allMountPaths.Add(mount.MountPoint);
            allPartitions.Add(mount.Partition);
            allMounted.Add(true);
            allVolumeKeys.Add(GetPartitionIdentityKey(mount.Partition));
            if (ReferenceEquals(mount.Partition.Host, device)) {
                targetMounts.Add(mount);
            }
        }

        List<ulong> removedKeys = new();
        for (int index = 0; index < targetMounts.Count; index++) {
            Partition p = targetMounts[index].Partition!;
            removedKeys.Add(GetPartitionIdentityKey(p));
        }
        removedKeys.Add(GetLegacyDeviceKey(device));

        List<DriveRecord> records;
        if (_metadataPartition is not null) {
            records = ReadRegistry(_metadataPartition, out _, out int activeSlot);
            if (activeSlot < 0) {
                records = ReadRegistryFiles(allMountPaths, allMounted.ToArray(), allPartitions, allVolumeKeys.ToArray(), out _);
            }
        } else {
            records = ReadRegistryFiles(allMountPaths, allMounted.ToArray(), allPartitions, allVolumeKeys.ToArray(), out _);
        }

        string previousDirectory = Directory.GetCurrentDirectory();
        bool previousDirectoryWasTarget = false;
        List<string> targetDriveNames = new(targetMounts.Count);
        for (int index = 0; index < targetMounts.Count; index++) {
            targetDriveNames.Add(GetDriveLetterForMount(targetMounts[index].MountPoint));
            if (IsPathWithinMount(Directory.GetCurrentDirectory(), targetMounts[index].MountPoint)) {
                previousDirectoryWasTarget = true;
                Directory.SetCurrentDirectory("/");
            }
        }

        List<string> unmountedPaths = new();
        List<int> unmountedIndexes = new();
        bool unmountedAll = true;
        for (int index = 0; index < targetMounts.Count; index++) {
            string mountPoint = targetMounts[index].MountPoint;
            if (VfsManager.TryUnmount(mountPoint)) {
                unmountedPaths.Add(mountPoint);
                unmountedIndexes.Add(index);
            } else {
                unmountedAll = false;
                LogMessage(LogLevel.Error, $"Could not unmount {mountPoint}; disk operation stopped.");
            }
        }
        for (int index = 0; index < unmountedPaths.Count; index++) {
            RemoveDriveLinksForMount(unmountedPaths[index]);
        }
        if (!unmountedAll) {
            for (int index = 0; index < unmountedIndexes.Count; index++) {
                int mountIndex = unmountedIndexes[index];
                VfsMount mount = targetMounts[mountIndex];
                string driveName = targetDriveNames[mountIndex];
                bool restored = driveName.Length == 0
                    ? VfsManager.TryMount(DiskFormatter.FatFilesystemName, mount.Partition!, MountFlags.None, mount.MountPoint, out _)
                    : MountVolume(mount.Partition!, mount.MountPoint, driveName);
                if (!restored) {
                    LogMessage(LogLevel.Error, $"Could not restore the mount at {mount.MountPoint} after cancellation.");
                }
            }
            if (previousDirectoryWasTarget) {
                for (int index = 0; index < targetMounts.Count; index++) {
                    VfsMount mount = targetMounts[index];
                    if (!IsPathWithinMount(previousDirectory, mount.MountPoint)
                        || !VfsManager.TryGetMount(mount.MountPoint, out _)) {
                        continue;
                    }
                    if (targetDriveNames[index].Length != 0) {
                        SetCurrentDrive(targetDriveNames[index]);
                    }
                    Directory.SetCurrentDirectory(previousDirectory);
                    UpdateCurrentDirectory(previousDirectory);
                    break;
                }
            }
            return false;
        }

        for (int index = records.Count - 1; index >= 0; index--) {
            if (removedKeys.Contains(records[index].DeviceKey)) {
                records.RemoveAt(index);
            }
        }
        if (_metadataPartition is not null && ReferenceEquals(_metadataPartition.Host, device)) {
            _metadataPartition = null;
        }
        PersistDriveRecords(records);
        return true;
    }

    public static bool SetCurrentDrive(char driveLetter) {
        return SetCurrentDrive(driveLetter.ToString());
    }

    public static bool SetCurrentDrive(string driveName) {
        if (!TryNormalizeDriveName(driveName, out string normalizedDriveName)
            || !_driveLinks.TryGetValue(normalizedDriveName, out string? root)) {
            return false;
        }

        CurrentDrive = normalizedDriveName;
        string currentDirectory = _currentDirectories.TryGetValue(normalizedDriveName, out string? saved) ? saved : root;
        Directory.SetCurrentDirectory(currentDirectory);
        return true;
    }

    public static void UpdateCurrentDirectory(string vfsPath) {
        foreach (KeyValuePair<string, string> drive in _driveLinks) {
            if (vfsPath.Equals(drive.Value, StringComparison.OrdinalIgnoreCase)
                || vfsPath.StartsWith(drive.Value + "/", StringComparison.OrdinalIgnoreCase)) {
                CurrentDrive = drive.Key;
                _currentDirectories[drive.Key] = vfsPath;
                return;
            }
        }
    }

    internal static bool TryGetCurrentDirectory(char driveLetter, out string directory) {
        return TryGetCurrentDirectory(driveLetter.ToString(), out directory);
    }

    internal static bool TryGetCurrentDirectory(string driveName, out string directory) {
        if (TryNormalizeDriveName(driveName, out string normalizedDriveName)
            && _currentDirectories.TryGetValue(normalizedDriveName, out string? saved)) {
            directory = saved;
            return true;
        }
        return TryGetVolumePath(driveName, out directory!);
    }

    public static bool TryNormalizeDriveName(string value, out string driveName) {
        string candidate = value.Trim().TrimEnd(':', '\\', '/');
        if (candidate.Length == 0 || candidate.Length > MaxDriveNameLength) {
            driveName = string.Empty;
            return false;
        }
        for (int index = 0; index < candidate.Length; index++) {
            char character = candidate[index];
            if (!((character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z'))) {
                driveName = string.Empty;
                return false;
            }
        }
        driveName = candidate.ToUpperInvariant();
        return true;
    }

    private static int GetDriveNameCapacity(int maximumLength) {
        long combinations = 1;
        long count = 0;
        for (int length = 1; length <= maximumLength; length++) {
            combinations *= 26;
            count += length == 1 ? combinations - 2 : combinations;
            if (count > int.MaxValue) {
                return int.MaxValue;
            }
        }
        return (int)count;
    }

    public static bool IsRemovableDevice(IBlockDevice device) {
        return device.BlockSize == 0 || device.BlockCount < MinimumFixedDiskBytes / device.BlockSize;
    }

    private static string[] AssignLetters(
        List<Partition> volumes,
        bool[] mounted,
        ulong[] volumeKeys,
        ulong[] legacyKeys,
        string?[] selfLetters,
        List<DriveRecord> records
    ) {
        string[] assigned = new string[volumes.Count];
        for (int i = 0; i < assigned.Length; i++) {
            assigned[i] = string.Empty;
        }

        // Prune stale unmounted/optical StartSector==0 entries (which previously leaked F..R).
        for (int index = records.Count - 1; index >= 0; index--) {
            if (records[index].StartSector == 0) {
                records.RemoveAt(index);
            }
        }

        bool[] matched = new bool[volumes.Count];
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);

        // Pass 1: Match by embedded SELF|<Letter>|<VolumeKey> or exact hardware-independent VolumeKey.
        for (int i = 0; i < volumes.Count; i++) {
            if (!mounted[i]) {
                continue;
            }

            string? selfLetter = selfLetters[i];
            if (!string.IsNullOrEmpty(selfLetter) && !used.Contains(selfLetter)) {
                assigned[i] = selfLetter;
                matched[i] = true;
                used.Add(selfLetter);
                continue;
            }

            int exactIdx = FindRecord(records, volumeKeys[i], volumes[i]);
            if (exactIdx >= 0 && !used.Contains(records[exactIdx].Letter)) {
                assigned[i] = records[exactIdx].Letter;
                matched[i] = true;
                used.Add(records[exactIdx].Letter);
            }
        }

        // Pass 2: Migrate legacy port-based or cross-VM cloned records cleanly without keeping stale P:/Q: aliases.
        for (int i = 0; i < volumes.Count; i++) {
            if (!mounted[i] || matched[i]) {
                continue;
            }

            Partition p = volumes[i];
            bool duplicateGeometryMounted = CountMountedGeometryMatches(volumes, mounted, p.StartSector, p.BlockCount) > 1;
            int chosenIndex = -1;

            if (!duplicateGeometryMounted) {
                for (int r = 0; r < records.Count; r++) {
                    DriveRecord rec = records[r];
                    if (rec.StartSector == p.StartSector && rec.SectorCount == p.BlockCount && !used.Contains(rec.Letter)) {
                        chosenIndex = r;
                        break;
                    }
                }
            }

            if (chosenIndex < 0) {
                int legIdx = FindRecord(records, legacyKeys[i], p);
                if (legIdx >= 0 && !used.Contains(records[legIdx].Letter)) {
                    chosenIndex = legIdx;
                }
            }

            if (chosenIndex >= 0) {
                string letter = records[chosenIndex].Letter;
                assigned[i] = letter;
                matched[i] = true;
                used.Add(letter);

                if (!duplicateGeometryMounted) {
                    for (int r = records.Count - 1; r >= 0; r--) {
                        if (records[r].StartSector == p.StartSector && records[r].SectorCount == p.BlockCount) {
                            records.RemoveAt(r);
                        }
                    }
                }
            }
        }

        // Preserve drive letters reserved by known offline disks that were not superseded.
        for (int r = 0; r < records.Count; r++) {
            DriveRecord record = records[r];
            bool isPresent = false;
            for (int i = 0; i < volumes.Count; i++) {
                if (mounted[i]
                    && (record.DeviceKey == volumeKeys[i] || record.DeviceKey == legacyKeys[i])
                    && record.StartSector == volumes[i].StartSector
                    && record.SectorCount == volumes[i].BlockCount) {
                    isPresent = true;
                    break;
                }
            }
            if (!isPresent) {
                used.Add(record.Letter);
            }
        }

        // Pass 3: Assign new letters for brand-new unrecorded mounted volumes, and sync all records to VolumeKey.
        for (int i = 0; i < volumes.Count; i++) {
            if (!mounted[i]) {
                continue;
            }

            Partition volume = volumes[i];
            if (!matched[i]) {
                string nextLetter = NextAvailableDriveName(used);
                if (nextLetter.Length == 0) {
                    continue;
                }
                assigned[i] = nextLetter;
                used.Add(nextLetter);
            }

            DriveRecord updated = new(volumeKeys[i], volume.StartSector, volume.BlockCount, assigned[i]);
            for (int r = records.Count - 1; r >= 0; r--) {
                DriveRecord rec = records[r];
                bool sameVolumeKey = rec.DeviceKey == volumeKeys[i] && rec.StartSector == volume.StartSector && rec.SectorCount == volume.BlockCount;
                bool sameLetter = string.Equals(rec.Letter, assigned[i], StringComparison.OrdinalIgnoreCase);
                if (sameVolumeKey || sameLetter) {
                    records.RemoveAt(r);
                }
            }
            if (records.Count < MaximumRegistryRecords) {
                records.Add(updated);
            }
        }

        return assigned;
    }

    private static int CountMountedGeometryMatches(List<Partition> volumes, bool[] mounted, ulong startSector, ulong sectorCount) {
        int count = 0;
        for (int i = 0; i < volumes.Count; i++) {
            if (mounted[i] && volumes[i].StartSector == startSector && volumes[i].BlockCount == sectorCount) {
                count++;
            }
        }
        return count;
    }

    private static string NextAvailableDriveName(HashSet<string> used) {
        for (int length = 1; length <= MaxDriveNameLength; length++) {
            if (TryFindAvailableDriveName(new StringBuilder(length), length, used, out string driveName)) {
                return driveName;
            }
        }
        return string.Empty;
    }

    private static bool TryFindAvailableDriveName(StringBuilder prefix, int length, HashSet<string> used, out string driveName) {
        if (prefix.Length == length) {
            driveName = prefix.ToString();
            if (length == 1 && driveName[0] < 'C') {
                return false;
            }
            return !used.Contains(driveName);
        }

        for (char letter = 'A'; letter <= 'Z'; letter++) {
            prefix.Append(letter);
            if (TryFindAvailableDriveName(prefix, length, used, out driveName)) {
                return true;
            }
            prefix.Length--;
        }

        driveName = string.Empty;
        return false;
    }

    private static int FindRecord(List<DriveRecord> records, ulong deviceKey, Partition partition) {
        return FindRecord(records, deviceKey, partition.StartSector, partition.BlockCount);
    }

    private static int FindRecord(List<DriveRecord> records, ulong deviceKey, ulong startSector, ulong sectorCount) {
        for (int index = 0; index < records.Count; index++) {
            if (Matches(records[index], deviceKey, startSector, sectorCount)) {
                return index;
            }
        }
        return -1;
    }

    private static bool Matches(DriveRecord record, ulong deviceKey, Partition partition) {
        return Matches(record, deviceKey, partition.StartSector, partition.BlockCount);
    }

    private static bool Matches(DriveRecord record, ulong deviceKey, ulong startSector, ulong sectorCount) {
        return record.DeviceKey == deviceKey && record.StartSector == startSector
            && record.SectorCount == sectorCount;
    }

    private static ulong GetPartitionIdentityKey(Partition partition) {
        IBlockDevice device = partition.Host;
        byte[] lba0 = Array.Empty<byte>();
        byte[] lba1 = Array.Empty<byte>();
        byte[] vbr = Array.Empty<byte>();
        bool isGpt = false;

        try {
            if (device.BlockSize == 512 && device.BlockCount >= 2) {
                lba0 = new byte[512];
                device.ReadBlock(0, 1, lba0);
                isGpt = Gpt.IsGpt(device);
                if (isGpt) {
                    lba1 = new byte[512];
                    device.ReadBlock(1, 1, lba1);
                }
            }
        } catch (Exception) {
            // Fall back to partition VBR and geometry if raw host read fails.
        }

        try {
            if (partition.BlockSize == 512 && partition.BlockCount >= 1) {
                vbr = new byte[512];
                partition.ReadBlock(0, 1, vbr);
            }
        } catch (Exception) {
            vbr = Array.Empty<byte>();
        }

        Span<byte> headerSlice = stackalloc byte[VolumeIdentity.MaxMbrHeaderSliceLength];
        VolumeIdentity.ExtractDiskHeaderSlice(lba0, lba1, isGpt, headerSlice, out int written);
        return VolumeIdentity.ComputeStableKey(
            headerSlice.Slice(0, written),
            partition.StartSector,
            partition.BlockCount,
            vbr
        );
    }

    private static ulong GetLegacyDeviceKey(IBlockDevice device) {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        string name = device.Name.ToUpperInvariant();
        for (int index = 0; index < name.Length; index++) {
            char value = name[index];
            hash = (hash ^ (byte)value) * prime;
            hash = (hash ^ (byte)(value >> 8)) * prime;
        }
        hash = (hash ^ device.BlockCount) * prime;
        hash = (hash ^ device.BlockSize) * prime;
        return hash;
    }

    private static Partition? FindMetadataPartition() {
        IReadOnlyList<IBlockDevice> devices = StorageManager.Devices;
        for (int deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++) {
            IBlockDevice device = devices[deviceIndex];
            if (IsRemovableDevice(device)) {
                continue;
            }
            IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(device);
            for (int partitionIndex = 0; partitionIndex < partitions.Count; partitionIndex++) {
                if (IsMetadataPartition(partitions[partitionIndex])) {
                    return partitions[partitionIndex];
                }
            }
        }
        return null;
    }

    private static bool IsSamePartition(Partition left, Partition right) {
        return ReferenceEquals(left.Host, right.Host) && left.StartSector == right.StartSector
            && left.BlockCount == right.BlockCount;
    }

    private static bool IsPathWithinMount(string path, string mountPoint) {
        string root = mountPoint.TrimEnd('/');
        return path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static void RemoveDriveLinksForMount(string mountPoint) {
        string root = mountPoint.TrimEnd('/');
        List<string> removedDrives = new();
        foreach (KeyValuePair<string, string> drive in _driveLinks) {
            if (string.Equals(drive.Value, root, StringComparison.OrdinalIgnoreCase)) {
                removedDrives.Add(drive.Key);
            }
        }
        for (int index = 0; index < removedDrives.Count; index++) {
            _driveLinks.Remove(removedDrives[index]);
            _currentDirectories.Remove(removedDrives[index]);
            SystemVolumeService.InvalidateDriveSpaceCache(removedDrives[index]);
        }

        List<string> staleDirectories = new();
        foreach (KeyValuePair<string, string> directory in _currentDirectories) {
            if (IsPathWithinMount(directory.Value, root)) {
                staleDirectories.Add(directory.Key);
            }
        }
        for (int index = 0; index < staleDirectories.Count; index++) {
            _currentDirectories.Remove(staleDirectories[index]);
        }

        if (removedDrives.Exists(drive => string.Equals(drive, CurrentDrive, StringComparison.OrdinalIgnoreCase))) {
            foreach (KeyValuePair<string, string> drive in _driveLinks) {
                if (SetCurrentDrive(drive.Key)) {
                    return;
                }
            }
            CurrentDrive = string.Empty;
        }
    }

    private static void PersistDriveRecords(List<DriveRecord> records) {
        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }

        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new(mounts.Count);
        List<Partition> partitions = new(mounts.Count);
        bool[] mounted = new bool[mounts.Count];
        for (int index = 0; index < mounts.Count; index++) {
            VfsMount mount = mounts[index];
            if (mount.Partition is null) {
                continue;
            }
            mountPaths.Add(mount.MountPoint);
            partitions.Add(mount.Partition);
        }
        Array.Resize(ref mounted, mountPaths.Count);
        ulong[] volumeKeys = new ulong[mountPaths.Count];
        string[] driveLetters = new string[mountPaths.Count];
        for (int index = 0; index < mounted.Length; index++) {
            mounted[index] = true;
            volumeKeys[index] = GetPartitionIdentityKey(partitions[index]);
            driveLetters[index] = GetDriveLetterForMount(mountPaths[index]);
        }
        SaveRegistryFiles(mountPaths, mounted, partitions, volumeKeys, driveLetters, records);
    }

    private static void PersistCurrentDriveAssignments() {
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new(mounts.Count);
        List<Partition> partitions = new(mounts.Count);
        for (int index = 0; index < mounts.Count; index++) {
            VfsMount mount = mounts[index];
            if (mount.Partition is null) {
                continue;
            }

            mountPaths.Add(mount.MountPoint);
            partitions.Add(mount.Partition);
        }

        bool[] mounted = new bool[mountPaths.Count];
        ulong[] volumeKeys = new ulong[mountPaths.Count];
        string[] driveLetters = new string[mountPaths.Count];
        for (int index = 0; index < mounted.Length; index++) {
            mounted[index] = true;
            volumeKeys[index] = GetPartitionIdentityKey(partitions[index]);
            driveLetters[index] = GetDriveLetterForMount(mountPaths[index]);
        }
        List<DriveRecord> records = ReadRegistryFiles(mountPaths, mounted, partitions, volumeKeys, out _);
        for (int index = 0; index < partitions.Count; index++) {
            Partition partition = partitions[index];
            string driveName = driveLetters[index];
            if (driveName.Length == 0) {
                continue;
            }

            DriveRecord assignment = new(volumeKeys[index], partition.StartSector, partition.BlockCount, driveName);
            for (int recordIndex = records.Count - 1; recordIndex >= 0; recordIndex--) {
                DriveRecord record = records[recordIndex];
                bool sameVolume = record.DeviceKey == assignment.DeviceKey
                    && record.StartSector == assignment.StartSector && record.SectorCount == assignment.SectorCount;
                if (string.Equals(record.Letter, driveName, StringComparison.OrdinalIgnoreCase) && !sameVolume) {
                    records.RemoveAt(recordIndex);
                }
            }

            int existingIndex = FindRecord(records, assignment.DeviceKey, partition);
            if (existingIndex >= 0) {
                records[existingIndex] = assignment;
            } else if (records.Count < MaximumRegistryRecords) {
                records.Add(assignment);
            }
        }
        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }
        SaveRegistryFiles(mountPaths, mounted, partitions, volumeKeys, driveLetters, records);
    }

    public static bool IsMetadataPartition(Partition partition) {
        if (DiskFormatter.IsMetadataGptPartition(partition)) {
            return true;
        }

        if (partition.BlockSize != 512 || partition.BlockCount < (ulong)RegistryCopySectors * RegistryCopies) {
            return false;
        }
        try {
            byte[] sector = new byte[512];
            partition.ReadBlock(0, 1, sector);
            if (IsCurrentRegistryHeader(sector)) {
                return true;
            }
            partition.ReadBlock((ulong)RegistryCopySectors, 1, sector);
            return IsCurrentRegistryHeader(sector);
        } catch (Exception) {
            return false;
        }
    }

    private static void InitializeMetadataPartition(Partition partition) {
        List<DriveRecord> records = ReadRegistry(partition, out ulong sequence, out int activeSlot);
        if (activeSlot < 0) {
            WriteRegistry(partition, records, sequence, activeSlot);
        }
    }

    private static List<DriveRecord> ReadRegistry(Partition partition, out ulong sequence, out int activeSlot) {
        sequence = 0;
        activeSlot = -1;
        List<DriveRecord> records = new();
        if (partition.BlockSize != 512 || partition.BlockCount < (ulong)RegistryCopySectors * RegistryCopies) {
            return records;
        }

        bool validFirst = TryReadRegistryCopy(partition, 0, out List<DriveRecord> firstRecords, out ulong firstSequence);
        bool validSecond = TryReadRegistryCopy(partition, 1, out List<DriveRecord> secondRecords, out ulong secondSequence);
        if (!validFirst && !validSecond) {
            return records;
        }

        activeSlot = validSecond && (!validFirst || secondSequence > firstSequence) ? 1 : 0;
        sequence = activeSlot == 0 ? firstSequence : secondSequence;
        return activeSlot == 0 ? firstRecords : secondRecords;
    }

    private static bool TryReadRegistryCopy(Partition partition, int slot, out List<DriveRecord> records, out ulong sequence) {
        records = new List<DriveRecord>();
        sequence = 0;
        byte[] data = new byte[RegistryCopySectors * 512];
        try {
            partition.ReadBlock((ulong)(slot * RegistryCopySectors), (ulong)RegistryCopySectors, data);
        } catch (Exception) {
            return false;
        }

        if (!IsCurrentRegistryHeader(data)) {
            return false;
        }

        uint count = ReadUInt32(data, 12);
        if (count > MaximumRegistryRecords || ReadUInt32(data, 24) != ComputeChecksum(data)) {
            return false;
        }

        sequence = ReadUInt64(data, 16);
        int offset = RegistryHeaderSize;
        for (uint index = 0; index < count; index++) {
            ulong deviceKey = ReadUInt64(data, offset);
            ulong recordStartSector = ReadUInt64(data, offset + 8);
            ulong sectorCount = ReadUInt64(data, offset + 16);
            int driveNameLength = data[offset + 24];
            if (driveNameLength <= 0 || driveNameLength > MaxDriveNameLength) {
                return false;
            }
            string driveName = Encoding.ASCII.GetString(data, offset + 25, driveNameLength);
            if (!TryNormalizeDriveName(driveName, out driveName) || sectorCount == 0) {
                return false;
            }
            records.Add(new DriveRecord(deviceKey, recordStartSector, sectorCount, driveName));
            offset += RegistryRecordSize;
        }
        return true;
    }

    private static void SaveRegistry(Partition partition, List<DriveRecord> records) {
        ReadRegistry(partition, out ulong sequence, out int activeSlot);
        WriteRegistry(partition, records, sequence, activeSlot);
    }

    private static List<DriveRecord> ReadRegistryFiles(
        List<string> mountPaths,
        bool[] mounted,
        IReadOnlyList<Partition> partitions,
        ulong[] volumeKeys,
        out string?[] selfLetters
    ) {
        selfLetters = new string?[mountPaths.Count];
        List<DriveRecord> records = new();
        for (int mountIndex = 0; mountIndex < mountPaths.Count; mountIndex++) {
            if (!mounted[mountIndex]) {
                continue;
            }
            Partition partition = partitions[mountIndex];
            ulong ownVolumeKey = mountIndex < volumeKeys.Length ? volumeKeys[mountIndex] : GetPartitionIdentityKey(partition);

            List<DriveRecord> partitionRecords = new();
            if (TryReadRegistryFile(mountPaths[mountIndex] + RegistryFileName, partitionRecords, out string? selfLetter, out ulong selfKey)
                && !string.IsNullOrEmpty(selfLetter)
                && (selfKey == ownVolumeKey || selfKey == 0)) {
                selfLetters[mountIndex] = selfLetter;
            }

            for (int index = 0; index < partitionRecords.Count; index++) {
                DriveRecord record = partitionRecords[index];
                int existingIndex = FindRecord(records, record.DeviceKey, record.StartSector, record.SectorCount);
                bool isOwnRecord = record.DeviceKey == ownVolumeKey
                    && record.StartSector == partition.StartSector && record.SectorCount == partition.BlockCount;
                if (existingIndex >= 0 && isOwnRecord) {
                    records[existingIndex] = record;
                } else if (existingIndex < 0 && records.Count < MaximumRegistryRecords) {
                    records.Add(record);
                }
            }
        }
        return records;
    }

    private static bool TryReadRegistryFile(
        string path,
        List<DriveRecord> records,
        out string? selfLetter,
        out ulong selfKey
    ) {
        selfLetter = null;
        selfKey = 0;
        try {
            string[] lines = File.ReadAllText(path).Split('\n');
            if (lines.Length == 0 || lines[0].TrimEnd('\r') != RegistryMagic) {
                return false;
            }

            for (int lineIndex = 1; lineIndex < lines.Length; lineIndex++) {
                string rawLine = lines[lineIndex].TrimEnd('\r');
                if (VolumeIdentity.TryParseSelfTag(rawLine, out string parsedLetter, out ulong parsedKey)) {
                    selfLetter = parsedLetter;
                    selfKey = parsedKey;
                    continue;
                }

                string[] fields = rawLine.Split('|');
                if (fields.Length != 4
                    || !ulong.TryParse(fields[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong deviceKey)
                    || !ulong.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong startSector)
                    || !ulong.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong sectorCount)
                    || !TryNormalizeDriveName(fields[3], out string driveName)
                    || sectorCount == 0) {
                    continue;
                }

                DriveRecord record = new(deviceKey, startSector, sectorCount, driveName);
                if (!ContainsRecord(records, record) && records.Count < MaximumRegistryRecords) {
                    records.Add(record);
                }
            }
            return true;
        } catch (IOException) {
            return false;
        }
    }

    private static void PersistDriveAssignment(string driveName, string mountPath) {
        Partition? target = null;
        IReadOnlyList<VfsMount> mounts = VfsManager.Mounts;
        List<string> mountPaths = new(mounts.Count);
        List<Partition> partitions = new(mounts.Count);
        List<bool> mountedPartitions = new(mounts.Count);
        for (int index = 0; index < mounts.Count; index++) {
            VfsMount mount = mounts[index];
            if (mount.Partition is null) {
                continue;
            }
            mountPaths.Add(mount.MountPoint);
            partitions.Add(mount.Partition);
            mountedPartitions.Add(true);
            if (string.Equals(mount.MountPoint, mountPath, StringComparison.OrdinalIgnoreCase)) {
                target = mount.Partition;
            }
        }
        if (target is null) {
            return;
        }

        bool[] mounted = mountedPartitions.ToArray();
        ulong[] volumeKeys = new ulong[mountPaths.Count];
        string[] driveLetters = new string[mountPaths.Count];
        for (int index = 0; index < mountPaths.Count; index++) {
            volumeKeys[index] = GetPartitionIdentityKey(partitions[index]);
            driveLetters[index] = GetDriveLetterForMount(mountPaths[index]);
        }

        List<DriveRecord> fileRecords = ReadRegistryFiles(mountPaths, mounted, partitions, volumeKeys, out _);
        List<DriveRecord> records;
        if (_metadataPartition is null) {
            records = fileRecords;
        } else {
            records = ReadRegistry(_metadataPartition, out _, out int activeSlot);
            if (activeSlot < 0) {
                records = fileRecords;
            }
        }
        DriveRecord assignment = new(GetPartitionIdentityKey(target), target.StartSector, target.BlockCount, driveName);
        for (int index = records.Count - 1; index >= 0; index--) {
            DriveRecord record = records[index];
            bool sameVolume = record.DeviceKey == assignment.DeviceKey
                && record.StartSector == assignment.StartSector && record.SectorCount == assignment.SectorCount;
            if (string.Equals(record.Letter, driveName, StringComparison.OrdinalIgnoreCase) && !sameVolume) {
                records.RemoveAt(index);
            }
        }

        int recordIndex = FindRecord(records, assignment.DeviceKey, target);
        if (recordIndex >= 0) {
            records[recordIndex] = assignment;
        } else if (records.Count < MaximumRegistryRecords) {
            records.Add(assignment);
        }

        if (_metadataPartition is not null) {
            SaveRegistry(_metadataPartition, records);
        }
        SaveRegistryFiles(mountPaths, mounted, partitions, volumeKeys, driveLetters, records);
    }

    private static bool ContainsRecord(List<DriveRecord> records, DriveRecord candidate) {
        for (int index = 0; index < records.Count; index++) {
            DriveRecord record = records[index];
            if (record.DeviceKey == candidate.DeviceKey && record.StartSector == candidate.StartSector
                && record.SectorCount == candidate.SectorCount) {
                return true;
            }
        }
        return false;
    }

    private static void SaveRegistryFiles(
        List<string> mountPaths,
        bool[] mounted,
        IReadOnlyList<Partition> partitions,
        ulong[] volumeKeys,
        string[] driveLetters,
        List<DriveRecord> records
    ) {
        StringBuilder bodyBuilder = new();
        for (int index = 0; index < records.Count; index++) {
            DriveRecord record = records[index];
            bodyBuilder.Append(record.DeviceKey.ToString("X16", CultureInfo.InvariantCulture)).Append('|')
                .Append(record.StartSector.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(record.SectorCount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(record.Letter).Append('\n');
        }
        string recordLines = bodyBuilder.ToString();

        for (int mountIndex = 0; mountIndex < mountPaths.Count; mountIndex++) {
            string mountPath = mountPaths[mountIndex];
            if (!mounted[mountIndex]
                || !ShouldPersistMetadataFile(partitions[mountIndex])
                || IsMountReadOnly(mountPath)) {
                continue;
            }

            string letter = mountIndex < driveLetters.Length ? driveLetters[mountIndex] : string.Empty;
            ulong key = mountIndex < volumeKeys.Length ? volumeKeys[mountIndex] : 0;
            StringBuilder perVolume = new();
            perVolume.Append(RegistryMagic).Append('\n');
            if (!string.IsNullOrEmpty(letter) && key != 0) {
                perVolume.Append(VolumeIdentity.FormatSelfTag(letter, key)).Append('\n');
            }
            perVolume.Append(recordLines);

            try {
                File.WriteAllText(mountPath + RegistryFileName, perVolume.ToString());
            } catch (UnauthorizedAccessException) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
            } catch (NotSupportedException) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
            } catch (IOException exception) {
                _readOnlyMounts.Add(mountPath.TrimEnd('/'));
                LogMessage(LogLevel.Debug, $"Skipped drive-letter metadata on read-only or unwritable mount {mountPath}: {exception.Message}");
            }
        }
    }

    private static bool ShouldPersistMetadataFile(Partition partition) {
        return partition.BlockSize != 0
            && (partition.BlockCount > MinimumMetadataFileBytes / partition.BlockSize
                || IsRemovableDevice(partition.Host));
    }

    public static string FormatSize(ulong bytes) {
        const ulong unit = 1024;
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };
        double value = bytes;
        int unitIndex = 0;
        while (value >= unit && unitIndex < units.Length - 1) {
            value /= unit;
            unitIndex++;
        }
        return value.ToString(unitIndex == 0 ? "0" : "0.##", CultureInfo.InvariantCulture) + " " + units[unitIndex];
    }

    private static void WriteRegistry(Partition partition, List<DriveRecord> records, ulong sequence, int activeSlot) {
        if (partition.BlockSize != 512 || records.Count > MaximumRegistryRecords) {
            return;
        }

        int targetSlot = activeSlot == 0 ? 1 : 0;
        byte[] data = new byte[RegistryCopySectors * 512];
        WriteMagic(data, 0);
        WriteUInt32(data, 8, RegistryVersion);
        WriteUInt32(data, 12, (uint)records.Count);
        WriteUInt64(data, 16, sequence + 1);
        int offset = RegistryHeaderSize;
        for (int index = 0; index < records.Count; index++) {
            DriveRecord record = records[index];
            WriteUInt64(data, offset, record.DeviceKey);
            WriteUInt64(data, offset + 8, record.StartSector);
            WriteUInt64(data, offset + 16, record.SectorCount);
            data[offset + 24] = (byte)record.Letter.Length;
            for (int letterIndex = 0; letterIndex < record.Letter.Length; letterIndex++) {
                data[offset + 25 + letterIndex] = (byte)record.Letter[letterIndex];
            }
            offset += RegistryRecordSize;
        }
        WriteUInt32(data, 24, ComputeChecksum(data));
        partition.WriteBlock((ulong)(targetSlot * RegistryCopySectors), (ulong)RegistryCopySectors, data);
        partition.Flush();
    }

    private static bool HasMagic(byte[] data, int offset) {
        for (int index = 0; index < RegistryMagic.Length; index++) {
            if (data[offset + index] != (byte)RegistryMagic[index]) {
                return false;
            }
        }
        return true;
    }

    private static bool IsCurrentRegistryHeader(byte[] data) {
        return HasMagic(data, 0) && ReadUInt32(data, 8) == RegistryVersion;
    }

    private static void WriteMagic(byte[] data, int offset) {
        for (int index = 0; index < RegistryMagic.Length; index++) {
            data[offset + index] = (byte)RegistryMagic[index];
        }
    }

    private static uint ComputeChecksum(byte[] data) {
        uint checksum = 0xFFFFFFFF;
        for (int index = 0; index < data.Length; index++) {
            byte value = index >= 24 && index < 28 ? (byte)0 : data[index];
            checksum ^= value;
            for (int bit = 0; bit < 8; bit++) {
                checksum = (checksum & 1) != 0 ? (checksum >> 1) ^ 0xEDB88320 : checksum >> 1;
            }
        }
        return ~checksum;
    }

    private static uint ReadUInt32(byte[] data, int offset) {
        return (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
    }

    private static ulong ReadUInt64(byte[] data, int offset) {
        return ReadUInt32(data, offset) | ((ulong)ReadUInt32(data, offset + 4) << 32);
    }

    private static void WriteUInt32(byte[] data, int offset, uint value) {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteUInt64(byte[] data, int offset, ulong value) {
        WriteUInt32(data, offset, (uint)value);
        WriteUInt32(data, offset + 4, (uint)(value >> 32));
    }

    private readonly struct DriveRecord {
        public DriveRecord(ulong deviceKey, ulong startSector, ulong sectorCount, string letter) {
            DeviceKey = deviceKey;
            StartSector = startSector;
            SectorCount = sectorCount;
            Letter = letter;
        }

        public ulong DeviceKey { get; }
        public ulong StartSector { get; }
        public ulong SectorCount { get; }
        public string Letter { get; }
    }
}

public static class YPath {
    public static string ToVfs(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return Directory.GetCurrentDirectory();
        }

        string value = path;
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal)
            || value.StartsWith(@"\\.\", StringComparison.Ordinal)
            || value.StartsWith("//?/", StringComparison.Ordinal)
            || value.StartsWith("//./", StringComparison.Ordinal)) {
            value = value.Substring(4);
        }
        value = value.Replace('\\', '/');

        string root;
        string remainder;
        int floor;

        int colonIndex = value.IndexOf(':');
        if (colonIndex > 0 && colonIndex <= YVolumeManager.MaxDriveNameLength
            && YVolumeManager.TryNormalizeDriveName(value.Substring(0, colonIndex), out string driveName)) {
            string suffix = value.Substring(colonIndex + 1);
            bool rooted = suffix.StartsWith("/", StringComparison.Ordinal);
            string volumeRoot = YVolumeManager.TryGetVolumePath(driveName, out string mappedRoot)
                ? mappedRoot
                : $"/Unmounted_{driveName}";
            floor = CountSegments(volumeRoot);
            if (rooted) {
                root = volumeRoot;
                remainder = suffix.TrimStart('/');
            } else {
                root = YVolumeManager.TryGetCurrentDirectory(driveName, out string driveDirectory)
                    ? driveDirectory
                    : volumeRoot;
                remainder = suffix;
            }
        } else if (value.StartsWith("/Device/", StringComparison.OrdinalIgnoreCase)
            || value.Equals("/Device", StringComparison.OrdinalIgnoreCase)) {
            root = "/";
            remainder = value.TrimStart('/');
            floor = 0;
        } else if (value.StartsWith("/", StringComparison.Ordinal)) {
            root = ResolveRootedPath(value, out remainder, out floor);
        } else {
            root = Directory.GetCurrentDirectory();
            remainder = value;
            floor = YVolumeManager.TryGetVolumePath(YVolumeManager.CurrentDrive, out string currentRoot)
                && IsWithin(root, currentRoot) ? CountSegments(currentRoot) : 0;
        }

        return NormalizeUnbounded(root, remainder, floor);
    }

    public static string ToWindowsDisplay(string anyPath) {
        string vfsPath = ToVfs(anyPath);
        string selectedDrive = string.Empty;
        string selectedRoot = string.Empty;
        foreach (KeyValuePair<string, string> drive in YVolumeManager.GetDrives()) {
            if ((vfsPath.Equals(drive.Value, StringComparison.OrdinalIgnoreCase)
                || vfsPath.StartsWith(drive.Value + "/", StringComparison.OrdinalIgnoreCase))
                && drive.Value.Length > selectedRoot.Length) {
                selectedDrive = drive.Key;
                selectedRoot = drive.Value;
            }
        }

        if (selectedDrive.Length == 0) {
            return vfsPath.Replace('/', '\\');
        }
        string subPath = vfsPath.Length == selectedRoot.Length
            ? string.Empty
            : vfsPath.Substring(selectedRoot.Length + 1).Replace('/', '\\');
        return subPath.Length == 0 ? $"{selectedDrive}:\\" : $"{selectedDrive}:\\{subPath}";
    }

    private static string ResolveRootedPath(string value, out string remainder, out int floor) {
        if (YVolumeManager.TryGetVolumePath(YVolumeManager.CurrentDrive, out string currentRoot)) {
            remainder = value.TrimStart('/');
            floor = CountSegments(currentRoot);
            return currentRoot;
        }
        remainder = value.TrimStart('/');
        floor = 0;
        return "/";
    }

    private static string NormalizeUnbounded(string root, string relative, int floor) {
        List<string> segments = new();
        PushSegments(root, segments, 0);
        floor = Math.Min(floor, segments.Count);
        PushSegments(relative, segments, floor);
        if (segments.Count == 0) {
            return "/";
        }

        StringBuilder builder = new(root.Length + relative.Length + 2);
        for (int index = 0; index < segments.Count; index++) {
            builder.Append('/');
            builder.Append(segments[index]);
        }
        return builder.ToString();
    }

    private static void PushSegments(string path, List<string> segments, int floor) {
        int start = 0;
        for (int index = 0; index <= path.Length; index++) {
            if (index != path.Length && path[index] != '/') {
                continue;
            }
            int length = index - start;
            if (length > 0) {
                string segment = path.Substring(start, length);
                if (segment == "..") {
                    if (segments.Count > floor) {
                        segments.RemoveAt(segments.Count - 1);
                    }
                } else if (segment != ".") {
                    segments.Add(segment);
                }
            }
            start = index + 1;
        }
    }

    private static int CountSegments(string path) {
        int count = 0;
        bool insideSegment = false;
        for (int index = 0; index < path.Length; index++) {
            if (path[index] == '/') {
                insideSegment = false;
            } else if (!insideSegment) {
                count++;
                insideSegment = true;
            }
        }
        return count;
    }

    private static bool IsWithin(string path, string root) {
        return path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }
}

public static class YFile {
    public static bool Exists(string path) => File.Exists(YPath.ToVfs(path));
    public static long GetLength(string path) {
        string vfsPath = YPath.ToVfs(path);
        if (VfsManager.TryStat(vfsPath, out VfsStat stat)) {
            return (long)stat.Size;
        }
        return new FileInfo(vfsPath).Length;
    }
    public static void WriteAllText(string path, string content) => File.WriteAllText(YPath.ToVfs(path), content);
    public static void AppendAllText(string path, string content) => File.AppendAllText(YPath.ToVfs(path), content);
    public static string ReadAllText(string path) => File.ReadAllText(YPath.ToVfs(path));
    public static byte[] ReadAllBytes(string path) => File.ReadAllBytes(YPath.ToVfs(path));
    public static void WriteAllBytes(string path, byte[] bytes) => File.WriteAllBytes(YPath.ToVfs(path), bytes);
    public static void Delete(string path) => File.Delete(YPath.ToVfs(path));
    public static void Copy(string source, string destination, bool overwrite = false) => File.Copy(YPath.ToVfs(source), YPath.ToVfs(destination), overwrite);
    public static void Move(string source, string destination, bool overwrite = false) => File.Move(YPath.ToVfs(source), YPath.ToVfs(destination), overwrite);
    public static FileStream Open(string path, FileMode mode, FileAccess access = FileAccess.ReadWrite) => new(YPath.ToVfs(path), mode, access);
}

public static class YDirectory {
    public static bool Exists(string path) => Directory.Exists(YPath.ToVfs(path));
    public static DirectoryInfo CreateDirectory(string path) => Directory.CreateDirectory(YPath.ToVfs(path));
    public static void Delete(string path, bool recursive = false) => Directory.Delete(YPath.ToVfs(path), recursive);

    public static string[] GetFiles(string path, string searchPattern = "*") {
        string[] files = Directory.GetFiles(YPath.ToVfs(path), searchPattern);
        for (int index = 0; index < files.Length; index++) {
            files[index] = YPath.ToWindowsDisplay(files[index]);
        }
        return files;
    }

    public static string[] GetDirectories(string path, string searchPattern = "*") {
        string[] directories = Directory.GetDirectories(YPath.ToVfs(path), searchPattern);
        for (int index = 0; index < directories.Length; index++) {
            directories[index] = YPath.ToWindowsDisplay(directories[index]);
        }
        return directories;
    }

    public static void SetCurrentDirectory(string path) {
        string vfsPath = YPath.ToVfs(path);
        Directory.SetCurrentDirectory(vfsPath);
        YVolumeManager.UpdateCurrentDirectory(vfsPath);
    }

    public static string GetCurrentDirectory() => YPath.ToWindowsDisplay(Directory.GetCurrentDirectory());
}

public sealed class SystemVolumeService : ISystemVolumeService {
    private static readonly Fat32SpaceScanner _fatScanner = new();
    private static readonly VolumeSpaceCoordinator _spaceCoordinator = new(OnSpaceCacheInvalidated);
    private string? _preferredSystemDriveRoot;

    public bool HasSystemVolume => SystemDriveRoot is not null;

    public void SetPreferredSystemDrive(string? driveRoot) {
        if (string.IsNullOrWhiteSpace(driveRoot)) {
            _preferredSystemDriveRoot = null;
            return;
        }

        string trimmed = driveRoot.Trim().Replace('/', '\\');
        if (trimmed.Length > 0 && char.IsLetter(trimmed[0])) {
            _preferredSystemDriveRoot = $"{char.ToUpperInvariant(trimmed[0])}:\\";
        } else {
            _preferredSystemDriveRoot = null;
        }
    }

    public bool IsSystemVolumeReadOnly {
        get {
            string? root = SystemDriveRoot;
            return root is not null && IsDriveReadOnly(root);
        }
    }

    public string? SystemDriveRoot {
        get {
            IReadOnlyDictionary<string, string> drives = YVolumeManager.GetDrives();
            if (!string.IsNullOrWhiteSpace(_preferredSystemDriveRoot)) {
                string prefLetter = _preferredSystemDriveRoot.Substring(0, 1);
                if (YVolumeManager.TryGetVolumePath(prefLetter, out _)) {
                    return _preferredSystemDriveRoot;
                }
            }

            if (YVolumeManager.TryGetVolumePath("C", out string cMount)
                && !YVolumeManager.IsMountReadOnly(cMount)
                && HasSystemInstallationOnMount(cMount)) {
                return "C:\\";
            }

            foreach (KeyValuePair<string, string> drive in drives) {
                if (!YVolumeManager.IsMountReadOnly(drive.Value) && HasSystemInstallationOnMount(drive.Value)) {
                    return $"{drive.Key}:\\";
                }
            }

            if (YVolumeManager.TryGetVolumePath("C", out cMount) && !YVolumeManager.IsMountReadOnly(cMount)) {
                return "C:\\";
            }

            foreach (KeyValuePair<string, string> drive in drives) {
                if (!YVolumeManager.IsMountReadOnly(drive.Value)) {
                    return $"{drive.Key}:\\";
                }
            }

            if (YVolumeManager.TryGetVolumePath("C", out _)) {
                return "C:\\";
            }

            foreach (KeyValuePair<string, string> drive in drives) {
                return $"{drive.Key}:\\";
            }

            return null;
        }
    }

    private static bool HasSystemInstallationOnMount(string mountPoint) {
        string root = mountPoint.TrimEnd('/');
        try {
            return File.Exists(root + "/Yindows/Config/system.reg.a")
                || File.Exists(root + "/Yindows/Config/system.reg.b")
                || File.Exists(root + "/Yindows/install.meta")
                || File.Exists(root + "/Windows/Fonts/segoeui.ttf");
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    public IReadOnlyList<string> GetMountedDriveRoots() {
        IReadOnlyDictionary<string, string> drives = YVolumeManager.GetDrives();
        List<string> roots = new(drives.Count);
        foreach (KeyValuePair<string, string> drive in drives) {
            roots.Add($"{drive.Key}:\\");
        }
        return roots;
    }

    public bool IsDriveReadOnly(string driveRootOrPath) {
        if (string.IsNullOrWhiteSpace(driveRootOrPath)) {
            return true;
        }

        string vfsPath = YPath.ToVfs(driveRootOrPath);
        IReadOnlyDictionary<string, string> drives = YVolumeManager.GetDrives();
        foreach (KeyValuePair<string, string> drive in drives) {
            string mountRoot = drive.Value.TrimEnd('/');
            if (vfsPath.Equals(mountRoot, StringComparison.OrdinalIgnoreCase)
                || vfsPath.StartsWith(mountRoot + "/", StringComparison.OrdinalIgnoreCase)) {
                return YVolumeManager.IsMountReadOnly(mountRoot);
            }
        }
        return false;
    }

    public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
        totalBytes = 0;
        freeBytes = 0;
        if (!TryResolveDriveAndMount(driveRoot, out string driveName, out _)) {
            return false;
        }

        DriveSpaceInfo info = _spaceCoordinator.GetInfo(driveName);
        if (info.State == DriveSpaceState.Known) {
            totalBytes = info.TotalBytes;
            freeBytes = info.FreeBytes;
            return true;
        }
        if (info.State == DriveSpaceState.Failed || info.State == DriveSpaceState.Scanning) {
            return false;
        }

        RequestDriveSpaceScan(driveName, forceRefresh: false);
        info = _spaceCoordinator.GetInfo(driveName);
        if (info.State == DriveSpaceState.Known) {
            totalBytes = info.TotalBytes;
            freeBytes = info.FreeBytes;
            return true;
        }
        return false;
    }

    public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
        totalBytes = 0;
        freeBytes = 0;
        isScanning = false;
        if (!TryNormalizeDriveKey(driveRoot, out string driveName)) {
            return false;
        }

        return _spaceCoordinator.TryGetCachedSpace(driveName, out totalBytes, out freeBytes, out isScanning);
    }

    public DriveSpaceInfo GetDriveSpaceInfo(string driveRoot) {
        if (!TryNormalizeDriveKey(driveRoot, out string driveName)) {
            return new DriveSpaceInfo(DriveSpaceState.Unknown, 0, 0);
        }

        return _spaceCoordinator.GetInfo(driveName);
    }

    public bool HasPendingDriveSpaceScans => _fatScanner.HasPending;

    public bool PumpDriveSpaceScanStep(int maxChunks = 2) {
        return _fatScanner.PumpStep(maxChunks);
    }

    public string? GetActiveDriveSpaceScanStatus() {
        return _fatScanner.ActiveStatus;
    }

    public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) {
        List<(string DriveName, string MountPoint)> targets = new();
        if (!string.IsNullOrWhiteSpace(driveRoot)) {
            if (TryResolveDriveAndMount(driveRoot, out string singleDrive, out string singleMount)) {
                targets.Add((singleDrive, singleMount));
            }
        } else {
            IReadOnlyDictionary<string, string> drives = YVolumeManager.GetDrives();
            foreach (KeyValuePair<string, string> drive in drives) {
                targets.Add((drive.Key, drive.Value));
            }
        }

        for (int index = 0; index < targets.Count; index++) {
            (string driveName, string mountPoint) = targets[index];
            RequestSingleDriveSpaceScan(driveName, mountPoint, forceRefresh);
        }
    }

    private static void RequestSingleDriveSpaceScan(string driveName, string mountPoint, bool forceRefresh) {
        string normalizedMount = mountPoint.TrimEnd('/');
        if (!VfsManager.TryGetMount(normalizedMount, out VfsMount mount) || mount.Partition is null) {
            _spaceCoordinator.SetFailed(driveName, volumeKey: 0UL, totalBytes: 0UL);
            return;
        }

        Partition partition = mount.Partition;
        ulong volumeKey = YVolumeManager.ComputePartitionIdentityKey(partition);
        if (_spaceCoordinator.ShouldSkipScan(driveName, volumeKey, forceRefresh)) {
            return;
        }

        if (forceRefresh) {
            _fatScanner.CancelDrive(driveName);
        }

        if (TryReadFastFat32Space(mountPoint, out ulong totalBytes, out ulong freeBytes, out ulong partitionTotalBytes)) {
            _spaceCoordinator.SetKnown(driveName, volumeKey, totalBytes, freeBytes);
            return;
        }

        bool isReadOnly = YVolumeManager.IsMountReadOnly(normalizedMount);
        if (partition.BlockSize != 512) {
            // O(1) capacity for ISO9660 CD-ROMs and non-512-byte read-only media.
            _spaceCoordinator.SetKnown(driveName, volumeKey, partitionTotalBytes, 0UL);
            return;
        }

        if (TryReadFat32Bpb(partition, out Fat32BpbInfo bpb)) {
            long generation = _spaceCoordinator.BeginScan(driveName, volumeKey, bpb.TotalDataBytes);
            bool queued = _fatScanner.Enqueue(
                driveName,
                mountPoint,
                partition,
                bpb,
                canWriteFsInfo: !isReadOnly,
                volumeKey,
                generation,
                IsFatScanStillValid,
                OnFatScanCompleted);
            if (!queued) {
                _spaceCoordinator.CompleteScan(
                    driveName,
                    volumeKey,
                    generation,
                    bpb.TotalDataBytes,
                    0UL,
                    succeeded: false,
                    ResolveMountedVolumeKey);
            }
            return;
        }

        if (isReadOnly && partitionTotalBytes > 0) {
            _spaceCoordinator.SetKnown(driveName, volumeKey, partitionTotalBytes, 0UL);
        } else {
            _spaceCoordinator.SetFailed(driveName, volumeKey, partitionTotalBytes);
        }
    }

    private static ulong? ResolveMountedVolumeKey(string driveName) {
        if (!YVolumeManager.TryGetVolumePath(driveName, out string mountPoint)) {
            return null;
        }
        if (!VfsManager.TryGetMount(mountPoint.TrimEnd('/'), out VfsMount mount) || mount.Partition is null) {
            return null;
        }
        return YVolumeManager.ComputePartitionIdentityKey(mount.Partition);
    }

    private static bool IsFatScanStillValid(string driveName, ulong volumeKey, long generation) {
        return _spaceCoordinator.IsScanCurrent(driveName, volumeKey, generation, ResolveMountedVolumeKey);
    }

    private static void OnFatScanCompleted(
        string driveName,
        ulong volumeKey,
        long generation,
        ulong totalBytes,
        ulong freeBytes,
        bool succeeded
    ) {
        _spaceCoordinator.CompleteScan(
            driveName,
            volumeKey,
            generation,
            totalBytes,
            freeBytes,
            succeeded,
            ResolveMountedVolumeKey);
    }

    private static void OnSpaceCacheInvalidated(string? driveName) {
        if (string.IsNullOrWhiteSpace(driveName)) {
            _fatScanner.CancelAll();
            return;
        }
        _fatScanner.CancelDrive(driveName);
    }

    private static bool TryReadFat32Bpb(Partition partition, out Fat32BpbInfo bpb) {
        bpb = default;
        if (partition.BlockSize != 512 || partition.BlockCount < 2) {
            return false;
        }

        try {
            byte[] sector = new byte[512];
            partition.ReadBlock(0, 1, sector);
            return Fat32SpaceParser.TryParseBootSector(sector, out bpb) && bpb.FsInfoSector < partition.BlockCount;
        } catch (IOException ex) {
            Log.WriteString($"[SystemVolumeService] FAT32 BPB read I/O error: {ex.Message}\n");
            return false;
        } catch (InvalidOperationException ex) {
            Log.WriteString($"[SystemVolumeService] FAT32 BPB read error: {ex.Message}\n");
            return false;
        } catch (NotSupportedException ex) {
            Log.WriteString($"[SystemVolumeService] FAT32 BPB read unsupported: {ex.Message}\n");
            return false;
        }
    }

    public static void InvalidateDriveSpaceCache(string? driveName = null) {
        if (string.IsNullOrWhiteSpace(driveName)) {
            _spaceCoordinator.Invalidate(null);
            return;
        }
        if (TryNormalizeDriveKey(driveName, out string normalized)) {
            _spaceCoordinator.Invalidate(normalized);
        }
    }

    public static bool TryReadFastFat32Space(
        string mountPoint,
        out ulong totalBytes,
        out ulong freeBytes,
        out ulong partitionTotalBytes
    ) {
        totalBytes = 0;
        freeBytes = 0;
        partitionTotalBytes = 0;

        string normalizedMount = mountPoint.TrimEnd('/');
        if (!VfsManager.TryGetMount(normalizedMount, out VfsMount mount) || mount.Partition is null) {
            return false;
        }

        Partition partition = mount.Partition;
        partitionTotalBytes = partition.BlockCount * partition.BlockSize;
        if (partition.BlockSize != 512 || partition.BlockCount < 2) {
            return false;
        }

        try {
            byte[] sector = new byte[512];
            partition.ReadBlock(0, 1, sector);
            if (!Fat32SpaceParser.TryParseBootSector(sector, out Fat32BpbInfo bpb)) {
                return false;
            }
            if (bpb.FsInfoSector >= partition.BlockCount) {
                return false;
            }

            partition.ReadBlock(bpb.FsInfoSector, 1, sector);
            return Fat32SpaceParser.TryParseFsInfo(sector, bpb, out totalBytes, out freeBytes);
        } catch (IOException ex) {
            Log.WriteString($"[SystemVolumeService] Fast FAT32 read I/O error on {normalizedMount}: {ex.Message}\n");
            return false;
        } catch (InvalidOperationException ex) {
            Log.WriteString($"[SystemVolumeService] Fast FAT32 read error on {normalizedMount}: {ex.Message}\n");
            return false;
        } catch (NotSupportedException ex) {
            Log.WriteString($"[SystemVolumeService] Fast FAT32 unsupported on {normalizedMount}: {ex.Message}\n");
            return false;
        } catch (ArgumentException ex) {
            Log.WriteString($"[SystemVolumeService] Fast FAT32 invalid arg on {normalizedMount}: {ex.Message}\n");
            return false;
        }
    }

    private static bool TryNormalizeDriveKey(string? driveRoot, out string driveName) {
        driveName = string.Empty;
        if (string.IsNullOrWhiteSpace(driveRoot)) {
            return false;
        }

        string trimmed = driveRoot.Trim().TrimEnd('\\', '/');
        int colonIndex = trimmed.IndexOf(':');
        if (colonIndex > 0) {
            trimmed = trimmed.Substring(0, colonIndex);
        }
        return YVolumeManager.TryNormalizeDriveName(trimmed, out driveName);
    }

    private static bool TryResolveDriveAndMount(string? driveRoot, out string driveName, out string mountPoint) {
        mountPoint = string.Empty;
        return TryNormalizeDriveKey(driveRoot, out driveName)
            && YVolumeManager.TryGetVolumePath(driveName, out mountPoint);
    }

    public string ResolveToVfsPath(string path) {
        return YPath.ToVfs(path);
    }

    public string ToDisplayPath(string path) {
        return YPath.ToWindowsDisplay(path);
    }
}

public sealed class YFileSystemService : IFileSystemService {
    public bool FileExists(string path) {
        return YFile.Exists(path);
    }

    public bool DirectoryExists(string path) {
        return YDirectory.Exists(path);
    }

    public void EnsureDirectory(string path) {
        YDirectory.CreateDirectory(path);
    }

    public long GetFileLength(string path) {
        return YFile.GetLength(path);
    }

    public string ReadAllText(string path) {
        return YFile.ReadAllText(path);
    }

    public void WriteAllText(string path, string content) {
        EnsureNotVfsProtected(path);
        YFile.WriteAllText(path, content);
    }

    public byte[] ReadAllBytes(string path) {
        return YFile.ReadAllBytes(path);
    }

    public byte[] ReadHeaderBytes(string path, int maxBytes) {
        if (maxBytes <= 0 || !YFile.Exists(path)) {
            return Array.Empty<byte>();
        }

        using FileStream stream = YFile.Open(path, FileMode.Open, FileAccess.Read);
        long available = stream.Length;
        if (available <= 0) {
            return Array.Empty<byte>();
        }

        int toRead = (int)Math.Min(maxBytes, available);
        byte[] buffer = new byte[toRead];
        int totalRead = 0;
        while (totalRead < toRead) {
            int read = stream.Read(buffer, totalRead, toRead - totalRead);
            if (read <= 0) {
                break;
            }
            totalRead += read;
        }

        if (totalRead == toRead) {
            return buffer;
        }

        byte[] trimmed = new byte[totalRead];
        Array.Copy(buffer, 0, trimmed, 0, totalRead);
        return trimmed;
    }

    public void WriteAllBytes(string path, byte[] bytes) {
        EnsureNotVfsProtected(path);
        YFile.WriteAllBytes(path, bytes);
    }

    public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) {
        EnsureNotVfsProtected(destinationPath);
        YFile.Copy(sourcePath, destinationPath, overwrite);
    }

    public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) {
        EnsureNotVfsProtected(sourcePath);
        EnsureNotVfsProtected(destinationPath);
        YFile.Move(sourcePath, destinationPath, overwrite);
    }

    public void DeleteFile(string path) {
        EnsureNotVfsProtected(path);
        YFile.Delete(path);
    }

    private static void EnsureNotVfsProtected(string path) {
        if (ProtectedSystemPaths.IsVfsProtected(path)) {
            throw new UnauthorizedAccessException(ProtectedSystemPaths.GetProtectionReason(path));
        }
    }

    public void DeleteDirectory(string path, bool recursive = false) {
        YDirectory.Delete(path, recursive);
    }

    public string[] GetFiles(string path, string searchPattern = "*") {
        return YDirectory.GetFiles(path, searchPattern);
    }

    public string[] GetDirectories(string path, string searchPattern = "*") {
        return YDirectory.GetDirectories(path, searchPattern);
    }
}