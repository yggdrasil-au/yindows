# YggdrasilOS Modular Foundation, Minimal Windows 10 Visual Shell & mdBook Documentation

* **Author:** samarixum
* **Date:** 2026-12-12
* **Status:** Published RFC (Ready for Formal Design)

## Reviewer Status

| Reviewer | Status |
| --- | --- |
| `egm-design` | completed |
| `egm-codebase-details` | completed |
| `egm-zoom-out` | completed |
| `egm-comprehension` | completed |
| `egm-implementation-readiness` | completed |
| `egm-structural` | completed |
| `egm-inventive-catalyst` | completed |

## Overview

YggdrasilOS is a .NET 10 Cosmos Gen 3 kernel (NativeAOT, Ring-0 single address space, x64/ARM64, `1920x1080x32` Limine framebuffer). Today it provides a hybrid Windows/Unix/NT FAT-backed VFS (`YindowsIO`), a Ring-0 maintenance shell (`PreOsShell` and `DiskManagerCli`), a generated Windows timezone catalog (`TimeZones`), and a static-class desktop prototype (`PreOs/Desktop/WindowManager.cs`).

This initiative establishes three linked Phase 1 deliverables and one long-term architectural baseline:

1. **Modular, Windows-centered (non-Windows-bound) internal foundation**: Break current static singleton coupling and `Kernel -> PreOs.Shell` upward dependencies using an acyclic layered architecture, a reflection-free composition root, an independent `PreOs` recovery/maintenance layer with a 10-second auto-boot countdown menu, and an OS-level persistent Registry/config store (backing timezone, wallpaper/color settings, and local user accounts).
2. **Minimal Windows 10 visual shell built from separate components**: Replace the monolithic desktop prototype with independent `LockScreen`, `LoginScreen` (persisted local accounts defaulting to `SYSTEM`), and `Desktop` (wallpaper image or solid color, taskbar, Start button with Lock / Sign Out / Return to PreOs / Shutdown + placeholder apps area, and clock/date tray) components that never reference each other and communicate only through narrow display/input/session contracts.
3. **Execution-layer placeholder contracts and full `mdBook` documentation (`Docs/`)**: Add Phase 1 executable-format detection and pluggable OS personality dispatch contracts (without foreign binary execution yet), and create a `mdBook`-compatible `Docs/` site separating as-built code, active work, stable architecture/contracts, EGM specs, and future designs (native installer manifest ownership/dependency tracking and sandboxed foreign-OS compatibility layers).

## Analysis

### 1. Immediate Codebase Discrepancies Found Before New Work

The codebase audit uncovered six concrete bugs and coupling hazards in the repository today:

