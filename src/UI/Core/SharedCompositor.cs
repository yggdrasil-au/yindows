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
    private const int FirstSpinnerGlyph = 0xE052;
    private const int SpinnerFrameCount = 122;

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
    private TrueTypeFont? _bootSpinnerFont;
    private byte[]? _loadedBootSpinnerFontBytes;

    private int[] _rawCursorPixels = FallbackAssets.CursorPixels;
    private int _rawCursorWidth = FallbackAssets.CursorWidth;
    private int _rawCursorHeight = FallbackAssets.CursorHeight;
    private int[] _cursorPixels = FallbackAssets.CursorPixels;
    private int _cursorWidth = FallbackAssets.CursorWidth;
    private int _cursorHeight = FallbackAssets.CursorHeight;

    private bool _isBound;
    private bool _hasWallpaper;
    private int _solidBackgroundArgb = unchecked((int)FallbackAssets.DesktopBackgroundArgb);

    private readonly DirtyRegionTracker _dirty = new();
    private bool _hasDrawnCursor;
    private int _lastCursorX;
    private int _lastCursorY;
    private UiRect? _clipRect;
    private int? _customScalePercent;
    private int? _physicalWidthCm;
    private int? _physicalHeightCm;
    private float _ttfSizeMultiplier = 1.0f;
    private int[] _textClipScratch = Array.Empty<int>();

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
    public bool IsDirty => _dirty.HasDirty;
    public bool HasTrueTypeFont => _ttfFont is not null;
    public int? CustomScalePercent => _customScalePercent;
    public int ScalePercent => UiScaling.ResolveScalePercent(Width, Height, _customScalePercent, _physicalWidthCm, _physicalHeightCm);

    public UiRect DirtyBounds => _dirty.BoundingBox;

    public void SetScaleOverride(int? scalePercent) {
        int? normalized = scalePercent is > 0
            ? Math.Clamp(scalePercent.Value, UiScaling.MinScalePercent, UiScaling.MaxScalePercent)
            : null;
        if (_customScalePercent == normalized) {
            return;
        }
        _customScalePercent = normalized;
        RebuildScaledCursor();
        InvalidateAll();
    }

    public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) {
        int? w = widthCm is > 0 ? widthCm : null;
        int? h = heightCm is > 0 ? heightCm : null;
        if (_physicalWidthCm == w && _physicalHeightCm == h) {
            return;
        }
        _physicalWidthCm = w;
        _physicalHeightCm = h;
        RebuildScaledCursor();
        InvalidateAll();
    }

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
            _dirty.Configure(Width, Height);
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
            _ttfSizeMultiplier = 1.0f;
            return;
        }

        try {
            _ttfFont = new TrueTypeFont(ttfBytes, 16);
            int refAdvH = _ttfFont.GetAdvance('H', 100);
            _ttfSizeMultiplier = refAdvH > 20 ? Math.Clamp(70f / refAdvH, 1.08f, 1.30f) : 1.25f;
            _log?.Info("Compositor", $"Loaded TrueTypeFont ({ttfBytes.Length} bytes, scale={_ttfSizeMultiplier:0.00}x).");
        } catch (ArgumentException ex) {
            _ttfFont = null;
            _ttfSizeMultiplier = 1.0f;
            _log?.Warning("Compositor", $"Failed to load TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        } catch (InvalidOperationException ex) {
            _ttfFont = null;
            _ttfSizeMultiplier = 1.0f;
            _log?.Warning("Compositor", $"Failed to load TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        } catch (FormatException ex) {
            _ttfFont = null;
            _ttfSizeMultiplier = 1.0f;
            _log?.Warning("Compositor", $"Invalid TrueTypeFont data, using PCScreenFont fallback: {ex.Message}");
        } catch (IOException ex) {
            _ttfFont = null;
            _ttfSizeMultiplier = 1.0f;
            _log?.Warning("Compositor", $"I/O error loading TrueTypeFont, using PCScreenFont fallback: {ex.Message}");
        }
    }

    public bool HasBootSpinnerFont => _bootSpinnerFont is not null;

    public void SetBootSpinnerFontBytes(byte[]? ttfBytes) {
        if (ReferenceEquals(ttfBytes, _loadedBootSpinnerFontBytes)) {
            return;
        }

        _loadedBootSpinnerFontBytes = ttfBytes;
        if (ttfBytes is null || ttfBytes.Length == 0) {
            _bootSpinnerFont = null;
            return;
        }

        try {
            _bootSpinnerFont = new TrueTypeFont(ttfBytes, 32);
            _log?.Info("Compositor", $"Loaded boot spinner TrueTypeFont ({ttfBytes.Length} bytes, {SpinnerFrameCount} frames).");
        } catch (ArgumentException ex) {
            _bootSpinnerFont = null;
            _log?.Warning("Compositor", $"Failed to load boot spinner font, using vector fallback: {ex.Message}");
        } catch (InvalidOperationException ex) {
            _bootSpinnerFont = null;
            _log?.Warning("Compositor", $"Failed to load boot spinner font, using vector fallback: {ex.Message}");
        } catch (FormatException ex) {
            _bootSpinnerFont = null;
            _log?.Warning("Compositor", $"Invalid boot spinner font data, using vector fallback: {ex.Message}");
        } catch (IOException ex) {
            _bootSpinnerFont = null;
            _log?.Warning("Compositor", $"I/O error loading boot spinner font, using vector fallback: {ex.Message}");
        }
    }

    public void DrawBootSpinnerGlyph(int frameIndex, int centerX, int centerY, int fontSize, uint argb) {
        if (_offscreenCanvas is null || _bootSpinnerFont is null || (argb >> 24) == 0) {
            return;
        }

        int idx = ((frameIndex % SpinnerFrameCount) + SpinnerFrameCount) % SpinnerFrameCount;
        string glyph = ((char)(FirstSpinnerGlyph + idx)).ToString();
        int resolvedSize = Math.Max(16, fontSize);
        int glyphWidth = _bootSpinnerFont.MeasureString(glyph, resolvedSize);
        int glyphHeight = _bootSpinnerFont.GetLineHeight(resolvedSize);
        Color color = Color.FromArgb(unchecked((int)argb));
        _offscreenCanvas.DrawString(glyph, _bootSpinnerFont, resolvedSize, color, centerX - glyphWidth / 2, centerY - glyphHeight / 2);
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
            ScaleWallpaperCoverBilinear(argbPixels, width, height, _wallpaperBuffer, Width, Height);
        }

        if ((tintOverlayArgb >> 24) != 0) {
            ApplyTintToBuffer(_wallpaperBuffer, pixelCount, tintOverlayArgb);
        }

        _lastWallpaperSource = argbPixels;
        _lastWallpaperTintArgb = tintOverlayArgb;
        _hasWallpaper = true;
        InvalidateAll();
    }

    public void SetDynamicWallpaperFrame(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) {
        if (argbPixels is null || width <= 0 || height <= 0 || argbPixels.Length < width * height) {
            return;
        }

        int pixelCount = Width * Height;
        if (_wallpaperBuffer is null || _wallpaperBuffer.Length != pixelCount) {
            _wallpaperBuffer = new int[pixelCount];
        }

        ScaleWallpaperCoverBilinearWithOptionalTint(argbPixels, width, height, _wallpaperBuffer, Width, Height, tintOverlayArgb);
        _lastWallpaperSource = null;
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
        _dirty.Invalidate(rect);
    }

    public void InvalidateAll() {
        _dirty.InvalidateAll();
    }

    private void ClearDirty() {
        _dirty.Clear();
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
            int sy256 = (int)(((long)(dy - y) * srcHeight * 256) / dstHeight);
            int sy0 = Math.Clamp(sy256 >> 8, 0, srcHeight - 1);
            int sy1 = Math.Min(sy0 + 1, srcHeight - 1);
            int fy = sy256 & 0xFF;
            int srcRow0 = sy0 * srcWidth;
            int srcRow1 = sy1 * srcWidth;
            int dstRow = dy * Width;

            for (int dx = dstX0; dx < dstX1; dx++) {
                int sx256 = (int)(((long)(dx - x) * srcWidth * 256) / dstWidth);
                int sx0 = Math.Clamp(sx256 >> 8, 0, srcWidth - 1);
                int sx1 = Math.Min(sx0 + 1, srcWidth - 1);
                int fx = sx256 & 0xFF;

                int pixel = FallbackAssets.SampleBilinearPremultiplied(
                    argbPixels[srcRow0 + sx0],
                    argbPixels[srcRow0 + sx1],
                    argbPixels[srcRow1 + sx0],
                    argbPixels[srcRow1 + sx1],
                    fx,
                    fy
                );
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
        int resolvedSize = _ttfFont is not null ? ResolveTtfSize(fontSize) : Math.Max(8, fontSize);
        int padLeft = Math.Max(4, resolvedSize / 4);
        int padTop = Math.Max(4, resolvedSize / 4);
        int padRight = Math.Max(8, resolvedSize / 2);
        int padBottom = Math.Max(8, resolvedSize / 2);

        if (clip.Width <= 0 || clip.Height <= 0 || x - padLeft >= clip.Right || y - padTop >= clip.Bottom) {
            return;
        }

        int textW = MeasureTextWidth(text, fontSize);
        int textH = MeasureTextHeight(fontSize);
        if (x + textW + padRight <= clip.X || y + textH + padBottom <= clip.Y) {
            return;
        }

        string renderText = text;
        int trimAllowance = Math.Max(32, resolvedSize * 2);
        if (x >= clip.X && x + textW > clip.Right + trimAllowance) {
            renderText = TrimTextToWidth(text, fontSize, (clip.Right - x) + trimAllowance);
            if (renderText.Length == 0) {
                return;
            }
            textW = MeasureTextWidth(renderText, fontSize);
        }

        if (x - padLeft >= clip.X && y - padTop >= clip.Y && x + textW + padRight <= clip.Right && y + textH + padBottom <= clip.Bottom) {
            DrawTextRaw(renderText, x, y, fontSize, color);
            return;
        }

        int boxX0 = Math.Max(0, x - padLeft);
        int boxY0 = Math.Max(0, y - padTop);
        int boxX1 = Math.Min(Width, x + textW + padRight);
        int boxY1 = Math.Min(Height, y + textH + padBottom);
        if (boxX1 <= boxX0 || boxY1 <= boxY0) {
            return;
        }

        int boxW = boxX1 - boxX0;
        int boxH = boxY1 - boxY0;
        int needed = boxW * boxH;
        if (_textClipScratch.Length < needed) {
            _textClipScratch = new int[needed];
        }
        int[] saved = _textClipScratch;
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

    private int ResolveTtfSize(int fontSize) {
        int clamped = Math.Max(8, fontSize);
        return Math.Max(8, (int)MathF.Round(clamped * _ttfSizeMultiplier));
    }

    private void DrawTextRaw(string text, int x, int y, int fontSize, Color color) {
        if (_offscreenCanvas is null) {
            return;
        }

        if (_ttfFont is not null) {
            _offscreenCanvas.DrawString(text, _ttfFont, ResolveTtfSize(fontSize), color, x, y);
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
            return _ttfFont.MeasureString(text, ResolveTtfSize(fontSize));
        }

        return PCScreenFont.DefaultFont.MeasureString(NormalizePsfText(text));
    }

    public int MeasureTextHeight(int fontSize) {
        if (_ttfFont is not null) {
            return _ttfFont.GetLineHeight(ResolveTtfSize(fontSize));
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

        bool hideCursor = cursorX < 0 || cursorY < 0;
        if (hideCursor) {
            if (!_dirty.HasDirty && !_hasDrawnCursor) {
                return;
            }
            if (_dirty.HasDirty) {
                BlitDirtyRegionToHardware();
            }
            if (_hasDrawnCursor) {
                RestoreBackgroundPatchIfOutsideDirtyRect(_lastCursorX, _lastCursorY, _cursorWidth, _cursorHeight);
                _hasDrawnCursor = false;
            }
            ClearDirty();
            _hardwareCanvas.Display();
            return;
        }

        int clampedCursorX = Math.Clamp(cursorX, 0, Math.Max(0, Width - 1));
        int clampedCursorY = Math.Clamp(cursorY, 0, Math.Max(0, Height - 1));
        bool cursorMoved = !_hasDrawnCursor || clampedCursorX != _lastCursorX || clampedCursorY != _lastCursorY;

        if (!_dirty.HasDirty && !cursorMoved) {
            return;
        }

        if (_dirty.HasDirty) {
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
        if (_hardwareCanvas is null || _backBuffer is null || !_dirty.HasDirty) {
            return;
        }

        for (int i = 0; i < _dirty.Count; i++) {
            UiRect region = _dirty[i];
            int dirtyW = region.Width;
            int dirtyH = region.Height;
            if (dirtyW <= 0 || dirtyH <= 0) {
                continue;
            }

            if (region.X == 0 && dirtyW == Width) {
                _hardwareCanvas.DrawArray(_backBuffer, 0, region.Y, Width, dirtyH, region.Y * Width);
                continue;
            }

            int dirtyPixels = dirtyW * dirtyH;
            if (dirtyPixels <= _dirtyScratch.Length) {
                for (int row = 0; row < dirtyH; row++) {
                    int srcOffset = (region.Y + row) * Width + region.X;
                    Array.Copy(_backBuffer, srcOffset, _dirtyScratch, row * dirtyW, dirtyW);
                }
                _hardwareCanvas.DrawArray(_dirtyScratch, region.X, region.Y, dirtyW, dirtyH);
            } else {
                _hardwareCanvas.DrawArray(_backBuffer, 0, region.Y, Width, dirtyH, region.Y * Width);
            }
        }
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

        if (_dirty.ContainsRect(new UiRect(x0, y0, x1 - x0, y1 - y0))) {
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
        int scale = ScalePercent;
        int targetSize = Math.Clamp(UiScaling.Scale(BaseCursorSize, scale), 16, MaxCursorSize);

        if (_rawCursorWidth == targetSize && _rawCursorHeight == targetSize) {
            _cursorPixels = _rawCursorPixels;
            _cursorWidth = _rawCursorWidth;
            _cursorHeight = _rawCursorHeight;
            return;
        }

        int[] scaled = new int[targetSize * targetSize];
        ScaleArgbPremultipliedBilinear(_rawCursorPixels, _rawCursorWidth, _rawCursorHeight, scaled, targetSize, targetSize);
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

    private static void ScaleWallpaperCoverBilinear(
        int[] src,
        int srcWidth,
        int srcHeight,
        int[] dst,
        int dstWidth,
        int dstHeight
    ) {
        ScaleWallpaperCoverBilinearWithOptionalTint(src, srcWidth, srcHeight, dst, dstWidth, dstHeight, 0);
    }

    private static void ScaleWallpaperCoverBilinearWithOptionalTint(
        int[] src,
        int srcWidth,
        int srcHeight,
        int[] dst,
        int dstWidth,
        int dstHeight,
        uint tintOverlayArgb
    ) {
        int tintAlpha = (int)(tintOverlayArgb >> 24);
        int tintInvAlpha = 255 - tintAlpha;
        int tintR = (int)((tintOverlayArgb >> 16) & 0xFFu);
        int tintG = (int)((tintOverlayArgb >> 8) & 0xFFu);
        int tintB = (int)(tintOverlayArgb & 0xFFu);

        // Compute centered aspect-preserving cover crop so wallpapers never stretch awkwardly.
        long srcLeft = 0;
        long srcTop = 0;
        long cropW = srcWidth;
        long cropH = srcHeight;
        long lhs = (long)srcWidth * dstHeight;
        long rhs = (long)dstWidth * srcHeight;
        if (lhs > rhs) {
            cropW = Math.Max(1, rhs / dstHeight);
            srcLeft = (srcWidth - cropW) / 2;
        } else if (lhs < rhs) {
            cropH = Math.Max(1, lhs / dstWidth);
            srcTop = (srcHeight - cropH) / 2;
        }

        int maxSrcX = srcWidth - 1;
        int maxSrcY = srcHeight - 1;

        for (int dy = 0; dy < dstHeight; dy++) {
            long sy256 = (srcTop << 8) + ((long)dy * cropH * 256) / dstHeight;
            int sy0 = Math.Clamp((int)(sy256 >> 8), 0, maxSrcY);
            int sy1 = Math.Min(sy0 + 1, maxSrcY);
            int fy = (int)(sy256 & 0xFF);
            int fyInv = 256 - fy;
            int srcRow0 = sy0 * srcWidth;
            int srcRow1 = sy1 * srcWidth;
            int dstRow = dy * dstWidth;

            for (int dx = 0; dx < dstWidth; dx++) {
                long sx256 = (srcLeft << 8) + ((long)dx * cropW * 256) / dstWidth;
                int sx0 = Math.Clamp((int)(sx256 >> 8), 0, maxSrcX);
                int sx1 = Math.Min(sx0 + 1, maxSrcX);
                int fx = (int)(sx256 & 0xFF);
                int fxInv = 256 - fx;

                int p00 = src[srcRow0 + sx0];
                int p10 = src[srcRow0 + sx1];
                int p01 = src[srcRow1 + sx0];
                int p11 = src[srcRow1 + sx1];

                int w00 = fxInv * fyInv;
                int w10 = fx * fyInv;
                int w01 = fxInv * fy;
                int w11 = fx * fy;

                int r = (((p00 >> 16) & 0xFF) * w00 + ((p10 >> 16) & 0xFF) * w10 + ((p01 >> 16) & 0xFF) * w01 + ((p11 >> 16) & 0xFF) * w11 + 32768) >> 16;
                int g = (((p00 >> 8) & 0xFF) * w00 + ((p10 >> 8) & 0xFF) * w10 + ((p01 >> 8) & 0xFF) * w01 + ((p11 >> 8) & 0xFF) * w11 + 32768) >> 16;
                int b = ((p00 & 0xFF) * w00 + (p10 & 0xFF) * w10 + (p01 & 0xFF) * w01 + (p11 & 0xFF) * w11 + 32768) >> 16;

                if (tintAlpha != 0) {
                    int br = tintR * tintAlpha + r * tintInvAlpha + 128;
                    int bg = tintG * tintAlpha + g * tintInvAlpha + 128;
                    int bb = tintB * tintAlpha + b * tintInvAlpha + 128;
                    r = (br + (br >> 8)) >> 8;
                    g = (bg + (bg >> 8)) >> 8;
                    b = (bb + (bb >> 8)) >> 8;
                }

                dst[dstRow + dx] = unchecked((int)0xFF000000u) | (r << 16) | (g << 8) | b;
            }
        }
    }

    private static void ScaleArgbPremultipliedBilinear(
        int[] src,
        int srcWidth,
        int srcHeight,
        int[] dst,
        int dstWidth,
        int dstHeight
    ) {
        int maxSrcX = srcWidth - 1;
        int maxSrcY = srcHeight - 1;

        for (int dy = 0; dy < dstHeight; dy++) {
            int sy256 = (int)(((long)dy * srcHeight * 256) / dstHeight);
            int sy0 = Math.Clamp(sy256 >> 8, 0, maxSrcY);
            int sy1 = Math.Min(sy0 + 1, maxSrcY);
            int fy = sy256 & 0xFF;
            int srcRow0 = sy0 * srcWidth;
            int srcRow1 = sy1 * srcWidth;
            int dstRow = dy * dstWidth;

            for (int dx = 0; dx < dstWidth; dx++) {
                int sx256 = (int)(((long)dx * srcWidth * 256) / dstWidth);
                int sx0 = Math.Clamp(sx256 >> 8, 0, maxSrcX);
                int sx1 = Math.Min(sx0 + 1, maxSrcX);
                int fx = sx256 & 0xFF;

                dst[dstRow + dx] = FallbackAssets.SampleBilinearPremultiplied(
                    src[srcRow0 + sx0],
                    src[srcRow0 + sx1],
                    src[srcRow1 + sx0],
                    src[srcRow1 + sx1],
                    fx,
                    fy
                );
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