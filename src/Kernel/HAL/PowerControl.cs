#nullable enable
using System;
using Cosmos.Kernel.System;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.HAL;

public sealed class PowerControlService : IPowerService {
    private readonly IKernelLog? _log;

    public PowerControlService(IKernelLog? log = null) {
        _log = log;
    }

    public bool IsShutdownSupported => Power.IsSupported;

    public void Shutdown() {
        _log?.Info("PowerControl", "Initiating ACPI/firmware shutdown.");
        try {
            Power.Shutdown();
            _log?.Warning("PowerControl", "Power.Shutdown() returned without powering off firmware.");
        } catch (InvalidOperationException exception) {
            _log?.Error("PowerControl", $"Power.Shutdown() failed: {exception.Message}");
        } catch (NotSupportedException exception) {
            _log?.Error("PowerControl", $"Power.Shutdown() is not supported: {exception.Message}");
        }
    }

    public void Reboot() {
        _log?.Info("PowerControl", "Initiating system reboot.");
        try {
            Power.Reboot();
            _log?.Warning("PowerControl", "Power.Reboot() returned without resetting firmware.");
        } catch (InvalidOperationException exception) {
            _log?.Error("PowerControl", $"Power.Reboot() failed: {exception.Message}");
        } catch (NotSupportedException exception) {
            _log?.Error("PowerControl", $"Power.Reboot() is not supported: {exception.Message}");
        }
    }

    public void Halt() {
        _log?.Info("PowerControl", "Halting CPU.");
        Power.Halt();
    }
}
