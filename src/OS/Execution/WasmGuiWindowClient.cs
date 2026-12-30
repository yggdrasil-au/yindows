#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution.Wasm;

namespace yggdrasilKernel.OS.Execution;

public sealed class WasmAppDescriptor : IAppDescriptor {
    private readonly int _pid;
    private readonly string _displayName;
    private readonly int _defaultWidth;
    private readonly int _defaultHeight;
    private readonly WasmGuiWindowClient _client;

    public WasmAppDescriptor(
        int pid,
        string displayName,
        int defaultWidth,
        int defaultHeight,
        WasmGuiWindowClient client
    ) {
        _pid = pid;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? $"WASM #{pid}" : displayName;
        _defaultWidth = Math.Clamp(defaultWidth, 240, 1280);
        _defaultHeight = Math.Clamp(defaultHeight, 160, 800);
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string AppId => $"yggdrasil.wasm.{_pid}";
    public string DisplayName => _displayName;
    public string Category => "WebAssembly";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => _defaultWidth;
    public int DefaultHeight => _defaultHeight;
    public int MinWidth => 220;
    public int MinHeight => 140;
    public bool ShowInStartMenu => false;
    public bool ShowOnDesktop => false;

    public IWindowClient CreateClient() => _client;
}

/// <summary>
/// Hosts a sandboxed WebAssembly 1.0 GUI application inside a normal YggdrasilOS window,
/// invoking exported ygg_init, ygg_update(dtMs), and ygg_render() with strict per-frame fuel caps.
/// </summary>
public sealed class WasmGuiWindowClient : IWindowClient {
    private const int InitFuelBudget = 1_000_000;
    private const int PerFrameFuelBudget = 500_000;

    private readonly int _pid;
    private readonly string _moduleName;
    private readonly WasmInstance _instance;
    private readonly WasmInterpreter _interpreter;
    private readonly WasmSyscallContext _syscalls;
    private readonly Action<long, int, ProcessState, int, string> _onTelemetry;
    private readonly IKernelLog? _log;

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private DateTime _lastFrameTime = DateTime.MinValue;
    private bool _trapped;
    private bool _exited;
    private bool _initRan;
    private string _trapReason = string.Empty;

    private readonly bool _hasInit;
    private readonly int _initFuncIndex;
    private readonly bool _hasUpdate;
    private readonly int _updateFuncIndex;
    private readonly bool _hasRender;
    private readonly int _renderFuncIndex;

    public WasmGuiWindowClient(
        int pid,
        string moduleName,
        WasmInstance instance,
        WasmInterpreter interpreter,
        WasmSyscallContext syscalls,
        Action<long, int, ProcessState, int, string> onTelemetry,
        IKernelLog? log = null
    ) {
        _pid = pid;
        _moduleName = moduleName;
        _instance = instance;
        _interpreter = interpreter;
        _syscalls = syscalls;
        _onTelemetry = onTelemetry;
        _log = log;

        _hasInit = _instance.TryFindExportedFunction("ygg_init", out _initFuncIndex);
        _hasUpdate = _instance.TryFindExportedFunction("ygg_update", out _updateFuncIndex);
        _hasRender = _instance.TryFindExportedFunction("ygg_render", out _renderFuncIndex);
    }

    public bool IsTrapped => _trapped;
    public string TrapReason => _trapReason;

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _lastFrameTime = DateTime.MinValue;
        _syscalls.AttachWindowHost(host);

