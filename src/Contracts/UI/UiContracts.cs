#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.UI;

public readonly record struct UiRect(int X, int Y, int Width, int Height) {
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int px, int py) {
        return px >= X && px < X + Width && py >= Y && py < Y + Height;
    }

    public bool Intersects(UiRect other) {
        return Width > 0 && Height > 0 && other.Width > 0 && other.Height > 0
            && X < other.Right && Right > other.X
            && Y < other.Bottom && Bottom > other.Y;
    }
}

public readonly record struct UiKeyPress(
    ConsoleKey Key,
    char KeyChar,
    bool Shift,
    bool Control,
    bool Alt,
    bool IsWinKey
);

public sealed class UiInputSnapshot {
    public UiInputSnapshot(
        int mouseX,
        int mouseY,
        bool leftPressed,
        bool leftJustPressed,
        bool rightPressed,
        bool rightJustPressed,
        int scrollDelta,
        bool capsLockActive,
        IReadOnlyList<UiKeyPress> keys
    ) {
        MouseX = mouseX;
        MouseY = mouseY;
        LeftPressed = leftPressed;
        LeftJustPressed = leftJustPressed;
        RightPressed = rightPressed;
        RightJustPressed = rightJustPressed;
        ScrollDelta = scrollDelta;
        CapsLockActive = capsLockActive;
        Keys = keys;
    }

    public int MouseX { get; }
    public int MouseY { get; }
    public bool LeftPressed { get; }
    public bool LeftJustPressed { get; }
    public bool RightPressed { get; }
    public bool RightJustPressed { get; }
    public int ScrollDelta { get; }
    public bool CapsLockActive { get; }
    public IReadOnlyList<UiKeyPress> Keys { get; }
}

public enum UiTransitionIntent {
    None,
    ShowLock,
    ShowLogin,
    ShowDesktop,
    ShowBootMenu,
    ReturnToPreOs,
    Reboot,
    Shutdown,
}

public readonly record struct UiTransitionRequest(UiTransitionIntent Intent, string? Reason = null) {
    public static UiTransitionRequest None => new(UiTransitionIntent.None, null);
}

public interface ICompositor {
    int Width { get; }
    int Height { get; }
    bool IsDirty { get; }
    UiRect DirtyBounds { get; }
    bool HasTrueTypeFont { get; }
    bool HasBootSpinnerFont => false;
    int ScalePercent { get; }
    int? CustomScalePercent { get; }
    void SetScaleOverride(int? scalePercent);
    void SetDisplayPhysicalSize(int? widthCm, int? heightCm);
    int Scale(int logicalPx);
    int ScaleFont(int logicalPx);
    void SetClipRect(UiRect? clipRect);
    void BindDisplay();
    void UnbindDisplay();
    void SetFontBytes(byte[]? ttfBytes);
    void SetBootSpinnerFontBytes(byte[]? ttfBytes) { }
    void DrawBootSpinnerGlyph(int frameIndex, int centerX, int centerY, int fontSize, uint argb) { }
    void SetCursorImage(int[] argbPixels, int width, int height);
    void SetSolidBackground(uint argb);
    void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0);
    void SetDynamicWallpaperFrame(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) {
        SetWallpaper(argbPixels, width, height, tintOverlayArgb);
    }
    void Invalidate(UiRect rect);
    void InvalidateAll();
    void DrawBackground(UiRect rect);
    void FillRect(UiRect rect, uint argb);
    void DrawRectOutline(UiRect rect, uint argb, int thickness = 1);
    void FillCircle(int centerX, int centerY, int radius, uint argb);
    void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels);
    void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels);
    void DrawText(string text, int x, int y, int fontSize, uint argb);
    int MeasureTextWidth(string text, int fontSize);
    int MeasureTextHeight(int fontSize);
    void Present(int cursorX, int cursorY);
    void PaceIdleFrame();
}

public interface IInputService {
    void ConfigureBounds(int screenWidth, int screenHeight);
    UiInputSnapshot Poll();
    void DrainQueues();
}

public interface IUiScreen {
    void OnEnter(ICompositor compositor);
    void OnExit();
    UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow);
    void Render(ICompositor compositor);
}

public sealed record ContextMenuItem(
    string Id,
    string Label,
    string ShortcutHint = "",
    bool Enabled = true,
    bool IsSeparator = false,
    Action? OnClick = null
);

public interface IContextMenuService {
    bool IsOpen { get; }
    UiRect Bounds { get; }
    void Show(int anchorX, int anchorY, IReadOnlyList<ContextMenuItem> items);
    void Close();
    bool Update(UiInputSnapshot input, int screenWidth, int screenHeight, int scalePercent);
    void Render(ICompositor compositor);
}
