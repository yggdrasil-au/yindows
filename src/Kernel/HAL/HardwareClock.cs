#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.HAL;

public static class HardwareClock {
    public static DateTime GetCurrentTime() {
        return DateTime.UtcNow;
    }

    public static string GetFormattedTime() {
        DateTime currentTime = GetCurrentTime();
        return $"{currentTime.Hour:D2}:{currentTime.Minute:D2}:{currentTime.Second:D2}";
    }
}

public sealed class HardwareClockService : IClock {
    public DateTime GetUtcNow() {
        return HardwareClock.GetCurrentTime();
    }

    public string GetFormattedUtcTime() {
        return HardwareClock.GetFormattedTime();
    }
}
