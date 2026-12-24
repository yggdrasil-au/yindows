#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.BootMenu;

/// <summary>
/// Full-screen graphical Boot Manager screen allowing selection of Installed OS, Live CD,
/// PreOs Recovery Shell, and preview of detected external operating systems.
/// </summary>
public sealed class BootMenuView : IUiScreen {
    /* :: :: Constants :: START :: */

    private const uint BackgroundArgb = 0xFF0A1D36u;
    private const uint CardSurfaceArgb = 0xFF102A4Cu;
    private const uint CardBorderArgb = 0xFF2B5282u;
    private const uint EntrySurfaceArgb = 0xFF15345Cu;
    private const uint EntryHoverArgb = 0xFF1C4476u;
    private const uint EntrySelectedArgb = 0xFF0078D7u;
    private const uint ButtonSurfaceArgb = 0xFF1F426Bu;
    private const uint ButtonHoverArgb = 0xFF2A588Eu;
    private const uint AccentButtonArgb = 0xFF0078D7u;
    private const uint AccentButtonHoverArgb = 0xFF1A8CE6u;
    private const uint DisabledFillArgb = 0xFF1B2C42u;
    private const uint BadgeDefaultArgb = 0xFF2E7D32u;
    private const uint BadgeActiveArgb = 0xFF0288D1u;
    private const uint BadgeExternalArgb = 0xFF7A5A1Cu;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFC5D8ECu;
    private const uint TextMutedArgb = 0xFF8AA4C0u;
    private const uint BannerInfoArgb = 0xFF173B66u;
    private const uint BannerWarnArgb = 0xFF5A3716u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ActionKind {
        None,
        SelectEntry,
        BootSelected,
        SetDefault,
        ResetDefaultAuto,
        ReturnToPreOs,
    }

    private readonly record struct UiAction(UiRect Rect, ActionKind Kind, int Index, bool Enabled = true);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IBootEnvironmentService _bootEnvironment;
    private readonly Action<BootEntry>? _onBootEntrySelected;
    private readonly IKernelLog? _log;
    private readonly List<UiAction> _actions = new();

    private ICompositor? _compositor;
    private IReadOnlyList<BootEntry> _entries = Array.Empty<BootEntry>();
    private int _selectedIndex;
    private int _hoveredActionIndex = -1;
    private string _statusMessage = string.Empty;
    private bool _statusIsWarning;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public BootMenuView(
        IBootEnvironmentService bootEnvironment,
        Action<BootEntry>? onBootEntrySelected = null,
        IKernelLog? log = null
    ) {
        _bootEnvironment = bootEnvironment ?? throw new ArgumentNullException(nameof(bootEnvironment));
        _onBootEntrySelected = onBootEntrySelected;
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: IUiScreen :: START :: */

    public void OnEnter(ICompositor compositor) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _statusMessage = string.Empty;
        _statusIsWarning = false;
        _hoveredActionIndex = -1;

        compositor.SetSolidBackground(BackgroundArgb);
        RefreshEntries(selectDefault: true);
        compositor.InvalidateAll();
        _log?.Info("BootMenuView", $"Entered graphical Boot Manager ({_entries.Count} entry(s)).");
    }

    public void OnExit() {
        _actions.Clear();
        _compositor = null;
        _log?.Info("BootMenuView", "Exited graphical Boot Manager.");
    }

