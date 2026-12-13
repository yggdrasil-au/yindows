#nullable enable
using System;
using System.IO;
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

    /* :: :: Constructors :: START :: */

    public BootMenuController(
        IClock clock,
        IRegistryService? registry = null,
        IKernelLog? log = null
    ) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _registry = registry;
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Methods :: START :: */

    public BootTarget Run() {
        int configuredTimeout = _registry?.GetInt(TimeoutRegistryKey, DefaultTimeoutSeconds) ?? DefaultTimeoutSeconds;
        int timeoutSeconds = configuredTimeout < 0 ? 0 : configuredTimeout;

        if (timeoutSeconds == 0) {
            if (TryReadImmediateSelection(out BootTarget immediateTarget)) {
                _log?.Info("BootMenu", $"Immediate key selection during 0s boot gate: {immediateTarget}.");
                return immediateTarget;
            }
            _log?.Info("BootMenu", "Boot timeout is 0s; launching GraphicalOs.");
            return BootTarget.GraphicalOs;
        }

        RenderMenuHeader();

        DateTime startUtc = _clock.GetUtcNow();
        int lastDisplayedSeconds = -1;

        while (true) {
            long elapsedTicks = Math.Max(0L, (_clock.GetUtcNow() - startUtc).Ticks);
            int elapsedSeconds = (int)(elapsedTicks / TimeSpan.TicksPerSecond);
            int remainingSeconds = Math.Max(0, timeoutSeconds - elapsedSeconds);

            if (remainingSeconds != lastDisplayedSeconds) {
                lastDisplayedSeconds = remainingSeconds;
                Console.Write($"\rAutomatic boot into YggdrasilOS in {remainingSeconds} second(s)...   ");
            }

            if (remainingSeconds <= 0) {
                Console.WriteLine();
                _log?.Info("BootMenu", "Boot countdown expired; booting GraphicalOs.");
                return BootTarget.GraphicalOs;
            }

            if (TryReadSelection(out BootTarget selectedTarget)) {
                Console.WriteLine();
                _log?.Info("BootMenu", $"User selected {selectedTarget} from boot menu.");
                return selectedTarget;
            }

            if (TimerManager.IsInitialized) {
                TimerManager.Wait(PollIntervalMs);
            }
        }
    }

    private void RenderMenuHeader() {
        try {
            Console.Clear();
        } catch (IOException exception) {
            _log?.Warning("BootMenu", $"Console.Clear() failed: {exception.Message}");
        } catch (InvalidOperationException exception) {
            _log?.Warning("BootMenu", $"Console.Clear() invalid: {exception.Message}");
        }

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
    }

    private static bool TryReadImmediateSelection(out BootTarget target) {
        while (Console.KeyAvailable) {
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (TryMapKeyToTarget(key, out target)) {
                return true;
            }
        }
        target = BootTarget.GraphicalOs;
        return false;
    }

    private static bool TryReadSelection(out BootTarget target) {
        if (!Console.KeyAvailable) {
            target = BootTarget.GraphicalOs;
            return false;
        }

        ConsoleKeyInfo key = Console.ReadKey(true);
        return TryMapKeyToTarget(key, out target);
    }

    private static bool TryMapKeyToTarget(ConsoleKeyInfo key, out BootTarget target) {
        if (key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Spacebar || key.KeyChar == ' ') {
            target = BootTarget.GraphicalOs;
            return true;
        }

        if (key.Key == ConsoleKey.P
            || key.Key == ConsoleKey.Escape
            || key.Key == ConsoleKey.F8
            || key.KeyChar == 'p'
            || key.KeyChar == 'P') {
            target = BootTarget.PreOsShell;
            return true;
        }

        target = BootTarget.GraphicalOs;
        return false;
    }

    /* :: :: Methods :: END :: */
}
