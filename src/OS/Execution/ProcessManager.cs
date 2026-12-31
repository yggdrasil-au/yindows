#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution.Linux;
using yggdrasilKernel.OS.Execution.Wasm;
using yggdrasilKernel.OS.Execution.Win32;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution;

/// <summary>
/// Manages external process lifecycles (PID allocation, bounded process table,
/// WebAssembly 1.0 console & GUI execution, telemetry, and termination).
/// </summary>
public sealed class ProcessManager : IProcessManager {
    private const int MaxExecutableBytes = 4 * 1024 * 1024;
    private const int MaxProcessEntries = 64;
    private const string LogSource = "ProcessManager";

    private sealed class ProcessRecord {
        public ProcessRecord(ProcessInfo info) {
            Info = info;
        }
        public ProcessInfo Info { get; set; }
        public long AccumulatedInstructions { get; set; }
    }

    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly IExecutableFormatDetector _detector;
    private readonly IWindowManager? _windowManager;
    private readonly IKernelLog? _log;
    private IConsoleHostLauncher? _consoleHostLauncher;
    private readonly List<ProcessRecord> _processes = new();
    private int _nextPid = 100;

    public ProcessManager(
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock,
        IExecutableFormatDetector detector,
        IWindowManager? windowManager = null,
        IKernelLog? log = null,
        IConsoleHostLauncher? consoleHostLauncher = null
    ) {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _windowManager = windowManager;
        _log = log;
        _consoleHostLauncher = consoleHostLauncher;
    }

    public void SetConsoleHostLauncher(IConsoleHostLauncher? launcher) {
        _consoleHostLauncher = launcher;
    }

    public IReadOnlyList<ProcessInfo> GetProcesses() {
        ProcessInfo[] snapshot = new ProcessInfo[_processes.Count];
        for (int i = 0; i < _processes.Count; i++) {
            snapshot[i] = _processes[i].Info;
        }
        return snapshot;
    }

    public ProcessInfo? GetProcess(int pid) {
        for (int i = 0; i < _processes.Count; i++) {
            if (_processes[i].Info.Pid == pid) {
                return _processes[i].Info;
            }
        }
        return null;
    }

