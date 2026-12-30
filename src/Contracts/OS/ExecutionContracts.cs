#nullable enable
namespace yggdrasilKernel.Contracts.OS;

public enum ExecutableFormat {
    Unknown,
    Pe32,
    Pe32Plus,
    Elf32,
    Elf64,
    YggdrasilNativeManifest,
    Wasm,
}

public sealed record ExecutableProbeInfo(
    string Path,
    ExecutableFormat Format,
    string TargetArchitecture,
    string SubsystemHint,
    bool IsValidHeader,
    string DiagnosticMessage
);

public enum ExecutionStatus {
    NotExecutedInPhase1,
    UnsupportedFormat,
    InvalidImage,
    Executed,
    LaunchedGui,
    RuntimeTrap,
    Terminated,
}

public sealed record ExecutionDispatchResult(
    bool Handled,
    string PersonalityName,
    ExecutionStatus Status,
    ExecutableProbeInfo ProbeInfo,
    string Message
);

public interface IExecutableFormatDetector {
    ExecutableProbeInfo InspectFile(string path);
    ExecutableProbeInfo InspectHeader(string path, byte[] headerBytes);
}

public interface IOsPersonality {
    string Name { get; }
    bool CanHandle(ExecutableFormat format);
    ExecutionDispatchResult Dispatch(ExecutableProbeInfo probeInfo);
}

public interface IExecutableDispatcher {
    ExecutableProbeInfo Inspect(string path);
    ExecutionDispatchResult Dispatch(string path);
}
