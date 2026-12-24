# Graphical Shell and Compositor

* **Status:** Current / Phase 2 Wave 3
* **Scope:** Layer 3 software compositor, input routing, isolated UI screens, `UI.WindowManager`, and contract-isolated `Apps`
* **Primary Source Paths:** `src/UI/Core/`, `src/UI/LockScreen/`, `src/UI/LoginScreen/`, `src/UI/Desktop/`, `src/UI/WindowManager/`, `src/UI/Host/`, `src/Apps/Settings/`, `src/Apps/FileExplorer/`, `src/Apps/SystemMonitor/`, `src/Apps/Terminal/`, `src/Apps/Installer/`

`src/UI/` implements the Windows 10-style graphical shell on top of `Contracts`, `Kernel`, and `OS` interfaces, while `src/Apps/` hosts built-in GUI applications strictly isolated behind `Contracts.*`.

## Shared Compositor and Memory Budget (`src/UI/Core/`)

Inside QEMU/VirtualBox (`1280x720` through `3840x2160` EDID or VMSVGA modes), `SharedCompositor` (`ICompositor`) keeps graphical allocations bounded:

- **One hardware `Canvas`**: Acquired once per mode via `DisplayModeController` (`Canvas.GetFullScreen()`) and rebound cleanly when VMSVGA resolution changes.
- **One shared off-screen virtual `Canvas`**: `Width * Height * 4` bytes (`~7.91 MiB` at `1080p`, `~14.1 MiB` at `1440p`) backing buffer accessed directly via `int[] GetBuffer()`.
- **One active pre-baked wallpaper buffer**: Decoded/scaled once per background switch (`AssetService` caches decoded PNGs up to `3840x2160`).
- **One cached `TrueTypeFont`**: `segoeui.ttf` when available on disk (calibrated at load using `'H'` advance so glyph proportions match standard Windows DPI sizing), falling back to `PCScreenFont.DefaultFont`.
- **Clipping, DPI Scaling & Bilinear Filtering (`SetClipRect`, `Scale`, `SetScaleOverride`)**: Window clients draw inside client-bounds clip rectangles (`SetClipRect(UiRect?)` with overhang/descender-safe margin restore and pooled scratch buffer) and scale cleanly via `UiScaling`:
  - `Auto` uses EDID physical PPI when reported (e.g., `2560x1440` at `65x36 cm` → `100%`) or ergonomic resolution tiers (`≤1920x1200 → 100%`, `≤2560x1600 → 125%`, `≤3200x2000 → 150%`, `>3200 → 175%`).
  - Users can customize scale live (`Auto`, `100%`, `125%`, `150%`, `175%`, `200%`) via `HKLM\System\Display\ScalePercent` even on firmware-managed adapters.
  - Wallpapers use aspect-preserving centered cover scaling with integer bilinear filtering; cursors and scaled UI bitmaps use premultiplied-alpha integer bilinear filtering.

Rendering uses dirty-rectangle invalidation (`Invalidate(Rect)` / `InvalidateAll()`), skips `canvas.Display()` when clean, paces idle loops with `TimerManager.Wait(16)`, composites the scaled cursor with bounds-clamped save-under restore, and measures strings dynamically so layouts stay crisp across `segoeui.ttf` and `PCScreenFont`.

## Isolated UI Screens & Window Manager (`IUiScreen`, `IWindowManager`)

`LockScreenView`, `LoginScreenView`, `DesktopView`, and `WindowManagerService` have zero compile-time references to one another. `UiSessionHost` (`src/UI/Host/UiSessionHost.cs`) coordinates active screen transitions, drains input queues between screens, preserves open windows across `Lock`, and calls `WindowManager.CloseAll()` on `Sign Out`, `Return to PreOs`, and `Shutdown`:

- **`LockScreenView`**: Displays Lock wallpaper or solid `#004275`, bottom-left time (`12-hour` by default or `24-hour` via `ITimeService.Use24HourClock`) and invariant date (`dddd, MMMM d`), and dismisses to `LoginScreen` on any keypress or left click.
- **`LoginScreenView`**: Displays darkened Lock wallpaper or solid background, bottom-left persisted account list (pre-selecting `SYSTEM`), centered user badge with either a direct `"Sign in"` button (for passwordless accounts) or a masked password box (`•`, `Backspace`, `Enter`, Caps Lock indicator, inline error), and bottom-right `Return to PreOs` and `Shutdown` controls.
- **`DesktopView` & `WindowManagerService`**: Displays Desktop wallpaper or solid `#005A9E`, **Desktop Shortcut Icons** filtered via `IAppDescriptor.ShowOnDesktop` (rendered behind open windows with single-click selection, `Enter` key when unfocused, or double-click launch), layered open/focused windows (draggable titlebars, draggable borders/corners for live resizing respecting per-app `IAppDescriptor.MinWidth`/`MinHeight`, `Minimize`/`Maximize`/`Close` chrome buttons, automatic rescaling on live resolution switches), a bottom taskbar (`Start` button, icon-only running-window tiles (`46x42` logical px centered vector icons per `AppId`) for focusing/minimizing, and a live `hh:mm:ss` + `DD/MM/YYYY` local time/date tray), and a Start menu populated dynamically with apps where `IAppDescriptor.ShowInStartMenu == true` (displaying a `LIVE` badge when booted from Live ISO media) alongside `Lock`, `Sign Out`, `Return to PreOs`, and `Shutdown`.

