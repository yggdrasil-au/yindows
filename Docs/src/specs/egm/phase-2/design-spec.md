# YggdrasilOS Phase 2: Modular Window Manager & Core Settings App

*   **Author:** samarixum
*   **Status:** Implemented (Phase 2 Wave 1)
*   **Date:** 2026-12-13

--------------------------------------------------------------------------------

## Overview

Phase 1 delivered the acyclic 5-layer kernel foundation (`Contracts`, `Kernel`, `PreOs`, `OS`, `UI`, `Boot`), crash-safe A/B `OsRegistry` and local account storage, host Windows 10 asset staging, `PreOs` CLI management (including runtime VMSVGA `display` resolution selection), and separate `LockScreen`, `LoginScreen`, and `Desktop` screens running through `SharedCompositor` with DPI scaling and WHPX/TCG acceleration.

Phase 2 introduces a modular, focusable **Window Manager** (`src/UI/WindowManager/`) decoupled from `Desktop`, a **Taskbar running-window strip** and dynamic **Start Menu app launcher**, compositor client-bounds clipping and scaling helpers, and the first isolated built-in GUI application: **Settings** (`src/Apps/Settings/`), providing **Display**, **Personalization**, **Time & Language**, and **Accounts** pages while preserving strict contract-only isolation for future external `YAPP` packages.

## Goals

*   **G1 — Isolated `UI.WindowManager` Subsystem**: Extract window chrome, z-order stacking, focus activation, dragging, minimize/maximize/close state transitions, and dirty-region movement out of `UI.Desktop` into `src/UI/WindowManager/`.
*   **G2 — Strict Contract-Only App Isolation (`src/Apps/<AppName>/`)**: Isolate built-in applications under `src/Apps/` so they import **only** `Contracts.*` and their own app namespace—never `UI.Core`, `UI.WindowManager`, `UI.Desktop`, `OS.*`, `Kernel.*`, `PreOs.*`, or `Boot.*`—enforced automatically by `tools/VerifyArchitecture.ps1`.
*   **G3 — Compositor Client Clipping & Logical Scaling**: Add `ICompositor.SetClipRect(UiRect?)` and `ICompositor.Scale(int logicalPx)` so application clients draw safely inside arbitrary window client bounds without bleeding over titlebars or desktop chrome, and scale crisply across `1280x720`, `1920x1080`, `2560x1440`, and `3840x2160`.
*   **G4 — Desktop & Taskbar Integration Without Coupling**: Extend `DesktopView` solely through `Contracts.UI` (`IAppRegistry`, `IWindowManager`) so the Start Menu lists registered apps dynamically and the Taskbar renders clickable running/minimized window buttons alongside the Start button and system tray.
*   **G5 — Built-In Settings Application**: Implement `src/Apps/Settings/` with a left navigation rail and four interactive pages backed by existing Phase 1 contracts (`IDisplayModeController`, `IRegistryService`, `IAssetService`, `ITimeService`, `IAccountService`, `ISessionManager`), including live Display mode switching and Desktop/Lock background refresh without returning to `PreOs`.

## Non-Goals (Deferred Beyond Wave 1)

*   File Explorer, System Monitor, and Graphical Terminal apps (planned as Phase 2 Wave 2 once the Window Manager and Settings baseline lands cleanly).
*   Arbitrary window border/corner drag-resizing (Phase 2 Wave 1 provides draggable titlebars, minimize, maximize/restore, and close; edge resizing is left clean for a follow-up increment).
*   Multi-monitor desktop spanning or virtual desktops.
*   Ring-3 user-mode processes, MMU address-space isolation, syscall dispatch tables, or dynamic loading of external `.yapp`/`.exe`/ELF binaries (Phases 3–4).
*   Right-click desktop context menus or desktop shortcut icons.

--------------------------------------------------------------------------------

## Architecture & Layer Extensions

