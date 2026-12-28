#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.Contracts.OS;

/// <summary>
/// Decoded color/legend entry from diskmgmt.msc BinaryStorage Blob [6].
/// </summary>
public sealed record DiskMgmtLegendEntry(
    int RegionTypeId,
    string Label,
    uint Win32ColorRef,
    uint ArgbColor,
    int PatternCode,
    int StringResId
);

/// <summary>
/// Decoded 24-bit DIB bitmap (with magenta MaskColor transparency) from MMC BinaryStorage.
/// </summary>
public sealed record MscBitmapAsset(
    int BlobIndex,
    string Name,
    int Width,
    int Height,
    int BitCount,
    int[] ArgbPixels
);

/// <summary>
/// Metadata summary of one raw Base64 blob embedded inside an MMC 2.0 .msc XML document.
/// </summary>
public sealed record MscBinaryBlobInfo(
    int Index,
    string Name,
    int ByteLength,
    string KindSummary
);

/// <summary>
/// Complete decoded configuration of C:\Windows\System32\diskmgmt.msc (MMC 2.0 XML + BinaryStorage).
/// </summary>
public sealed class DiskManagementMscDocument {
    public const string DefaultConsoleFileId = "{A16FA831-080B-437D-AD11-960E96651AFE}";
    public const string DefaultDiskMgmtSnapinClsid = "{C96401CC-0E17-11D3-885B-00C04F72C717}";
    public const string DefaultExtensionSnapinClsid = "{DBFCA500-8C31-11D0-AA2C-00A0C92749A3}";

    public string ConsoleVersion { get; init; } = "2.0";
    public string ProgramMode { get; init; } = "UserSDI";
    public string ConsoleFileId { get; init; } = DefaultConsoleFileId;
    public int ScopePaneWidth { get; init; } = 145;
    public string[] SnapinClsids { get; init; } = new[] {
        DefaultDiskMgmtSnapinClsid,
        DefaultExtensionSnapinClsid,
    };

    public int ComponentDataVersion { get; init; } = 1;
    public int ComponentDataFlags { get; init; } = 2;
    public string TargetMachine { get; init; } = string.Empty;

    public int ViewVersion { get; init; } = 1;
    public int ViewFlags { get; init; } = 2;
    public int TopPaneMode { get; init; } = 1;
    public int BottomPaneMode { get; init; } = 1;

    public DiskMgmtLegendEntry[] LegendEntries { get; init; } = Array.Empty<DiskMgmtLegendEntry>();
    public int[] DiskListColumnWidths { get; init; } = Array.Empty<int>();
    public int[] DiskListSecondaryWidths { get; init; } = Array.Empty<int>();
    public int[] VolumeListColumnWidths { get; init; } = Array.Empty<int>();
    public int[] VolumeListSecondaryWidths { get; init; } = Array.Empty<int>();
    public int[] TrailingMetrics { get; init; } = Array.Empty<int>();

    public MscBinaryBlobInfo[] Blobs { get; init; } = Array.Empty<MscBinaryBlobInfo>();
    public MscBitmapAsset? SmallIcon { get; init; }
    public MscBitmapAsset? LargeIcon { get; init; }
    public bool LoadedFromFile { get; init; }

    public uint GetArgbForRegionType(int regionTypeId) {
        for (int i = 0; i < LegendEntries.Length; i++) {
            if (LegendEntries[i].RegionTypeId == regionTypeId) {
                return LegendEntries[i].ArgbColor;
            }
        }
        return 0xFF000000u;
    }

    public string GetLabelForRegionType(int regionTypeId) {
        for (int i = 0; i < LegendEntries.Length; i++) {
            if (LegendEntries[i].RegionTypeId == regionTypeId) {
                return LegendEntries[i].Label;
            }
        }
        return "Unknown";
    }

