#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.OS;

public enum ProcessState {
    Running,
    Exited,
    Trapped,
    Terminated,
}

public enum ProcessKind {
    Console,
    Gui,
}

public sealed record ProcessStartRequest(
    string ExecutablePath,
    string[] Arguments,
    string WorkingDirectory,
    int MaxFuel = 5_000_000,
    bool AllowGui = true
);

public sealed record ProcessInfo(
    int Pid,
    string Name,
    string ExecutablePath,
    string PersonalityName,
    ProcessKind Kind,
    ProcessState State,
    int ExitCode,
    DateTime StartedUtc,
    DateTime? ExitedUtc,
    int? WindowId,
    long InstructionsExecuted,
    int LinearMemoryBytes,
    string LastStatusMessage
);

public sealed record ProcessExecutionResult(
    bool Succeeded,
    ProcessInfo Process,
    string StandardOutput,
    string StandardError,
    string DiagnosticMessage
);

public interface IProcessManager {
    IReadOnlyList<ProcessInfo> GetProcesses();
    ProcessInfo? GetProcess(int pid);
    ProcessExecutionResult Launch(ProcessStartRequest request);
    bool KillProcess(int pid, out string message);
    void ClearExitedProcesses();
}
