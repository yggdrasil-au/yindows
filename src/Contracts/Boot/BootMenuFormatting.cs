#nullable enable
using System;

namespace yggdrasilKernel.Contracts.Boot;

/// <summary>
/// Pure helper for formatting single-row boot menu countdown text bounded to console width
/// so text consoles never wrap and leave repeated lines on screen.
/// </summary>
public static class BootMenuFormatting {
    public static string FormatCountdownLine(string title, int remainingSeconds, int consoleCols) {
        int maxLen = Math.Max(20, consoleCols - 1);
        int secs = Math.Max(0, remainingSeconds);
        string safeTitle = string.IsNullOrWhiteSpace(title) ? "YggdrasilOS" : title.Trim();

        string full = $"Automatic boot into '{safeTitle}' in {secs}s...";
        if (full.Length <= maxLen) {
            return full.PadRight(maxLen);
        }

        string prefix = "Auto-boot '";
        string suffix = $"' in {secs}s...";
        if (prefix.Length + suffix.Length + 3 <= maxLen) {
            int titleBudget = maxLen - prefix.Length - suffix.Length;
            string clipped = safeTitle.Length > titleBudget
                ? (titleBudget > 3 ? safeTitle.Substring(0, titleBudget - 3) + "..." : safeTitle.Substring(0, titleBudget))
                : safeTitle;
            return (prefix + clipped + suffix).PadRight(maxLen);
        }

        string compact = $"Boot in {secs}s...";
        return compact.Length >= maxLen ? compact.Substring(0, maxLen) : compact.PadRight(maxLen);
    }
}
