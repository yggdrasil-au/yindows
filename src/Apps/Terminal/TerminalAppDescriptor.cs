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

/// <summary>
/// Opens a dedicated PowerShell terminal window and immediately executes an initial command line.
/// Used when File Explorer launches console-mode executables (.wasm).
/// </summary>
public sealed class TerminalConsoleHostLauncher : IConsoleHostLauncher {
    private sealed class CommandTerminalDescriptor : IAppDescriptor {
        private readonly IPowerShellEngine _engine;
        private readonly IKernelLog _log;
        private readonly IClipboardService? _clipboard;
        private readonly IContextMenuService? _contextMenu;
        private readonly string? _workingDirectory;
        private readonly string _commandLine;
        private readonly string? _title;

        public CommandTerminalDescriptor(
            IPowerShellEngine engine,
            IKernelLog log,
            IClipboardService? clipboard,
            IContextMenuService? contextMenu,
            string? workingDirectory,
            string commandLine,
            string? title
        ) {
            _engine = engine;
            _log = log;
            _clipboard = clipboard;
            _contextMenu = contextMenu;
            _workingDirectory = workingDirectory;
            _commandLine = commandLine;
            _title = title;
        }

        public string AppId => "yggdrasil.terminal";
        public string DisplayName => string.IsNullOrWhiteSpace(_title) ? "PowerShell" : $"PowerShell - {_title}";
        public string Category => "Utilities";
        public bool AllowMultipleInstances => true;
        public int DefaultWidth => 860;
        public int DefaultHeight => 520;
        public int MinWidth => 560;
        public int MinHeight => 360;
        public bool ShowInStartMenu => false;
        public bool ShowOnDesktop => false;

        public IWindowClient CreateClient() {
            return new TerminalClient(_engine, _log, _clipboard, _contextMenu, _workingDirectory, _commandLine, _title);
        }
    }

    private readonly IWindowManager _windowManager;
    private readonly IPowerShellEngine _engine;
    private readonly IKernelLog _log;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;

    public TerminalConsoleHostLauncher(
        IWindowManager windowManager,
        IPowerShellEngine engine,
        IKernelLog log,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null
    ) {
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _clipboard = clipboard;
        _contextMenu = contextMenu;
    }

    public int? LaunchCommandInTerminal(string commandLine, string? workingDirectory = null, string? title = null) {
        if (string.IsNullOrWhiteSpace(commandLine)) {
            return null;
        }
        CommandTerminalDescriptor desc = new(
            _engine,
            _log,
            _clipboard,
            _contextMenu,
            workingDirectory,
            commandLine,
            title
        );
        return _windowManager.OpenApp(desc);
    }
}
