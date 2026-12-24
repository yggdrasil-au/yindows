#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Installer;

/// <summary>
/// App descriptor for the Live OS Installer. Appears only as a desktop icon during Live Boot mode
/// and is intentionally omitted from the Start Menu.
/// </summary>
public sealed class InstallerAppDescriptor : IAppDescriptor {
    private readonly IOsInstallerService _installer;
    private readonly IBootEnvironmentService _bootEnvironment;
    private readonly ITimeService _timeService;
    private readonly IPowerService? _powerService;
    private readonly IKernelLog? _log;

    public InstallerAppDescriptor(
        IOsInstallerService installer,
        IBootEnvironmentService bootEnvironment,
        ITimeService timeService,
        IPowerService? powerService = null,
        IKernelLog? log = null
    ) {
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _bootEnvironment = bootEnvironment ?? throw new ArgumentNullException(nameof(bootEnvironment));
        _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
        _powerService = powerService;
        _log = log;
    }

    public string AppId => "yggdrasil.installer";
    public string DisplayName => "Install Yggdrasil OS";
    public string Category => "System";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 740;
    public int DefaultHeight => 540;
    public int MinWidth => 580;
    public int MinHeight => 420;
    public bool ShowInStartMenu => false;
    public bool ShowOnDesktop => _bootEnvironment.GetInfo().IsLiveBootMedia;

    public IWindowClient CreateClient() {
        return new InstallerClient(_installer, _bootEnvironment, _timeService, _powerService, _log);
    }
}
