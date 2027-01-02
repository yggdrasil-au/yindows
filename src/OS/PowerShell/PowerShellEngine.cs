#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.PowerShell;

public sealed class PowerShellEngine : IPowerShellEngine {
    public const string EngineVersion = "7.4.0-yggdrasil";

    private readonly ISystemVolumeService _volumes;
    private readonly IFileSystemService _fileSystem;
    private readonly IRegistryService _registry;
    private readonly IAccountService _accounts;
    private readonly ISessionManager _sessionManager;
    private readonly ITimeService _time;
    private readonly IDisplayModeController _displayMode;
    private readonly IExecutableDispatcher _executableDispatcher;
    private readonly IWindowManager? _windowManager;
    private readonly IKernelLog _log;
    private readonly IBootEnvironmentService? _bootEnvironment;
    private readonly IProcessManager? _processManager;
    private readonly INetworkService? _network;

    public PowerShellEngine(
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IRegistryService registry,
        IAccountService accounts,
        ISessionManager sessionManager,
        ITimeService time,
        IDisplayModeController displayMode,
        IExecutableDispatcher executableDispatcher,
        IWindowManager? windowManager,
        IKernelLog log,
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _displayMode = displayMode ?? throw new ArgumentNullException(nameof(displayMode));
        _executableDispatcher = executableDispatcher ?? throw new ArgumentNullException(nameof(executableDispatcher));
        _windowManager = windowManager;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _bootEnvironment = bootEnvironment;
        _processManager = processManager;
        _network = network;
    }

    public string VersionString => EngineVersion;

    public IPowerShellSession CreateSession(string? initialLocation = null) {
        IReadOnlyList<string> mounted = _volumes.GetMountedDriveRoots();
        string startDir = !string.IsNullOrWhiteSpace(initialLocation)
            ? initialLocation
            : (_volumes.SystemDriveRoot ?? (mounted.Count > 0 ? mounted[0] : @"C:\"));

        return new PowerShellSession(
            VersionString,
            startDir,
            _volumes,
            _fileSystem,
            _registry,
            _accounts,
            _sessionManager,
            _time,
            _displayMode,
            _executableDispatcher,
            _windowManager,
            _log,
            _bootEnvironment,
            _processManager,
            _network
        );
    }
}