- **Wrong ISO path in `run.ps1`**: `yggdrasilKernel.csproj` writes `Build\output-x64\yggdrasilKernel.iso`, while `run.ps1` launches QEMU against `A:\ReactOs\yggdrasilOS\output-x64\yggdrasilKernel.iso` (missing `Build\`) and hardcodes machine-specific absolute paths.
- **Upward `Kernel -> PreOs.Shell` coupling & framebuffer corruption**: `Kernel.cs` (5 sites) and `YindowsIO.cs` (12 sites) call `ShellOutput.WriteLine` directly, which writes to `KernelConsole` on the same Limine framebuffer owned by `Canvas.GetFullScreen()`. Background `AlarmManager` tasks (`DiskSpaceQuery`) can also corrupt graphical pixels.
- **Zero serial telemetry across boot, storage, and GUI**: `run.ps1` attaches `-serial stdio`, yet only `DiskSpaceQuery` writes to `Cosmos.Kernel.System.Diagnostics.Log`. Multiple catch blocks swallow exceptions silently instead of logging as required by `Style.md`.
- **Host asset build targets break portability and hardcode `PreOs.Desktop`**: `yggdrasilKernel.csproj` hard-fails if `$(WINDIR)\System32\@WLOGO_96x96.png` is missing or on non-Windows hosts, silently skips `CursorAsset.g.cs` (breaking C# compilation), and both extraction scripts emit `namespace yggdrasilKernel.PreOs.Desktop;`.
- **Desynchronized UI hitboxes and static state leaks**: `WindowManager.cs` renders a 60px taskbar and 300px Start menu while `MouseHandler.cs` hit-tests `screenHeight - 40` and `screenHeight - 340`. `DrawCursor` lacks screen-edge bounds clamping. `Kernel.cs` only transitions one way (`PreOsShell -> Yindows`) and `Stop()` does not invoke `Cosmos.Kernel.System.Power.Shutdown()`.
- **Directory listing heap hazard**: `PreOsShell.ListDirectory` calls `YFile.ReadAllBytes(file).Length` just to display file sizes, which will load multi-megabyte wallpapers and `segoeui.ttf` into Ring-0 RAM whenever `dir` runs.

### 2. Core Contradictions & Inventive (TRIZ) Resolutions

#### Contradiction A: Windows-Centered Internals vs. Universal Drop-In Executable Formats
- **Conflict**: Baking Windows concepts (drive letters, Win32 semantics, PE structures, Registry) directly into core kernel primitives locks out Linux ELF or native formats; abstracting everything away prematurely produces generic dead weight.
- **Resolution (Segmentation + Intermediary + Inversion)**: Keep a minimal OS-agnostic Core Executive (VFS streams, time, logging, display surface leases, input events, storage blocks) and layer Windows semantics as the default OS personality on top. An `ExecutableDispatcher` accepts pluggable format handlers (`IExecutableFormatHandler` / `IOsPersonality`) that probe magic headers and route to personality adapters.
- **Secondary Trade-off**: One extra interface indirection on native calls; requires guarding against speculative syscall/MMU abstractions before Ring-3 isolation exists.
- **Ideal Final Result**: Core kernel code has zero knowledge of PE, ELF, or Win32; adding a new executable personality requires zero changes to existing kernel or UI code.

#### Contradiction B: Separate UI Components & Clean Text/GUI Mode Switching Inside Ring-0 Single Binary
- **Conflict**: Enforcing strict separation between `PreOs`, `LockScreen`, `LoginScreen`, and `Desktop` (never a monolithic `explorer.exe`) while running inside one Ring-0 NativeAOT binary sharing a single `1920x1080x32` framebuffer (~7.91 MiB).
- **Resolution (Intermediary + Cheap Dispensables + Inversion)**: A thin `DisplayAndSessionHost` exclusively owns `Canvas.GetFullScreen()`, input queues, and transitions (`BootMenu -> PreOs <-> LockScreen <-> LoginScreen <-> Desktop -> Shutdown`). Each UI screen is an isolated, mutually unaware `IUiScreen` created/torn down on transition, receiving only revocable surface/input leases and emitting typed `SessionTransitionIntent` values. `PreOs` console text lives in a small logical line/ring buffer rather than an 8.3 MiB pixel backup: entering GUI detaches the console pixel sink (keeping serial + ring buffer active), and returning to `PreOs` revokes the GUI lease and re-renders the console text buffer.
- **Secondary Trade-off**: Managed exceptions can be isolated at the host boundary, but hard Ring-0 pointer faults remain uncontained until Ring-3 MMU isolation exists.
- **Ideal Final Result**: `PreOs`, `LockScreen`, `LoginScreen`, and `Desktop` share zero direct references and already match the message/lease boundaries needed for future process separation.

#### Contradiction C: Authentic Win10 Assets & 1080p Software Rendering vs. Clean Builds & 512 MiB RAM
- **Conflict**: Decoding 1080p wallpapers, rasterizing `segoeui.ttf`, and redrawing 2.07 million pixels per frame in CPU software rendering inside 512 MiB QEMU RAM will stall input and trigger OOM/GC pauses; embedding large Win10 assets in `.g.cs` bloats compilation and breaks builds without host Windows files.
- **Resolution (Extraction + Preliminary Action + Beforehand Cushioning)**:
  - Keep host Windows 10 assets out of the ELF binary and Git; stage them to a Windows-like disk layout via a host staging script (pre-converting JPEG wallpapers to 1920x1080 PNG and `.cur` to 32x32 RGBA PNG).
  - Use **one single shared off-screen compositor backbuffer** (`new Canvas(w, h)` with `int[] GetBuffer()`, ~8 MiB) owned by the compositor—never one full-screen canvas per screen. Pre-bake the active wallpaper into a single screen-matched buffer once on load, pace frames (`TimerManager.Wait`), skip `canvas.Display()` when nothing changed, and update only dirty regions (clock rect once per second, Start panel on toggle, 32x32 cursor save-under patch).
  - Embed tiny procedural/minimal built-in fallbacks (solid color background, `PCScreenFont.DefaultFont`, geometric cursor and Start icon) so `cosmos build` always succeeds offline on any host and boots cleanly even on a blank or missing `C:` disk.
- **Secondary Trade-off**: ~10–12 MiB resident RAM for the shared compositor backbuffer, active pre-baked wallpaper, and cached `TrueTypeFont` glyph bitmaps; fallback font metrics differ from `segoeui.ttf`, requiring dynamic text measurement everywhere.
- **Ideal Final Result**: Fast offline builds with zero host asset lock-in; automatic Win10 visual parity at memcpy-bound software speeds whenever staged assets are present on disk.

#### Contradiction D: Ownership/Dependency-Tracked Uninstall vs. FAT32 Limitations & Phase 1 Scope
- **Conflict**: Tracking file/registry ownership and dependencies across uninstalls on non-journaled FAT32 causes write-amplification if updated on every read/write, and auto-deleting files merely "exclusively accessed" by a foreign app risks destroying personal user documents.
- **Resolution (Inversion + Segmentation)**:
  - For native apps (future installer design in `Docs/`): invert runtime mutation tracking into **immutable declarative per-package manifests** written once at install/uninstall, building an O(1) reverse-dependency graph in RAM at boot/uninstall. Only declared dependencies block deletion.
  - For foreign-OS apps (future compatibility design in `Docs/`): confine foreign apps to **sandboxed compatibility prefixes** (isolated directory subtree + private hive overlay). Post-uninstall leftover cleanup applies strictly to files created inside the app's sandbox overlay—never external user documents merely opened by the app.
  - For Phase 1 Registry & Account persistence on non-journaled FAT32: use an **A/B dual-file generation protocol** (`*.a` / `*.b` with magic header, schema version, monotonic sequence number, and CRC32—mirroring `YVolumeManager`'s proven dual-slot pattern) so QEMU kills mid-write never corrupt accounts or lock out login.
- **Secondary Trade-off**: Write-coalesced Registry changes have a narrow crash window before explicit flush; real foreign-OS sandboxing and ACL enforcement require future VFS-overlay and Ring-3 syscall boundaries (explicitly documented as prerequisites).

### 3. Prioritized Risks & Skeptical Architect Challenges

| Severity | Finding | Concrete Mitigation / Decision Needed |
| --- | --- | --- |
| **Blocker** | **Terminology collision ("Registry")**: Three different things share the name—`YVolumeManager`'s raw drive-letter table (`YVMETA01`), the proposed in-memory service locator, and the persistent OS Configuration Registry. | Name them distinctly: `VolumeMetadataStore` (existing v3 raw table, untouched), `KernelServices` (typed compile-time composition root, zero reflection), and `OsRegistry` (persistent OS config store). |
| **Blocker** | **NativeAOT/ILC traps**: `System.Security.Cryptography` (`SHA256`, `PBKDF2`, `RandomNumberGenerator`) and reflection-based `System.Text.Json` / dynamic DI risk linker or runtime failures in Cosmos Gen 3 bare metal. | Use a pure managed C# SHA-256 + PBKDF2 implementation (~120 LOC), a zero-reflection custom text/TLV serializer for `OsRegistry` (inspectable via PreOs `cat`), and explicit compile-time service wiring. |
| **Blocker** | **Backward compatibility & migration**: `TimeZoneSettings.cs` stores `C:\System\Settings\timezone.txt`, and `YVolumeManager` owns the v3 `YVMETA01` partition. | Keep `YVMETA01` / `/.metaDisk` strictly untouched. Perform a one-time import of `C:\System\Settings\timezone.txt` into `OsRegistry` on first boot, then route both PreOs and GUI through `OsRegistry`. |
| **Blocker** | **Host asset injection into partitioned `Fat.C.img`**: Windows cannot mount raw partitioned `.img` files without elevation/third-party tools; `.cur` and `.jpg` require conversion to `.png`. | Author must pick provisioning mechanism: (A) a secondary FAT seed disk mounted in QEMU that the OS imports into `C:\` on first boot, or (B) a host-side staging + FAT image writer tool (`mtools` / WSL `mount_imgs.sh` / managed injector). |
| **Blocker** | **Skeptical Architect (YAGNI) pushback on Phase 1 scope**: `egm-zoom-out` challenged (1) shipping PE/ELF placeholder contracts in Phase 1 code before Ring-3 exists, (2) splitting Lock and Login into two separate screens when there are no apps/ACLs yet, and (3) a 10-second boot countdown slowing down QEMU edit-build-run iteration. | Surface explicitly to author before `/egm-draft`: keep separate Lock + Login and minimal honest PE/ELF header-inspection contracts (matching author's stated goal) while adopting `egm-zoom-out`'s simplifications where they reduce bloat (typed `KernelServices` instead of dynamic DI, human-readable text `OsRegistry` inspectable in PreOs, Enter key to skip 10s countdown immediately). |
| **Major** | **Undefined Lock/Login UX & Phase 1 management surface**: First-boot `SYSTEM` password policy (empty password vs default), Lock vs Sign Out semantics, Recovery/Shutdown buttons on Lock/Login screens, and how users create accounts or change wallpaper without built-in GUI apps. | Define explicit state machine (`BootMenu -> LockScreen <-> LoginScreen <-> Desktop`), expose PreOs `os user` / `os reg` / `os wallpaper` / `os inspect` CLI commands as the Phase 1 management surface, and put Power + Return-to-PreOs actions on Login Screen too. |
| **Major** | **Keyboard queue leakage & key-down-only input**: Cosmos `KeyboardManager.TryReadKey` queues presses only (no key-up). Pressing Enter/Space on Lock Screen can leak into Login Screen. | Drain keyboard event queue and reset mouse edge/scroll state on every screen and mode transition (`BootMenu`, `PreOs`, `Lock`, `Login`, `Desktop`). |
| **Major** | **Single-project architecture erosion**: `yggdrasilKernel.csproj` compiles all `src\**\*.cs` into one assembly with no compiler-enforced boundaries; folder vs namespace drift already exists. | Standardize `Folder == File-Scoped Namespace` across `src/{Contracts,Kernel,PreOs,OS,UI,Boot}` and add a lightweight build-time `tools/VerifyArchitecture.ps1` DAG check. |
| **Major** | **Zero automated tests**: Pure logic (Registry serializer, A/B recovery, SHA-256/PBKDF2, PE/ELF header bounds checks, UI layout hit-testing) cannot run under `dotnet test` against `Cosmos.Sdk`. | Link pure-logic files into a standard `net10.0` host test project for `dotnet test`, plus structured QEMU `-serial stdio` boot/self-test markers. |

## Goals vs. Non-Goals

### In-Scope Goals (Phase 1 Implementation)

- **Toolchain & Core Cleanup (M0–M1)**: Fix `run.ps1` ISO path, remove mandatory host-asset build `<Error>`s, fix `PreOsShell.ListDirectory` RAM read bug, introduce acyclic `src/{Contracts,Kernel,PreOs,OS,UI,Boot}` layout with reflection-free `KernelServices`, and replace all `Kernel -> ShellOutput` calls with `IKernelLog` (always-on serial + ring buffer + PreOs-only console sink).
- **Pre-OS Boot Gate & Bidirectional Mode Handoff (M3)**: Independent `PreOs` recovery/maintenance layer with a wall-clock 10-second boot countdown menu (enter PreOs shell or auto-boot graphical OS, instant Enter to skip wait) and lossless `Graphical OS <-> PreOs` framebuffer/input handoff plus real `Power.Shutdown()` support.
- **OS-Level Registry & Local Accounts (M2)**: Crash-safe A/B dual-file text `OsRegistry` on `C:` (with in-memory fallback when diskless) backing timezone (migrated from `C:\System\Settings\timezone.txt`), desktop/lock wallpaper & color settings, and persisted local accounts (`AccountId`, `Username`, `PrivilegeLevel`, `IsInteractive`, managed PBKDF2 hash/salt) defaulting to `SYSTEM`, manageable via PreOs `os` CLI commands.
- **Host Asset Staging & Shared Compositor (M4)**: Windows-like disk layout on `C:` for converted Win10 assets (`segoeui.ttf`, 1920x1080 PNG wallpapers, 32x32 RGBA PNG cursor and Start logo) with unconditional compiled fallbacks, plus a single shared off-screen compositor backbuffer with dirty-rect updates, frame pacing, and unified render/hit-test geometry.
- **Separate Windows 10 Visual Components (M5)**: Independent `LockScreen`, `LoginScreen`, and `Desktop` screens (wallpaper/color, taskbar, Start button with Lock / Sign Out / Return to PreOs / Shutdown + static placeholder apps area, clock/date tray) with zero sibling references.
- **Execution-Layer Placeholders (M6)**: Bounds-safe binary header inspector (PE32, PE32+, ELF32, ELF64, native manifest placeholder) and pluggable `IOsPersonality` / `IExecutableDispatcher` contracts returning explicit structured Phase 1 stub diagnostics, verifiable via a PreOs `os inspect <path>` command.
- **mdBook `Docs/` Site (M7)**: Complete `Docs/book.toml`, `Docs/src/SUMMARY.md`, and 5-part structure (`current/`, `active/`, `architecture/` + ADRs, `concepts/`, `specs/egm/`) with mandatory status banners and `\{{#include ../../../Style.md}}` single-source-of-truth linking, including full conceptual design chapters for the future native installer/ownership/dependency model and sandboxed foreign-OS compatibility environments.

### Out-of-Scope Non-Goals (Phase 1)

- Executing user-mode Win32 `.exe`, Linux ELF, or third-party native application code.
- Ring-3 user-mode processes, MMU address-space isolation, syscall tables, or ACL enforcement.
- Desktop icons, desktop clicks (other than dismissing an open Start menu), desktop context menus, overlapping draggable application windows, or built-in GUI apps (File Explorer, Settings, Notepad, Terminal).
- Live runtime file/registry read-audit database or implemented native app installer / foreign-OS compatibility runtime (documented conceptually in `Docs/src/concepts/` only).
- Committing copyrighted Microsoft Windows 10 binary assets to Git.

## Alternatives Weighed

1. **Dynamic Reflection-Based Service Registry (`GetService<T>()` / DI container) vs. Explicit Typed `KernelServices` Composition Root**
   - *Weighed*: Dynamic runtime service registry vs. compile-time typed `KernelServices` container wiring interface contracts in `Boot/`.
   - *Trade-off*: Dynamic DI adds NativeAOT trimming hazards and turns missing-service bugs into runtime crashes without a runtime plugin ecosystem in Phase 1. **Proposed direction**: Explicit compile-time typed `KernelServices` holding interface references (preserves 100% component swapability with compile-time safety and zero reflection).
2. **Binary Windows-Style Registry Hives vs. Human-Readable Versioned Text `OsRegistry` with A/B CRC32 Files**
   - *Weighed*: Custom binary hive tree vs. plain-text structured key-value file stored via A/B dual-file generation (`*.a` / `*.b` with header + sequence + CRC32).
   - *Trade-off*: Binary hives are opaque during bare-metal debugging; versioned text files remain inspectable via PreOs `cat` while preserving hive/path semantics (`HKLM\...`, `HKCU\...`) and crash safety behind `IRegistryService`.
3. **Collapsing Lock + Login into One Screen (`egm-zoom-out` proposal) vs. Separate `LockScreen` and `LoginScreen` Components**
   - *Weighed*: Single combined gate screen reduces Phase 1 UI code, vs. separate `LockScreen` and `LoginScreen` components enforce the author's explicit anti-monolith visual architecture from day one.
   - *Status*: Author explicitly requested separate Lock Screen, Login Screen, and Desktop components; keeping them separate via thin `IUiScreen` modules avoids later untangling.
4. **Deferring All Execution Placeholders to `Docs/` Only (`egm-zoom-out`) vs. Minimal Honest Header-Detection & Personality Dispatch Contracts**
   - *Weighed*: Zero code in Phase 1 vs. a small, bounds-safe PE/ELF/native header detector + `IOsPersonality` stub registry exposed via `os inspect <path>`.
   - *Status*: Author explicitly requested placeholder segments for handling the execution layer; keeping them strictly to format detection + personality dispatch (without fabricating fake syscall/MMU abstractions) honors the goal without creating brittle dead weight.
5. **Embedding Large Win10 Wallpapers/Fonts in `.g.cs` vs. Disk-Staged Assets + Minimal Compiled Fallbacks**
   - *Weighed*: Extending current `ExtractCursor.ps1` `.g.cs` embedding to 1080p wallpapers and `segoeui.ttf` vs. staging converted PNG/TTF files to disk with tiny compiled fallbacks.
   - *Trade-off*: Embedding 1080p bitmaps in `.g.cs` bloats ELF size by ~8 MiB per image and breaks non-Windows/offline builds. Disk-staged assets with unconditional minimal fallbacks solve both problems.
6. **Tracking Every Runtime File Read to Block Uninstall vs. Declarative Native Package Manifests + Sandboxed Foreign Overlays (Future Architecture in `Docs/`)**
   - *Weighed*: Runtime read-pinning on FAT32 vs. immutable native package manifests + isolated foreign-OS sandbox overlays.
   - *Trade-off*: Runtime read-pinning causes FAT write-amplification and allows non-dependent readers (or foreign apps opening user documents) to corrupt uninstall behavior. Resolved with author: only declared native dependencies block deletion, and foreign leftover cleanup applies only to sandbox-owned files.
7. **Secondary FAT Seed Disk (`Build/assets.seed.img`) vs. Direct Host-Side FAT Injection into `Fat.C.img`**
   - *Weighed*: Generating a small secondary FAT seed disk attached via `run.ps1` that YggdrasilOS copies into `C:\Windows\...` when missing vs. directly mutating the partitioned `Fat.C.img` from the host using WSL/`mtools`/elevated mounts.
   - *Trade-off*: Direct host mutation requires elevation, WSL, or external binaries and breaks whenever `Fat.C.img` is wiped via `DiskManager`. **Selected (best long-term approach)**: Secondary FAT seed disk built without admin rights or external dependencies; mirrors OS install media, auto-repopulates after disk wipes, and degrades safely to embedded fallbacks when absent.

## Key Decisions & Staging for Next Steps

### Settled Decisions
- **Canonical Disk Root Layout**: Use `C:\Windows\...` for host-extracted Windows 10 assets (`C:\Windows\Fonts\segoeui.ttf`, `C:\Windows\Web\Wallpaper\Windows\img0.png`, `C:\Windows\Web\Screen\img100.png`, `C:\Windows\Cursors\aero_arrow.png`, `C:\Windows\System32\start_logo.png`) and `C:\Yindows\...` for YggdrasilOS-native files (`C:\Yindows\Config\system.reg.a`/`.b`, `C:\Yindows\Config\accounts.reg.a`/`.b`, future `C:\Yindows\Packages\`, `C:\Yindows\Compat\...`). Keep `YVolumeManager`'s v3 `YVMETA01` metadata partition untouched and perform a one-time migration from legacy `C:\System\Settings\timezone.txt` into `OsRegistry`.
- **Host Win10 Asset Provisioning**: Use a secondary FAT seed disk (`Build/assets.seed.img`) built by a zero-admin host staging tool and attached via `run.ps1`; on boot, if `C:\Windows\...` is missing those assets, YggdrasilOS copies them automatically. Embedded fallbacks keep clean/offline builds bootable without the seed disk.
- **Pre-OS Boot Gate & Session Flow**: Keep `PreOs` independent with a 10-second wall-clock boot countdown menu (enter PreOs shell or auto-boot graphical OS; Enter skips wait). Auto-boot always lands on `LockScreen` first (`BootMenu -> LockScreen -> LoginScreen -> Desktop`).
- **Default `SYSTEM` Account**: Local accounts are persisted in `OsRegistry` / `accounts.reg` using pure managed SHA-256/PBKDF2; the default `SYSTEM` account starts with an empty password (click Sign in or press Enter) until a password is set via PreOs `os user passwd SYSTEM`.
- **Strict Layered Modularity & Simplifications**: Acyclic `Contracts -> Kernel -> PreOs | OS -> UI.Core -> UI.{LockScreen,LoginScreen,Desktop} -> UI.Host -> Boot` DAG with zero sibling UI references, zero `Kernel -> PreOs` dependencies, compile-time typed `KernelServices` (zero reflection), human-readable versioned text `OsRegistry` (A/B dual-file with CRC32), separate `LockScreen` / `LoginScreen` / `Desktop` components, and minimal honest Phase 1 PE/ELF/native header-inspection & `IOsPersonality` dispatch contracts.
- **Shared Compositor & Fallbacks**: One shared off-screen compositor backbuffer with dirty-region updates, frame pacing, unified render/hit-test geometry, and bounds-clamped cursor.
- **Foreign-App Uninstall Guardrail (Future `Docs/` Design)**: Native apps declare file/registry dependencies in immutable package manifests (only declared dependencies block deletion); foreign-OS apps run in sandboxed prefixes under `C:\Yindows\Compat\...` and leftover cleanup applies strictly to files created inside the sandbox overlay, never external user documents.
- **Target Architecture**: Primary target is x64 (`cosmos build`); keep `src/` architecture-neutral so ARM64 (`dotnet build -r linux-arm64`) remains viable as a secondary target.
- **Documentation (`Docs/`)**: Full 5-part `mdBook` site (`Docs/book.toml`, `Docs/src/SUMMARY.md`, `build-dir = "../Build/docs"`, `create-missing = false`).

### Recommended Implementation Staging (For `/egm-draft` & Subsequent Parallel Execution)
- **M0**: Fix `run.ps1` ISO path, remove host-asset `<Error>` hard-fails, fix `PreOsShell.ListDirectory` RAM bug, verify Cosmos 3.0.89 APIs (`TrueTypeFont`, `Png`, `Power.Shutdown()`, `Canvas` re-entry).
- **M1**: Establish `Contracts/` + `Boot/KernelServices` + `IKernelLog` (serial + ring buffer + PreOs sink), decouple `Kernel.cs` and `YindowsIO.cs` from `ShellOutput`, add `tools/VerifyArchitecture.ps1`.
- **M2**: Implement A/B crash-safe `OsRegistry`, one-time `timezone.txt` migration, managed PBKDF2 `IAccountService` (default `SYSTEM`), and PreOs `os reg` / `os user` / `os wallpaper` / `os timezone` commands + host unit tests.
- **M3**: Implement 10-second wall-clock PreOs boot countdown menu + `DisplayAndSessionHost` cleanly handing off framebuffer and input queues between `PreOs` and Graphical OS.
- **M4**: Implement host Win10 asset staging/conversion pipeline + `IAssetService` with unconditional compiled fallbacks.
- **M5**: Implement shared off-screen compositor (dirty rects, frame pacing, unified layout/hit-test geometry, clamped cursor) and isolated `LockScreen`, `LoginScreen`, and `Desktop` screens; retire `src/PreOs/Desktop/`.
- **M6**: Implement bounds-safe PE32/PE32+/ELF32/ELF64/native format detector + `IOsPersonality` dispatch contracts + PreOs `os inspect <path>` + host unit tests.
- **M7**: Build the 5-part `mdBook` `Docs/` site (`current/`, `active/`, `architecture/`, `concepts/`, `specs/egm/`).
