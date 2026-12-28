#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

/// <summary>
/// Shared topmost right-click context menu overlay.
/// Pure C# (no Cosmos imports) so it can be linked directly into host unit tests.
/// </summary>
public sealed class ContextMenuOverlay : IContextMenuService {
    /* :: :: Constants :: START :: */

    private const uint BackgroundArgb = 0xFF252529u;
    private const uint BorderArgb = 0xFF4F4F58u;
    private const uint HoverFillArgb = 0xFF005A9Eu;
    private const uint SeparatorArgb = 0xFF3E3E46u;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextDisabledArgb = 0xFF7A7A84u;
    private const uint ShortcutHintArgb = 0xFFB0B0BAu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly List<ContextMenuItem> _items = new();
    private readonly List<UiRect> _itemRects = new();

    private bool _isOpen;
    private int _anchorX;
    private int _anchorY;
    private int _hoveredIndex = -1;
    private int _lastMouseX = -1;
    private int _lastMouseY = -1;
    private UiRect _bounds;
    private int _lastScalePercent = 100;
    private int _lastScreenWidth = 1920;
    private int _lastScreenHeight = 1080;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public bool IsOpen => _isOpen;
    public UiRect Bounds => _bounds;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IContextMenuService :: START :: */

    public void Show(int anchorX, int anchorY, IReadOnlyList<ContextMenuItem> items) {
        _items.Clear();
        _itemRects.Clear();
        _hoveredIndex = -1;
        _lastMouseX = anchorX;
        _lastMouseY = anchorY;

        if (items is null || items.Count == 0) {
            _isOpen = false;
            _bounds = new UiRect(0, 0, 0, 0);
            return;
        }

        for (int i = 0; i < items.Count; i++) {
            _items.Add(items[i]);
        }

        _anchorX = anchorX;
        _anchorY = anchorY;
        _isOpen = true;
        RebuildGeometry(_lastScreenWidth, _lastScreenHeight, _lastScalePercent, compositor: null);
    }

    public void Close() {
        _isOpen = false;
        _hoveredIndex = -1;
        _items.Clear();
        _itemRects.Clear();
        _bounds = new UiRect(0, 0, 0, 0);
    }

    public bool Update(UiInputSnapshot input, int screenWidth, int screenHeight, int scalePercent) {
        if (!_isOpen) {
            return false;
        }

        if (screenWidth != _lastScreenWidth || screenHeight != _lastScreenHeight || scalePercent != _lastScalePercent) {
            RebuildGeometry(screenWidth, screenHeight, scalePercent, compositor: null);
        }

        bool mouseMoved = input.MouseX != _lastMouseX || input.MouseY != _lastMouseY;
        _lastMouseX = input.MouseX;
        _lastMouseY = input.MouseY;

        int hitIndex = HitTestItem(input.MouseX, input.MouseY);
        if (mouseMoved) {
            if (hitIndex >= 0 && hitIndex != _hoveredIndex) {
                _hoveredIndex = hitIndex;
            } else if (hitIndex < 0 && !_bounds.Contains(input.MouseX, input.MouseY)) {
                _hoveredIndex = -1;
            }
        }

        for (int i = 0; i < input.Keys.Count; i++) {
            UiKeyPress key = input.Keys[i];
            if (key.Key == ConsoleKey.Escape) {
                Close();
                return true;
            }
            if (key.Key == ConsoleKey.DownArrow) {
                MoveHover(step: 1);
                return true;
            }
            if (key.Key == ConsoleKey.UpArrow) {
                MoveHover(step: -1);
                return true;
            }
            if (key.Key == ConsoleKey.Enter) {
                InvokeItem(_hoveredIndex);
                return true;
            }
        }

        if (input.LeftJustPressed) {
            if (hitIndex >= 0) {
                InvokeItem(hitIndex);
            } else {
                Close();
            }
            return true;
        }

        if (input.RightJustPressed && !_bounds.Contains(input.MouseX, input.MouseY)) {
            Close();
            return false;
        }

        return _bounds.Contains(input.MouseX, input.MouseY);
    }