    /// <summary>
    /// Built-in exact mirror of Windows 10 C:\Windows\System32\diskmgmt.msc view stream defaults
    /// used when running without the staged .msc file.
    /// </summary>
    public static DiskManagementMscDocument CreateDefault() {
        return new DiskManagementMscDocument {
            ConsoleVersion = "2.0",
            ProgramMode = "UserSDI",
            ConsoleFileId = DefaultConsoleFileId,
            ScopePaneWidth = 145,
            SnapinClsids = new[] {
                DefaultDiskMgmtSnapinClsid,
                DefaultExtensionSnapinClsid,
            },
            ComponentDataVersion = 1,
            ComponentDataFlags = 2,
            TargetMachine = string.Empty,
            ViewVersion = 1,
            ViewFlags = 2,
            TopPaneMode = 1,
            BottomPaneMode = 1,
            LegendEntries = CreateDefaultLegend(),
            DiskListColumnWidths = new[] { 106, 95, 92, 145, 69, 109, 100 },
            DiskListSecondaryWidths = new[] { 70, 49, 55, 103, 58, 73, 100 },
            VolumeListColumnWidths = new[] { 129, 76, 68, 86, 77, 96, 66, 91, 120, 77 },
            VolumeListSecondaryWidths = new[] { 91, 50, 38, 65, 55, 67, 47, 91, 86, 59 },
            TrailingMetrics = new[] { 2, 2, 1712, 1701 },
            Blobs = Array.Empty<MscBinaryBlobInfo>(),
            LoadedFromFile = false,
        };
    }

    internal static DiskMgmtLegendEntry[] CreateDefaultLegend() {
        return new[] {
            MakeLegend(3, 0x00000000u, 6, 53381),
            MakeLegend(1, 0x00800000u, 6, 2529),
            MakeLegend(2, 0x00008000u, 6, 2532),
            MakeLegend(5, 0x0000FF00u, 6, 53384),
            MakeLegend(4, 0x00FF0000u, 6, 2535),
            MakeLegend(21, 0x00008080u, 6, 53385),
            MakeLegend(22, 0x00800080u, 6, 53386),
            MakeLegend(24, 0x00808000u, 6, 53387),
            MakeLegend(23, 0x00000080u, 6, 53388),
            MakeLegend(25, 0x00FFFF00u, 6, 53389),
            MakeLegend(0, 0x00000000u, 6, 6010),
        };
    }

    internal static DiskMgmtLegendEntry MakeLegend(int regionTypeId, uint colorRef, int patternCode, int stringResId) {
        string label = regionTypeId switch {
            0 => "Unallocated",
            1 => "Primary partition",
            2 => "Extended partition",
            3 => "Unallocated",
            4 => "Logical drive",
            5 => "Free space",
            21 => "Simple volume",
            22 => "Spanned volume",
            23 => "Mirrored volume",
            24 => "Striped volume",
            25 => "RAID-5 volume",
            _ => $"Region {regionTypeId}",
        };
        return new DiskMgmtLegendEntry(
            regionTypeId,
            label,
            colorRef,
            MscConsoleParser.Win32ColorRefToArgb(colorRef),
            patternCode,
            stringResId
        );
    }
}

/// <summary>
/// Pure, zero-dependency, NativeAOT-safe parser for Windows MMC 2.0 XML .msc console files
/// (specifically targeting C:\Windows\System32\diskmgmt.msc and its 11 Base64 BinaryStorage blobs).
/// </summary>
public static class MscConsoleParser {
    private const uint MagentaMaskRgb = 0x00FF00FFu;

    public static uint Win32ColorRefToArgb(uint colorRef) {
        uint r = colorRef & 0xFFu;
        uint g = (colorRef >> 8) & 0xFFu;
        uint b = (colorRef >> 16) & 0xFFu;
        return 0xFF000000u | (r << 16) | (g << 8) | b;
    }

