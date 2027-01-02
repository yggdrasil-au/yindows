using System;
using System.Collections.Generic;
using Cosmos.Kernel.HAL.Devices.Storage;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.Storage;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Vfs;

namespace yggdrasilKernel.Kernel.Storage;

public static class DiskFormatter {
    public const string FatFilesystemName = "fat";
    public const string Iso9660FilesystemName = "iso9660";
    public const ulong MetadataPartitionSectors = 204800;
    public const ulong EspPartitionSectorsLarge = 204800;     // 100 MiB
    public const ulong EspPartitionSectorsCompact = 131072;   // 64 MiB
    public const ulong BiosBootPartitionSectors = 2048;       // 1 MiB
    public const ulong MetadataPartitionSectorsCompact = 32768; // 16 MiB
    private const ulong FirstPartitionSector = 2048;
    private const ulong AlignmentSectors = 2048;
    private const ulong ResetPrimaryTableSectors = 34;
    private const ulong GptBackupTableSectors = 33;
    private const int WipeBufferBytes = 65536;
    private const byte Fat32MbrType = 0x0C;
    private const byte MetadataMbrType = 0xDA;
    public static readonly Guid EfiSystemPartitionType = new("C12A7328-F81F-11D2-BA4B-00A0C93EC93B");
    public static readonly Guid BiosBootPartitionType = new("21686148-6449-6E6F-744E-656564454649");
    public static readonly Guid MetadataGptType = new("7E6D4A31-6E59-4D53-9A61-594D45544131");
    private static readonly string[] _supportedFilesystems = { FatFilesystemName };

    public static IReadOnlyList<string> SupportedFilesystems => _supportedFilesystems;

