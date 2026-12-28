#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.KeyboardDebugger;

/// <summary>
/// Full 104-key ANSI visual keyboard debugger with live key highlights,
/// Lock LEDs, held-modifier badges, and two independent side-by-side log panels:
/// raw Key Presses and Detected Combinations.
/// </summary>
public sealed class KeyboardDebuggerClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const uint BgArgb = 0xFF1A1C20u;
    private const uint PanelSurfaceArgb = 0xFF22252Bu;
    private const uint HeaderSurfaceArgb = 0xFF292D35u;
    private const uint BorderArgb = 0xFF3E4450u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint KeyDefaultArgb = 0xFF2E333Du;
    private const uint KeyBorderArgb = 0xFF4B5260u;
    private const uint KeyActiveArgb = 0xFF0091FFu;
    private const uint KeyActiveBorderArgb = 0xFF8CD3FFu;
    private const uint KeyModHeldArgb = 0xFF2D6A4Fu;
    private const uint KeyModHeldBorderArgb = 0xFF74C69Du;
    private const uint LedOffArgb = 0xFF3A3F49u;
    private const uint LedOnArgb = 0xFF6CCB5Fu;
    private const uint ButtonSurfaceArgb = 0xFF323742u;
    private const uint ButtonHoverArgb = 0xFF434A58u;
    private const uint TextPrimaryArgb = 0xFFF2F4F8u;
    private const uint TextSecondaryArgb = 0xFFB8C0CCu;
    private const uint TextMutedArgb = 0xFF8A93A3u;
    private const uint HandledBadgeArgb = 0xFF6CCB5Fu;
    private const uint RawBadgeArgb = 0xFFF4B942u;

    private const float TotalKeyboardUnits = 22.5f;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private readonly record struct KeyCap(
        string KeyId,
        string Label,
        float UnitX,
        float UnitY,
        float UnitW,
        float UnitH = 1.0f,
        bool IsModifier = false
    );

    /* :: :: Types :: END :: */
    // //
    /* :: :: Static 104-Key Layout :: START :: */

    private static readonly KeyCap[] Ansi104Layout = BuildAnsi104Layout();

    /* :: :: Static 104-Key Layout :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IKeyDebugLogService _keyDebugLog;
    private readonly IKernelLog? _log;

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private UiRect _clearKeysBtn;
    private UiRect _clearCombosBtn;
    private bool _hoverClearKeys;
    private bool _hoverClearCombos;

    private long _lastKeyVersion = -1;
    private long _lastComboVersion = -1;
    private int _lastHighlightCount = -1;
    private bool _lastShiftHeld;
    private bool _lastCtrlHeld;
    private bool _lastAltHeld;
    private bool _lastWinHeld;
    private bool _lastCaps;
    private bool _lastNum;
    private bool _lastScroll;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public KeyboardDebuggerClient(IKeyDebugLogService keyDebugLog, IKernelLog? log = null) {
        _keyDebugLog = keyDebugLog ?? throw new ArgumentNullException(nameof(keyDebugLog));
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _lastKeyVersion = -1;
        _lastComboVersion = -1;
        _log?.Info("KeyboardDebugger", "Opened Keyboard Debugger.");
    }

    public void OnClose() {
        _host = null;
        _log?.Info("KeyboardDebugger", "Closed Keyboard Debugger.");
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        bool hoverKeys = _clearKeysBtn.Contains(input.MouseX, input.MouseY);
        bool hoverCombos = _clearCombosBtn.Contains(input.MouseX, input.MouseY);
        bool needInvalidate = false;

        if (hoverKeys != _hoverClearKeys || hoverCombos != _hoverClearCombos) {
            _hoverClearKeys = hoverKeys;
            _hoverClearCombos = hoverCombos;
            needInvalidate = true;
        }

        if (input.LeftJustPressed && isFocused) {
            if (hoverKeys) {
                _keyDebugLog.ClearKeyPressLog();
                needInvalidate = true;
            } else if (hoverCombos) {
                _keyDebugLog.ClearComboLog();
                needInvalidate = true;
            }
        }

        int activeHighlightCount = _keyDebugLog.GetHighlightedKeys().Count;
        if (_keyDebugLog.KeyPressVersion != _lastKeyVersion
            || _keyDebugLog.ComboVersion != _lastComboVersion
            || activeHighlightCount != _lastHighlightCount
            || _keyDebugLog.IsShiftHeld != _lastShiftHeld
            || _keyDebugLog.IsControlHeld != _lastCtrlHeld
            || _keyDebugLog.IsAltHeld != _lastAltHeld
            || _keyDebugLog.IsWinHeld != _lastWinHeld
            || _keyDebugLog.CapsLockActive != _lastCaps
            || _keyDebugLog.NumLockActive != _lastNum
            || _keyDebugLog.ScrollLockActive != _lastScroll) {
            needInvalidate = true;
        }

        if (needInvalidate) {
            _host?.Invalidate();
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        _clientBounds = clientBounds;
        _lastKeyVersion = _keyDebugLog.KeyPressVersion;
        _lastComboVersion = _keyDebugLog.ComboVersion;
        _lastHighlightCount = _keyDebugLog.GetHighlightedKeys().Count;
        _lastShiftHeld = _keyDebugLog.IsShiftHeld;
        _lastCtrlHeld = _keyDebugLog.IsControlHeld;
        _lastAltHeld = _keyDebugLog.IsAltHeld;
        _lastWinHeld = _keyDebugLog.IsWinHeld;
        _lastCaps = _keyDebugLog.CapsLockActive;
        _lastNum = _keyDebugLog.NumLockActive;
        _lastScroll = _keyDebugLog.ScrollLockActive;

        compositor.FillRect(clientBounds, BgArgb);

        int pad = compositor.Scale(10);
        int headerH = compositor.Scale(32);
        UiRect topBar = new(clientBounds.X, clientBounds.Y, clientBounds.Width, headerH);
        compositor.FillRect(topBar, HeaderSurfaceArgb);
        compositor.FillRect(new UiRect(topBar.X, topBar.Bottom - 1, topBar.Width, 1), BorderArgb);

        int smallFont = compositor.ScaleFont(11);
        int bodyFont = compositor.ScaleFont(12);
        int barTextY = topBar.Y + Math.Max(0, (topBar.Height - compositor.MeasureTextHeight(smallFont)) / 2);

        string hint = "Full ANSI 104-Key Live Monitor  |  In QEMU press Ctrl+Alt+G to grab Win/Alt keys";
        compositor.DrawText(
            ClipText(compositor, hint, smallFont, Math.Max(60, topBar.Width - compositor.Scale(180))),
            topBar.X + pad,
            barTextY,
            smallFont,
            TextSecondaryArgb
        );

        DrawLockLeds(compositor, topBar, smallFont);

        int availW = Math.Max(200, clientBounds.Width - pad * 2);
        int availH = Math.Max(180, clientBounds.Height - headerH - pad * 3);
        int kbMaxH = Math.Clamp((int)(availH * 0.50), compositor.Scale(150), compositor.Scale(250));
        int unitPx = Math.Max(14, Math.Min(availW / 23, kbMaxH / 7));
        int kbWidth = (int)(TotalKeyboardUnits * unitPx);
        int kbHeight = (int)(6.4f * unitPx);
        int kbX = clientBounds.X + Math.Max(pad, (clientBounds.Width - kbWidth) / 2);
        int kbY = topBar.Bottom + pad;
        UiRect kbPanel = new(kbX - compositor.Scale(6), kbY - compositor.Scale(6), kbWidth + compositor.Scale(12), kbHeight + compositor.Scale(12));

        compositor.FillRect(kbPanel, PanelSurfaceArgb);
        compositor.DrawRectOutline(kbPanel, BorderArgb, 1);

        RenderKeyboard(compositor, kbX, kbY, unitPx, smallFont);

        int logsTop = kbPanel.Bottom + pad;
        int logsHeight = Math.Max(80, clientBounds.Bottom - logsTop - pad);
        int colGap = pad;
        int leftW = Math.Max(100, (availW - colGap) / 2);
        int rightW = Math.Max(100, availW - leftW - colGap);

        UiRect leftPanel = new(clientBounds.X + pad, logsTop, leftW, logsHeight);
        UiRect rightPanel = new(leftPanel.Right + colGap, logsTop, rightW, logsHeight);

        IReadOnlyList<KeyDebugLogEntry> keyEntries = _keyDebugLog.GetKeyPressEntries();
        IReadOnlyList<KeyComboLogEntry> comboEntries = _keyDebugLog.GetComboEntries();

        _clearKeysBtn = RenderLogPanelHeader(compositor, leftPanel, $"Key Presses ({keyEntries.Count})", _hoverClearKeys, smallFont);
        RenderKeyPressRows(compositor, leftPanel, keyEntries, smallFont, bodyFont);

        _clearCombosBtn = RenderLogPanelHeader(compositor, rightPanel, $"Detected Combinations ({comboEntries.Count})", _hoverClearCombos, smallFont);
        RenderComboRows(compositor, rightPanel, comboEntries, smallFont, bodyFont);
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void DrawLockLeds(ICompositor compositor, UiRect topBar, int fontSize) {
        int ledSize = Math.Max(7, compositor.Scale(8));
        int gap = compositor.Scale(12);
        int textH = compositor.MeasureTextHeight(fontSize);
        int textY = topBar.Y + Math.Max(0, (topBar.Height - textH) / 2);
        int ledY = topBar.Y + Math.Max(0, (topBar.Height - ledSize) / 2);

        (string Label, bool Active)[] leds = {
            ("NUM", _keyDebugLog.NumLockActive),
            ("CAPS", _keyDebugLog.CapsLockActive),
            ("SCR", _keyDebugLog.ScrollLockActive),
        };

        int cursorX = topBar.Right - compositor.Scale(10);
        for (int i = leds.Length - 1; i >= 0; i--) {
            int lw = compositor.MeasureTextWidth(leds[i].Label, fontSize);
            cursorX -= lw;
            compositor.DrawText(leds[i].Label, cursorX, textY, fontSize, leds[i].Active ? TextPrimaryArgb : TextMutedArgb);
            cursorX -= ledSize + 4;
            compositor.FillRect(new UiRect(cursorX, ledY, ledSize, ledSize), leds[i].Active ? LedOnArgb : LedOffArgb);
            cursorX -= gap;
        }
    }

    private void RenderKeyboard(ICompositor compositor, int originX, int originY, int unitPx, int fontSize) {
        int gap = Math.Max(2, unitPx / 12);
        int labelFont = Math.Max(10, Math.Min(fontSize, unitPx / 2 - 2));

        for (int i = 0; i < Ansi104Layout.Length; i++) {
            KeyCap cap = Ansi104Layout[i];
            int x = originX + (int)(cap.UnitX * unitPx);
            int y = originY + (int)(cap.UnitY * unitPx);
            int w = Math.Max(8, (int)(cap.UnitW * unitPx) - gap);
            int h = Math.Max(8, (int)(cap.UnitH * unitPx) - gap);
            UiRect rect = new(x, y, w, h);

            bool highlighted = _keyDebugLog.IsKeyHighlighted(cap.KeyId);
            bool modHeld = cap.IsModifier && IsModifierCurrentlyHeld(cap.KeyId);

            uint fill = highlighted
                ? KeyActiveArgb
                : modHeld
                    ? KeyModHeldArgb
                    : KeyDefaultArgb;
            uint border = highlighted
                ? KeyActiveBorderArgb
                : modHeld
                    ? KeyModHeldBorderArgb
                    : KeyBorderArgb;

            compositor.FillRect(rect, fill);
            compositor.DrawRectOutline(rect, border, 1);

            string clipped = ClipText(compositor, cap.Label, labelFont, Math.Max(4, w - 4));
            int tw = compositor.MeasureTextWidth(clipped, labelFont);
            int th = compositor.MeasureTextHeight(labelFont);
            compositor.DrawText(
                clipped,
                rect.X + Math.Max(2, (rect.Width - tw) / 2),
                rect.Y + Math.Max(1, (rect.Height - th) / 2),
                labelFont,
                highlighted ? 0xFFFFFFFFu : TextPrimaryArgb
            );
        }
    }

    private bool IsModifierCurrentlyHeld(string keyId) {
        if (string.Equals(keyId, "LShift", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyId, "RShift", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.IsShiftHeld;
        }
        if (string.Equals(keyId, "LCtrl", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyId, "RCtrl", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.IsControlHeld;
        }
        if (string.Equals(keyId, "LAlt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyId, "RAlt", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.IsAltHeld;
        }
        if (string.Equals(keyId, "LWin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyId, "RWin", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.IsWinHeld;
        }
        if (string.Equals(keyId, "CapsLock", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.CapsLockActive;
        }
        if (string.Equals(keyId, "NumLock", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.NumLockActive;
        }
        if (string.Equals(keyId, "ScrLk", StringComparison.OrdinalIgnoreCase)) {
            return _keyDebugLog.ScrollLockActive;
        }
        return false;
    }

    private static UiRect RenderLogPanelHeader(
        ICompositor compositor,
        UiRect panelRect,
        string title,
        bool hoverClear,
        int fontSize
    ) {
        compositor.FillRect(panelRect, PanelSurfaceArgb);
        compositor.DrawRectOutline(panelRect, BorderArgb, 1);

        int headerH = compositor.Scale(28);
        UiRect header = new(panelRect.X + 1, panelRect.Y + 1, Math.Max(1, panelRect.Width - 2), headerH);
        compositor.FillRect(header, HeaderSurfaceArgb);
        compositor.FillRect(new UiRect(header.X, header.Bottom - 1, header.Width, 1), BorderArgb);

        int btnW = compositor.Scale(58);
        int btnH = Math.Max(16, headerH - compositor.Scale(8));
        UiRect clearBtn = new(header.Right - btnW - compositor.Scale(6), header.Y + (headerH - btnH) / 2, btnW, btnH);

        int titleMaxW = Math.Max(20, clearBtn.X - header.X - compositor.Scale(14));
        int ty = header.Y + Math.Max(0, (headerH - compositor.MeasureTextHeight(fontSize)) / 2);
        compositor.DrawText(ClipText(compositor, title, fontSize, titleMaxW), header.X + compositor.Scale(8), ty, fontSize, TextPrimaryArgb);

        compositor.FillRect(clearBtn, hoverClear ? ButtonHoverArgb : ButtonSurfaceArgb);
        compositor.DrawRectOutline(clearBtn, hoverClear ? AccentArgb : BorderArgb, 1);
        string clearText = "Clear";
        int cw = compositor.MeasureTextWidth(clearText, fontSize);
        int ch = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            clearText,
            clearBtn.X + Math.Max(2, (clearBtn.Width - cw) / 2),
            clearBtn.Y + Math.Max(0, (clearBtn.Height - ch) / 2),
            fontSize,
            TextPrimaryArgb
        );

        return clearBtn;
    }

    private static void RenderKeyPressRows(
        ICompositor compositor,
        UiRect panelRect,
        IReadOnlyList<KeyDebugLogEntry> entries,
        int smallFont,
        int bodyFont
    ) {
        int headerH = compositor.Scale(29);
        int bodyTop = panelRect.Y + headerH + 4;
        int lineH = compositor.MeasureTextHeight(smallFont) + 4;
        int padX = compositor.Scale(8);
        int maxW = Math.Max(20, panelRect.Width - padX * 2);
        int maxRows = Math.Max(1, (panelRect.Bottom - bodyTop - 4) / Math.Max(1, lineH));

        if (entries.Count == 0) {
            compositor.DrawText("Press any key to log events...", panelRect.X + padX, bodyTop + 4, bodyFont, TextMutedArgb);
            return;
        }

        int shown = Math.Min(entries.Count, maxRows);
        for (int row = 0; row < shown; row++) {
            // Newest entry first at top of log pane for immediate live feedback.
            KeyDebugLogEntry entry = entries[entries.Count - 1 - row];
            int y = bodyTop + row * lineH;
            string line = $"{entry.TimestampUtc:HH:mm:ss}  {entry.DisplayText}";
            uint color = entry.IsRelease ? TextMutedArgb : TextPrimaryArgb;
            compositor.DrawText(ClipText(compositor, line, smallFont, maxW), panelRect.X + padX, y, smallFont, color);
        }
    }

    private static void RenderComboRows(
        ICompositor compositor,
        UiRect panelRect,
        IReadOnlyList<KeyComboLogEntry> entries,
        int smallFont,
        int bodyFont
    ) {
        int headerH = compositor.Scale(29);
        int bodyTop = panelRect.Y + headerH + 4;
        int lineH = compositor.MeasureTextHeight(smallFont) + 4;
        int padX = compositor.Scale(8);
        int maxW = Math.Max(20, panelRect.Width - padX * 2);
        int maxRows = Math.Max(1, (panelRect.Bottom - bodyTop - 4) / Math.Max(1, lineH));

        if (entries.Count == 0) {
            compositor.DrawText("Press a shortcut (Ctrl/Alt/Win+Key)...", panelRect.X + padX, bodyTop + 4, bodyFont, TextMutedArgb);
            return;
        }

        int shown = Math.Min(entries.Count, maxRows);
        for (int row = 0; row < shown; row++) {
            KeyComboLogEntry entry = entries[entries.Count - 1 - row];
            int y = bodyTop + row * lineH;
            string tag = entry.HandledByOs ? "[OS]" : "[RAW]";
            string line = $"{entry.TimestampUtc:HH:mm:ss} {tag} {entry.Combination} -> {entry.ActionLabel}";
            uint color = entry.HandledByOs ? HandledBadgeArgb : RawBadgeArgb;
            compositor.DrawText(ClipText(compositor, line, smallFont, maxW), panelRect.X + padX, y, smallFont, color);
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
    /* :: :: ANSI 104-Key Geometry :: START :: */

    private static KeyCap[] BuildAnsi104Layout() {
        List<KeyCap> keys = new(104);

        // Row 0: Function row (y = 0)
        keys.Add(new KeyCap("Esc", "Esc", 0f, 0f, 1f));
        for (int i = 0; i < 4; i++) {
            keys.Add(new KeyCap($"F{i + 1}", $"F{i + 1}", 2f + i, 0f, 1f));
        }
        for (int i = 0; i < 4; i++) {
            keys.Add(new KeyCap($"F{i + 5}", $"F{i + 5}", 6.5f + i, 0f, 1f));
        }
        for (int i = 0; i < 4; i++) {
            keys.Add(new KeyCap($"F{i + 9}", $"F{i + 9}", 11f + i, 0f, 1f));
        }
        keys.Add(new KeyCap("PrtSc", "Prt", 15.25f, 0f, 1f));
        keys.Add(new KeyCap("ScrLk", "Scr", 16.25f, 0f, 1f, IsModifier: true));
        keys.Add(new KeyCap("Pause", "Pau", 17.25f, 0f, 1f));

        // Row 1: Number row (y = 1.35)
        float y1 = 1.35f;
        string[] r1 = { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };
        for (int i = 0; i < r1.Length; i++) {
            keys.Add(new KeyCap(r1[i], r1[i], i, y1, 1f));
        }
        keys.Add(new KeyCap("Backspace", "Bksp", 13f, y1, 2f));
        keys.Add(new KeyCap("Ins", "Ins", 15.25f, y1, 1f));
        keys.Add(new KeyCap("Home", "Hom", 16.25f, y1, 1f));
        keys.Add(new KeyCap("PgUp", "PgU", 17.25f, y1, 1f));
        keys.Add(new KeyCap("NumLock", "Num", 18.5f, y1, 1f, IsModifier: true));
        keys.Add(new KeyCap("Num/", "/", 19.5f, y1, 1f));
        keys.Add(new KeyCap("Num*", "*", 20.5f, y1, 1f));
        keys.Add(new KeyCap("Num-", "-", 21.5f, y1, 1f));

        // Row 2: QWERTY row (y = 2.35)
        float y2 = 2.35f;
        keys.Add(new KeyCap("Tab", "Tab", 0f, y2, 1.5f));
        string[] r2 = { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]" };
        for (int i = 0; i < r2.Length; i++) {
            keys.Add(new KeyCap(r2[i], r2[i], 1.5f + i, y2, 1f));
        }
        keys.Add(new KeyCap("\\", "\\", 13.5f, y2, 1.5f));
        keys.Add(new KeyCap("Del", "Del", 15.25f, y2, 1f));
        keys.Add(new KeyCap("End", "End", 16.25f, y2, 1f));
        keys.Add(new KeyCap("PgDn", "PgD", 17.25f, y2, 1f));
        keys.Add(new KeyCap("Num7", "7", 18.5f, y2, 1f));
        keys.Add(new KeyCap("Num8", "8", 19.5f, y2, 1f));
        keys.Add(new KeyCap("Num9", "9", 20.5f, y2, 1f));
        keys.Add(new KeyCap("Num+", "+", 21.5f, y2, 1f, 2f));

        // Row 3: Home row (y = 3.35)
        float y3 = 3.35f;
        keys.Add(new KeyCap("CapsLock", "Caps", 0f, y3, 1.75f, IsModifier: true));
        string[] r3 = { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'" };
        for (int i = 0; i < r3.Length; i++) {
            keys.Add(new KeyCap(r3[i], r3[i], 1.75f + i, y3, 1f));
        }
        keys.Add(new KeyCap("Enter", "Enter", 12.75f, y3, 2.25f));
        keys.Add(new KeyCap("Num4", "4", 18.5f, y3, 1f));
        keys.Add(new KeyCap("Num5", "5", 19.5f, y3, 1f));
        keys.Add(new KeyCap("Num6", "6", 20.5f, y3, 1f));

        // Row 4: Shift row (y = 4.35)
        float y4 = 4.35f;
        keys.Add(new KeyCap("LShift", "Shift", 0f, y4, 2.25f, IsModifier: true));
        string[] r4 = { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" };
        for (int i = 0; i < r4.Length; i++) {
            keys.Add(new KeyCap(r4[i], r4[i], 2.25f + i, y4, 1f));
        }
        keys.Add(new KeyCap("RShift", "Shift", 12.25f, y4, 2.75f, IsModifier: true));
        keys.Add(new KeyCap("Up", "^", 16.25f, y4, 1f));
        keys.Add(new KeyCap("Num1", "1", 18.5f, y4, 1f));
        keys.Add(new KeyCap("Num2", "2", 19.5f, y4, 1f));
        keys.Add(new KeyCap("Num3", "3", 20.5f, y4, 1f));
        keys.Add(new KeyCap("NumEnter", "Ent", 21.5f, y4, 1f, 2f));

        // Row 5: Bottom modifier row (y = 5.35)
        float y5 = 5.35f;
        keys.Add(new KeyCap("LCtrl", "Ctrl", 0f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("LWin", "Win", 1.25f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("LAlt", "Alt", 2.5f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("Space", "Space", 3.75f, y5, 6.25f));
        keys.Add(new KeyCap("RAlt", "Alt", 10.0f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("RWin", "Win", 11.25f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("Menu", "Menu", 12.5f, y5, 1.25f));
        keys.Add(new KeyCap("RCtrl", "Ctrl", 13.75f, y5, 1.25f, IsModifier: true));
        keys.Add(new KeyCap("Left", "<", 15.25f, y5, 1f));
        keys.Add(new KeyCap("Down", "v", 16.25f, y5, 1f));
        keys.Add(new KeyCap("Right", ">", 17.25f, y5, 1f));
        keys.Add(new KeyCap("Num0", "0", 18.5f, y5, 2f));
        keys.Add(new KeyCap("Num.", ".", 20.5f, y5, 1f));

        return keys.ToArray();
    }

    /* :: :: ANSI 104-Key Geometry :: END :: */
}