    public static DiskManagementMscDocument ParseDiskManagementMsc(string xmlText) {
        if (string.IsNullOrWhiteSpace(xmlText)) {
            return DiskManagementMscDocument.CreateDefault();
        }

        string consoleVersion = ExtractAttribute(xmlText, "MMC_ConsoleFile", "ConsoleVersion") ?? "2.0";
        string programMode = ExtractAttribute(xmlText, "MMC_ConsoleFile", "ProgramMode") ?? "UserSDI";
        string consoleFileId = ExtractAttribute(xmlText, "VisualAttributes", "ConsoleFileID")
            ?? ExtractTagInnerText(xmlText, "ConsoleFileID")
            ?? DiskManagementMscDocument.DefaultConsoleFileId;
        int scopePaneWidth = ParseIntOrDefault(ExtractAttribute(xmlText, "ScopePaneWidth", "Value") ?? ExtractTagInnerText(xmlText, "ScopePaneWidth"), 145);
        if (scopePaneWidth <= 0) {
            scopePaneWidth = ExtractIntFromTagAttribute(xmlText, "View", "ScopePaneWidth", 145);
        }

        string[] snapinClsids = ExtractAllTagTexts(xmlText, "CLSID");
        if (snapinClsids.Length == 0) {
            snapinClsids = new[] {
                DiskManagementMscDocument.DefaultDiskMgmtSnapinClsid,
                DiskManagementMscDocument.DefaultExtensionSnapinClsid,
            };
        }

        List<byte[]> rawBlobs = ExtractBinaryStorageBlobs(xmlText, out List<string> blobNames);
        List<MscBinaryBlobInfo> blobInfos = new(rawBlobs.Count);
        MscBitmapAsset? smallIcon = null;
        MscBitmapAsset? largeIcon = null;

        int compDataVersion = 1;
        int compDataFlags = 2;
        string targetMachine = string.Empty;

        int viewVersion = 1;
        int viewFlags = 2;
        int topPaneMode = 1;
        int bottomPaneMode = 1;
        DiskMgmtLegendEntry[] legendEntries = DiskManagementMscDocument.CreateDefaultLegend();
        int[] diskWidths = new[] { 106, 95, 92, 145, 69, 109, 100 };
        int[] diskSecWidths = new[] { 70, 49, 55, 103, 58, 73, 100 };
        int[] volWidths = new[] { 129, 76, 68, 86, 77, 96, 66, 91, 120, 77 };
        int[] volSecWidths = new[] { 91, 50, 38, 65, 55, 67, 47, 91, 86, 59 };
        int[] trailingMetrics = new[] { 2, 2, 1712, 1701 };

        for (int i = 0; i < rawBlobs.Count; i++) {
            byte[] data = rawBlobs[i];
            string name = blobNames[i];
            string kindSummary;

            if (data.Length == 0) {
                kindSummary = "Empty stream";
            } else if (IsImageListBlob(data)) {
                kindSummary = "Win32 ImageList (IL\\x01\\x01)";
                if (name.IndexOf("LARGE", StringComparison.OrdinalIgnoreCase) >= 0 && largeIcon is null) {
                    TryDecodeEmbeddedBmp(data, 28, i, name, out largeIcon);
                } else if (name.IndexOf("SMALL", StringComparison.OrdinalIgnoreCase) >= 0 && smallIcon is null) {
                    TryDecodeEmbeddedBmp(data, 28, i, name, out smallIcon);
                }
            } else if (IsDib24Blob(data, out int w, out int h)) {
                kindSummary = $"24-bit DIB {w}x{h} (mask #FF00FF)";
                if (w == 16 && h == 16 && smallIcon is null) {
                    TryDecodeDib24(data, i, name, out smallIcon);
                } else if (w == 32 && h == 32 && largeIcon is null) {
                    TryDecodeDib24(data, i, name, out largeIcon);
                }
            } else if (i == 5 && data.Length >= 8) {
                compDataVersion = ReadInt32LE(data, 0);
                compDataFlags = ReadInt32LE(data, 4);
                targetMachine = DecodeOptionalUtf16NullTerminated(data, 8);
                kindSummary = $"ComponentData v{compDataVersion} flags={compDataFlags}";
            } else if (data.Length >= 688 && (i == 6 || ReadInt32LE(data, 0) == 1)) {
                DecodeDiskMgmtViewStream(
                    data,
                    out viewVersion,
                    out viewFlags,
                    out topPaneMode,
                    out bottomPaneMode,
                    out legendEntries,
                    out diskWidths,
                    out diskSecWidths,
                    out volWidths,
                    out volSecWidths,
                    out trailingMetrics
                );
                kindSummary = $"DiskMgmt ViewStream v{viewVersion} ({legendEntries.Length} colors)";
            } else {
                kindSummary = $"Binary stream ({data.Length} B)";
            }

            blobInfos.Add(new MscBinaryBlobInfo(i, name, data.Length, kindSummary));
        }

        return new DiskManagementMscDocument {
            ConsoleVersion = consoleVersion,
            ProgramMode = programMode,
            ConsoleFileId = consoleFileId,
            ScopePaneWidth = scopePaneWidth,
            SnapinClsids = snapinClsids,
            ComponentDataVersion = compDataVersion,
            ComponentDataFlags = compDataFlags,
            TargetMachine = targetMachine,
            ViewVersion = viewVersion,
            ViewFlags = viewFlags,
            TopPaneMode = topPaneMode,
            BottomPaneMode = bottomPaneMode,
            LegendEntries = legendEntries,
            DiskListColumnWidths = diskWidths,
            DiskListSecondaryWidths = diskSecWidths,
            VolumeListColumnWidths = volWidths,
            VolumeListSecondaryWidths = volSecWidths,
            TrailingMetrics = trailingMetrics,
            Blobs = blobInfos.ToArray(),
            SmallIcon = smallIcon,
            LargeIcon = largeIcon,
            LoadedFromFile = true,
        };
    }

