#nullable enable
using System;
using System.Globalization;

namespace yggdrasilKernel.Contracts.Kernel;

/// <summary>
/// Computes hardware-independent volume identities from on-disk partition tables and boot sectors,
/// and formats/parses per-volume self-identification tags stored inside /.metaDisk.
/// </summary>
public static class VolumeIdentity {
    public const string SelfTagPrefix = "SELF";
    public const int MaxMbrHeaderSliceLength = 70;
    public const int GptGuidLength = 16;

    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    /// <summary>
    /// Computes a stable 64-bit identity key for a partition using only on-disk metadata
    /// (GPT Disk GUID or MBR signature+table, partition start/count, and FAT Volume ID/Label),
    /// independent of controller type, port number, or container geometry (RAW/IMG vs VHD).
    /// </summary>
    public static ulong ComputeStableKey(
        ReadOnlySpan<byte> diskHeaderBytes,
        ulong partitionStartSector,
        ulong partitionSectorCount,
        ReadOnlySpan<byte> vbrSector
    ) {
        ulong hash = OffsetBasis;

        hash = HashInt32(hash, diskHeaderBytes.Length);
        for (int i = 0; i < diskHeaderBytes.Length; i++) {
            hash = (hash ^ diskHeaderBytes[i]) * Prime;
        }

        hash = HashUInt64(hash, partitionStartSector);
        hash = HashUInt64(hash, partitionSectorCount);

        // Include FAT Volume Serial Number and Volume Label when present in VBR.
        if (vbrSector.Length >= 90) {
            byte sig32 = vbrSector[66];
            byte sig16 = vbrSector[38];
            if (sig32 == 0x28 || sig32 == 0x29) {
                for (int i = 67; i < 82; i++) {
                    hash = (hash ^ vbrSector[i]) * Prime;
                }
            } else if (sig16 == 0x28 || sig16 == 0x29) {
                for (int i = 39; i < 54; i++) {
                    hash = (hash ^ vbrSector[i]) * Prime;
                }
            }
        }

        return hash == 0 ? 1UL : hash;
    }

    /// <summary>
    /// Extracts the hardware-independent disk header bytes from LBA 0 (MBR) or LBA 1 (GPT).
    /// </summary>
    public static void ExtractDiskHeaderSlice(
        ReadOnlySpan<byte> lba0,
        ReadOnlySpan<byte> lba1,
        bool isGpt,
        Span<byte> dest,
        out int written
    ) {
        if (isGpt && lba1.Length >= 72 && dest.Length >= GptGuidLength) {
            lba1.Slice(56, GptGuidLength).CopyTo(dest);
            written = GptGuidLength;
            return;
        }

        if (lba0.Length >= 510 && dest.Length >= MaxMbrHeaderSliceLength) {
            lba0.Slice(440, MaxMbrHeaderSliceLength).CopyTo(dest);
            written = MaxMbrHeaderSliceLength;
            return;
        }

        written = 0;
    }

    public static string FormatSelfTag(string driveLetter, ulong volumeKey) {
        string normalized = string.IsNullOrWhiteSpace(driveLetter)
            ? string.Empty
            : driveLetter.Trim().ToUpperInvariant();
        return $"{SelfTagPrefix}|{normalized}|{volumeKey.ToString("X16", CultureInfo.InvariantCulture)}";
    }

    public static bool TryParseSelfTag(string? line, out string driveLetter, out ulong volumeKey) {
        driveLetter = string.Empty;
        volumeKey = 0;
        if (string.IsNullOrWhiteSpace(line)) {
            return false;
        }

        string[] parts = line.Trim().Split('|');
        if (parts.Length != 3 || !string.Equals(parts[0], SelfTagPrefix, StringComparison.OrdinalIgnoreCase)) {
            return false;
        }

        string rawLetter = parts[1].Trim().ToUpperInvariant();
        if (rawLetter.Length < 1 || rawLetter.Length > 2) {
            return false;
        }

        for (int i = 0; i < rawLetter.Length; i++) {
            if (rawLetter[i] < 'A' || rawLetter[i] > 'Z') {
                return false;
            }
        }

        if (!ulong.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out volumeKey)) {
            return false;
        }

        driveLetter = rawLetter;
        return true;
    }

    private static ulong HashInt32(ulong hash, int value) {
        unchecked {
            return HashUInt64(hash, (uint)value);
        }
    }

    private static ulong HashUInt64(ulong hash, ulong value) {
        for (int b = 0; b < 8; b++) {
            hash = (hash ^ (byte)(value >> (b * 8))) * Prime;
        }
        return hash;
    }
}
