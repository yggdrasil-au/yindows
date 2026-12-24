#nullable enable
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.OS;

public enum PsStreamKind {
    Output = 0,
    Command = 1,
    Header = 2,
    Accent = 3,
    Warning = 4,
    Error = 5,
}

public readonly record struct PsOutputLine(string Text, PsStreamKind Kind);

public readonly record struct PsExecutionResult(
    bool Succeeded,
    bool ClearRequested,
    bool ExitRequested,
    IReadOnlyList<PsOutputLine> Output
);

public interface IPowerShellSession {
    string CurrentLocation { get; }
    string Prompt { get; }
    IReadOnlyList<PsOutputLine> Transcript { get; }
    IReadOnlyList<string> History { get; }
    PsExecutionResult Execute(string scriptText);
    string RecallHistoryUp();
    string RecallHistoryDown();
    void ClearTranscript();
}

public interface IPowerShellEngine {
    string VersionString { get; }
    IPowerShellSession CreateSession(string? initialLocation = null);
}
