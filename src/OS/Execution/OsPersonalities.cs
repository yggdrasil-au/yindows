#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Execution;

public sealed class WindowsPePersonality : IOsPersonality {
    public string Name => "Windows PE";

    public bool CanHandle(ExecutableFormat format) {
        return format == ExecutableFormat.Pe32 || format == ExecutableFormat.Pe32Plus;
    }

    public ExecutionDispatchResult Dispatch(ExecutableProbeInfo probeInfo) {
        if (probeInfo is null) {
            throw new ArgumentNullException(nameof(probeInfo));
        }

        if (!CanHandle(probeInfo.Format)) {
            return new ExecutionDispatchResult(
                false,
                Name,
                ExecutionStatus.UnsupportedFormat,
                probeInfo,
                $"Windows PE personality does not handle {probeInfo.Format}."
            );
        }

        if (!probeInfo.IsValidHeader) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.InvalidImage,
                probeInfo,
                $"Rejected invalid PE image: {probeInfo.DiagnosticMessage}"
            );
        }

        if (probeInfo.Format == ExecutableFormat.Pe32Plus
            && string.Equals(probeInfo.TargetArchitecture, "x86-64", StringComparison.OrdinalIgnoreCase)) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.Executed,
                probeInfo,
                $"Executable Windows PE32+ ({probeInfo.TargetArchitecture}, {probeInfo.SubsystemHint}) via Win32 Sandbox. Launch via 'run <path>', Start-Process, or File Explorer."
            );
        }

        return new ExecutionDispatchResult(
            true,
            Name,
            ExecutionStatus.NotExecutedInPhase1,
            probeInfo,
            $"Recognized {probeInfo.Format} ({probeInfo.TargetArchitecture}, {probeInfo.SubsystemHint}); only PE32+ (x86-64) is currently supported in the Win32 sandbox."
        );
    }
}

public sealed class LinuxElfPersonality : IOsPersonality {
    public string Name => "Linux ELF";

    public bool CanHandle(ExecutableFormat format) {
        return format == ExecutableFormat.Elf32 || format == ExecutableFormat.Elf64;
    }

    public ExecutionDispatchResult Dispatch(ExecutableProbeInfo probeInfo) {
        if (probeInfo is null) {
            throw new ArgumentNullException(nameof(probeInfo));
        }

        if (!CanHandle(probeInfo.Format)) {
            return new ExecutionDispatchResult(
                false,
                Name,
                ExecutionStatus.UnsupportedFormat,
                probeInfo,
                $"Linux ELF personality does not handle {probeInfo.Format}."
            );
        }

        if (!probeInfo.IsValidHeader) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.InvalidImage,
                probeInfo,
                $"Rejected invalid ELF image: {probeInfo.DiagnosticMessage}"
            );
        }

        if (probeInfo.Format == ExecutableFormat.Elf64
            && string.Equals(probeInfo.TargetArchitecture, "x86-64", StringComparison.OrdinalIgnoreCase)) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.Executed,
                probeInfo,
                $"Executable Linux ELF64 ({probeInfo.TargetArchitecture}, {probeInfo.SubsystemHint}) via Linux Sandbox. Launch via 'run <path>', Start-Process, or File Explorer."
            );
        }

        return new ExecutionDispatchResult(
            true,
            Name,
            ExecutionStatus.NotExecutedInPhase1,
            probeInfo,
            $"Recognized {probeInfo.Format} ({probeInfo.TargetArchitecture}, {probeInfo.SubsystemHint}); only ELF64 (x86-64) is currently supported in the Linux sandbox."
        );
    }
}

public sealed class YggdrasilNativePersonality : IOsPersonality {
    public string Name => "Yggdrasil Native";

    public bool CanHandle(ExecutableFormat format) {
        return format == ExecutableFormat.YggdrasilNativeManifest;
    }