    public static void DecodeDiskMgmtViewStream(
        byte[] data,
        out int viewVersion,
        out int viewFlags,
        out int topPaneMode,
        out int bottomPaneMode,
        out DiskMgmtLegendEntry[] legendEntries,
        out int[] diskWidths,
        out int[] diskSecWidths,
        out int[] volWidths,
        out int[] volSecWidths,
        out int[] trailingMetrics
    ) {
        viewVersion = ReadInt32LE(data, 0x000);
        viewFlags = ReadInt32LE(data, 0x004);
        topPaneMode = ReadInt32LE(data, 0x008);
        bottomPaneMode = ReadInt32LE(data, 0x00C);

        // 11 (RegionTypeId, COLORREF, Pattern, StringResId) records from 0x010 to 0x0BF.
        legendEntries = new DiskMgmtLegendEntry[11];
        for (int i = 0; i < 11; i++) {
            int offset = 0x010 + i * 16;
            int regionType = ReadInt32LE(data, offset);
            uint colorRef = ReadUInt32LE(data, offset + 4);
            int pattern = ReadInt32LE(data, offset + 8);
            int resId = ReadInt32LE(data, offset + 12);
            legendEntries[i] = DiskManagementMscDocument.MakeLegend(regionType, colorRef, pattern, resId);
        }

        diskWidths = ReadInt32Array(data, 0x0C0, 7);
        diskSecWidths = ReadInt32Array(data, 0x138, 7);
        volWidths = ReadInt32Array(data, 0x1B0, 10);
        volSecWidths = ReadInt32Array(data, 0x228, 10);
        trailingMetrics = ReadInt32Array(data, 0x2A0, 4);
    }

    private static List<byte[]> ExtractBinaryStorageBlobs(string xmlText, out List<string> blobNames) {
        List<byte[]> blobs = new();
        blobNames = new List<string>();

        int storageStart = xmlText.IndexOf("<BinaryStorage", StringComparison.OrdinalIgnoreCase);
        if (storageStart < 0) {
            return blobs;
        }
        int storageEnd = xmlText.IndexOf("</BinaryStorage>", storageStart, StringComparison.OrdinalIgnoreCase);
        if (storageEnd < 0) {
            storageEnd = xmlText.Length;
        }

        int pos = storageStart;
        while (pos < storageEnd) {
            int tagStart = xmlText.IndexOf("<Binary", pos, StringComparison.OrdinalIgnoreCase);
            if (tagStart < 0 || tagStart >= storageEnd) {
                break;
            }
            // Ensure "<Binary" is not "<BinaryStorage".
            int afterKeyword = tagStart + 7;
            if (afterKeyword < storageEnd && char.IsLetterOrDigit(xmlText[afterKeyword])) {
                pos = afterKeyword;
                continue;
            }

            int tagClose = xmlText.IndexOf('>', tagStart);
            if (tagClose < 0 || tagClose >= storageEnd) {
                break;
            }

            string openTag = xmlText.Substring(tagStart, tagClose - tagStart + 1);
            string name = ExtractAttributeFromTag(openTag, "Name") ?? string.Empty;

            if (openTag.EndsWith("/>", StringComparison.Ordinal)) {
                blobs.Add(Array.Empty<byte>());
                blobNames.Add(name);
                pos = tagClose + 1;
                continue;
            }

            int contentStart = tagClose + 1;
            int endTag = xmlText.IndexOf("</Binary>", contentStart, StringComparison.OrdinalIgnoreCase);
            if (endTag < 0 || endTag > storageEnd) {
                break;
            }

            string base64Raw = xmlText.Substring(contentStart, endTag - contentStart);
            string compact = StripWhitespace(base64Raw);
            byte[] decoded = Array.Empty<byte>();
            if (compact.Length > 0) {
                try {
                    decoded = Convert.FromBase64String(compact);
                } catch (FormatException) {
                    decoded = Array.Empty<byte>();
                }
            }

            blobs.Add(decoded);
            blobNames.Add(name);
            pos = endTag + 9;
        }

        return blobs;
    }

