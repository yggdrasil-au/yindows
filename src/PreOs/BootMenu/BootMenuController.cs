#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Timers;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.PreOs.BootMenu;

public sealed class BootMenuController {
    public const string TimeoutRegistryKey = @"HKLM\Boot\TimeoutSeconds";
    public const int DefaultTimeoutSeconds = 10;
    private const int PollIntervalMs = 50;

    private readonly IClock _clock;
    private readonly IRegistryService? _registry;
    private readonly IKernelLog? _log;
    private readonly IBootEnvironmentService? _bootEnvironment;

    /* :: :: Constructors :: START :: */

    public BootMenuController(
        IClock clock,
        IRegistryService? registry = null,
        IKernelLog? log = null,
        IBootEnvironmentService? bootEnvironment = null
    ) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _registry = registry;
        _log = log;
        _bootEnvironment = bootEnvironment;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public BootEntry? SelectedEntry { get; private set; }
    public bool RequestedGuiBootMenu { get; private set; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Methods :: START :: */

    public BootTarget Run() => Run(enableCountdown: true, allowGuiSwitch: false);

    public BootTarget Run(bool enableCountdown, bool allowGuiSwitch) {
        SelectedEntry = null;
        RequestedGuiBootMenu = false;

        if (_bootEnvironment is null) {
            return RunLegacyMenu(enableCountdown);
        }

        IReadOnlyList<BootEntry> entries = _bootEnvironment.DiscoverBootEntries();
        if (entries.Count == 0) {
            return RunLegacyMenu(enableCountdown);
        }

        int selectedIndex = FindDefaultIndex(entries);
        int configuredTimeout = _registry?.GetInt(TimeoutRegistryKey, DefaultTimeoutSeconds) ?? DefaultTimeoutSeconds;
        int timeoutSeconds = enableCountdown ? Math.Max(0, configuredTimeout) : 0;
        bool countdownActive = enableCountdown && timeoutSeconds > 0;

        if (enableCountdown && timeoutSeconds == 0) {
            if (TryReadImmediateLegacySelection(out BootTarget immediateTarget)) {
                _log?.Info("BootMenu", $"Immediate key selection during 0s boot gate: {immediateTarget}.");
                return immediateTarget;
            }
            return CommitEntry(entries[selectedIndex]);
        }

        string statusLine = string.Empty;
        RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive, statusLine);

        DateTime startUtc = _clock.GetUtcNow();
        int lastDisplayedSeconds = -1;

        while (true) {
            if (countdownActive) {
                long elapsedTicks = Math.Max(0L, (_clock.GetUtcNow() - startUtc).Ticks);
                int elapsedSeconds = (int)(elapsedTicks / TimeSpan.TicksPerSecond);
                int remainingSeconds = Math.Max(0, timeoutSeconds - elapsedSeconds);

                if (remainingSeconds != lastDisplayedSeconds) {
                    lastDisplayedSeconds = remainingSeconds;
                    int cols = KernelConsole.Default?.Cols ?? 60;
                    if (cols <= 0) {
                        cols = 60;
                    }
                    Console.Write('\r' + BootMenuFormatting.FormatCountdownLine(entries[selectedIndex].Title, remainingSeconds, cols));
                }

                if (remainingSeconds <= 0) {
                    Console.WriteLine();
                    return CommitEntry(entries[selectedIndex]);
                }
            }

            if (Console.KeyAvailable) {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.UpArrow) {
                    countdownActive = false;
                    selectedIndex = (selectedIndex - 1 + entries.Count) % entries.Count;
                    statusLine = string.Empty;
                    RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive: false, statusLine);
                    continue;
                }

                if (key.Key == ConsoleKey.DownArrow) {
                    countdownActive = false;
                    selectedIndex = (selectedIndex + 1) % entries.Count;
                    statusLine = string.Empty;
                    RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive: false, statusLine);
                    continue;
                }

