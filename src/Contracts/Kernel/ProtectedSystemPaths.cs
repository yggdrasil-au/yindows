#nullable enable
using System;

namespace yggdrasilKernel.Contracts.Kernel;

public static class ProtectedSystemPaths {
    public static bool IsVfsProtected(string? path) {
        string leaf = ExtractLeafName(path);
        return string.Equals(leaf, ".metaDisk", StringComparison.OrdinalIgnoreCase)
            || string.Equals(leaf, ".yggdrasil-seed-manifest.txt", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProtectedSystemFile(string? path) {
        if (IsVfsProtected(path)) {
            return true;
        }

        if (string.IsNullOrWhiteSpace(path)) {
            return false;
        }

        string normalized = path.Trim().Replace('/', '\\').TrimEnd('\\');
        return normalized.EndsWith(@"\Yindows\Config\system.reg.a", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\Yindows\Config\system.reg.b", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\Yindows\Config\accounts.reg.a", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\Yindows\Config\accounts.reg.b", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(@"\Yindows\install.meta", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetProtectionReason(string? path) {
        string leaf = ExtractLeafName(path);
        string display = string.IsNullOrEmpty(leaf) ? "This item" : leaf;
        return $"'{display}' is a protected SYSTEM file and cannot be modified or deleted.";
    }

    private static string ExtractLeafName(string? path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return string.Empty;
        }
        string trimmed = path.Trim().Replace('/', '\\').TrimEnd('\\');
        int idx = trimmed.LastIndexOf('\\');
        return idx >= 0 && idx + 1 < trimmed.Length ? trimmed.Substring(idx + 1) : trimmed;
    }
}
