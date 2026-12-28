#nullable enable
using System;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

/// <summary>
/// Bounded multi-region dirty-rectangle tracker for software compositors.
/// Keeps disjoint updates separate to avoid full-screen blits while collapsing
/// to full-screen when region count or covered area exceeds ergonomic limits.
/// </summary>
public sealed class DirtyRegionTracker {
    /* :: :: Constants :: START :: */

    public const int MaxRegions = 8;
    public const int MergeMarginPx = 16;
    private const int FullScreenAreaPercent = 65;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly UiRect[] _regions = new UiRect[MaxRegions];
    private int _width = 1920;
    private int _height = 1080;
    private int _count;
    private bool _isFullScreen;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public int Count => _count;
    public bool HasDirty => _count > 0;
    public bool IsFullScreen => _isFullScreen;

    public UiRect this[int index] => _regions[index];

    public UiRect BoundingBox {
        get {
            if (_count == 0) {
                return new UiRect(0, 0, 0, 0);
            }

            int x0 = _regions[0].X;
            int y0 = _regions[0].Y;
            int x1 = _regions[0].Right;
            int y1 = _regions[0].Bottom;
            for (int i = 1; i < _count; i++) {
                UiRect r = _regions[i];
                if (r.X < x0) {
                    x0 = r.X;
                }
                if (r.Y < y0) {
                    y0 = r.Y;
                }
                if (r.Right > x1) {
                    x1 = r.Right;
                }
                if (r.Bottom > y1) {
                    y1 = r.Bottom;
                }
            }
            return new UiRect(x0, y0, x1 - x0, y1 - y0);
        }
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Operations :: START :: */

    public void Configure(int width, int height) {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        Clear();
    }

    public void Clear() {
        _count = 0;
        _isFullScreen = false;
    }

    public void InvalidateAll() {
        _regions[0] = new UiRect(0, 0, _width, _height);
        _count = 1;
        _isFullScreen = true;
    }

    public void Invalidate(UiRect rect) {
        if (_isFullScreen) {
            return;
        }

        int x0 = Math.Clamp(rect.X, 0, _width);
        int y0 = Math.Clamp(rect.Y, 0, _height);
        int x1 = Math.Clamp(rect.Right, 0, _width);
        int y1 = Math.Clamp(rect.Bottom, 0, _height);
        if (x1 <= x0 || y1 <= y0) {
            return;
        }

        UiRect clamped = new(x0, y0, x1 - x0, y1 - y0);

        for (int i = 0; i < _count; i++) {
            if (Contains(_regions[i], clamped)) {
                return;
            }
        }

        bool mergedAny = true;
        while (mergedAny) {
            mergedAny = false;
            for (int i = 0; i < _count; i++) {
                if (OverlapsOrNear(_regions[i], clamped, MergeMarginPx)) {
                    clamped = Union(_regions[i], clamped);
                    RemoveAt(i);
                    mergedAny = true;
                    break;
                }
            }
        }

        if (_count >= MaxRegions) {
            InvalidateAll();
            return;
        }

        _regions[_count] = clamped;
        _count++;

        long totalPixels = (long)_width * _height;
        long dirtyArea = 0;
        for (int i = 0; i < _count; i++) {
            dirtyArea += (long)_regions[i].Width * _regions[i].Height;
        }

        if (dirtyArea * 100L >= totalPixels * FullScreenAreaPercent) {
            InvalidateAll();
        }
    }

    public bool ContainsRect(UiRect rect) {
        if (_count == 0 || rect.Width <= 0 || rect.Height <= 0) {
            return false;
        }
        if (_isFullScreen) {
            return rect.X >= 0 && rect.Y >= 0 && rect.Right <= _width && rect.Bottom <= _height;
        }

        for (int i = 0; i < _count; i++) {
            if (Contains(_regions[i], rect)) {
                return true;
            }
        }
        return false;
    }

    /* :: :: Operations :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private void RemoveAt(int index) {
        int last = _count - 1;
        if (index < last) {
            _regions[index] = _regions[last];
        }
        _count = last;
    }

    private static bool Contains(UiRect outer, UiRect inner) {
        return inner.X >= outer.X
            && inner.Y >= outer.Y
            && inner.Right <= outer.Right
            && inner.Bottom <= outer.Bottom;
    }

    private static bool OverlapsOrNear(UiRect a, UiRect b, int margin) {
        return a.X - margin <= b.Right
            && a.Right + margin >= b.X
            && a.Y - margin <= b.Bottom
            && a.Bottom + margin >= b.Y;
    }

    private static UiRect Union(UiRect a, UiRect b) {
        int x0 = Math.Min(a.X, b.X);
        int y0 = Math.Min(a.Y, b.Y);
        int x1 = Math.Max(a.Right, b.Right);
        int y1 = Math.Max(a.Bottom, b.Bottom);
        return new UiRect(x0, y0, x1 - x0, y1 - y0);
    }

    /* :: :: Helpers :: END :: */
}