                if (key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Spacebar || key.KeyChar == ' ') {
                    BootEntry current = entries[selectedIndex];
                    if (!current.IsBootable) {
                        countdownActive = false;
                        statusLine = $"'{current.Title}' cannot be chainloaded yet (Phase B).";
                        RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive: false, statusLine);
                        continue;
                    }
                    Console.WriteLine();
                    return CommitEntry(current);
                }

                if (key.KeyChar >= '1' && key.KeyChar <= '9') {
                    int index = key.KeyChar - '1';
                    if (index >= 0 && index < entries.Count) {
                        countdownActive = false;
                        selectedIndex = index;
                        BootEntry chosen = entries[index];
                        if (!chosen.IsBootable) {
                            statusLine = $"'{chosen.Title}' cannot be chainloaded yet (Phase B).";
                            RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive: false, statusLine);
                            continue;
                        }
                        Console.WriteLine();
                        return CommitEntry(chosen);
                    }
                }

                if (key.Key == ConsoleKey.D || key.KeyChar == 'd' || key.KeyChar == 'D') {
                    countdownActive = false;
                    BootEntry chosen = entries[selectedIndex];
                    if (_bootEnvironment.TrySetDefaultBootEntry(chosen.Id, out string defaultMsg)) {
                        entries = _bootEnvironment.DiscoverBootEntries();
                        selectedIndex = Math.Clamp(selectedIndex, 0, entries.Count - 1);
                    }
                    statusLine = defaultMsg;
                    RenderEntriesMenu(entries, selectedIndex, allowGuiSwitch, countdownActive: false, statusLine);
                    continue;
                }

                if (allowGuiSwitch && (key.Key == ConsoleKey.G || key.KeyChar == 'g' || key.KeyChar == 'G')) {
                    Console.WriteLine();
                    RequestedGuiBootMenu = true;
                    return BootTarget.GraphicalOs;
                }

                if (key.Key == ConsoleKey.P
                    || key.Key == ConsoleKey.Escape
                    || key.Key == ConsoleKey.F8
                    || key.KeyChar == 'p'
                    || key.KeyChar == 'P') {
                    Console.WriteLine();
                    _log?.Info("BootMenu", "User entered PreOs Recovery Shell from boot menu.");
                    return BootTarget.PreOsShell;
                }
            }

            if (TimerManager.IsInitialized) {
                TimerManager.Wait(PollIntervalMs);
            }
        }
    }

    private BootTarget CommitEntry(BootEntry entry) {
        SelectedEntry = entry;
        if (entry.Kind == BootEntryKind.PreOsShell) {
            _bootEnvironment?.TrySelectBootEntry(entry.Id, out _);
            _log?.Info("BootMenu", "Selected PreOs Recovery Shell from boot menu.");
            return BootTarget.PreOsShell;
        }

        if (_bootEnvironment is not null && _bootEnvironment.TrySelectBootEntry(entry.Id, out string message)) {
            _log?.Info("BootMenu", message);
            return BootTarget.GraphicalOs;
        }

        _log?.Info("BootMenu", $"Booting '{entry.Title}'.");
        return BootTarget.GraphicalOs;
    }

    private void RenderEntriesMenu(
        IReadOnlyList<BootEntry> entries,
        int selectedIndex,
        bool allowGuiSwitch,
        bool countdownActive,
        string statusLine
    ) {
        ClearConsoleSafe();
        Console.WriteLine("============================================================");
        Console.WriteLine("                 YggdrasilOS Boot Manager                   ");
        Console.WriteLine("============================================================");
        Console.WriteLine();

        for (int index = 0; index < entries.Count; index++) {
            BootEntry entry = entries[index];
            string pointer = index == selectedIndex ? ">" : " ";
            string defTag = entry.IsDefault ? " [Default]" : string.Empty;
            string extTag = entry.IsBootable ? string.Empty : " [External - Preview]";
            Console.WriteLine($" {pointer} [{index + 1}] {entry.Title}{defTag}{extTag}");
            Console.WriteLine($"       {entry.Description}");
        }

        Console.WriteLine();
        Console.WriteLine("Controls:");
        Console.WriteLine("  Up / Down       Select entry (pauses countdown)");
        Console.WriteLine("  Enter / 1-9     Boot selected entry");
        Console.WriteLine("  D               Set highlighted entry as Default");
        if (allowGuiSwitch) {
            Console.WriteLine("  G               Open graphical Boot Manager UI");
        }
        Console.WriteLine("  P / Esc / F8    Return / Enter PreOs Recovery Shell");

        if (!string.IsNullOrEmpty(statusLine)) {
            Console.WriteLine();
            Console.WriteLine($"Status: {statusLine}");
        }

        Console.WriteLine();
        if (!countdownActive) {
            Console.Write("Select an option... ");
        }
    }

    private BootTarget RunLegacyMenu(bool enableCountdown) {
        int configuredTimeout = _registry?.GetInt(TimeoutRegistryKey, DefaultTimeoutSeconds) ?? DefaultTimeoutSeconds;
        int timeoutSeconds = enableCountdown ? Math.Max(0, configuredTimeout) : 0;

        if (enableCountdown && timeoutSeconds == 0) {
            if (TryReadImmediateLegacySelection(out BootTarget immediateTarget)) {
                _log?.Info("BootMenu", $"Immediate key selection during 0s boot gate: {immediateTarget}.");
                return immediateTarget;
            }
            _log?.Info("BootMenu", "Boot timeout is 0s; launching GraphicalOs.");
            return BootTarget.GraphicalOs;
        }

        ClearConsoleSafe();
        Console.WriteLine("============================================================");
        Console.WriteLine("                 YggdrasilOS Boot Manager                   ");
        Console.WriteLine("============================================================");
        Console.WriteLine();
        Console.WriteLine("  [1] Boot YggdrasilOS (Graphical)        [Default]");
        Console.WriteLine("  [2] Enter PreOs Recovery Shell");
        Console.WriteLine();
        Console.WriteLine("Controls:");
        Console.WriteLine("  Enter / Space   Boot YggdrasilOS immediately");
        Console.WriteLine("  P / Esc / F8    Enter PreOs Recovery Shell");
        Console.WriteLine();

        DateTime startUtc = _clock.GetUtcNow();
        int lastDisplayedSeconds = -1;

        while (true) {
            if (enableCountdown) {
                long elapsedTicks = Math.Max(0L, (_clock.GetUtcNow() - startUtc).Ticks);
                int elapsedSeconds = (int)(elapsedTicks / TimeSpan.TicksPerSecond);
                int remainingSeconds = Math.Max(0, timeoutSeconds - elapsedSeconds);

                if (remainingSeconds != lastDisplayedSeconds) {
                    lastDisplayedSeconds = remainingSeconds;
                    int cols = KernelConsole.Default?.Cols ?? 60;
                    if (cols <= 0) {
                        cols = 60;
                    }
                    Console.Write('\r' + BootMenuFormatting.FormatCountdownLine("YggdrasilOS", remainingSeconds, cols));
                }

                if (remainingSeconds <= 0) {
                    Console.WriteLine();
                    _log?.Info("BootMenu", "Boot countdown expired; booting GraphicalOs.");
                    return BootTarget.GraphicalOs;
                }
            }

            if (TryReadImmediateLegacySelection(out BootTarget selectedTarget)) {
                Console.WriteLine();
                _log?.Info("BootMenu", $"User selected {selectedTarget} from boot menu.");
                return selectedTarget;
            }

            if (TimerManager.IsInitialized) {
                TimerManager.Wait(PollIntervalMs);
            }
        }
    }

    private void ClearConsoleSafe() {
        try {
            Console.Clear();
        } catch (IOException exception) {
            _log?.Warning("BootMenu", $"Console.Clear() failed: {exception.Message}");
        } catch (InvalidOperationException exception) {
            _log?.Warning("BootMenu", $"Console.Clear() invalid: {exception.Message}");
        }
    }

    private static int FindDefaultIndex(IReadOnlyList<BootEntry> entries) {
        for (int index = 0; index < entries.Count; index++) {
            if (entries[index].IsDefault) {
                return index;
            }
        }
        return 0;
    }

    private static bool TryReadImmediateLegacySelection(out BootTarget target) {
        while (Console.KeyAvailable) {
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (TryMapLegacyKeyToTarget(key, out target)) {
                return true;
            }
        }
        target = BootTarget.GraphicalOs;
        return false;
    }

    private static bool TryMapLegacyKeyToTarget(ConsoleKeyInfo key, out BootTarget target) {
        if (key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Spacebar || key.KeyChar == ' ' || key.KeyChar == '1') {
            target = BootTarget.GraphicalOs;
            return true;
        }

        if (key.Key == ConsoleKey.P
            || key.Key == ConsoleKey.Escape
            || key.Key == ConsoleKey.F8
            || key.KeyChar == 'p'
            || key.KeyChar == 'P'
            || key.KeyChar == '2') {
            target = BootTarget.PreOsShell;
            return true;
        }

        target = BootTarget.GraphicalOs;
        return false;
    }

    /* :: :: Methods :: END :: */
}