Phase 2 extends the acyclic dependency DAG from [ADR-0001](../../../architecture/adr/0001-layered-kernel-architecture.md) and formalizes app isolation in [ADR-0002](../../../architecture/adr/0002-window-manager-and-app-isolation.md):

```text
Layer 4 (Composition Root)
  src/Boot/                 [BootCoordinator, KernelServices -> registers AppRegistry]
      |       |         |
      v       v         v
Layer 3D (Isolated Built-In Apps — Contracts-only)
  src/Apps/Settings/        [SettingsAppDescriptor, SettingsClient, SettingsPages]
      |
      | (depends ONLY on Contracts.*)
      v
Layer 3C (Session Orchestrator)
  src/UI/Host/              [UiSessionHost -> composes Desktop + WindowManager]
      |           |
      |           +---> src/UI/WindowManager/   (z-order, focus, chrome, drag)
      |           +---> src/UI/Desktop/         (Start Menu + Taskbar via Contracts.UI)
      v
  src/UI/Core/              [SharedCompositor (+SetClipRect, +Scale), InputRouter, LayoutPrimitives]
      |
      v
Layer 0–2B (Contracts, Kernel, PreOs, OS)
```

### Updated Edge Rules (`tools/VerifyArchitecture.ps1`)

| Source Layer / Module | Permitted Internal Imports (`yggdrasilKernel.*`) | Strictly Forbidden Edges |
| --- | --- | --- |
| `UI.WindowManager` | `Contracts.*`, `UI.Core`, `UI.WindowManager` | `UI.Desktop`, `UI.LockScreen`, `UI.LoginScreen`, `UI.Host`, `Apps.*`, `PreOs`, concrete `OS.*`, `Boot` |
| `UI.Desktop` | `Contracts.*`, `UI.Core`, `UI.Desktop` | `UI.WindowManager`, `Apps.*`, `UI.LockScreen`, `UI.LoginScreen`, `UI.Host`, `PreOs`, concrete `OS.*`, `Boot` |
| `UI.Host` | `Contracts.*`, `UI.Core`, `UI.{LockScreen,LoginScreen,Desktop,WindowManager}` | `Apps.*` (uses `IAppRegistry`), `PreOs`, concrete `OS.*`, `Boot` |
| `Apps.<Name>` | `Contracts.*`, `Apps.<Name>` (own app folder only) | All other `Apps.*`, all `UI.*` (including `UI.Core`), `Kernel.*`, `PreOs.*`, concrete `OS.*`, `Boot.*` |
| `Boot` | All layers (`Contracts`, `Kernel`, `PreOs`, `OS`, `UI`, `Apps`) | Circular upward references from lower layers |

--------------------------------------------------------------------------------

## Contract Additions (`src/Contracts/UI/UiContracts.cs`)

### 1. Compositor Clipping & Scaling Extensions

Extend `ICompositor` with:

```csharp
int ScalePercent { get; }
int Scale(int logicalPx);
void SetClipRect(UiRect? clipRect);
```

- `SetClipRect(UiRect? clipRect)` constrains all primitive writes (`FillRect`, `DrawRectOutline`, `FillCircle`, `DrawArgbImage`, `DrawScaledArgbImage`, `DrawText`) to the intersection of the compositor surface, the active clip rectangle (when non-null), and the current dirty pass bounds. Clearing with `SetClipRect(null)` restores full-surface drawing.
- `ScalePercent` exposes the active `UiScaling` factor (`85..250`, e.g., `200` at `2560x1440`), and `Scale(int logicalPx)` converts 96-DPI design units into framebuffer pixels cleanly so `Apps.*` never reference `UI.Core.LayoutPrimitives`.

### 2. Window & App Descriptors (`src/Contracts/UI/`)

Introduce a dedicated pure-C# contract file `src/Contracts/UI/WindowContracts.cs` containing:

