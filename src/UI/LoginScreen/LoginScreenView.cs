#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.LoginScreen;

public sealed class LoginScreenView : IUiScreen {
    /* :: :: Constants :: START :: */

    private const int MaxPasswordLength = 64;
    private const uint AvatarCircleArgb = 0xFF3A4454u;
    private const uint AvatarBorderArgb = 0x99FFFFFFu;
    private const uint AccountSelectedArgb = 0x990078D7u;
    private const uint AccountHoverArgb = 0xB32E3440u;
    private const uint AccountNormalArgb = 0x801E1E1Eu;
    private const uint SignInButtonArgb = 0xE60078D7u;
    private const uint SignInButtonHoverArgb = 0xFF1084E0u;
    private const uint ActionButtonArgb = 0xB3222222u;
    private const uint ActionButtonHoverArgb = 0xE6383838u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IAccountService _accountService;
    private readonly ISessionManager _sessionManager;
    private readonly IAssetService _assetService;
    private readonly IKernelLog? _log;
    private readonly LiveBackgroundController? _liveBackground;
    private readonly ITimeService? _timeService;
    private readonly IUserVaultService? _vaultService;
    private readonly IClipboardService? _clipboardService;

    private readonly List<UserAccount> _accounts = new();
    private readonly TextEditState _passwordEdit = new(MaxPasswordLength, isPassword: true);

    private ICompositor? _compositor;
    private bool _fullRedrawNeeded = true;
    private bool _isLiveBackground;
    private int _selectedIndex;
    private int _scrollOffset;
    private bool _capsLockActive;
    private bool _caretVisible = true;
    private DateTime _lastTypingTime = DateTime.MinValue;
    private string _errorMessage = string.Empty;
    private LoginHitTarget _hoveredTarget = LoginHitTarget.None;
    private int _hoveredAccountVisibleIndex = -1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public LoginScreenView(
        IAccountService accountService,
        ISessionManager sessionManager,
        IAssetService assetService,
        IKernelLog? log = null,
        LiveBackgroundController? liveBackground = null,
        ITimeService? timeService = null,
        IUserVaultService? vaultService = null,
        IClipboardService? clipboardService = null
    ) {
        _accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _assetService = assetService ?? throw new ArgumentNullException(nameof(assetService));
        _log = log;
        _liveBackground = liveBackground;
        _timeService = timeService;
        _vaultService = vaultService;
        _clipboardService = clipboardService;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IUiScreen :: START :: */

    public void OnEnter(ICompositor compositor) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _fullRedrawNeeded = true;
        _passwordEdit.Clear();
        _errorMessage = string.Empty;
        _capsLockActive = false;
        _caretVisible = true;
        _lastTypingTime = DateTime.MinValue;
        _hoveredTarget = LoginHitTarget.None;
        _hoveredAccountVisibleIndex = -1;

        ApplyBackground(compositor);
        LoadAccounts();

        compositor.InvalidateAll();
        _log?.Info("LoginScreen", $"Entered LoginScreen with {_accounts.Count} interactive account(s).");
    }

