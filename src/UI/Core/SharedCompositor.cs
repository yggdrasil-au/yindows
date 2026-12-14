#nullable enable
using System;
using System.Drawing;
using System.IO;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Graphics.Fonts;
using Cosmos.Kernel.System.Timers;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

public sealed class SharedCompositor : ICompositor {
    /* :: :: Constants :: START :: */

    private const int DefaultWidth = 1920;
    private const int DefaultHeight = 1080;
    private const int MaxPngBytes = 16 * 1024 * 1024;
    private const int MaxPngDimension = 3840;
    private const int MaxPngHeight = 2160;
    private const int BaseCursorSize = 24;
    private const int MaxCursorSize = 64;
    private const int DirtyScratchMaxPixels = 512 * 512;
    private const uint IdleWaitMs = 16;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IKernelLog? _log;
    private readonly Func<Canvas>? _hardwareCanvasProvider;
    private readonly int[] _cursorScratch = new int[MaxCursorSize * MaxCursorSize];
    private readonly int[] _dirtyScratch = new int[DirtyScratchMaxPixels];

    private Canvas? _hardwareCanvas;
    private Canvas? _offscreenCanvas;
    private int[]? _backBuffer;
    private int[]? _wallpaperBuffer;
    private int[]? _lastWallpaperSource;
    private uint _lastWallpaperTintArgb;
    private TrueTypeFont? _ttfFont;
    private byte[]? _loadedFontBytes;

    private int[] _rawCursorPixels = FallbackAssets.CursorPixels;
    private int _rawCursorWidth = FallbackAssets.CursorWidth;
    private int _rawCursorHeight = FallbackAssets.CursorHeight;
    private int[] _cursorPixels = FallbackAssets.CursorPixels;
    private int _cursorWidth = FallbackAssets.CursorWidth;
    private int _cursorHeight = FallbackAssets.CursorHeight;

    private bool _isBound;
    private bool _hasWallpaper;
    private int _solidBackgroundArgb = unchecked((int)FallbackAssets.DesktopBackgroundArgb);

    private bool _hasDirtyRect;
    private int _dirtyX0;
    private int _dirtyY0;
    private int _dirtyX1;
    private int _dirtyY1;