    private static bool IsImageListBlob(byte[] data) {
        return data.Length >= 32
            && data[0] == (byte)'I'
            && data[1] == (byte)'L'
            && data[2] == 0x01
            && data[3] == 0x01;
    }

    private static bool IsDib24Blob(byte[] data, out int width, out int height) {
        width = 0;
        height = 0;
        if (data.Length < 40) {
            return false;
        }
        int biSize = ReadInt32LE(data, 0);
        int biWidth = ReadInt32LE(data, 4);
        int biHeight = ReadInt32LE(data, 8);
        ushort biPlanes = ReadUInt16LE(data, 12);
        ushort biBitCount = ReadUInt16LE(data, 14);
        if (biSize != 40 || biPlanes != 1 || biBitCount != 24 || biWidth <= 0 || biHeight <= 0 || biWidth > 64 || biHeight > 64) {
            return false;
        }
        int stride = ((biWidth * 3 + 3) / 4) * 4;
        if (data.Length < 40 + stride * biHeight) {
            return false;
        }
        width = biWidth;
        height = biHeight;
        return true;
    }

    private static bool TryDecodeDib24(byte[] data, int blobIndex, string name, out MscBitmapAsset? asset) {
        asset = null;
        if (!IsDib24Blob(data, out int w, out int h)) {
            return false;
        }
        int stride = ((w * 3 + 3) / 4) * 4;
        int[] pixels = new int[w * h];
        for (int y = 0; y < h; y++) {
            int srcRow = 40 + (h - 1 - y) * stride;
            int dstRow = y * w;
            for (int x = 0; x < w; x++) {
                int p = srcRow + x * 3;
                uint b = data[p];
                uint g = data[p + 1];
                uint r = data[p + 2];
                uint rgb = (r << 16) | (g << 8) | b;
                uint argb = rgb == MagentaMaskRgb ? 0x00000000u : (0xFF000000u | rgb);
                pixels[dstRow + x] = unchecked((int)argb);
            }
        }
        asset = new MscBitmapAsset(blobIndex, name, w, h, 24, pixels);
        return true;
    }

    private static bool TryDecodeEmbeddedBmp(byte[] data, int bmpOffset, int blobIndex, string name, out MscBitmapAsset? asset) {
        asset = null;
        if (data.Length < bmpOffset + 54) {
            return false;
        }
        if (data[bmpOffset] != (byte)'B' || data[bmpOffset + 1] != (byte)'M') {
            return false;
        }
        int pixelOffset = bmpOffset + ReadInt32LE(data, bmpOffset + 10);
        int dibOffset = bmpOffset + 14;
        int w = ReadInt32LE(data, dibOffset + 4);
        int rawH = ReadInt32LE(data, dibOffset + 8);
        int h = Math.Abs(rawH);
        ushort bpp = ReadUInt16LE(data, dibOffset + 14);
        if (w <= 0 || h <= 0 || w > 64 || h > 64 || (bpp != 24 && bpp != 32)) {
            return false;
        }
        int bytesPerPixel = bpp / 8;
        int stride = ((w * bytesPerPixel + 3) / 4) * 4;
        if (pixelOffset < bmpOffset || pixelOffset + stride * h > data.Length) {
            return false;
        }
        bool bottomUp = rawH > 0;
        int[] pixels = new int[w * h];
        for (int y = 0; y < h; y++) {
            int srcY = bottomUp ? (h - 1 - y) : y;
            int srcRow = pixelOffset + srcY * stride;
            int dstRow = y * w;
            for (int x = 0; x < w; x++) {
                int p = srcRow + x * bytesPerPixel;
                uint b = data[p];
                uint g = data[p + 1];
                uint r = data[p + 2];
                uint a = bytesPerPixel == 4 ? data[p + 3] : 0xFFu;
                pixels[dstRow + x] = unchecked((int)((a << 24) | (r << 16) | (g << 8) | b));
            }
        }
        asset = new MscBitmapAsset(blobIndex, name, w, h, bpp, pixels);
        return true;
    }

    private static string DecodeOptionalUtf16NullTerminated(byte[] data, int offset) {
        if (offset + 2 > data.Length) {
            return string.Empty;
        }
        StringBuilder sb = new();
        for (int i = offset; i + 1 < data.Length; i += 2) {
            ushort ch = ReadUInt16LE(data, i);
            if (ch == 0) {
                break;
            }
            sb.Append((char)ch);
        }
        return sb.ToString();
    }