- `WindowState`: `Normal`, `Minimized`, `Maximized`
- `WindowFlags` (`[Flags]`): `None`, `Resizable`, `Singleton`
- `WindowSnapshot`: `int WindowId`, `string AppId`, `string Title`, `UiRect Bounds`, `UiRect ClientBounds`, `WindowState State`, `bool IsFocused`
- `IWindowHost`:
  - `int WindowId { get; }`
  - `void Invalidate();`
  - `void SetTitle(string title);`
  - `void RequestClose();`
  - `void RequestDisplayRefresh();` (triggers `DisplayModeController` + `SharedCompositor.BindDisplay()` live mode re-evaluation on next frame)
  - `void RequestDesktopBackgroundRefresh();` (signals `DesktopView` and `Compositor` to reload wallpaper/color from `OsRegistry`/`IAssetService`)
- `IWindowClient`:
  - `void OnOpen(IWindowHost host, UiRect initialClientBounds);`
  - `void OnClose();`
  - `void OnResized(UiRect newClientBounds);`
  - `void Update(UiInputSnapshot input, DateTime localNow, bool isFocused);`
  - `void Render(ICompositor compositor, UiRect clientBounds, bool isFocused);`
- `IAppDescriptor`:
  - `string AppId { get; }`
  - `string DisplayName { get; }`
  - `string Category { get; }`
  - `bool AllowMultipleInstances { get; }`
  - `int DefaultWidth { get; }` (logical 96-DPI width)
  - `int DefaultHeight { get; }` (logical 96-DPI height)
  - `IWindowClient CreateClient();`
- `IAppRegistry`:
  - `void Register(IAppDescriptor descriptor);`
  - `IReadOnlyList<IAppDescriptor> GetAll();`
  - `bool TryGet(string appId, out IAppDescriptor? descriptor);`
- `IWindowManager`:
  - `bool HasOpenWindows { get; }`
  - `int? FocusedWindowId { get; }`
  - `IReadOnlyList<WindowSnapshot> GetWindows();` (stable taskbar/creation order)
  - `void SetWorkArea(UiRect workArea);`
  - `int OpenApp(IAppDescriptor descriptor);` (focuses existing instance when `!descriptor.AllowMultipleInstances`)
  - `bool CloseWindow(int windowId);`
  - `bool FocusWindow(int windowId);`
  - `bool ToggleMinimize(int windowId);`
  - `bool ToggleMaximize(int windowId);`
  - `void ClearFocus();`
  - `void CloseAll();`
  - `void RequestDisplayRefresh();` / `bool ConsumeDisplayRefreshRequest();`
  - `void RequestBackgroundRefresh();` / `bool ConsumeBackgroundRefreshRequest();`
  - `bool Update(UiInputSnapshot input, DateTime localNow);` (returns `true` if pointer/key input was consumed by a window)
  - `void Render(ICompositor compositor);`

--------------------------------------------------------------------------------

## Window Manager Behavior (`src/UI/WindowManager/`)

- **Window Stacking & Z-Order**: Maintains both creation order (for stable taskbar button positions) and z-order list (`0` = bottom, `Count - 1` = top-most active window). Focusing or restoring a minimized window moves it to the top of the z-order.
- **Window Chrome Geometry** (scaled proportionally via `ICompositor.Scale`):
  - Titlebar height: `34` logical px (`68px` at `2560x1440`, `>= 14px` crisp TrueType title text).
  - Chrome buttons (top-right): **Minimize (`_`)**, **Maximize/Restore (`[]`)**, **Close (`X`)**, each `44x34` logical px with hover state (`Close` highlights in `#E81123`).
  - `1px`–`2px` window border (`#0078D7` when focused, `#5A5A5A` when unfocused), clean light/dark client background.
