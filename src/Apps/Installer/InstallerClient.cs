#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Installer;

/// <summary>
/// Interactive 4-step GUI wizard for installing Yggdrasil OS from Live Boot media onto a writable
/// volume or newly formatted physical disk.
/// </summary>
public sealed class InstallerClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const uint HeaderSurfaceArgb = 0xFF252528u;
    private const uint ContentSurfaceArgb = 0xFF1E1E20u;
    private const uint CardSurfaceArgb = 0xFF27272Bu;
    private const uint FooterSurfaceArgb = 0xFF232327u;
    private const uint ButtonSurfaceArgb = 0xFF333338u;
    private const uint ButtonHoverArgb = 0xFF424249u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint AccentHoverArgb = 0xFF1A8CE6u;
    private const uint ItemSelectedArgb = 0xFF005A9Eu;
    private const uint BorderArgb = 0xFF44444Cu;
    private const uint InputSurfaceArgb = 0xFF161619u;
    private const uint InputFocusBorderArgb = 0xFF4FA3FFu;
    private const uint WarningFillArgb = 0xFF4A2E14u;
    private const uint WarningBorderArgb = 0xFFD9822Bu;
    private const uint SuccessFillArgb = 0xFF1D4428u;
    private const uint SuccessBorderArgb = 0xFF4CB062u;
    private const uint ErrorFillArgb = 0xFF4B1E22u;
    private const uint ErrorBorderArgb = 0xFFD9534Fu;
    private const uint DisabledFillArgb = 0xFF2B2B30u;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFC0C0C8u;
    private const uint TextMutedArgb = 0xFF8C8C96u;
    private const uint TextAccentArgb = 0xFF6CCB5Fu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum WizardStep {
        Welcome = 0,
        SelectTarget = 1,
        Configure = 2,
        Complete = 3,
    }

    private enum ControlKind {
        None,
        CancelOrClose,
        NextStep,
        PrevStep,
        RefreshTargets,
        SelectTargetRow,
        ToggleOverwrite,
        ModeCleanInstall,
        ModeInPlaceUpdate,
        FocusFormatInput,
        FocusUserInput,
        FocusPassInput,
        ToggleCopyAssets,
        ToggleCreateConfig,
        ToggleTimeFormat,
        ToggleUserRole,
        InstallNow,
        LogScrollUp,
        LogScrollDown,
        RebootNow,
        ShutdownNow,
    }

    private readonly record struct UiControl(UiRect Rect, ControlKind Kind, int Index, bool Enabled = true);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IOsInstallerService _installer;
    private readonly IBootEnvironmentService _bootEnvironment;
    private readonly ITimeService _timeService;
    private readonly IPowerService? _powerService;
    private readonly IKernelLog? _log;
    private readonly List<UiControl> _controls = new();

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private int _lastScalePercent = 100;

    private WizardStep _step = WizardStep.Welcome;
    private int _hoveredControlIndex = -1;

    private InstallTargetInfo[] _targets = Array.Empty<InstallTargetInfo>();
    private int _selectedTargetIndex = -1;
    private bool _overwriteExisting;
    private bool _cleanFormatDisk;
    private string _formatConfirmText = string.Empty;

    private string _adminUsername = "user";
    private string _adminPassword = string.Empty;
    private PrivilegeLevel _initialUserPrivilege = PrivilegeLevel.Standard;
    private bool _copyAssets = true;
    private bool _createConfig = true;
    private bool _use24Hour;
    private int _focusedField; // 0 = FormatConfirm (Step1) or Username (Step2), 1 = Password (Step2)

    private InstallResult? _lastResult;
    private int _logScrollOffset;
    private string _statusMessage = string.Empty;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public InstallerClient(
        IOsInstallerService installer,
        IBootEnvironmentService bootEnvironment,
        ITimeService timeService,
        IPowerService? powerService = null,
        IKernelLog? log = null
    ) {
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _bootEnvironment = bootEnvironment ?? throw new ArgumentNullException(nameof(bootEnvironment));
        _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
        _powerService = powerService;
        _log = log;
        _use24Hour = _timeService.Use24HourClock;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _clientBounds = initialClientBounds;
        _step = WizardStep.Welcome;
        _use24Hour = _timeService.Use24HourClock;
        RefreshTargets();
        _host.Invalidate();
    }

    public void OnClose() {
        _controls.Clear();
        _host = null;
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        _hoveredControlIndex = -1;
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (_controls.Count == 0 && _clientBounds.Width > 0 && _clientBounds.Height > 0) {
            RebuildControls(_lastScalePercent);
        }

        int newHover = HitTestControl(input.MouseX, input.MouseY);
        if (newHover != _hoveredControlIndex) {
            _hoveredControlIndex = newHover;
            _host?.Invalidate();
        }

        if (isFocused && input.Keys.Count > 0) {
            HandleKeyboard(input.Keys);
        }

        if (input.LeftJustPressed && newHover >= 0 && newHover < _controls.Count) {
            UiControl control = _controls[newHover];
            if (control.Enabled) {
                ActivateControl(control);
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        _clientBounds = clientBounds;
        _lastScalePercent = compositor.ScalePercent;
        if (clientBounds.Width <= 0 || clientBounds.Height <= 0) {
            return;
        }

        RebuildControls(_lastScalePercent);

        int scale = _lastScalePercent;
        int headerH = Scale(52, scale);
        int footerH = Scale(48, scale);
        int pad = Scale(16, scale);

        UiRect headerRect = new(clientBounds.X, clientBounds.Y, clientBounds.Width, Math.Min(headerH, clientBounds.Height));
        UiRect footerRect = new(clientBounds.X, Math.Max(headerRect.Bottom, clientBounds.Bottom - footerH), clientBounds.Width, Math.Max(0, clientBounds.Bottom - Math.Max(headerRect.Bottom, clientBounds.Bottom - footerH)));
        UiRect contentRect = new(clientBounds.X, headerRect.Bottom, clientBounds.Width, Math.Max(0, footerRect.Y - headerRect.Bottom));

        compositor.FillRect(clientBounds, ContentSurfaceArgb);
        RenderHeader(compositor, headerRect, pad, scale);
        RenderFooter(compositor, footerRect, scale);

        if (contentRect.Width > 0 && contentRect.Height > 0) {
            compositor.SetClipRect(contentRect);
            switch (_step) {
                case WizardStep.Welcome:
                    RenderWelcomeStep(compositor, contentRect, pad, scale);
                    break;
                case WizardStep.SelectTarget:
                    RenderSelectTargetStep(compositor, contentRect, pad, scale);
                    break;
                case WizardStep.Configure:
                    RenderConfigureStep(compositor, contentRect, pad, scale);
                    break;
                case WizardStep.Complete:
                    RenderCompleteStep(compositor, contentRect, pad, scale);
                    break;
            }
            compositor.SetClipRect(null);
        }
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Step State & Actions :: START :: */

    internal IReadOnlyList<UiRect> GetActiveControlRects() {
        List<UiRect> rects = new(_controls.Count);
        for (int index = 0; index < _controls.Count; index++) {
            rects.Add(_controls[index].Rect);
        }
        return rects;
    }

    private void RefreshTargets() {
        _targets = _installer.DiscoverTargets();
        int initialIndex = -1;
        for (int index = 0; index < _targets.Length; index++) {
            if (_targets[index].IsRecommended) {
                initialIndex = index;
                break;
            }
        }
        if (initialIndex < 0 && _targets.Length > 0) {
            initialIndex = 0;
        }
        if (initialIndex >= 0) {
            SelectTargetAt(initialIndex);
        } else {
            _selectedTargetIndex = -1;
            _overwriteExisting = false;
            _cleanFormatDisk = false;
            _formatConfirmText = string.Empty;
        }
        _statusMessage = _targets.Length == 0
            ? "No writable volumes or eligible disks found."
            : string.Empty;
    }

    private void SelectTargetAt(int index) {
        _selectedTargetIndex = Math.Clamp(index, 0, Math.Max(0, _targets.Length - 1));
        InstallTargetInfo selected = _targets[_selectedTargetIndex];
        _cleanFormatDisk = selected.RequiresFormat || selected.DiskIndex.HasValue;
        _overwriteExisting = _cleanFormatDisk;
        _formatConfirmText = string.Empty;
        _focusedField = RequiresFormatConfirmation(selected) ? 0 : -1;
        _statusMessage = string.Empty;
    }

    private InstallTargetInfo? SelectedTarget =>
        _selectedTargetIndex >= 0 && _selectedTargetIndex < _targets.Length
            ? _targets[_selectedTargetIndex]
            : null;

    private bool RequiresFormatConfirmation(InstallTargetInfo target) =>
        target.RequiresFormat || (_cleanFormatDisk && target.DiskIndex.HasValue);

    private bool CanAdvanceFromTargetStep() {
        InstallTargetInfo? target = SelectedTarget;
        if (target is null) {
            return false;
        }
        if (RequiresFormatConfirmation(target)) {
            return string.Equals(_formatConfirmText.Trim(), "FORMAT", StringComparison.Ordinal);
        }
        if (target.HasExistingInstall) {
            return _overwriteExisting;
        }
        return true;
    }

    private void ActivateControl(UiControl control) {
        switch (control.Kind) {
            case ControlKind.CancelOrClose:
                _host?.RequestClose();
                break;

            case ControlKind.NextStep:
                if (_step == WizardStep.Welcome) {
                    RefreshTargets();
                    _step = WizardStep.SelectTarget;
                    _focusedField = 0;
                } else if (_step == WizardStep.SelectTarget && CanAdvanceFromTargetStep()) {
                    _step = WizardStep.Configure;
                    _focusedField = 0;
                    _statusMessage = string.Empty;
                }
                _host?.Invalidate();
                break;

            case ControlKind.PrevStep:
                if (_step == WizardStep.SelectTarget) {
                    _step = WizardStep.Welcome;
                } else if (_step == WizardStep.Configure) {
                    _step = WizardStep.SelectTarget;
                } else if (_step == WizardStep.Complete) {
                    _step = WizardStep.Configure;
                }
                _host?.Invalidate();
                break;

            case ControlKind.RefreshTargets:
                RefreshTargets();
                _host?.Invalidate();
                break;

            case ControlKind.SelectTargetRow:
                if (control.Index >= 0 && control.Index < _targets.Length) {
                    SelectTargetAt(control.Index);
                    _host?.Invalidate();
                }
                break;

            case ControlKind.ToggleOverwrite:
                if (!_cleanFormatDisk) {
                    _overwriteExisting = !_overwriteExisting;
                    _host?.Invalidate();
                }
                break;

            case ControlKind.ModeCleanInstall:
                _cleanFormatDisk = true;
                _overwriteExisting = true;
                _formatConfirmText = string.Empty;
                _focusedField = 0;
                _host?.Invalidate();
                break;

            case ControlKind.ModeInPlaceUpdate:
                _cleanFormatDisk = false;
                _overwriteExisting = false;
                _formatConfirmText = string.Empty;
                _focusedField = -1;
                _host?.Invalidate();
                break;

            case ControlKind.FocusFormatInput:
                _focusedField = 0;
                _host?.Invalidate();
                break;

            case ControlKind.FocusUserInput:
                _focusedField = 0;
                _host?.Invalidate();
                break;

            case ControlKind.FocusPassInput:
                _focusedField = 1;
                _host?.Invalidate();
                break;

            case ControlKind.ToggleCopyAssets:
                _copyAssets = !_copyAssets;
                _host?.Invalidate();
                break;

            case ControlKind.ToggleCreateConfig:
                _createConfig = !_createConfig;
                _host?.Invalidate();
                break;

            case ControlKind.ToggleTimeFormat:
                _use24Hour = !_use24Hour;
                _host?.Invalidate();
                break;

            case ControlKind.ToggleUserRole:
                _initialUserPrivilege = _initialUserPrivilege == PrivilegeLevel.Standard
                    ? PrivilegeLevel.Admin
                    : PrivilegeLevel.Standard;
                _host?.Invalidate();
                break;

            case ControlKind.InstallNow:
                RunInstall();
                break;

            case ControlKind.LogScrollUp:
                if (_logScrollOffset > 0) {
                    _logScrollOffset--;
                    _host?.Invalidate();
                }
                break;

            case ControlKind.LogScrollDown:
                if (_lastResult is not null && _logScrollOffset + 1 < _lastResult.LogLines.Length) {
                    _logScrollOffset++;
                    _host?.Invalidate();
                }
                break;

            case ControlKind.RebootNow:
                _powerService?.Reboot();
                break;

            case ControlKind.ShutdownNow:
                _powerService?.Shutdown();
                break;
        }
    }

    private void RunInstall() {
        InstallTargetInfo? target = SelectedTarget;
        if (target is null) {
            _statusMessage = "Please select a valid target.";
            _host?.Invalidate();
            return;
        }

        InstallRequest request = new(
            TargetKind: target.Kind,
            TargetDriveLetter: target.DriveLetter,
            TargetDiskIndex: target.DiskIndex,
            ConfirmationText: _formatConfirmText,
            CopyEmbeddedAssets: _copyAssets,
            CreateDefaultConfig: _createConfig,
            InitialUserName: _adminUsername,
            InitialPassword: _adminPassword,
            TimezoneId: _timeService.CurrentTimeZoneId,
            Use24HourTime: _use24Hour,
            OverwriteExisting: _overwriteExisting,
            CleanFormatDisk: target.RequiresFormat || (_cleanFormatDisk && target.DiskIndex.HasValue),
            InitialUserPrivilege: _initialUserPrivilege,
            DisableSystemInteractiveLogin: true);

        _lastResult = _installer.Install(request);
        _logScrollOffset = 0;
        _step = WizardStep.Complete;
        _log?.Info("InstallerApp", _lastResult.Summary);
        _host?.Invalidate();
    }

    private void HandleKeyboard(IReadOnlyList<UiKeyPress> keys) {
        bool dirty = false;

        for (int index = 0; index < keys.Count; index++) {
            UiKeyPress key = keys[index];

            if (_step == WizardStep.SelectTarget && key.Key == ConsoleKey.UpArrow && _targets.Length > 0) {
                SelectTargetAt(Math.Max(0, _selectedTargetIndex - 1));
                dirty = true;
                continue;
            }

            if (_step == WizardStep.SelectTarget && key.Key == ConsoleKey.DownArrow && _targets.Length > 0) {
                SelectTargetAt(Math.Min(_targets.Length - 1, Math.Max(0, _selectedTargetIndex + 1)));
                dirty = true;
                continue;
            }

            if (_step == WizardStep.Configure && key.Key == ConsoleKey.Tab) {
                _focusedField = _focusedField == 0 ? 1 : 0;
                dirty = true;
                continue;
            }

            if (key.Key == ConsoleKey.Enter) {
                if (_step == WizardStep.Welcome) {
                    ActivateControl(new UiControl(default, ControlKind.NextStep, 0));
                    return;
                }
                if (_step == WizardStep.SelectTarget && CanAdvanceFromTargetStep()) {
                    ActivateControl(new UiControl(default, ControlKind.NextStep, 0));
                    return;
                }
                if (_step == WizardStep.Configure) {
                    RunInstall();
                    return;
                }
            }

            if (_step == WizardStep.SelectTarget && SelectedTarget is not null && RequiresFormatConfirmation(SelectedTarget)) {
                if (key.Key == ConsoleKey.Backspace && _formatConfirmText.Length > 0) {
                    _formatConfirmText = _formatConfirmText.Substring(0, _formatConfirmText.Length - 1);
                    dirty = true;
                } else if (key.KeyChar >= ' ' && key.KeyChar <= '~' && _formatConfirmText.Length < 12) {
                    _formatConfirmText += key.KeyChar;
                    dirty = true;
                }
                continue;
            }

            if (_step == WizardStep.Configure && _createConfig) {
                if (_focusedField == 0) {
                    if (key.Key == ConsoleKey.Backspace && _adminUsername.Length > 0) {
                        _adminUsername = _adminUsername.Substring(0, _adminUsername.Length - 1);
                        dirty = true;
                    } else if (key.KeyChar >= ' ' && key.KeyChar <= '~'
                        && key.KeyChar != '|' && key.KeyChar != '/' && key.KeyChar != '\\'
                        && _adminUsername.Length < 32) {
                        _adminUsername += key.KeyChar;
                        dirty = true;
                    }
                } else if (_focusedField == 1) {
                    if (key.Key == ConsoleKey.Backspace && _adminPassword.Length > 0) {
                        _adminPassword = _adminPassword.Substring(0, _adminPassword.Length - 1);
                        dirty = true;
                    } else if (key.KeyChar >= ' ' && key.KeyChar <= '~' && _adminPassword.Length < 32) {
                        _adminPassword += key.KeyChar;
                        dirty = true;
                    }
                }
            }
        }

        if (dirty) {
            _host?.Invalidate();
        }
    }

    /* :: :: Step State & Actions :: END :: */
    // //
    /* :: :: Control Layout :: START :: */

    private void RebuildControls(int scale) {
        _controls.Clear();
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        int headerH = Scale(52, scale);
        int footerH = Scale(48, scale);
        int pad = Scale(16, scale);
        int btnW = Scale(108, scale);
        int btnH = Scale(30, scale);
        int btnGap = Scale(10, scale);
        int footerY = Math.Max(_clientBounds.Y + headerH, _clientBounds.Bottom - footerH) + Math.Max(4, (footerH - btnH) / 2);

        switch (_step) {
            case WizardStep.Welcome: {
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.X + pad, footerY, btnW, btnH),
                    ControlKind.CancelOrClose,
                    0));
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - btnW, footerY, btnW, btnH),
                    ControlKind.NextStep,
                    1));
                break;
            }

            case WizardStep.SelectTarget: {
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.X + pad, footerY, btnW, btnH),
                    ControlKind.PrevStep,
                    0));
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.X + pad + btnW + btnGap, footerY, btnW, btnH),
                    ControlKind.RefreshTargets,
                    1));
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - btnW, footerY, btnW, btnH),
                    ControlKind.NextStep,
                    2,
                    Enabled: CanAdvanceFromTargetStep()));

                int contentTop = _clientBounds.Y + headerH;
                int rowY = contentTop + Scale(34, scale);
                int rowH = Scale(42, scale);
                int rowGap = Scale(6, scale);
                int rowW = Math.Max(120, _clientBounds.Width - pad * 2);
                int footerTop = Math.Max(_clientBounds.Y + headerH, _clientBounds.Bottom - footerH);

                InstallTargetInfo? selected = SelectedTarget;
                bool hasModeRow = selected is not null && !selected.RequiresFormat && selected.DiskIndex.HasValue;
                bool showFormatBox = selected is not null && RequiresFormatConfirmation(selected);
                bool showOverwriteToggle = selected is not null && !showFormatBox && selected.HasExistingInstall;

                int confirmH = Scale(28, scale);
                int confirmY = footerTop - Scale(10, scale) - confirmH;
                int warnH = Scale(20, scale);
                int warnY = confirmY - Scale(4, scale) - warnH;
                int modeH = Scale(28, scale);
                int modeAnchorTop = showFormatBox ? warnY : (showOverwriteToggle ? confirmY : footerTop);
                int modeY = modeAnchorTop - Scale(8, scale) - modeH;

                int bottomSectionTop = hasModeRow
                    ? modeY
                    : showFormatBox
                        ? warnY
                        : showOverwriteToggle
                            ? confirmY
                            : footerTop;
                int maxListBottom = bottomSectionTop - Scale(8, scale);

                for (int index = 0; index < _targets.Length; index++) {
                    if (rowY + rowH > maxListBottom) {
                        break;
                    }
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad, rowY, rowW, rowH),
                        ControlKind.SelectTargetRow,
                        index));
                    rowY += rowH + rowGap;
                }

                if (hasModeRow) {
                    int modeGap = Scale(8, scale);
                    int modeBtnW = Math.Max(80, (rowW - modeGap) / 2);
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad, modeY, modeBtnW, modeH),
                        ControlKind.ModeCleanInstall,
                        0));
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad + modeBtnW + modeGap, modeY, rowW - modeBtnW - modeGap, modeH),
                        ControlKind.ModeInPlaceUpdate,
                        1));
                }

                if (showFormatBox) {
                    int labelW = Scale(116, scale);
                    int inputW = Math.Min(Scale(200, scale), Math.Max(90, rowW - labelW));
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad + labelW, confirmY, inputW, confirmH),
                        ControlKind.FocusFormatInput,
                        0));
                } else if (showOverwriteToggle) {
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad, confirmY, Math.Min(rowW, Scale(420, scale)), confirmH),
                        ControlKind.ToggleOverwrite,
                        0));
                }
                break;
            }

            case WizardStep.Configure: {
                int installBtnW = Scale(120, scale);
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.X + pad, footerY, btnW, btnH),
                    ControlKind.PrevStep,
                    0));
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - installBtnW, footerY, installBtnW, btnH),
                    ControlKind.InstallNow,
                    1,
                    Enabled: SelectedTarget is not null));

                int contentTop = _clientBounds.Y + headerH;
                int y = contentTop + Scale(38, scale);
                int labelW = Scale(190, scale);
                int fieldW = Math.Max(140, Math.Min(Scale(260, scale), _clientBounds.Width - pad * 2 - labelW));
                int fieldX = _clientBounds.X + pad + labelW;
                int fieldH = Scale(28, scale);
                int stepY = Scale(36, scale);

                _controls.Add(new UiControl(new UiRect(fieldX, y, fieldW, fieldH), ControlKind.FocusUserInput, 0, Enabled: _createConfig));
                y += stepY;
                _controls.Add(new UiControl(new UiRect(fieldX, y, fieldW, fieldH), ControlKind.FocusPassInput, 1, Enabled: _createConfig));
                y += stepY + Scale(8, scale);

                int toggleW = Math.Max(180, Math.Min(Scale(380, scale), _clientBounds.Width - pad * 2));
                int toggleH = Scale(26, scale);
                int toggleStep = Scale(30, scale);
                _controls.Add(new UiControl(new UiRect(_clientBounds.X + pad, y, toggleW, toggleH), ControlKind.ToggleUserRole, 3, Enabled: _createConfig));
                y += toggleStep;
                _controls.Add(new UiControl(new UiRect(_clientBounds.X + pad, y, toggleW, toggleH), ControlKind.ToggleCopyAssets, 0));
                y += toggleStep;
                _controls.Add(new UiControl(new UiRect(_clientBounds.X + pad, y, toggleW, toggleH), ControlKind.ToggleCreateConfig, 1));
                y += toggleStep;
                _controls.Add(new UiControl(new UiRect(_clientBounds.X + pad, y, toggleW, toggleH), ControlKind.ToggleTimeFormat, 2));
                break;
            }

            case WizardStep.Complete: {
                bool succeeded = _lastResult?.Success == true;
                if (!succeeded) {
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad, footerY, btnW, btnH),
                        ControlKind.PrevStep,
                        0));
                } else if (_powerService is not null) {
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad, footerY, btnW, btnH),
                        ControlKind.RebootNow,
                        0));
                    _controls.Add(new UiControl(
                        new UiRect(_clientBounds.X + pad + btnW + btnGap, footerY, btnW, btnH),
                        ControlKind.ShutdownNow,
                        1));
                }

                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - btnW, footerY, btnW, btnH),
                    ControlKind.CancelOrClose,
                    2));

                int scrollBtnW = Scale(68, scale);
                int scrollBtnH = Scale(24, scale);
                int contentTop = _clientBounds.Y + headerH;
                int logBarY = contentTop + Scale(76, scale);
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - scrollBtnW * 2 - Scale(6, scale), logBarY, scrollBtnW, scrollBtnH),
                    ControlKind.LogScrollUp,
                    0));
                _controls.Add(new UiControl(
                    new UiRect(_clientBounds.Right - pad - scrollBtnW, logBarY, scrollBtnW, scrollBtnH),
                    ControlKind.LogScrollDown,
                    1));
                break;
            }
        }
    }

    private int HitTestControl(int mouseX, int mouseY) {
        for (int index = _controls.Count - 1; index >= 0; index--) {
            if (_controls[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    /* :: :: Control Layout :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderHeader(ICompositor compositor, UiRect headerRect, int pad, int scale) {
        compositor.FillRect(headerRect, HeaderSurfaceArgb);
        compositor.FillRect(new UiRect(headerRect.X, headerRect.Bottom - 1, headerRect.Width, 1), BorderArgb);

        int titleFont = ScaleFont(17, scale);
        int subFont = ScaleFont(12, scale);
        string stepTitle = _step switch {
            WizardStep.Welcome => "Step 1 of 4 - Welcome",
            WizardStep.SelectTarget => "Step 2 of 4 - Target Disk or Volume",
            WizardStep.Configure => "Step 3 of 4 - Configuration",
            WizardStep.Complete => "Step 4 of 4 - Installation Summary",
            _ => "Installer"
        };

        int maxW = Math.Max(60, headerRect.Width - pad * 2);
        compositor.DrawText(ClipText(compositor, "Install Yggdrasil OS", titleFont, maxW), headerRect.X + pad, headerRect.Y + Scale(7, scale), titleFont, TextPrimaryArgb);
        compositor.DrawText(ClipText(compositor, stepTitle, subFont, maxW), headerRect.X + pad, headerRect.Y + Scale(30, scale), subFont, TextSecondaryArgb);
    }

    private void RenderFooter(ICompositor compositor, UiRect footerRect, int scale) {
        compositor.FillRect(footerRect, FooterSurfaceArgb);
        compositor.FillRect(new UiRect(footerRect.X, footerRect.Y, footerRect.Width, 1), BorderArgb);

        int btnFont = ScaleFont(13, scale);
        for (int index = 0; index < _controls.Count; index++) {
            UiControl control = _controls[index];
            string? label = control.Kind switch {
                ControlKind.CancelOrClose => _step == WizardStep.Complete ? "Close" : "Cancel",
                ControlKind.NextStep => "Next >",
                ControlKind.PrevStep => "< Back",
                ControlKind.RefreshTargets => "Refresh",
                ControlKind.InstallNow => "Install Now",
                ControlKind.RebootNow => "Reboot",
                ControlKind.ShutdownNow => "Shutdown",
                _ => null
            };
            if (label is null) {
                continue;
            }

            bool isPrimary = control.Kind is ControlKind.NextStep or ControlKind.InstallNow;
            DrawButton(compositor, control.Rect, label, btnFont, isPrimary, _hoveredControlIndex == index, control.Enabled);
        }
    }

    private void RenderWelcomeStep(ICompositor compositor, UiRect contentRect, int pad, int scale) {
        int headFont = ScaleFont(15, scale);
        int bodyFont = ScaleFont(13, scale);
        int lineH = compositor.MeasureTextHeight(bodyFont) + Scale(4, scale);
        int maxW = Math.Max(80, contentRect.Width - pad * 2);

        BootEnvironmentInfo bootInfo = _bootEnvironment.GetInfo();
        int y = contentRect.Y + pad;

        UiRect statusCard = new(contentRect.X + pad, y, maxW, Scale(74, scale));
        compositor.FillRect(statusCard, CardSurfaceArgb);
        compositor.DrawRectOutline(statusCard, BorderArgb, 1);

        string modeText = $"Boot Mode: {bootInfo.Mode}  |  Live Media: {(bootInfo.IsLiveBootMedia ? "Yes" : "No")}";
        string diskText = bootInfo.HasInstalledOsOnDisk
            ? $"Existing Disk Install: {bootInfo.InstalledSystemDriveRoot}"
            : "Existing Disk Install: None detected";
        string assetText = $"Embedded Backup Assets: {bootInfo.EmbeddedAssetCount} file(s) ready in kernel image";

        int cardPad = Scale(10, scale);
        int cardMaxW = Math.Max(60, statusCard.Width - cardPad * 2);
        compositor.DrawText(ClipText(compositor, modeText, bodyFont, cardMaxW), statusCard.X + cardPad, statusCard.Y + Scale(8, scale), bodyFont, TextAccentArgb);
        compositor.DrawText(ClipText(compositor, diskText, bodyFont, cardMaxW), statusCard.X + cardPad, statusCard.Y + Scale(28, scale), bodyFont, TextPrimaryArgb);
        compositor.DrawText(ClipText(compositor, assetText, bodyFont, cardMaxW), statusCard.X + cardPad, statusCard.Y + Scale(48, scale), bodyFont, TextSecondaryArgb);

        y = statusCard.Bottom + Scale(16, scale);
        compositor.DrawText(ClipText(compositor, "What this installer does:", headFont, maxW), contentRect.X + pad, y, headFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(headFont) + Scale(8, scale);

        string[] bullets = new[] {
            "- Prepares a target drive (existing FAT volume or newly formatted disk).",
            "- Creates standard Windows\\, Yindows\\Config\\, and Users\\ directory layout.",
            "- Deploys embedded Segoe UI font, wallpapers, cursor, and Start logo.",
            "- Seeds system.reg.a/.b, accounts.reg.a/.b, and Yindows\\install.meta.",
            "- Live OS remains usable without installing; click Next to continue."
        };
        for (int index = 0; index < bullets.Length; index++) {
            compositor.DrawText(ClipText(compositor, bullets[index], bodyFont, maxW), contentRect.X + pad, y, bodyFont, TextSecondaryArgb);
            y += lineH;
        }
    }

    private void RenderSelectTargetStep(ICompositor compositor, UiRect contentRect, int pad, int scale) {
        int headFont = ScaleFont(14, scale);
        int bodyFont = ScaleFont(12, scale);
        int maxW = Math.Max(80, contentRect.Width - pad * 2);

        compositor.DrawText(
            ClipText(compositor, "Choose the partition or disk where Yggdrasil OS should be installed:", headFont, maxW),
            contentRect.X + pad,
            contentRect.Y + Scale(12, scale),
            headFont,
            TextPrimaryArgb);

        if (_targets.Length == 0) {
            compositor.DrawText(
                ClipText(compositor, _statusMessage.Length > 0 ? _statusMessage : "No writable volumes or eligible disks found.", bodyFont, maxW),
                contentRect.X + pad,
                contentRect.Y + Scale(48, scale),
                bodyFont,
                TextSecondaryArgb);
            return;
        }

        for (int index = 0; index < _controls.Count; index++) {
            UiControl control = _controls[index];
            if (control.Kind == ControlKind.SelectTargetRow && control.Index >= 0 && control.Index < _targets.Length) {
                InstallTargetInfo target = _targets[control.Index];
                bool isSelected = control.Index == _selectedTargetIndex;
                bool isHovered = index == _hoveredControlIndex;

                uint fill = isSelected ? ItemSelectedArgb : isHovered ? ButtonHoverArgb : CardSurfaceArgb;
                uint border = isSelected ? AccentArgb : BorderArgb;
                compositor.FillRect(control.Rect, fill);
                compositor.DrawRectOutline(control.Rect, border, 1);

                string badge = target.IsRecommended ? " [Recommended]" : target.HasExistingInstall ? " [Existing]" : target.RequiresFormat ? " [Format]" : string.Empty;
                string line1 = ClipText(compositor, target.Description + badge, bodyFont, Math.Max(60, control.Rect.Width - Scale(16, scale)));
                string line2 = target.Kind == InstallTargetKind.ExistingVolume
                    ? $"Size: {FormatSize(target.TotalBytes)} | Free: {FormatSize(target.FreeBytes)}"
                    : $"Raw Disk #{target.DiskIndex} | Capacity: {FormatSize(target.TotalBytes)} | GPT/FAT layout will be created";
                line2 = ClipText(compositor, line2, bodyFont, Math.Max(60, control.Rect.Width - Scale(16, scale)));

                compositor.DrawText(line1, control.Rect.X + Scale(8, scale), control.Rect.Y + Scale(5, scale), bodyFont, TextPrimaryArgb);
                compositor.DrawText(line2, control.Rect.X + Scale(8, scale), control.Rect.Y + Scale(22, scale), bodyFont, TextSecondaryArgb);
            } else if (control.Kind == ControlKind.ModeCleanInstall) {
                DrawButton(compositor, control.Rect, "Clean Install (Format + Boot)", bodyFont, isPrimary: _cleanFormatDisk, _hoveredControlIndex == index, enabled: true);
            } else if (control.Kind == ControlKind.ModeInPlaceUpdate) {
                DrawButton(compositor, control.Rect, "Update Files Only (Keep Disk)", bodyFont, isPrimary: !_cleanFormatDisk, _hoveredControlIndex == index, enabled: true);
            } else if (control.Kind == ControlKind.ToggleOverwrite) {
                DrawCheckBox(compositor, control.Rect, bodyFont, _overwriteExisting, "Confirm overwriting existing Yindows files (keeps partitions)", _hoveredControlIndex == index);
            } else if (control.Kind == ControlKind.FocusFormatInput) {
                int warnH = Scale(20, scale);
                UiRect warnRect = new(contentRect.X + pad, control.Rect.Y - Scale(4, scale) - warnH, maxW, warnH);
                compositor.FillRect(warnRect, WarningFillArgb);
                compositor.DrawRectOutline(warnRect, WarningBorderArgb, 1);
                string diskNote = SelectedTarget?.DiskIndex is int idx
                    ? $"WARNING: Clean install formats Disk {idx} (erases all existing files/partitions)."
                    : "WARNING: Formatting permanently erases this disk.";
                int warnTextH = compositor.MeasureTextHeight(bodyFont);
                compositor.DrawText(
                    ClipText(compositor, diskNote, bodyFont, Math.Max(40, maxW - 10)),
                    warnRect.X + 5,
                    warnRect.Y + Math.Max(1, (warnH - warnTextH) / 2),
                    bodyFont,
                    TextPrimaryArgb);

                int labelTextH = compositor.MeasureTextHeight(bodyFont);
                compositor.DrawText(
                    "Type FORMAT:",
                    contentRect.X + pad,
                    control.Rect.Y + Math.Max(2, (control.Rect.Height - labelTextH) / 2),
                    bodyFont,
                    TextPrimaryArgb);
                DrawTextBox(compositor, control.Rect, _formatConfirmText, bodyFont, focused: _focusedField == 0, mask: false);
            }
        }
    }

    private void RenderConfigureStep(ICompositor compositor, UiRect contentRect, int pad, int scale) {
        int headFont = ScaleFont(14, scale);
        int bodyFont = ScaleFont(12, scale);
        int maxW = Math.Max(80, contentRect.Width - pad * 2);

        compositor.DrawText(
            ClipText(compositor, "Initial OS Settings & Account Options:", headFont, maxW),
            contentRect.X + pad,
            contentRect.Y + Scale(12, scale),
            headFont,
            TextPrimaryArgb);

        for (int index = 0; index < _controls.Count; index++) {
            UiControl control = _controls[index];
            switch (control.Kind) {
                case ControlKind.FocusUserInput:
                    compositor.DrawText("Primary Username (optional):", contentRect.X + pad, control.Rect.Y + Scale(6, scale), bodyFont, _createConfig ? TextPrimaryArgb : TextMutedArgb);
                    DrawTextBox(compositor, control.Rect, _adminUsername, bodyFont, focused: _createConfig && _focusedField == 0, mask: false);
                    break;

                case ControlKind.FocusPassInput:
                    compositor.DrawText("Password (optional):", contentRect.X + pad, control.Rect.Y + Scale(6, scale), bodyFont, _createConfig ? TextPrimaryArgb : TextMutedArgb);
                    DrawTextBox(compositor, control.Rect, _adminPassword, bodyFont, focused: _createConfig && _focusedField == 1, mask: true);
                    break;

                case ControlKind.ToggleUserRole: {
                    string roleLabel = _initialUserPrivilege == PrivilegeLevel.Admin
                        ? "Account Role: Administrator (Click for Standard)"
                        : "Account Role: Standard [Recommended]";
                    DrawButton(compositor, control.Rect, roleLabel, bodyFont, isPrimary: false, _hoveredControlIndex == index, control.Enabled);
                    break;
                }

                case ControlKind.ToggleCopyAssets:
                    DrawCheckBox(compositor, control.Rect, bodyFont, _copyAssets, "Deploy embedded backup assets (fonts & wallpapers)", _hoveredControlIndex == index);
                    break;

                case ControlKind.ToggleCreateConfig:
                    DrawCheckBox(compositor, control.Rect, bodyFont, _createConfig, "Create default registry hives & local accounts", _hoveredControlIndex == index);
                    break;

                case ControlKind.ToggleTimeFormat:
                    DrawCheckBox(compositor, control.Rect, bodyFont, _use24Hour, "Use 24-hour clock format (default off = 12-hour)", _hoveredControlIndex == index);
                    break;
            }
        }

        InstallTargetInfo? target = SelectedTarget;
        int summaryY = contentRect.Bottom - Scale(56, scale);
        UiRect summaryBox = new(contentRect.X + pad, summaryY, maxW, Scale(44, scale));
        compositor.FillRect(summaryBox, CardSurfaceArgb);
        compositor.DrawRectOutline(summaryBox, BorderArgb, 1);

        string targetDesc = target is null
            ? "No target selected"
            : target.Kind == InstallTargetKind.ExistingVolume
                ? $"Target: {target.DriveLetter}:\\ (Overwrite={(_overwriteExisting ? "Yes" : "No")})"
                : $"Target: Format Disk #{target.DiskIndex} ({target.DeviceName})";
        string tzDesc = string.IsNullOrWhiteSpace(_adminUsername)
            ? $"Timezone: {_timeService.CurrentTimeZoneId}  |  SYSTEM stays interactive for login"
            : $"Timezone: {_timeService.CurrentTimeZoneId}  |  SYSTEM becomes recovery/UAC-only";
        compositor.DrawText(ClipText(compositor, targetDesc, bodyFont, maxW - 16), summaryBox.X + Scale(8, scale), summaryBox.Y + Scale(6, scale), bodyFont, TextPrimaryArgb);
        compositor.DrawText(ClipText(compositor, tzDesc, bodyFont, maxW - 16), summaryBox.X + Scale(8, scale), summaryBox.Y + Scale(23, scale), bodyFont, TextSecondaryArgb);
    }

    private void RenderCompleteStep(ICompositor compositor, UiRect contentRect, int pad, int scale) {
        int headFont = ScaleFont(14, scale);
        int bodyFont = ScaleFont(12, scale);
        int maxW = Math.Max(80, contentRect.Width - pad * 2);

        InstallResult? result = _lastResult;
        bool ok = result?.Success == true;

        UiRect banner = new(contentRect.X + pad, contentRect.Y + Scale(12, scale), maxW, Scale(54, scale));
        compositor.FillRect(banner, ok ? SuccessFillArgb : ErrorFillArgb);
        compositor.DrawRectOutline(banner, ok ? SuccessBorderArgb : ErrorBorderArgb, 1);

        string title = ok
            ? "Installation Completed"
            : result?.IsVolumePopulated == true
                ? "Installation Failed (Not Bootable)"
                : "Installation Failed";
        string summary = result?.Summary ?? _statusMessage;
        compositor.DrawText(title, banner.X + Scale(10, scale), banner.Y + Scale(7, scale), headFont, TextPrimaryArgb);
        compositor.DrawText(ClipText(compositor, summary, bodyFont, Math.Max(60, banner.Width - Scale(20, scale))), banner.X + Scale(10, scale), banner.Y + Scale(29, scale), bodyFont, TextPrimaryArgb);

        int logBarY = contentRect.Y + Scale(76, scale);
        compositor.DrawText("Install Log:", contentRect.X + pad, logBarY + Scale(4, scale), bodyFont, TextSecondaryArgb);

        for (int index = 0; index < _controls.Count; index++) {
            UiControl control = _controls[index];
            if (control.Kind == ControlKind.LogScrollUp) {
                DrawButton(compositor, control.Rect, "Up", bodyFont, isPrimary: false, _hoveredControlIndex == index, enabled: _logScrollOffset > 0);
            } else if (control.Kind == ControlKind.LogScrollDown) {
                bool canDown = result is not null && _logScrollOffset + 1 < result.LogLines.Length;
                DrawButton(compositor, control.Rect, "Down", bodyFont, isPrimary: false, _hoveredControlIndex == index, enabled: canDown);
            }
        }

        int logTop = logBarY + Scale(28, scale);
        int logH = Math.Max(40, contentRect.Bottom - pad - logTop);
        UiRect logBox = new(contentRect.X + pad, logTop, maxW, logH);
        compositor.FillRect(logBox, InputSurfaceArgb);
        compositor.DrawRectOutline(logBox, BorderArgb, 1);

        if (result is null || result.LogLines.Length == 0) {
            return;
        }

        int lineH = compositor.MeasureTextHeight(bodyFont) + Scale(3, scale);
        int y = logBox.Y + Scale(6, scale);
        for (int index = _logScrollOffset; index < result.LogLines.Length; index++) {
            if (y + lineH > logBox.Bottom - Scale(4, scale)) {
                break;
            }
            string line = ClipText(compositor, result.LogLines[index], bodyFont, Math.Max(40, logBox.Width - Scale(16, scale)));
            compositor.DrawText(line, logBox.X + Scale(8, scale), y, bodyFont, TextSecondaryArgb);
            y += lineH;
        }
    }

    private static void DrawButton(
        ICompositor compositor,
        UiRect rect,
        string text,
        int fontSize,
        bool isPrimary,
        bool isHovered,
        bool enabled
    ) {
        uint fill = !enabled
            ? DisabledFillArgb
            : isPrimary
                ? (isHovered ? AccentHoverArgb : AccentArgb)
                : (isHovered ? ButtonHoverArgb : ButtonSurfaceArgb);
        uint border = !enabled ? BorderArgb : isPrimary ? AccentHoverArgb : BorderArgb;
        uint textColor = enabled ? TextPrimaryArgb : TextMutedArgb;

        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, border, 1);
        int tw = compositor.MeasureTextWidth(text, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        int tx = rect.X + Math.Max(4, (rect.Width - tw) / 2);
        int ty = rect.Y + Math.Max(2, (rect.Height - th) / 2);
        compositor.DrawText(ClipText(compositor, text, fontSize, Math.Max(16, rect.Width - 8)), tx, ty, fontSize, textColor);
    }

    private static void DrawCheckBox(
        ICompositor compositor,
        UiRect rect,
        int fontSize,
        bool isChecked,
        string label,
        bool isHovered
    ) {
        if (isHovered) {
            compositor.FillRect(rect, CardSurfaceArgb);
        }

        int boxSize = Math.Clamp(rect.Height - 10, 12, 18);
        UiRect box = new(rect.X + 2, rect.Y + (rect.Height - boxSize) / 2, boxSize, boxSize);
        compositor.FillRect(box, isChecked ? AccentArgb : InputSurfaceArgb);
        compositor.DrawRectOutline(box, isChecked ? AccentHoverArgb : BorderArgb, 1);
        if (isChecked) {
            compositor.FillRect(new UiRect(box.X + 3, box.Y + 3, Math.Max(4, box.Width - 6), Math.Max(4, box.Height - 6)), TextPrimaryArgb);
        }

        int textX = box.Right + 8;
        int th = compositor.MeasureTextHeight(fontSize);
        int textY = rect.Y + Math.Max(0, (rect.Height - th) / 2);
        compositor.DrawText(ClipText(compositor, label, fontSize, Math.Max(20, rect.Right - textX - 4)), textX, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawTextBox(
        ICompositor compositor,
        UiRect rect,
        string value,
        int fontSize,
        bool focused,
        bool mask
    ) {
        compositor.FillRect(rect, InputSurfaceArgb);
        compositor.DrawRectOutline(rect, focused ? InputFocusBorderArgb : BorderArgb, 1);
        string shown = mask && value.Length > 0 ? new string('*', value.Length) : value;
        if (focused) {
            shown += "_";
        }
        int th = compositor.MeasureTextHeight(fontSize);
        int ty = rect.Y + Math.Max(2, (rect.Height - th) / 2);
        compositor.DrawText(ClipText(compositor, shown, fontSize, Math.Max(16, rect.Width - 12)), rect.X + 6, ty, fontSize, TextPrimaryArgb);
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (string.IsNullOrEmpty(text) || compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    private static string FormatSize(ulong bytes) {
        const ulong kib = 1024UL;
        const ulong mib = 1024UL * 1024UL;
        const ulong gib = 1024UL * 1024UL * 1024UL;
        if (bytes >= gib) {
            ulong tenths = (bytes * 10UL + gib / 2) / gib;
            return $"{(tenths / 10).ToString(CultureInfo.InvariantCulture)}.{(tenths % 10).ToString(CultureInfo.InvariantCulture)} GiB";
        }
        if (bytes >= mib) {
            ulong tenths = (bytes * 10UL + mib / 2) / mib;
            return $"{(tenths / 10).ToString(CultureInfo.InvariantCulture)}.{(tenths % 10).ToString(CultureInfo.InvariantCulture)} MiB";
        }
        ulong k = Math.Max(1UL, bytes / kib);
        return $"{k.ToString(CultureInfo.InvariantCulture)} KiB";
    }

    private static int Scale(int dp, int scalePercent) {
        return Math.Max(1, (dp * scalePercent + 50) / 100);
    }

    private static int ScaleFont(int dp, int scalePercent) {
        return Math.Clamp(Math.Max(10, (dp * scalePercent + 50) / 100), 10, 48);
    }

    /* :: :: Rendering Helpers :: END :: */
}
