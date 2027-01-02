#nullable enable
using System;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution;

public sealed record X64ExecutionOutcome(
    bool Succeeded,
    bool Trapped,
    int ExitCode,
    long InstructionsExecuted,
    string? TrapReason
);

/// <summary>
/// Backend-independent execution seam for running loaded x86-64 guest images.
/// Operates strictly over IAddressSpace, ExecutionSessionRequest, and IExecutionSession
/// without exposing SoftwareX64 emulator internals to ProcessManager or NativeRing3X64.
/// </summary>
public interface IX64ExecutionBackend {
    string Name { get; }
    bool IsHardwareIsolated { get; }
    IExecutionSession CreateSession(
        IAddressSpace addressSpace,
        ExecutionSessionRequest request,
        IX64ExecutionHost host
    );
    X64ExecutionOutcome Execute(
        IAddressSpace addressSpace,
        ExecutionSessionRequest request,
        IX64ExecutionHost host
    );
}

/// <summary>
/// Default pure-managed fuel-limited x86-64 software backend.
/// Retained permanently for host unit tests, deterministic debugging, and cross-arch execution.
/// </summary>
public sealed class SoftwareX64ExecutionBackend : IX64ExecutionBackend {
    public string Name => "SoftwareX64";
    public bool IsHardwareIsolated => false;

    public IExecutionSession CreateSession(
        IAddressSpace addressSpace,
        ExecutionSessionRequest request,
        IX64ExecutionHost host
    ) {
        if (addressSpace is not X64SoftwareAddressSpace softwareSpace || softwareSpace.BackingMemory is not X64VirtualMemory memory) {
            throw new InvalidOperationException("SoftwareX64ExecutionBackend requires a live X64SoftwareAddressSpace.");
        }
        if (request is null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (host is null) {
            throw new ArgumentNullException(nameof(host));
        }

        return new SoftwareX64ExecutionSession(memory, request, host);
    }

    public X64ExecutionOutcome Execute(
        IAddressSpace addressSpace,
        ExecutionSessionRequest request,
        IX64ExecutionHost host
    ) {
        using IExecutionSession session = CreateSession(addressSpace, request, host);
        while (true) {
            ExecutionStepOutcome step = session.Step(50_000);
            if (step.Status == ExecutionStepStatus.Running) {
                continue;
            }
            if (step.Status == ExecutionStepStatus.Completed) {
                return new X64ExecutionOutcome(true, false, step.ExitCode, step.TotalInstructions, null);
            }
            return new X64ExecutionOutcome(false, true, -1, step.TotalInstructions, step.TrapReason);
        }
    }

    private sealed class SoftwareX64ExecutionSession : IExecutionSession {
        private readonly X64VirtualMemory _memory;
        private readonly IX64ExecutionHost _host;
        private readonly X64CpuEmulator _cpu;
        private bool _finished;
        private bool _disposed;
        private string? _cancelledReason;

        public SoftwareX64ExecutionSession(
            X64VirtualMemory memory,
            ExecutionSessionRequest request,
            IX64ExecutionHost host
        ) {
            _memory = memory;
            _host = host;
            _cpu = new X64CpuEmulator();
            int maxInsns = request.MaxInstructions < 1000 ? 1000 : request.MaxInstructions;
            _cpu.Initialize(memory, request.EntryPointVa, request.InitialRsp, request.PushReturnSentinel, maxInsns);
        }

        public bool IsFinished => _finished || _disposed;
        public long InstructionsExecuted => _cpu.InstructionsExecuted;

        public ExecutionStepOutcome Step(int maxInstructions) {
            if (_disposed) {
                return new ExecutionStepOutcome(ExecutionStepStatus.Cancelled, -1, 0, _cpu.InstructionsExecuted, _cancelledReason ?? "Session disposed.");
            }
            if (_finished) {
                if (_cancelledReason is not null) {
                    return new ExecutionStepOutcome(ExecutionStepStatus.Cancelled, -1, 0, _cpu.InstructionsExecuted, _cancelledReason);
                }
                return new ExecutionStepOutcome(ExecutionStepStatus.Completed, _cpu.ExitCode, 0, _cpu.InstructionsExecuted, null);
            }
            if (_cancelledReason is not null) {
                _finished = true;
                return new ExecutionStepOutcome(ExecutionStepStatus.Cancelled, -1, 0, _cpu.InstructionsExecuted, _cancelledReason);
            }

            long before = _cpu.InstructionsExecuted;
            try {
                X64StepStatus status = _cpu.StepSlice(_memory, _host, Math.Max(1, maxInstructions), out int exitCode);
                long delta = _cpu.InstructionsExecuted - before;
                if (status == X64StepStatus.Exited) {
                    _finished = true;
                    return new ExecutionStepOutcome(ExecutionStepStatus.Completed, exitCode, delta, _cpu.InstructionsExecuted, null);
                }
                return new ExecutionStepOutcome(ExecutionStepStatus.Running, 0, delta, _cpu.InstructionsExecuted, null);
            } catch (X64TrapException ex) {
                _finished = true;
                long delta = _cpu.InstructionsExecuted - before;
                return new ExecutionStepOutcome(ExecutionStepStatus.Trapped, -1, delta, _cpu.InstructionsExecuted, ex.Message);
            }
        }

        public ulong InvokeCallback(ulong functionVa, ulong a1, ulong a2, ulong a3, ulong a4, int maxInstructions = 500_000) {
            if (_disposed) {
                return 0;
            }
            return _cpu.InvokeCallback(_memory, functionVa, a1, a2, a3, a4, _host, maxInstructions);
        }

        public void Cancel(string reason) {
            _cancelledReason = string.IsNullOrWhiteSpace(reason) ? "Cancelled." : reason;
            _finished = true;
        }

        public void Dispose() {
            if (_disposed) {
                return;
            }
            _disposed = true;
            _finished = true;
        }
    }
}
