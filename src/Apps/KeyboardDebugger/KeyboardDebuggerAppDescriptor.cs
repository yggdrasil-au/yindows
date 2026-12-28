#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.KeyboardDebugger;

public sealed class KeyboardDebuggerAppDescriptor : IAppDescriptor {
    public const string Id = "yggdrasil.keydebugger";

    private readonly IKeyDebugLogService _keyDebugLog;
    private readonly IKernelLog? _log;

    public KeyboardDebuggerAppDescriptor(
        IKeyDebugLogService keyDebugLog,
        IKernelLog? log = null
    ) {
        _keyDebugLog = keyDebugLog ?? throw new ArgumentNullException(nameof(keyDebugLog));
        _log = log;
    }

    public string AppId => Id;
    public string DisplayName => "Key Debugger";
    public string Category => "Diagnostics";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 960;
    public int DefaultHeight => 590;
    public int MinWidth => 720;
    public int MinHeight => 460;
    public bool ShowInStartMenu => true;
    public bool ShowOnDesktop => false;

    public IWindowClient CreateClient() {
        return new KeyboardDebuggerClient(_keyDebugLog, _log);
    }
}
