#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Settings;

public enum SettingsPage {
    Display = 0,
    Personalization = 1,
    TimeAndLanguage = 2,
    Accounts = 3,
    Network = 4,
}

public sealed class SettingsClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const string DisplayWidthRegistryKey = @"HKLM\System\Display\Width";
    private const string DisplayHeightRegistryKey = @"HKLM\System\Display\Height";
    private const string DisplayScaleRegistryKey = @"HKLM\System\Display\ScalePercent";
    private const string DefaultDesktopWallpaperPath = @"C:\Windows\Web\Wallpaper\Windows\img0.png";
    private const string DefaultLockWallpaperPath = @"C:\Windows\Web\Screen\img100.png";
    private const int ItemsPerPage = 6;
    private const int DisplayItemsPerPage = 5;
    private const int AccountsPerPage = 3;
    private const int MaxAccountInputLength = 32;
    private const int StatusTimeoutSeconds = 5;

    private static readonly int?[] ScaleOptions = { null, 100, 125, 150, 175, 200 };
    private static readonly int[] LiveFpsOptions = { 10, 15, 20, 30 };
    private static readonly (string Label, string PackId, BackgroundMode Mode)[] BuiltInLiveScenes = {
        ("Aurora", "procedural.aurora", BackgroundMode.LiveAnimated),
        ("Ocean", "procedural.ocean", BackgroundMode.LiveAnimated),
        ("Starfield", "procedural.cosmos", BackgroundMode.LiveAnimated),
        ("Solar 24h", "procedural.solar", BackgroundMode.DynamicTimeOfDay),
    };

    private const uint SidebarSurfaceArgb = 0xFF252528u;
    private const uint ContentSurfaceArgb = 0xFF1E1E20u;
    private const uint CardSurfaceArgb = 0xFF2A2A2Eu;
    private const uint ItemSurfaceArgb = 0xFF2D2D32u;
    private const uint ItemSelectedArgb = 0xFF005A9Eu;
    private const uint ItemHoverArgb = 0xFF3A3A40u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint AccentHoverArgb = 0xFF1A8CE6u;
    private const uint BorderArgb = 0xFF424248u;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFB8B8C0u;
    private const uint StatusSuccessArgb = 0xFF6CCB5Fu;
    private const uint StatusWarningArgb = 0xFFF2C94Cu;
    private const uint StatusErrorArgb = 0xFFFF6B6Bu;

    private static readonly (string Name, string Hex, uint Argb)[] ColorSwatches = {
        ("Win Blue", "#005A9E", 0xFF005A9Eu),
        ("Accent", "#0078D7", 0xFF0078D7u),
        ("Midnight", "#1B1B2F", 0xFF1B1B2Fu),
        ("Forest", "#107C10", 0xFF107C10u),
        ("Plum", "#744DA9", 0xFF744DA9u),
        ("Magenta", "#B4009E", 0xFFB4009Eu),
        ("Amber", "#D83B01", 0xFFD83B01u),
        ("Charcoal", "#2D2D30", 0xFF2D2D30u),
    };

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ActionKind {
        None,
        NavPage,
        SelectDisplayScale,
        SelectResolution,
        DisplayPrevPage,
        DisplayNextPage,
        ApplyDisplay,
        ResetDisplayAuto,
        PersonalizationTargetDesktop,
        PersonalizationTargetLock,
        PersonalizationDefaultImage,
        PersonalizationSelectLivePack,
        PersonalizationBehaviorSettle,
        PersonalizationBehaviorAlways,
        PersonalizationFps,
        PersonalizationSwatch,
        SelectTimeZone,
        TimePrevPage,
        TimeNextPage,
        ApplyTimeZone,
        ClockFormat12,
        ClockFormat24,
        SelectAccount,
        AccountPrevPage,
        AccountNextPage,
        ToggleAccountRole,
        ToggleAccountInteractive,
        ToggleNewUserRole,
        ToggleNewUserInteractive,
        FocusUsernameBox,
        FocusPasswordBox,
        CreateAccount,
        SetAccountPassword,
        DeleteAccount,
        ElevateOrDropUac,
    }

    private readonly record struct UiActionButton(UiRect Rect, ActionKind Kind, int Index);

    private enum AccountField {
        None,
        Username,
        Password,
    }

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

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
    private readonly NetworkSettingsTab _networkTab;
    private readonly List<UiActionButton> _buttons = new();

    private IWindowHost? _host;
    private ICompositor? _lastCompositor;
    private bool _needsCompositorLayout = true;
    private UiRect _clientBounds;
    private int _lastScalePercent = 100;

    private SettingsPage _activePage = SettingsPage.Display;
    private string _statusMessage = string.Empty;
    private uint _statusColorArgb = TextSecondaryArgb;
    private DateTime _lastKnownTime = DateTime.MinValue;
    private DateTime _statusExpiresAt = DateTime.MinValue;
    private bool _statusNeedsStartTimestamp;
    private int _hoveredButtonIndex = -1;

    private int _selectedResolutionIndex;
    private int _displayPageIndex;
    private int _displayVisibleCount = DisplayItemsPerPage;
    private int _displayScaleSectionY;
    private int _displayModesSectionY;

    private bool _personalizationTargetLock;

    private int _selectedTimeZoneIndex;
    private int _timeZonePageIndex;
    private int _timeVisibleCount = ItemsPerPage;
    private int _lastClockSecond = -1;

    private int _selectedAccountIndex;
    private int _accountPageIndex;
    private int _accountsVisibleCount = AccountsPerPage;
    private AccountField _focusedAccountField = AccountField.Username;
    private readonly TextEditState _usernameEdit = new(MaxAccountInputLength);
    private readonly TextEditState _passwordEdit = new(MaxAccountInputLength, isPassword: true);
    private PrivilegeLevel _newUserPrivilege = PrivilegeLevel.Standard;
    private bool _newUserInteractive = true;
    private string? _elevatedByUsername;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public SettingsClient(
        IDisplayModeController displayMode,
        IRegistryService registry,
        IAssetService assets,
        ITimeService time,
        IAccountService accounts,
        ISessionManager sessionManager,
        IKernelLog? log = null,
        IUserVaultService? vault = null,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null,
        INetworkService? network = null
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
        _networkTab = new NetworkSettingsTab(
            network,
            _registry,
            IsActiveSessionElevated,
            SetStatus,
            () => _host?.Invalidate(),
            _clipboard,
            _contextMenu
        );
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public SettingsPage ActivePage => _activePage;
    public string StatusMessage => _statusMessage;
    public int SelectedResolutionIndex => _selectedResolutionIndex;
    public bool IsPersonalizationTargetLock => _personalizationTargetLock;
    public int SelectedTimeZoneIndex => _selectedTimeZoneIndex;
    public int SelectedAccountIndex => _selectedAccountIndex;
    public bool IsUacElevated => _elevatedByUsername is not null;
    public string? ElevatedByUsername => _elevatedByUsername;
    public bool IsOpen => _host is not null;
    public NetworkSettingsTab NetworkTab => _networkTab;

    public IReadOnlyList<UiRect> GetButtonBoundsSnapshot() {
        UiRect[] snapshot = new UiRect[_buttons.Count];
        for (int i = 0; i < _buttons.Count; i++) {
            snapshot[i] = _buttons[i].Rect;
        }
        return snapshot;
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _elevatedByUsername = null;
        _host.SetTitle("Settings");
        ClearStatus();
        SyncSelectionState();
        _log?.Info("Settings", "Opened Settings window.");
    }

    public void OnClose() {
        _buttons.Clear();
        _hoveredButtonIndex = -1;
        _elevatedByUsername = null;
        ClearStatus();
        _host = null;
        _log?.Info("Settings", "Closed Settings window.");
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        RebuildButtons();
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        _lastKnownTime = localNow;
        if (_statusNeedsStartTimestamp && !string.IsNullOrEmpty(_statusMessage)) {
            _statusExpiresAt = localNow.AddSeconds(StatusTimeoutSeconds);
            _statusNeedsStartTimestamp = false;
        } else if (!string.IsNullOrEmpty(_statusMessage) && _statusExpiresAt != DateTime.MinValue && localNow >= _statusExpiresAt) {
            ClearStatus();
        }

        if (_activePage == SettingsPage.TimeAndLanguage && localNow.Second != _lastClockSecond) {
            _lastClockSecond = localNow.Second;
            _host?.Invalidate();
        }

        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        if (_buttons.Count == 0) {
            RebuildButtons();
        }

        int nextHover = FindHoveredButtonIndex(input.MouseX, input.MouseY);
        if (nextHover != _hoveredButtonIndex) {
            _hoveredButtonIndex = nextHover;
            _host?.Invalidate();
        }

        if (input.LeftJustPressed && nextHover >= 0 && nextHover < _buttons.Count) {
            ExecuteButtonAction(_buttons[nextHover]);
        }

        if (_activePage == SettingsPage.Network) {
            bool tabChanged = _networkTab.HandlePointer(input);
            if (isFocused && input.Keys.Count > 0 && _networkTab.HandleKeyInput(input.Keys)) {
                tabChanged = true;
            }
            if (tabChanged) {
                _host?.Invalidate();
            }
            return;
        }

        if (input.RightJustPressed && _contextMenu is not null && nextHover >= 0 && nextHover < _buttons.Count && _activePage == SettingsPage.Accounts) {
            UiActionButton btn = _buttons[nextHover];
            if (btn.Kind == ActionKind.FocusUsernameBox || btn.Kind == ActionKind.FocusPasswordBox) {
                bool isPwd = btn.Kind == ActionKind.FocusPasswordBox;
                _focusedAccountField = isPwd ? AccountField.Password : AccountField.Username;
                TextEditState field = isPwd ? _passwordEdit : _usernameEdit;
                bool canPaste = _clipboard is not null && _clipboard.TryGetText(out _);
                _contextMenu.Show(input.MouseX, input.MouseY, new ContextMenuItem[] {
                    new("cut", "Cut", "Ctrl+X", !isPwd && field.HasSelection && _clipboard is not null, false, () => {
                        _clipboard?.SetText(field.GetSelectedText());
                        field.DeleteSelection();
                        _host?.Invalidate();
                    }),
                    new("copy", "Copy", "Ctrl+C", !isPwd && field.HasSelection && _clipboard is not null, false, () => {
                        _clipboard?.SetText(field.GetSelectedText());
                    }),
                    new("paste", "Paste", "Ctrl+V", canPaste, false, () => {
                        if (_clipboard is not null && _clipboard.TryGetText(out string p)) {
                            field.InsertText(p);
                            _host?.Invalidate();
                        }
                    }),
                    new("selall", "Select All", "Ctrl+A", field.Text.Length > 0, false, () => {
                        field.SelectAll();
                        _host?.Invalidate();
                    }),
                });
                return;
            }
        }

        if (isFocused && _activePage == SettingsPage.Accounts && input.Keys.Count > 0) {
            if (HandleAccountsKeyInput(input.Keys)) {
                _host?.Invalidate();
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        _lastCompositor = compositor;
        bool boundsChanged = _clientBounds != clientBounds;
        _clientBounds = clientBounds;
        if (boundsChanged || _needsCompositorLayout || _lastScalePercent != compositor.ScalePercent || _buttons.Count == 0) {
            _lastScalePercent = compositor.ScalePercent;
            RebuildButtons(compositor);
        }

        int sidebarWidth = Math.Min(compositor.Scale(200), clientBounds.Width / 2);
        UiRect sidebarRect = new(clientBounds.X, clientBounds.Y, sidebarWidth, clientBounds.Height);
        UiRect contentRect = new(sidebarRect.Right, clientBounds.Y, Math.Max(1, clientBounds.Width - sidebarRect.Width), clientBounds.Height);

        compositor.FillRect(sidebarRect, SidebarSurfaceArgb);
        compositor.FillRect(contentRect, ContentSurfaceArgb);
        compositor.FillRect(new UiRect(sidebarRect.Right - 1, clientBounds.Y, 1, clientBounds.Height), BorderArgb);

        try {
            compositor.SetClipRect(sidebarRect);
            RenderSidebar(compositor, sidebarRect);

            compositor.SetClipRect(contentRect);
            RenderActivePageContent(compositor, contentRect);
            RenderStatusBanner(compositor, contentRect);
        } finally {
            compositor.SetClipRect(clientBounds);
        }
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Public Testable Operations :: START :: */

    public void SelectPage(SettingsPage page) {
        _activePage = page;
        _hoveredButtonIndex = -1;
        ClearStatus();
        SyncSelectionState();
        RebuildButtons();
        _host?.Invalidate();
    }

    public int? GetConfiguredDisplayScale() {
        int saved = _registry.GetInt(DisplayScaleRegistryKey, 0);
        return saved > 0 ? Math.Clamp(saved, 75, 250) : null;
    }

    public bool ApplyDisplayScale(int? scalePercent) {
        if (!scalePercent.HasValue || scalePercent.Value <= 0) {
            _registry.DeleteKey(DisplayScaleRegistryKey);
            bool savedAuto = _registry.Save();
            SetStatus(
                savedAuto && !_registry.IsVolatileFallback
                    ? "Display scale set to Auto and saved."
                    : "Display scale set to Auto in volatile memory.",
                StatusSuccessArgb
            );
            _host?.RequestDisplayRefresh();
            return true;
        }

        int clamped = Math.Clamp(scalePercent.Value, 75, 250);
        _registry.SetInt(DisplayScaleRegistryKey, clamped);
        bool saved = _registry.Save();
        SetStatus(
            saved && !_registry.IsVolatileFallback
                ? $"Display scale set to {clamped}% and saved."
                : $"Display scale set to {clamped}% in volatile memory.",
            StatusSuccessArgb
        );
        _host?.RequestDisplayRefresh();
        return true;
    }

    public bool ApplyResolutionByIndex(int index) {
        IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
        if (index < 0 || index >= modes.Count) {
            SetStatus("Select a display resolution first.", StatusWarningArgb);
            return false;
        }

        DisplayResolution chosen = modes[index];
        if (!_displayMode.TrySelectResolution(chosen.Width, chosen.Height, out string message)) {
            SetStatus(message, StatusWarningArgb);
            return false;
        }

        _registry.SetInt(DisplayWidthRegistryKey, chosen.Width);
        _registry.SetInt(DisplayHeightRegistryKey, chosen.Height);
        bool saved = _registry.Save();
        SetStatus(
            saved && !_registry.IsVolatileFallback
                ? $"Applied {chosen.Width}x{chosen.Height} and saved."
                : $"Applied {chosen.Width}x{chosen.Height} in volatile memory.",
            StatusSuccessArgb
        );
        _host?.RequestDisplayRefresh();
        return true;
    }

    public void ResetResolutionAuto() {
        _displayMode.ClearPreferredResolution();
        _registry.DeleteKey(DisplayWidthRegistryKey);
        _registry.DeleteKey(DisplayHeightRegistryKey);
        bool saved = _registry.Save();
        SetStatus(
            saved && !_registry.IsVolatileFallback
                ? "Reset display resolution to Automatic (effective next graphical start)."
                : "Reset display resolution to Automatic in volatile memory.",
            StatusSuccessArgb
        );
        _host?.Invalidate();
    }

    public bool ApplyDefaultBackgroundImage(bool forLockScreen) {
        string error;
        bool ok = forLockScreen
            ? _assets.SetLockBackgroundImage(DefaultLockWallpaperPath, out error)
            : _assets.SetDesktopBackgroundImage(DefaultDesktopWallpaperPath, out error);

        if (!ok) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        string label = forLockScreen ? "Lock Screen" : "Desktop";
        SetStatus($"Set {label} wallpaper to default image.", StatusSuccessArgb);
        if (!forLockScreen) {
            _host?.RequestDesktopBackgroundRefresh();
        }
        return true;
    }

    public bool ApplyBackgroundColor(bool forLockScreen, string hexColor) {
        string error;
        bool ok = forLockScreen
            ? _assets.SetLockBackgroundColor(hexColor, out error)
            : _assets.SetDesktopBackgroundColor(hexColor, out error);

        if (!ok) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        string label = forLockScreen ? "Lock Screen" : "Desktop";
        SetStatus($"Set {label} solid background to {hexColor}.", StatusSuccessArgb);
        if (!forLockScreen) {
            _host?.RequestDesktopBackgroundRefresh();
        }
        return true;
    }

    public bool ApplyLiveBackground(bool forLockScreen, string packId, BackgroundMode mode) {
        string error;
        bool ok = forLockScreen
            ? _assets.SetLockLiveBackground(packId, mode, out error)
            : _assets.SetDesktopLiveBackground(packId, mode, out error);

        if (!ok) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        string label = forLockScreen ? "Lock Screen" : "Desktop";
        string modeLabel = mode == BackgroundMode.DynamicTimeOfDay ? "Dynamic" : "Live";
        SetStatus($"Set {label} to {modeLabel} scene '{packId}'.", StatusSuccessArgb);
        if (!forLockScreen) {
            _host?.RequestDesktopBackgroundRefresh();
        } else {
            _host?.Invalidate();
        }
        return true;
    }

    public bool ApplyLiveDesktopBehavior(LiveDesktopBehavior behavior) {
        if (!_assets.SetLiveDesktopBehavior(behavior, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        string text = behavior == LiveDesktopBehavior.AlwaysAnimate ? "Always Animate" : "Settle on Unlock";
        SetStatus($"Desktop live motion set to {text}.", StatusSuccessArgb);
        _host?.RequestDesktopBackgroundRefresh();
        return true;
    }

    public bool ApplyLiveTargetFps(int fps) {
        int clamped = Math.Clamp(fps, 5, 30);
        if (!_assets.SetLiveTargetFps(clamped, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        SetStatus($"Live background frame cap set to {clamped} FPS.", StatusSuccessArgb);
        _host?.RequestDesktopBackgroundRefresh();
        return true;
    }

    public bool ApplyTimeZoneByIndex(int index) {
        IReadOnlyList<TimeZoneSummary> zones = _time.GetAvailableTimeZones();
        if (index < 0 || index >= zones.Count) {
            SetStatus("Select a timezone first.", StatusWarningArgb);
            return false;
        }

        if (!_time.TrySetTimeZone(zones[index].Id, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        SetStatus($"Timezone set to {zones[index].Id}.", StatusSuccessArgb);
        return true;
    }

    public bool SetClockFormat(bool use24Hour) {
        if (!_time.TrySetUse24HourClock(use24Hour, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        SetStatus($"Clock format set to {(use24Hour ? "24-hour" : "12-hour (AM/PM)")}.", StatusSuccessArgb);
        return true;
    }

    public bool IsActiveSessionElevated() {
        if (_elevatedByUsername is not null) {
            return true;
        }
        UserAccount? active = _sessionManager.ActiveAccount;
        return active is not null && (active.PrivilegeLevel == PrivilegeLevel.System || active.PrivilegeLevel == PrivilegeLevel.Admin);
    }

    public bool TryElevateWithCredentials(string username, string? password) {
        if (string.IsNullOrWhiteSpace(username)) {
            SetStatus("Enter an Administrator username and password, then click Elevate (UAC).", StatusWarningArgb);
            return false;
        }

        if (!_accounts.VerifyCredentials(username, password, out UserAccount? account, out string error)
            || account is null) {
            SetStatus(string.IsNullOrEmpty(error) ? "Invalid credentials." : error, StatusErrorArgb);
            return false;
        }

        if (account.PrivilegeLevel != PrivilegeLevel.Admin && account.PrivilegeLevel != PrivilegeLevel.System) {
            SetStatus($"Account '{account.Username}' does not have Administrator privileges.", StatusWarningArgb);
            return false;
        }

        _elevatedByUsername = account.Username;
        _passwordEdit.Clear();
        SetStatus($"UAC elevated via '{account.Username}' ({account.PrivilegeLevel}) for this Settings session.", StatusSuccessArgb);
        RebuildButtons();
        _host?.Invalidate();
        return true;
    }

    public void DropElevation() {
        if (_elevatedByUsername is null) {
            return;
        }

        _elevatedByUsername = null;
        SetStatus("Dropped UAC elevation.", TextSecondaryArgb);
        RebuildButtons();
        _host?.Invalidate();
    }

    public bool CreateUserAccount(
        string username,
        string? password,
        PrivilegeLevel privilegeLevel = PrivilegeLevel.Standard,
        bool isInteractive = true
    ) {
        if (!IsActiveSessionElevated()) {
            SetStatus("Administrator privilege required to create accounts.", StatusWarningArgb);
            return false;
        }

        if (!_accounts.CreateAccount(username, password, privilegeLevel, isInteractive, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        bool saved = _accounts.Save();
        _usernameEdit.Clear();
        _passwordEdit.Clear();
        string modeLabel = isInteractive ? "Login" : "UAC-Only";
        SetStatus(
            saved
                ? $"Created {privilegeLevel} ({modeLabel}) account '{username.Trim()}'."
                : $"Created '{username.Trim()}' in memory.",
            StatusSuccessArgb
        );
        RebuildButtons();
        _host?.Invalidate();
        return true;
    }

    public bool UpdateSelectedAccountPassword(int accountIndex, string? newPassword) {
        IReadOnlyList<UserAccount> list = _accounts.ListAccounts();
        if (accountIndex < 0 || accountIndex >= list.Count) {
            SetStatus("Select an account first.", StatusWarningArgb);
            return false;
        }

        string targetUsername = list[accountIndex].Username;
        string? activeUsername = _sessionManager.ActiveAccount?.Username;
        bool isSelf = activeUsername is not null && string.Equals(targetUsername, activeUsername, StringComparison.OrdinalIgnoreCase);
        if (!IsActiveSessionElevated() && !isSelf) {
            SetStatus("Administrator privilege required to change another account's password.", StatusWarningArgb);
            return false;
        }

        if (!_accounts.SetPassword(targetUsername, newPassword, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        if (isSelf && _vault is not null) {
            _vault.TryRewrapOnPasswordChange(list[accountIndex], null, newPassword, out _);
        }

        _accounts.Save();
        _passwordEdit.Clear();
        SetStatus(
            string.IsNullOrEmpty(newPassword)
                ? $"Cleared password for '{targetUsername}'."
                : $"Updated password for '{targetUsername}'.",
            StatusSuccessArgb
        );
        _host?.Invalidate();
        return true;
    }

    public bool ToggleSelectedAccountRole(int accountIndex) {
        if (!IsActiveSessionElevated()) {
            SetStatus("Administrator privilege required to change account privileges.", StatusWarningArgb);
            return false;
        }

        IReadOnlyList<UserAccount> list = _accounts.ListAccounts();
        if (accountIndex < 0 || accountIndex >= list.Count) {
            SetStatus("Select an account first.", StatusWarningArgb);
            return false;
        }

        UserAccount target = list[accountIndex];
        PrivilegeLevel nextRole = target.PrivilegeLevel == PrivilegeLevel.Admin
            ? PrivilegeLevel.Standard
            : PrivilegeLevel.Admin;

        if (!_accounts.UpdateAccount(target.Username, nextRole, target.IsInteractive, out string error)) {
            SetStatus(error, StatusWarningArgb);
            return false;
        }

        _accounts.Save();
        SetStatus($"Set '{target.Username}' role to {nextRole}.", StatusSuccessArgb);
        _host?.Invalidate();
        return true;
    }

    public bool ToggleSelectedAccountInteractive(int accountIndex) {
        if (!IsActiveSessionElevated()) {
            SetStatus("Administrator privilege required to change account login mode.", StatusWarningArgb);
            return false;
        }

        IReadOnlyList<UserAccount> list = _accounts.ListAccounts();
        if (accountIndex < 0 || accountIndex >= list.Count) {
            SetStatus("Select an account first.", StatusWarningArgb);
            return false;
        }

        UserAccount target = list[accountIndex];
        bool nextInteractive = !target.IsInteractive;
        if (!_accounts.UpdateAccount(target.Username, target.PrivilegeLevel, nextInteractive, out string error)) {
            SetStatus(error, StatusWarningArgb);
            return false;
        }

        _accounts.Save();
        SetStatus($"Set '{target.Username}' to {(nextInteractive ? "Interactive Login" : "UAC/Auth Only")}.", StatusSuccessArgb);
        _host?.Invalidate();
        return true;
    }

    public bool DeleteSelectedAccount(int accountIndex) {
        if (!IsActiveSessionElevated()) {
            SetStatus("Administrator privilege required to delete accounts.", StatusWarningArgb);
            return false;
        }

        IReadOnlyList<UserAccount> list = _accounts.ListAccounts();
        if (accountIndex < 0 || accountIndex >= list.Count) {
            SetStatus("Select an account first.", StatusWarningArgb);
            return false;
        }

        string targetUsername = list[accountIndex].Username;
        string? activeUsername = _sessionManager.ActiveAccount?.Username;
        if (string.Equals(targetUsername, "SYSTEM", StringComparison.OrdinalIgnoreCase)) {
            SetStatus("The built-in SYSTEM account cannot be deleted.", StatusWarningArgb);
            return false;
        }
        if (activeUsername is not null && string.Equals(targetUsername, activeUsername, StringComparison.OrdinalIgnoreCase)) {
            SetStatus("Cannot delete the currently signed-in account.", StatusWarningArgb);
            return false;
        }

        if (!_accounts.DeleteAccount(targetUsername, out string error)) {
            SetStatus(error, StatusErrorArgb);
            return false;
        }

        _accounts.Save();
        _selectedAccountIndex = 0;
        SetStatus($"Deleted account '{targetUsername}'.", StatusSuccessArgb);
        RebuildButtons();
        _host?.Invalidate();
        return true;
    }

    /* :: :: Public Testable Operations :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderSidebar(ICompositor compositor, UiRect sidebarRect) {
        int pad = compositor.Scale(14);
        int headerFont = compositor.ScaleFont(16);
        int navFont = compositor.ScaleFont(14);
        int accentW = Math.Max(3, compositor.Scale(4));

        compositor.DrawText("Settings", sidebarRect.X + pad, sidebarRect.Y + pad, headerFont, TextPrimaryArgb);

        string[] labels = { "Display", "Personalization", "Time & Language", "Accounts", "Network & Internet" };
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            if (btn.Kind != ActionKind.NavPage) {
                continue;
            }

            bool isSelected = (int)_activePage == btn.Index;
            bool isHovered = _hoveredButtonIndex == index;
            if (isSelected) {
                compositor.FillRect(btn.Rect, ItemSelectedArgb);
                compositor.FillRect(new UiRect(btn.Rect.X, btn.Rect.Y, accentW, btn.Rect.Height), AccentHoverArgb);
            } else if (isHovered) {
                compositor.FillRect(btn.Rect, ItemHoverArgb);
            }

            int textH = compositor.MeasureTextHeight(navFont);
            int textY = btn.Rect.Y + Math.Max(0, (btn.Rect.Height - textH) / 2);
            int labelMaxW = Math.Max(16, btn.Rect.Width - pad - compositor.Scale(6));
            compositor.DrawText(ClipText(compositor, labels[btn.Index], navFont, labelMaxW), btn.Rect.X + pad, textY, navFont, TextPrimaryArgb);
        }
    }

    private void RenderActivePageContent(ICompositor compositor, UiRect contentRect) {
        switch (_activePage) {
            case SettingsPage.Display:
                RenderDisplayPage(compositor, contentRect);
                break;
            case SettingsPage.Personalization:
                RenderPersonalizationPage(compositor, contentRect);
                break;
            case SettingsPage.TimeAndLanguage:
                RenderTimePage(compositor, contentRect);
                break;
            case SettingsPage.Accounts:
                RenderAccountsPage(compositor, contentRect);
                break;
            case SettingsPage.Network:
                _networkTab.Render(compositor, contentRect);
                break;
        }
    }

    private void RenderDisplayPage(ICompositor compositor, UiRect contentRect) {
        int pad = Math.Min(compositor.Scale(18), Math.Max(4, contentRect.Width / 10));
        int textMaxW = Math.Max(20, contentRect.Width - pad * 2);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(13);
        int bodyH = compositor.MeasureTextHeight(bodyFont);
        int lineH = bodyH + compositor.Scale(4);

        int y = contentRect.Y + pad;
        compositor.DrawText(ClipText(compositor, "Display", titleFont, textMaxW), contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(6);

        DisplayInfo info = _displayMode.GetDisplayInfo();
        string busText = string.IsNullOrWhiteSpace(info.NodePath) ? (info.IsFirmware ? "firmware" : "pci") : info.NodePath;
        string hwCursorText = info.SupportsHardwareCursor ? "Yes" : "No";
        compositor.DrawText(
            ClipText(compositor, $"Driver: {info.DriverName} ({info.DeviceName})   Bus: {busText}   HW Cursor: {hwCursorText}", bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );
        y += lineH;

        string aspect = FormatAspectRatio(info.Width, info.Height);
        string colorText = string.IsNullOrWhiteSpace(info.ColorFormat) ? $"{info.BitsPerPixel}-bit" : info.ColorFormat;
        string hzText = info.RefreshRateHz > 0 ? $"{info.RefreshRateHz} Hz" : "Auto";
        int? configuredScale = GetConfiguredDisplayScale();
        string scaleModeText = configuredScale.HasValue ? $"{compositor.ScalePercent}% (Custom)" : $"{compositor.ScalePercent}% (Auto)";
        compositor.DrawText(
            ClipText(compositor, $"Active: {info.Width}x{info.Height} ({aspect})   {colorText}   Scale: {scaleModeText}   Refresh: {hzText}", bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );
        y += lineH;

        string fbSizeText;
        if (info.FramebufferSizeBytes > 0) {
            ulong fbTenths = (info.FramebufferSizeBytes * 10UL + 524288UL) / 1048576UL;
            fbSizeText = $"{FormatTenths(fbTenths)} MiB";
        } else {
            fbSizeText = "n/a";
        }
        string savedText = info.PreferredWidth.HasValue && info.PreferredHeight.HasValue
            ? $"{info.PreferredWidth.Value}x{info.PreferredHeight.Value}"
            : "Auto";
        compositor.DrawText(
            ClipText(compositor, $"Framebuffer: {info.PitchBytes} B/row ({fbSizeText})   Modes: {Math.Max(1, info.AvailableModeCount)}   Resolution: {savedText}", bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );
        y += lineH;

        if (info.Edid.HasValue) {
            EdidInfo edid = info.Edid.Value;
            string name = string.IsNullOrWhiteSpace(edid.MonitorName) ? $"Product 0x{edid.ProductCode:X4}" : edid.MonitorName;
            string nativePart = edid.PreferredWidth > 0 && edid.PreferredHeight > 0
                ? $"   Native: {edid.PreferredWidth}x{edid.PreferredHeight}{(edid.PreferredRefreshHz > 0 ? $"@{edid.PreferredRefreshHz}Hz" : string.Empty)}"
                : string.Empty;
            string sizePart = string.Empty;
            if (edid.WidthCm > 0 && edid.HeightCm > 0) {
                double diagIn = Math.Sqrt(edid.WidthCm * edid.WidthCm + edid.HeightCm * edid.HeightCm) / 2.54;
                ulong diagTenths = (ulong)Math.Round(diagIn * 10.0);
                sizePart = $"   Physical: {edid.WidthCm}x{edid.HeightCm} cm (~{FormatTenths(diagTenths)}\")";
            }
            compositor.DrawText(
                ClipText(compositor, $"EDID {edid.VersionMajor}.{edid.VersionMinor}: {name} [{edid.ManufacturerId}]{nativePart}{sizePart}", bodyFont, textMaxW),
                contentRect.X + pad,
                y,
                bodyFont,
                StatusSuccessArgb
            );
        } else if (!info.SupportsModeSwitching) {
            compositor.DrawText(
                ClipText(compositor, "EDID: Not reported   |   Enable VMSVGA in VirtualBox or -Width/-Height in QEMU to resize.", bodyFont, textMaxW),
                contentRect.X + pad,
                y,
                bodyFont,
                StatusWarningArgb
            );
        } else {
            compositor.DrawText(
                ClipText(compositor, "EDID: Not reported by hypervisor   |   Runtime VMSVGA mode switching active.", bodyFont, textMaxW),
                contentRect.X + pad,
                y,
                bodyFont,
                TextSecondaryArgb
            );
        }

        compositor.DrawText(
            ClipText(compositor, "Scale and layout", bodyFont, textMaxW),
            contentRect.X + pad,
            _displayScaleSectionY,
            bodyFont,
            TextPrimaryArgb
        );
        compositor.DrawText(
            ClipText(compositor, "Display resolution", bodyFont, textMaxW),
            contentRect.X + pad,
            _displayModesSectionY,
            bodyFont,
            TextPrimaryArgb
        );

        int scaleFont = compositor.ScaleFont(13);
        int listFont = compositor.ScaleFont(14);
        IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.SelectDisplayScale && btn.Index >= 0 && btn.Index < ScaleOptions.Length) {
                int? option = ScaleOptions[btn.Index];
                bool isSelected = (!option.HasValue && !configuredScale.HasValue)
                    || (option.HasValue && configuredScale == option.Value);
                string label = option.HasValue ? $"{option.Value}%" : "Auto";
                DrawActionButton(compositor, btn.Rect, label, scaleFont, isHovered, isSelected);
            } else if (btn.Kind == ActionKind.SelectResolution && btn.Index < modes.Count) {
                DisplayResolution mode = modes[btn.Index];
                bool isSelected = btn.Index == _selectedResolutionIndex;
                bool isCurrent = mode.Width == info.Width && mode.Height == info.Height;
                DrawListRow(
                    compositor,
                    btn.Rect,
                    $"{mode.Width} x {mode.Height} ({mode.BitsPerPixel}-bit){(isCurrent ? " [Current]" : string.Empty)}",
                    listFont,
                    isSelected,
                    isHovered
                );
            } else if (btn.Kind == ActionKind.DisplayPrevPage) {
                DrawActionButton(compositor, btn.Rect, "Prev", listFont, isHovered, false);
            } else if (btn.Kind == ActionKind.DisplayNextPage) {
                DrawActionButton(compositor, btn.Rect, "Next", listFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ApplyDisplay) {
                DrawActionButton(compositor, btn.Rect, "Apply Resolution", listFont, isHovered, info.SupportsModeSwitching);
            } else if (btn.Kind == ActionKind.ResetDisplayAuto) {
                DrawActionButton(compositor, btn.Rect, "Reset Auto", listFont, isHovered, false);
            }
        }
    }

    private static string FormatTenths(ulong valueTimesTen) {
        return $"{(valueTimesTen / 10).ToString(CultureInfo.InvariantCulture)}.{(valueTimesTen % 10).ToString(CultureInfo.InvariantCulture)}";
    }

    private static string FormatAspectRatio(int width, int height) {
        if (width <= 0 || height <= 0) {
            return "n/a";
        }
        int a = width;
        int b = height;
        while (b != 0) {
            int rem = a % b;
            a = b;
            b = rem;
        }
        return $"{width / a}:{height / a}";
    }

    private void RenderPersonalizationPage(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(20);
        int textMaxW = Math.Max(20, contentRect.Width - pad * 2);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(14);
        int lineH = compositor.MeasureTextHeight(bodyFont) + compositor.Scale(6);

        int y = contentRect.Y + pad;
        compositor.DrawText("Personalization", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(10);

        BackgroundSettings activeSettings = _personalizationTargetLock
            ? _assets.GetLockScreenBackgroundSettings()
            : _assets.GetDesktopBackgroundSettings();

        string summary = activeSettings.Mode switch {
            BackgroundMode.Image => $"Current: Image ({activeSettings.WallpaperPath})",
            BackgroundMode.LiveAnimated => $"Current: Live Scene ({activeSettings.LivePackId})",
            BackgroundMode.DynamicTimeOfDay => $"Current: Dynamic Time-of-Day ({activeSettings.LivePackId})",
            _ => $"Current: Solid Color (#{(activeSettings.SolidColorArgb & 0xFFFFFFu):X6})",
        };
        compositor.DrawText(ClipText(compositor, summary, bodyFont, textMaxW), contentRect.X + pad, y, bodyFont, TextSecondaryArgb);

        int liveHeaderY = 0;
        int motionHeaderY = 0;
        int swatchHeaderY = 0;
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton b = _buttons[index];
            if (liveHeaderY == 0 && b.Kind == ActionKind.PersonalizationSelectLivePack && b.Index == 0) {
                liveHeaderY = b.Rect.Y - compositor.MeasureTextHeight(bodyFont) - compositor.Scale(4);
            } else if (motionHeaderY == 0 && b.Kind == ActionKind.PersonalizationBehaviorSettle) {
                motionHeaderY = b.Rect.Y - compositor.MeasureTextHeight(bodyFont) - compositor.Scale(4);
            } else if (swatchHeaderY == 0 && b.Kind == ActionKind.PersonalizationSwatch && b.Index == 0) {
                swatchHeaderY = b.Rect.Y - compositor.MeasureTextHeight(bodyFont) - compositor.Scale(4);
            }
        }
        if (liveHeaderY > 0) {
            compositor.DrawText("Live & Dynamic Scenes:", contentRect.X + pad, liveHeaderY, bodyFont, TextSecondaryArgb);
        }
        if (motionHeaderY > 0) {
            compositor.DrawText("Desktop Motion & Frame Cap:", contentRect.X + pad, motionHeaderY, bodyFont, TextSecondaryArgb);
        }
        if (swatchHeaderY > 0) {
            compositor.DrawText("Solid Background Colors:", contentRect.X + pad, swatchHeaderY, bodyFont, TextSecondaryArgb);
        }

        int smallFont = compositor.ScaleFont(12);
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.PersonalizationTargetDesktop) {
                DrawActionButton(compositor, btn.Rect, "Desktop", bodyFont, isHovered, !_personalizationTargetLock);
            } else if (btn.Kind == ActionKind.PersonalizationTargetLock) {
                DrawActionButton(compositor, btn.Rect, "Lock Screen", bodyFont, isHovered, _personalizationTargetLock);
            } else if (btn.Kind == ActionKind.PersonalizationDefaultImage) {
                DrawActionButton(compositor, btn.Rect, "Use Default Wallpaper", smallFont, isHovered, activeSettings.Mode == BackgroundMode.Image);
            } else if (btn.Kind == ActionKind.PersonalizationSelectLivePack && btn.Index >= 0 && btn.Index < BuiltInLiveScenes.Length) {
                (string label, string packId, BackgroundMode mode) = BuiltInLiveScenes[btn.Index];
                bool isSelected = activeSettings.Mode == mode
                    && string.Equals(activeSettings.LivePackId, packId, StringComparison.OrdinalIgnoreCase);
                DrawActionButton(compositor, btn.Rect, label, smallFont, isHovered, isSelected);
            } else if (btn.Kind == ActionKind.PersonalizationBehaviorSettle) {
                DrawActionButton(compositor, btn.Rect, "Settle on Unlock", smallFont, isHovered, activeSettings.DesktopBehavior == LiveDesktopBehavior.SettleOnUnlock);
            } else if (btn.Kind == ActionKind.PersonalizationBehaviorAlways) {
                DrawActionButton(compositor, btn.Rect, "Always Animate", smallFont, isHovered, activeSettings.DesktopBehavior == LiveDesktopBehavior.AlwaysAnimate);
            } else if (btn.Kind == ActionKind.PersonalizationFps && btn.Index >= 0 && btn.Index < LiveFpsOptions.Length) {
                int fps = LiveFpsOptions[btn.Index];
                DrawActionButton(compositor, btn.Rect, $"{fps}", smallFont, isHovered, activeSettings.TargetFps == fps);
            } else if (btn.Kind == ActionKind.PersonalizationSwatch && btn.Index < ColorSwatches.Length) {
                (string name, string _, uint argb) = ColorSwatches[btn.Index];
                compositor.FillRect(btn.Rect, argb);
                compositor.DrawRectOutline(btn.Rect, isHovered ? TextPrimaryArgb : BorderArgb, isHovered ? 2 : 1);
                int nameH = compositor.MeasureTextHeight(smallFont);
                int nameMaxW = Math.Max(12, btn.Rect.Width - compositor.Scale(10));
                compositor.DrawText(
                    ClipText(compositor, name, smallFont, nameMaxW),
                    btn.Rect.X + compositor.Scale(6),
                    btn.Rect.Bottom - nameH - compositor.Scale(4),
                    smallFont,
                    TextPrimaryArgb
                );
            }
        }
    }

    private void RenderTimePage(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(20);
        int textMaxW = Math.Max(20, contentRect.Width - pad * 2);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(14);
        int lineH = compositor.MeasureTextHeight(bodyFont) + compositor.Scale(6);

        int y = contentRect.Y + pad;
        compositor.DrawText("Time & Language", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(10);

        DateTime now = _time.GetLocalNow();
        string formattedClock = _time.FormatTime(now, includeSeconds: true);
        string formattedDate = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        compositor.DrawText(
            ClipText(compositor, $"Local Time: {formattedClock}   ({formattedDate})", bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            TextPrimaryArgb
        );
        y += lineH;
        compositor.DrawText(
            ClipText(compositor, $"Active Timezone: {_time.CurrentTimeZoneId} ({_time.CurrentTimeZoneDisplayName})", bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );

        IReadOnlyList<TimeZoneSummary> zones = _time.GetAvailableTimeZones();
        bool use24Hour = _time.Use24HourClock;
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.SelectTimeZone && btn.Index < zones.Count) {
                TimeZoneSummary zone = zones[btn.Index];
                bool isSelected = btn.Index == _selectedTimeZoneIndex;
                bool isCurrent = string.Equals(zone.Id, _time.CurrentTimeZoneId, StringComparison.OrdinalIgnoreCase);
                DrawListRow(
                    compositor,
                    btn.Rect,
                    $"{zone.Id} — {zone.DisplayName}{(isCurrent ? " [Current]" : string.Empty)}",
                    bodyFont,
                    isSelected,
                    isHovered
                );
            } else if (btn.Kind == ActionKind.ClockFormat12) {
                DrawActionButton(compositor, btn.Rect, "12-Hour", bodyFont, isHovered, !use24Hour);
            } else if (btn.Kind == ActionKind.ClockFormat24) {
                DrawActionButton(compositor, btn.Rect, "24-Hour", bodyFont, isHovered, use24Hour);
            } else if (btn.Kind == ActionKind.TimePrevPage) {
                DrawActionButton(compositor, btn.Rect, "Prev", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.TimeNextPage) {
                DrawActionButton(compositor, btn.Rect, "Next", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ApplyTimeZone) {
                DrawActionButton(compositor, btn.Rect, "Apply Timezone", bodyFont, isHovered, true);
            }
        }
    }

    private void RenderAccountsPage(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(20);
        int textMaxW = Math.Max(20, contentRect.Width - pad * 2);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(14);

        int y = contentRect.Y + pad;
        compositor.DrawText("Accounts", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(8);

        UserAccount? active = _sessionManager.ActiveAccount;
        bool elevated = IsActiveSessionElevated();
        string signedInText;
        uint statusTint;
        if (_elevatedByUsername is not null) {
            signedInText = $"Signed In: {active?.Username ?? "SYSTEM"} ({active?.PrivilegeLevel.ToString() ?? "Standard"})  [UAC Elevated via {_elevatedByUsername}]";
            statusTint = StatusSuccessArgb;
        } else if (elevated) {
            signedInText = $"Signed In: {active?.Username ?? "SYSTEM"} ({active?.PrivilegeLevel.ToString() ?? "System"})";
            statusTint = TextSecondaryArgb;
        } else {
            signedInText = $"Signed In: {active?.Username ?? "User"} (Standard)  [Self pwd only; Admin creds -> Elevate (UAC)]";
            statusTint = StatusWarningArgb;
        }
        if (_vault is not null) {
            UserVaultStatus vs = _vault.Status;
            string vaultTag = vs.IsUnlocked
                ? (vs.IsPasswordProtected ? "Vault: Encrypted" : "Vault: Ephemeral RAM")
                : "Vault: Locked";
            signedInText = $"{signedInText}  |  {vaultTag}";
        }
        compositor.DrawText(
            ClipText(compositor, signedInText, bodyFont, textMaxW),
            contentRect.X + pad,
            y,
            bodyFont,
            statusTint
        );

        IReadOnlyList<UserAccount> accounts = _accounts.ListAccounts();
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.SelectAccount && btn.Index < accounts.Count) {
                UserAccount account = accounts[btn.Index];
                bool isSelected = btn.Index == _selectedAccountIndex;
                string modeTag = account.IsInteractive ? "Login" : "UAC-Only";
                string pwdTag = account.HasPassword ? "Pwd" : "No Pwd";
                DrawListRow(
                    compositor,
                    btn.Rect,
                    $"{account.Username}  [{account.PrivilegeLevel}, {modeTag}, {pwdTag}]",
                    bodyFont,
                    isSelected,
                    isHovered
                );
            } else if (btn.Kind == ActionKind.AccountPrevPage) {
                DrawActionButton(compositor, btn.Rect, "Prev", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.AccountNextPage) {
                DrawActionButton(compositor, btn.Rect, "Next", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ToggleAccountRole) {
                DrawActionButton(compositor, btn.Rect, "Toggle Role", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ToggleAccountInteractive) {
                DrawActionButton(compositor, btn.Rect, "Login / UAC", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ToggleNewUserRole) {
                DrawActionButton(compositor, btn.Rect, $"New Role: {_newUserPrivilege}", bodyFont, isHovered, _newUserPrivilege == PrivilegeLevel.Admin);
            } else if (btn.Kind == ActionKind.ToggleNewUserInteractive) {
                DrawActionButton(compositor, btn.Rect, $"New Type: {(_newUserInteractive ? "Login" : "UAC-Only")}", bodyFont, isHovered, !_newUserInteractive);
            } else if (btn.Kind == ActionKind.FocusUsernameBox) {
                DrawInputBox(
                    compositor,
                    btn.Rect,
                    "Username: ",
                    _usernameEdit,
                    maskText: false,
                    bodyFont,
                    _focusedAccountField == AccountField.Username
                );
            } else if (btn.Kind == ActionKind.FocusPasswordBox) {
                DrawInputBox(
                    compositor,
                    btn.Rect,
                    "Password: ",
                    _passwordEdit,
                    maskText: true,
                    bodyFont,
                    _focusedAccountField == AccountField.Password
                );
            } else if (btn.Kind == ActionKind.CreateAccount) {
                DrawActionButton(compositor, btn.Rect, "Create User", bodyFont, isHovered, elevated);
            } else if (btn.Kind == ActionKind.SetAccountPassword) {
                DrawActionButton(compositor, btn.Rect, "Set Password", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.DeleteAccount) {
                DrawActionButton(compositor, btn.Rect, "Delete User", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.ElevateOrDropUac) {
                string uacLabel = _elevatedByUsername is not null ? "Drop UAC" : "Elevate (UAC)";
                DrawActionButton(compositor, btn.Rect, uacLabel, bodyFont, isHovered, _elevatedByUsername is null);
            }
        }
    }

    private void RenderStatusBanner(ICompositor compositor, UiRect contentRect) {
        if (string.IsNullOrEmpty(_statusMessage)) {
            return;
        }

        int pad = compositor.Scale(20);
        int fontSize = compositor.ScaleFont(13);
        int barH = compositor.Scale(28);
        UiRect bar = new(contentRect.X, contentRect.Bottom - barH, contentRect.Width, barH);
        compositor.FillRect(bar, CardSurfaceArgb);
        compositor.FillRect(new UiRect(bar.X, bar.Y, bar.Width, 1), BorderArgb);
        int textY = bar.Y + Math.Max(0, (bar.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        int textMaxW = Math.Max(20, bar.Width - pad * 2);
        compositor.DrawText(ClipText(compositor, _statusMessage, fontSize, textMaxW), bar.X + pad, textY, fontSize, _statusColorArgb);
    }

    private static void DrawListRow(
        ICompositor compositor,
        UiRect rect,
        string text,
        int fontSize,
        bool isSelected,
        bool isHovered
    ) {
        uint fill = isSelected ? ItemSelectedArgb : isHovered ? ItemHoverArgb : ItemSurfaceArgb;
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, isSelected ? AccentArgb : BorderArgb, 1);
        int pad = compositor.Scale(10);
        int textY = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        int maxW = Math.Max(16, rect.Width - pad * 2);
        compositor.DrawText(ClipText(compositor, text, fontSize, maxW), rect.X + pad, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawActionButton(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        bool isHovered,
        bool isPrimary
    ) {
        uint fill = isPrimary
            ? (isHovered ? AccentHoverArgb : AccentArgb)
            : (isHovered ? ItemHoverArgb : ItemSurfaceArgb);
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, isPrimary ? AccentHoverArgb : BorderArgb, 1);
        int padX = Math.Max(4, compositor.Scale(6));
        int maxW = Math.Max(12, rect.Width - padX * 2);
        string clipped = ClipText(compositor, label, fontSize, maxW);
        int textW = compositor.MeasureTextWidth(clipped, fontSize);
        int textH = compositor.MeasureTextHeight(fontSize);
        int textX = rect.X + Math.Max(padX, (rect.Width - textW) / 2);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        compositor.DrawText(clipped, textX, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawInputBox(
        ICompositor compositor,
        UiRect rect,
        string prefix,
        TextEditState edit,
        bool maskText,
        int fontSize,
        bool isFocused
    ) {
        compositor.FillRect(rect, 0xFF141416u);
        compositor.DrawRectOutline(rect, isFocused ? AccentArgb : BorderArgb, isFocused ? 2 : 1);
        int pad = compositor.Scale(8);
        int textH = compositor.MeasureTextHeight(fontSize);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        int maxW = Math.Max(16, rect.Width - pad * 2);

        string displayValue = maskText
            ? (edit.Text.Length > 0 ? new string('*', edit.Text.Length) : string.Empty)
            : edit.Text;

        int prefixW = compositor.MeasureTextWidth(prefix, fontSize);
        int valueStartX = rect.X + pad + prefixW;
        int valueAvailW = Math.Max(8, maxW - prefixW);

        // Compute horizontal scroll offset so caret remains visible if text overflows.
        int caretClamped = Math.Clamp(edit.CaretIndex, 0, displayValue.Length);
        int scrollOffset = 0;
        if (displayValue.Length > 0) {
            while (scrollOffset < caretClamped
                && compositor.MeasureTextWidth(displayValue.Substring(scrollOffset, caretClamped - scrollOffset), fontSize) > valueAvailW) {
                scrollOffset++;
            }
        }

        string visibleValue = scrollOffset < displayValue.Length ? displayValue.Substring(scrollOffset) : string.Empty;
        visibleValue = ClipText(compositor, visibleValue, fontSize, valueAvailW);

        if (isFocused && edit.HasSelection && displayValue.Length > 0) {
            int selStart = Math.Clamp(edit.SelectionStart, 0, displayValue.Length);
            int selEnd = Math.Clamp(edit.SelectionStart + edit.SelectionLength, 0, displayValue.Length);
            int drawSelStart = Math.Max(selStart, scrollOffset);
            int drawSelEnd = Math.Min(selEnd, scrollOffset + visibleValue.Length);
            if (drawSelEnd > drawSelStart) {
                int startRel = drawSelStart - scrollOffset;
                int lenRel = drawSelEnd - drawSelStart;
                int x1 = valueStartX + compositor.MeasureTextWidth(displayValue.Substring(scrollOffset, startRel), fontSize);
                int selW = Math.Max(2, compositor.MeasureTextWidth(displayValue.Substring(drawSelStart, lenRel), fontSize));
                int clampedSelW = Math.Min(selW, Math.Max(0, rect.Right - pad - x1));
                if (clampedSelW > 0) {
                    compositor.FillRect(new UiRect(x1, textY, clampedSelW, Math.Max(4, textH)), AccentArgb);
                }
            }
        }

        compositor.DrawText(prefix, rect.X + pad, textY, fontSize, TextSecondaryArgb);
        if (visibleValue.Length > 0) {
            compositor.DrawText(visibleValue, valueStartX, textY, fontSize, TextPrimaryArgb);
        }

        if (isFocused) {
            int caretRel = Math.Clamp(caretClamped - scrollOffset, 0, visibleValue.Length);
            int caretX = valueStartX + (caretRel > 0 ? compositor.MeasureTextWidth(displayValue.Substring(scrollOffset, caretRel), fontSize) : 0);
            caretX = Math.Clamp(caretX, rect.X + pad, rect.Right - pad);
            compositor.FillRect(new UiRect(caretX, textY, 2, Math.Max(4, textH)), TextPrimaryArgb);
        }
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) {
            return string.Empty;
        }
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: Layout & Input Helpers :: START :: */

    private void AddResponsiveRow(
        int startX,
        int y,
        int totalW,
        int height,
        int gap,
        (ActionKind Kind, int PreferredW)[] items,
        int splitRightAfterIndex = -1
    ) {
        if (items.Length == 0 || totalW <= 0) {
            return;
        }

        int totalGaps = gap * Math.Max(0, items.Length - 1);
        int prefSum = 0;
        for (int i = 0; i < items.Length; i++) {
            prefSum += items[i].PreferredW;
        }

        if (prefSum + totalGaps <= totalW) {
            if (splitRightAfterIndex >= 0 && splitRightAfterIndex < items.Length - 1) {
                int lx = startX;
                for (int i = 0; i <= splitRightAfterIndex; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(lx, y, items[i].PreferredW, height), items[i].Kind, 0));
                    lx += items[i].PreferredW + gap;
                }

                int rightW = 0;
                for (int i = splitRightAfterIndex + 1; i < items.Length; i++) {
                    rightW += items[i].PreferredW;
                    if (i > splitRightAfterIndex + 1) {
                        rightW += gap;
                    }
                }
                int rx = startX + totalW - rightW;
                for (int i = splitRightAfterIndex + 1; i < items.Length; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(rx, y, items[i].PreferredW, height), items[i].Kind, 0));
                    rx += items[i].PreferredW + gap;
                }
            } else {
                int x = startX;
                for (int i = 0; i < items.Length; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(x, y, items[i].PreferredW, height), items[i].Kind, 0));
                    x += items[i].PreferredW + gap;
                }
            }
            return;
        }

        int availItemsW = Math.Max(items.Length, totalW - totalGaps);
        int cx = startX;
        int remainingW = availItemsW;
        for (int i = 0; i < items.Length; i++) {
            int w;
            if (i == items.Length - 1) {
                w = Math.Max(1, startX + totalW - cx);
            } else {
                w = prefSum > 0
                    ? Math.Max(1, Math.Min(remainingW - (items.Length - 1 - i), availItemsW * items[i].PreferredW / prefSum))
                    : Math.Max(1, availItemsW / items.Length);
                remainingW -= w;
            }
            _buttons.Add(new UiActionButton(new UiRect(cx, y, w, height), items[i].Kind, 0));
            cx += w + gap;
        }
    }

    private void RebuildButtons(ICompositor? compositor = null) {
        ICompositor? activeCompositor = compositor ?? _lastCompositor;
        _needsCompositorLayout = activeCompositor is null;
        _buttons.Clear();
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        int scale = activeCompositor?.ScalePercent ?? _lastScalePercent;
        int s(int px) => Math.Max(1, (px * scale + 50) / 100);
        int sf(int basePx) => Math.Max(11, s(basePx));
        int measureH(int basePx) => activeCompositor?.MeasureTextHeight(activeCompositor.ScaleFont(basePx)) ?? sf(basePx);

        int sidebarWidth = Math.Min(s(200), _clientBounds.Width / 2);
        int navPad = s(10);
        int navY = _clientBounds.Y + s(48);
        int navH = s(36);
        int navGap = s(4);
        for (int i = 0; i < 5; i++) {
            _buttons.Add(new UiActionButton(
                new UiRect(_clientBounds.X + navPad, navY + i * (navH + navGap), Math.Max(20, sidebarWidth - navPad * 2), navH),
                ActionKind.NavPage,
                i
            ));
        }

        UiRect content = new(_clientBounds.X + sidebarWidth, _clientBounds.Y, Math.Max(1, _clientBounds.Width - sidebarWidth), _clientBounds.Height);
        int pad = Math.Min(s(18), Math.Max(4, content.Width / 10));
        int contentW = Math.Max(40, content.Width - pad * 2);
        int statusReserve = s(32);
        int usableBottom = Math.Max(content.Y + s(60), content.Bottom - statusReserve);
        int gap = s(8);

        switch (_activePage) {
            case SettingsPage.Network:
                _networkTab.RebuildLayout(content, scale, measureH);
                break;
            case SettingsPage.Display: {
                int titleH = measureH(20);
                int bodyH = measureH(13);
                int lineH = bodyH + s(4);
                int telemetryBottom = content.Y + pad + titleH + s(6) + lineH * 4;

                _displayScaleSectionY = telemetryBottom + s(6);
                int scaleRowY = _displayScaleSectionY + bodyH + s(4);
                int scaleBtnH = s(28);
                int scaleGap = s(6);
                int colCount = ScaleOptions.Length;
                int scaleAvailW = Math.Max(colCount, contentW - scaleGap * (colCount - 1));
                int scaleX = content.X + pad;
                int scaleRemW = scaleAvailW;
                for (int i = 0; i < colCount; i++) {
                    int w = i == colCount - 1
                        ? Math.Max(16, content.X + pad + contentW - scaleX)
                        : Math.Max(16, scaleRemW / (colCount - i));
                    scaleRemW -= w;
                    _buttons.Add(new UiActionButton(new UiRect(scaleX, scaleRowY, w, scaleBtnH), ActionKind.SelectDisplayScale, i));
                    scaleX += w + scaleGap;
                }

                _displayModesSectionY = scaleRowY + scaleBtnH + s(8);
                int rowY = _displayModesSectionY + bodyH + s(4);
                int rowH = s(30);
                int rowGap = s(5);
                int btnH = s(30);
                int btnY = Math.Min(usableBottom - btnH, Math.Max(rowY + rowH + s(4), usableBottom - btnH - s(4)));

                IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
                _displayVisibleCount = Math.Clamp((btnY - s(4) - rowY) / (rowH + rowGap), 1, DisplayItemsPerPage);
                int maxPage = modes.Count > 0 ? (modes.Count - 1) / _displayVisibleCount : 0;
                if (_displayPageIndex > maxPage) {
                    _displayPageIndex = maxPage;
                }

                int start = _displayPageIndex * _displayVisibleCount;
                for (int i = 0; i < _displayVisibleCount && start + i < modes.Count; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(content.X + pad, rowY + i * (rowH + rowGap), contentW, rowH), ActionKind.SelectResolution, start + i));
                }

                AddResponsiveRow(
                    content.X + pad,
                    btnY,
                    contentW,
                    btnH,
                    gap,
                    new[] {
                        (ActionKind.DisplayPrevPage, s(76)),
                        (ActionKind.DisplayNextPage, s(76)),
                        (ActionKind.ResetDisplayAuto, s(114)),
                        (ActionKind.ApplyDisplay, s(154)),
                    },
                    splitRightAfterIndex: 1
                );
                break;
            }
            case SettingsPage.Personalization: {
                int pPad = Math.Min(s(16), Math.Max(4, content.Width / 12));
                int pContentW = Math.Max(40, content.Width - pPad * 2);
                int pTitleH = measureH(20);
                int pBodyH = measureH(14);
                int rowH = s(30);
                int tabY = content.Y + pPad + pTitleH + s(8) + pBodyH + s(8);
                AddResponsiveRow(
                    content.X + pPad,
                    tabY,
                    pContentW,
                    rowH,
                    gap,
                    new[] {
                        (ActionKind.PersonalizationTargetDesktop, s(112)),
                        (ActionKind.PersonalizationTargetLock, s(112)),
                        (ActionKind.PersonalizationDefaultImage, s(172)),
                    }
                );

                int liveY = tabY + rowH + pBodyH + s(12);
                int liveGap = s(6);
                int liveW = Math.Max(s(50), (pContentW - liveGap * 3) / 4);
                for (int i = 0; i < BuiltInLiveScenes.Length; i++) {
                    _buttons.Add(new UiActionButton(
                        new UiRect(content.X + pPad + i * (liveW + liveGap), liveY, liveW, rowH),
                        ActionKind.PersonalizationSelectLivePack,
                        i
                    ));
                }

                int motionY = liveY + rowH + pBodyH + s(12);
                int mGap = s(6);
                int fpsBtnW = s(38);
                int fpsTotalW = fpsBtnW * LiveFpsOptions.Length + mGap * (LiveFpsOptions.Length - 1);
                int behAvailW = Math.Max(s(120), pContentW - fpsTotalW - s(10));
                int behW = Math.Max(s(60), (behAvailW - mGap) / 2);
                _buttons.Add(new UiActionButton(new UiRect(content.X + pPad, motionY, behW, rowH), ActionKind.PersonalizationBehaviorSettle, 0));
                _buttons.Add(new UiActionButton(new UiRect(content.X + pPad + behW + mGap, motionY, behW, rowH), ActionKind.PersonalizationBehaviorAlways, 0));
                int fpsStartX = content.X + pPad + pContentW - fpsTotalW;
                for (int i = 0; i < LiveFpsOptions.Length; i++) {
                    _buttons.Add(new UiActionButton(
                        new UiRect(fpsStartX + i * (fpsBtnW + mGap), motionY, fpsBtnW, rowH),
                        ActionKind.PersonalizationFps,
                        i
                    ));
                }

                int swatchY = motionY + rowH + pBodyH + s(12);
                int cols = 4;
                int swatchGap = s(8);
                int swatchW = Math.Max(s(36), (pContentW - swatchGap * (cols - 1)) / cols);
                int availH = usableBottom - s(6) - swatchY;
                int swatchH = Math.Clamp((availH - swatchGap) / 2, s(24), s(56));
                for (int i = 0; i < ColorSwatches.Length; i++) {
                    int row = i / cols;
                    int col = i % cols;
                    _buttons.Add(new UiActionButton(
                        new UiRect(content.X + pPad + col * (swatchW + swatchGap), swatchY + row * (swatchH + swatchGap), swatchW, swatchH),
                        ActionKind.PersonalizationSwatch,
                        i
                    ));
                }
                break;
            }
            case SettingsPage.TimeAndLanguage: {
                int tPad = Math.Min(s(20), Math.Max(4, content.Width / 10));
                int tContentW = Math.Max(40, content.Width - tPad * 2);
                int tTitleH = measureH(20);
                int tBodyH = measureH(14);
                int tLineH = tBodyH + s(6);
                int fmtW = s(84);
                int fmtGap = s(6);
                int fmtH = s(28);
                int fmtTotalW = Math.Min(tContentW, fmtW * 2 + fmtGap);
                bool wideTime = tContentW >= s(350);
                int fmtStartX = wideTime
                    ? content.Right - tPad - fmtTotalW
                    : content.X + tPad;
                int fmtY = wideTime ? content.Y + tPad : content.Y + tPad + tTitleH + s(4);
                AddResponsiveRow(
                    fmtStartX,
                    fmtY,
                    fmtTotalW,
                    fmtH,
                    fmtGap,
                    new[] {
                        (ActionKind.ClockFormat12, fmtW),
                        (ActionKind.ClockFormat24, fmtW),
                    }
                );

                IReadOnlyList<TimeZoneSummary> zones = _time.GetAvailableTimeZones();
                int headerBottom = content.Y + tPad + tTitleH + s(10) + tLineH * 2 + s(6);
                int rowY = wideTime ? headerBottom : Math.Max(headerBottom, fmtY + fmtH + s(8));
                int rowH = s(32);
                int rowGap = s(5);
                int btnH = s(32);
                int btnY = Math.Min(usableBottom - btnH, Math.Max(rowY + rowH + s(6), usableBottom - btnH - s(6)));

                _timeVisibleCount = Math.Clamp((btnY - s(6) - rowY) / (rowH + rowGap), 1, ItemsPerPage);
                int maxPage = zones.Count > 0 ? (zones.Count - 1) / _timeVisibleCount : 0;
                if (_timeZonePageIndex > maxPage) {
                    _timeZonePageIndex = maxPage;
                }

                int start = _timeZonePageIndex * _timeVisibleCount;
                for (int i = 0; i < _timeVisibleCount && start + i < zones.Count; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(content.X + tPad, rowY + i * (rowH + rowGap), tContentW, rowH), ActionKind.SelectTimeZone, start + i));
                }

                AddResponsiveRow(
                    content.X + tPad,
                    btnY,
                    tContentW,
                    btnH,
                    gap,
                    new[] {
                        (ActionKind.TimePrevPage, s(76)),
                        (ActionKind.TimeNextPage, s(76)),
                        (ActionKind.ApplyTimeZone, s(154)),
                    },
                    splitRightAfterIndex: 1
                );
                break;
            }
            case SettingsPage.Accounts: {
                int aPad = Math.Min(s(20), Math.Max(4, content.Width / 10));
                int aContentW = Math.Max(40, content.Width - aPad * 2);
                int aTitleH = measureH(20);
                int aBodyH = measureH(14);
                IReadOnlyList<UserAccount> list = _accounts.ListAccounts();
                int rowY = content.Y + aPad + aTitleH + s(8) + aBodyH + s(8);
                int rowH = s(30);
                int rowGap = s(5);

                int pagerH = s(28);
                int inputH = s(30);
                int optH = s(28);
                int actBtnH = s(32);
                int vGap = s(6);
                int footerH = pagerH + vGap + inputH + vGap + optH + vGap + actBtnH + s(6);
                int maxListBottom = Math.Max(rowY + rowH + s(4), usableBottom - footerH);

                _accountsVisibleCount = Math.Clamp((maxListBottom - rowY) / (rowH + rowGap), 1, AccountsPerPage);
                int maxPage = list.Count > 0 ? (list.Count - 1) / _accountsVisibleCount : 0;
                if (_accountPageIndex > maxPage) {
                    _accountPageIndex = maxPage;
                }

                int start = _accountPageIndex * _accountsVisibleCount;
                for (int i = 0; i < _accountsVisibleCount && start + i < list.Count; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(content.X + aPad, rowY + i * (rowH + rowGap), aContentW, rowH), ActionKind.SelectAccount, start + i));
                }

                int pagerY = Math.Min(usableBottom - footerH, rowY + _accountsVisibleCount * (rowH + rowGap) + s(4));
                AddResponsiveRow(
                    content.X + aPad,
                    pagerY,
                    aContentW,
                    pagerH,
                    gap,
                    new[] {
                        (ActionKind.AccountPrevPage, s(70)),
                        (ActionKind.AccountNextPage, s(70)),
                        (ActionKind.ToggleAccountRole, s(118)),
                        (ActionKind.ToggleAccountInteractive, s(118)),
                    },
                    splitRightAfterIndex: 1
                );

                int inputY = pagerY + pagerH + vGap;
                int halfW = Math.Max(40, (aContentW - gap) / 2);
                int rightHalfW = Math.Max(40, aContentW - halfW - gap);
                _buttons.Add(new UiActionButton(new UiRect(content.X + aPad, inputY, halfW, inputH), ActionKind.FocusUsernameBox, 0));
                _buttons.Add(new UiActionButton(new UiRect(content.X + aPad + halfW + gap, inputY, rightHalfW, inputH), ActionKind.FocusPasswordBox, 0));

                int optY = inputY + inputH + vGap;
                _buttons.Add(new UiActionButton(new UiRect(content.X + aPad, optY, halfW, optH), ActionKind.ToggleNewUserRole, 0));
                _buttons.Add(new UiActionButton(new UiRect(content.X + aPad + halfW + gap, optY, rightHalfW, optH), ActionKind.ToggleNewUserInteractive, 0));

                int actionY = optY + optH + vGap;
                UserAccount? activeUser = _sessionManager.ActiveAccount;
                bool showUac = activeUser is not null && activeUser.PrivilegeLevel == PrivilegeLevel.Standard;
                (ActionKind Kind, int PreferredW)[] actionItems = showUac
                    ? new[] {
                        (ActionKind.CreateAccount, s(128)),
                        (ActionKind.SetAccountPassword, s(128)),
                        (ActionKind.DeleteAccount, s(128)),
                        (ActionKind.ElevateOrDropUac, s(128)),
                    }
                    : new[] {
                        (ActionKind.CreateAccount, s(132)),
                        (ActionKind.SetAccountPassword, s(132)),
                        (ActionKind.DeleteAccount, s(132)),
                    };
                AddResponsiveRow(content.X + aPad, actionY, aContentW, actBtnH, gap, actionItems);
                break;
            }
        }
    }

    private int FindHoveredButtonIndex(int mouseX, int mouseY) {
        for (int index = 0; index < _buttons.Count; index++) {
            if (_buttons[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private void ExecuteButtonAction(UiActionButton button) {
        switch (button.Kind) {
            case ActionKind.NavPage:
                SelectPage((SettingsPage)button.Index);
                break;
            case ActionKind.SelectDisplayScale:
                if (button.Index >= 0 && button.Index < ScaleOptions.Length) {
                    ApplyDisplayScale(ScaleOptions[button.Index]);
                }
                break;
            case ActionKind.SelectResolution:
                _selectedResolutionIndex = button.Index;
                _host?.Invalidate();
                break;
            case ActionKind.DisplayPrevPage:
                if (_displayPageIndex > 0) {
                    _displayPageIndex--;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            case ActionKind.DisplayNextPage: {
                int count = _displayMode.GetAvailableResolutions().Count;
                int perPage = Math.Max(1, _displayVisibleCount);
                if ((_displayPageIndex + 1) * perPage < count) {
                    _displayPageIndex++;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            }
            case ActionKind.ApplyDisplay:
                ApplyResolutionByIndex(_selectedResolutionIndex);
                break;
            case ActionKind.ResetDisplayAuto:
                ResetResolutionAuto();
                break;
            case ActionKind.PersonalizationTargetDesktop:
                _personalizationTargetLock = false;
                _host?.Invalidate();
                break;
            case ActionKind.PersonalizationTargetLock:
                _personalizationTargetLock = true;
                _host?.Invalidate();
                break;
            case ActionKind.PersonalizationDefaultImage:
                ApplyDefaultBackgroundImage(_personalizationTargetLock);
                break;
            case ActionKind.PersonalizationSelectLivePack:
                if (button.Index >= 0 && button.Index < BuiltInLiveScenes.Length) {
                    (_, string packId, BackgroundMode mode) = BuiltInLiveScenes[button.Index];
                    ApplyLiveBackground(_personalizationTargetLock, packId, mode);
                }
                break;
            case ActionKind.PersonalizationBehaviorSettle:
                ApplyLiveDesktopBehavior(LiveDesktopBehavior.SettleOnUnlock);
                break;
            case ActionKind.PersonalizationBehaviorAlways:
                ApplyLiveDesktopBehavior(LiveDesktopBehavior.AlwaysAnimate);
                break;
            case ActionKind.PersonalizationFps:
                if (button.Index >= 0 && button.Index < LiveFpsOptions.Length) {
                    ApplyLiveTargetFps(LiveFpsOptions[button.Index]);
                }
                break;
            case ActionKind.PersonalizationSwatch:
                if (button.Index >= 0 && button.Index < ColorSwatches.Length) {
                    ApplyBackgroundColor(_personalizationTargetLock, ColorSwatches[button.Index].Hex);
                }
                break;
            case ActionKind.SelectTimeZone:
                _selectedTimeZoneIndex = button.Index;
                _host?.Invalidate();
                break;
            case ActionKind.TimePrevPage:
                if (_timeZonePageIndex > 0) {
                    _timeZonePageIndex--;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            case ActionKind.TimeNextPage: {
                int count = _time.GetAvailableTimeZones().Count;
                int perPage = Math.Max(1, _timeVisibleCount);
                if ((_timeZonePageIndex + 1) * perPage < count) {
                    _timeZonePageIndex++;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            }
            case ActionKind.ApplyTimeZone:
                ApplyTimeZoneByIndex(_selectedTimeZoneIndex);
                break;
            case ActionKind.ClockFormat12:
                SetClockFormat(false);
                break;
            case ActionKind.ClockFormat24:
                SetClockFormat(true);
                break;
            case ActionKind.SelectAccount:
                _selectedAccountIndex = button.Index;
                _host?.Invalidate();
                break;
            case ActionKind.AccountPrevPage:
                if (_accountPageIndex > 0) {
                    _accountPageIndex--;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            case ActionKind.AccountNextPage: {
                int count = _accounts.ListAccounts().Count;
                int perPage = Math.Max(1, _accountsVisibleCount);
                if ((_accountPageIndex + 1) * perPage < count) {
                    _accountPageIndex++;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            }
            case ActionKind.ToggleAccountRole:
                ToggleSelectedAccountRole(_selectedAccountIndex);
                break;
            case ActionKind.ToggleAccountInteractive:
                ToggleSelectedAccountInteractive(_selectedAccountIndex);
                break;
            case ActionKind.ToggleNewUserRole:
                _newUserPrivilege = _newUserPrivilege == PrivilegeLevel.Admin
                    ? PrivilegeLevel.Standard
                    : PrivilegeLevel.Admin;
                _host?.Invalidate();
                break;
            case ActionKind.ToggleNewUserInteractive:
                _newUserInteractive = !_newUserInteractive;
                _host?.Invalidate();
                break;
            case ActionKind.FocusUsernameBox:
                _focusedAccountField = AccountField.Username;
                _host?.Invalidate();
                break;
            case ActionKind.FocusPasswordBox:
                _focusedAccountField = AccountField.Password;
                _host?.Invalidate();
                break;
            case ActionKind.CreateAccount:
                CreateUserAccount(_usernameEdit.Text, _passwordEdit.Text, _newUserPrivilege, _newUserInteractive);
                break;
            case ActionKind.SetAccountPassword:
                UpdateSelectedAccountPassword(_selectedAccountIndex, _passwordEdit.Text);
                break;
            case ActionKind.DeleteAccount:
                DeleteSelectedAccount(_selectedAccountIndex);
                break;
            case ActionKind.ElevateOrDropUac:
                if (_elevatedByUsername is not null) {
                    DropElevation();
                } else {
                    TryElevateWithCredentials(_usernameEdit.Text, _passwordEdit.Text);
                }
                break;
        }
    }

    private bool HandleAccountsKeyInput(IReadOnlyList<UiKeyPress> keys) {
        bool changed = false;
        for (int index = 0; index < keys.Count; index++) {
            UiKeyPress key = keys[index];
            if (key.Key == ConsoleKey.Tab) {
                _focusedAccountField = _focusedAccountField == AccountField.Username
                    ? AccountField.Password
                    : AccountField.Username;
                changed = true;
                continue;
            }

            TextEditState activeField = _focusedAccountField == AccountField.Username ? _usernameEdit : _passwordEdit;
            if (activeField.HandleKey(
                    key,
                    pasteProvider: () => _clipboard is not null && _clipboard.TryGetText(out string p) ? p : null,
                    copySink: text => _clipboard?.SetText(text),
                    out bool _)) {
                changed = true;
            }
        }
        return changed;
    }

    private void SyncSelectionState() {
        IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
        DisplayInfo info = _displayMode.GetDisplayInfo();
        _selectedResolutionIndex = 0;
        int displayPerPage = Math.Max(1, _displayVisibleCount);
        for (int i = 0; i < modes.Count; i++) {
            if (modes[i].Width == info.Width && modes[i].Height == info.Height) {
                _selectedResolutionIndex = i;
                _displayPageIndex = i / displayPerPage;
                break;
            }
        }

        IReadOnlyList<TimeZoneSummary> zones = _time.GetAvailableTimeZones();
        _selectedTimeZoneIndex = 0;
        int timePerPage = Math.Max(1, _timeVisibleCount);
        for (int i = 0; i < zones.Count; i++) {
            if (string.Equals(zones[i].Id, _time.CurrentTimeZoneId, StringComparison.OrdinalIgnoreCase)) {
                _selectedTimeZoneIndex = i;
                _timeZonePageIndex = i / timePerPage;
                break;
            }
        }

        IReadOnlyList<UserAccount> accounts = _accounts.ListAccounts();
        _selectedAccountIndex = 0;
        _accountPageIndex = 0;
        int accountPerPage = Math.Max(1, _accountsVisibleCount);
        string? activeUsername = _sessionManager.ActiveAccount?.Username;
        if (!string.IsNullOrWhiteSpace(activeUsername)) {
            for (int i = 0; i < accounts.Count; i++) {
                if (string.Equals(accounts[i].Username, activeUsername, StringComparison.OrdinalIgnoreCase)) {
                    _selectedAccountIndex = i;
                    _accountPageIndex = i / accountPerPage;
                    break;
                }
            }
        }
        if (_activePage == SettingsPage.Network) {
            _networkTab.SyncFromService();
        }
    }

    private void ClearStatus() {
        _statusMessage = string.Empty;
        _statusExpiresAt = DateTime.MinValue;
        _statusNeedsStartTimestamp = false;
        _host?.Invalidate();
    }

    private void SetStatus(string message, uint colorArgb) {
        _statusMessage = message;
        _statusColorArgb = colorArgb;
        if (string.IsNullOrEmpty(message)) {
            _statusExpiresAt = DateTime.MinValue;
            _statusNeedsStartTimestamp = false;
        } else if (_lastKnownTime != DateTime.MinValue) {
            _statusExpiresAt = _lastKnownTime.AddSeconds(StatusTimeoutSeconds);
            _statusNeedsStartTimestamp = false;
        } else {
            _statusExpiresAt = DateTime.MinValue;
            _statusNeedsStartTimestamp = true;
        }
        _host?.Invalidate();
    }

    /* :: :: Layout & Input Helpers :: END :: */
}