    public ExecutionDispatchResult Dispatch(ExecutableProbeInfo probeInfo) {
        if (probeInfo is null) {
            throw new ArgumentNullException(nameof(probeInfo));
        }

        if (!CanHandle(probeInfo.Format)) {
            return new ExecutionDispatchResult(
                false,
                Name,
                ExecutionStatus.UnsupportedFormat,
                probeInfo,
                $"Yggdrasil Native personality does not handle {probeInfo.Format}."
            );
        }

        if (!probeInfo.IsValidHeader) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.InvalidImage,
                probeInfo,
                $"Rejected invalid Yggdrasil native manifest: {probeInfo.DiagnosticMessage}"
            );
        }

        return new ExecutionDispatchResult(
            true,
            Name,
            ExecutionStatus.NotExecutedInPhase1,
            probeInfo,
            $"Phase 1 stub: recognized native manifest ({probeInfo.TargetArchitecture}, {probeInfo.SubsystemHint}); native app runtime arrives in Phase 2+."
        );
    }
}

public sealed class WasmPersonality : IOsPersonality {
    public string Name => "WebAssembly (WASM)";

    public bool CanHandle(ExecutableFormat format) {
        return format == ExecutableFormat.Wasm;
    }

    public ExecutionDispatchResult Dispatch(ExecutableProbeInfo probeInfo) {
        if (probeInfo is null) {
            throw new ArgumentNullException(nameof(probeInfo));
        }

        if (!CanHandle(probeInfo.Format)) {
            return new ExecutionDispatchResult(
                false,
                Name,
                ExecutionStatus.UnsupportedFormat,
                probeInfo,
                $"WebAssembly personality does not handle {probeInfo.Format}."
            );
        }

        if (!probeInfo.IsValidHeader) {
            return new ExecutionDispatchResult(
                true,
                Name,
                ExecutionStatus.InvalidImage,
                probeInfo,
                $"Rejected invalid WASM binary: {probeInfo.DiagnosticMessage}"
            );
        }

        return new ExecutionDispatchResult(
            true,
            Name,
            ExecutionStatus.Executed,
            probeInfo,
            $"Executable WebAssembly 1.0 module ({probeInfo.TargetArchitecture}). Launch via 'run <path>', Start-Process, or File Explorer."
        );
    }
}

public sealed class ExecutableDispatcher : IExecutableDispatcher {
    private const string LogSource = "ExecDispatcher";

    private readonly IExecutableFormatDetector _detector;
    private readonly IReadOnlyList<IOsPersonality> _personalities;
    private readonly IKernelLog? _log;

    public ExecutableDispatcher(
        IExecutableFormatDetector detector,
        IReadOnlyList<IOsPersonality>? personalities = null,
        IKernelLog? log = null
    ) {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _personalities = personalities ?? new IOsPersonality[] {
            new WasmPersonality(),
            new WindowsPePersonality(),
            new LinuxElfPersonality(),
            new YggdrasilNativePersonality(),
        };
        _log = log;
    }

    public ExecutableProbeInfo Inspect(string path) {
        return _detector.InspectFile(path);
    }

    public ExecutionDispatchResult Dispatch(string path) {
        ExecutableProbeInfo probe = _detector.InspectFile(path);

        for (int index = 0; index < _personalities.Count; index++) {
            IOsPersonality personality = _personalities[index];
            if (!personality.CanHandle(probe.Format)) {
                continue;
            }

            ExecutionDispatchResult result = personality.Dispatch(probe);
            _log?.Info(
                LogSource,
                $"Dispatched '{probe.Path}' -> personality='{result.PersonalityName}', status={result.Status}, format={probe.Format}."
            );
            return result;
        }

        ExecutionStatus status = probe.DiagnosticMessage.StartsWith("Truncated", StringComparison.OrdinalIgnoreCase)
            || probe.DiagnosticMessage.StartsWith("PE ", StringComparison.OrdinalIgnoreCase)
            || probe.DiagnosticMessage.StartsWith("Missing PE", StringComparison.OrdinalIgnoreCase)
            || probe.DiagnosticMessage.StartsWith("Unsupported", StringComparison.OrdinalIgnoreCase)
            ? ExecutionStatus.InvalidImage
            : ExecutionStatus.UnsupportedFormat;

        _log?.Warning(LogSource, $"No OS personality for '{probe.Path}': {probe.DiagnosticMessage}");
        return new ExecutionDispatchResult(
            false,
            "None",
            status,
            probe,
            probe.DiagnosticMessage
        );
    }
}
