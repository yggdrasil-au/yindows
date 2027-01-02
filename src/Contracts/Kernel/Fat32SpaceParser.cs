#nullable enable
using System;

namespace yggdrasilKernel.Contracts.Kernel;

public readonly record struct Fat32BpbInfo(
    ushort BytesPerSector,
    byte SectorsPerCluster,
    ushort ReservedSectors,
    byte NumFats,
    uint TotalSectors,
    uint FatSizeSectors,
    ushort FsInfoSector,
    ulong TotalClusters,
    ulong ClusterSizeBytes,
    ulong TotalDataBytes
);

public static class Fat32SpaceParser {
    private const ushort BootSignature = 0xAA55;
    private const uint FsInfoLeadSignature = 0x41615252u;
    private const uint FsInfoStructSignature = 0x61417272u;
    private const uint FsInfoTrailSignature = 0xAA550000u;
    private const uint UnknownFreeClusters = 0xFFFFFFFFu;

    public static bool TryParseBootSector(ReadOnlySpan<byte> sector0, out Fat32BpbInfo info) {
        info = default;
        if (sector0.Length < 512) {
            return false;
        }

        if (ReadUInt16LE(sector0, 510) != BootSignature) {
            return false;
        }

        ushort bytesPerSector = ReadUInt16LE(sector0, 11);
        byte sectorsPerCluster = sector0[13];
        ushort reservedSectors = ReadUInt16LE(sector0, 14);
        byte numFats = sector0[16];
        ushort rootEntryCount = ReadUInt16LE(sector0, 17);
        ushort totalSectors16 = ReadUInt16LE(sector0, 19);
        ushort fatSize16 = ReadUInt16LE(sector0, 22);
        uint totalSectors32 = ReadUInt32LE(sector0, 32);
        uint fatSize32 = ReadUInt32LE(sector0, 36);
        ushort fsInfoSector = ReadUInt16LE(sector0, 48);

        if (bytesPerSector != 512
            || sectorsPerCluster == 0
            || (sectorsPerCluster & (sectorsPerCluster - 1)) != 0
            || rootEntryCount != 0
            || totalSectors16 != 0
            || fatSize16 != 0
            || numFats == 0
            || fatSize32 == 0
            || fsInfoSector == 0
            || fsInfoSector >= reservedSectors) {
            return false;
        }

        ulong dataStartSector = (ulong)reservedSectors + (ulong)numFats * fatSize32;
        if (totalSectors32 <= dataStartSector) {
            return false;
        }

        ulong dataSectors = totalSectors32 - dataStartSector;
        ulong totalClusters = dataSectors / sectorsPerCluster;
        if (totalClusters == 0) {
            return false;
        }

        ulong clusterSizeBytes = (ulong)bytesPerSector * sectorsPerCluster;
        ulong totalDataBytes = totalClusters * clusterSizeBytes;

        info = new Fat32BpbInfo(
            bytesPerSector,
            sectorsPerCluster,
            reservedSectors,
            numFats,
            totalSectors32,
            fatSize32,
            fsInfoSector,
            totalClusters,
            clusterSizeBytes,
            totalDataBytes
        );
        return true;
    }

    public static bool TryParseFsInfo(
        ReadOnlySpan<byte> fsInfoSector,
        Fat32BpbInfo bpb,
        out ulong totalBytes,
        out ulong freeBytes
    ) {
        totalBytes = 0;
        freeBytes = 0;
        if (fsInfoSector.Length < 512 || bpb.ClusterSizeBytes == 0 || bpb.TotalClusters == 0) {
            return false;
        }

        uint leadSig = ReadUInt32LE(fsInfoSector, 0);
        uint structSig = ReadUInt32LE(fsInfoSector, 484);
        uint freeClusters = ReadUInt32LE(fsInfoSector, 488);
        uint trailSig = ReadUInt32LE(fsInfoSector, 508);

        if (leadSig != FsInfoLeadSignature
            || structSig != FsInfoStructSignature
            || trailSig != FsInfoTrailSignature
            || freeClusters == UnknownFreeClusters
            || freeClusters > bpb.TotalClusters) {
            return false;
        }

        totalBytes = bpb.TotalDataBytes;
        freeBytes = (ulong)freeClusters * bpb.ClusterSizeBytes;
        return true;
    }

    public static ulong CountFreeClustersInFatChunk(
        ReadOnlySpan<byte> fatChunkBytes,
        ulong firstClusterInChunk,
        ulong totalDataClusters,
        ref uint firstFreeClusterHint
    ) {
        if (totalDataClusters == 0 || fatChunkBytes.Length < 4) {
            return 0;
        }

        ulong maxClusterExclusive = totalDataClusters + 2UL;
        int entryCount = fatChunkBytes.Length / 4;
        ulong freeCount = 0;

        for (int index = 0; index < entryCount; index++) {
            ulong cluster = firstClusterInChunk + (ulong)index;
            if (cluster < 2UL) {
                continue;
            }
            if (cluster >= maxClusterExclusive) {
                break;
            }

            uint entry = ReadUInt32LE(fatChunkBytes, index * 4) & 0x0FFFFFFFu;
            if (entry == 0u) {
                freeCount++;
                if (firstFreeClusterHint < 2u || firstFreeClusterHint == UnknownFreeClusters) {
                    firstFreeClusterHint = (uint)cluster;
                }
            }
        }

        return freeCount;
    }

    public static bool TryUpdateFsInfoSector(
        Span<byte> fsInfoSector,
        Fat32BpbInfo bpb,
        ulong freeClusters,
        uint nextFreeHint
    ) {
        if (fsInfoSector.Length < 512 || bpb.TotalClusters == 0 || freeClusters > bpb.TotalClusters) {
            return false;
        }

        uint leadSig = ReadUInt32LE(fsInfoSector, 0);
        uint structSig = ReadUInt32LE(fsInfoSector, 484);
        uint trailSig = ReadUInt32LE(fsInfoSector, 508);
        if (leadSig != FsInfoLeadSignature
            || structSig != FsInfoStructSignature
            || trailSig != FsInfoTrailSignature) {
            return false;
        }

        WriteUInt32LE(fsInfoSector, 488, (uint)freeClusters);
        uint sanitizedHint = (nextFreeHint >= 2u && nextFreeHint < bpb.TotalClusters + 2UL)
            ? nextFreeHint
            : UnknownFreeClusters;
        WriteUInt32LE(fsInfoSector, 492, sanitizedHint);
        return true;
    }

    private static ushort ReadUInt16LE(ReadOnlySpan<byte> data, int offset) {
        return (ushort)(data[offset] | (data[offset + 1] << 8));
    }

    private static uint ReadUInt32LE(ReadOnlySpan<byte> data, int offset) {
        return (uint)(data[offset]
            | (data[offset + 1] << 8)
            | (data[offset + 2] << 16)
            | (data[offset + 3] << 24));
    }

    private static void WriteUInt32LE(Span<byte> data, int offset, uint value) {
        data[offset] = (byte)(value & 0xFFu);
        data[offset + 1] = (byte)((value >> 8) & 0xFFu);
        data[offset + 2] = (byte)((value >> 16) & 0xFFu);
        data[offset + 3] = (byte)((value >> 24) & 0xFFu);
    }
}