## Built-In Apps (`src/Apps/`)

- **`Settings` (`src/Apps/Settings/`)**: Registered via `SettingsAppDescriptor` (`880x560` default, `680x460` minimum) in `KernelServices` and isolated strictly to `Contracts.*`. Layouts adapt responsively inside a clipped content pane, and page status banners auto-clear after 5 seconds or when switching pages. Provides four categories:
  - **Display**: Rich hardware & EDID telemetry (driver, PCI/firmware bus path, HW cursor capability, color bitmasks, framebuffer stride/MiB, decoded Limine EDID monitor name/manufacturer/native mode/physical size), live-applied **Scale and layout** presets (`Auto`, `100%`, `125%`, `150%`, `175%`, `200%`, persisted at `HKLM\System\Display\ScalePercent`), available resolution picker, registry save (`HKLM\System\Display\Width` & `Height`), and live VMSVGA resize + compositor rebind.
  - **Personalization**: Desktop/Lock Screen default wallpaper or curated solid accent colors with immediate live desktop refresh.
  - **Time & Language**: Live local clock (`12-Hour` default / `24-Hour` toggle persisted via `HKLM\System\Time\Use24HourClock` and preserved across timezone changes), active timezone, and paged Windows timezone picker.
  - **Accounts**: Account list (`Standard`/`Admin`, `Login`/`UAC-Only`), create local/UAC-only users, toggle role & login eligibility, integrated session-scoped **Elevate (UAC)** / **Drop UAC** for Standard sessions using an `Admin` or `UAC-Only` account's credentials, update password (`Standard` users may change only their own password until elevated), and protected deletion (blocking `SYSTEM` and active account removal).
- **`File Explorer` (`src/Apps/FileExplorer/`)**: Registered via `FileExplorerAppDescriptor` (`960x600` default, `620x420` minimum) in `KernelServices` and isolated strictly to `Contracts.*`. Dark Fluent interface modeled after `A:\FileExplorer\Main` featuring:
  - **Locations Sidebar & `This PC`**: Lists mounted drives (`C:\`, `D:\`, `E:\`) with read-only tags and total/used capacity bars. Volume capacity is queried via O(1) FAT32 BPB/FSInfo parsing (`Fat32SpaceParser`) and cached in RAM by `SystemVolumeService` (with `AlarmManager` asynchronous fallback when FSInfo is unavailable), preventing UI or PreOS shell freezes on large volumes; `Reload` triggers a background refresh while normal navigation reuses cached capacity.
  - **Directory & Metadata Browser + File Actions**: Back / Forward / Up / Reload history, editable Address Bar, Sort (`Name`, `Size`, `Type`), List Detail & Grid views, scroll wheel + paging, keyboard shortcuts (`Enter`, `Backspace`, `F2`, `Delete`), inline **New Dir** / **Rename** (files) / **Delete** prompt bar (enforcing read-only drive protection plus `"System File"` labeling and Rename/Delete protection for `.metaDisk` and OS config/account registry files), `IExecutableDispatcher` binary header inspection, and an integrated scrollable **Text File Preview** pane for text files up to `64 KiB`.
- **`System Monitor` (`src/Apps/SystemMonitor/`)**: Registered via `SystemMonitorAppDescriptor` (`860x540` default, `640x420` minimum) and isolated strictly to `Contracts.*`. Provides four live auto-refreshing views:
  - **Overview**: Session uptime, UTC clock, signed-in account, Live vs. Installed boot mode & embedded backup count (`IBootEnvironmentService`), display & EDID summary, `OsRegistry` status, open window count, mounted drives, and kernel log usage.
  - **Windows**: Live `IWindowManager` window list with focus, minimize/restore, and close actions.
  - **Storage**: Mounted drive read/write flags and RAM-cached usage bars with explicit **Refresh Space**.
  - **Kernel Log**: Live `512`-entry `IKernelLog` viewer with severity filters (`All`, `Info+`, `Warn+`, `Error`), auto-follow toggle, and scrolling.
- **`PowerShell` (`src/Apps/Terminal/`)**: Registered via `TerminalAppDescriptor` (`DisplayName = "PowerShell"`, `860x520` default, `560x360` minimum, multiple instances allowed) and isolated strictly to `Contracts.*` (`IPowerShellEngine` / `IPowerShellSession`). Hosts the shared [Yggdrasil PowerShell 7 Engine](./powershell.md) (`PS C:\>` prompt, object pipelines, `Format-Table`/`Format-List`, `HKLM:\` Registry navigation, `Up`/`Down` command history, scrollback, and `Clear`/`PgUp`/`PgDn` controls).
- **`Install Yggdrasil OS` (`src/Apps/Installer/`)**: Registered via `InstallerAppDescriptor` (`740x540` default, `580x420` minimum, `ShowInStartMenu = false`, `ShowOnDesktop = IsLiveBootMedia`) and isolated strictly to `Contracts.*` (`IOsInstallerService`, `IBootEnvironmentService`, `ITimeService`, `IPowerService`). Presents the Desktop-only Live Boot icon shortcut and 4-step interactive installation wizard. See [Live Boot & OS Installer](../concepts/live-boot-and-installer.md).
