#nullable enable
using System;

namespace yggdrasilKernel.OS.Execution.X64;

public sealed record X64ExecutionRequest(
    ulong EntryPointVa,
    ulong InitialRsp,
    bool PushReturnSentinel,
    int MaxInstructions
);

public sealed record X64ExecutionOutcome(
    bool Succeeded,
    bool Trapped,
    int ExitCode,
    long InstructionsExecuted,
    string? TrapReason
);

/// <summary>
/// Portable execution backend seam for running loaded x86-64 guest images.
/// Keeps ProcessManager decoupled from whether execution uses the pure-managed
/// SoftwareX64 emulator or a future hardware Ring-3 NativeRing3X64 backend.
/// </summary>
public interface IX64ExecutionBackend {
    string Name { get; }
    bool IsHardwareIsolated { get; }
    X64ExecutionOutcome Execute(
        X64VirtualMemory memory,
        X64ExecutionRequest request,
        IX64ExecutionHost host,
        Action<X64CpuEmulator>? onCpuCreated = null
    );
}

/// <summary>
/// Default pure-managed fuel-limited x86-64 software backend.
/// Retained permanently for host unit tests, deterministic debugging, and cross-arch execution.
/// </summary>
public sealed class SoftwareX64ExecutionBackend : IX64ExecutionBackend {
    public string Name => "SoftwareX64";
    public bool IsHardwareIsolated => false;

    public X64ExecutionOutcome Execute(
        X64VirtualMemory memory,
        X64ExecutionRequest request,
        IX64ExecutionHost host,
        Action<X64CpuEmulator>? onCpuCreated = null
    ) {
        if (memory is null) {
            throw new ArgumentNullException(nameof(memory));
        }
        if (request is null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (host is null) {
            throw new ArgumentNullException(nameof(host));
        }

        X64CpuEmulator cpu = new();
        onCpuCreated?.Invoke(cpu);

        try {
            int maxInsns = request.MaxInstructions < 1000 ? 1000 : request.MaxInstructions;
            int exitCode = cpu.Run(memory, request.EntryPointVa, request.InitialRsp, host, request.PushReturnSentinel, maxInsns);
            return new X64ExecutionOutcome(true, false, exitCode, cpu.InstructionsExecuted, null);
        } catch (X64TrapException ex) {
            return new X64ExecutionOutcome(false, true, -1, cpu.InstructionsExecuted, ex.Message);
        }
    }
}
