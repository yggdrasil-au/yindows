#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Registry;

public static class RegistryDocument {
    public const string MagicHeader = "# YREG01";
    public const int FormatVersion = 1;

    /* :: :: Serialization :: START :: */

    public static string Serialize(ulong sequence, IEnumerable<RegistryEntry> entries) {
        List<RegistryEntry> sorted = new();
        foreach (RegistryEntry entry in entries) {
            if (!string.IsNullOrWhiteSpace(entry.Key)) {
                sorted.Add(entry);
            }
        }
        sorted.Sort((left, right) => string.Compare(left.Key, right.Key, StringComparison.OrdinalIgnoreCase));

        StringBuilder bodyBuilder = new();
        for (int index = 0; index < sorted.Count; index++) {
            RegistryEntry entry = sorted[index];
            string typeTag = FormatValueType(entry.ValueType);
            string encodedValue = EncodeValue(entry.RawValue);
            bodyBuilder.Append(entry.Key.Trim())
                .Append('=')
                .Append(typeTag)
                .Append(':')
                .Append(encodedValue)
                .Append('\n');
        }

        string body = bodyBuilder.ToString();
        uint crc32 = ComputeCrc32(Encoding.UTF8.GetBytes(body));

        StringBuilder documentBuilder = new();
        documentBuilder.Append(MagicHeader).Append('\n');
        documentBuilder.Append("version=").Append(FormatVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
        documentBuilder.Append("sequence=").Append(sequence.ToString(CultureInfo.InvariantCulture)).Append('\n');
        documentBuilder.Append("crc32=").Append(crc32.ToString("X8", CultureInfo.InvariantCulture)).Append('\n');
        documentBuilder.Append("---\n");
        documentBuilder.Append(body);
        return documentBuilder.ToString();
    }

    public static bool TryParse(
        string? content,
        out ulong sequence,
        out List<RegistryEntry> entries,
        out string error
    ) {
        sequence = 0;
        entries = new List<RegistryEntry>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(content)) {
            error = "Registry document is empty.";
            return false;
        }

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length < 5) {
            error = "Registry header is truncated.";
            return false;
        }

        if (!string.Equals(lines[0], MagicHeader, StringComparison.Ordinal)) {
            error = $"Invalid registry magic header '{lines[0]}'.";
            return false;
        }

        if (!TryParseHeaderValue(lines[1], "version=", out string versionText)
            || !int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            || version != FormatVersion) {
            error = "Unsupported or invalid registry version.";
            return false;
        }

        if (!TryParseHeaderValue(lines[2], "sequence=", out string sequenceText)
            || !ulong.TryParse(sequenceText, NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) {
            error = "Invalid registry sequence number.";
            return false;
        }

        if (!TryParseHeaderValue(lines[3], "crc32=", out string crcText)
            || crcText.Length != 8
            || !uint.TryParse(crcText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expectedCrc)) {
            error = "Invalid registry CRC32 header.";
            return false;
        }

        if (!string.Equals(lines[4], "---", StringComparison.Ordinal)) {
            error = "Missing registry header separator.";
            return false;
        }

        StringBuilder bodyBuilder = new();
        for (int index = 5; index < lines.Length; index++) {
            string line = lines[index];
            if (index == lines.Length - 1 && line.Length == 0) {
                continue;
            }
            bodyBuilder.Append(line).Append('\n');
        }

        byte[] bodyBytes = Encoding.UTF8.GetBytes(bodyBuilder.ToString());
        uint actualCrc = ComputeCrc32(bodyBytes);
        if (actualCrc != expectedCrc) {
            error = $"Registry CRC32 mismatch (expected {expectedCrc:X8}, actual {actualCrc:X8}).";
            return false;
        }

        Dictionary<string, int> keyToIndex = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 5; index < lines.Length; index++) {
            string line = lines[index];
            if (line.Length == 0) {
                continue;
            }

            if (!TryParseEntryLine(line, out RegistryEntry? parsedEntry, out string lineError) || parsedEntry is null) {
                error = $"Malformed entry on line {index + 1}: {lineError}";
                entries.Clear();
                return false;
            }

            if (keyToIndex.TryGetValue(parsedEntry.Key, out int existingIndex)) {
                entries[existingIndex] = parsedEntry;
            } else {
                keyToIndex[parsedEntry.Key] = entries.Count;
                entries.Add(parsedEntry);
            }
        }

