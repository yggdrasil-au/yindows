#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.FileExplorer;

public sealed class FileExplorerAppDescriptor : IAppDescriptor {
    private readonly ISystemVolumeService _volumes;
    private readonly IFileSystemService _fileSystem;
    private readonly IExecutableDispatcher? _executableDispatcher;
    private readonly IKernelLog? _log;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;
    private readonly IProcessManager? _processManager;

    public FileExplorerAppDescriptor(
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IExecutableDispatcher? executableDispatcher = null,
        IKernelLog? log = null,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null,
        IProcessManager? processManager = null
    ) {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _executableDispatcher = executableDispatcher;
        _log = log;
        _clipboard = clipboard;
        _contextMenu = contextMenu;
        _processManager = processManager;
    }

    public string AppId => "yggdrasil.fileexplorer";
    public string DisplayName => "File Explorer";
    public string Category => "Utilities";
    public bool AllowMultipleInstances => true;
    public int DefaultWidth => 960;
    public int DefaultHeight => 600;
    public int MinWidth => 620;
    public int MinHeight => 420;

    public IWindowClient CreateClient() {
        return new FileExplorerClient(
            _volumes,
            _fileSystem,
            _executableDispatcher,
            _log,
            _clipboard,
            _contextMenu,
            _processManager
        );
    }
}
