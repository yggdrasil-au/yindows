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
        public ProcessRecord(ProcessInfo info, IHandleTable handleTable) {
            Info = info;
            HandleTable = handleTable;
        }
        public ProcessInfo Info { get; set; }
        public long AccumulatedInstructions { get; set; }
        public IHandleTable HandleTable { get; }
        public IAddressSpace? AddressSpace { get; set; }
        public IExecutionSession? Session { get; set; }
        public Action? OnReclaim { get; set; }
        public Func<ExecutionStepOutcome, ProcessExecutionResult>? CompleteCooperative { get; set; }
        public bool IsCooperative { get; set; }
        public bool ResourcesReclaimed { get; private set; }
        public int ReclaimCount { get; private set; }

        public void ReclaimResources() {
            if (ResourcesReclaimed) {
                return;
            }
            ResourcesReclaimed = true;
            ReclaimCount++;
            OnReclaim?.Invoke();
            OnReclaim = null;
            HandleTable.CloseAll();
            Session?.Dispose();
            Session = null;
            AddressSpace?.Dispose();
            AddressSpace = null;
            IsCooperative = false;
            CompleteCooperative = null;
        }
    }

    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly IExecutableFormatDetector _detector;
    private readonly IWindowManager? _windowManager;
    private readonly IKernelLog? _log;
    private readonly IX64ExecutionBackend _x64Backend;
    private IConsoleHostLauncher? _consoleHostLauncher;
    private readonly List<ProcessRecord> _processes = new();
    private int _nextPid = 100;
    private int? _pendingDelegatedPid;
    private string? _pendingDelegatedPath;

    public ProcessManager(
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock,
        IExecutableFormatDetector detector,
        IWindowManager? windowManager = null,
        IKernelLog? log = null,
        IConsoleHostLauncher? consoleHostLauncher = null,
        IX64ExecutionBackend? x64Backend = null
    ) {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _windowManager = windowManager;
        _log = log;
        _consoleHostLauncher = consoleHostLauncher;
        _x64Backend = x64Backend ?? new SoftwareX64ExecutionBackend();
        ActiveX64BackendInfo = new ExecutionBackendInfo(
            _x64Backend.IsHardwareIsolated ? ExecutionBackendKind.NativeRing3X64 : ExecutionBackendKind.SoftwareX64,
            _x64Backend.Name,
            _x64Backend.IsHardwareIsolated,
            true,
            _x64Backend.IsHardwareIsolated
                ? "Hardware Ring-3 execution backend active."
                : "Pure-managed fuel-limited x86-64 software backend active."
        );
    }

    public ExecutionBackendInfo ActiveX64BackendInfo { get; }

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

    public bool HasRunningCooperativeProcesses {
        get {
            for (int i = 0; i < _processes.Count; i++) {
                if (_processes[i].IsCooperative && _processes[i].Info.State == ProcessState.Running) {
                    return true;
                }
            }
            return false;
        }
    }

    public int GetProcessHandleCount(int pid) {
        ProcessRecord? rec = FindRecord(pid);
        return rec is null ? 0 : rec.HandleTable.Count;
    }

    internal int GetProcessReclaimCount(int pid) {
        ProcessRecord? rec = FindRecord(pid);
        return rec is null ? 0 : rec.ReclaimCount;
    }

    internal bool TryRegisterProcessForTest(ProcessInfo info, out int pid) {
        pid = info.Pid;
        if (!HasCapacityForProcess()) {
            return false;
        }
        ProcessRecord? rec = TryTrackProcess(info, new ProcessHandleTable());
        if (rec is null) {
            return false;
        }
        if (info.Pid >= _nextPid) {
            _nextPid = info.Pid + 1;
        }
        return true;
    }

    public int PumpRunningProcesses(int instructionsPerSlice = 50_000) {
        int slice = Math.Max(100, instructionsPerSlice);
        int pumped = 0;
        for (int i = 0; i < _processes.Count; i++) {
            ProcessRecord rec = _processes[i];
            if (!rec.IsCooperative || rec.Info.State != ProcessState.Running || rec.Session is null) {
                continue;
            }
            pumped++;
            ExecutionStepOutcome step = rec.Session.Step(slice);
            rec.AccumulatedInstructions = step.TotalInstructions;
            if (step.Status == ExecutionStepStatus.Running) {
                rec.Info = rec.Info with {
                    InstructionsExecuted = step.TotalInstructions,
                    LinearMemoryBytes = rec.AddressSpace?.TotalMappedBytes ?? rec.Info.LinearMemoryBytes,
                };
                continue;
            }

            if (rec.CompleteCooperative is not null) {
                rec.CompleteCooperative(step);
            } else {
                rec.ReclaimResources();
            }
        }
        return pumped;
    }

    private ProcessRecord? FindRecord(int pid) {
        for (int i = 0; i < _processes.Count; i++) {
            if (_processes[i].Info.Pid == pid) {
                return _processes[i];
            }
        }
        return null;
    }

    public ProcessInfo? GetProcess(int pid) {
        return FindRecord(pid)?.Info;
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
        if (!isGuiModule && TryDelegateToConsoleHost(path, name, "WebAssembly (WASM)", request, out ProcessExecutionResult delegated)) {
            return delegated;
        }

        if (!HasCapacityForProcess()) {
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }

        int pid = ConsumeOrAllocatePid(path);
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
        ProcessRecord? record = TryTrackProcess(initialInfo, new ProcessHandleTable());
        if (record is null) {
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }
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
            rec.Session?.Cancel("Terminated by user.");
            if (rec.Info.WindowId is int winId) {
                _windowManager?.CloseWindow(winId);
            }
            rec.Info = rec.Info with {
                State = ProcessState.Terminated,
                ExitedUtc = _clock.GetUtcNow(),
                LastStatusMessage = "Terminated by user.",
            };
            rec.ReclaimResources();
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
                _processes[i].ReclaimResources();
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
        record.ReclaimResources();
        return new ProcessExecutionResult(
            finalState == ProcessState.Exited,
            record.Info,
            syscalls.StandardOutput,
            stderr,
            statusMessage
        );
    }

    private bool HasCapacityForProcess() {
        if (_processes.Count < MaxProcessEntries) {
            return true;
        }
        for (int i = 0; i < _processes.Count; i++) {
            if (_processes[i].Info.State != ProcessState.Running) {
                return true;
            }
        }
        return false;
    }

    private int ConsumeOrAllocatePid(string path) {
        if (_pendingDelegatedPid is int reserved
            && string.Equals(_pendingDelegatedPath, path, StringComparison.OrdinalIgnoreCase)) {
            _pendingDelegatedPid = null;
            _pendingDelegatedPath = null;
            return reserved;
        }
        return _nextPid++;
    }

    private ProcessRecord? TryTrackProcess(ProcessInfo info, IHandleTable handleTable) {
        if (_processes.Count >= MaxProcessEntries) {
            bool evicted = false;
            for (int i = 0; i < _processes.Count; i++) {
                if (_processes[i].Info.State != ProcessState.Running) {
                    _processes[i].ReclaimResources();
                    _processes.RemoveAt(i);
                    evicted = true;
                    break;
                }
            }
            if (!evicted) {
                return null;
            }
        }
        ProcessRecord rec = new(info, handleTable);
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
        if (!isGuiSubsystem && TryDelegateToConsoleHost(path, name, "Windows PE32+", request, out ProcessExecutionResult delegated)) {
            return delegated;
        }

        if (!HasCapacityForProcess()) {
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }

        Pe32PlusImage image;
        try {
            image = Pe32PlusLoader.Load(binary);
        } catch (Win32TrapException ex) {
            return FailResult(path, $"PE32+ load error: {ex.Message}");
        }

        int pid = ConsumeOrAllocatePid(path);
        DateTime startedUtc = _clock.GetUtcNow();
        ProcessHandleTable handleTable = new();
        X64SoftwareAddressSpace addressSpace = new(image.Memory);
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
            addressSpace.TotalMappedBytes,
            "Starting Win32 sandbox..."
        );
        ProcessRecord? record = TryTrackProcess(initialInfo, handleTable);
        if (record is null) {
            addressSpace.Dispose();
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }
        record.AddressSpace = addressSpace;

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
                record.ReclaimResources();
            },
            image,
            handleTable
        );
        record.OnReclaim = sandbox.CloseAllResources;

        ExecutionSessionRequest execRequest = new(
            image.EntryPointVa,
            image.Memory.InitialRsp,
            PushReturnSentinel: true,
            MaxInstructions: Math.Max(1000, request.MaxFuel)
        );
        IExecutionSession session = _x64Backend.CreateSession(addressSpace, execRequest, sandbox);
        record.Session = session;
        sandbox.AttachCallbackInvoker(session);

        ProcessExecutionResult FinalizeWin32(ExecutionStepOutcome step) {
            ProcessState finalState;
            string statusMessage;
            if (step.Status == ExecutionStepStatus.Trapped) {
                finalState = ProcessState.Trapped;
                statusMessage = $"Win32 trap: {step.TrapReason}";
                _log?.Warning(LogSource, $"PID {pid} ({name}) trapped: {step.TrapReason}");
            } else if (step.Status == ExecutionStepStatus.Cancelled) {
                finalState = ProcessState.Terminated;
                statusMessage = step.TrapReason ?? "Terminated by user.";
            } else if (sandbox.OpenedWindowId is int winId) {
                finalState = ProcessState.Running;
                statusMessage = $"Running GUI dialog in window #{winId}.";
            } else {
                finalState = ProcessState.Exited;
                statusMessage = $"Exited with code {step.ExitCode}.";
            }

            record.AccumulatedInstructions = step.TotalInstructions;
            record.Info = record.Info with {
                Kind = sandbox.OpenedWindowId.HasValue ? ProcessKind.Gui : record.Info.Kind,
                State = finalState,
                ExitCode = step.ExitCode,
                ExitedUtc = finalState == ProcessState.Running ? null : _clock.GetUtcNow(),
                WindowId = sandbox.OpenedWindowId,
                InstructionsExecuted = step.TotalInstructions,
                LinearMemoryBytes = addressSpace.TotalMappedBytes,
                LastStatusMessage = statusMessage,
            };

            string stderr = sandbox.StandardError;
            if (finalState == ProcessState.Trapped && stderr.Length == 0) {
                stderr = statusMessage + "\n";
            }

            string stdout = sandbox.StandardOutput;
            if (finalState != ProcessState.Running) {
                record.ReclaimResources();
            } else {
                record.IsCooperative = false;
            }

            _log?.Info(LogSource, $"PID {pid} ({name}) [Win32/{_x64Backend.Name}] {statusMessage} ({step.TotalInstructions} insns).");
            return new ProcessExecutionResult(
                finalState == ProcessState.Exited || finalState == ProcessState.Running,
                record.Info,
                stdout,
                stderr,
                statusMessage
            );
        }

        if (request.RunCooperatively) {
            record.IsCooperative = true;
            record.CompleteCooperative = FinalizeWin32;
            record.Info = record.Info with { LastStatusMessage = "Running cooperatively..." };
            return new ProcessExecutionResult(true, record.Info, string.Empty, string.Empty, "Running cooperatively.");
        }

        ExecutionStepOutcome outcome;
        while (true) {
            outcome = session.Step(50_000);
            if (outcome.Status != ExecutionStepStatus.Running) {
                break;
            }
        }
        return FinalizeWin32(outcome);
    }

    private ProcessExecutionResult LaunchLinuxElf64(
        string path,
        string name,
        byte[] binary,
        ProcessStartRequest request
    ) {
        if (TryDelegateToConsoleHost(path, name, "Linux ELF64", request, out ProcessExecutionResult delegated)) {
            return delegated;
        }

        if (!HasCapacityForProcess()) {
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }

        Elf64Image image;
        try {
            image = Elf64Loader.Load(binary, path, request.Arguments);
        } catch (X64TrapException ex) {
            return FailResult(path, $"ELF64 load error: {ex.Message}");
        }

        int pid = ConsumeOrAllocatePid(path);
        DateTime startedUtc = _clock.GetUtcNow();
        ProcessHandleTable handleTable = new();
        X64SoftwareAddressSpace addressSpace = new(image.Memory);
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
            addressSpace.TotalMappedBytes,
            "Starting Linux sandbox..."
        );
        ProcessRecord? record = TryTrackProcess(initialInfo, handleTable);
        if (record is null) {
            addressSpace.Dispose();
            return FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
        }
        record.AddressSpace = addressSpace;

        LinuxSandboxEnvironment sandbox = new(
            pid,
            name,
            path,
            request.Arguments,
            image.Memory,
            _fileSystem,
            _volumes,
            _clock,
            handleTable
        );
        record.OnReclaim = sandbox.CloseAllResources;

        ExecutionSessionRequest execRequest = new(
            image.EntryPointVa,
            image.InitialRsp,
            PushReturnSentinel: false,
            MaxInstructions: Math.Max(1000, request.MaxFuel)
        );
        IExecutionSession session = _x64Backend.CreateSession(addressSpace, execRequest, sandbox);
        record.Session = session;

        ProcessExecutionResult FinalizeLinux(ExecutionStepOutcome step) {
            ProcessState finalState;
            string statusMessage;
            if (step.Status == ExecutionStepStatus.Trapped) {
                finalState = ProcessState.Trapped;
                statusMessage = $"Linux trap: {step.TrapReason}";
                _log?.Warning(LogSource, $"PID {pid} ({name}) trapped: {step.TrapReason}");
            } else if (step.Status == ExecutionStepStatus.Cancelled) {
                finalState = ProcessState.Terminated;
                statusMessage = step.TrapReason ?? "Terminated by user.";
            } else {
                finalState = ProcessState.Exited;
                statusMessage = $"Exited with code {step.ExitCode}.";
            }

            record.AccumulatedInstructions = step.TotalInstructions;
            record.Info = record.Info with {
                State = finalState,
                ExitCode = step.ExitCode,
                ExitedUtc = _clock.GetUtcNow(),
                InstructionsExecuted = step.TotalInstructions,
                LinearMemoryBytes = addressSpace.TotalMappedBytes,
                LastStatusMessage = statusMessage,
            };

            string stderr = sandbox.StandardError;
            if (finalState == ProcessState.Trapped && stderr.Length == 0) {
                stderr = statusMessage + "\n";
            }
            string stdout = sandbox.StandardOutput;
            record.ReclaimResources();

            _log?.Info(LogSource, $"PID {pid} ({name}) [Linux/{_x64Backend.Name}] {statusMessage} ({step.TotalInstructions} insns).");
            return new ProcessExecutionResult(
                finalState == ProcessState.Exited,
                record.Info,
                stdout,
                stderr,
                statusMessage
            );
        }

        if (request.RunCooperatively) {
            record.IsCooperative = true;
            record.CompleteCooperative = FinalizeLinux;
            record.Info = record.Info with { LastStatusMessage = "Running cooperatively..." };
            return new ProcessExecutionResult(true, record.Info, string.Empty, string.Empty, "Running cooperatively.");
        }

        ExecutionStepOutcome outcome;
        while (true) {
            outcome = session.Step(50_000);
            if (outcome.Status != ExecutionStepStatus.Running) {
                break;
            }
        }
        return FinalizeLinux(outcome);
    }

    private bool TryDelegateToConsoleHost(
        string path,
        string name,
        string personalityName,
        ProcessStartRequest request,
        out ProcessExecutionResult result
    ) {
        if (!request.SpawnConsoleHost || _consoleHostLauncher is null) {
            result = default!;
            return false;
        }

        if (!HasCapacityForProcess()) {
            result = FailResult(path, $"Process table limit reached ({MaxProcessEntries} active processes).");
            return true;
        }

        string commandLine = BuildTerminalRunCommand(path, request.Arguments);
        int reservedPid = _nextPid++;
        int? previousPid = _pendingDelegatedPid;
        string? previousPath = _pendingDelegatedPath;
        _pendingDelegatedPid = reservedPid;
        _pendingDelegatedPath = path;

        int? termWinId;
        try {
            termWinId = _consoleHostLauncher.LaunchCommandInTerminal(commandLine, request.WorkingDirectory, name);
        } finally {
            _pendingDelegatedPid = previousPid;
            _pendingDelegatedPath = previousPath;
        }

        if (termWinId is not int winId) {
            result = default!;
            return false;
        }

        ProcessRecord? spawned = FindRecord(reservedPid);
        if (spawned is not null) {
            spawned.Info = spawned.Info with { WindowId = winId };
            string okMsg = $"Launched '{name}' in PowerShell (PID {spawned.Info.Pid}, Window #{winId}).";
            _log?.Info(LogSource, okMsg);
            result = new ProcessExecutionResult(true, spawned.Info, string.Empty, string.Empty, okMsg);
            return true;
        }

        DateTime now = _clock.GetUtcNow();
        ProcessInfo pending = new(
            reservedPid,
            name,
            path,
            personalityName,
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
        result = new ProcessExecutionResult(true, pending, string.Empty, string.Empty, $"Launched '{name}' in PowerShell (Window #{winId}).");
        return true;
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