- **Titlebar Dragging & Work-Area Clamping**:
  - Pressing left mouse on the non-button titlebar area initiates a drag (if `Maximized`, restores to `Normal` bounds centered under cursor first or begins drag cleanly).
  - While dragging, old window bounds and new window bounds are invalidated via `ICompositor.Invalidate(...)` so the shared backbuffer only repaints exposed wallpaper and moved pixels.
  - Window Y is clamped to `[workArea.Y, workArea.Bottom - titlebarHeight]`; X is clamped so at least `80` logical px remains inside the horizontal work area.
- **Maximize / Minimize**:
  - `Maximize` saves `NormalBounds` and expands cleanly to `workArea` (`0, 0, screenWidth, taskbarY`).
  - `Minimize` hides the window from rendering and hit-testing without destroying its `IWindowClient` state; clicking its taskbar button or re-launching a singleton app restores and focuses it.

--------------------------------------------------------------------------------

## Desktop, Taskbar & Session Host Integration

### `UiSessionHost` Event & Render Ordering (`src/UI/Host/UiSessionHost.cs`)

1. **Before `Update`**: Check `DesktopView` vs `WindowManager` work area (`new UiRect(0, 0, compositor.Width, DesktopLayout.Compute(...).TaskbarRect.Y)`). If screen dimensions changed, update `_windowManager.SetWorkArea(...)`.
2. **Input Routing on Desktop Screen**:
   - Let `DesktopView.Update(...)` handle **Start Menu** (when open) and **Taskbar** hits first (Start button, Taskbar window strip clicks, tray area). If a Start Menu app item is clicked, `DesktopView` invokes `_windowManager.OpenApp(descriptor)` and closes the Start Menu.
   - If the Start Menu is open and the user clicks outside it into the work area, `DesktopView` dismisses the Start Menu and consumes that click.
   - Otherwise, forward input in the work area (`input.MouseY < taskbarY`) to `_windowManager.Update(input, localNow)`:
     - Keyboard input (`input.Keys`) routes strictly to the focused, non-minimized top window (or `DesktopView` Win-key handling when `Alt`/`Win` triggers Start).
     - Clicking empty wallpaper clears window focus (`_windowManager.ClearFocus()`).
3. **Render Ordering**:
   - `DesktopView.RenderDesktopLayer(compositor)` (wallpaper or solid background covering `DirtyBounds` outside/behind windows)
   - `_windowManager.Render(compositor)` (visible windows back-to-front; each window clips client drawing via `SetClipRect(clientBounds)` and resets to `null`)
   - `DesktopView.RenderChromeOverlay(compositor)` (Taskbar, running-window buttons, clock/date tray, and open Start Menu overlay so taskbar/Start Menu stay above maximized windows)
4. **Live Display / Background Refresh**:
   - When `_windowManager.ConsumeDisplayRefreshRequest()` returns `true`, `UiSessionHost` calls `_onDisplayRefresh?.Invoke()` (bound in `KernelServices` to `_displayModeController.EnterGraphicalMode()` + `_compositor.BindDisplay()` + `_inputService.ConfigureBounds(...)`), updates `_windowManager.SetWorkArea(...)`, and invalidates all.
   - When `_windowManager.ConsumeBackgroundRefreshRequest()` returns `true`, `DesktopView` reloads desktop background assets via `IAssetService` and invalidates all.
5. **Session Lifecycle**:
   - **Lock (`UiTransitionIntent.ShowLock`)**: Keeps open windows alive in `_windowManager` (suspends rendering/input while `LockScreen` or `LoginScreen` is active; resumes on unlock).
   - **Sign Out (`ShowLogin` from Desktop)**, **Return to PreOs (`ReturnToPreOs`)**, and **Shutdown (`Shutdown`)**: Calls `_windowManager.CloseAll()` cleanly.

--------------------------------------------------------------------------------

## Built-In Settings Application (`src/Apps/Settings/`)

`SettingsAppDescriptor` registers under `AppId = "yggdrasil.settings"`, `DisplayName = "Settings"`, `Category = "System"`, `AllowMultipleInstances = false`, `DefaultWidth = 900`, `DefaultHeight = 580`.