    private static string? ExtractAttribute(string xml, string tagName, string attrName) {
        string needle = "<" + tagName;
        int pos = 0;
        while (pos < xml.Length) {
            int idx = xml.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) {
                return null;
            }
            int end = xml.IndexOf('>', idx);
            if (end < 0) {
                return null;
            }
            string openTag = xml.Substring(idx, end - idx + 1);
            string? val = ExtractAttributeFromTag(openTag, attrName);
            if (val is not null) {
                return val;
            }
            pos = end + 1;
        }
        return null;
    }

    private static int ExtractIntFromTagAttribute(string xml, string tagName, string attrName, int fallback) {
        return ParseIntOrDefault(ExtractAttribute(xml, tagName, attrName), fallback);
    }

    private static string? ExtractAttributeFromTag(string openTag, string attrName) {
        string needle = attrName + "=";
        int idx = openTag.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) {
            return null;
        }
        int qStart = idx + needle.Length;
        if (qStart >= openTag.Length) {
            return null;
        }
        char quote = openTag[qStart];
        if (quote != '"' && quote != '\'') {
            return null;
        }
        int qEnd = openTag.IndexOf(quote, qStart + 1);
        if (qEnd < 0) {
            return null;
        }
        return openTag.Substring(qStart + 1, qEnd - qStart - 1);
    }

    private static string? ExtractTagInnerText(string xml, string tagName) {
        string open = "<" + tagName;
        int idx = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) {
            return null;
        }
        int gt = xml.IndexOf('>', idx);
        if (gt < 0 || xml[gt - 1] == '/') {
            return null;
        }
        string close = "</" + tagName + ">";
        int end = xml.IndexOf(close, gt + 1, StringComparison.OrdinalIgnoreCase);
        if (end < 0) {
            return null;
        }
        return xml.Substring(gt + 1, end - gt - 1).Trim();
    }

    private static string[] ExtractAllTagTexts(string xml, string tagName) {
        List<string> results = new();
        string open = "<" + tagName;
        string close = "</" + tagName + ">";
        int pos = 0;
        while (pos < xml.Length) {
            int idx = xml.IndexOf(open, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) {
                break;
            }
            int after = idx + open.Length;
            if (after < xml.Length && xml[after] != '>' && !char.IsWhiteSpace(xml[after])) {
                pos = after;
                continue;
            }
            int gt = xml.IndexOf('>', idx);
            if (gt < 0) {
                break;
            }
            int end = xml.IndexOf(close, gt + 1, StringComparison.OrdinalIgnoreCase);
            if (end < 0) {
                break;
            }
            string val = xml.Substring(gt + 1, end - gt - 1).Trim();
            if (val.Length > 0 && !results.Contains(val)) {
                results.Add(val);
            }
            pos = end + close.Length;
        }
        return results.ToArray();
    }

    private static string StripWhitespace(string input) {
        StringBuilder sb = new(input.Length);
        for (int i = 0; i < input.Length; i++) {
            char ch = input[i];
            if (ch != ' ' && ch != '\t' && ch != '\r' && ch != '\n') {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static int ParseIntOrDefault(string? raw, int fallback) {
        if (string.IsNullOrWhiteSpace(raw)) {
            return fallback;
        }
        return int.TryParse(raw.Trim(), out int parsed) ? parsed : fallback;
    }

    private static int[] ReadInt32Array(byte[] data, int offset, int count) {
        int[] result = new int[count];
        for (int i = 0; i < count; i++) {
            result[i] = ReadInt32LE(data, offset + i * 4);
        }
        return result;
    }

    private static ushort ReadUInt16LE(byte[] data, int offset) {
        if (offset < 0 || offset + 2 > data.Length) {
            return 0;
        }
        return (ushort)(data[offset] | (data[offset + 1] << 8));
    }

    private static uint ReadUInt32LE(byte[] data, int offset) {
        if (offset < 0 || offset + 4 > data.Length) {
            return 0;
        }
        return (uint)(data[offset]
            | (data[offset + 1] << 8)
            | (data[offset + 2] << 16)
            | (data[offset + 3] << 24));
    }

    private static int ReadInt32LE(byte[] data, int offset) {
        return unchecked((int)ReadUInt32LE(data, offset));
    }
}
