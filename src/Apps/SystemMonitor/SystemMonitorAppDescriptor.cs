#nullable enable
using System;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.SystemMonitor;

public sealed class SystemMonitorAppDescriptor : IAppDescriptor {
    private readonly IClock _clock;
    private readonly IKernelLog _log;
    private readonly ISystemVolumeService _volumes;
    private readonly IDisplayModeController _displayMode;
    private readonly ISessionManager _sessionManager;
    private readonly IRegistryService _registry;
    private readonly IWindowManager _windowManager;
    private readonly IBootEnvironmentService? _bootEnvironment;
    private readonly IProcessManager? _processManager;
    private readonly INetworkService? _network;

    public SystemMonitorAppDescriptor(
        IClock clock,
        IKernelLog log,
        ISystemVolumeService volumes,
        IDisplayModeController displayMode,
        ISessionManager sessionManager,
        IRegistryService registry,
        IWindowManager windowManager,
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _displayMode = displayMode ?? throw new ArgumentNullException(nameof(displayMode));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _bootEnvironment = bootEnvironment;
        _processManager = processManager;
        _network = network;
    }

    public string AppId => "yggdrasil.sysmon";
    public string DisplayName => "System Monitor";
    public string Category => "System";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 860;
    public int DefaultHeight => 540;
    public int MinWidth => 640;
    public int MinHeight => 420;

    public IWindowClient CreateClient() {
        return new SystemMonitorClient(
            _clock,
            _log,
            _volumes,
            _displayMode,
            _sessionManager,
            _registry,
            _windowManager,
            _bootEnvironment,
            _processManager,
            _network
        );
    }
}
