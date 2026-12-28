#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Terminal;

public sealed class TerminalAppDescriptor : IAppDescriptor {
    private readonly IPowerShellEngine _engine;
    private readonly IKernelLog _log;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;

    public TerminalAppDescriptor(
        IPowerShellEngine engine,
        IKernelLog log,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null
    ) {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _clipboard = clipboard;
        _contextMenu = contextMenu;
    }

    public string AppId => "yggdrasil.terminal";
    public string DisplayName => "PowerShell";
    public string Category => "Utilities";
    public bool AllowMultipleInstances => true;
    public int DefaultWidth => 860;
    public int DefaultHeight => 520;
    public int MinWidth => 560;
    public int MinHeight => 360;

    public IWindowClient CreateClient() {
        return new TerminalClient(_engine, _log, _clipboard, _contextMenu);
    }
}
