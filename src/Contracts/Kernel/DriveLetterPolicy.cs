#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.Contracts.Kernel;

public readonly record struct PersistedDriveMapping(
    ulong VolumeKey,
    ulong StartSector,
    ulong SectorCount,
    string Letter,
    bool IsOnline,
    bool IsBootedOs
);

public readonly record struct VolumeAssignmentInput(
    ulong VolumeKey,
    ulong LegacyKey,
    ulong StartSector,
    ulong SectorCount,
    string? SelfLetter,
    bool IsReadOnly,
    bool IsOptical,
    bool IsBootedOs
);

public sealed record VolumeAssignmentResult(
    string[] AssignedLetters,
    List<PersistedDriveMapping> UpdatedCentralRecords,
    bool[] PreserveOriginalSelfTag
);

/// <summary>
/// Pure-C# drive-letter assignment policy enforcing:
/// 1) The active booted OS volume is always assigned C.
/// 2) Secondary volumes claiming SELF|C receive a persistent backup letter stored centrally on C:\.metaDisk
///    without overwriting their own SELF|C tag.
/// 3) Offline persisted entries remain reserved until explicitly removed or pruned.
/// 4) Optical/read-only volumes receive transient letters without polluting persisted records.
/// </summary>
public static class DriveLetterPolicy {
    public const int MaxDriveNameLength = 2;

    public static VolumeAssignmentResult Resolve(
        IReadOnlyList<VolumeAssignmentInput> volumes,
        IReadOnlyList<PersistedDriveMapping> centralRecords
    ) {
        int count = volumes.Count;
        string[] assigned = new string[count];
        bool[] matched = new bool[count];
        bool[] preserveSelfTag = new bool[count];

        for (int i = 0; i < count; i++) {
            assigned[i] = string.Empty;
        }

        List<PersistedDriveMapping> records = new(centralRecords.Count + count);
        for (int r = 0; r < centralRecords.Count; r++) {
            PersistedDriveMapping rec = centralRecords[r];
            if (rec.SectorCount == 0 || string.IsNullOrWhiteSpace(rec.Letter)) {
                continue;
            }
            records.Add(rec with { Letter = rec.Letter.Trim().ToUpperInvariant(), IsOnline = false, IsBootedOs = false });
        }

        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);

        // Pass 1: Booted OS volume unconditionally receives C.
        int bootedIndex = -1;
        for (int i = 0; i < count; i++) {
            if (volumes[i].IsBootedOs && !volumes[i].IsOptical) {
                bootedIndex = i;
                break;
            }
        }

        if (bootedIndex >= 0) {
            assigned[bootedIndex] = "C";
            matched[bootedIndex] = true;
            used.Add("C");
        }

        // Pass 2: Match secondary volumes claiming SELF|C against persisted backup letters first,
        // or match non-colliding exact VolumeKey records.
        for (int i = 0; i < count; i++) {
            if (matched[i] || volumes[i].IsOptical) {
                continue;
            }

            VolumeAssignmentInput vol = volumes[i];
            int exactIdx = FindRecordIndex(records, vol.VolumeKey, vol.StartSector, vol.SectorCount);
            if (exactIdx >= 0) {
                string recLetter = records[exactIdx].Letter;
                if (!used.Contains(recLetter)) {
                    assigned[i] = recLetter;
                    matched[i] = true;
                    used.Add(recLetter);
                    if (IsClaimingC(vol.SelfLetter) && !string.Equals(recLetter, "C", StringComparison.OrdinalIgnoreCase)) {
                        preserveSelfTag[i] = true;
                    }
                    continue;
                }
            }

            if (!string.IsNullOrWhiteSpace(vol.SelfLetter)) {
                string normalizedSelf = vol.SelfLetter.Trim().ToUpperInvariant();
                if (!used.Contains(normalizedSelf)) {
                    assigned[i] = normalizedSelf;
                    matched[i] = true;
                    used.Add(normalizedSelf);
                } else if (string.Equals(normalizedSelf, "C", StringComparison.OrdinalIgnoreCase)) {
                    // C is taken by the active booted OS volume; keep this volume's original SELF|C tag intact.
                    preserveSelfTag[i] = true;
                }
            }
        }

