#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.OS;

public enum ExecutionBackendKind {
    SoftwareX64,
    NativeRing3X64,
    SoftwareWasm,
}

[Flags]
public enum MemoryProtection {
    None = 0,
    Read = 1 << 0,
    Write = 1 << 1,
    Execute = 1 << 2,
    User = 1 << 3,
}

public enum HandleKind {
    File,
    Directory,
    Pipe,
    RegistryKey,
    WindowSurface,
    SyncEvent,
    FileMapping,
}

[Flags]
public enum HandleRights {
    None = 0,
    Read = 1 << 0,
    Write = 1 << 1,
    Execute = 1 << 2,
    Duplicate = 1 << 3,
    Close = 1 << 4,
    All = Read | Write | Execute | Duplicate | Close,
}

public sealed record ProcessHandleEntry(
    int Handle,
    HandleKind Kind,
    HandleRights Rights,
    string Description
);

public sealed record ExecutionBackendInfo(
    ExecutionBackendKind Kind,
    string Name,
    bool IsHardwareIsolated,
    bool IsAvailable,
    string Diagnostics
);

public enum ExecutionStepStatus {
    Running,
    Completed,
    Trapped,
    Cancelled,
}

public sealed record ExecutionStepOutcome(
    ExecutionStepStatus Status,
    int ExitCode,
    long InstructionsDelta,
    long TotalInstructions,
    string? TrapReason
);

public sealed record ExecutionSessionRequest(
    ulong EntryPointVa,
    ulong InitialRsp,
    bool PushReturnSentinel,
    int MaxInstructions
);

public interface IExecutionCallbackInvoker {
    ulong InvokeCallback(ulong functionVa, ulong a1, ulong a2, ulong a3, ulong a4, int maxInstructions = 500_000);
}

public interface IExecutionSession : IExecutionCallbackInvoker, IDisposable {
    bool IsFinished { get; }
    long InstructionsExecuted { get; }
    ExecutionStepOutcome Step(int maxInstructions);
    void Cancel(string reason);
}

public interface IAddressSpace : IDisposable {
    int TotalMappedBytes { get; }
    ulong TryMap(ulong preferredVa, int length, MemoryProtection protection, string label);
    bool TryUnmap(ulong va, int length);
    bool TryProtect(ulong va, int length, MemoryProtection protection) => false;
    bool TryCopyFromUser(ulong userVa, Span<byte> destination);
    bool TryCopyToUser(ulong userVa, ReadOnlySpan<byte> source);
}

public interface IHandleTable {
    int Count { get; }
    int Allocate(HandleKind kind, HandleRights rights, string description, object? payload = null);
    bool TryGet(int handle, HandleRights requiredRights, out ProcessHandleEntry? entry, out object? payload);
    int Duplicate(int handle, HandleRights? narrowedRights = null);
    bool TryClose(int handle);
    IReadOnlyList<ProcessHandleEntry> ListHandles();
    void CloseAll();
}

public interface ISyscallGate {
    ExecutionBackendKind BackendKind { get; }
    long DispatchSyscall(ulong number, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6);
}