    public void Render(ICompositor compositor) {
        if (!_isOpen || _items.Count == 0) {
            return;
        }

        RebuildGeometry(compositor.Width, compositor.Height, compositor.ScalePercent, compositor);

        compositor.FillRect(_bounds, BackgroundArgb);
        compositor.DrawRectOutline(_bounds, BorderArgb, 1);

        int font = UiScaling.ScaleFont(13, compositor.ScalePercent);
        int hintFont = UiScaling.ScaleFont(11, compositor.ScalePercent);
        int padX = UiScaling.Scale(12, compositor.ScalePercent);
        int textH = compositor.MeasureTextHeight(font);
        int hintH = compositor.MeasureTextHeight(hintFont);

        for (int i = 0; i < _items.Count && i < _itemRects.Count; i++) {
            ContextMenuItem item = _items[i];
            UiRect rect = _itemRects[i];

            if (item.IsSeparator) {
                int sy = rect.Y + rect.Height / 2;
                compositor.FillRect(new UiRect(rect.X + padX / 2, sy, Math.Max(1, rect.Width - padX), 1), SeparatorArgb);
                continue;
            }

            bool isHovered = i == _hoveredIndex && item.Enabled;
            if (isHovered) {
                compositor.FillRect(rect, HoverFillArgb);
            }

            uint labelColor = item.Enabled ? TextPrimaryArgb : TextDisabledArgb;
            int ty = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
            compositor.DrawText(item.Label, rect.X + padX, ty, font, labelColor);

            if (!string.IsNullOrEmpty(item.ShortcutHint)) {
                int hw = compositor.MeasureTextWidth(item.ShortcutHint, hintFont);
                int hy = rect.Y + Math.Max(0, (rect.Height - hintH) / 2);
                compositor.DrawText(item.ShortcutHint, rect.Right - padX - hw, hy, hintFont, item.Enabled ? ShortcutHintArgb : TextDisabledArgb);
            }
        }
    }

    /* :: :: IContextMenuService :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private void MoveHover(int step) {
        if (_items.Count == 0) {
            return;
        }
        int start = _hoveredIndex < 0 ? (step > 0 ? -1 : _items.Count) : _hoveredIndex;
        for (int attempt = 0; attempt < _items.Count; attempt++) {
            int next = ((start + step * (attempt + 1)) % _items.Count + _items.Count) % _items.Count;
            if (!_items[next].IsSeparator && _items[next].Enabled) {
                _hoveredIndex = next;
                return;
            }
        }
    }

    private void InvokeItem(int index) {
        if (index < 0 || index >= _items.Count) {
            Close();
            return;
        }
        ContextMenuItem item = _items[index];
        if (item.IsSeparator || !item.Enabled) {
            return;
        }
        Action? callback = item.OnClick;
        Close();
        callback?.Invoke();
    }

    private int HitTestItem(int x, int y) {
        for (int i = 0; i < _itemRects.Count && i < _items.Count; i++) {
            if (!_items[i].IsSeparator && _itemRects[i].Contains(x, y)) {
                return i;
            }
        }
        return -1;
    }

    private void RebuildGeometry(int screenWidth, int screenHeight, int scalePercent, ICompositor? compositor) {
        _lastScreenWidth = Math.Max(320, screenWidth);
        _lastScreenHeight = Math.Max(240, screenHeight);
        _lastScalePercent = Math.Clamp(scalePercent, UiScaling.MinScalePercent, UiScaling.MaxScalePercent);

        int padY = UiScaling.Scale(4, _lastScalePercent);
        int padX = UiScaling.Scale(12, _lastScalePercent);
        int rowH = UiScaling.Scale(28, _lastScalePercent);
        int sepH = UiScaling.Scale(9, _lastScalePercent);
        int hintGap = UiScaling.Scale(20, _lastScalePercent);
        int font = UiScaling.ScaleFont(13, _lastScalePercent);
        int hintFont = UiScaling.ScaleFont(11, _lastScalePercent);
        int minWidth = UiScaling.Scale(180, _lastScalePercent);
        int maxWidth = Math.Max(minWidth, Math.Min(UiScaling.Scale(340, _lastScalePercent), _lastScreenWidth - 16));

        int width = minWidth;
        int totalH = padY * 2;
        for (int i = 0; i < _items.Count; i++) {
            ContextMenuItem item = _items[i];
            if (item.IsSeparator) {
                totalH += sepH;
                continue;
            }
            totalH += rowH;
            int labelW = compositor is not null
                ? compositor.MeasureTextWidth(item.Label, font)
                : item.Label.Length * UiScaling.Scale(7, _lastScalePercent);
            int hintW = string.IsNullOrEmpty(item.ShortcutHint)
                ? 0
                : (compositor is not null
                    ? compositor.MeasureTextWidth(item.ShortcutHint, hintFont)
                    : item.ShortcutHint.Length * UiScaling.Scale(6, _lastScalePercent)) + hintGap;
            width = Math.Max(width, Math.Min(maxWidth, padX * 2 + labelW + hintW));
        }

        int x = _anchorX;
        int y = _anchorY;
        if (x + width > _lastScreenWidth - 4) {
            x = Math.Max(4, _lastScreenWidth - width - 4);
        }
        if (y + totalH > _lastScreenHeight - 4) {
            y = Math.Max(4, _lastScreenHeight - totalH - 4);
        }
        x = Math.Max(4, x);
        y = Math.Max(4, y);

        _bounds = new UiRect(x, y, width, totalH);
        _itemRects.Clear();
        int curY = y + padY;
        for (int i = 0; i < _items.Count; i++) {
            int h = _items[i].IsSeparator ? sepH : rowH;
            _itemRects.Add(new UiRect(x + 1, curY, Math.Max(1, width - 2), h));
            curY += h;
        }
    }

    /* :: :: Helpers :: END :: */
}