        // Pass 3: Unique legacy-key or geometry migration for unmatched writable volumes.
        for (int i = 0; i < count; i++) {
            if (matched[i] || volumes[i].IsOptical || volumes[i].IsReadOnly) {
                continue;
            }

            VolumeAssignmentInput vol = volumes[i];
            int legIdx = FindRecordIndex(records, vol.LegacyKey, vol.StartSector, vol.SectorCount);
            if (legIdx >= 0 && !used.Contains(records[legIdx].Letter)) {
                assigned[i] = records[legIdx].Letter;
                matched[i] = true;
                used.Add(assigned[i]);
                continue;
            }

            if (CountGeometryMatches(volumes, vol.StartSector, vol.SectorCount) == 1) {
                for (int r = 0; r < records.Count; r++) {
                    PersistedDriveMapping rec = records[r];
                    if (rec.StartSector == vol.StartSector && rec.SectorCount == vol.SectorCount && !used.Contains(rec.Letter)) {
                        assigned[i] = rec.Letter;
                        matched[i] = true;
                        used.Add(assigned[i]);
                        if (IsClaimingC(vol.SelfLetter) && !string.Equals(assigned[i], "C", StringComparison.OrdinalIgnoreCase)) {
                            preserveSelfTag[i] = true;
                        }
                        break;
                    }
                }
            }
        }

        // Reserve letters held by known offline persisted entries before allocating fresh backup letters.
        for (int r = 0; r < records.Count; r++) {
            PersistedDriveMapping rec = records[r];
            bool isOnlineNow = false;
            for (int i = 0; i < count; i++) {
                if (!volumes[i].IsOptical
                    && (rec.VolumeKey == volumes[i].VolumeKey || rec.VolumeKey == volumes[i].LegacyKey)
                    && rec.StartSector == volumes[i].StartSector
                    && rec.SectorCount == volumes[i].SectorCount) {
                    isOnlineNow = true;
                    break;
                }
            }

            if (!isOnlineNow) {
                used.Add(rec.Letter);
            }
        }

        // Pass 4: Allocate fresh letters for remaining unmatched non-optical volumes.
        for (int i = 0; i < count; i++) {
            if (matched[i] || volumes[i].IsOptical) {
                continue;
            }

            string next = NextAvailableLetter(used);
            if (next.Length == 0) {
                continue;
            }

            assigned[i] = next;
            matched[i] = true;
            used.Add(next);

            if (IsClaimingC(volumes[i].SelfLetter) && !string.Equals(next, "C", StringComparison.OrdinalIgnoreCase)) {
                preserveSelfTag[i] = true;
            }
        }

        // Pass 5: Assign transient letters for optical/ISO volumes without persisting them into central records.
        for (int i = 0; i < count; i++) {
            if (matched[i] || !volumes[i].IsOptical) {
                continue;
            }

            string next = NextAvailableLetter(used);
            if (next.Length == 0) {
                continue;
            }

            assigned[i] = next;
            matched[i] = true;
            used.Add(next);
        }

        // Build final central record list (persisting only non-optical mounted volumes + kept offline records).
        for (int i = 0; i < count; i++) {
            if (volumes[i].IsOptical || assigned[i].Length == 0) {
                continue;
            }

            VolumeAssignmentInput vol = volumes[i];
            string letter = assigned[i];
            bool isBooted = i == bootedIndex;

            for (int r = records.Count - 1; r >= 0; r--) {
                PersistedDriveMapping rec = records[r];
                bool sameVol = (rec.VolumeKey == vol.VolumeKey || rec.VolumeKey == vol.LegacyKey)
                    && rec.StartSector == vol.StartSector
                    && rec.SectorCount == vol.SectorCount;
                bool sameLetter = string.Equals(rec.Letter, letter, StringComparison.OrdinalIgnoreCase);
                if (sameVol || sameLetter) {
                    records.RemoveAt(r);
                }
            }

            records.Add(new PersistedDriveMapping(vol.VolumeKey, vol.StartSector, vol.SectorCount, letter, IsOnline: true, IsBootedOs: isBooted));
        }

