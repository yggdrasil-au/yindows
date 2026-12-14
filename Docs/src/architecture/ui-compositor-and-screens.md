# UI Compositor and Isolated Screens

* **Status:** Architecture Contract / Phase 1
* **Scope:** Single-backbuffer software compositor contract, frame pacing, unified layout geometry, and `IUiScreen` isolation

In a software-rendered QEMU guest (`1280x720` up to `2560x1440` or `4K`), allocating one off-screen `Canvas` per screen, re-decoding PNGs on every screen switch, or redrawing millions of pixels unconditionally on every loop tick causes memory pressure and CPU saturation. `SharedCompositor`, `AssetService`, and `UiSessionHost` enforce strict allocation, caching, and scaling boundaries.

## Compositor Memory Budget (`SharedCompositor`)

| Buffer / Resource | Approximate Size | Ownership |
| --- | --- | --- |
| Hardware full-screen `Canvas` | Framebuffer-mapped | Acquired once by `DisplayModeController` (`Canvas.GetFullScreen()`) |
| Shared off-screen virtual `Canvas` | `Width * Height * 4` (`~7.91 MiB` at 1080p, `~14.1 MiB` at 1440p) | Single instance owned by `SharedCompositor` (`int[] GetBuffer()`) |
| Active pre-baked wallpaper `int[]` | `Width * Height * 4` | Cached per decoded source/tint in `SharedCompositor`; `AssetService` caches decoded PNGs (`<= 3840x2160`, `<= 16 MiB`) across screen transitions |
| Cached `TrueTypeFont` | `~1 MiB` + glyph cache | Single `segoeui.ttf` instance, or `PCScreenFont.DefaultFont` fallback |

## Rendering, Scaling, and Pacing Pipeline

1. **EDID Auto-Resolution & Proportional `UiScaling`**: `Bootloader/limine.conf` omits a fixed resolution so Limine negotiates the display's EDID/GOP mode automatically. `UiScaling` scales layouts, button boxes, cursor size, Start icon, and TrueType font sizes (`>= 14px` crisp floor) relative to a `1280x720` (`100%`) baseline (`150%` at `1080p`, `200%` at `1440p`).
2. **Dirty-Rectangle Invalidation & Blitting**: Screens call `Invalidate(UiRect)` and redraw only widgets intersecting `DirtyBounds` (with Login dark scrim baked once into the wallpaper buffer). `SharedCompositor` blits only the dirty sub-rectangle to the hardware `Canvas` and skips `canvas.Display()` when clean and the cursor has not moved.
3. **Frame Pacing**: `UiSessionHost` always paces loop ticks with `TimerManager.Wait(16)` (~60 Hz cap), coalescing cursor motion without starving input or spinning at 100% CPU.
4. **Direct `int[]` Blitting**: Wallpaper rows, fast division-free alpha blending, scaled icons, and scaled cursor save-under restore write directly into `int[] GetBuffer()` with bounds clamping to `[0..width-1, 0..height-1]`.
5. **Locale-Safe Text**: Weekday and month names come from invariant lookup arrays in `FallbackAssets` (avoiding NativeAOT ICU globalization faults), and `MeasureString` adapts layout spacing dynamically between `segoeui.ttf` and `PCScreenFont`.

## Unified Render / Hit-Test Geometry (`LayoutPrimitives`)

Every interactive UI element derives its render bounds and pointer hit-test bounds from the same pure-logic `LayoutPrimitives` struct (`LockScreenLayout`, `LoginScreenLayout`, `DesktopLayout`). This prevents visual/hitbox drift such as the legacy `60px` vs. `40px` taskbar mismatch and allows host `dotnet test` validation of UI geometry.

## Isolated `IUiScreen` Modules

```csharp
public interface IUiScreen {
    void OnEnter();
    void OnExit();
    UiTransitionRequest Update(UiInputSnapshot input, DateTime localNow);
    void Render(ICompositor compositor);
}
```

- `LockScreenView`, `LoginScreenView`, `DesktopView`, and `WindowManagerService` have zero compile-time references to one another.
- Windows draw client areas inside `ICompositor.SetClipRect(clientBounds)` using proportional `ICompositor.Scale` / `ScaleFont` metrics so apps in `src/Apps/` never depend on `UI.Core`.
- Screens never call `DisplayModeController` or instantiate successor screens directly; they return typed `UiTransitionIntent` values (`None`, `ShowLock`, `ShowLogin`, `ShowDesktop`, `ReturnToPreOs`, `Shutdown`), while `WindowManagerService` signals `RequestDisplayRefresh()` / `RequestBackgroundRefresh()` back to `UiSessionHost`.
- `UiSessionHost` owns screen creation/teardown and calls `IInputService.DrainInputQueues()` on every transition so keypresses (such as dismissing `LockScreen` with `Enter`) cannot leak into `LoginScreen`.