### Layout & Pages

Left sidebar navigation (`220` logical px wide, crisp hover/active accent indicator `#0078D7`) + scrollable/paged right detail pane:

1. **Display**:
   - Shows active display driver (`VmwareSvgaDriver` or firmware GOP), current mode (`WxHxBPP`), and runtime switching status.
   - Mode selector list (up to 8 visible rows with Up/Down paging controls) backed by `IDisplayModeController.GetAvailableResolutions()`, plus **Apply** and **Reset to Auto** buttons.
   - When `SupportsModeSwitching == true`, **Apply** calls `TrySelectResolution`, persists `HKLM\System\Display\Width` & `Height` via `IRegistryService.Save()`, and calls `host.RequestDisplayRefresh()` for immediate live resize. When firmware-only (`VBoxVGA` / QEMU `VGA`), **Apply** is disabled with an informational banner (`Enable VMSVGA in VirtualBox or pass -Width/-Height to run.ps1`).
2. **Personalization**:
   - Target selector: **Desktop** vs **Lock Screen**.
   - Mode toggle: **Image** (staged/configured path, plus **Use Windows Default** button) vs **Solid Color**.
   - Curated 8-swatch Windows 10 color palette (`#005A9E`, `#0078D7`, `#1B1B2F`, `#107C10`, `#744DA9`, `#B4009E`, `#D83B01`, `#2D2D30`).
   - Persists to `HKLM\System\Desktop\*` or `HKLM\System\LockScreen\*`, invalidates `IAssetService` cache on Desktop changes, and calls `host.RequestDesktopBackgroundRefresh()`.
3. **Time & Language**:
   - Displays live local clock (`HH:mm:ss` / `yyyy-MM-dd`) and active timezone name/offset from `ITimeService`.
   - Paged timezone list from `ITimeService.GetAvailableTimeZones()` with Previous/Next page buttons and **Apply Timezone** persistence.
4. **Accounts**:
   - Shows current logged-in account (`ISessionManager.CurrentAccount`: username and `PrivilegeLevel`) and full list from `IAccountService.ListAccounts()`.
   - Inline form inputs (clean focusable **Username** and **Password** text boxes reusing simple keyboard routing) to **Create Account**, **Set/Clear Password**, and **Delete Account** (blocking deletion of `SYSTEM` or the currently active account).

--------------------------------------------------------------------------------

## Verification Plan

1. **Architecture & Boundary Check**: Run `.\tools\VerifyArchitecture.ps1` after extending it for `UI.WindowManager` and `Apps.<Name>`, verifying `0` violations.
2. **Host Unit Tests (`dotnet test`)**:
   - `SharedCompositor` / clipping geometry and `DisplayResolution` checks.
   - `WindowManager` pure-logic tests (z-order promotion, singleton focus, minimize/restore, maximize/restore bounds against taskbar work area, titlebar drag clamping, `CloseAll` lifecycle).
   - `SettingsClient` state/action tests using in-memory `IRegistryService` / `IAccountService` / `ITimeService` / `IDisplayModeController` doubles.
3. **Kernel Build**: Run `cosmos build` cleanly (`0` errors).
4. **Docs Check**: Run `Docs/src/SUMMARY.md` link/orphan validation (`Missing: 0`, `Orphans: 0`).
5. **QEMU Functional Verification**:
   - Boot ISO under WHPX (`-cpu qemu64`) and VMSVGA (`-device vmware-svga,vgamem_mb=64`) headlessly to confirm clean boot and zero kernel regressions.
   - Interactive user smoke check in QEMU / VirtualBox: `Start -> Settings`, drag window, minimize/restore via taskbar button, maximize/restore, switch display resolution live under VMSVGA, change desktop color/wallpaper, change timezone, lock & unlock preserving Settings window, sign out closing windows.