    public ProcessExecutionResult Launch(ProcessStartRequest request) {
        if (request is null || string.IsNullOrWhiteSpace(request.ExecutablePath)) {
            return FailResult(string.Empty, "Executable path is empty.");
        }

        string path = request.ExecutablePath.Trim();
        string name = ExtractFileName(path);

        if (!_fileSystem.FileExists(path)) {
            return FailResult(path, $"Executable not found: '{path}'.");
        }

        long len;
        try {
            len = _fileSystem.GetFileLength(path);
        } catch (IOException ex) {
            return FailResult(path, $"I/O error reading '{path}': {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            return FailResult(path, $"Access denied reading '{path}': {ex.Message}");
        }

        if (len <= 0 || len > MaxExecutableBytes) {
            return FailResult(path, $"Executable size ({len} bytes) outside allowed limit (1..{MaxExecutableBytes}).");
        }

        ExecutableProbeInfo probe = _detector.InspectFile(path);
        if (!probe.IsValidHeader
            || (probe.Format != ExecutableFormat.Wasm
                && probe.Format != ExecutableFormat.Pe32Plus
                && probe.Format != ExecutableFormat.Elf64)) {
            return FailResult(path, $"Format '{probe.Format}' is not directly executable yet: {probe.DiagnosticMessage}");
        }

        byte[] binary;
        try {
            binary = _fileSystem.ReadAllBytes(path);
        } catch (IOException ex) {
            return FailResult(path, $"Failed reading '{path}': {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            return FailResult(path, $"Access denied reading '{path}': {ex.Message}");
        }

        if (probe.Format == ExecutableFormat.Pe32Plus) {
            return LaunchWin32Pe32Plus(path, name, binary, request);
        }
        if (probe.Format == ExecutableFormat.Elf64) {
            return LaunchLinuxElf64(path, name, binary, request);
        }

        WasmModule module;
        try {
            module = WasmBinaryDecoder.Decode(binary);
        } catch (WasmTrapException ex) {
            return FailResult(path, $"WASM decode error: {ex.Message}");
        }

        // Check whether this module exports ygg_render before allocating a PID so console
        // launches delegated to a terminal window create exactly one process entry.
        bool isGuiModule = ModuleExportsFunction(module, "ygg_render");
        if (!isGuiModule && request.SpawnConsoleHost && _consoleHostLauncher is not null) {
            string commandLine = BuildTerminalRunCommand(path, request.Arguments);
            int beforeCount = _processes.Count;
            int? termWinId = _consoleHostLauncher.LaunchCommandInTerminal(commandLine, request.WorkingDirectory, name);
            if (termWinId is int winId) {
                ProcessRecord? spawned = null;
                for (int i = _processes.Count - 1; i >= beforeCount; i--) {
                    if (string.Equals(_processes[i].Info.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)) {
                        spawned = _processes[i];
                        break;
                    }
                }
                if (spawned is not null) {
                    spawned.Info = spawned.Info with { WindowId = winId };
                    string okMsg = $"Launched '{name}' in PowerShell (PID {spawned.Info.Pid}, Window #{winId}).";
                    _log?.Info(LogSource, okMsg);
                    return new ProcessExecutionResult(true, spawned.Info, string.Empty, string.Empty, okMsg);
                }

                DateTime now = _clock.GetUtcNow();
                ProcessInfo pendingInfo = new(
                    -1,
                    name,
                    path,
                    "WebAssembly (WASM)",
                    ProcessKind.Console,
                    ProcessState.Running,
                    0,
                    now,
                    null,
                    winId,
                    0,
                    0,
                    $"Launched in PowerShell (Window #{winId})."
                );
                return new ProcessExecutionResult(true, pendingInfo, string.Empty, string.Empty, $"Launched '{name}' in PowerShell (Window #{winId}).");
            }
        }

        int pid = _nextPid++;
        DateTime startedUtc = _clock.GetUtcNow();
        WasmSyscallContext syscalls = new(
            pid,
            request.Arguments ?? Array.Empty<string>(),
            request.WorkingDirectory,
            _fileSystem,
            _volumes,
            _clock
        );

        Func<WasmInstance, WasmValue[], WasmValue[]>?[] boundImports = syscalls.BindImports(module, out string? bindError);
        if (bindError is not null) {
            return FailResult(path, bindError);
        }

        WasmInstance instance;
        try {
            instance = new WasmInstance(module, boundImports);
        } catch (WasmTrapException ex) {
            return FailResult(path, $"WASM instantiation failed: {ex.Message}");
        }

        ProcessInfo initialInfo = new(
            pid,
            name,
            path,
            "WebAssembly (WASM)",
            isGuiModule ? ProcessKind.Gui : ProcessKind.Console,
            ProcessState.Running,
            0,
            startedUtc,
            null,
            null,
            0,
            instance.Memory.Length,
            "Starting..."
        );
        ProcessRecord record = TrackProcess(initialInfo);
        WasmInterpreter interpreter = new();

        if (isGuiModule) {
            return LaunchGuiModule(record, name, instance, interpreter, syscalls, request);
        }

        return LaunchConsoleModule(record, instance, interpreter, syscalls, request);
    }

    public bool KillProcess(int pid, out string message) {
        for (int i = 0; i < _processes.Count; i++) {
            ProcessRecord rec = _processes[i];
            if (rec.Info.Pid != pid) {
                continue;
            }
            if (rec.Info.State != ProcessState.Running) {
                message = $"PID {pid} ({rec.Info.Name}) is not running (state: {rec.Info.State}).";
                return false;
            }
            if (rec.Info.WindowId is int winId) {
                _windowManager?.CloseWindow(winId);
            }
            rec.Info = rec.Info with {
                State = ProcessState.Terminated,
                ExitedUtc = _clock.GetUtcNow(),
                LastStatusMessage = "Terminated by user.",
            };
            message = $"Terminated PID {pid} ({rec.Info.Name}).";
            _log?.Info(LogSource, message);
            return true;
        }
        message = $"Process PID {pid} not found.";
        return false;
    }

    public void ClearExitedProcesses() {
        for (int i = _processes.Count - 1; i >= 0; i--) {
            if (_processes[i].Info.State != ProcessState.Running) {
                _processes.RemoveAt(i);
            }
        }
    }

    private ProcessExecutionResult LaunchGuiModule(
        ProcessRecord record,
        string name,
        WasmInstance instance,
        WasmInterpreter interpreter,
        WasmSyscallContext syscalls,
        ProcessStartRequest request
    ) {
        if (!request.AllowGui || _windowManager is null) {
            record.Info = record.Info with {
                State = ProcessState.Exited,
                ExitCode = 1,
                ExitedUtc = _clock.GetUtcNow(),
                LastStatusMessage = "GUI executable requires graphical desktop session.",
            };
            return new ProcessExecutionResult(
                false,
                record.Info,
                syscalls.StandardOutput,
                "GUI executable requires graphical desktop session.",
                "GUI executable requires graphical desktop session."
            );
        }

        WasmGuiWindowClient client = new(
            record.Info.Pid,
            name,
            instance,
            interpreter,
            syscalls,
            (instDelta, memBytes, newState, exitCode, statusMsg) => {
                record.AccumulatedInstructions += instDelta;
                DateTime? exitedAt = newState == ProcessState.Running ? null : _clock.GetUtcNow();
                record.Info = record.Info with {
                    State = newState,
                    ExitCode = exitCode,
                    ExitedUtc = exitedAt ?? record.Info.ExitedUtc,
                    InstructionsExecuted = record.AccumulatedInstructions,
                    LinearMemoryBytes = memBytes,
                    LastStatusMessage = statusMsg,
                };
            },
            _log
        );

        // Pre-run ygg_init if present so window_create(title, w, h) sizes the window accurately.
        if (instance.TryFindExportedFunction("ygg_init", out int initIdx)) {
            try {
                interpreter.Invoke(instance, initIdx, Array.Empty<WasmValue>(), 1_000_000);
                record.AccumulatedInstructions += interpreter.TotalInstructionsExecuted;
                client.MarkAlreadyInitialized();
            } catch (WasmTrapException ex) {
                record.AccumulatedInstructions += interpreter.TotalInstructionsExecuted;
                record.Info = record.Info with {
                    State = ProcessState.Trapped,
                    ExitCode = -1,
                    ExitedUtc = _clock.GetUtcNow(),
                    InstructionsExecuted = record.AccumulatedInstructions,
                    LinearMemoryBytes = instance.Memory.Length,
                    LastStatusMessage = $"Trap in ygg_init: {ex.Message}",
                };
                return new ProcessExecutionResult(false, record.Info, syscalls.StandardOutput, ex.Message, $"Trap in ygg_init: {ex.Message}");
            } catch (WasmExitException ex) {
                record.AccumulatedInstructions += interpreter.TotalInstructionsExecuted;
                record.Info = record.Info with {
                    State = ProcessState.Exited,
                    ExitCode = ex.ExitCode,
                    ExitedUtc = _clock.GetUtcNow(),
                    InstructionsExecuted = record.AccumulatedInstructions,
                    LinearMemoryBytes = instance.Memory.Length,
                    LastStatusMessage = ex.Message,
                };
                return new ProcessExecutionResult(true, record.Info, syscalls.StandardOutput, syscalls.StandardError, ex.Message);
            }
        }

        string title = syscalls.RequestedGui ? syscalls.RequestedTitle : name;
        WasmAppDescriptor desc = new(
            record.Info.Pid,
            title,
            syscalls.RequestedWidth,
            syscalls.RequestedHeight,
            client
        );

        int windowId = _windowManager.OpenApp(desc);
        record.Info = record.Info with {
            WindowId = windowId,
            InstructionsExecuted = record.AccumulatedInstructions,
            LinearMemoryBytes = instance.Memory.Length,
            LastStatusMessage = $"Running in window #{windowId}.",
        };
        _log?.Info(LogSource, $"Launched GUI WASM PID {record.Info.Pid} ({name}) in window #{windowId}.");
        return new ProcessExecutionResult(
            true,
            record.Info,
            syscalls.StandardOutput,
            syscalls.StandardError,
            $"Launched GUI app '{title}' (PID {record.Info.Pid}, Window #{windowId})."
        );
    }

    private ProcessExecutionResult LaunchConsoleModule(
        ProcessRecord record,
        WasmInstance instance,
        WasmInterpreter interpreter,
        WasmSyscallContext syscalls,
        ProcessStartRequest request
    ) {
        int entryFuncIndex;
        if (!instance.TryFindExportedFunction("_start", out entryFuncIndex)
            && !instance.TryFindExportedFunction("main", out entryFuncIndex)) {
            if (instance.Module.StartFunctionIndex is int startIdx) {
                entryFuncIndex = startIdx;
            } else {
                record.Info = record.Info with {
                    State = ProcessState.Trapped,
                    ExitCode = -1,
                    ExitedUtc = _clock.GetUtcNow(),
                    LastStatusMessage = "No '_start', 'main', or start function exported.",
                };
                return new ProcessExecutionResult(false, record.Info, string.Empty, "Missing entry point.", record.Info.LastStatusMessage);
            }
        }

        int exitCode = 0;
        ProcessState finalState = ProcessState.Exited;
        string statusMessage;

        try {
            WasmFuncType entryType = instance.GetFunctionType(entryFuncIndex);
            WasmValue[] entryArgs = entryType.ParamTypes.Length == 2
                ? new[] { WasmValue.FromI32(request.Arguments.Length), WasmValue.FromI32(0) }
                : Array.Empty<WasmValue>();
            WasmValue[] results = interpreter.Invoke(instance, entryFuncIndex, entryArgs, Math.Max(1000, request.MaxFuel));
            if (results.Length > 0 && results[0].Type == WasmValType.I32) {
                exitCode = results[0].AsI32();
            }
            statusMessage = $"Exited with code {exitCode}.";
        } catch (WasmExitException ex) {
            exitCode = ex.ExitCode;
            finalState = ProcessState.Exited;
            statusMessage = $"Exited with code {exitCode}.";
        } catch (WasmTrapException ex) {
            exitCode = -1;
            finalState = ProcessState.Trapped;
            statusMessage = $"Runtime trap: {ex.Message}";
            _log?.Warning(LogSource, $"PID {record.Info.Pid} ({record.Info.Name}) trapped: {ex.Message}");
        }

        record.AccumulatedInstructions += interpreter.TotalInstructionsExecuted;
        record.Info = record.Info with {
            State = finalState,
            ExitCode = exitCode,
            ExitedUtc = _clock.GetUtcNow(),
            InstructionsExecuted = record.AccumulatedInstructions,
            LinearMemoryBytes = instance.Memory.Length,
            LastStatusMessage = statusMessage,
        };

        string stderr = syscalls.StandardError;
        if (finalState == ProcessState.Trapped && stderr.Length == 0) {
            stderr = statusMessage + "\n";
        }

        _log?.Info(LogSource, $"PID {record.Info.Pid} ({record.Info.Name}) {statusMessage} ({record.AccumulatedInstructions} insns).");
        return new ProcessExecutionResult(
            finalState == ProcessState.Exited,
            record.Info,
            syscalls.StandardOutput,
            stderr,
            statusMessage
        );
    }

    private ProcessRecord TrackProcess(ProcessInfo info) {
        if (_processes.Count >= MaxProcessEntries) {
            for (int i = 0; i < _processes.Count; i++) {
                if (_processes[i].Info.State != ProcessState.Running) {
                    _processes.RemoveAt(i);
                    break;
                }
            }
        }
        ProcessRecord rec = new(info);
        _processes.Add(rec);
        return rec;
    }

    private ProcessExecutionResult FailResult(string path, string message) {
        DateTime now = _clock.GetUtcNow();
        ProcessInfo info = new(
            -1,
            ExtractFileName(path),
            path,
            "None",
            ProcessKind.Console,
            ProcessState.Trapped,
            -1,
            now,
            now,
            null,
            0,
            0,
            message
        );
        _log?.Warning(LogSource, message);
        return new ProcessExecutionResult(false, info, string.Empty, message + "\n", message);
    }

    private ProcessExecutionResult LaunchWin32Pe32Plus(
        string path,
        string name,
        byte[] binary,
        ProcessStartRequest request
    ) {
        ushort subsystem = Pe32PlusLoader.PeekSubsystem(binary);
        bool isGuiSubsystem = subsystem == 2;

        // Delegate CUI console .exe launches to PowerShell terminal when requested (e.g. from File Explorer)
        // so exactly one PID is created and output appears inside a real terminal window.
        if (!isGuiSubsystem && request.SpawnConsoleHost && _consoleHostLauncher is not null) {
            string commandLine = BuildTerminalRunCommand(path, request.Arguments);
            int beforeCount = _processes.Count;
            int? termWinId = _consoleHostLauncher.LaunchCommandInTerminal(commandLine, request.WorkingDirectory, name);
            if (termWinId is int winId) {
                ProcessRecord? spawned = null;
                for (int i = _processes.Count - 1; i >= beforeCount; i--) {
                    if (string.Equals(_processes[i].Info.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)) {
                        spawned = _processes[i];
                        break;
                    }
                }
                if (spawned is not null) {
                    spawned.Info = spawned.Info with { WindowId = winId };
                    string okMsg = $"Launched '{name}' in PowerShell (PID {spawned.Info.Pid}, Window #{winId}).";
                    _log?.Info(LogSource, okMsg);
                    return new ProcessExecutionResult(true, spawned.Info, string.Empty, string.Empty, okMsg);
                }

                DateTime now = _clock.GetUtcNow();
                ProcessInfo pending = new(
                    -1,
                    name,
                    path,
                    "Windows PE32+",
                    ProcessKind.Console,
                    ProcessState.Running,
                    0,
                    now,
                    null,
                    winId,
                    0,
                    0,
                    $"Launched in PowerShell (Window #{winId})."
                );
                return new ProcessExecutionResult(true, pending, string.Empty, string.Empty, $"Launched '{name}' in PowerShell (Window #{winId}).");
            }
        }

        Pe32PlusImage image;
        try {
            image = Pe32PlusLoader.Load(binary);
        } catch (Win32TrapException ex) {
            return FailResult(path, $"PE32+ load error: {ex.Message}");
        }

        int pid = _nextPid++;
        DateTime startedUtc = _clock.GetUtcNow();
        ProcessInfo initialInfo = new(
            pid,
            name,
            path,
            "Windows PE32+",
            image.IsGuiSubsystem ? ProcessKind.Gui : ProcessKind.Console,
            ProcessState.Running,
            0,
            startedUtc,
            null,
            null,
            0,
            image.Memory.TotalAllocatedBytes,
            "Starting Win32 sandbox..."
        );
        ProcessRecord record = TrackProcess(initialInfo);

        string cmdLine = BuildTerminalRunCommand(path, request.Arguments);
        Win32SandboxEnvironment sandbox = new(
            pid,
            name,
            cmdLine,
            image.Memory,
            _fileSystem,
            _volumes,
            _clock,
            _windowManager,
            request.AllowGui,
            (newState, code, msg) => {
                record.Info = record.Info with {
                    State = record.Info.State == ProcessState.Terminated ? ProcessState.Terminated : newState,
                    ExitCode = code,
                    ExitedUtc = _clock.GetUtcNow(),
                    LastStatusMessage = msg,
                };
            },
            image
        );

        X64CpuEmulator cpu = new();
        sandbox.AttachCpu(cpu);
        int exitCode = 0;
        ProcessState finalState = ProcessState.Exited;
        string statusMessage;

        try {
            exitCode = cpu.Run(image.Memory, image.EntryPointVa, image.Memory.InitialRsp, sandbox, pushReturnSentinel: true, Math.Max(1000, request.MaxFuel));
            statusMessage = sandbox.OpenedWindowId is int winId
                ? $"Running GUI dialog in window #{winId}."
                : $"Exited with code {exitCode}.";
            if (sandbox.OpenedWindowId.HasValue) {
                finalState = ProcessState.Running;
            }
        } catch (X64TrapException ex) {
            exitCode = -1;
            finalState = ProcessState.Trapped;
            statusMessage = $"Win32 trap: {ex.Message}";
            _log?.Warning(LogSource, $"PID {pid} ({name}) trapped: {ex.Message}");
        }

        record.AccumulatedInstructions = cpu.InstructionsExecuted;
        record.Info = record.Info with {
            Kind = sandbox.OpenedWindowId.HasValue ? ProcessKind.Gui : record.Info.Kind,
            State = finalState,
            ExitCode = exitCode,
            ExitedUtc = finalState == ProcessState.Running ? null : _clock.GetUtcNow(),
            WindowId = sandbox.OpenedWindowId,
            InstructionsExecuted = cpu.InstructionsExecuted,
            LinearMemoryBytes = image.Memory.TotalAllocatedBytes,
            LastStatusMessage = statusMessage,
        };

        string stderr = sandbox.StandardError;
        if (finalState == ProcessState.Trapped && stderr.Length == 0) {
            stderr = statusMessage + "\n";
        }

        _log?.Info(LogSource, $"PID {pid} ({name}) [Win32] {statusMessage} ({cpu.InstructionsExecuted} insns).");
        return new ProcessExecutionResult(
            finalState == ProcessState.Exited || finalState == ProcessState.Running,
            record.Info,
            sandbox.StandardOutput,
            stderr,
            statusMessage
        );
    }

    private ProcessExecutionResult LaunchLinuxElf64(
        string path,
        string name,
        byte[] binary,
        ProcessStartRequest request
    ) {
        if (request.SpawnConsoleHost && _consoleHostLauncher is not null) {
            string commandLine = BuildTerminalRunCommand(path, request.Arguments);
            int beforeCount = _processes.Count;
            int? termWinId = _consoleHostLauncher.LaunchCommandInTerminal(commandLine, request.WorkingDirectory, name);
            if (termWinId is int winId) {
                ProcessRecord? spawned = null;
                for (int i = _processes.Count - 1; i >= beforeCount; i--) {
                    if (string.Equals(_processes[i].Info.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)) {
                        spawned = _processes[i];
                        break;
                    }
                }
                if (spawned is not null) {
                    spawned.Info = spawned.Info with { WindowId = winId };
                    string okMsg = $"Launched '{name}' in PowerShell (PID {spawned.Info.Pid}, Window #{winId}).";
                    _log?.Info(LogSource, okMsg);
                    return new ProcessExecutionResult(true, spawned.Info, string.Empty, string.Empty, okMsg);
                }

                DateTime now = _clock.GetUtcNow();
                ProcessInfo pending = new(
                    -1,
                    name,
                    path,
                    "Linux ELF64",
                    ProcessKind.Console,
                    ProcessState.Running,
                    0,
                    now,
                    null,
                    winId,
                    0,
                    0,
                    $"Launched in PowerShell (Window #{winId})."
                );
                return new ProcessExecutionResult(true, pending, string.Empty, string.Empty, $"Launched '{name}' in PowerShell (Window #{winId}).");
            }
        }

        Elf64Image image;
        try {
            image = Elf64Loader.Load(binary, path, request.Arguments);
        } catch (X64TrapException ex) {
            return FailResult(path, $"ELF64 load error: {ex.Message}");
        }

        int pid = _nextPid++;
        DateTime startedUtc = _clock.GetUtcNow();
        ProcessInfo initialInfo = new(
            pid,
            name,
            path,
            "Linux ELF64",
            ProcessKind.Console,
            ProcessState.Running,
            0,
            startedUtc,
            null,
            null,
            0,
            image.Memory.TotalAllocatedBytes,
            "Starting Linux sandbox..."
        );
        ProcessRecord record = TrackProcess(initialInfo);

        LinuxSandboxEnvironment sandbox = new(
            pid,
            name,
            path,
            request.Arguments,
            image.Memory,
            _fileSystem,
            _volumes,
            _clock
        );

        X64CpuEmulator cpu = new();
        int exitCode = 0;
        ProcessState finalState = ProcessState.Exited;
        string statusMessage;

        try {
            exitCode = cpu.Run(image.Memory, image.EntryPointVa, image.InitialRsp, sandbox, pushReturnSentinel: false, Math.Max(1000, request.MaxFuel));
            statusMessage = $"Exited with code {exitCode}.";
        } catch (X64TrapException ex) {
            exitCode = -1;
            finalState = ProcessState.Trapped;
            statusMessage = $"Linux trap: {ex.Message}";
            _log?.Warning(LogSource, $"PID {pid} ({name}) trapped: {ex.Message}");
        }

        record.AccumulatedInstructions = cpu.InstructionsExecuted;
        record.Info = record.Info with {
            State = finalState,
            ExitCode = exitCode,
            ExitedUtc = _clock.GetUtcNow(),
            InstructionsExecuted = cpu.InstructionsExecuted,
            LinearMemoryBytes = image.Memory.TotalAllocatedBytes,
            LastStatusMessage = statusMessage,
        };

        string stderr = sandbox.StandardError;
        if (finalState == ProcessState.Trapped && stderr.Length == 0) {
            stderr = statusMessage + "\n";
        }

        _log?.Info(LogSource, $"PID {pid} ({name}) [Linux] {statusMessage} ({cpu.InstructionsExecuted} insns).");
        return new ProcessExecutionResult(
            finalState == ProcessState.Exited,
            record.Info,
            sandbox.StandardOutput,
            stderr,
            statusMessage
        );
    }

    private static bool ModuleExportsFunction(WasmModule module, string exportName) {
        for (int i = 0; i < module.Exports.Length; i++) {
            WasmExport exp = module.Exports[i];
            if (exp.Kind == WasmExportKind.Function && string.Equals(exp.Name, exportName, StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }

    private static string BuildTerminalRunCommand(string path, string[]? arguments) {
        string cmd = $"run \"{path}\"";
        if (arguments is not null) {
            for (int i = 0; i < arguments.Length; i++) {
                string arg = arguments[i];
                if (!string.IsNullOrEmpty(arg)) {
                    cmd += arg.IndexOf(' ') >= 0 ? $" \"{arg}\"" : $" {arg}";
                }
            }
        }
        return cmd;
    }

    private static string ExtractFileName(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return "unknown";
        }
        string normalized = path.Replace('/', '\\');
        int idx = normalized.LastIndexOf('\\');
        return idx >= 0 && idx + 1 < normalized.Length ? normalized.Substring(idx + 1) : normalized;
    }
}