        return new VolumeAssignmentResult(assigned, records, preserveSelfTag);
    }

    private static bool IsClaimingC(string? selfLetter) {
        return !string.IsNullOrWhiteSpace(selfLetter)
            && string.Equals(selfLetter.Trim(), "C", StringComparison.OrdinalIgnoreCase);
    }

    private static int FindRecordIndex(List<PersistedDriveMapping> records, ulong volumeKey, ulong startSector, ulong sectorCount) {
        for (int i = 0; i < records.Count; i++) {
            PersistedDriveMapping r = records[i];
            if (r.VolumeKey == volumeKey && r.StartSector == startSector && r.SectorCount == sectorCount) {
                return i;
            }
        }
        return -1;
    }

    private static int CountGeometryMatches(IReadOnlyList<VolumeAssignmentInput> volumes, ulong startSector, ulong sectorCount) {
        int matches = 0;
        for (int i = 0; i < volumes.Count; i++) {
            if (!volumes[i].IsOptical && volumes[i].StartSector == startSector && volumes[i].SectorCount == sectorCount) {
                matches++;
            }
        }
        return matches;
    }

    private static string NextAvailableLetter(HashSet<string> used) {
        for (int length = 1; length <= MaxDriveNameLength; length++) {
            if (TryFindNextLetter(new StringBuilder(length), length, used, out string found)) {
                return found;
            }
        }
        return string.Empty;
    }

    private static bool TryFindNextLetter(StringBuilder prefix, int length, HashSet<string> used, out string result) {
        if (prefix.Length == length) {
            string candidate = prefix.ToString();
            if (length == 1 && candidate[0] < 'C') {
                result = string.Empty;
                return false;
            }
            if (!used.Contains(candidate)) {
                result = candidate;
                return true;
            }
            result = string.Empty;
            return false;
        }

        for (char c = 'A'; c <= 'Z'; c++) {
            prefix.Append(c);
            if (TryFindNextLetter(prefix, length, used, out result)) {
                return true;
            }
            prefix.Length--;
        }

        result = string.Empty;
        return false;
    }
}

/// <summary>
/// Pure-C# helper matching Limine's bios-install LBA 0 patching behavior (limine.c lines 1168-1187).
/// </summary>
public static class LimineBiosBootPatcher {
    public const int SectorSize = 512;
    public const int Stage2OffsetField = 0x1A4;
    public const int TimestampOffset = 218;
    public const int TimestampLength = 6;
    public const int MbrTableOffset = 440;
    public const int MbrTableLength = 70;

    public static byte[] PatchLba0(byte[] existingLba0, byte[] limineHddImage, ulong stage2ByteOffset) {
        if (existingLba0 is null || existingLba0.Length < SectorSize) {
            throw new ArgumentException("Existing LBA 0 buffer must be at least 512 bytes.", nameof(existingLba0));
        }
        if (limineHddImage is null || limineHddImage.Length < SectorSize) {
            throw new ArgumentException("Limine HDD image must be at least 512 bytes.", nameof(limineHddImage));
        }

        byte[] patched = new byte[SectorSize];
        Array.Copy(limineHddImage, 0, patched, 0, SectorSize);

        // Hardcode 64-bit little-endian byte offset of stage 2 at 0x1A4.
        for (int i = 0; i < 8; i++) {
            patched[Stage2OffsetField + i] = (byte)((stage2ByteOffset >> (i * 8)) & 0xFFUL);
        }

        // Preserve original timestamp bytes (218..223).
        Array.Copy(existingLba0, TimestampOffset, patched, TimestampOffset, TimestampLength);

        // Preserve original disk ID and MBR/protective partition table (440..509).
        Array.Copy(existingLba0, MbrTableOffset, patched, MbrTableOffset, MbrTableLength);

        // Ensure valid boot signature.
        patched[510] = 0x55;
        patched[511] = 0xAA;
        return patched;
    }
}
