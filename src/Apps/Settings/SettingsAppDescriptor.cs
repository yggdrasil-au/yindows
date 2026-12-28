#nullable enable
using System;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Settings;

public sealed class SettingsAppDescriptor : IAppDescriptor {
    private readonly IDisplayModeController _displayMode;
    private readonly IRegistryService _registry;
    private readonly IAssetService _assets;
    private readonly ITimeService _time;
    private readonly IAccountService _accounts;
    private readonly ISessionManager _sessionManager;
    private readonly IKernelLog? _log;
    private readonly IUserVaultService? _vault;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;

    public SettingsAppDescriptor(
        IDisplayModeController displayMode,
        IRegistryService registry,
        IAssetService assets,
        ITimeService time,
        IAccountService accounts,
        ISessionManager sessionManager,
        IKernelLog? log = null,
        IUserVaultService? vault = null,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null
    ) {
        _displayMode = displayMode ?? throw new ArgumentNullException(nameof(displayMode));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _log = log;
        _vault = vault;
        _clipboard = clipboard;
        _contextMenu = contextMenu;
    }

    public string AppId => "yggdrasil.settings";
    public string DisplayName => "Settings";
    public string Category => "System";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 880;
    public int DefaultHeight => 560;
    public int MinWidth => 680;
    public int MinHeight => 460;

    public IWindowClient CreateClient() {
        return new SettingsClient(
            _displayMode,
            _registry,
            _assets,
            _time,
            _accounts,
            _sessionManager,
            _log,
            _vault,
            _clipboard,
            _contextMenu
        );
    }
}