    public void OnExit() {
        _passwordEdit.Clear();
        _errorMessage = string.Empty;
        _compositor = null;
        _log?.Info("LoginScreen", "Exited LoginScreen.");
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        if (_accounts.Count == 0) {
            return UiTransitionRequest.None;
        }

        int screenWidth = _compositor?.Width ?? 1920;
        int screenHeight = _compositor?.Height ?? 1080;
        int visibleCount = Math.Min(_accounts.Count, LoginScreenLayout.MaxVisibleAccounts);
        LoginScreenLayout layout = LoginScreenLayout.Create(screenWidth, screenHeight, visibleCount, _compositor?.ScalePercent);
        UserAccount selectedAccount = _accounts[_selectedIndex];

        if (input.CapsLockActive != _capsLockActive) {
            _capsLockActive = input.CapsLockActive;
            _compositor?.Invalidate(layout.CapsLockWarningRect);
        }

        LoginHitTarget hover = layout.HitTest(
            input.MouseX,
            input.MouseY,
            selectedAccount.HasPassword,
            out int hoverVisibleIndex
        );
        if (hover != _hoveredTarget || hoverVisibleIndex != _hoveredAccountVisibleIndex) {
            InvalidateTargetRect(layout, _hoveredTarget, _hoveredAccountVisibleIndex);
            InvalidateTargetRect(layout, hover, hoverVisibleIndex);
            _hoveredTarget = hover;
            _hoveredAccountVisibleIndex = hoverVisibleIndex;
        }

        if (input.ScrollDelta != 0 &&
            _accounts.Count > LoginScreenLayout.MaxVisibleAccounts &&
            layout.AccountListRect.Contains(input.MouseX, input.MouseY)) {
            int maxScroll = _accounts.Count - LoginScreenLayout.MaxVisibleAccounts;
            int step = input.ScrollDelta > 0 ? -1 : 1;
            int nextOffset = Math.Clamp(_scrollOffset + step, 0, maxScroll);
            if (nextOffset != _scrollOffset) {
                _scrollOffset = nextOffset;
                _compositor?.Invalidate(layout.AccountListRect);
            }
        }

        if (input.LeftJustPressed) {
            switch (hover) {
                case LoginHitTarget.AccountItem: {
                    int targetIndex = _scrollOffset + hoverVisibleIndex;
                    if (targetIndex >= 0 && targetIndex < _accounts.Count && targetIndex != _selectedIndex) {
                        SelectAccount(targetIndex, layout);
                    }
                    break;
                }
                case LoginHitTarget.SignInButton:
                case LoginHitTarget.SubmitPassword: {
                    UiTransitionRequest authRequest = TryAuthenticateSelectedAccount(layout);
                    if (authRequest.Intent != UiTransitionIntent.None) {
                        return authRequest;
                    }
                    break;
                }
                case LoginHitTarget.ReturnToPreOs:
                    return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "LoginScreen Return to PreOs");
                case LoginHitTarget.Shutdown:
                    return new UiTransitionRequest(UiTransitionIntent.Shutdown, "LoginScreen Shutdown");
            }
        }

        for (int index = 0; index < input.Keys.Count; index++) {
            UiKeyPress key = input.Keys[index];
            switch (key.Key) {
                case ConsoleKey.Enter: {
                    UiTransitionRequest authRequest = TryAuthenticateSelectedAccount(layout);
                    if (authRequest.Intent != UiTransitionIntent.None) {
                        return authRequest;
                    }
                    break;
                }
                case ConsoleKey.UpArrow:
                    if (_accounts.Count > 1) {
                        int prev = (_selectedIndex - 1 + _accounts.Count) % _accounts.Count;
                        SelectAccount(prev, layout);
                    }
                    break;
                case ConsoleKey.DownArrow:
                    if (_accounts.Count > 1) {
                        int next = (_selectedIndex + 1) % _accounts.Count;
                        SelectAccount(next, layout);
                    }
                    break;
                case ConsoleKey.Escape:
                    if (_passwordEdit.Text.Length > 0 || _errorMessage.Length > 0) {
                        _passwordEdit.Clear();
                        _errorMessage = string.Empty;
                        _compositor?.Invalidate(layout.CenterCardRect);
                    }
                    break;
                default:
                    if (selectedAccount.HasPassword) {
                        bool handled = _passwordEdit.HandleKey(
                            key,
                            pasteProvider: () => _clipboardService is not null && _clipboardService.TryGetText(out string p) ? p : null,
                            copySink: null,
                            out bool textChanged
                        );
                        if (handled) {
                            if (textChanged) {
                                _errorMessage = string.Empty;
                            }
                            _lastTypingTime = localNow;
                            _caretVisible = true;
                            _compositor?.Invalidate(layout.PasswordBoxRect);
                            _compositor?.Invalidate(layout.ErrorTextRect);
                        }
                    }
                    break;
            }
        }

        if (_isLiveBackground && _compositor is not null) {
            if (_liveBackground is not null && _liveBackground.Tick(localNow, _compositor)) {
                _fullRedrawNeeded = true;
            }
        }

