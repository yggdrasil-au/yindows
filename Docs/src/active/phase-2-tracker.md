# Phase 2 Milestone Tracker

* **Status:** Completed / Phase 2 Wave 3
* **Scope:** Modular Window Manager, `Settings`, `File Explorer` (actions & preview), `System Monitor`, and `Graphical Terminal`
* **Reference Spec:** [Phase 2 Formal Design Specification](../specs/egm/phase-2/design-spec.md)

Phase 2 builds overlapping, focusable windows and the first contract-isolated built-in application (`src/Apps/Settings/`) on top of Phase 1's 5-layer architecture and shared compositor.

## Milestone Summary

| Milestone | Scope | Key Deliverables | Primary Verification Gate |
| --- | --- | --- | --- |
| **P2-M0** | Governance & Window Contracts | `ADR-0002`; extend `tools/VerifyArchitecture.ps1` with `UI.WindowManager` and strict Contracts-only `Apps.<Name>` rules; add `WindowContracts.cs` (`IWindowManager`, `IWindowClient`, `IWindowHost`, `IAppDescriptor`, `IAppRegistry`) and `ICompositor` clipping/scaling members | `VerifyArchitecture.ps1` exits `0`; solution builds cleanly |
| **P2-M1** | Compositor Clipping & Scaling | Implement `SharedCompositor.SetClipRect(UiRect?)` clamping across primitives/text/blits and `ScalePercent` / `Scale(int)` backed by `UiScaling` | `dotnet test` passes clipping & scaling assertions |
| **P2-M2** | Standalone `UI.WindowManager` | Implement `src/UI/WindowManager/` (`WindowManagerService`, chrome renderer, z-order stacking, focus management, minimize/maximize/restore, clamped titlebar dragging, dirty-rect tracking) | `dotnet test` passes z-order, drag-clamping, minimize/maximize, and `CloseAll` tests |
| **P2-M3** | Desktop, Taskbar & Host Integration | Dynamic `IAppRegistry` Start Menu list and running-window Taskbar strip in `DesktopView`; layered `RenderDesktopLayer` / `WindowManager` / `RenderChromeOverlay` ordering and live display/background refresh wiring in `UiSessionHost` & `KernelServices` | `VerifyArchitecture.ps1` confirms `UI.Desktop` has zero imports of `UI.WindowManager` or `Apps.*` |
| **P2-M4** | Isolated `Settings` App (`Wave 1`) | Implement `src/Apps/Settings/` (**Display** live VMSVGA switching & registry save, **Personalization** desktop/lock color & wallpaper, **Time & Language** timezone picker, **Accounts** user CRUD) + interactive form focus & tests | `dotnet test` passes Settings state/controller unit tests; `cosmos build` succeeds |
| **P2-M5** | Documentation Sync & End-to-End Check | Update `Docs/src/current/` (`ui-shell`, `os-services`, `preos`) and `Docs/src/architecture/`, validate `SUMMARY.md` links/orphans, run headless WHPX/VMSVGA probes + interactive GUI session verification | `VerifyArchitecture.ps1`, `dotnet test`, `cosmos build`, `Docs` check, and QEMU boot probes all pass |

## Phase 2 Wave 2 Milestones (Completed & Verified)

