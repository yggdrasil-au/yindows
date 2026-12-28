#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.BootMenu;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.Desktop;
using yggdrasilKernel.UI.LockScreen;
using yggdrasilKernel.UI.LoginScreen;

namespace yggdrasilKernel.UI.Host;

public sealed class UiSessionHost : IUiSessionHost {
    /* :: :: Types :: START :: */

    private enum ScreenKind {
        None,
        BootMenu,
        LockScreen,
        LoginScreen,
        Desktop,
    }

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ICompositor _compositor;
    private readonly IInputService _inputService;
    private readonly ISessionManager _sessionManager;
    private readonly IAccountService _accountService;
    private readonly IAssetService _assetService;
    private readonly ITimeService _timeService;
    private readonly IKernelLog? _log;
    private readonly IWindowManager? _windowManager;
    private readonly IAppRegistry? _appRegistry;
    private readonly Action? _onDisplayRefresh;
    private readonly IRegistryService? _registryService;
    private readonly IDisplayModeController? _displayModeController;
    private readonly IBootEnvironmentService? _bootEnvironment;
    private readonly LiveBackgroundController _liveBackground;
    private Action<BootEntry>? _onApplyBootTarget;

    private IUiScreen? _activeScreen;
    private DesktopView? _desktopView;
    private ScreenKind _currentKind;
    private bool _assetsLoadedForSession;
    private int _lastMouseX = -1;
    private int _lastMouseY = -1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public UiSessionHost(
        ICompositor compositor,
        IInputService inputService,
        ISessionManager sessionManager,
        IAccountService accountService,
        IAssetService assetService,
        ITimeService timeService,
        IKernelLog? log = null,
        IWindowManager? windowManager = null,
        IAppRegistry? appRegistry = null,
        Action? onDisplayRefresh = null,
        IRegistryService? registryService = null,
        IDisplayModeController? displayModeController = null,
        IBootEnvironmentService? bootEnvironment = null,
        Action<BootEntry>? onApplyBootTarget = null
    ) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _inputService = inputService ?? throw new ArgumentNullException(nameof(inputService));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
        _log = log;
        _windowManager = windowManager;
        _appRegistry = appRegistry;
        _onDisplayRefresh = onDisplayRefresh;
        _registryService = registryService;
        _displayModeController = displayModeController;
        _bootEnvironment = bootEnvironment;
        _onApplyBootTarget = onApplyBootTarget;
        _liveBackground = new LiveBackgroundController(log);
    }

    public void SetBootTargetHandler(Action<BootEntry>? handler) {
        _onApplyBootTarget = handler;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IUiSessionHost :: START :: */

    public void StartSession() {
        _log?.Info("UiSessionHost", "Starting graphical UI session.");
        _compositor.BindDisplay();
        SyncDisplayScaleFromRegistry();
        _inputService.ConfigureBounds(_compositor.Width, _compositor.Height);
        UpdateWindowWorkArea();

        if (!_assetsLoadedForSession) {
            LoadSharedChromeAssets();
            _assetsLoadedForSession = true;
        }

        if (_sessionManager.State == SessionState.Active) {
            _sessionManager.Lock();
        }

        _lastMouseX = -1;
        _lastMouseY = -1;
        SwitchToScreen(ScreenKind.LockScreen);
    }

    public void StartBootMenu() {
        _log?.Info("UiSessionHost", "Starting graphical Boot Manager screen.");
        _compositor.BindDisplay();
        SyncDisplayScaleFromRegistry();
        _inputService.ConfigureBounds(_compositor.Width, _compositor.Height);
        UpdateWindowWorkArea();

        if (!_assetsLoadedForSession) {
            LoadSharedChromeAssets();
            _assetsLoadedForSession = true;
        }

        _lastMouseX = -1;
        _lastMouseY = -1;
        SwitchToScreen(ScreenKind.BootMenu);
    }

    public void StopSession() {
        if (_activeScreen is not null) {
            _activeScreen.OnExit();
            _activeScreen = null;
        }
        _desktopView = null;
        _currentKind = ScreenKind.None;
        _inputService.DrainQueues();
        _compositor.UnbindDisplay();
        _lastMouseX = -1;
        _lastMouseY = -1;
        _log?.Info("UiSessionHost", "Stopped graphical UI session.");
    }

    public UiHostAction Step() {
        if (_activeScreen is null) {
            return UiHostAction.ReturnToPreOs;
        }

        UiInputSnapshot input = _inputService.Poll();
        DateTime localNow = _timeService.GetLocalNow();
        UiTransitionRequest request = _activeScreen.Update(input, localNow);

        switch (request.Intent) {
            case UiTransitionIntent.ShowBootMenu:
                _log?.Info("UiSessionHost", $"Opening Boot Manager: {request.Reason ?? "requested"}.");
                _windowManager?.CloseAll();
                if (_sessionManager.State == SessionState.Active) {
                    _sessionManager.Lock();
                }
                if (_bootEnvironment is not null) {
                    SwitchToScreen(ScreenKind.BootMenu);
                    break;
                }
                StopSession();
                return UiHostAction.ReturnToPreOs;

            case UiTransitionIntent.ReturnToPreOs:
                _log?.Info("UiSessionHost", $"Returning to PreOs: {request.Reason ?? "requested"}.");
                _windowManager?.CloseAll();
                StopSession();
                return UiHostAction.ReturnToPreOs;

            case UiTransitionIntent.Reboot:
                _log?.Info("UiSessionHost", $"Initiating reboot: {request.Reason ?? "requested"}.");
                _windowManager?.CloseAll();
                StopSession();
                return UiHostAction.Reboot;

            case UiTransitionIntent.Shutdown:
                _log?.Info("UiSessionHost", $"Initiating shutdown: {request.Reason ?? "requested"}.");
                _windowManager?.CloseAll();
                StopSession();
                return UiHostAction.Shutdown;

            case UiTransitionIntent.ShowLock:
                _sessionManager.Lock();
                SwitchToScreen(ScreenKind.LockScreen);
                break;

            case UiTransitionIntent.ShowLogin:
                if (_currentKind == ScreenKind.Desktop) {
                    _windowManager?.CloseAll();
                    _sessionManager.SignOut();
                }
                SwitchToScreen(ScreenKind.LoginScreen);
                break;

            case UiTransitionIntent.ShowDesktop:
                SwitchToScreen(ScreenKind.Desktop);
                break;
        }

        if (_activeScreen is null) {
            return UiHostAction.ReturnToPreOs;
        }

        if (_currentKind == ScreenKind.Desktop && _desktopView is not null && _windowManager is not null) {
            UpdateDesktopWindowLayer(input, localNow);
        }

        bool cursorMoved = input.MouseX != _lastMouseX || input.MouseY != _lastMouseY;
        if (_compositor.IsDirty) {
            if (_currentKind == ScreenKind.Desktop && _desktopView is not null && _windowManager is not null) {
                _desktopView.RenderBackgroundOnly(_compositor);
                _windowManager.Render(_compositor);
                _desktopView.RenderChromeOverlay(_compositor);
            } else {
                _activeScreen.Render(_compositor);
            }
        }

        if (_compositor.IsDirty || cursorMoved) {
            _compositor.Present(input.MouseX, input.MouseY);
            _lastMouseX = input.MouseX;
            _lastMouseY = input.MouseY;
        }

        _compositor.PaceIdleFrame();

        return UiHostAction.Continue;
    }

    /* :: :: IUiSessionHost :: END :: */
    // //
    /* :: :: Internal Helpers :: START :: */

    private void LoadSharedChromeAssets() {
        AssetLoadResult fontAsset = _assetService.LoadFontBytes();
        if (fontAsset.LoadedFromDisk && fontAsset.RawBytes is { Length: > 0 }) {
            _compositor.SetFontBytes(fontAsset.RawBytes);
        } else {
            _compositor.SetFontBytes(null);
            _log?.Info("UiSessionHost", $"Using compiled font fallback: {fontAsset.DiagnosticMessage}");
        }

        AssetLoadResult cursorAsset = _assetService.LoadCursorImage();
        if (SharedCompositor.TryDecodeAssetImage(
                cursorAsset,
                out int[] cursorPixels,
                out int cursorWidth,
                out int cursorHeight,
                _log
            )) {
            _compositor.SetCursorImage(cursorPixels, cursorWidth, cursorHeight);
        } else {
            _compositor.SetCursorImage(
                FallbackAssets.CursorPixels,
                FallbackAssets.CursorWidth,
                FallbackAssets.CursorHeight
            );
            _log?.Info("UiSessionHost", $"Using compiled cursor fallback: {cursorAsset.DiagnosticMessage}");
        }
    }

    private void SwitchToScreen(ScreenKind targetKind) {
        if (_activeScreen is not null) {
            _activeScreen.OnExit();
            _activeScreen = null;
        }

        _inputService.DrainQueues();

        IUiScreen nextScreen;
        if (targetKind == ScreenKind.Desktop) {
            DesktopView desktop = new(
                _sessionManager,
                _assetService,
                _log,
                _appRegistry,
                _windowManager,
                _timeService,
                _bootEnvironment,
                _liveBackground
            );
            _desktopView = desktop;
            nextScreen = desktop;
            UpdateWindowWorkArea();
        } else {
            _desktopView = null;
            nextScreen = targetKind switch {
                ScreenKind.BootMenu when _bootEnvironment is not null => new BootMenuView(_bootEnvironment, HandleBootTargetApplied, _log),
                ScreenKind.LockScreen => new LockScreenView(_assetService, _log, _timeService, _liveBackground),
                ScreenKind.LoginScreen => new LoginScreenView(_accountService, _sessionManager, _assetService, _log, _liveBackground, _timeService),
                _ => throw new ArgumentOutOfRangeException(nameof(targetKind), "Unknown UI screen kind."),
            };
        }

        _currentKind = targetKind;
        _activeScreen = nextScreen;
        _activeScreen.OnEnter(_compositor);
        _lastMouseX = -1;
        _lastMouseY = -1;
    }

    private void UpdateDesktopWindowLayer(UiInputSnapshot input, DateTime localNow) {
        if (_desktopView is null || _windowManager is null) {
            return;
        }

        IReadOnlyList<WindowSnapshot> before = _windowManager.GetWindows();
        int beforeCount = before.Count;
        int beforeMinimized = CountMinimized(before);
        int? beforeFocus = _windowManager.FocusedWindowId;

        if (!_desktopView.LastInputConsumedByChrome) {
            _windowManager.Update(input, localNow);
        }

        if (_windowManager.ConsumeDisplayRefreshRequest()) {
            _onDisplayRefresh?.Invoke();
            _compositor.BindDisplay();
            SyncDisplayScaleFromRegistry();
            _inputService.ConfigureBounds(_compositor.Width, _compositor.Height);
            UpdateWindowWorkArea();
            _desktopView.ReloadBackground(_compositor);
            _compositor.InvalidateAll();
        } else if (_windowManager.ConsumeBackgroundRefreshRequest()) {
            _desktopView.ReloadBackground(_compositor);
        }

        IReadOnlyList<WindowSnapshot> after = _windowManager.GetWindows();
        int afterMinimized = CountMinimized(after);
        if (after.Count != beforeCount
            || afterMinimized != beforeMinimized
            || _windowManager.FocusedWindowId != beforeFocus) {
            DesktopLayout layout = DesktopLayout.Create(_compositor.Width, _compositor.Height, _compositor.ScalePercent);
            _compositor.Invalidate(layout.TaskbarRect);
        }
    }

    private void HandleBootTargetApplied(BootEntry entry) {
        _onApplyBootTarget?.Invoke(entry);
        SyncDisplayScaleFromRegistry();
        LoadSharedChromeAssets();
        _assetsLoadedForSession = true;
    }

    private void SyncDisplayScaleFromRegistry() {
        if (_displayModeController is not null) {
            DisplayInfo info = _displayModeController.GetDisplayInfo();
            _compositor.SetDisplayPhysicalSize(info.Edid?.WidthCm, info.Edid?.HeightCm);
        }
        if (_registryService is not null) {
            int savedScale = _registryService.GetInt(@"HKLM\System\Display\ScalePercent", 0);
            _compositor.SetScaleOverride(savedScale > 0 ? savedScale : null);
        }
    }

    private static int CountMinimized(IReadOnlyList<WindowSnapshot> windows) {
        int count = 0;
        for (int index = 0; index < windows.Count; index++) {
            if (windows[index].State == WindowState.Minimized) {
                count++;
            }
        }
        return count;
    }

    private void UpdateWindowWorkArea() {
        if (_windowManager is null) {
            return;
        }

        DesktopLayout layout = DesktopLayout.Create(_compositor.Width, _compositor.Height, _compositor.ScalePercent);
        _windowManager.SetWorkArea(new UiRect(0, 0, _compositor.Width, layout.TaskbarRect.Y));
    }

    /* :: :: Internal Helpers :: END :: */
}