        if (selectedAccount.HasPassword) {
            bool nextCaretVisible;
            if (_lastTypingTime != DateTime.MinValue && Math.Abs((localNow - _lastTypingTime).TotalMilliseconds) < 500.0) {
                nextCaretVisible = true;
            } else {
                long period = localNow.Ticks / (TimeSpan.TicksPerMillisecond * 530L);
                nextCaretVisible = (period & 1L) == 0L;
            }
            if (nextCaretVisible != _caretVisible) {
                _caretVisible = nextCaretVisible;
                _compositor?.Invalidate(layout.PasswordInputRect);
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        int visibleCount = Math.Min(_accounts.Count, LoginScreenLayout.MaxVisibleAccounts);
        LoginScreenLayout layout = LoginScreenLayout.Create(compositor.Width, compositor.Height, Math.Max(1, visibleCount), compositor.ScalePercent);

        if (_fullRedrawNeeded) {
            compositor.DrawBackground(layout.ScreenBounds);
            if (_accounts.Count > 0) {
                UserAccount selectedAccount = _accounts[_selectedIndex];
                RenderCenterCard(compositor, layout, selectedAccount);
                RenderAccountList(compositor, layout);
            }
            RenderBottomRightControls(compositor, layout);
            _fullRedrawNeeded = false;
            return;
        }

        UiRect dirty = compositor.DirtyBounds;
        if (dirty.Width <= 0 || dirty.Height <= 0) {
            return;
        }

        compositor.DrawBackground(dirty);

        if (_accounts.Count > 0) {
            UserAccount selectedAccount = _accounts[_selectedIndex];
            if (dirty.Intersects(layout.CenterCardRect)) {
                RenderCenterCard(compositor, layout, selectedAccount);
            }
            if (dirty.Intersects(layout.AccountListRect)) {
                RenderAccountList(compositor, layout);
            }
        }

        if (dirty.Intersects(layout.ReturnToPreOsButtonRect) || dirty.Intersects(layout.ShutdownButtonRect)) {
            RenderBottomRightControls(compositor, layout);
        }
    }

    /* :: :: IUiScreen :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderCenterCard(
        ICompositor compositor,
        LoginScreenLayout layout,
        UserAccount selectedAccount
    ) {
        compositor.FillCircle(layout.AvatarCenterX, layout.AvatarCenterY, layout.AvatarRadius, AvatarCircleArgb);

        string initial = string.IsNullOrEmpty(selectedAccount.Username)
            ? "?"
            : selectedAccount.Username.Substring(0, 1).ToUpperInvariant();
        int initialW = compositor.MeasureTextWidth(initial, layout.AvatarTextFontSize);
        int initialH = compositor.MeasureTextHeight(layout.AvatarTextFontSize);
        compositor.DrawText(
            initial,
            layout.AvatarCenterX - initialW / 2,
            layout.AvatarCenterY - initialH / 2,
            layout.AvatarTextFontSize,
            FallbackAssets.TextPrimaryArgb
        );

        DrawCenteredText(
            compositor,
            selectedAccount.Username,
            layout.UsernameRect,
            layout.UsernameFontSize,
            FallbackAssets.TextPrimaryArgb
        );

        if (!selectedAccount.HasPassword) {
            uint buttonFill = _hoveredTarget == LoginHitTarget.SignInButton
                ? SignInButtonHoverArgb
                : SignInButtonArgb;
            compositor.FillRect(layout.SignInButtonRect, buttonFill);
            compositor.DrawRectOutline(layout.SignInButtonRect, AvatarBorderArgb, 1);
            DrawCenteredText(
                compositor,
                "Sign in",
                layout.SignInButtonRect,
                layout.ControlFontSize,
                FallbackAssets.TextPrimaryArgb
            );
        } else {
            compositor.FillRect(layout.PasswordInputRect, FallbackAssets.ControlSurfaceArgb);
            compositor.DrawRectOutline(layout.PasswordBoxRect, FallbackAssets.ControlBorderArgb, 1);

            uint submitFill = _hoveredTarget == LoginHitTarget.SubmitPassword
                ? SignInButtonHoverArgb
                : FallbackAssets.AccentBlueArgb;
            compositor.FillRect(layout.PasswordSubmitRect, submitFill);
            DrawCenteredText(
                compositor,
                ">",
                layout.PasswordSubmitRect,
                layout.ControlFontSize,
                FallbackAssets.TextPrimaryArgb
            );

            int textHeight = compositor.MeasureTextHeight(layout.ControlFontSize);
            int textY = layout.PasswordInputRect.Y + (layout.PasswordInputRect.Height - textHeight) / 2;
            int padX = UiScaling.Scale(12, layout.ScalePercent);
            int textX = layout.PasswordInputRect.X + padX;
            int maxTextWidth = Math.Max(32, layout.PasswordInputRect.Width - padX * 2);

            string? drawnMasked = null;
            if (_passwordEdit.Text.Length == 0) {
                compositor.DrawText(
                    "Password",
                    textX,
                    textY,
                    layout.ControlFontSize,
                    FallbackAssets.TextMutedArgb
                );
            } else {
                drawnMasked = BuildClippedMask(compositor, _passwordEdit.Text.Length, layout.ControlFontSize, maxTextWidth);
                if (_passwordEdit.HasSelection) {
                    int selW = Math.Min(maxTextWidth, compositor.MeasureTextWidth(drawnMasked, layout.ControlFontSize));
                    compositor.FillRect(new UiRect(textX, textY, selW, textHeight), FallbackAssets.AccentBlueArgb);
                }
                compositor.DrawText(
                    drawnMasked,
                    textX,
                    textY,
                    layout.ControlFontSize,
                    FallbackAssets.TextPrimaryArgb
                );
            }

            if (_caretVisible) {
                int caretPrefixLen = drawnMasked is null
                    ? 0
                    : Math.Clamp(_passwordEdit.CaretIndex, 0, drawnMasked.Length);
                string caretPrefix = drawnMasked is null ? string.Empty : drawnMasked.Substring(0, caretPrefixLen);
                int caretX = caretPrefix.Length == 0
                    ? textX
                    : Math.Min(layout.PasswordInputRect.Right - padX, textX + compositor.MeasureTextWidth(caretPrefix, layout.ControlFontSize) + 1);
                int caretW = Math.Max(2, UiScaling.Scale(2, layout.ScalePercent));
                int caretH = Math.Min(layout.PasswordInputRect.Height - 6, Math.Max(textHeight, UiScaling.Scale(18, layout.ScalePercent)));
                int caretY = layout.PasswordInputRect.Y + Math.Max(3, (layout.PasswordInputRect.Height - caretH) / 2);
                compositor.FillRect(new UiRect(caretX, caretY, caretW, caretH), FallbackAssets.TextPrimaryArgb);
            }

            if (_capsLockActive) {
                DrawCenteredText(
                    compositor,
                    "Caps Lock is on",
                    layout.CapsLockWarningRect,
                    layout.SmallFontSize,
                    FallbackAssets.WarningTextArgb
                );
            }
        }

        if (!string.IsNullOrEmpty(_errorMessage)) {
            DrawCenteredText(
                compositor,
                _errorMessage,
                layout.ErrorTextRect,
                layout.SmallFontSize,
                FallbackAssets.ErrorTextArgb
            );
        }
    }

    private void RenderAccountList(ICompositor compositor, LoginScreenLayout layout) {
        int visibleCount = Math.Min(layout.AccountItemRects.Length, _accounts.Count - _scrollOffset);
        int badgeOffsetX = UiScaling.Scale(26, layout.ScalePercent);
        int textOffsetX = UiScaling.Scale(54, layout.ScalePercent);

        for (int row = 0; row < visibleCount; row++) {
            int accountIndex = _scrollOffset + row;
            UserAccount account = _accounts[accountIndex];
            UiRect itemRect = layout.AccountItemRects[row];
            bool isSelected = accountIndex == _selectedIndex;
            bool isHovered = _hoveredTarget == LoginHitTarget.AccountItem && _hoveredAccountVisibleIndex == row;

            uint fill = isSelected
                ? AccountSelectedArgb
                : (isHovered ? AccountHoverArgb : AccountNormalArgb);
            compositor.FillRect(itemRect, fill);
            compositor.DrawRectOutline(
                itemRect,
                isSelected ? FallbackAssets.TextPrimaryArgb : FallbackAssets.ControlBorderArgb,
                1
            );

            int badgeCenterX = itemRect.X + badgeOffsetX;
            int badgeCenterY = itemRect.Y + itemRect.Height / 2;
            compositor.FillCircle(badgeCenterX, badgeCenterY, layout.AccountBadgeRadius, AvatarCircleArgb);

            string badgeChar = string.IsNullOrEmpty(account.Username)
                ? "?"
                : account.Username.Substring(0, 1).ToUpperInvariant();
            int charW = compositor.MeasureTextWidth(badgeChar, layout.SmallFontSize);
            int charH = compositor.MeasureTextHeight(layout.SmallFontSize);
            compositor.DrawText(
                badgeChar,
                badgeCenterX - charW / 2,
                badgeCenterY - charH / 2,
                layout.SmallFontSize,
                FallbackAssets.TextPrimaryArgb
            );

            int nameH = compositor.MeasureTextHeight(layout.ControlFontSize);
            int nameY = itemRect.Y + (itemRect.Height - nameH) / 2;
            compositor.DrawText(
                account.Username,
                itemRect.X + textOffsetX,
                nameY,
                layout.ControlFontSize,
                FallbackAssets.TextPrimaryArgb
            );
        }
    }

    private void RenderBottomRightControls(ICompositor compositor, LoginScreenLayout layout) {
        uint returnFill = _hoveredTarget == LoginHitTarget.ReturnToPreOs ? ActionButtonHoverArgb : ActionButtonArgb;
        compositor.FillRect(layout.ReturnToPreOsButtonRect, returnFill);
        compositor.DrawRectOutline(layout.ReturnToPreOsButtonRect, FallbackAssets.ControlBorderArgb, 1);
        DrawCenteredText(
            compositor,
            "Return to PreOs",
            layout.ReturnToPreOsButtonRect,
            layout.SmallFontSize,
            FallbackAssets.TextPrimaryArgb
        );

        uint shutdownFill = _hoveredTarget == LoginHitTarget.Shutdown ? ActionButtonHoverArgb : ActionButtonArgb;
        compositor.FillRect(layout.ShutdownButtonRect, shutdownFill);
        compositor.DrawRectOutline(layout.ShutdownButtonRect, FallbackAssets.ControlBorderArgb, 1);
        DrawCenteredText(
            compositor,
            "Shutdown",
            layout.ShutdownButtonRect,
            layout.SmallFontSize,
            FallbackAssets.TextPrimaryArgb
        );
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: State & Auth Helpers :: START :: */

    private void InvalidateTargetRect(LoginScreenLayout layout, LoginHitTarget target, int visibleAccountIndex) {
        if (_compositor is null) {
            return;
        }

        switch (target) {
            case LoginHitTarget.AccountItem:
                if (visibleAccountIndex >= 0 && visibleAccountIndex < layout.AccountItemRects.Length) {
                    _compositor.Invalidate(layout.AccountItemRects[visibleAccountIndex]);
                }
                break;
            case LoginHitTarget.SignInButton:
                _compositor.Invalidate(layout.SignInButtonRect);
                break;
            case LoginHitTarget.SubmitPassword:
                _compositor.Invalidate(layout.PasswordSubmitRect);
                break;
            case LoginHitTarget.ReturnToPreOs:
                _compositor.Invalidate(layout.ReturnToPreOsButtonRect);
                break;
            case LoginHitTarget.Shutdown:
                _compositor.Invalidate(layout.ShutdownButtonRect);
                break;
        }
    }

    private void ApplyBackground(ICompositor compositor) {
        BackgroundSettings settings = _assetService.GetLockScreenBackgroundSettings();
        DateTime localNow = _timeService?.GetLocalNow() ?? DateTime.UtcNow;

        if (_liveBackground is not null
            && _liveBackground.ConfigureForScreen(settings, isLockedOrLogin: true, localNow, _assetService, compositor, tintOverlayArgb: FallbackAssets.ScrimDarkArgb)) {
            _isLiveBackground = true;
            return;
        }
        _isLiveBackground = false;

        uint fallbackColor = settings.SolidColorArgb != 0
            ? settings.SolidColorArgb
            : FallbackAssets.LockBackgroundArgb;

        if (settings.Mode == BackgroundMode.Image && !string.IsNullOrWhiteSpace(settings.WallpaperPath)) {
            AssetLoadResult asset = _assetService.LoadWallpaperImage(UiAssetKind.LockWallpaper, settings.WallpaperPath);
            if (SharedCompositor.TryDecodeAssetImage(asset, out int[] pixels, out int width, out int height, _log)) {
                compositor.SetWallpaper(pixels, width, height, FallbackAssets.ScrimDarkArgb);
                return;
            }
        }

        compositor.SetSolidBackground(DarkenArgb(fallbackColor, FallbackAssets.ScrimDarkArgb));
    }

    private static uint DarkenArgb(uint baseArgb, uint overlayArgb) {
        int alpha = (int)(overlayArgb >> 24);
        int invAlpha = 255 - alpha;
        int r = (int)((overlayArgb >> 16) & 0xFFu) * alpha + (int)((baseArgb >> 16) & 0xFFu) * invAlpha + 128;
        int g = (int)((overlayArgb >> 8) & 0xFFu) * alpha + (int)((baseArgb >> 8) & 0xFFu) * invAlpha + 128;
        int b = (int)(overlayArgb & 0xFFu) * alpha + (int)(baseArgb & 0xFFu) * invAlpha + 128;
        uint outR = (uint)((r + (r >> 8)) >> 8);
        uint outG = (uint)((g + (g >> 8)) >> 8);
        uint outB = (uint)((b + (b >> 8)) >> 8);
        return 0xFF000000u | (outR << 16) | (outG << 8) | outB;
    }

    private void LoadAccounts() {
        _accounts.Clear();
        IReadOnlyList<UserAccount> all = _accountService.ListAccounts();
        for (int index = 0; index < all.Count; index++) {
            if (all[index].IsInteractive) {
                _accounts.Add(all[index]);
            }
        }

        if (_accounts.Count == 0) {
            _accounts.Add(_accountService.GetDefaultAccount());
        }

        int preferredIndex = 0;
        UserAccount? active = _sessionManager.ActiveAccount;
        if (active is not null) {
            for (int index = 0; index < _accounts.Count; index++) {
                if (string.Equals(_accounts[index].Username, active.Username, StringComparison.OrdinalIgnoreCase)) {
                    preferredIndex = index;
                    break;
                }
            }
        } else {
            for (int index = 0; index < _accounts.Count; index++) {
                if (string.Equals(_accounts[index].Username, "SYSTEM", StringComparison.OrdinalIgnoreCase)) {
                    preferredIndex = index;
                    break;
                }
            }
        }

        _selectedIndex = preferredIndex;
        EnsureSelectionVisible();
    }

    private void SelectAccount(int index, LoginScreenLayout layout) {
        _selectedIndex = Math.Clamp(index, 0, _accounts.Count - 1);
        EnsureSelectionVisible();
        _passwordEdit.Clear();
        _errorMessage = string.Empty;
        _caretVisible = true;
        _lastTypingTime = DateTime.MinValue;
        _compositor?.Invalidate(layout.AccountListRect);
        _compositor?.Invalidate(layout.CenterCardRect);
    }

    private void EnsureSelectionVisible() {
        if (_accounts.Count <= LoginScreenLayout.MaxVisibleAccounts) {
            _scrollOffset = 0;
            return;
        }

        if (_selectedIndex < _scrollOffset) {
            _scrollOffset = _selectedIndex;
        } else if (_selectedIndex >= _scrollOffset + LoginScreenLayout.MaxVisibleAccounts) {
            _scrollOffset = _selectedIndex - LoginScreenLayout.MaxVisibleAccounts + 1;
        }
    }

    private UiTransitionRequest TryAuthenticateSelectedAccount(LoginScreenLayout layout) {
        UserAccount account = _accounts[_selectedIndex];
        string password = account.HasPassword ? _passwordEdit.Text : string.Empty;
        AuthResult result = _accountService.Authenticate(account.Username, password);

        if (result.Succeeded && result.Account is not null) {
            _vaultService?.UnlockForSession(result.Account, password, out _);
            _clipboardService?.SetLocked(false);
            _passwordEdit.Clear();
            _errorMessage = string.Empty;
            _sessionManager.SignIn(result.Account);
            _log?.Info("LoginScreen", $"Authenticated '{result.Account.Username}'.");
            return new UiTransitionRequest(UiTransitionIntent.ShowDesktop, $"Signed in as {result.Account.Username}");
        }

        _passwordEdit.Clear();
        _errorMessage = string.IsNullOrWhiteSpace(result.Message)
            ? "The password is incorrect. Try again."
            : result.Message;
        _log?.Warning("LoginScreen", $"Authentication failed for '{account.Username}'.");
        _compositor?.Invalidate(layout.CenterCardRect);
        return UiTransitionRequest.None;
    }

    private static string BuildClippedMask(ICompositor compositor, int charCount, int fontSize, int maxWidth) {
        string full = new('\u2022', charCount);
        if (compositor.MeasureTextWidth(full, fontSize) <= maxWidth) {
            return full;
        }

        int visible = charCount;
        while (visible > 1) {
            visible--;
            string candidate = new('\u2022', visible);
            if (compositor.MeasureTextWidth(candidate, fontSize) <= maxWidth) {
                return candidate;
            }
        }
        return "\u2022";
    }

    private static void DrawCenteredText(
        ICompositor compositor,
        string text,
        UiRect bounds,
        int fontSize,
        uint colorArgb
    ) {
        int textWidth = compositor.MeasureTextWidth(text, fontSize);
        int textHeight = compositor.MeasureTextHeight(fontSize);
        int x = bounds.X + Math.Max(0, (bounds.Width - textWidth) / 2);
        int y = bounds.Y + Math.Max(0, (bounds.Height - textHeight) / 2);
        compositor.DrawText(text, x, y, fontSize, colorArgb);
    }

    /* :: :: State & Auth Helpers :: END :: */
}