    private bool _hasDrawnCursor;
    private int _lastCursorX;
    private int _lastCursorY;
    private UiRect? _clipRect;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public SharedCompositor(IKernelLog? log = null, Func<Canvas>? hardwareCanvasProvider = null) {
        _log = log;
        _hardwareCanvasProvider = hardwareCanvasProvider;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public int Width { get; private set; } = DefaultWidth;
    public int Height { get; private set; } = DefaultHeight;
    public bool IsDirty => _hasDirtyRect;
    public bool HasTrueTypeFont => _ttfFont is not null;
    public int ScalePercent => UiScaling.ComputeScalePercent(Width, Height);

    public UiRect DirtyBounds => _hasDirtyRect
        ? new UiRect(_dirtyX0, _dirtyY0, _dirtyX1 - _dirtyX0, _dirtyY1 - _dirtyY0)
        : new UiRect(0, 0, 0, 0);

    public int Scale(int logicalPx) => UiScaling.Scale(logicalPx, ScalePercent);

    public int ScaleFont(int logicalPx) => UiScaling.ScaleFont(logicalPx, ScalePercent);

    public void SetClipRect(UiRect? clipRect) {
        if (!clipRect.HasValue) {
            _clipRect = null;
            return;
        }

        UiRect requested = clipRect.Value;
        int x0 = Math.Clamp(requested.X, 0, Width);
        int y0 = Math.Clamp(requested.Y, 0, Height);
        int x1 = Math.Clamp(requested.Right, 0, Width);
        int y1 = Math.Clamp(requested.Bottom, 0, Height);
        _clipRect = new UiRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Display Binding :: START :: */

    public void BindDisplay() {
        Canvas activeCanvas = _hardwareCanvasProvider is not null
            ? _hardwareCanvasProvider()
            : Canvas.GetFullScreen();

        int activeWidth = Math.Max(1, activeCanvas.Width);
        int activeHeight = Math.Max(1, activeCanvas.Height);

        if (_hardwareCanvas is null
            || !ReferenceEquals(_hardwareCanvas, activeCanvas)
            || Width != activeWidth
            || Height != activeHeight) {
            _hardwareCanvas = activeCanvas;
            Width = activeWidth;
            Height = activeHeight;
            _offscreenCanvas = new Canvas(Width, Height, ColorDepth.ColorDepth32);
            int[]? buffer = _offscreenCanvas.GetBuffer();
            if (buffer is null) {
                throw new InvalidOperationException("Offscreen canvas returned a null pixel buffer.");
            }
            _backBuffer = buffer;
            _wallpaperBuffer = null;
            _lastWallpaperSource = null;
            _lastWallpaperTintArgb = 0;
            _hasWallpaper = false;
            RebuildScaledCursor();
            _log?.Info("Compositor", $"Bound shared backbuffer {Width}x{Height} ({buffer.Length * 4 / 1024} KiB).");
        }

        _isBound = true;
        _hasDrawnCursor = false;
        _clipRect = null;
        InvalidateAll();
    }

    public void UnbindDisplay() {
        _isBound = false;
        _hasDrawnCursor = false;
        _clipRect = null;
        ClearDirty();
    }

    /* :: :: Display Binding :: END :: */
    // //
    /* :: :: Asset Setup :: START :: */

    public void SetFontBytes(byte[]? ttfBytes) {
        if (ReferenceEquals(ttfBytes, _loadedFontBytes)) {
            return;
        }

        _loadedFontBytes = ttfBytes;
        if (ttfBytes is null || ttfBytes.Length == 0) {
            _ttfFont = null;
            return;
        }

        try {
            _ttfFont = new TrueTypeFont(ttfBytes, 16);
            _log?.Info("Compositor", $"Loaded TrueTypeFont ({ttfBytes.Length} bytes).");
        } catch (ArgumentException ex) {
            _ttfFont = null;
            _log?.Warning("Compositor", $"Failed to load TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        } catch (InvalidOperationException ex) {
            _ttfFont = null;
            _log?.Warning("Compositor", $"Failed to load TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        } catch (FormatException ex) {
            _ttfFont = null;
            _log?.Warning("Compositor", $"Invalid TrueTypeFont data, using PCScreenFont fallback: {ex.Message}");
        } catch (IOException ex) {
            _ttfFont = null;
            _log?.Warning("Compositor", $"I/O error loading TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        }
    }

    public void SetCursorImage(int[] argbPixels, int width, int height) {
        if (argbPixels is null || width <= 0 || height <= 0 || argbPixels.Length < width * height) {
            _rawCursorPixels = FallbackAssets.CursorPixels;
            _rawCursorWidth = FallbackAssets.CursorWidth;
            _rawCursorHeight = FallbackAssets.CursorHeight;
        } else {
            _rawCursorPixels = argbPixels;
            _rawCursorWidth = width;
            _rawCursorHeight = height;
        }

        RebuildScaledCursor();
    }

    public void SetSolidBackground(uint argb) {
        _hasWallpaper = false;
        _lastWallpaperSource = null;
        _lastWallpaperTintArgb = 0;
        _solidBackgroundArgb = unchecked((int)(argb | 0xFF000000u));
        InvalidateAll();
    }

    public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) {
        if (argbPixels is null || width <= 0 || height <= 0 || argbPixels.Length < width * height) {
            _log?.Warning("Compositor", "SetWallpaper called with invalid image buffer; keeping solid background.");
            return;
        }

        int pixelCount = Width * Height;
        if (_hasWallpaper &&
            _wallpaperBuffer is not null &&
            _wallpaperBuffer.Length == pixelCount &&
            ReferenceEquals(_lastWallpaperSource, argbPixels) &&
            _lastWallpaperTintArgb == tintOverlayArgb) {
            InvalidateAll();
            return;
        }

        if (_wallpaperBuffer is null || _wallpaperBuffer.Length != pixelCount) {
            _wallpaperBuffer = new int[pixelCount];
        }

        if (width == Width && height == Height) {
            Array.Copy(argbPixels, _wallpaperBuffer, pixelCount);
        } else {
            ScaleToBuffer(argbPixels, width, height, _wallpaperBuffer, Width, Height);
        }

        if ((tintOverlayArgb >> 24) != 0) {
            ApplyTintToBuffer(_wallpaperBuffer, pixelCount, tintOverlayArgb);
        }

        _lastWallpaperSource = argbPixels;
        _lastWallpaperTintArgb = tintOverlayArgb;
        _hasWallpaper = true;
        InvalidateAll();
    }

    public static bool TryDecodeAssetImage(
        AssetLoadResult asset,
        out int[] argbPixels,
        out int width,
        out int height,
        IKernelLog? log = null
    ) {
        argbPixels = Array.Empty<int>();
        width = 0;
        height = 0;

        if (!asset.LoadedFromDisk) {
            return false;
        }

        if (asset.ArgbPixels is not null &&
            asset.Width > 0 &&
            asset.Height > 0 &&
            asset.Width <= MaxPngDimension &&
            asset.Height <= MaxPngHeight &&
            asset.ArgbPixels.Length >= asset.Width * asset.Height) {
            argbPixels = asset.ArgbPixels;
            width = asset.Width;
            height = asset.Height;
            return true;
        }

        byte[]? rawBytes = asset.RawBytes;
        if (rawBytes is null || rawBytes.Length == 0 || rawBytes.Length > MaxPngBytes) {
            if (rawBytes is not null && rawBytes.Length > MaxPngBytes) {
                log?.Warning("Compositor", $"Rejected oversized PNG '{asset.SourcePath}' ({rawBytes.Length} bytes).");
            }
            return false;
        }

        if (!TryReadPngDimensions(rawBytes, out int headerW, out int headerH)) {
            log?.Warning("Compositor", $"Asset '{asset.SourcePath}' is not a valid PNG header.");
            return false;
        }

        if (headerW <= 0 || headerH <= 0 || headerW > MaxPngDimension || headerH > MaxPngHeight) {
            log?.Warning(
                "Compositor",
                $"Rejected PNG '{asset.SourcePath}' with dimensions {headerW}x{headerH} (limit {MaxPngDimension}x{MaxPngHeight})."
            );
            return false;
        }

        try {
            Png png = new(rawBytes);
            int[]? data = png.RawData;
            if (data is null || png.Width <= 0 || png.Height <= 0 || data.Length < png.Width * png.Height) {
                log?.Warning("Compositor", $"Decoded PNG '{asset.SourcePath}' had empty pixel data.");
                return false;
            }

            argbPixels = data;
            width = png.Width;
            height = png.Height;
            return true;
        } catch (ArgumentException ex) {
            log?.Warning("Compositor", $"Failed decoding PNG '{asset.SourcePath}': {ex.Message}");
            return false;
        } catch (InvalidOperationException ex) {
            log?.Warning("Compositor", $"Failed decoding PNG '{asset.SourcePath}': {ex.Message}");
            return false;
        } catch (FormatException ex) {
            log?.Warning("Compositor", $"Malformed PNG '{asset.SourcePath}': {ex.Message}");
            return false;
        } catch (IOException ex) {
            log?.Warning("Compositor", $"I/O error decoding PNG '{asset.SourcePath}': {ex.Message}");
            return false;
        } catch (NotSupportedException ex) {
            log?.Warning("Compositor", $"Unsupported PNG '{asset.SourcePath}': {ex.Message}");
            return false;
        }
    }

    /* :: :: Asset Setup :: END :: */
    // //
    /* :: :: Invalidation :: START :: */

    public void Invalidate(UiRect rect) {
        int x0 = Math.Clamp(rect.X, 0, Width);
        int y0 = Math.Clamp(rect.Y, 0, Height);
        int x1 = Math.Clamp(rect.Right, 0, Width);
        int y1 = Math.Clamp(rect.Bottom, 0, Height);

        if (x1 <= x0 || y1 <= y0) {
            return;
        }

        if (!_hasDirtyRect) {
            _hasDirtyRect = true;
            _dirtyX0 = x0;
            _dirtyY0 = y0;
            _dirtyX1 = x1;
            _dirtyY1 = y1;
        } else {
            if (x0 < _dirtyX0) {
                _dirtyX0 = x0;
            }
            if (y0 < _dirtyY0) {
                _dirtyY0 = y0;
            }
            if (x1 > _dirtyX1) {
                _dirtyX1 = x1;
            }
            if (y1 > _dirtyY1) {
                _dirtyY1 = y1;
            }
        }
    }

    public void InvalidateAll() {
        _hasDirtyRect = true;
        _dirtyX0 = 0;
        _dirtyY0 = 0;
        _dirtyX1 = Width;
        _dirtyY1 = Height;
    }

    private void ClearDirty() {
        _hasDirtyRect = false;
        _dirtyX0 = 0;
        _dirtyY0 = 0;
        _dirtyX1 = 0;
        _dirtyY1 = 0;
    }

    /* :: :: Invalidation :: END :: */
    // //
    /* :: :: Drawing Primitives :: START :: */

    public void DrawBackground(UiRect rect) {
        if (_backBuffer is null) {
            return;
        }

        if (!ClampRect(rect, out int x0, out int y0, out int x1, out int y1)) {
            return;
        }

        int copyWidth = x1 - x0;
        if (_hasWallpaper && _wallpaperBuffer is not null) {
            for (int y = y0; y < y1; y++) {
                int offset = y * Width + x0;
                Array.Copy(_wallpaperBuffer, offset, _backBuffer, offset, copyWidth);
            }
        } else {
            int color = _solidBackgroundArgb;
            for (int y = y0; y < y1; y++) {
                Array.Fill(_backBuffer, color, y * Width + x0, copyWidth);
            }
        }
    }

    public void FillRect(UiRect rect, uint argb) {
        if (_backBuffer is null) {
            return;
        }

        int alpha = (int)(argb >> 24);
        if (alpha == 0) {
            return;
        }

        if (!ClampRect(rect, out int x0, out int y0, out int x1, out int y1)) {
            return;
        }

        int fillWidth = x1 - x0;
        if (alpha == 255) {
            int packed = unchecked((int)argb);
            for (int y = y0; y < y1; y++) {
                Array.Fill(_backBuffer, packed, y * Width + x0, fillWidth);
            }
            return;
        }

        int srcR = (int)((argb >> 16) & 0xFFu);
        int srcG = (int)((argb >> 8) & 0xFFu);
        int srcB = (int)(argb & 0xFFu);
        int invAlpha = 255 - alpha;

        for (int y = y0; y < y1; y++) {
            int rowStart = y * Width;
            for (int x = x0; x < x1; x++) {
                int idx = rowStart + x;
                _backBuffer[idx] = BlendRgbFast(_backBuffer[idx], srcR, srcG, srcB, alpha, invAlpha);
            }
        }
    }

    public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) {
        if (thickness <= 0 || rect.Width <= 0 || rect.Height <= 0) {
            return;
        }

        int t = Math.Min(thickness, Math.Min(rect.Width, rect.Height));
        FillRect(new UiRect(rect.X, rect.Y, rect.Width, t), argb);

        int remainingHeight = rect.Height - t;
        if (remainingHeight <= 0) {
            return;
        }

        int bottomThickness = Math.Min(t, remainingHeight);
        FillRect(new UiRect(rect.X, rect.Bottom - bottomThickness, rect.Width, bottomThickness), argb);

        int middleHeight = rect.Height - t - bottomThickness;
        if (middleHeight > 0) {
            FillRect(new UiRect(rect.X, rect.Y + t, t, middleHeight), argb);
            if (rect.Width > t) {
                int rightThickness = Math.Min(t, rect.Width - t);
                FillRect(new UiRect(rect.Right - rightThickness, rect.Y + t, rightThickness, middleHeight), argb);
            }
        }
    }

    public void FillCircle(int centerX, int centerY, int radius, uint argb) {
        if (_backBuffer is null || radius <= 0) {
            return;
        }

        int alpha = (int)(argb >> 24);
        if (alpha == 0) {
            return;
        }

        int minX = 0;
        int minY = 0;
        int maxX = Width;
        int maxY = Height;
        if (_clipRect.HasValue) {
            UiRect clip = _clipRect.Value;
            minX = Math.Max(minX, clip.X);
            minY = Math.Max(minY, clip.Y);
            maxX = Math.Min(maxX, clip.Right);
            maxY = Math.Min(maxY, clip.Bottom);
        }

        int y0 = Math.Max(minY, centerY - radius);
        int y1 = Math.Min(maxY - 1, centerY + radius);
        int x0 = Math.Max(minX, centerX - radius);
        int x1 = Math.Min(maxX - 1, centerX + radius);
        if (x1 < x0 || y1 < y0) {
            return;
        }
        int radiusSquared = radius * radius;

        int packed = unchecked((int)argb);
        int srcR = (int)((argb >> 16) & 0xFFu);
        int srcG = (int)((argb >> 8) & 0xFFu);
        int srcB = (int)(argb & 0xFFu);
        int invAlpha = 255 - alpha;

        for (int y = y0; y <= y1; y++) {
            int dy = y - centerY;
            int dySquared = dy * dy;
            int rowStart = y * Width;

            for (int x = x0; x <= x1; x++) {
                int dx = x - centerX;
                if (dx * dx + dySquared > radiusSquared) {
                    continue;
                }

                int idx = rowStart + x;
                if (alpha == 255) {
                    _backBuffer[idx] = packed;
                } else {
                    _backBuffer[idx] = BlendRgbFast(_backBuffer[idx], srcR, srcG, srcB, alpha, invAlpha);
                }
            }
        }
    }

    public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) {
        if (_backBuffer is null || argbPixels is null || width <= 0 || height <= 0) {
            return;
        }

        if (argbPixels.Length < width * height) {
            return;
        }

        if (!ClampRect(new UiRect(x, y, width, height), out int dstX0, out int dstY0, out int dstX1, out int dstY1)) {
            return;
        }

        for (int dy = dstY0; dy < dstY1; dy++) {
            int srcRow = (dy - y) * width;
            int dstRow = dy * Width;

            for (int dx = dstX0; dx < dstX1; dx++) {
                int pixel = argbPixels[srcRow + (dx - x)];
                int alpha = pixel >>> 24;
                if (alpha == 0) {
                    continue;
                }

                int dstIdx = dstRow + dx;
                if (alpha == 255) {
                    _backBuffer[dstIdx] = pixel;
                } else {
                    int srcR = (pixel >> 16) & 0xFF;
                    int srcG = (pixel >> 8) & 0xFF;
                    int srcB = pixel & 0xFF;
                    _backBuffer[dstIdx] = BlendRgbFast(_backBuffer[dstIdx], srcR, srcG, srcB, alpha, 255 - alpha);
                }
            }
        }
    }

    public void DrawScaledArgbImage(
        int x,
        int y,
        int dstWidth,
        int dstHeight,
        int srcWidth,
        int srcHeight,
        int[] argbPixels
    ) {
        if (dstWidth <= 0 || dstHeight <= 0 || srcWidth <= 0 || srcHeight <= 0 || argbPixels is null) {
            return;
        }

        if (dstWidth == srcWidth && dstHeight == srcHeight) {
            DrawArgbImage(x, y, srcWidth, srcHeight, argbPixels);
            return;
        }

        if (_backBuffer is null || argbPixels.Length < srcWidth * srcHeight) {
            return;
        }

        if (!ClampRect(new UiRect(x, y, dstWidth, dstHeight), out int dstX0, out int dstY0, out int dstX1, out int dstY1)) {
            return;
        }

        for (int dy = dstY0; dy < dstY1; dy++) {
            int sy = (int)((long)(dy - y) * srcHeight / dstHeight);
            int srcRow = sy * srcWidth;
            int dstRow = dy * Width;

            for (int dx = dstX0; dx < dstX1; dx++) {
                int sx = (int)((long)(dx - x) * srcWidth / dstWidth);
                int pixel = argbPixels[srcRow + sx];
                int alpha = pixel >>> 24;
                if (alpha == 0) {
                    continue;
                }

                int dstIdx = dstRow + dx;
                if (alpha == 255) {
                    _backBuffer[dstIdx] = pixel;
                } else {
                    int srcR = (pixel >> 16) & 0xFF;
                    int srcG = (pixel >> 8) & 0xFF;
                    int srcB = pixel & 0xFF;
                    _backBuffer[dstIdx] = BlendRgbFast(_backBuffer[dstIdx], srcR, srcG, srcB, alpha, 255 - alpha);
                }
            }
        }
    }

    public void DrawText(string text, int x, int y, int fontSize, uint argb) {
        if (_offscreenCanvas is null || string.IsNullOrEmpty(text)) {
            return;
        }

        if ((argb >> 24) == 0) {
            return;
        }

        if (x >= Width || y >= Height || x < -Width || y < -Height) {
            return;
        }

        Color color = Color.FromArgb(unchecked((int)argb));
        if (!_clipRect.HasValue || _backBuffer is null) {
            DrawTextRaw(text, x, y, fontSize, color);
            return;
        }

        UiRect clip = _clipRect.Value;
        if (clip.Width <= 0 || clip.Height <= 0 || x >= clip.Right || y >= clip.Bottom) {
            return;
        }

        int textW = MeasureTextWidth(text, fontSize);
        int textH = MeasureTextHeight(fontSize);
        if (x + textW <= clip.X || y + textH <= clip.Y) {
            return;
        }

        string renderText = text;
        if (x >= clip.X && x + textW > clip.Right) {
            renderText = TrimTextToWidth(text, fontSize, clip.Right - x);
            if (renderText.Length == 0) {
                return;
            }
            textW = MeasureTextWidth(renderText, fontSize);
        }

        if (x >= clip.X && y >= clip.Y && x + textW <= clip.Right && y + textH <= clip.Bottom) {
            DrawTextRaw(renderText, x, y, fontSize, color);
            return;
        }

        int boxX0 = Math.Max(0, x);
        int boxY0 = Math.Max(0, y);
        int boxX1 = Math.Min(Width, x + textW + 4);
        int boxY1 = Math.Min(Height, y + textH + 4);
        if (boxX1 <= boxX0 || boxY1 <= boxY0) {
            return;
        }

        int boxW = boxX1 - boxX0;
        int boxH = boxY1 - boxY0;
        int[] saved = new int[boxW * boxH];
        for (int row = 0; row < boxH; row++) {
            Array.Copy(_backBuffer, (boxY0 + row) * Width + boxX0, saved, row * boxW, boxW);
        }

        DrawTextRaw(renderText, x, y, fontSize, color);

        for (int py = boxY0; py < boxY1; py++) {
            int dstRow = py * Width;
            int srcRow = (py - boxY0) * boxW;
            if (py < clip.Y || py >= clip.Bottom) {
                Array.Copy(saved, srcRow, _backBuffer, dstRow + boxX0, boxW);
                continue;
            }
            for (int px = boxX0; px < boxX1; px++) {
                if (px < clip.X || px >= clip.Right) {
                    _backBuffer[dstRow + px] = saved[srcRow + (px - boxX0)];
                }
            }
        }
    }

    private void DrawTextRaw(string text, int x, int y, int fontSize, Color color) {
        if (_offscreenCanvas is null) {
            return;
        }

        if (_ttfFont is not null) {
            int safeSize = Math.Max(8, fontSize);
            _offscreenCanvas.DrawString(text, _ttfFont, safeSize, color, x, y);
        } else {
            string safeText = NormalizePsfText(text);
            _offscreenCanvas.DrawString(safeText, PCScreenFont.DefaultFont, color, x, y);
        }
    }

    private string TrimTextToWidth(string text, int fontSize, int maxWidth) {
        if (maxWidth <= 0 || string.IsNullOrEmpty(text)) {
            return string.Empty;
        }

        int len = text.Length;
        while (len > 0 && MeasureTextWidth(text.Substring(0, len), fontSize) > maxWidth) {
            len--;
        }
        return len > 0 ? text.Substring(0, len) : string.Empty;
    }

    public int MeasureTextWidth(string text, int fontSize) {
        if (string.IsNullOrEmpty(text)) {
            return 0;
        }

        if (_ttfFont is not null) {
            return _ttfFont.MeasureString(text, Math.Max(8, fontSize));
        }

        return PCScreenFont.DefaultFont.MeasureString(NormalizePsfText(text));
    }

    public int MeasureTextHeight(int fontSize) {
        if (_ttfFont is not null) {
            return _ttfFont.GetLineHeight(Math.Max(8, fontSize));
        }

        return PCScreenFont.DefaultFont.Height;
    }

    /* :: :: Drawing Primitives :: END :: */
    // //
    /* :: :: Presentation & Pacing :: START :: */

    public void Present(int cursorX, int cursorY) {
        if (!_isBound || _hardwareCanvas is null || _backBuffer is null) {
            return;
        }

        int clampedCursorX = Math.Clamp(cursorX, 0, Math.Max(0, Width - 1));
        int clampedCursorY = Math.Clamp(cursorY, 0, Math.Max(0, Height - 1));
        bool cursorMoved = !_hasDrawnCursor || clampedCursorX != _lastCursorX || clampedCursorY != _lastCursorY;

        if (!_hasDirtyRect && !cursorMoved) {
            return;
        }

        if (_hasDirtyRect) {
            BlitDirtyRegionToHardware();
        }

        if (_hasDrawnCursor) {
            RestoreBackgroundPatchIfOutsideDirtyRect(_lastCursorX, _lastCursorY, _cursorWidth, _cursorHeight);
        }

        DrawCursorOverlay(clampedCursorX, clampedCursorY);

        _lastCursorX = clampedCursorX;
        _lastCursorY = clampedCursorY;
        _hasDrawnCursor = true;
        ClearDirty();

        _hardwareCanvas.Display();
    }

    public void PaceIdleFrame() {
        if (TimerManager.IsInitialized) {
            TimerManager.Wait(IdleWaitMs);
        }
    }

    /* :: :: Presentation & Pacing :: END :: */
    // //
    /* :: :: Internal Helpers :: START :: */

    private void BlitDirtyRegionToHardware() {
        if (_hardwareCanvas is null || _backBuffer is null) {
            return;
        }

        int dirtyW = _dirtyX1 - _dirtyX0;
        int dirtyH = _dirtyY1 - _dirtyY0;
        if (dirtyW <= 0 || dirtyH <= 0) {
            return;
        }

        if (_dirtyX0 == 0 && dirtyW == Width) {
            _hardwareCanvas.DrawArray(_backBuffer, 0, _dirtyY0, Width, dirtyH, _dirtyY0 * Width);
            return;
        }

        int dirtyPixels = dirtyW * dirtyH;
        if (dirtyPixels <= _dirtyScratch.Length) {
            for (int row = 0; row < dirtyH; row++) {
                int srcOffset = (_dirtyY0 + row) * Width + _dirtyX0;
                Array.Copy(_backBuffer, srcOffset, _dirtyScratch, row * dirtyW, dirtyW);
            }
            _hardwareCanvas.DrawArray(_dirtyScratch, _dirtyX0, _dirtyY0, dirtyW, dirtyH);
            return;
        }

        _hardwareCanvas.DrawArray(_backBuffer, 0, _dirtyY0, Width, dirtyH, _dirtyY0 * Width);
    }

    private void RestoreBackgroundPatchIfOutsideDirtyRect(int x, int y, int patchWidth, int patchHeight) {
        if (_hardwareCanvas is null || _backBuffer is null) {
            return;
        }

        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(Width, x + patchWidth);
        int y1 = Math.Min(Height, y + patchHeight);

        if (x1 <= x0 || y1 <= y0) {
            return;
        }

        if (_hasDirtyRect && x0 >= _dirtyX0 && x1 <= _dirtyX1 && y0 >= _dirtyY0 && y1 <= _dirtyY1) {
            return;
        }

        int w = x1 - x0;
        int h = y1 - y0;
        for (int row = 0; row < h; row++) {
            int srcOffset = (y0 + row) * Width + x0;
            Array.Copy(_backBuffer, srcOffset, _cursorScratch, row * w, w);
        }

        _hardwareCanvas.DrawArray(_cursorScratch, x0, y0, w, h);
    }

    private void DrawCursorOverlay(int cursorX, int cursorY) {
        if (_hardwareCanvas is null || _backBuffer is null) {
            return;
        }

        int x0 = Math.Max(0, cursorX);
        int y0 = Math.Max(0, cursorY);
        int x1 = Math.Min(Width, cursorX + _cursorWidth);
        int y1 = Math.Min(Height, cursorY + _cursorHeight);

        int w = x1 - x0;
        int h = y1 - y0;
        if (w <= 0 || h <= 0) {
            return;
        }

        for (int row = 0; row < h; row++) {
            int screenY = y0 + row;
            int srcCursorRow = (screenY - cursorY) * _cursorWidth;
            int backRow = screenY * Width;
            int scratchRow = row * w;

            for (int col = 0; col < w; col++) {
                int screenX = x0 + col;
                int cursorPixel = _cursorPixels[srcCursorRow + (screenX - cursorX)];
                int alpha = cursorPixel >>> 24;
                int bg = _backBuffer[backRow + screenX];

                if (alpha == 0) {
                    _cursorScratch[scratchRow + col] = bg;
                } else if (alpha == 255) {
                    _cursorScratch[scratchRow + col] = cursorPixel;
                } else {
                    int srcR = (cursorPixel >> 16) & 0xFF;
                    int srcG = (cursorPixel >> 8) & 0xFF;
                    int srcB = cursorPixel & 0xFF;
                    _cursorScratch[scratchRow + col] = BlendRgbFast(bg, srcR, srcG, srcB, alpha, 255 - alpha);
                }
            }
        }

        _hardwareCanvas.DrawArray(_cursorScratch, x0, y0, w, h);
    }

    private void RebuildScaledCursor() {
        int scale = UiScaling.ComputeScalePercent(Width, Height);
        int targetSize = Math.Clamp(UiScaling.Scale(BaseCursorSize, scale), 16, MaxCursorSize);

        if (_rawCursorWidth == targetSize && _rawCursorHeight == targetSize) {
            _cursorPixels = _rawCursorPixels;
            _cursorWidth = _rawCursorWidth;
            _cursorHeight = _rawCursorHeight;
            return;
        }

        int[] scaled = new int[targetSize * targetSize];
        ScaleToBuffer(_rawCursorPixels, _rawCursorWidth, _rawCursorHeight, scaled, targetSize, targetSize);
        _cursorPixels = scaled;
        _cursorWidth = targetSize;
        _cursorHeight = targetSize;
    }

    private bool ClampRect(UiRect rect, out int x0, out int y0, out int x1, out int y1) {
        x0 = Math.Clamp(rect.X, 0, Width);
        y0 = Math.Clamp(rect.Y, 0, Height);
        x1 = Math.Clamp(rect.Right, 0, Width);
        y1 = Math.Clamp(rect.Bottom, 0, Height);

        if (_clipRect.HasValue) {
            UiRect clip = _clipRect.Value;
            x0 = Math.Max(x0, clip.X);
            y0 = Math.Max(y0, clip.Y);
            x1 = Math.Min(x1, clip.Right);
            y1 = Math.Min(y1, clip.Bottom);
        }

        return x1 > x0 && y1 > y0;
    }

    private static int BlendRgbFast(int dstArgb, int srcR, int srcG, int srcB, int alpha, int invAlpha) {
        int r = srcR * alpha + ((dstArgb >> 16) & 0xFF) * invAlpha + 128;
        int g = srcG * alpha + ((dstArgb >> 8) & 0xFF) * invAlpha + 128;
        int b = srcB * alpha + (dstArgb & 0xFF) * invAlpha + 128;
        int outR = (r + (r >> 8)) >> 8;
        int outG = (g + (g >> 8)) >> 8;
        int outB = (b + (b >> 8)) >> 8;
        return unchecked((int)0xFF000000u) | (outR << 16) | (outG << 8) | outB;
    }

    private static void ApplyTintToBuffer(int[] buffer, int count, uint tintArgb) {
        int alpha = (int)(tintArgb >> 24);
        if (alpha == 0) {
            return;
        }
        if (alpha == 255) {
            Array.Fill(buffer, unchecked((int)tintArgb), 0, count);
            return;
        }

        int srcR = (int)((tintArgb >> 16) & 0xFFu);
        int srcG = (int)((tintArgb >> 8) & 0xFFu);
        int srcB = (int)(tintArgb & 0xFFu);
        int invAlpha = 255 - alpha;

        for (int index = 0; index < count; index++) {
            buffer[index] = BlendRgbFast(buffer[index], srcR, srcG, srcB, alpha, invAlpha);
        }
    }

    private static void ScaleToBuffer(
        int[] src,
        int srcWidth,
        int srcHeight,
        int[] dst,
        int dstWidth,
        int dstHeight
    ) {
        for (int dy = 0; dy < dstHeight; dy++) {
            int sy = (int)((long)dy * srcHeight / dstHeight);
            int srcRow = sy * srcWidth;
            int dstRow = dy * dstWidth;

            for (int dx = 0; dx < dstWidth; dx++) {
                int sx = (int)((long)dx * srcWidth / dstWidth);
                dst[dstRow + dx] = src[srcRow + sx];
            }
        }
    }

    private static bool TryReadPngDimensions(byte[] bytes, out int width, out int height) {
        width = 0;
        height = 0;
        if (bytes.Length < 24) {
            return false;
        }

        if (bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47 ||
            bytes[4] != 0x0D || bytes[5] != 0x0A || bytes[6] != 0x1A || bytes[7] != 0x0A) {
            return false;
        }

        if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R') {
            return false;
        }

        width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        return true;
    }

    private static string NormalizePsfText(string text) {
        if (text.IndexOf('\u2022') < 0) {
            return text;
        }
        return text.Replace('\u2022', '*');
    }

    /* :: :: Internal Helpers :: END :: */
}