        return true;
    }

    /* :: :: Serialization :: END :: */
    // //
    /* :: :: CRC32 & Encoding :: START :: */

    public static uint ComputeCrc32(ReadOnlySpan<byte> data) {
        uint crc = 0xFFFFFFFFu;
        for (int index = 0; index < data.Length; index++) {
            crc ^= data[index];
            for (int bit = 0; bit < 8; bit++) {
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return ~crc;
    }

    public static string EncodeValue(string? value) {
        if (string.IsNullOrEmpty(value)) {
            return string.Empty;
        }

        StringBuilder builder = new(value.Length);
        for (int index = 0; index < value.Length; index++) {
            char ch = value[index];
            switch (ch) {
                case '%':
                    builder.Append("%25");
                    break;
                case '\n':
                    builder.Append("%0A");
                    break;
                case '\r':
                    builder.Append("%0D");
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }
        return builder.ToString();
    }

    public static string DecodeValue(string? encoded) {
        if (string.IsNullOrEmpty(encoded)) {
            return string.Empty;
        }

        StringBuilder builder = new(encoded.Length);
        for (int index = 0; index < encoded.Length; index++) {
            char ch = encoded[index];
            if (ch == '%' && index + 2 < encoded.Length) {
                string hex = encoded.Substring(index + 1, 2);
                if (string.Equals(hex, "25", StringComparison.OrdinalIgnoreCase)) {
                    builder.Append('%');
                    index += 2;
                    continue;
                }
                if (string.Equals(hex, "0A", StringComparison.OrdinalIgnoreCase)) {
                    builder.Append('\n');
                    index += 2;
                    continue;
                }
                if (string.Equals(hex, "0D", StringComparison.OrdinalIgnoreCase)) {
                    builder.Append('\r');
                    index += 2;
                    continue;
                }
            }
            builder.Append(ch);
        }
        return builder.ToString();
    }

    private static bool TryParseHeaderValue(string line, string prefix, out string value) {
        if (line.StartsWith(prefix, StringComparison.Ordinal)) {
            value = line.Substring(prefix.Length).Trim();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryParseEntryLine(string line, out RegistryEntry? entry, out string error) {
        entry = null;
        error = string.Empty;

        int equalsIndex = line.IndexOf('=');
        if (equalsIndex <= 0) {
            error = "Missing '=' delimiter.";
            return false;
        }

        string key = line.Substring(0, equalsIndex).Trim();
        if (key.Length == 0) {
            error = "Empty key.";
            return false;
        }

        string typedValue = line.Substring(equalsIndex + 1);
        int colonIndex = typedValue.IndexOf(':');
        if (colonIndex <= 0) {
            error = "Missing type prefix.";
            return false;
        }

        string typeTag = typedValue.Substring(0, colonIndex);
        string rawEncoded = typedValue.Substring(colonIndex + 1);
        string decoded = DecodeValue(rawEncoded);

        switch (typeTag) {
            case "str":
                entry = new RegistryEntry(key, RegistryValueType.String, decoded);
                return true;

            case "int":
                if (!int.TryParse(decoded, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intVal)) {
                    error = $"Invalid int value '{decoded}'.";
                    return false;
                }
                entry = new RegistryEntry(key, RegistryValueType.Int32, intVal.ToString(CultureInfo.InvariantCulture));
                return true;

            case "bool":
                if (!bool.TryParse(decoded, out bool boolVal)) {
                    error = $"Invalid bool value '{decoded}'.";
                    return false;
                }
                entry = new RegistryEntry(key, RegistryValueType.Boolean, boolVal ? "true" : "false");
                return true;

            default:
                error = $"Unknown value type '{typeTag}'.";
                return false;
        }
    }

    private static string FormatValueType(RegistryValueType valueType) {
        return valueType switch {
            RegistryValueType.String => "str",
            RegistryValueType.Int32 => "int",
            RegistryValueType.Boolean => "bool",
            _ => "str",
        };
    }

    /* :: :: CRC32 & Encoding :: END :: */
}