    public static bool IsSupportedFilesystem(string filesystem) {
        for (int index = 0; index < _supportedFilesystems.Length; index++) {
            if (string.Equals(_supportedFilesystems[index], filesystem, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }
        return false;
    }

    public static bool TryInitializeDisk(IBlockDevice disk, bool reserveMetadata, out Partition? metadataPartition, out Partition? dataPartition) {
        metadataPartition = null;
        dataPartition = null;

        if (disk.BlockSize != 512 || disk.BlockCount <= FirstPartitionSector + 1 || StorageManager.GetPartitions(disk).Count != 0) {
            return false;
        }

        bool isGpt = Gpt.IsGpt(disk);
        bool isMbr = Mbr.IsMbr(disk);
        if (!isGpt && !isMbr) {
            if (!IsBlankDisk(disk)) {
                return false;
            }

            Mbr.Create(disk);
            EnsureNonZeroMbrSignature(disk);
        }

        ulong dataStart = FirstPartitionSector;
        if (reserveMetadata) {
            if (disk.BlockCount < (1024UL * 1024 * 1024) / disk.BlockSize
                || disk.BlockCount - FirstPartitionSector <= MetadataPartitionSectors + AlignmentSectors) {
                return false;
            }

            if (!PartitionManager.Create(disk, FirstPartitionSector, MetadataPartitionSectors, MetadataMbrType, MetadataGptType)) {
                return false;
            }

            dataStart = AlignUp(FirstPartitionSector + MetadataPartitionSectors, AlignmentSectors);
        }

        if (dataStart >= disk.BlockCount) {
            return false;
        }

        ulong dataCount = Math.Min(disk.BlockCount - dataStart, uint.MaxValue);
        if (!PartitionManager.Create(disk, dataStart, dataCount, Fat32MbrType, Gpt.BasicDataPartitionType)) {
            StorageManager.RescanPartitions(disk);
            metadataPartition = FindPartition(disk, FirstPartitionSector, MetadataPartitionSectors);
            return false;
        }

        StorageManager.RescanPartitions(disk);
        metadataPartition = reserveMetadata ? FindPartition(disk, FirstPartitionSector, MetadataPartitionSectors) : null;
        dataPartition = FindPartition(disk, dataStart, dataCount);
        return dataPartition is not null;
    }

    public static bool TryCreateMetadataPartition(IBlockDevice disk, out Partition? metadataPartition) {
        metadataPartition = null;
        if (disk.BlockSize != 512 || disk.BlockCount <= FirstPartitionSector
            || (!Gpt.IsGpt(disk) && !Mbr.IsMbr(disk))) {
            return false;
        }

        List<Partition> partitions = new(StorageManager.GetPartitions(disk));
        partitions.Sort((left, right) => left.StartSector.CompareTo(right.StartSector));
        ulong candidate = FirstPartitionSector;

        foreach (Partition partition in partitions) {
            if (partition.StartSector >= candidate && partition.StartSector - candidate >= MetadataPartitionSectors) {
                break;
            }

            ulong end = partition.StartSector + partition.BlockCount;
            if (end > candidate) {
                candidate = AlignUp(end, AlignmentSectors);
            }
        }

        if (candidate >= disk.BlockCount || disk.BlockCount - candidate < MetadataPartitionSectors) {
            return false;
        }

        if (!PartitionManager.Create(disk, candidate, MetadataPartitionSectors, MetadataMbrType, MetadataGptType)) {
            return false;
        }

        StorageManager.RescanPartitions(disk);
        metadataPartition = FindPartition(disk, candidate, MetadataPartitionSectors);
        return metadataPartition is not null;
    }

    public static bool TryEnsureMetadataPartitionFirst(
        Partition selectedDataPartition,
        out Partition dataPartition,
        out Partition? metadataPartition,
        out string failureReason
    ) {
        dataPartition = selectedDataPartition;
        metadataPartition = null;
        failureReason = string.Empty;

        IBlockDevice disk = selectedDataPartition.Host;
        if (YVolumeManager.IsRemovableDevice(disk)) {
            return true;
        }
        if (!Gpt.IsGpt(disk) && !Mbr.IsMbr(disk)) {
            failureReason = "The disk has no supported partition table.";
            return false;
        }

        List<Partition> partitions = new(StorageManager.GetPartitions(disk));
        partitions.Sort((left, right) => left.StartSector.CompareTo(right.StartSector));
        if (partitions.Count == 0) {
            failureReason = "The disk has no partitions.";
            return false;
        }

        Partition? existingMetadata = null;
        for (int index = 0; index < partitions.Count; index++) {
            if (YVolumeManager.IsMetadataPartition(partitions[index])) {
                existingMetadata = partitions[index];
                break;
            }
        }
        if (existingMetadata is not null) {
            if (!ReferenceEquals(existingMetadata, partitions[0])) {
                failureReason = "A metadata partition already exists, but it is not the first partition; the layout was left unchanged.";
                return false;
            }
            metadataPartition = existingMetadata;
            dataPartition = FindPartition(disk, selectedDataPartition.StartSector, selectedDataPartition.BlockCount) ?? selectedDataPartition;
            return true;
        }

        Partition first = partitions[0];
        if (first.StartSector < FirstPartitionSector) {
            failureReason = "The first partition starts before the supported metadata layout.";
            return false;
        }

        if (first.StartSector - FirstPartitionSector >= MetadataPartitionSectors) {
            if (!TryCreateMetadataPartitionAt(disk, FirstPartitionSector, out metadataPartition)) {
                failureReason = "Could not create the metadata partition in the free space before the first volume.";
                return false;
            }
            dataPartition = FindPartition(disk, selectedDataPartition.StartSector, selectedDataPartition.BlockCount) ?? selectedDataPartition;
            return true;
        }

        ulong metadataEnd = AlignUp(FirstPartitionSector + MetadataPartitionSectors, AlignmentSectors);
        ulong firstEnd = first.StartSector + first.BlockCount;
        ulong nextPartitionStart = partitions.Count > 1 ? partitions[1].StartSector : disk.BlockCount;
        bool firstIsSelected = first.StartSector == selectedDataPartition.StartSector
            && first.BlockCount == selectedDataPartition.BlockCount;

        if (metadataEnd <= nextPartitionStart && first.BlockCount <= nextPartitionStart - metadataEnd
            && YVolumeManager.GetMountPointForPartition(first) is null) {
            PartitionManager.PartitionLocation location = new(first.StartSector, first.BlockCount);
            if (PartitionManager.MoveWithData(disk, location, metadataEnd)) {
                StorageManager.RescanPartitions(disk);
                Partition? movedFirst = FindPartition(disk, metadataEnd, first.BlockCount);
                if (movedFirst is not null && TryCreateMetadataPartitionAt(disk, FirstPartitionSector, out metadataPartition)) {
                    dataPartition = firstIsSelected
                        ? movedFirst
                        : FindPartition(disk, selectedDataPartition.StartSector, selectedDataPartition.BlockCount) ?? selectedDataPartition;
                    return true;
                }

                if (movedFirst is not null) {
                    PartitionManager.MoveWithData(disk, new PartitionManager.PartitionLocation(metadataEnd, first.BlockCount), first.StartSector);
                    StorageManager.RescanPartitions(disk);
                }
            }
        }

        if (!firstIsSelected || partitions.Count != 1 || first.StartSector != FirstPartitionSector || firstEnd <= metadataEnd) {
            failureReason = "There is not enough free space before the first partition to add metadata safely.";
            return false;
        }

        ulong resizedDataCount = firstEnd - metadataEnd;
        if (!PartitionManager.Delete(disk, new PartitionManager.PartitionLocation(first.StartSector, first.BlockCount))) {
            failureReason = "Could not remove the selected partition entry to create the metadata-first layout.";
            return false;
        }
        if (!PartitionManager.Create(disk, FirstPartitionSector, MetadataPartitionSectors, MetadataMbrType, MetadataGptType)) {
            StorageManager.RescanPartitions(disk);
            failureReason = "Could not create the metadata partition after removing the selected volume.";
            return false;
        }
        if (!PartitionManager.Create(disk, metadataEnd, resizedDataCount, Fat32MbrType, Gpt.BasicDataPartitionType)) {
            StorageManager.RescanPartitions(disk);
            failureReason = "Metadata was created, but the formatted data partition could not be recreated.";
            return false;
        }

        StorageManager.RescanPartitions(disk);
        metadataPartition = FindPartition(disk, FirstPartitionSector, MetadataPartitionSectors);
        dataPartition = FindPartition(disk, metadataEnd, resizedDataCount)!;
        if (metadataPartition is null || dataPartition is null) {
            failureReason = "The new metadata-first layout could not be rescanned.";
            return false;
        }
        return true;
    }

    public static bool TryResetDisk(
        IBlockDevice disk,
        bool reserveMetadata,
        out Partition? metadataPartition,
        out Partition? dataPartition
    ) {
        metadataPartition = null;
        dataPartition = null;
        if (disk.BlockSize != 512 || disk.BlockCount <= ResetPrimaryTableSectors + GptBackupTableSectors) {
            return false;
        }

        bool useGpt = Gpt.IsGpt(disk) || HasGptBackupHeader(disk);
        if (useGpt) {
            byte[] zeroedBackup = new byte[(int)(GptBackupTableSectors * disk.BlockSize)];
            disk.WriteBlock(disk.BlockCount - GptBackupTableSectors, GptBackupTableSectors, zeroedBackup);
            Gpt.Create(disk);
        } else {
            Mbr.Create(disk);
            EnsureNonZeroMbrSignature(disk);
        }
        disk.Flush();
        StorageManager.RescanPartitions(disk);
        return TryInitializeDisk(disk, reserveMetadata, out metadataPartition, out dataPartition);
    }

    public static bool TryWipeDisk(IBlockDevice disk) {
        if (disk.BlockSize == 0 || disk.BlockSize > WipeBufferBytes) {
            return false;
        }

        ulong blocksPerChunk = (ulong)WipeBufferBytes / disk.BlockSize;
        byte[] zeros = new byte[(int)(blocksPerChunk * disk.BlockSize)];
        ulong block = 0;
        while (block < disk.BlockCount) {
            ulong blocksToWrite = Math.Min(blocksPerChunk, disk.BlockCount - block);
            int bytesToWrite = (int)(blocksToWrite * disk.BlockSize);
            disk.WriteBlock(block, blocksToWrite, zeros.AsSpan(0, bytesToWrite));
            block += blocksToWrite;
        }

        disk.Flush();
        StorageManager.RescanPartitions(disk);
        return StorageManager.GetPartitions(disk).Count == 0;
    }

    public static bool TryFormatNewVolume(Partition partition, string filesystem = FatFilesystemName) {
        if (partition.BlockSize != 512 || !IsSupportedFilesystem(filesystem)) {
            return false;
        }

        if (string.Equals(filesystem, FatFilesystemName, StringComparison.OrdinalIgnoreCase)) {
            return TryFormatFatPartition(partition, null);
        }

        return VfsManager.TryFormat(filesystem, partition, null);
    }

    private static bool TryFormatFatPartition(Partition partition, FatFormatOptions? options) {
        if (partition.BlockSize != 512) {
            return false;
        }

        if (YVolumeManager.GetMountPointForPartition(partition) is not null) {
            return false;
        }

        FatFileSystemType fat = new(partition);
        bool formatted = fat.TryFormat(ReadOnlySpan<char>.Empty, options);
        if (formatted) {
            Fat32SpaceScanner.TrySeedFreshFat32FsInfo(partition);
        }
        return formatted;
    }

    public static bool IsMetadataGptPartition(Partition partition) {
        return MatchesGptPartitionType(partition, MetadataGptType);
    }

    public static bool IsEfiSystemPartition(Partition partition) {
        return MatchesGptPartitionType(partition, EfiSystemPartitionType);
    }

    public static bool IsBiosBootPartition(Partition partition) {
        return MatchesGptPartitionType(partition, BiosBootPartitionType);
    }

    private static bool MatchesGptPartitionType(Partition partition, Guid expectedType) {
        IBlockDevice host = partition.Host;
        if (host.BlockSize != 512 || !Gpt.IsGpt(host)) {
            return false;
        }

        try {
            List<GptPartitionEntry> entries = Gpt.Parse(host);
            for (int index = 0; index < entries.Count; index++) {
                GptPartitionEntry entry = entries[index];
                if (entry.StartSector == partition.StartSector
                    && entry.SectorCount == partition.BlockCount
                    && entry.PartitionType == expectedType) {
                    return true;
                }
            }
        } catch (Exception) {
            return false;
        }

        return false;
    }

    public static bool TryCreateWindows10BootableLayout(
        IBlockDevice disk,
        out Partition? espPartition,
        out Partition? biosBootPartition,
        out Partition? metadataPartition,
        out Partition? dataPartition,
        out string error
    ) {
        espPartition = null;
        biosBootPartition = null;
        metadataPartition = null;
        dataPartition = null;
        error = string.Empty;

        const ulong minDiskBytes = 256UL * 1024UL * 1024UL;
        if (disk.BlockSize != 512 || disk.BlockCount * disk.BlockSize < minDiskBytes) {
            error = "Disk must use 512-byte sectors and be at least 256 MiB for bootable Windows 10-style layout.";
            return false;
        }

        bool isLarge = disk.BlockCount * disk.BlockSize >= 1024UL * 1024UL * 1024UL;
        ulong espSectors = isLarge ? EspPartitionSectorsLarge : EspPartitionSectorsCompact;
        ulong biosSectors = BiosBootPartitionSectors;
        ulong metaSectors = isLarge ? MetadataPartitionSectors : MetadataPartitionSectorsCompact;

        // Clear primary MBR/GPT (0..33) and backup GPT area at the tail of the disk.
        byte[] zeroPrimary = new byte[(int)(ResetPrimaryTableSectors * 512)];
        disk.WriteBlock(0, ResetPrimaryTableSectors, zeroPrimary);
        if (disk.BlockCount > GptBackupTableSectors) {
            byte[] zeroBackup = new byte[(int)(GptBackupTableSectors * 512)];
            disk.WriteBlock(disk.BlockCount - GptBackupTableSectors, GptBackupTableSectors, zeroBackup);
        }

        Gpt.Create(disk);
        disk.Flush();

        ulong espStart = FirstPartitionSector;
        ulong biosStart = AlignUp(espStart + espSectors, AlignmentSectors);
        ulong metaStart = AlignUp(biosStart + biosSectors, AlignmentSectors);
        ulong dataStart = AlignUp(metaStart + metaSectors, AlignmentSectors);
        ulong lastUsableSector = disk.BlockCount - 34;

        if (dataStart >= lastUsableSector || lastUsableSector - dataStart < 65536) {
            error = "Disk is too small for ESP + BIOS Boot + Metadata + Data partitions.";
            return false;
        }

        ulong dataSectors = lastUsableSector - dataStart;

        if (!Gpt.AddPartition(disk, espStart, espSectors, EfiSystemPartitionType)) {
            error = "Failed to create EFI System Partition (ESP).";
            return false;
        }
        if (!Gpt.AddPartition(disk, biosStart, biosSectors, BiosBootPartitionType)) {
            error = "Failed to create BIOS Boot partition.";
            return false;
        }
        if (!Gpt.AddPartition(disk, metaStart, metaSectors, MetadataGptType)) {
            error = "Failed to create Yggdrasil metadata partition.";
            return false;
        }
        if (!Gpt.AddPartition(disk, dataStart, dataSectors, Gpt.BasicDataPartitionType)) {
            error = "Failed to create Yggdrasil Data (C:) partition.";
            return false;
        }

        disk.Flush();
        StorageManager.RescanPartitions(disk);

        espPartition = FindPartition(disk, espStart, espSectors);
        biosBootPartition = FindPartition(disk, biosStart, biosSectors);
        metadataPartition = FindPartition(disk, metaStart, metaSectors);
        dataPartition = FindPartition(disk, dataStart, dataSectors);

        if (espPartition is null || biosBootPartition is null || metadataPartition is null || dataPartition is null) {
            error = "Partition table was written, but rescan failed to locate all 4 partitions.";
            return false;
        }

        FatFormatOptions espOpts = new() {
            Type = FatType.Fat32,
            VolumeLabel = "SYSTEM"
        };
        if (!TryFormatFatPartition(espPartition, espOpts)) {
            error = "Created GPT layout, but formatting the EFI System Partition as FAT32 failed.";
            return false;
        }

        FatFormatOptions dataOpts = new() {
            Type = FatType.Fat32,
            VolumeLabel = "YGGDRASIL"
        };
        if (!TryFormatFatPartition(dataPartition, dataOpts)) {
            error = "Created GPT layout and ESP, but formatting the Data partition as FAT32 failed.";
            return false;
        }

        disk.Flush();
        return true;
    }

    public static bool TryInstallLimineBiosBootSector(
        IBlockDevice disk,
        Partition biosBootPartition,
        byte[] limineHddImage,
        out string error
    ) {
        error = string.Empty;
        if (disk.BlockSize != 512 || biosBootPartition.BlockSize != 512) {
            error = "BIOS bootloader install requires 512-byte sectors.";
            return false;
        }
        if (limineHddImage is null || limineHddImage.Length <= 512) {
            error = "Embedded Limine BIOS HDD image is missing or truncated.";
            return false;
        }

        int stage2Bytes = limineHddImage.Length - 512;
        int stage2Sectors = (stage2Bytes + 511) / 512;
        if ((ulong)stage2Sectors > biosBootPartition.BlockCount) {
            error = "BIOS Boot partition is too small for Limine stage 2.";
            return false;
        }

        try {
            byte[] existingLba0 = new byte[512];
            disk.ReadBlock(0, 1, existingLba0);

            ulong stage2ByteOffset = biosBootPartition.StartSector * 512UL;
            byte[] patchedLba0 = LimineBiosBootPatcher.PatchLba0(existingLba0, limineHddImage, stage2ByteOffset);

            byte[] stage2Padded = new byte[stage2Sectors * 512];
            Array.Copy(limineHddImage, 512, stage2Padded, 0, stage2Bytes);
            biosBootPartition.WriteBlock(0, (ulong)stage2Sectors, stage2Padded);

            disk.WriteBlock(0, 1, patchedLba0);
            disk.Flush();
            return true;
        } catch (Exception ex) {
            error = $"Failed writing Limine BIOS boot sector: {ex.Message}";
            return false;
        }
    }

    private static void EnsureNonZeroMbrSignature(IBlockDevice disk) {
        if (disk.BlockSize != 512 || disk.BlockCount == 0) {
            return;
        }

        try {
            byte[] mbr = new byte[512];
            disk.ReadBlock(0, 1, mbr);
            uint existing = (uint)(mbr[440] | (mbr[441] << 8) | (mbr[442] << 16) | (mbr[443] << 24));
            if (existing != 0) {
                return;
            }

            uint generated = (uint)((disk.BlockCount ^ (ulong)DateTime.UtcNow.Ticks ^ 0x59474744UL) & 0xFFFFFFFFUL);
            if (generated == 0) {
                generated = 0x59474744u;
            }

            mbr[440] = (byte)generated;
            mbr[441] = (byte)(generated >> 8);
            mbr[442] = (byte)(generated >> 16);
            mbr[443] = (byte)(generated >> 24);
            disk.WriteBlock(0, 1, mbr);
            disk.Flush();
        } catch (Exception) {
            // Best-effort MBR signature seeding; volume identity still combines partition bounds and VBR serial.
        }
    }

    private static Partition? FindPartition(IBlockDevice disk, ulong startSector, ulong sectorCount) {
        IReadOnlyList<Partition> partitions = StorageManager.GetPartitions(disk);
        for (int index = 0; index < partitions.Count; index++) {
            Partition partition = partitions[index];
            if (partition.StartSector == startSector && partition.BlockCount == sectorCount) {
                return partition;
            }
        }
        return null;
    }

    private static bool TryCreateMetadataPartitionAt(IBlockDevice disk, ulong startSector, out Partition? metadataPartition) {
        metadataPartition = null;
        if (startSector >= disk.BlockCount || disk.BlockCount - startSector < MetadataPartitionSectors
            || !PartitionManager.Create(disk, startSector, MetadataPartitionSectors, MetadataMbrType, MetadataGptType)) {
            return false;
        }

        StorageManager.RescanPartitions(disk);
        metadataPartition = FindPartition(disk, startSector, MetadataPartitionSectors);
        return metadataPartition is not null;
    }

    private static bool IsBlankDisk(IBlockDevice disk) {
        if (disk.BlockCount < 35) {
            return false;
        }

        byte[] sectors = new byte[34 * 512];
        disk.ReadBlock(0, 34, sectors);
        for (int index = 0; index < sectors.Length; index++) {
            if (sectors[index] != 0) {
                return false;
            }
        }

        byte[] lastSector = new byte[512];
        disk.ReadBlock(disk.BlockCount - 1, 1, lastSector);
        for (int index = 0; index < lastSector.Length; index++) {
            if (lastSector[index] != 0) {
                return false;
            }
        }
        return true;
    }

    private static bool HasGptBackupHeader(IBlockDevice disk) {
        if (disk.BlockSize != 512 || disk.BlockCount == 0) {
            return false;
        }

        byte[] sector = new byte[512];
        disk.ReadBlock(disk.BlockCount - 1, 1, sector);
        return sector[0] == (byte)'E' && sector[1] == (byte)'F' && sector[2] == (byte)'I'
            && sector[3] == (byte)' ' && sector[4] == (byte)'P' && sector[5] == (byte)'A'
            && sector[6] == (byte)'R' && sector[7] == (byte)'T';
    }

    private static ulong AlignUp(ulong value, ulong alignment) {
        ulong remainder = value % alignment;
        return remainder == 0 ? value : value + alignment - remainder;
    }
}