    public UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow) {
        int width = _compositor?.Width ?? 1280;
        int height = _compositor?.Height ?? 720;
        int scale = _compositor?.ScalePercent ?? 100;
        RebuildActions(width, height, scale);

        int newHover = HitTestAction(input.MouseX, input.MouseY);
        if (newHover != _hoveredActionIndex) {
            _hoveredActionIndex = newHover;
            _compositor?.InvalidateAll();
        }

        for (int index = 0; index < input.Keys.Count; index++) {
            UiKeyPress key = input.Keys[index];
            if (key.Key == ConsoleKey.UpArrow && _entries.Count > 0) {
                _selectedIndex = (_selectedIndex - 1 + _entries.Count) % _entries.Count;
                _statusMessage = string.Empty;
                _statusIsWarning = false;
                _compositor?.InvalidateAll();
            } else if (key.Key == ConsoleKey.DownArrow && _entries.Count > 0) {
                _selectedIndex = (_selectedIndex + 1) % _entries.Count;
                _statusMessage = string.Empty;
                _statusIsWarning = false;
                _compositor?.InvalidateAll();
            } else if (key.Key == ConsoleKey.Enter) {
                UiTransitionRequest req = ExecuteBootSelected();
                if (req.Intent != UiTransitionIntent.None) {
                    return req;
                }
            } else if (key.Key == ConsoleKey.Escape) {
                return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "BootMenuView Escape");
            }
        }

        if (input.LeftJustPressed && newHover >= 0 && newHover < _actions.Count) {
            UiAction action = _actions[newHover];
            if (action.Enabled) {
                switch (action.Kind) {
                    case ActionKind.SelectEntry:
                        _selectedIndex = action.Index;
                        _statusMessage = string.Empty;
                        _statusIsWarning = false;
                        _compositor?.InvalidateAll();
                        break;

                    case ActionKind.BootSelected: {
                        UiTransitionRequest req = ExecuteBootSelected();
                        if (req.Intent != UiTransitionIntent.None) {
                            return req;
                        }
                        break;
                    }

                    case ActionKind.SetDefault:
                        ExecuteSetDefaultSelected();
                        break;

                    case ActionKind.ResetDefaultAuto:
                        ExecuteResetDefaultAuto();
                        break;

                    case ActionKind.ReturnToPreOs:
                        return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "BootMenuView Return to PreOs");
                }
            }
        }

        return UiTransitionRequest.None;
    }

    public void Render(ICompositor compositor) {
        int width = compositor.Width;
        int height = compositor.Height;
        int scale = compositor.ScalePercent;
        RebuildActions(width, height, scale);

        UiRect screen = new(0, 0, width, height);
        compositor.FillRect(screen, BackgroundArgb);

        UiRect card = GetCardRect(width, height, scale);
        compositor.FillRect(card, CardSurfaceArgb);
        compositor.DrawRectOutline(card, CardBorderArgb, 1);

        int pad = UiScaling.Scale(24, scale);
        int titleFont = UiScaling.ScaleFont(24, scale);
        int subFont = UiScaling.ScaleFont(13, scale);
        int entryTitleFont = UiScaling.ScaleFont(15, scale);
        int entryDescFont = UiScaling.ScaleFont(12, scale);
        int btnFont = UiScaling.ScaleFont(13, scale);
        int maxTextW = Math.Max(80, card.Width - pad * 2);

        compositor.DrawText(
            ClipText(compositor, "Yggdrasil OS Boot Manager", titleFont, maxTextW),
            card.X + pad,
            card.Y + UiScaling.Scale(20, scale),
            titleFont,
            TextPrimaryArgb);
        compositor.DrawText(
            ClipText(compositor, "Choose an operating system to start (Installed OS is preferred over Live CD by default).", subFont, maxTextW),
            card.X + pad,
            card.Y + UiScaling.Scale(52, scale),
            subFont,
            TextSecondaryArgb);

        BootEntry? activeEntry = _bootEnvironment.ActiveBootEntry;
        for (int index = 0; index < _actions.Count; index++) {
            UiAction action = _actions[index];
            bool hovered = index == _hoveredActionIndex;

            if (action.Kind == ActionKind.SelectEntry && action.Index >= 0 && action.Index < _entries.Count) {
                BootEntry entry = _entries[action.Index];
                bool selected = action.Index == _selectedIndex;
                uint fill = selected ? EntrySelectedArgb : hovered ? EntryHoverArgb : EntrySurfaceArgb;
                uint border = selected ? TextPrimaryArgb : CardBorderArgb;
                compositor.FillRect(action.Rect, fill);
                compositor.DrawRectOutline(action.Rect, border, 1);

                int iconBox = UiScaling.Scale(34, scale);
                UiRect iconRect = new(
                    action.Rect.X + UiScaling.Scale(12, scale),
                    action.Rect.Y + (action.Rect.Height - iconBox) / 2,
                    iconBox,
                    iconBox);
                DrawEntryBadgeIcon(compositor, iconRect, entry.Kind);

                int textX = iconRect.Right + UiScaling.Scale(12, scale);
                int textMaxW = Math.Max(40, action.Rect.Right - textX - UiScaling.Scale(12, scale));

                string badges = string.Empty;
                if (entry.IsDefault) {
                    badges += " [Default]";
                }
                if (activeEntry is not null && string.Equals(activeEntry.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) {
                    badges += " [Active]";
                }
                if (!entry.IsBootable) {
                    badges += " [External]";
                }

                compositor.DrawText(
                    ClipText(compositor, entry.Title + badges, entryTitleFont, textMaxW),
                    textX,
                    action.Rect.Y + UiScaling.Scale(8, scale),
                    entryTitleFont,
                    entry.IsBootable ? TextPrimaryArgb : TextMutedArgb);
                compositor.DrawText(
                    ClipText(compositor, entry.Description, entryDescFont, textMaxW),
                    textX,
                    action.Rect.Y + UiScaling.Scale(30, scale),
                    entryDescFont,
                    TextSecondaryArgb);
            } else if (action.Kind == ActionKind.BootSelected) {
                DrawButton(compositor, action.Rect, "Boot Selected", btnFont, isPrimary: true, hovered, action.Enabled);
            } else if (action.Kind == ActionKind.SetDefault) {
                DrawButton(compositor, action.Rect, "Set Default", btnFont, isPrimary: false, hovered, action.Enabled);
            } else if (action.Kind == ActionKind.ResetDefaultAuto) {
                DrawButton(compositor, action.Rect, "Auto Default", btnFont, isPrimary: false, hovered, action.Enabled);
            } else if (action.Kind == ActionKind.ReturnToPreOs) {
                DrawButton(compositor, action.Rect, "Return to PreOs", btnFont, isPrimary: false, hovered, action.Enabled);
            }
        }

        if (!string.IsNullOrEmpty(_statusMessage)) {
            int statusY = card.Bottom - UiScaling.Scale(98, scale);
            UiRect statusRect = new(card.X + pad, statusY, maxTextW, UiScaling.Scale(28, scale));
            compositor.FillRect(statusRect, _statusIsWarning ? BannerWarnArgb : BannerInfoArgb);
            compositor.DrawRectOutline(statusRect, CardBorderArgb, 1);
            int th = compositor.MeasureTextHeight(subFont);
            compositor.DrawText(
                ClipText(compositor, _statusMessage, subFont, Math.Max(40, statusRect.Width - 16)),
                statusRect.X + 8,
                statusRect.Y + Math.Max(2, (statusRect.Height - th) / 2),
                subFont,
                TextPrimaryArgb);
        }

        int hintY = card.Bottom - UiScaling.Scale(18, scale);
        compositor.DrawText(
            ClipText(compositor, "Keys: Up/Down Select  |  Enter Boot  |  Esc Return to PreOs", entryDescFont, maxTextW),
            card.X + pad,
            hintY,
            entryDescFont,
            TextMutedArgb);
    }

    /* :: :: IUiScreen :: END :: */
    // //
    /* :: :: Actions & Helpers :: START :: */

    private void RefreshEntries(bool selectDefault) {
        _entries = _bootEnvironment.DiscoverBootEntries();
        if (_entries.Count == 0) {
            _selectedIndex = 0;
            return;
        }

        if (selectDefault) {
            _selectedIndex = 0;
            for (int index = 0; index < _entries.Count; index++) {
                if (_entries[index].IsDefault) {
                    _selectedIndex = index;
                    break;
                }
            }
        } else {
            _selectedIndex = Math.Clamp(_selectedIndex, 0, _entries.Count - 1);
        }
    }

    private BootEntry? SelectedEntry =>
        _selectedIndex >= 0 && _selectedIndex < _entries.Count ? _entries[_selectedIndex] : null;

    private UiTransitionRequest ExecuteBootSelected() {
        BootEntry? entry = SelectedEntry;
        if (entry is null) {
            return UiTransitionRequest.None;
        }

        if (!entry.IsBootable) {
            _statusMessage = $"External OS chainloading is not yet supported for '{entry.Title}'.";
            _statusIsWarning = true;
            _compositor?.InvalidateAll();
            return UiTransitionRequest.None;
        }

        if (entry.Kind == BootEntryKind.PreOsShell) {
            _bootEnvironment.TrySelectBootEntry(entry.Id, out _);
            return new UiTransitionRequest(UiTransitionIntent.ReturnToPreOs, "BootMenuView PreOs selected");
        }

        if (!_bootEnvironment.TrySelectBootEntry(entry.Id, out string message)) {
            _statusMessage = message;
            _statusIsWarning = true;
            _compositor?.InvalidateAll();
            return UiTransitionRequest.None;
        }

        _onBootEntrySelected?.Invoke(entry);
        return new UiTransitionRequest(UiTransitionIntent.ShowLock, $"BootMenuView launched {entry.Id}");
    }

    private void ExecuteSetDefaultSelected() {
        BootEntry? entry = SelectedEntry;
        if (entry is null) {
            return;
        }

        bool ok = _bootEnvironment.TrySetDefaultBootEntry(entry.Id, out string message);
        _statusMessage = message;
        _statusIsWarning = !ok;
        RefreshEntries(selectDefault: false);
        _compositor?.InvalidateAll();
    }

    private void ExecuteResetDefaultAuto() {
        bool ok = _bootEnvironment.TrySetDefaultBootEntry("auto", out string message);
        _statusMessage = message;
        _statusIsWarning = !ok;
        RefreshEntries(selectDefault: false);
        _compositor?.InvalidateAll();
    }

    private void RebuildActions(int width, int height, int scale) {
        _actions.Clear();
        UiRect card = GetCardRect(width, height, scale);
        int pad = UiScaling.Scale(24, scale);
        int rowW = Math.Max(120, card.Width - pad * 2);
        int rowH = UiScaling.Scale(54, scale);
        int rowGap = UiScaling.Scale(8, scale);
        int y = card.Y + UiScaling.Scale(86, scale);
        int maxListBottom = card.Bottom - UiScaling.Scale(106, scale);

        for (int index = 0; index < _entries.Count; index++) {
            if (y + rowH > maxListBottom) {
                break;
            }
            _actions.Add(new UiAction(new UiRect(card.X + pad, y, rowW, rowH), ActionKind.SelectEntry, index));
            y += rowH + rowGap;
        }

        int btnY = card.Bottom - UiScaling.Scale(60, scale);
        int btnH = UiScaling.Scale(34, scale);
        int btnGap = UiScaling.Scale(8, scale);
        int btnW = Math.Clamp((rowW - btnGap * 3) / 4, UiScaling.Scale(92, scale), UiScaling.Scale(164, scale));
        int x = card.X + pad;

        BootEntry? selected = SelectedEntry;
        _actions.Add(new UiAction(new UiRect(x, btnY, btnW, btnH), ActionKind.BootSelected, 0, Enabled: selected is not null && selected.IsBootable));
        x += btnW + btnGap;
        _actions.Add(new UiAction(new UiRect(x, btnY, btnW, btnH), ActionKind.SetDefault, 1, Enabled: selected is not null && selected.IsBootable));
        x += btnW + btnGap;
        _actions.Add(new UiAction(new UiRect(x, btnY, btnW, btnH), ActionKind.ResetDefaultAuto, 2));
        x += btnW + btnGap;
        _actions.Add(new UiAction(new UiRect(Math.Min(x, card.Right - pad - btnW), btnY, btnW, btnH), ActionKind.ReturnToPreOs, 3));
    }

    private int HitTestAction(int mouseX, int mouseY) {
        for (int index = _actions.Count - 1; index >= 0; index--) {
            if (_actions[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private static UiRect GetCardRect(int width, int height, int scale) {
        int cardW = Math.Min(Math.Max(520, width - UiScaling.Scale(48, scale)), UiScaling.Scale(780, scale));
        int cardH = Math.Min(Math.Max(360, height - UiScaling.Scale(48, scale)), UiScaling.Scale(520, scale));
        int x = Math.Max(0, (width - cardW) / 2);
        int y = Math.Max(0, (height - cardH) / 2);
        return new UiRect(x, y, Math.Min(cardW, width), Math.Min(cardH, height));
    }

    private static void DrawEntryBadgeIcon(ICompositor compositor, UiRect rect, BootEntryKind kind) {
        uint badgeFill = kind switch {
            BootEntryKind.YggdrasilInstalled => BadgeDefaultArgb,
            BootEntryKind.YggdrasilLive => BadgeActiveArgb,
            BootEntryKind.PreOsShell => 0xFF455A64u,
            _ => BadgeExternalArgb
        };
        compositor.FillRect(rect, badgeFill);
        compositor.DrawRectOutline(rect, TextSecondaryArgb, 1);

        string glyph = kind switch {
            BootEntryKind.YggdrasilInstalled => "OS",
            BootEntryKind.YggdrasilLive => "CD",
            BootEntryKind.PreOsShell => ">_",
            BootEntryKind.ForeignWindows => "W",
            BootEntryKind.ForeignLinux => "L",
            _ => "?"
        };
        int fontSize = Math.Clamp(rect.Height / 2, 10, 18);
        int tw = compositor.MeasureTextWidth(glyph, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            glyph,
            rect.X + Math.Max(1, (rect.Width - tw) / 2),
            rect.Y + Math.Max(1, (rect.Height - th) / 2),
            fontSize,
            TextPrimaryArgb);
    }

    private static void DrawButton(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        bool isPrimary,
        bool isHovered,
        bool enabled
    ) {
        uint fill = !enabled
            ? DisabledFillArgb
            : isPrimary
                ? (isHovered ? AccentButtonHoverArgb : AccentButtonArgb)
                : (isHovered ? ButtonHoverArgb : ButtonSurfaceArgb);
        uint textColor = enabled ? TextPrimaryArgb : TextMutedArgb;

        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, CardBorderArgb, 1);
        int tw = compositor.MeasureTextWidth(label, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            ClipText(compositor, label, fontSize, Math.Max(16, rect.Width - 8)),
            rect.X + Math.Max(4, (rect.Width - tw) / 2),
            rect.Y + Math.Max(2, (rect.Height - th) / 2),
            fontSize,
            textColor);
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

    /* :: :: Actions & Helpers :: END :: */
}
