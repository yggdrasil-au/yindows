#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.BootMenu;
using yggdrasilKernel.UI.BootSplash;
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
        BootSplash,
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
    private readonly IUserVaultService? _vaultService;
    private readonly IClipboardService? _clipboardService;
    private readonly IContextMenuService _contextMenu;
    private readonly IKeyDebugLogService? _keyDebugLog;
    private readonly ISystemVolumeService? _volumes;
    private readonly IProcessManager? _processManager;
    private readonly INetworkService? _networkService;
    private readonly Action? _onOpenNetworkSettings;
    private readonly LiveBackgroundController _liveBackground;
    private Action<BootEntry>? _onApplyBootTarget;

    private IUiScreen? _activeScreen;
    private DesktopView? _desktopView;
    private BootSplashView? _bootSplashView;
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
        Action<BootEntry>? onApplyBootTarget = null,
        IUserVaultService? vaultService = null,
        IClipboardService? clipboardService = null,
        IContextMenuService? contextMenu = null,
        IKeyDebugLogService? keyDebugLog = null,
        ISystemVolumeService? systemVolume = null,
        IProcessManager? processManager = null,
        INetworkService? networkService = null,
        Action? onOpenNetworkSettings = null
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
        _vaultService = vaultService;
        _clipboardService = clipboardService;
        _contextMenu = contextMenu ?? new ContextMenuOverlay();
        _keyDebugLog = keyDebugLog;
        _volumes = systemVolume;
        _processManager = processManager;
        _networkService = networkService;
        _onOpenNetworkSettings = onOpenNetworkSettings;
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
        SwitchToScreen(ScreenKind.BootSplash);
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
        _bootSplashView = null;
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
        _clipboardService?.PurgeExpired(DateTime.UtcNow);

        bool menuConsumedInput = false;
        bool wasMenuOpen = _contextMenu.IsOpen;
        if (wasMenuOpen) {
            UiRect prevMenuBounds = _contextMenu.Bounds;
            menuConsumedInput = _contextMenu.Update(input, _compositor.Width, _compositor.Height, _compositor.ScalePercent);
            if (prevMenuBounds.Width > 0 && prevMenuBounds.Height > 0) {
                _compositor.Invalidate(prevMenuBounds);
            }
            if (_contextMenu.IsOpen && _contextMenu.Bounds.Width > 0 && _contextMenu.Bounds.Height > 0) {
                _compositor.Invalidate(_contextMenu.Bounds);
            }
        }

        UiInputSnapshot screenInput = menuConsumedInput
            ? new UiInputSnapshot(input.MouseX, input.MouseY, false, false, false, false, 0, input.CapsLockActive, Array.Empty<UiKeyPress>())
            : input;

        if (!menuConsumedInput && _currentKind == ScreenKind.Desktop && screenInput.Keys.Count > 0) {
            UiTransitionRequest shortcutReq = ProcessGlobalDesktopShortcuts(screenInput, out UiInputSnapshot filteredInput);
            if (shortcutReq.Intent != UiTransitionIntent.None) {
                return HandleTransitionRequest(shortcutReq);
            }
            screenInput = filteredInput;
        }

        if (_currentKind != ScreenKind.BootSplash && _volumes is not null && _volumes.HasPendingDriveSpaceScans) {
            _volumes.PumpDriveSpaceScanStep(maxChunks: 2);
        }

        if (_currentKind == ScreenKind.Desktop && _processManager is not null && _processManager.HasRunningCooperativeProcesses) {
            _processManager.PumpRunningProcesses(instructionsPerSlice: 25_000);
        }

        UiTransitionRequest request = _activeScreen.Update(screenInput, localNow);
        UiHostAction? exitAction = ApplyScreenTransition(request);
        if (exitAction.HasValue) {
            return exitAction.Value;
        }

        if (_activeScreen is null) {
            return UiHostAction.ReturnToPreOs;
        }

        if (_currentKind == ScreenKind.BootSplash && _bootSplashView is not null && _bootSplashView.HasPendingRedraw) {
            _compositor.InvalidateAll();
        }

        if (_currentKind == ScreenKind.Desktop && _desktopView is not null && _windowManager is not null && !menuConsumedInput) {
            UpdateDesktopWindowLayer(screenInput, localNow);
            if (_contextMenu.IsOpen && _contextMenu.Bounds.Width > 0 && _contextMenu.Bounds.Height > 0) {
                _compositor.Invalidate(_contextMenu.Bounds);
            }
        }

        bool isSplash = _currentKind == ScreenKind.BootSplash;
        bool cursorMoved = !isSplash && (input.MouseX != _lastMouseX || input.MouseY != _lastMouseY);
        if (_compositor.IsDirty) {
            if (_currentKind == ScreenKind.Desktop && _desktopView is not null && _windowManager is not null) {
                _desktopView.RenderBackgroundOnly(_compositor);
                _windowManager.Render(_compositor);
                _desktopView.RenderChromeOverlay(_compositor);
            } else {
                _activeScreen.Render(_compositor);
            }

            if (_contextMenu.IsOpen) {
                _contextMenu.Render(_compositor);
            }
        }

        if (_compositor.IsDirty || cursorMoved) {
            if (isSplash) {
                _compositor.Present(-100, -100);
            } else {
                _compositor.Present(input.MouseX, input.MouseY);
                _lastMouseX = input.MouseX;
                _lastMouseY = input.MouseY;
            }
        }

        _compositor.PaceIdleFrame();

        return UiHostAction.Continue;
    }

    private UiHostAction HandleTransitionRequest(UiTransitionRequest request) {
        UiHostAction? exit = ApplyScreenTransition(request);
        return exit ?? UiHostAction.Continue;
    }

    private UiHostAction? ApplyScreenTransition(UiTransitionRequest request) {
        switch (request.Intent) {
            case UiTransitionIntent.ShowBootMenu:
                _log?.Info("UiSessionHost", $"Opening Boot Manager: {request.Reason ?? "requested"}.");
                _contextMenu.Close();
                _windowManager?.CloseAll();
                _clipboardService?.OnSignOut();
                _vaultService?.ClearSession();
                if (_sessionManager.State == SessionState.Active) {
                    _sessionManager.Lock();
                }
                if (_bootEnvironment is not null) {
                    SwitchToScreen(ScreenKind.BootMenu);
                    return null;
                }
                StopSession();
                return UiHostAction.ReturnToPreOs;

            case UiTransitionIntent.ReturnToPreOs:
                _log?.Info("UiSessionHost", $"Returning to PreOs: {request.Reason ?? "requested"}.");
                _contextMenu.Close();
                _windowManager?.CloseAll();
                _clipboardService?.OnSignOut();
                _vaultService?.ClearSession();
                StopSession();
                return UiHostAction.ReturnToPreOs;

            case UiTransitionIntent.Reboot:
                _log?.Info("UiSessionHost", $"Initiating reboot: {request.Reason ?? "requested"}.");
                _contextMenu.Close();
                _windowManager?.CloseAll();
                _clipboardService?.OnSignOut();
                _vaultService?.ClearSession();
                StopSession();
                return UiHostAction.Reboot;

            case UiTransitionIntent.Shutdown:
                _log?.Info("UiSessionHost", $"Initiating shutdown: {request.Reason ?? "requested"}.");
                _contextMenu.Close();
                _windowManager?.CloseAll();
                _clipboardService?.OnSignOut();
                _vaultService?.ClearSession();
                StopSession();
                return UiHostAction.Shutdown;

            case UiTransitionIntent.ShowLock:
                _contextMenu.Close();
                _clipboardService?.SetLocked(true);
                _vaultService?.LockSession();
                _sessionManager.Lock();
                SwitchToScreen(ScreenKind.LockScreen);
                return null;

            case UiTransitionIntent.ShowLogin:
                _contextMenu.Close();
                if (_currentKind == ScreenKind.Desktop) {
                    _windowManager?.CloseAll();
                    _clipboardService?.OnSignOut();
                    _vaultService?.ClearSession();
                    _sessionManager.SignOut();
                }
                SwitchToScreen(ScreenKind.LoginScreen);
                return null;

            case UiTransitionIntent.ShowDesktop:
                _contextMenu.Close();
                SwitchToScreen(ScreenKind.Desktop);
                return null;

            default:
                return null;
        }
    }

    private UiTransitionRequest ProcessGlobalDesktopShortcuts(UiInputSnapshot input, out UiInputSnapshot filtered) {
        List<UiKeyPress>? remaining = null;
        for (int i = 0; i < input.Keys.Count; i++) {
            UiKeyPress key = input.Keys[i];
            bool consumed = false;

            if (key.IsWinKey && key.Key != ConsoleKey.LeftWindows && key.Key != ConsoleKey.RightWindows) {
                switch (key.Key) {
                    case ConsoleKey.L:
                        _desktopView?.CloseStartMenuIfOpen();
                        _keyDebugLog?.RecordCombination("Win+L", "Lock Screen", true);
                        filtered = input;
                        return new UiTransitionRequest(UiTransitionIntent.ShowLock, "Shortcut Win+L");
                    case ConsoleKey.D:
                        _desktopView?.CloseStartMenuIfOpen();
                        _windowManager?.ToggleShowDesktop();
                        _keyDebugLog?.RecordCombination("Win+D", "Show Desktop", true);
                        consumed = true;
                        break;
                    case ConsoleKey.E:
                        _desktopView?.CloseStartMenuIfOpen();
                        TryOpenApp("yggdrasil.fileexplorer");
                        _keyDebugLog?.RecordCombination("Win+E", "Open File Explorer", true);
                        consumed = true;
                        break;
                    case ConsoleKey.I:
                        _desktopView?.CloseStartMenuIfOpen();
                        TryOpenApp("yggdrasil.settings");
                        _keyDebugLog?.RecordCombination("Win+I", "Open Settings", true);
                        consumed = true;
                        break;
                    case ConsoleKey.V:
                        _desktopView?.CloseStartMenuIfOpen();
                        ShowClipboardHistoryMenu(input.MouseX, input.MouseY);
                        _keyDebugLog?.RecordCombination("Win+V", "Clipboard History", true);
                        consumed = true;
                        break;
                    case ConsoleKey.Tab:
                        _desktopView?.CloseStartMenuIfOpen();
                        _windowManager?.CycleFocus(reverse: key.Shift);
                        _keyDebugLog?.RecordCombination(key.Shift ? "Win+Shift+Tab" : "Win+Tab", "Switch Window", true);
                        consumed = true;
                        break;
                    case ConsoleKey.LeftArrow:
                        if (_windowManager?.FocusedWindowId is int leftId) {
                            _desktopView?.CloseStartMenuIfOpen();
                            _windowManager.SnapWindow(leftId, WindowSnapSide.Left);
                            _keyDebugLog?.RecordCombination("Win+Left", "Snap Window Left", true);
                            consumed = true;
                        }
                        break;
                    case ConsoleKey.RightArrow:
                        if (_windowManager?.FocusedWindowId is int rightId) {
                            _desktopView?.CloseStartMenuIfOpen();
                            _windowManager.SnapWindow(rightId, WindowSnapSide.Right);
                            _keyDebugLog?.RecordCombination("Win+Right", "Snap Window Right", true);
                            consumed = true;
                        }
                        break;
                    case ConsoleKey.UpArrow:
                        if (_windowManager?.FocusedWindowId is int upId) {
                            _desktopView?.CloseStartMenuIfOpen();
                            _windowManager.SnapWindow(upId, WindowSnapSide.Maximize);
                            _keyDebugLog?.RecordCombination("Win+Up", "Maximize Window", true);
                            consumed = true;
                        }
                        break;
                    case ConsoleKey.DownArrow:
                        if (_windowManager?.FocusedWindowId is int downId) {
                            _desktopView?.CloseStartMenuIfOpen();
                            _windowManager.ToggleMinimize(downId);
                            _keyDebugLog?.RecordCombination("Win+Down", "Minimize Window", true);
                            consumed = true;
                        }
                        break;
                }
            } else if (key.Control && key.Alt && key.Key == ConsoleKey.L) {
                _desktopView?.CloseStartMenuIfOpen();
                _keyDebugLog?.RecordCombination("Ctrl+Alt+L", "Lock Screen", true);
                filtered = input;
                return new UiTransitionRequest(UiTransitionIntent.ShowLock, "Shortcut Ctrl+Alt+L");
            } else if (key.Control && key.Shift && key.Key == ConsoleKey.Escape) {
                _desktopView?.CloseStartMenuIfOpen();
                TryOpenApp("yggdrasil.sysmon");
                _keyDebugLog?.RecordCombination("Ctrl+Shift+Esc", "Open System Monitor", true);
                consumed = true;
            } else if (key.Alt && key.Key == ConsoleKey.F4) {
                _desktopView?.CloseStartMenuIfOpen();
                if (_windowManager?.FocusedWindowId is int closeId) {
                    _windowManager.CloseWindow(closeId);
                }
                _keyDebugLog?.RecordCombination("Alt+F4", "Close Window", true);
                consumed = true;
            } else if (key.Alt && key.Key == ConsoleKey.Tab) {
                _desktopView?.CloseStartMenuIfOpen();
                _windowManager?.CycleFocus(reverse: key.Shift);
                _keyDebugLog?.RecordCombination(key.Shift ? "Alt+Shift+Tab" : "Alt+Tab", "Switch Window", true);
                consumed = true;
            }

            if (consumed) {
                if (remaining is null) {
                    remaining = new List<UiKeyPress>(input.Keys.Count);
                    for (int j = 0; j < i; j++) {
                        remaining.Add(input.Keys[j]);
                    }
                }
            } else if (remaining is not null) {
                remaining.Add(key);
            }
        }

        filtered = remaining is null
            ? input
            : new UiInputSnapshot(
                input.MouseX,
                input.MouseY,
                input.LeftPressed,
                input.LeftJustPressed,
                input.RightPressed,
                input.RightJustPressed,
                input.ScrollDelta,
                input.CapsLockActive,
                remaining
            );
        return UiTransitionRequest.None;
    }

    private void TryOpenApp(string appId) {
        if (_appRegistry is not null && _windowManager is not null && _appRegistry.TryGet(appId, out IAppDescriptor? desc) && desc is not null) {
            _windowManager.OpenApp(desc);
        }
    }

    private void ShowClipboardHistoryMenu(int anchorX, int anchorY) {
        if (_clipboardService is null) {
            return;
        }
        IReadOnlyList<ClipboardEntrySummary> history = _clipboardService.GetHistory(10);
        List<ContextMenuItem> items = new();
        if (history.Count == 0) {
            items.Add(new ContextMenuItem("empty", "Clipboard history is empty", "", Enabled: false));
        } else {
            for (int i = 0; i < history.Count; i++) {
                ClipboardEntrySummary entry = history[i];
                int id = entry.EntryId;
                items.Add(new ContextMenuItem($"clip-{id}", entry.PreviewText, "ENC", true, false, () => _clipboardService.RestoreHistoryEntry(id)));
            }
            items.Add(new ContextMenuItem("sep", string.Empty, string.Empty, false, true));
            items.Add(new ContextMenuItem("clear", "Clear Clipboard History", "", true, false, () => _clipboardService.Clear()));
        }
        _contextMenu.Show(Math.Max(16, anchorX), Math.Max(16, anchorY), items);
        if (_contextMenu.Bounds.Width > 0 && _contextMenu.Bounds.Height > 0) {
            _compositor.Invalidate(_contextMenu.Bounds);
        }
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

        AssetLoadResult spinnerFontAsset = _assetService.LoadBootSpinnerFontBytes();
        if (spinnerFontAsset.LoadedFromDisk && spinnerFontAsset.RawBytes is { Length: > 0 }) {
            _compositor.SetBootSpinnerFontBytes(spinnerFontAsset.RawBytes);
        } else {
            _compositor.SetBootSpinnerFontBytes(null);
            _log?.Info("UiSessionHost", $"Using vector boot spinner fallback: {spinnerFontAsset.DiagnosticMessage}");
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
                _liveBackground,
                _contextMenu,
                _clipboardService,
                _networkService,
                _registryService,
                _onOpenNetworkSettings
            );
            _desktopView = desktop;
            _bootSplashView = null;
            nextScreen = desktop;
            UpdateWindowWorkArea();
        } else if (targetKind == ScreenKind.BootSplash) {
            _desktopView = null;
            BootSplashView splash = new(_assetService, _volumes, _log);
            _bootSplashView = splash;
            nextScreen = splash;
        } else {
            _desktopView = null;
            _bootSplashView = null;
            nextScreen = targetKind switch {
                ScreenKind.BootMenu when _bootEnvironment is not null => new BootMenuView(_bootEnvironment, HandleBootTargetApplied, _log),
                ScreenKind.LockScreen => new LockScreenView(_assetService, _log, _timeService, _liveBackground),
                ScreenKind.LoginScreen => new LoginScreenView(_accountService, _sessionManager, _assetService, _log, _liveBackground, _timeService, _vaultService, _clipboardService),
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
