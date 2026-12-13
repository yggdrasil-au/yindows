#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Accounts;

public static class AccountStoreSerializer {
    public const string MagicHeader = "# YACC01";
    public const int FormatVersion = 1;

    /* :: :: Serialization :: START :: */

    public static string Serialize(ulong sequence, IEnumerable<UserAccount> accounts) {
        StringBuilder bodyBuilder = new();
        foreach (UserAccount account in accounts) {
            bodyBuilder.Append(EncodeField(account.AccountId)).Append('|')
                .Append(EncodeField(account.Username)).Append('|')
                .Append(FormatPrivilege(account.PrivilegeLevel)).Append('|')
                .Append(account.IsInteractive ? "true" : "false").Append('|')
                .Append(account.Pbkdf2Iterations.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(account.PasswordSaltHex ?? string.Empty).Append('|')
                .Append(account.PasswordHashHex ?? string.Empty).Append('\n');
        }

        string body = bodyBuilder.ToString();
        uint crc32 = RegistryDocument.ComputeCrc32(Encoding.UTF8.GetBytes(body));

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
        out List<UserAccount> accounts,
        out string error
    ) {
        sequence = 0;
        accounts = new List<UserAccount>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(content)) {
            error = "Account store document is empty.";
            return false;
        }

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length < 5) {
            error = "Account store header is truncated.";
            return false;
        }

        if (!string.Equals(lines[0], MagicHeader, StringComparison.Ordinal)) {
            error = $"Invalid account store magic header '{lines[0]}'.";
            return false;
        }

        if (!TryParseHeaderValue(lines[1], "version=", out string versionText)
            || !int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            || version != FormatVersion) {
            error = "Unsupported or invalid account store version.";
            return false;
        }

        if (!TryParseHeaderValue(lines[2], "sequence=", out string sequenceText)
            || !ulong.TryParse(sequenceText, NumberStyles.None, CultureInfo.InvariantCulture, out sequence)) {
            error = "Invalid account store sequence number.";
            return false;
        }

        if (!TryParseHeaderValue(lines[3], "crc32=", out string crcText)
            || crcText.Length != 8
            || !uint.TryParse(crcText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expectedCrc)) {
            error = "Invalid account store CRC32 header.";
            return false;
        }

        if (!string.Equals(lines[4], "---", StringComparison.Ordinal)) {
            error = "Missing account store header separator.";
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

        uint actualCrc = RegistryDocument.ComputeCrc32(Encoding.UTF8.GetBytes(bodyBuilder.ToString()));
        if (actualCrc != expectedCrc) {
            error = $"Account store CRC32 mismatch (expected {expectedCrc:X8}, actual {actualCrc:X8}).";
            return false;
        }

        HashSet<string> seenUsernames = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 5; index < lines.Length; index++) {
            string line = lines[index];
            if (line.Length == 0) {
                continue;
            }

            if (!TryParseRecord(line, out UserAccount? account, out string recordError) || account is null) {
                error = $"Malformed account record on line {index + 1}: {recordError}";
                accounts.Clear();
                return false;
            }

            if (!seenUsernames.Add(account.Username)) {
                error = $"Duplicate username '{account.Username}' in account store.";
                accounts.Clear();
                return false;
            }

            accounts.Add(account);
        }

        return true;
    }

    /* :: :: Serialization :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private static bool TryParseHeaderValue(string line, string prefix, out string value) {
        if (line.StartsWith(prefix, StringComparison.Ordinal)) {
            value = line.Substring(prefix.Length).Trim();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryParseRecord(string line, out UserAccount? account, out string error) {
        account = null;
        error = string.Empty;

        string[] fields = line.Split('|');
        if (fields.Length != 7) {
            error = "Expected 7 pipe-delimited fields.";
            return false;
        }

        string accountId = DecodeField(fields[0]).Trim();
        string username = DecodeField(fields[1]).Trim();
        if (accountId.Length == 0 || username.Length == 0) {
            error = "AccountId and Username cannot be empty.";
            return false;
        }

        if (!TryParsePrivilege(fields[2], out PrivilegeLevel privilege)) {
            error = $"Unknown privilege level '{fields[2]}'.";
            return false;
        }

        if (!bool.TryParse(fields[3], out bool isInteractive)) {
            error = $"Invalid IsInteractive boolean '{fields[3]}'.";
            return false;
        }

        if (!int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out int iterations)) {
            error = $"Invalid Pbkdf2Iterations '{fields[4]}'.";
            return false;
        }

        string saltHex = fields[5].Trim();
        string hashHex = fields[6].Trim();

        if (iterations > 0) {
            if (saltHex.Length == 0
                || hashHex.Length == 0
                || !ManagedCrypto.TryFromHex(saltHex, out _)
                || !ManagedCrypto.TryFromHex(hashHex, out _)) {
                error = "Invalid salt or hash hex encoding.";
                return false;
            }
        }

        account = new UserAccount(
            accountId,
            username,
            privilege,
            isInteractive,
            saltHex,
            hashHex,
            iterations
        );
        return true;
    }

    private static string FormatPrivilege(PrivilegeLevel privilege) {
        return privilege switch {
            PrivilegeLevel.System => "System",
            PrivilegeLevel.Admin => "Admin",
            PrivilegeLevel.Standard => "Standard",
            _ => "Standard",
        };
    }

    private static bool TryParsePrivilege(string value, out PrivilegeLevel privilege) {
        if (string.Equals(value, "System", StringComparison.OrdinalIgnoreCase)) {
            privilege = PrivilegeLevel.System;
            return true;
        }
        if (string.Equals(value, "Admin", StringComparison.OrdinalIgnoreCase)) {
            privilege = PrivilegeLevel.Admin;
            return true;
        }
        if (string.Equals(value, "Standard", StringComparison.OrdinalIgnoreCase)) {
            privilege = PrivilegeLevel.Standard;
            return true;
        }
        privilege = PrivilegeLevel.Standard;
        return false;
    }

    private static string EncodeField(string value) {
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
                case '|':
                    builder.Append("%7C");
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

    private static string DecodeField(string encoded) {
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
                if (string.Equals(hex, "7C", StringComparison.OrdinalIgnoreCase)) {
                    builder.Append('|');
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

    /* :: :: Helpers :: END :: */
}
