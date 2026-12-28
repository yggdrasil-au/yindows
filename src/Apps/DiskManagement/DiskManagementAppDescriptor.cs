#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.DiskManagement;

public sealed class DiskManagementAppDescriptor : IAppDescriptor {
    public const string Id = "yggdrasil.diskmgmt";

    private readonly IDiskManagementService _diskMgmt;
    private readonly IAssetService _assets;
    private readonly ISystemVolumeService _volumes;
    private readonly IContextMenuService? _contextMenu;
    private readonly IKernelLog? _log;

    public DiskManagementAppDescriptor(
        IDiskManagementService diskMgmt,
        IAssetService assets,
        ISystemVolumeService volumes,
        IContextMenuService? contextMenu = null,
        IKernelLog? log = null
    ) {
        _diskMgmt = diskMgmt ?? throw new ArgumentNullException(nameof(diskMgmt));
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _contextMenu = contextMenu;
        _log = log;
    }

    public string AppId => Id;
    public string DisplayName => "Disk Management";
    public string Category => "System";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 980;
    public int DefaultHeight => 600;
    public int MinWidth => 740;
    public int MinHeight => 460;
    public bool ShowInStartMenu => true;
    public bool ShowOnDesktop => false;

    public IWindowClient CreateClient() {
        return new DiskManagementClient(_diskMgmt, _assets, _volumes, _contextMenu, _log);
    }
}