| Area | Key Deliverables | Verification State |
| --- | --- | --- |
| **Time & Clock Format** | 12-hour default clock (`AM/PM`) + `Use24HourClock` registry persistence across timezone changes; `Settings -> Time & Language` 12h/24h toggles | Verified (`dotnet test` + interactive QEMU) |
| **Accounts & Integrated UAC** | `UAC-Only` (`IsInteractive = false`) admin accounts hidden from `LoginScreen`; Standard user self-password change + integrated **Elevate (UAC)** / **Drop UAC** in `Settings` | Verified (`dotnet test` + interactive QEMU) |
| **Window Resizing & Min Bounds** | Draggable edges and bottom-right corner in `WindowManagerService`, live DPI rescaling on work-area/resolution changes, and per-app `IAppDescriptor.MinWidth` / `MinHeight` (`680x460` Settings, `620x420` File Explorer) | Verified (`dotnet test` + interactive QEMU) |
| **EDID & Framebuffer Telemetry** | Limine EDID 1.4 (`EdidParser`), bus/driver path, `IHardwareCursor`, color bitmasks, framebuffer stride/MiB in `DisplayModeController` & `Settings -> Display` | Verified in QEMU (`QEMU Monitor [RHT] Native: 2560x1440@75Hz`) |
| **Settings Responsive Layout & Banners** | `SetClipRect` sidebar/content clipping, responsive footer button rows above reserved status area, immediate banner clear on page switch, and 5-second auto-expiry | Verified (`dotnet test` + interactive QEMU) |
| **Isolated `File Explorer`** | Contracts-only `src/Apps/FileExplorer/` with dark Fluent UI (`This PC` drive cards, `Locations` sidebar, Back/Forward/Up/Reload, Address Bar, Sort, List/Grid views, `IExecutableDispatcher` inspection) | Verified (`dotnet test` + interactive QEMU) |
| **O(1) Drive-Space & Caching** | `Fat32SpaceParser` (2-sector FAT32 BPB/FSInfo read), `SystemVolumeService` RAM cache (`TryGetCachedDriveSpace` / `RequestDriveSpaceScan`) + `AlarmManager` fallback, and fast `DiskSpaceQuery` (`df`/`space`) | Verified in File Explorer (`dotnet test` + interactive QEMU); PreOS `df` updated & ready |

## Phase 2 Wave 3 Milestones (Core Shell Apps)

| Area | Key Deliverables | Verification State |
| --- | --- | --- |
| **`IFileSystemService` Move & Folder Delete** | Added `MoveFile` and `DeleteDirectory` contracts backed by `YFile.Move` and `YDirectory.Delete` | Verified (`dotnet test` + `cosmos build`) |
| **`File Explorer` Actions & Preview** | Added inline **New Dir**, **Rename** (files), and **Delete** prompt bar with read-only drive protection, pane clipping, and built-in scrollable **Text File Preview** (`<= 64 KiB`) alongside `IExecutableDispatcher` binary inspection | Verified (`Phase2Wave3AppsTests`) |
| **`System Monitor` App** | Added Contracts-only `src/Apps/SystemMonitor/` (`Overview`, `Windows` focus/min/close, `Storage` cached volume bars, and filtered `Kernel Log` viewer) registered in `KernelServices` | Verified (`VerifyArchitecture.ps1` + `Phase2Wave3AppsTests`) |
| **`Graphical Terminal` -> `PowerShell`** | Added Contracts-only `src/Apps/Terminal/` (`PowerShell`) powered by the new shared [Yggdrasil PowerShell 7 Engine](../current/powershell.md) (`src/OS/PowerShell/`), plus PreOS `os pwsh` mode | Verified (`VerifyArchitecture.ps1` + `PowerShellEngineTests` + `Phase2Wave3AppsTests`) |

## Verification Criteria (Phase 2 Wave 3)

1. **Architecture & Tests**: `.\tools\VerifyArchitecture.ps1` (`51` files, `0` violations), `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj` (`61/61` passed), `cosmos build` (`output-x64\yggdrasilKernel.iso`).
2. **Documentation Hygiene**: Zero broken links and zero orphan `.md` files in `Docs/src/SUMMARY.md`.
3. **Interactive & Headless Verification**:
   - **Settings**: Edge/corner resize respects `680x460` minimum without button/sidebar/banner overlap; status banners clear on page switch and expire after 5 seconds; EDID, wallpaper, clock/timezone, and UAC elevation verified interactively.
   - **File Explorer**: Opens `This PC` immediately with zero freeze, lists drives/capacities, browses directories/files smoothly, and reuses RAM-cached drive metrics on revisits.