        if (_hasInit && !_initRan) {
            _initRan = true;
            try {
                _interpreter.Invoke(_instance, _initFuncIndex, Array.Empty<WasmValue>(), InitFuelBudget);
                host.SetTitle(_syscalls.RequestedTitle);
                _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Running, 0, "Initialized GUI window.");
            } catch (WasmExitException exitEx) {
                _exited = true;
                _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Exited, exitEx.ExitCode, exitEx.Message);
                host.RequestClose();
            } catch (WasmTrapException trapEx) {
                RecordTrap(trapEx.Message);
            }
        }
    }

    public void MarkAlreadyInitialized() {
        _initRan = true;
    }

    public void OnClose() {
        _syscalls.AttachWindowHost(null);
        _host = null;
        if (!_trapped && !_exited) {
            _exited = true;
            _onTelemetry(0, _instance.Memory.Length, ProcessState.Exited, 0, "Window closed.");
        }
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (_trapped || _exited) {
            return;
        }

        _syscalls.UpdateInput(input, _clientBounds);

        int dtMs = 16;
        if (_lastFrameTime != DateTime.MinValue) {
            double rawMs = (localNow - _lastFrameTime).TotalMilliseconds;
            if (rawMs > 0) {
                dtMs = Math.Clamp((int)rawMs, 1, 100);
            }
        }
        _lastFrameTime = localNow;

        if (_hasUpdate) {
            try {
                WasmFuncType uType = _instance.GetFunctionType(_updateFuncIndex);
                WasmValue[] args = uType.ParamTypes.Length == 1
                    ? new[] { WasmValue.FromI32(dtMs) }
                    : Array.Empty<WasmValue>();
                _interpreter.Invoke(_instance, _updateFuncIndex, args, PerFrameFuelBudget);
                _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Running, 0, "Running");
                _host?.Invalidate();
            } catch (WasmExitException exitEx) {
                _exited = true;
                _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Exited, exitEx.ExitCode, exitEx.Message);
                _host?.RequestClose();
            } catch (WasmTrapException trapEx) {
                RecordTrap(trapEx.Message);
            }
        } else if (input.LeftJustPressed || input.RightJustPressed || input.Keys.Count > 0) {
            _host?.Invalidate();
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        _clientBounds = clientBounds;

        if (_trapped) {
            compositor.FillRect(clientBounds, 0xFF2B1416u);
            compositor.DrawRectOutline(clientBounds, 0xFFE86A6Au, 2);
            int pad = compositor.Scale(14);
            int titleFont = compositor.ScaleFont(15);
            int bodyFont = compositor.ScaleFont(12);
            compositor.DrawText($"WASM Process Trapped (PID {_pid})", clientBounds.X + pad, clientBounds.Y + pad, titleFont, 0xFFFF8A8Au);
            compositor.DrawText($"Module: {_moduleName}", clientBounds.X + pad, clientBounds.Y + pad + 28, bodyFont, 0xFFF2F4F8u);
            compositor.DrawText(_trapReason, clientBounds.X + pad, clientBounds.Y + pad + 50, bodyFont, 0xFFD0D4DCu);
            return;
        }

        if (!_hasRender) {
            compositor.FillRect(clientBounds, 0xFF1A1D24u);
            compositor.DrawText($"{_moduleName} (no ygg_render export)", clientBounds.X + 12, clientBounds.Y + 12, compositor.ScaleFont(12), 0xFFB8C0CCu);
            return;
        }

        _syscalls.BeginRenderFrame(compositor, clientBounds);
        try {
            _interpreter.Invoke(_instance, _renderFuncIndex, Array.Empty<WasmValue>(), PerFrameFuelBudget);
        } catch (WasmExitException exitEx) {
            _exited = true;
            _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Exited, exitEx.ExitCode, exitEx.Message);
            _host?.RequestClose();
        } catch (WasmTrapException trapEx) {
            RecordTrap(trapEx.Message);
        } finally {
            _syscalls.EndRenderFrame();
        }
    }

    private void RecordTrap(string reason) {
        _trapped = true;
        _trapReason = reason;
        _log?.Warning("WasmGui", $"PID {_pid} ({_moduleName}) trapped: {reason}");
        _onTelemetry(_interpreter.TotalInstructionsExecuted, _instance.Memory.Length, ProcessState.Trapped, -1, $"Trap: {reason}");
        _host?.Invalidate();
    }
}
