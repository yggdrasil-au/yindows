# Phase 2 Milestone Tracker

* **Status:** Completed / Phase 2 Wave 4
* **Scope:** Modular Window Manager, `Settings`, `File Explorer`, `System Monitor`, `PowerShell 7`, Live Boot & Bootable GPT Installer, Multi-Target Boot Manager, and Shell Polish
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

## Phase 2 Wave 4 Milestones (Live Boot, Bootable GPT Installer & Shell Polish)

| Area | Key Deliverables | Verification State |
| --- | --- | --- |
| **Live Boot & Desktop Installer** | `BootEnvironmentService` Live/Installed detection, `EmbeddedLiveAssetProvider`, and Desktop-only `Install Yggdrasil OS` 4-step wizard (`src/Apps/Installer/`, omitted from Start Menu) | Verified (`InstallerTests` + interactive QEMU/VirtualBox) |
| **4-Partition GPT & Limine Deployment** | Windows 10-style GPT layout (`ESP` + `BIOS Boot` + `Yggdrasil Meta` + `Data C:\`), Limine BIOS (`limine-bios-hdd.bin`) + UEFI staging, and `FatFileSystemType(partition).TryFormat` fix | Verified (`DriveLetterAndBootloaderTests` + interactive QEMU/VirtualBox) |
| **Centralized `.metaDisk` & Booted `C:\`** | Booted OS volume always claims `C:\` with collision backup-letter aliasing persisted in OS-drive `.metaDisk`, plus `os drives` / `diskmanager meta` commands | Verified (`DriveLetterAndBootloaderTests` + interactive QEMU/VirtualBox) |
| **Multi-Target Boot Manager** | CLI (`BootMenuController`) and full-screen GUI (`BootMenuView`, `os boot`) prioritizing Installed OS over Live CD with external OS preview entries | Verified (`BootTargetSelectionTests` + interactive QEMU/VirtualBox) |
| **Start Icon Color Fix & Redesigned Start Menu** | Fixed 32-bit overflow in `FallbackAssets.SampleBilinearPremultiplied` (`long` intermediates), raised staged `start_logo.png` to `64x64`, enlarged Start Menu to `560x430` logical px with vector app icons, and moved 6 quick-access actions (`Lock`, `Sign Out`, `Boot Menu`, `Return to PreOs`, `Restart`, `Shutdown`) into a bottom icon bar with floating hover tooltips | Verified (`ExecutionAndLayoutTests` + QEMU WHPX probe + VirtualBox reboot confirmed) |
| **Multi-Region Damage & Live Backgrounds (Phase 2.5 UX)** | `DirtyRegionTracker` (`8` disjoint regions, `16px` merge, `65%` collapse) in `SharedCompositor`, unified `LiveBackgroundController` + `LiveBackgroundEngine` (Tier 1 procedural `aurora`/`ocean`/`cosmos`, Tier 2 circadian `solar` + `manifest.txt` crossfade, Tier 3 `YBG1` RGB565/RLE loops, `0.9s` ramp-up, `1.8s` `SettleOnUnlock`, maximized-window occlusion pause), single-pass bilinear upscale + Login scrim tint, and `Settings -> Personalization` / `os wallpaper` controls | Verified (`UxImprovementsTests`, `VerifyArchitecture.ps1`, `cosmos build`, QEMU WHPX probe) |
| **Editing UX, Context Menus, Shortcuts & Encrypted Clipboard/Vault (Phase 2.6)** | `TextEditState` (caret/word-jump/selection/undo/redo/password-mask safety), pure managed `HkdfSha256` & RFC 8439 `ChaCha20Poly1305`, `HardwareEntropyProvider` CTR-DRBG, `UserVaultService` (`# YVLT01` A/B wrapped DEK, Lock/SignOut zeroization), `ClipboardService` (encrypted text/files/TTL secrets + `Win+V` history), `ContextMenuOverlay`, `InputRouter` `Win+<Key>` chords, `WindowManagerService` snapping/`Alt+Tab`/`Win+D`, and File Explorer Copy/Cut/Paste | Verified (`DesktopUxAndEncryptionTests`, `VerifyArchitecture.ps1`, `cosmos build`, QEMU WHPX probe) |
| **Input Fixes, Key Debugger, Per-User Wallpaper & `diskmgmt.msc` (Phase 2.7)** | Fixed non-sticky `Win` key chord window in `InputRouter` + `UiSessionHost` (`Win+Tab`, `Ctrl+Shift+Esc`, `Alt+Tab`, `Alt+F4`), normalized PS/2 scroll direction to Windows standard (`InputRouter` & `ShellLineEditor`), blue selection highlights & caret bars in `Settings` and `File Explorer`, `KeyDebugLogService` + `Key Debugger` (104-key ANSI visual + side-by-side logs with independent Clear buttons), per-user Desktop wallpaper (`HKCU\<AccountId>\Desktop\*`) vs. global Lock Screen, `560x490` 2x3 Start Menu, staged `C:\Windows\System32\diskmgmt.msc`, pure `MscConsoleParser` (11 MMC BinaryStorage blobs), and `Disk Management` app with logarithmic disk-capacity/region scaling, selectable unallocated spaces, and independent pane scrolling | Verified (`VerifyArchitecture.ps1`, `dotnet test`, `cosmos build`, QEMU WHPX probe) |

## Verification Criteria (Phase 2 Wave 4)

1. **Architecture & Tests**: `.\tools\VerifyArchitecture.ps1` (`78` files, `0` violations), `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj` (`92/92` passed), `cosmos build` (`output-x64\yggdrasilKernel.iso`).
2. **Documentation Hygiene**: Zero broken links and zero orphan `.md` files in `Docs/src/SUMMARY.md`.
3. **Interactive & Headless Verification**:
   - **Settings**: Edge/corner resize respects `680x460` minimum without button/sidebar/banner overlap; status banners clear on page switch and expire after 5 seconds; EDID, wallpaper, clock/timezone, and UAC elevation verified interactively.
   - **File Explorer**: Opens `This PC` immediately with zero freeze, lists drives/capacities, browses directories/files smoothly, protects `.metaDisk`/OS files, and reuses RAM-cached drive metrics on revisits.
   - **Start Menu & Power Actions**: Crisp blue Windows logo PNG, full app titles visible without clipping, bottom 6-icon bar tooltips clean on hover, `Boot Menu` returns cleanly to Boot Manager, and `Restart` reboots cleanly in VirtualBox (`run.ps1` passes `-no-reboot` to QEMU by default).
