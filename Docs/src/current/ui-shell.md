# Graphical Shell and Compositor

* **Status:** Current / Phase 1 Baseline
* **Scope:** Layer 3 software compositor, input routing, compiled fallbacks, and isolated UI screens
* **Primary Source Paths:** `src/UI/Core/`, `src/UI/LockScreen/`, `src/UI/LoginScreen/`, `src/UI/Desktop/`, `src/UI/Host/`

`src/UI/` implements the Phase 1 minimal Windows 10 visual shell on top of `Contracts`, `Kernel`, and `OS` interfaces. It replaces the legacy static `PreOs/Desktop/WindowManager.cs` prototype.

## Shared Compositor and Memory Budget (`src/UI/Core/`)

Inside the `512 MiB` QEMU guest at fixed `1920x1080x32` resolution, `SharedCompositor` (`ICompositor`) keeps graphical allocations bounded:

- **One hardware `Canvas`**: Acquired once via `DisplayModeController` (`Canvas.GetFullScreen()`) and reused across `PreOs <-> Graphical` transitions.
- **One shared off-screen virtual `Canvas`**: `~7.91 MiB` (`1920 * 1080 * 4` bytes) backing buffer accessed directly via `int[] GetBuffer()`.
- **One active pre-baked wallpaper buffer**: `~7.91 MiB` `int[]` buffer decoded once when switching to `LockScreen` or `Desktop` (never holding both simultaneously).
- **One cached `TrueTypeFont`**: `segoeui.ttf` when available on disk, falling back to `PCScreenFont.DefaultFont`.

Rendering uses dirty-rectangle invalidation (`Invalidate(Rect)` / `InvalidateAll()`), skips `canvas.Display()` when clean, paces idle loops with `TimerManager.Wait(16)`, composites the `32x32` cursor using bounds-clamped save-under restore, and measures strings dynamically so layouts remain aligned across `segoeui.ttf` and `PCScreenFont`.

## Unified Layout Geometry and Input Routing

- `LayoutPrimitives.cs` defines pure-logic `LockScreenLayout`, `LoginScreenLayout`, and `DesktopLayout` structures shared between rendering and mouse hit-testing (validated by host unit tests).
- `FallbackAssets.cs` embeds a `32x32` geometric arrow cursor, `32x32` 4-pane Start logo, default colors (`#004275` Lock, `#005A9E` Desktop), and invariant weekday/month string arrays (avoiding NativeAOT ICU globalization issues).
- `InputRouter.cs` (`IInputService`) converts Cosmos `KeyboardManager` and `MouseManager` state into per-frame `UiInputSnapshot` values with rising-edge left-click detection and `DrainInputQueues()` on every screen and mode change.

## Isolated UI Screens (`IUiScreen`)

`LockScreenView`, `LoginScreenView`, and `DesktopView` have zero compile-time references to one another. `UiSessionHost` (`src/UI/Host/UiSessionHost.cs`) instantiates one screen at a time, drains input queues between transitions, updates `ISessionManager`, and returns `ReturnToPreOs` or `Shutdown` requests to `BootCoordinator`:

- **`LockScreenView`**: Displays Lock wallpaper or solid `#004275`, bottom-left time (`HH:mm`) and invariant date (`dddd, MMMM d`), and dismisses to `LoginScreen` on any keypress or left click.
- **`LoginScreenView`**: Displays darkened Lock wallpaper or solid background, bottom-left persisted account list (pre-selecting `SYSTEM`), centered user badge with either a direct `"Sign in"` button (for passwordless accounts) or a masked password box (`•`, `Backspace`, `Enter`, Caps Lock indicator, inline error), and bottom-right `Return to PreOs` and `Shutdown` controls.
- **`DesktopView`**: Displays Desktop wallpaper or solid `#005A9E`, a `48px` bottom taskbar (`#171717`), a `48px` Start button, and a right-aligned local time (`HH:mm`) and date (`YYYY-MM-DD`) system tray. Opening Start (`Start` click or `LWin`/`RWin`) reveals a minimal Start panel with active user badge, `Lock`, `Sign Out`, `Return to PreOs`, `Shutdown`, and a static `"Applications (Phase 2+)"` placeholder area. Clicking outside Start dismisses it; desktop icons, window dragging, and context menus are out of scope in Phase 1.
