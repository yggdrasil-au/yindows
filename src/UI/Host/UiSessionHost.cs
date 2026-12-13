#nullable enable
using System;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.Desktop;
using yggdrasilKernel.UI.LockScreen;
using yggdrasilKernel.UI.LoginScreen;

namespace yggdrasilKernel.UI.Host;

public sealed class UiSessionHost : IUiSessionHost {
    /* :: :: Types :: START :: */

    private enum ScreenKind {
        None,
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

    private IUiScreen? _activeScreen;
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
        IKernelLog? log = null
    ) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _inputService = inputService ?? throw new ArgumentNullException(nameof(inputService));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
        _log = log;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IUiSessionHost :: START :: */

    public void StartSession() {
        _log?.Info("UiSessionHost", "Starting graphical UI session.");
        _compositor.BindDisplay();
        _inputService.ConfigureBounds(_compositor.Width, _compositor.Height);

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

    public void StopSession() {
        if (_activeScreen is not null) {
            _activeScreen.OnExit();
            _activeScreen = null;
        }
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
            case UiTransitionIntent.ReturnToPreOs:
                _log?.Info("UiSessionHost", $"Returning to PreOs: {request.Reason ?? "requested"}.");
                StopSession();
                return UiHostAction.ReturnToPreOs;

            case UiTransitionIntent.Shutdown:
                _log?.Info("UiSessionHost", $"Initiating shutdown: {request.Reason ?? "requested"}.");
                StopSession();
                return UiHostAction.Shutdown;

            case UiTransitionIntent.ShowLock:
                _sessionManager.Lock();
                SwitchToScreen(ScreenKind.LockScreen);
                break;

            case UiTransitionIntent.ShowLogin:
                if (_currentKind == ScreenKind.Desktop) {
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

        bool cursorMoved = input.MouseX != _lastMouseX || input.MouseY != _lastMouseY;
        if (_compositor.IsDirty) {
            _activeScreen.Render(_compositor);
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

        IUiScreen nextScreen = targetKind switch {
            ScreenKind.LockScreen => new LockScreenView(_assetService, _log),
            ScreenKind.LoginScreen => new LoginScreenView(_accountService, _sessionManager, _assetService, _log),
            ScreenKind.Desktop => new DesktopView(_sessionManager, _assetService, _log),
            _ => throw new ArgumentOutOfRangeException(nameof(targetKind), "Unknown UI screen kind."),
        };

        _currentKind = targetKind;
        _activeScreen = nextScreen;
        _activeScreen.OnEnter(_compositor);
        _lastMouseX = -1;
        _lastMouseY = -1;
    }

    /* :: :: Internal Helpers :: END :: */
}
