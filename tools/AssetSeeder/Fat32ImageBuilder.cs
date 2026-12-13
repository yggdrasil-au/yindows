using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Yggdrasil.AssetSeeder;

/// <summary>
/// Builds a single-partition MBR (0x0C FAT32 LBA) 64 MiB raw disk image entirely in managed C#.
/// </summary>
internal sealed class Fat32ImageBuilder {
    /* :: :: Constants :: START :: */

    public const int SectorSize = 512;
    public const uint TotalDiskSectors = 131072; // 64 MiB
    public const uint PartitionStartLba = 2048;
    public const uint PartitionSectorCount = TotalDiskSectors - PartitionStartLba; // 129,024 sectors
    public const byte SectorsPerCluster = 1; // 512-byte clusters -> 126,976 clusters (>= 65,525 required for FAT32)
    public const ushort ReservedSectorCount = 32;
    public const byte NumberOfFats = 2;
    public const uint FatSectorCount = 1008; // Covers 126,976 + 2 entries (507,912 bytes <= 516,096 bytes)
    public const uint RootCluster = 2;
    public const ushort FsInfoSector = 1;
    public const ushort BackupBootSector = 6;
    public const byte MbrFat32LbaType = 0x0C;

    private const byte AttrDirectory = 0x10;
    private const byte AttrArchive = 0x20;
    private const byte AttrLongName = 0x0F;
    private const uint FatEndOfChain = 0x0FFFFFFF;
    private const uint FatMediaEntry0 = 0x0FFFFFF8;
    private const int DirectoryEntrySize = 32;
    private const int EntriesPerCluster = SectorSize * SectorsPerCluster / DirectoryEntrySize;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly byte[] _image;
    private readonly uint[] _fat;
    private readonly uint _dataStartSectorInPartition;
    private readonly uint _totalClusters;
    private readonly ushort _dosDate;
    private readonly ushort _dosTime;
    private readonly DirectoryNode _rootDirectory;
    private uint _nextFreeCluster;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public Fat32ImageBuilder() {
        _image = new byte[(long)TotalDiskSectors * SectorSize];
        uint dataSectors = PartitionSectorCount - ReservedSectorCount - (NumberOfFats * FatSectorCount);
        _totalClusters = dataSectors / SectorsPerCluster;
        if (_totalClusters < 65525) {
            throw new InvalidOperationException($"FAT32 requires at least 65,525 clusters, got {_totalClusters}.");
        }

        _dataStartSectorInPartition = ReservedSectorCount + (NumberOfFats * FatSectorCount);
        _fat = new uint[_totalClusters + 2];
        _fat[0] = FatMediaEntry0;
        _fat[1] = FatEndOfChain;

        EncodeDosTimestamp(DateTime.UtcNow, out _dosDate, out _dosTime);

        _nextFreeCluster = RootCluster;
        uint rootCluster = AllocateClusterChain(1);
        if (rootCluster != RootCluster) {
            throw new InvalidOperationException($"Expected root cluster {RootCluster}, got {rootCluster}.");
        }

        _rootDirectory = new DirectoryNode(rootCluster, parentCluster: 0, isRoot: true);
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Public Methods :: START :: */

    public void AddFile(string relativePath, byte[] data) {
        if (string.IsNullOrWhiteSpace(relativePath)) {
            throw new ArgumentException("Relative path cannot be empty.", nameof(relativePath));
        }

        ArgumentNullException.ThrowIfNull(data);

        string[] parts = relativePath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) {
            throw new ArgumentException($"Invalid relative path '{relativePath}'.", nameof(relativePath));
        }

        DirectoryNode current = _rootDirectory;
        for (int index = 0; index < parts.Length - 1; index++) {
            current = GetOrCreateSubdirectory(current, parts[index]);
        }

        string fileName = parts[^1];
        foreach (DirectoryEntrySpec existing in current.Entries) {
            if (string.Equals(existing.LongName, fileName, StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException($"Duplicate entry '{relativePath}' in FAT32 image.");
            }
        }

        uint firstCluster = 0;
        if (data.Length > 0) {
            uint clusterBytes = (uint)(SectorSize * SectorsPerCluster);
            uint clustersNeeded = (uint)((data.LongLength + clusterBytes - 1) / clusterBytes);
            firstCluster = AllocateClusterChain(clustersNeeded);
            WriteDataToClusterChain(firstCluster, data);
        }

        byte[] shortName = GenerateUniqueShortName(current.UsedShortNames, fileName);
        current.Entries.Add(new DirectoryEntrySpec(fileName, shortName, AttrArchive, firstCluster, (uint)data.Length));
    }

    public void WriteToFile(string outputPath) {
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }

        WriteDirectoryTree(_rootDirectory);
        WriteMbr();
        WriteBootSectors();
        WriteFsInfoSectors();
        WriteFatTables();

        using FileStream stream = new(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(_image, 0, _image.Length);
        stream.Flush();
    }

    /* :: :: Public Methods :: END :: */
    // //
    /* :: :: Directory & Cluster Helpers :: START :: */

    private DirectoryNode GetOrCreateSubdirectory(DirectoryNode parent, string name) {
        if (parent.Subdirectories.TryGetValue(name, out DirectoryNode? existing)) {
            return existing;
        }

        uint cluster = AllocateClusterChain(1);
        byte[] shortName = GenerateUniqueShortName(parent.UsedShortNames, name);
        parent.Entries.Add(new DirectoryEntrySpec(name, shortName, AttrDirectory, cluster, 0));

        uint dotDotCluster = parent.IsRoot ? 0 : parent.FirstCluster;
        DirectoryNode child = new(cluster, dotDotCluster, isRoot: false);
        parent.Subdirectories[name] = child;
        return child;
    }

    private uint AllocateClusterChain(uint clusterCount) {
        if (clusterCount == 0) {
            return 0;
        }

        uint maxClusterIndex = _totalClusters + 1;
        if (_nextFreeCluster + clusterCount - 1 > maxClusterIndex) {
            throw new InvalidOperationException("Not enough space left in the 64 MiB FAT32 image.");
        }

        uint firstCluster = _nextFreeCluster;
        for (uint offset = 0; offset < clusterCount; offset++) {
            uint cluster = firstCluster + offset;
            _fat[cluster] = offset + 1 < clusterCount ? cluster + 1 : FatEndOfChain;
        }

        _nextFreeCluster += clusterCount;
        return firstCluster;
    }

    private void WriteDataToClusterChain(uint firstCluster, byte[] data) {
        int clusterBytes = SectorSize * SectorsPerCluster;
        int offset = 0;
        uint cluster = firstCluster;

        while (offset < data.Length) {
            int remaining = data.Length - offset;
            int count = Math.Min(clusterBytes, remaining);
            int imageOffset = GetClusterImageOffset(cluster);
            Buffer.BlockCopy(data, offset, _image, imageOffset, count);
            offset += count;

            if (offset < data.Length) {
                uint next = _fat[cluster];
                if (next < 2 || next >= FatMediaEntry0) {
                    throw new InvalidOperationException($"Broken cluster chain at cluster {cluster}.");
                }
                cluster = next;
            }
        }
    }

    private void WriteDirectoryTree(DirectoryNode directory) {
        List<byte[]> rawEntries = new();

        if (!directory.IsRoot) {
            rawEntries.Add(BuildShortDirectoryEntry(
                FormatFixedShortName(".", string.Empty),
                AttrDirectory,
                directory.FirstCluster,
                0
            ));
            rawEntries.Add(BuildShortDirectoryEntry(
                FormatFixedShortName("..", string.Empty),
                AttrDirectory,
                directory.ParentCluster,
                0
            ));
        }

        foreach (DirectoryEntrySpec entry in directory.Entries) {
            byte checksum = ComputeShortNameChecksum(entry.ShortName);
            List<byte[]> lfnEntries = BuildLfnEntries(entry.LongName, checksum);
            for (int index = 0; index < lfnEntries.Count; index++) {
                rawEntries.Add(lfnEntries[index]);
            }

            rawEntries.Add(BuildShortDirectoryEntry(entry.ShortName, entry.Attributes, entry.FirstCluster, entry.FileSize));
        }

        int totalSlots = rawEntries.Count;
        int clustersNeeded = Math.Max(1, (totalSlots + EntriesPerCluster - 1) / EntriesPerCluster);
        List<uint> clusters = new(clustersNeeded) { directory.FirstCluster };
        if (clustersNeeded > 1) {
            uint extraHead = AllocateClusterChain((uint)(clustersNeeded - 1));
            _fat[directory.FirstCluster] = extraHead;
            uint cursor = extraHead;
            for (int index = 1; index < clustersNeeded; index++) {
                clusters.Add(cursor);
                cursor = _fat[cursor];
            }
        }

        for (int slotIndex = 0; slotIndex < totalSlots; slotIndex++) {
            int clusterIndex = slotIndex / EntriesPerCluster;
            int slotInCluster = slotIndex % EntriesPerCluster;
            int imageOffset = GetClusterImageOffset(clusters[clusterIndex]) + (slotInCluster * DirectoryEntrySize);
            Buffer.BlockCopy(rawEntries[slotIndex], 0, _image, imageOffset, DirectoryEntrySize);
        }

        foreach (DirectoryNode child in directory.Subdirectories.Values) {
            WriteDirectoryTree(child);
        }
    }

    private int GetClusterImageOffset(uint cluster) {
        ulong partitionSector = _dataStartSectorInPartition + ((ulong)(cluster - 2) * SectorsPerCluster);
        ulong diskLba = PartitionStartLba + partitionSector;
        return checked((int)(diskLba * SectorSize));
    }

    /* :: :: Directory & Cluster Helpers :: END :: */
    // //
    /* :: :: On-Disk Structure Writers :: START :: */

    private void WriteMbr() {
        Span<byte> mbr = _image.AsSpan(0, SectorSize);
        mbr.Clear();

        // Partition Entry 0 at offset 446: FAT32 LBA (0x0C) starting at LBA 2048.
        Span<byte> entry0 = mbr.Slice(446, 16);
        entry0[0] = 0x00; // Non-bootable
        entry0[1] = 0x20; // Start head (32)
        entry0[2] = 0x21; // Start sector (33)
        entry0[3] = 0x00; // Start cylinder (0)
        entry0[4] = MbrFat32LbaType;
        entry0[5] = 0xFE; // End CHS sentinel for LBA
        entry0[6] = 0xFF;
        entry0[7] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(entry0.Slice(8, 4), PartitionStartLba);
        BinaryPrimitives.WriteUInt32LittleEndian(entry0.Slice(12, 4), PartitionSectorCount);

        mbr[510] = 0x55;
        mbr[511] = 0xAA;
    }

    private void WriteBootSectors() {
        byte[] bpb = new byte[SectorSize];
        bpb[0] = 0xEB;
        bpb[1] = 0x58;
        bpb[2] = 0x90;
        Encoding.ASCII.GetBytes("MSWIN4.1").CopyTo(bpb, 3);

        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(11, 2), SectorSize);
        bpb[13] = SectorsPerCluster;
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(14, 2), ReservedSectorCount);
        bpb[16] = NumberOfFats;
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(17, 2), 0); // RootEntCnt = 0 for FAT32
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(19, 2), 0); // TotSec16 = 0 for FAT32
        bpb[21] = 0xF8; // Fixed / partitioned media descriptor
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(22, 2), 0); // FATSz16 = 0 for FAT32
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(24, 2), 63); // Sectors per track
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(26, 2), 255); // Number of heads
        BinaryPrimitives.WriteUInt32LittleEndian(bpb.AsSpan(28, 4), PartitionStartLba); // Hidden sectors
        BinaryPrimitives.WriteUInt32LittleEndian(bpb.AsSpan(32, 4), PartitionSectorCount); // TotSec32

        BinaryPrimitives.WriteUInt32LittleEndian(bpb.AsSpan(36, 4), FatSectorCount); // FATSz32
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(40, 2), 0); // ExtFlags
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(42, 2), 0); // FSVer
        BinaryPrimitives.WriteUInt32LittleEndian(bpb.AsSpan(44, 4), RootCluster); // RootClus
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(48, 2), FsInfoSector); // FSInfo
        BinaryPrimitives.WriteUInt16LittleEndian(bpb.AsSpan(50, 2), BackupBootSector); // BkBootSec

        bpb[64] = 0x80; // BS_DrvNum
        bpb[65] = 0x00;
        bpb[66] = 0x29; // BS_BootSig
        BinaryPrimitives.WriteUInt32LittleEndian(bpb.AsSpan(67, 4), 0x59474753u); // "YGGS"
        Encoding.ASCII.GetBytes("YGGSEED    ").CopyTo(bpb, 71);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(bpb, 82);

        bpb[510] = 0x55;
        bpb[511] = 0xAA;

        int primaryOffset = (int)(PartitionStartLba * SectorSize);
        int backupOffset = (int)((PartitionStartLba + BackupBootSector) * SectorSize);
        Buffer.BlockCopy(bpb, 0, _image, primaryOffset, SectorSize);
        Buffer.BlockCopy(bpb, 0, _image, backupOffset, SectorSize);
    }

    private void WriteFsInfoSectors() {
        byte[] fsInfo = new byte[SectorSize];
        uint allocatedDataClusters = _nextFreeCluster - RootCluster;
        uint freeClusters = _totalClusters > allocatedDataClusters ? _totalClusters - allocatedDataClusters : 0;

        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(0, 4), 0x41615252u); // FSI_LeadSig
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(484, 4), 0x61417272u); // FSI_StrucSig
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(488, 4), freeClusters);
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(492, 4), _nextFreeCluster);
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(508, 4), 0xAA550000u); // FSI_TrailSig

        int primaryOffset = (int)((PartitionStartLba + FsInfoSector) * SectorSize);
        int backupOffset = (int)((PartitionStartLba + BackupBootSector + FsInfoSector) * SectorSize);
        Buffer.BlockCopy(fsInfo, 0, _image, primaryOffset, SectorSize);
        Buffer.BlockCopy(fsInfo, 0, _image, backupOffset, SectorSize);
    }

    private void WriteFatTables() {
        int fatBytes = (int)(FatSectorCount * SectorSize);
        byte[] fatBuffer = new byte[fatBytes];
        for (int index = 0; index < _fat.Length; index++) {
            BinaryPrimitives.WriteUInt32LittleEndian(fatBuffer.AsSpan(index * 4, 4), _fat[index]);
        }

        for (int fatIndex = 0; fatIndex < NumberOfFats; fatIndex++) {
            uint startSector = PartitionStartLba + ReservedSectorCount + ((uint)fatIndex * FatSectorCount);
            int offset = (int)(startSector * SectorSize);
            Buffer.BlockCopy(fatBuffer, 0, _image, offset, fatBytes);
        }
    }

    /* :: :: On-Disk Structure Writers :: END :: */
    // //
    /* :: :: Short 8.3 & LFN Encoding :: START :: */

    private byte[] BuildShortDirectoryEntry(byte[] shortName11, byte attributes, uint firstCluster, uint fileSize) {
        byte[] entry = new byte[DirectoryEntrySize];
        Buffer.BlockCopy(shortName11, 0, entry, 0, 11);
        entry[11] = attributes;
        entry[12] = 0x00; // NTRes
        entry[13] = 0x00; // CrtTimeTenth
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(14, 2), _dosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(16, 2), _dosDate);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(18, 2), _dosDate);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(20, 2), (ushort)(firstCluster >> 16));
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(22, 2), _dosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(24, 2), _dosDate);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(26, 2), (ushort)(firstCluster & 0xFFFF));
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(28, 4), fileSize);
        return entry;
    }

    private static List<byte[]> BuildLfnEntries(string longName, byte checksum) {
        int totalEntries = (longName.Length + 12) / 13;
        List<byte[]> result = new(totalEntries);

        for (int order = totalEntries; order >= 1; order--) {
            byte[] entry = new byte[DirectoryEntrySize];
            byte ordinal = (byte)order;
            if (order == totalEntries) {
                ordinal |= 0x40; // Last logical LFN entry flag
            }

            entry[0] = ordinal;
            entry[11] = AttrLongName;
            entry[12] = 0x00;
            entry[13] = checksum;
            entry[26] = 0x00;
            entry[27] = 0x00;

            int charBase = (order - 1) * 13;
            for (int slot = 0; slot < 13; slot++) {
                ushort codeUnit;
                int nameIndex = charBase + slot;
                if (nameIndex < longName.Length) {
                    codeUnit = longName[nameIndex];
                } else if (nameIndex == longName.Length) {
                    codeUnit = 0x0000;
                } else {
                    codeUnit = 0xFFFF;
                }

                int byteOffset = slot switch {
                    < 5 => 1 + (slot * 2),
                    < 11 => 14 + ((slot - 5) * 2),
                    _ => 28 + ((slot - 11) * 2)
                };
                BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(byteOffset, 2), codeUnit);
            }

            result.Add(entry);
        }

        return result;
    }

    private static byte ComputeShortNameChecksum(byte[] shortName11) {
        byte sum = 0;
        for (int index = 0; index < 11; index++) {
            sum = (byte)(((sum & 1) != 0 ? 0x80 : 0) + (sum >> 1) + shortName11[index]);
        }

        return sum;
    }

    private static byte[] GenerateUniqueShortName(HashSet<string> usedShortNames, string longName) {
        string trimmed = longName.Trim();
        int lastDot = trimmed.LastIndexOf('.');
        string rawBase = lastDot > 0 ? trimmed[..lastDot] : trimmed;
        string rawExt = lastDot > 0 && lastDot < trimmed.Length - 1 ? trimmed[(lastDot + 1)..] : string.Empty;

        string cleanBase = SanitizeShortToken(rawBase);
        if (cleanBase.Length == 0) {
            cleanBase = "FILE";
        }

        string cleanExt = SanitizeShortToken(rawExt);
        if (cleanExt.Length > 3) {
            cleanExt = cleanExt[..3];
        }

        bool needsNumericTail = !string.Equals(cleanBase, rawBase, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(cleanExt, rawExt, StringComparison.OrdinalIgnoreCase)
            || cleanBase.Length > 8
            || rawBase.StartsWith('.');

        if (!needsNumericTail) {
            byte[] direct = FormatFixedShortName(cleanBase, cleanExt);
            string key = Encoding.ASCII.GetString(direct);
            if (usedShortNames.Add(key)) {
                return direct;
            }
        }

        for (int suffixIndex = 1; suffixIndex <= 999999; suffixIndex++) {
            string suffix = $"~{suffixIndex}";
            int maxBaseLength = Math.Max(1, 8 - suffix.Length);
            string prefix = cleanBase.Length > maxBaseLength ? cleanBase[..maxBaseLength] : cleanBase;
            byte[] candidate = FormatFixedShortName(prefix + suffix, cleanExt);
            string key = Encoding.ASCII.GetString(candidate);
            if (usedShortNames.Add(key)) {
                return candidate;
            }
        }

        throw new InvalidOperationException($"Unable to allocate unique 8.3 short name for '{longName}'.");
    }

    private static string SanitizeShortToken(string token) {
        StringBuilder builder = new(token.Length);
        for (int index = 0; index < token.Length; index++) {
            char ch = char.ToUpperInvariant(token[index]);
            if (ch == ' ' || ch == '.') {
                continue;
            }

            if (IsValidShortChar(ch)) {
                builder.Append(ch);
            } else {
                builder.Append('_');
            }
        }

        return builder.ToString();
    }

    private static bool IsValidShortChar(char ch) {
        if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')) {
            return true;
        }

        return ch is '$' or '%' or '\'' or '-' or '_' or '@' or '~' or '`' or '!' or '(' or ')' or '{' or '}' or '^' or '#' or '&';
    }

    private static byte[] FormatFixedShortName(string namePart, string extPart) {
        byte[] result = new byte[11];
        for (int index = 0; index < result.Length; index++) {
            result[index] = (byte)' ';
        }

        int nameLimit = Math.Min(8, namePart.Length);
        for (int index = 0; index < nameLimit; index++) {
            result[index] = (byte)namePart[index];
        }

        int extLimit = Math.Min(3, extPart.Length);
        for (int index = 0; index < extLimit; index++) {
            result[8 + index] = (byte)extPart[index];
        }

        return result;
    }

    private static void EncodeDosTimestamp(DateTime utcTime, out ushort dosDate, out ushort dosTime) {
        int year = Math.Clamp(utcTime.Year, 1980, 2107);
        dosDate = (ushort)(((year - 1980) << 9) | (utcTime.Month << 5) | utcTime.Day);
        dosTime = (ushort)((utcTime.Hour << 11) | (utcTime.Minute << 5) | (utcTime.Second / 2));
    }

    /* :: :: Short 8.3 & LFN Encoding :: END :: */
    // //
    /* :: :: Nested Types :: START :: */

    private sealed class DirectoryNode {
        public uint FirstCluster { get; }
        public uint ParentCluster { get; }
        public bool IsRoot { get; }
        public List<DirectoryEntrySpec> Entries { get; } = new();
        public Dictionary<string, DirectoryNode> Subdirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UsedShortNames { get; } = new(StringComparer.Ordinal);

        public DirectoryNode(uint firstCluster, uint parentCluster, bool isRoot) {
            FirstCluster = firstCluster;
            ParentCluster = parentCluster;
            IsRoot = isRoot;
        }
    }

    private readonly struct DirectoryEntrySpec {
        public string LongName { get; }
        public byte[] ShortName { get; }
        public byte Attributes { get; }
        public uint FirstCluster { get; }
        public uint FileSize { get; }

        public DirectoryEntrySpec(string longName, byte[] shortName, byte attributes, uint firstCluster, uint fileSize) {
            LongName = longName;
            ShortName = shortName;
            Attributes = attributes;
            FirstCluster = firstCluster;
            FileSize = fileSize;
        }
    }

    /* :: :: Nested Types :: END :: */
}
