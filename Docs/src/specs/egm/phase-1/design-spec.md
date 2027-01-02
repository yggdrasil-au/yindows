# YggdrasilOS Phase 1: Modular Core Foundation, Minimal Windows 10 Visual Shell & mdBook Documentation

*   **Author:** samarixum
*   **Status:** Proposed
*   **Date:** 2026-12-12

--------------------------------------------------------------------------------

## Overview

YggdrasilOS is a .NET 10 Cosmos Gen 3 kernel (NativeAOT, Ring-0 single address space, x64 primary target with architecture-neutral C# source for ARM64 viability, `1920x1080x32` Limine framebuffer). The repository currently contains a hybrid Windows/Unix/NT FAT-backed VFS (`YindowsIO`), a Ring-0 maintenance shell (`PreOsShell` and `DiskManagerCli`), a compiled Windows timezone catalog (`TimeZones`), and an experimental static-class graphical desktop (`src/PreOs/Desktop/WindowManager.cs`).

Phase 1 establishes a modular, Windows-centered (not Windows-bound) internal foundation, replaces the monolithic desktop prototype with separate Lock Screen, Login Screen, and minimal Windows 10 Desktop components, adds a crash-safe OS-level Registry and persisted local account store (defaulting to `SYSTEM`), introduces placeholder executable-format detection and OS personality dispatch contracts, and initializes a structured `mdBook` documentation site (`Docs/`).

## The Problem

Four structural problems in the current codebase block YggdrasilOS from scaling toward a Windows 10-style graphical OS with modular, universal executable-format support:

1.  **Direct static coupling and inverted layer dependencies**: Core subsystems (`YVolumeManager`, `YPath`, `WindowManager`, `MouseHandler`, `TimeZones`, `ShellOutput`) are `static` classes calling each other directly. `Kernel.cs` and `YindowsIO.cs` call `PreOs.Shell.ShellOutput.WriteLine` directly (17 call sites), which writes to `KernelConsole` on the same Limine framebuffer claimed by `Canvas.GetFullScreen()`. The graphical desktop also lives inside `src/PreOs/Desktop/`, preventing `PreOs` from remaining an independent recovery layer.
2.  **Monolithic graphical prototype with rendering and state defects**: `WindowManager.cs` combines boot splash, desktop background, taskbar, Start menu, cursor blitting, and clock rendering in one static class with an unthrottled full-screen redraw loop (`~7.91 MiB` per `1920x1080x32` frame inside a `512 MiB` QEMU guest). Its layout constants have already drifted from `MouseHandler.cs` (`taskbarHeight = 60` vs. `screenHeight - 40`), `DrawCursor` lacks bounds clamping, there is no return path from graphical mode back to `PreOs`, and `Kernel.Stop()` does not invoke `Cosmos.Kernel.System.Power.Shutdown()`.
3.  **Fragile configuration, host-locked asset builds, and missing observability**: `TimeZoneSettings.cs` truncates `C:\System\Settings\timezone.txt` in place on non-journaled FAT32 (risking 0-byte corruption on power loss). `yggdrasilKernel.csproj` hard-fails builds on non-Windows hosts or when host Windows files are missing, while `run.ps1` boots a stale ISO path (`output-x64\` instead of `Build\output-x64\`) and `PreOsShell.ListDirectory` reads every file's entire contents into RAM (`YFile.ReadAllBytes(...).Length`) just to print file sizes. Meanwhile, QEMU attaches `-serial stdio`, yet almost no kernel or GUI events write to serial diagnostics.
4.  **No architectural seam for multi-OS executable support or documentation governance**: There is no boundary separating OS-agnostic kernel primitives from Windows-specific conventions or future Linux/native executable formats, and no `Docs/` structure distinguishing implemented behavior from long-term concepts (native installer ownership/dependency tracking and sandboxed foreign-OS compatibility environments).

## Goals

*   **G1 — Toolchain & Existing Defect Remediation**: Fix `run.ps1` to launch `Build\output-x64\yggdrasilKernel.iso` using relative/resolved paths, remove mandatory host-asset `<Error>` build targets from `yggdrasilKernel.csproj`, fix `PreOsShell.ListDirectory` to query file lengths without loading file bytes into RAM, and preserve `cosmos build` passing on x64 (with architecture-neutral `src/` for ARM64 viability).
*   **G2 — Acyclic Modular Layering & Diagnostics**: Reorganize `src/` into strict acyclic layers (`Contracts`, `Kernel`, `PreOs`, `OS`, `UI`, `Boot`) with folder-to-namespace parity, a reflection-free compile-time typed `KernelServices` composition root, an automated architecture boundary check, and a central `IKernelLog` service writing structured diagnostics to Cosmos serial (`Log.WriteString`), an in-memory ring buffer, and an optional `PreOs`-only console sink (zero `Kernel -> PreOs` imports).
*   **G3 — Independent `PreOs` & 10-Second Boot Countdown**: Keep `PreOs` independent of `OS` and `UI` (bootable even when `C:` is unmounted or wiped). Present an in-kernel wall-clock 10-second boot menu allowing immediate entry into `PreOsShell`, immediate GUI boot on `Enter`, or automatic graphical boot on timeout, with lossless bidirectional transitions (`PreOs <-> Graphical OS`) that drain input queues and restore `KernelConsole` without corrupting framebuffer pixels.
*   **G4 — Crash-Safe `OsRegistry` & Persisted Local Accounts**: Implement a human-readable, versioned text `OsRegistry` stored under `C:\Yindows\Config\` using an A/B dual-file generation protocol with CRC32 verification (plus volatile in-memory fallback when no disk is mounted). Migrate legacy `C:\System\Settings\timezone.txt` once on first boot without touching `YVolumeManager`'s v3 `YVMETA01` metadata partition. Persist local user accounts (`AccountId`, `Username`, `PrivilegeLevel`, `IsInteractive`, pure managed C# SHA-256/PBKDF2 hash and salt) defaulting to an interactive `SYSTEM` account with an empty initial password, manageable via `PreOs` CLI commands (`os reg`, `os user`, `os wallpaper`, `os timezone`).
*   **G5 — Host Win10 Asset Provisioning & Shared Software Compositor**: Store host-extracted Windows 10 assets under `C:\Windows\...` (`Fonts\segoeui.ttf`, `Web\Wallpaper\Windows\img0.png`, `Web\Screen\img100.png`, `Cursors\aero_arrow.png`, `System32\start_logo.png`) via a zero-admin host staging tool generating a secondary FAT seed disk (`Build\assets.seed.img`) that YggdrasilOS auto-copies into `C:\Windows\` when missing, while shipping unconditional embedded fallbacks so clean/offline builds always boot. Render all graphical screens through one shared off-screen compositor backbuffer (`new Canvas(w, h)`) with dirty-region updates, frame pacing, bounds-clamped cursor, and unified render/hit-test geometry.
*   **G6 — Separate Minimal Windows 10 Visual Components**: Implement `LockScreen`, `LoginScreen`, and `Desktop` as independent `IUiScreen` modules with zero direct references to each other. `LockScreen` shows wallpaper/solid color and large time/date and dismisses to `LoginScreen`; `LoginScreen` authenticates persisted accounts (defaulting to `SYSTEM`) and offers recovery/power actions; `Desktop` renders wallpaper or solid color, taskbar, Start button (opening a minimal Start panel with `Lock`, `Sign Out`, `Return to PreOs`, `Shutdown`, and a static placeholder apps area), and a local-time/date system tray.
*   **G7 — Honest Phase 1 Execution-Layer Placeholders**: Implement bounds-safe binary format detection (PE32, PE32+, ELF32, ELF64, and a Yggdrasil native manifest placeholder) and pluggable `IOsPersonality` / `IExecutableDispatcher` contracts returning explicit structured Phase 1 stub results (without executing foreign code), verifiable via `PreOs` `os inspect <path>` and host unit tests.
*   **G8 — Complete 5-Part `mdBook` `Docs/` Site**: Populate `Docs/` (`current/`, `active/`, `architecture/` + ADRs, `concepts/`, `specs/egm/`) with mandatory status banners, single-source-of-truth `\{{#include ../../../Style.md}}` linking, and full conceptual architecture chapters for the future native installer (manifest ownership and dependency-protected uninstall) and sandboxed foreign-OS compatibility environments (`C:\Yindows\Compat\...`).

## Non-Goals

*   Executing user-mode Windows `.exe`, Linux ELF, or third-party native application binaries.
*   Implementing Ring-3 user-mode processes, MMU address-space isolation, syscall dispatch tables, or per-file/per-key ACL enforcement (`SYSTEM` holds all privileges in Phase 1).
*   Implementing desktop icons, desktop clicks (other than clicking outside an open Start menu to dismiss it), desktop context menus, overlapping draggable application windows, or built-in GUI apps (File Explorer, Settings, Notepad, Terminal).
*   Implementing a live runtime file/registry read-audit database, native app installer runtime, or foreign-OS compatibility sandbox runtime in Phase 1 code (documented conceptually under `Docs/src/concepts/` only).
*   Committing copyrighted Microsoft Windows 10 binary files (`.ttf`, `.jpg`, `.png`, `.cur`) to Git.
*   Modifying `YVolumeManager`'s v3 `YVMETA01` raw metadata partition or `/.metaDisk` on-disk schema.

## Open Questions

None. All Phase 1 architectural decisions (`LoginScreen` account picker + power controls, `OsRegistry` schema and `PreOs` CLI grammar, and single-partition MBR FAT32 seed disk layout) are resolved in the Technical Plan below.

## Critical User Journeys (CUJs)

### CUJ 1: Automatic Boot Through Lock Screen and `SYSTEM` Login to Desktop

*   **Given**: YggdrasilOS boots in QEMU (`run.ps1`) with `Fat.C.img` mounted (empty or existing) and no user key pressed during the boot countdown.
*   **When**: The 10-second wall-clock boot menu expires, the user presses a key or clicks on `LockScreen`, and clicks "Sign in" (or presses `Enter`) for the default passwordless `SYSTEM` account on `LoginScreen`.
*   **Then**: The kernel transitions `BootMenu -> LockScreen -> LoginScreen -> Desktop` without leaking the Lock dismissal key into `LoginScreen`. The desktop displays the configured wallpaper (or solid color fallback), taskbar, Start button, and local time/date tray; serial logs record each stage transition and asset resolution result.

### CUJ 2: Entering Independent `PreOs` Shell and Managing OS Settings

*   **Given**: YggdrasilOS is at the 10-second boot menu (or `C:` is unmounted/corrupt).
*   **When**: The user presses the `PreOs` key before timeout, runs `os timezone`, `os wallpaper`, `os user`, or `os reg` commands, and optionally starts the graphical OS via `os yindows`.
*   **Then**: `PreOsShell` runs with `KernelConsole` output and full `DiskManager` capability without depending on `UI` or concrete `OS` storage types. Valid setting changes persist to `C:\Yindows\Config\` via A/B CRC32 files and take effect upon launching the graphical OS; if `C:` is absent, `PreOs` remains usable and graphical mode falls back to volatile defaults.

### CUJ 3: Start Menu Actions (`Lock`, `Sign Out`, `Return to PreOs`, `Shutdown`)

*   **Given**: The user is signed into `Desktop` as `SYSTEM`.
*   **When**: The user clicks the Start button (or presses `LWin`/`RWin`), clicks outside the Start menu to dismiss it, re-opens Start, and exercises `Lock`, `Sign Out`, `Return to PreOs`, and `Shutdown`.
*   **Then**: Clicking outside closes the Start menu without triggering any desktop action. `Lock` transitions to `LockScreen` while keeping the active `UserSession`; `Sign Out` clears `UserSession` and returns to `LoginScreen`; `Return to PreOs` revokes the GUI display lease, drains input queues, clears/restores `KernelConsole`, and returns cleanly to `PreOsShell` (with re-entry via `os yindows` working repeatedly without leaks); `Shutdown` flushes dirty `OsRegistry` state and invokes `Cosmos.Kernel.System.Power.Shutdown()` with a safe halt screen fallback.

### CUJ 4: First-Boot Windows 10 Asset Seeding and Clean Offline Fallbacks

*   **Given**: Case A: `Build\assets.seed.img` (built from host Windows 10 assets without admin privileges) is attached alongside a fresh `Fat.C.img`. Case B: `Build\assets.seed.img` is omitted and `C:\Windows\` has no assets.
*   **When**: YggdrasilOS boots into the graphical OS.
*   **Then**: In Case A, the OS copies missing assets (`segoeui.ttf`, 1920x1080 `img0.png` / `img100.png`, 32x32 `aero_arrow.png`, `start_logo.png`) onto `C:\Windows\...` and renders them via `TrueTypeFont` and the shared compositor backbuffer. In Case B, the OS logs missing-asset diagnostics to serial and renders using unconditional compiled fallbacks (`PCScreenFont.DefaultFont`, solid desktop color, geometric cursor and Start icon) with zero crashes or build failures.

### CUJ 5: Crash-Safe Registry Recovery and Legacy Timezone Migration

*   **Given**: An existing `Fat.C.img` contains `C:\System\Settings\timezone.txt` (from an earlier YggdrasilOS version) and no `C:\Yindows\Config\system.reg.a`/`.b` files—or contains one truncated/corrupted `system.reg.a` alongside a valid `system.reg.b`.
*   **When**: YggdrasilOS boots.
*   **Then**: On legacy upgrade, the saved timezone ID is imported once into `OsRegistry` and reflected on both `LockScreen` and the taskbar clock. On single-slot corruption, `OsRegistry` rejects the invalid CRC32 slot, recovers automatically from the intact partner slot, logs the recovery to serial, and never locks out `SYSTEM` login.

### CUJ 6: Execution-Layer Placeholder Format Inspection

*   **Given**: Sample PE32, PE32+, ELF32, ELF64, Yggdrasil native placeholder, and truncated/malformed files exist on `C:`.
*   **When**: A developer runs `os inspect <path>` in `PreOs` (or unit tests invoke `IExecutableDispatcher`).
*   **Then**: The bounds-safe format detector identifies each binary format, architecture, and target `IOsPersonality` handler without throwing on truncated headers, returning an explicit structured Phase 1 stub diagnostic (`NotExecutedInPhase1`) proving the pluggable dispatch seam works.

### CUJ 7: Modular Build Verification and `mdBook` Documentation

*   **Given**: A contributor checks out the repository on Windows or another host without proprietary Windows 10 assets committed in Git.
*   **When**: They run `cosmos build`, host `dotnet test` (pure-logic test project), `tools/VerifyArchitecture.ps1`, and inspect `Docs/src/SUMMARY.md`.
*   **Then**: The kernel compiles cleanly, all pure-logic unit tests pass, zero forbidden layer imports exist, and `Docs/` cleanly separates implemented behavior (`current/`), active tracking (`active/`), contracts (`architecture/`), future installer/sandbox designs (`concepts/`), and EGM specs (`specs/egm/`) with zero broken `SUMMARY.md` links.

## Technical Plan (Architecture)

### 1. Acyclic Layered Architecture & Composition Root

All kernel and OS C# source under `src/` follows a strict 5-layer acyclic dependency graph with 1:1 folder-to-file-scoped-namespace parity (`src/<Layer>/<Subsystem>/Foo.cs` declares `namespace yggdrasilKernel.<Layer>.<Subsystem>;`). Because `Cosmos.Sdk` compiles `src\**\*.cs` into a single NativeAOT binary, `tools/VerifyArchitecture.ps1` enforces these import rules on every build.

```text
Layer 4 (Composition Root)
  src/Boot/           [BootCoordinator, KernelServices]
      |       |         |          |
      v       v         v          v
Layer 3 (Graphical Shell — isolated sibling screens)
  src/UI/Host/        [UiSessionHost]
      |
      +---> src/UI/LockScreen/   (no sibling refs)
      +---> src/UI/LoginScreen/  (no sibling refs)
      +---> src/UI/Desktop/      (no sibling refs)
      |
      v
  src/UI/Core/        [SharedCompositor, InputRouter, LayoutGeometry, FallbackAssets]
      |
      +----------------------------------------+
      v                                        v
Layer 2A (Independent Recovery)          Layer 2B (Headless OS Services)
  src/PreOs/                               src/OS/
    BootMenu/  Shell/  DiskManager/          Paths/  Registry/  Accounts/
      |                                      Session/ Time/ Assets/ Execution/
      |                                        |
      +-------------------+--------------------+
                          v
Layer 1 (Hardware, Storage, VFS, Diagnostics)
  src/Kernel/         [HAL/, Storage/, Vfs/, Diagnostics/, Display/]
                          |
                          v
Layer 0 (Zero-Dependency Contracts)
  src/Contracts/      [Boot/, Kernel/, OS/, UI/]
```

*   **Strict Forbidden Edges**:
    *   `Contracts` imports .NET BCL only.
    *   `Kernel` never imports `PreOs`, `OS`, `UI`, or `Boot`.
    *   `PreOs` never imports `OS` concrete classes, `UI`, or `Boot` (optional OS management commands receive `Contracts.OS` interfaces injected by `Boot/KernelServices`, so `PreOs` stays operational even if disks are unmounted or wiped).
    *   `OS` never imports `PreOs`, `UI`, or `Boot`.
    *   `UI.LockScreen`, `UI.LoginScreen`, and `UI.Desktop` never import one another, `UI.Host`, `PreOs`, or concrete `OS` implementations.
*   **NativeAOT Composition Root (`src/Boot/KernelServices.cs`)**: A plain, compile-time typed container holding interface properties (`IKernelLog`, `ISystemVolumeService`, `IRegistryService`, `IAccountService`, `ISessionManager`, `ITimeService`, `IAssetService`, `ICompositor`, `IInputService`, `IPowerService`, `IExecutableDispatcher`). No reflection, no dynamic `GetService<T>()` container, and no runtime assembly scanning.

### 2. Kernel Diagnostics (`IKernelLog`) & `ShellOutput` Decoupling

*   Replace all 17 direct `ShellOutput.WriteLine` calls in `Kernel.cs` and `YindowsIO.cs` with `IKernelLog`.
*   **Routing**:
    1.  **Always-on Serial Sink**: Emits `[HH:mm:ss][LEVEL][Source] message` to `Cosmos.Kernel.System.Diagnostics.Log.WriteString` (visible on QEMU `-serial stdio`).
    2.  **Bounded Ring Buffer**: Stores the last 512 structured log entries in memory so `PreOs` can inspect boot, storage, Registry, auth, and GUI diagnostics via `os klog`.
    3.  **Attachable Console Sink**: `PreOsConsoleLogSink` attaches only while `DisplayModeController` grants display ownership to `PreOsConsole`, and detaches immediately before graphical mode claims the framebuffer.
*   **Exception Logging (`Style.md`)**: Every `catch` block catches specific exception types where supported and logs via `IKernelLog.Error(source, message)` instead of swallowing exceptions silently.

### 3. Boot Gate, Display Ownership & Session State Machine

```text
  [Kernel.OnBoot()]
         |
         v
  [BootMenu (10s wall-clock countdown)]
     |                        |
  (P / Esc)             (Timeout or Enter)
     |                        |
     v                        v
  [PreOsShell] <----(ReturnToPreOs)----+
     |                                 |
  (os yindows)                         |
     |                                 |
     +-----> [UiSessionHost] ----------+
               |   ^      \
               v   |       \---> [Shutdown: Flush -> Power.Shutdown() -> Halt]
         [LockScreen]
            |    ^
    (Key/Click)  | (Lock from Desktop)
            v    |
         [LoginScreen] <---- (Sign Out from Desktop)
            |    \
      (Auth OK)   +--> (ReturnToPreOs / Shutdown controls)
            v
         [Desktop]
```

*   **Wall-Clock Boot Menu (`src/PreOs/BootMenu/BootMenuController.cs`)**: Runs in-kernel before entering `PreOsShell` or `UiSessionHost` (since `Bootloader/limine.conf` has `timeout: 0`). Measures elapsed seconds from `HardwareClock.GetCurrentTime()` (polling with `TimerManager.Wait(50)` when `TimerManager.IsInitialized`, otherwise non-blocking loop), redraws only when remaining seconds decrement, and accepts:
    *   `Enter` / `Spacebar`: immediately boot graphical OS (`LockScreen`).
    *   `P` / `Escape` / `F8`: cancel countdown and enter `PreOsShell`.
    *   Timeout (`0s`, configurable via `HKLM\Boot\TimeoutSeconds`, default `10`): boot graphical OS (`LockScreen`).
*   **Exclusive Display Ownership (`src/Kernel/Display/DisplayModeController.cs`)**:
    *   Acquires `Canvas.GetFullScreen()` once and caches it for the lifetime of the boot (avoids re-allocation leaks on `ReturnToPreOs` -> `os yindows` re-entry).
    *   On `PreOs -> Graphical`: detaches `PreOsConsoleLogSink`, drains `KeyboardManager.TryReadKey`, resets `MouseManager` button edge & scroll deltas, binds `SharedCompositor` to the cached hardware `Canvas`, and starts `UiSessionHost` in `LockScreen`.
    *   On `Graphical -> PreOs` (`ReturnToPreOs`): tears down the active `IUiScreen` (releasing transient state), stops compositor rendering, drains `KeyboardManager` and mouse deltas, clears `KernelConsole`, re-renders `ShellOutput`'s logical line buffer, and re-attaches `PreOsConsoleLogSink`.
    *   On `Shutdown`: flushes `IRegistryService` and `IAccountService`, stops `UiSessionHost`, calls `Cosmos.Kernel.System.Power.Shutdown()`, and if firmware/QEMU does not power off, draws a centered `"It is now safe to turn off your computer."` halt screen and invokes `Kernel.Stop()`.
*   **Single-Owner Main-Loop Threading Rule**: All UI updates, `OsRegistry` writes, `IAccountService` mutations, and `YVolumeManager` mutations execute on the main kernel loop thread. Background `AlarmManager` callbacks (such as `DiskSpaceQuery`) hand back immutable result snapshots polled only while `PreOsShell` is active.

### 4. Canonical Disk Layout, Crash-Safe `OsRegistry` & Local Accounts

#### Canonical Disk Layout on System Volume (`C:`)

| Path | Owner | Purpose |
| --- | --- | --- |
| `C:\Windows\Fonts\segoeui.ttf` | Host Win10 Asset | Primary UI TrueType font |
| `C:\Windows\Web\Wallpaper\Windows\img0.png` | Host Win10 Asset | Desktop wallpaper (pre-converted 1920x1080 PNG) |
| `C:\Windows\Web\Screen\img100.png` | Host Win10 Asset | Lock Screen wallpaper (pre-converted 1920x1080 PNG) |
| `C:\Windows\Cursors\aero_arrow.png` | Host Win10 Asset | 32x32 RGBA cursor PNG (hotspot `(0, 0)`) |
| `C:\Windows\System32\start_logo.png` | Host Win10 Asset | 32x32 RGBA Start button logo |
| `C:\Yindows\Config\system.reg.a` / `.b` | YggdrasilOS | Crash-safe A/B system `OsRegistry` hive |
| `C:\Yindows\Config\accounts.reg.a` / `.b` | YggdrasilOS | Crash-safe A/B local accounts store |
| `C:\Yindows\Packages\` | YggdrasilOS (Future) | Declarative native package manifests (documented in `Docs/src/concepts/`) |
| `C:\Yindows\Compat\` | YggdrasilOS (Future) | Sandboxed foreign-OS prefixes (documented in `Docs/src/concepts/`) |
| `C:\System\Settings\timezone.txt` | Legacy (Read-Once) | One-time migration input into `HKLM\System\TimeZone` |

`YVolumeManager`'s existing v3 raw metadata partition (`YVMETA01`) and `/.metaDisk` drive-letter records remain untouched. `YVolumeManager.SaveRegistryFiles` is hardened to skip read-only volumes (such as the mounted asset seed disk) without logging spurious write errors.

#### Crash-Safe A/B Text `OsRegistry` (`src/OS/Registry/`)

*   **Storage Format**: Human-readable UTF-8 text (inspectable via `PreOs` `cat`), written via dual-slot A/B generation files (`*.a` and `*.b`):
    ```text
    # YREG01
    version=1
    sequence=42
    crc32=8A1F3C9B
    ---
    HKLM\Boot\TimeoutSeconds=int:10
    HKLM\System\TimeZone=str:UTC
    HKLM\System\Desktop\BackgroundMode=str:Image
    HKLM\System\Desktop\BackgroundColor=str:#005A9E
    HKLM\System\Desktop\WallpaperPath=str:C:\Windows\Web\Wallpaper\Windows\img0.png
    HKLM\System\LockScreen\BackgroundMode=str:Image
    HKLM\System\LockScreen\BackgroundColor=str:#004275
    HKLM\System\LockScreen\WallpaperPath=str:C:\Windows\Web\Screen\img100.png
    ```
*   **Atomic Save & Recovery**: `Save()` increments `sequence`, computes CRC32 over everything after the header line block, writes and flushes the *inactive* slot (`a` -> `b` -> `a`). `Load()` verifies header + CRC32 on both slots and selects the valid slot with the highest `sequence`. If both slots are missing or corrupt—or if no writable system volume is mounted—`OsRegistry` boots cleanly in volatile default mode and logs a warning to `IKernelLog`.
*   **Legacy Timezone Migration**: On first load, if `HKLM\System\TimeZone` is absent and `C:\System\Settings\timezone.txt` exists with a valid catalog ID, `OsRegistry` imports it and persists the migrated value. Both `PreOs` and `UI` read timezone exclusively through `ITimeService` (fixing `TimeZones.ConvertUtcToLocal` `DateTime.MinValue` underflow clamping).

#### Persisted Local Accounts (`src/OS/Accounts/`)

*   **Schema (`UserAccount`)**: `AccountId` (deterministic GUID/UUID string), `Username` (case-insensitive unique), `PrivilegeLevel` (`System`, `Admin`, `Standard`), `IsInteractive` (`bool`), `PasswordSaltHex` (16-byte salt), `PasswordHashHex` (32-byte hash), `Pbkdf2Iterations` (e.g., `10000`, or `0` when password is empty).
*   **Default Account**: Seeded automatically if `accounts.reg` has zero accounts: `Username = "SYSTEM"`, `PrivilegeLevel = System`, `IsInteractive = true`, empty initial password (`Pbkdf2Iterations = 0`). `SYSTEM` cannot be deleted.
*   **NativeAOT-Safe Hashing**: Implemented via pure managed C# `ManagedSha256` + `ManagedPbkdf2` (HMAC-SHA256) with zero dependency on `System.Security.Cryptography` native P/Invoke shims. Salt entropy mixes `HardwareClock` UTC ticks + monotonic counter + username bytes (explicitly documented as interim until HAL hardware RNG exists).
*   **Phase 1 `PreOs` Management Commands (`os` submenu)**:
    *   `os yindows` — launch graphical session (`LockScreen`).
    *   `os timezone list | current | set <index|ID>` — backed by `ITimeService` + `OsRegistry`.
    *   `os reg list [prefix] | get <key> | set <key> <type:value> | del <key>` — inspect/edit `OsRegistry`.
    *   `os user list | add <name> [password] | passwd <name> [newPassword] | del <name>` — manage local accounts (empty `newPassword` clears password).
    *   `os wallpaper desktop|lock image <path> | color <#RRGGBB>` — configure Desktop/Lock backgrounds.
    *   `os inspect <path>` — run Phase 1 execution-layer header/personality inspection.
    *   `os klog [count]` — display recent entries from `IKernelLog`'s ring buffer.

### 5. Host Win10 Asset Seeding, Shared Compositor & Separate UI Screens

#### Host Asset Seeding (`tools/AssetSeeder` -> `Build\assets.seed.img`)

*   **Build-Time Decoupling**: Remove the mandatory MSBuild `<Error>` targets (`ExtractWindowsCursor`, `GenerateStartMenuLogo`) from `yggdrasilKernel.csproj`. Keep `cosmos build` 100% self-contained and offline-buildable on any machine using small unconditional compiled fallback assets under `src/UI/Core/Fallbacks/`.
*   **Host Seeder Tool (`tools/AssetSeeder/`)**: A standalone `.NET 10` console utility (excluded from `yggdrasilKernel.csproj`'s `src\**\*.cs` glob, run optionally by `tools/StageAssets.ps1` or `run.ps1` when on Windows):
    1.  Extracts from `$(WINDIR)`: `Fonts\segoeui.ttf`, `Web\Wallpaper\Windows\img0.jpg` (resized/cropped to `1920x1080` PNG -> `img0.png`), `Web\Screen\img100.jpg` (resized/cropped to `1920x1080` PNG -> `img100.png`), `Cursors\aero_arrow.cur` (rendered to `32x32` RGBA PNG -> `aero_arrow.png`), `System32\@WLOGO_96x96.png` (scaled to `32x32` RGBA PNG -> `start_logo.png`).
    2.  Writes a 64 MiB single-partition MBR (`0x0C`) FAT32 image at `Build\assets.seed.img` (under 1 GiB so `YVolumeManager` classifies it as removable and never creates a metadata partition on it) containing `\Windows\...` plus `\.yggdrasil-seed-manifest.txt`. Requires zero elevation, zero WSL, and zero external binaries.
    3.  `run.ps1` fixes the ISO path to `$PSScriptRoot\Build\output-x64\yggdrasilKernel.iso`, resolves QEMU relative to `%LOCALAPPDATA%\Cosmos\Tools\qemu`, and attaches `Build\assets.seed.img` as `readonly=on` on `ahci0.2` when present.
*   **First-Boot Seeding (`src/OS/Assets/AssetSeederService.cs`)**: After `YVolumeManager` mounts volumes, scans mounted volumes for `\.yggdrasil-seed-manifest.txt` and copies any missing files to `C:\Windows\...`, logging every copied/skipped file to `IKernelLog`. Survives `DiskManager` wipes automatically.

#### Shared Off-Screen Compositor (`src/UI/Core/SharedCompositor.cs`)

*   **Memory Budget (512 MiB Guest)**:
    *   Hardware full-screen `Canvas` (`Canvas.GetFullScreen()`, cached once).
    *   **One** shared off-screen virtual `Canvas` (`new Canvas(width, height)` with direct `int[] GetBuffer()`, ~7.91 MiB) used by whichever `IUiScreen` is currently active.
    *   **One** active pre-baked wallpaper `int[]` buffer (~7.91 MiB), loaded lazily for the current screen (`LockScreen` vs. `Desktop`) and rejected if source PNG exceeds `1920x1080` or `16 MiB`.
    *   One cached `TrueTypeFont` instance (`segoeui.ttf`, ~1 MiB + small glyph cache), falling back to `PCScreenFont.DefaultFont` if missing or invalid.
*   **Rendering Pipeline**:
    *   Dirty-rectangle invalidation (`Invalidate(Rect)` / `InvalidateAll()`). No redraw or `canvas.Display()` when clean.
    *   Frame pacing via `TimerManager.Wait(16)` (~30–60 FPS cap), eliminating 100% CPU busy-spin.
    *   Direct `int[]` buffer blitting for wallpapers, alpha-blended panels, icons, and 32x32 cursor save-under restore (bounds-clamped to `0..width-1`, `0..height-1`), replacing per-pixel `Canvas.DrawPoint` loops.
    *   Invariant weekday/month string arrays (avoiding NativeAOT ICU globalization traps) and dynamic text width measurement (`MeasureString`) so layouts adapt between `segoeui.ttf` and `PCScreenFont`.

#### Isolated UI Screens (`src/UI/{LockScreen,LoginScreen,Desktop}`)

Each screen implements `IUiScreen` (`OnEnter`, `OnExit`, `Update(UiInputSnapshot, DateTime)`, `Render(ICompositor)`), derives hit-test rectangles from the exact same `Layout` struct used for rendering, and emits typed `UiTransitionIntent` values back to `UiSessionHost`:

1.  **`LockScreen`**: Renders Lock wallpaper (or solid `#004275`), large bottom-left Windows 10 clock (`HH:mm`) and date (`dddd, MMMM d` via invariant lookup tables), and dismiss hint. Any keypress or left-click emits `UiTransitionIntent.ShowLogin` (and `UiSessionHost` drains the keyboard queue so the keypress does not enter `LoginScreen`).
2.  **`LoginScreen`**: Renders darkened/tinted Lock wallpaper (or solid color), bottom-left selectable account list (pre-selecting active/default `SYSTEM`, capped/scrollable), centered user avatar circle + username + either a direct `"Sign in"` button (for empty-password accounts) or a masked password input box (`•` characters, `Backspace`, `Enter`, Caps Lock indicator, inline invalid-password message), and bottom-right `Return to PreOs` and `Shutdown` controls. Successful auth sets `ISessionManager.SignIn(account)` and emits `UiTransitionIntent.ShowDesktop`.
3.  **`Desktop`**: Renders Desktop wallpaper (or solid `#005A9E`), bottom 48px Windows 10 dark taskbar (`#171717`), 48px Start button with `start_logo.png` (or 4-pane fallback), and right-aligned local time (`HH:mm`) + date (`YYYY-MM-DD`) system tray (updated only when displayed minute/date changes). Clicking Start (or pressing `LWin`/`RWin`) toggles a minimal dark Start panel (`#202020`) containing:
    *   Left action rail: active user badge (`SYSTEM`), `Lock`, `Sign Out`, `Return to PreOs`, `Shutdown`.
    *   Right static placeholder panel: `"Applications (Phase 2+)"` empty visual region (non-interactive).
    *   Clicking outside the open Start panel closes it; desktop background has no icons, clicks, or context menus.

### 6. Execution-Layer Placeholders (`src/OS/Execution/`)

*   **Contracts (`src/Contracts/OS/ExecutionContracts.cs`)**:
    *   `ExecutableFormat` enum: `Unknown`, `Pe32`, `Pe32Plus`, `Elf32`, `Elf64`, `YggdrasilNativeManifest`.
    *   `ExecutableProbeInfo` record: `Path`, `Format`, `TargetArchitecture`, `SubsystemHint`, `IsValidHeader`, `DiagnosticMessage`.
    *   `ExecutionDispatchResult` record: `Handled`, `PersonalityName`, `Status` (`NotExecutedInPhase1`, `UnsupportedFormat`, `InvalidImage`), `Message`.
    *   `IExecutableFormatDetector`, `IOsPersonality`, `IExecutableDispatcher`.
*   **Phase 1 Implementations**:
    *   `BinaryHeaderDetector`: reads up to the first 4096 bytes with strict bounds checks on `e_lfanew` (PE `MZ` + `PE\0\0` + COFF `Machine` + Optional Header magic `0x10B`/`0x20B`) and ELF (`0x7F 'E' 'L' 'F'` + `EI_CLASS` + `e_machine`) and `# YAPP-MANIFEST` text magic for native placeholders. Never throws on truncated or zero-byte files.
    *   Registered pluggable personalities: `WindowsPePersonality`, `LinuxElfPersonality`, `YggdrasilNativePersonality`. Each inspects `ExecutableProbeInfo`, claims matching formats, and returns `NotExecutedInPhase1` with an explicit diagnostic noting the Ring-3/loader milestone prerequisite.

### 7. `mdBook` Documentation Architecture (`Docs/`)

All documentation lives under `Docs/` (`Docs/book.toml` with `build-dir = "../Build/docs"`, `create-missing = false`, `Docs/src/SUMMARY.md`) partitioned into five strict sections:

1.  **`current/`**: As-built documentation matching compiled `src/` (zero planned/speculative prose).
2.  **`active/`**: Phase 1 milestone tracker (`M0`–`M7`) and asset-staging workflow.
3.  **`architecture/`**: Layer DAG & rules, boot/session state machine, `C:\Windows\` vs `C:\Yindows\` disk layout, `OsRegistry`/accounts schemas, shared compositor & isolated screen contracts, execution-layer boundaries, and ADRs.
4.  **`concepts/`** *(explicit `Status: Concept / Not Implemented` banner on every chapter)*: Long-term roadmap, native installer with immutable declarative manifests + in-RAM dependency graph (blocking uninstall only for declared dependencies), sandboxed foreign-OS compatibility environments under `C:\Yindows\Compat\` (leftover cleanup strictly bounded to sandbox-owned files), and future Ring-3/VFS-overlay prerequisites.
5.  **`specs/`**: Coding standards (`\{{#include ../../../Style.md}}` single source of truth), doc anti-drift policy, and EGM specifications (`specs/egm/phase-1/`).

## Alternatives Considered

### Alternative A: Dynamic Reflection-Based Service Registry (`GetService<T>()`)

*   **Pros**: Allows runtime registration/replacement of services without changing a central container type; familiar pattern from standard .NET DI frameworks.
*   **Cons**: Introduces NativeAOT/ILC trimming and reflection hazards, turns missing-service wiring errors into runtime boot crashes instead of compile-time errors, and solves a dynamic plugin problem that does not exist in a single AOT kernel binary in Phase 1.
*   **Reason for Rejection**: Rejected by author: compile-time typed `KernelServices` holding interface properties preserves full subsystem replaceability with zero reflection and compile-time verification.

### Alternative B: Custom Binary Registry Hives

*   **Pros**: Closely mimics Windows NT binary registry hive files (`SYSTEM`, `SOFTWARE`, `SAM`) with compact binary footprints and fast binary offsets.
*   **Cons**: Opaque during bare-metal debugging on QEMU; requires writing and debugging a dedicated hive editor tool before developers can inspect or repair corrupted entries in `PreOs`.
*   **Reason for Rejection**: Rejected by author: human-readable versioned text files (`YREG01`) persisted via A/B CRC32 slots preserve Windows-style hive/key paths while remaining directly inspectable via `PreOs` `cat` and repairable without specialized tooling.

### Alternative C: Collapsing Lock Screen and Login Screen into a Single Gate Screen

*   **Pros**: Reduces Phase 1 UI code and state transitions by one screen when no user applications run yet.
*   **Cons**: Re-couples lock presentation and credential authentication into one component, directly conflicting with the core requirement that Lock Screen, Login Screen, and Desktop exist as separate components from day one.
*   **Reason for Rejection**: Rejected by author: keeping `LockScreen`, `LoginScreen`, and `Desktop` as separate `IUiScreen` modules enforces strict component isolation before complexity grows.

### Alternative D: Deferring All Execution-Layer Placeholders to `Docs/` Only

*   **Pros**: Zero placeholder code in Phase 1; eliminates any risk of premature abstractions before Ring-3 process isolation exists.
*   **Cons**: Leaves no testable interface seam in `src/` proving how Windows PE, Linux ELF, and Yggdrasil native packages plug into the kernel's OS personality dispatcher.
*   **Reason for Rejection**: Rejected by author: a minimal, bounds-safe binary header inspector (`PE32`, `PE32+`, `ELF32`, `ELF64`, native manifest) wired into `IOsPersonality` / `IExecutableDispatcher` provides a verifiable modular seam without fabricating speculative syscall or MMU abstractions.

### Alternative E: Embedding 1080p Wallpapers and `segoeui.ttf` as Generated `.g.cs` Arrays

*   **Pros**: Eliminates disk-provisioning steps because all assets live inside the compiled kernel ELF.
*   **Cons**: Extending the current `ExtractCursor.ps1` pattern to `1920x1080` bitmaps (~8 MiB raw per image) and `segoeui.ttf` (~1 MiB) severely degrades Roslyn/ILC compile times, bloats the kernel binary, permanently pins megabytes of static RAM, and breaks clean builds on hosts without Windows 10 files.
*   **Reason for Rejection**: Rejected by author: staging converted assets onto `C:\Windows\...` via a zero-admin seed disk paired with tiny unconditional compiled fallbacks keeps the ELF lean and offline builds green.

### Alternative F: Direct Host-Side FAT Injection into Partitioned `Fat.C.img`

*   **Pros**: Avoids attaching a secondary disk image in QEMU and skips the first-boot copy step.
*   **Cons**: Windows cannot natively mount raw partitioned `.img` files without administrator privileges, WSL, or external tools (`mtools`), and assets are permanently lost whenever a developer wipes or resets `Fat.C.img` via `DiskManager`.
*   **Reason for Rejection**: Rejected by author: generating a small read-only 64 MiB MBR FAT32 seed disk (`Build\assets.seed.img`) requires zero elevation or external binaries, auto-repopulates `C:\Windows\...` after disk wipes, and matches long-term OS installation media patterns.

### Alternative G: Username + Password Login Without Account Listing

*   **Pros**: Simpler layout without an account-list widget and avoids displaying local usernames on the login screen.
*   **Cons**: Deviates from Windows 10 login visuals, adds two-field keyboard focus switching, and gives no visual cue for accounts created via `PreOs`.
*   **Reason for Rejection**: Rejected by author: the bottom-left account picker with conditional password box and bottom-right `Return to PreOs` / `Shutdown` controls matches Windows 10 visual behavior and improves Phase 1 recovery ergonomics.

### Alternative H: Runtime File-Read Pinning for Uninstall Protection (Future Concept)

*   **Pros**: Attempts to automatically detect cross-app dependencies without requiring package manifests.
*   **Cons**: Recording every read on non-journaled FAT32 causes severe write amplification; non-dependent readers (file browsers, backup tools) permanently pin files; and auto-deleting files merely "exclusively accessed" by a foreign app risks deleting personal user documents.
*   **Reason for Rejection**: Rejected by author: future native apps will declare dependencies in immutable per-package manifests (only declared dependencies block deletion), and foreign-OS compatibility uninstall cleanup will apply strictly to files created inside the app's sandbox overlay under `C:\Yindows\Compat\...`.

--------------------------------------------------------------------------------

## Non-Functional Requirements

*   **Security & Privacy**:
    *   Passwords are never stored or logged in plaintext; `IAccountService` hashes non-empty passwords with pure managed C# PBKDF2-HMAC-SHA256 (`10,000` iterations, 16-byte per-account salt) and compares digests in constant time.
    *   Because bare-metal Cosmos lacks a hardware CSPRNG abstraction today, Phase 1 salt generation (RTC ticks + monotonic counter + username bytes) is explicitly documented as interim until HAL hardware RNG support is added.
    *   No proprietary Microsoft Windows 10 files (`.ttf`, `.jpg`, `.png`, `.cur`) are committed to Git; `Build/` and staging artifacts remain gitignored.
*   **Performance, Memory & Rendering Budget**:
    *   Target guest RAM is `512 MiB` (`run.ps1`) at fixed `1920x1080x32` (`7.91 MiB` per full-screen buffer).
    *   Graphical memory stays bounded by using **one** shared off-screen compositor backbuffer (`~7.91 MiB`) and **one** active pre-baked wallpaper buffer (`~7.91 MiB`), rejecting disk PNGs above `1920x1080` or `16 MiB`.
    *   Idle GUI loop pauses via `TimerManager.Wait(16)` and skips `canvas.Display()` when no region is dirty, keeping CPU usage low and mouse/keyboard input responsive.
    *   `PreOsShell.ListDirectory` queries metadata length (`FileInfo.Length`) instead of reading file bytes into RAM, avoiding heap spikes when listing multi-megabyte assets.
*   **Crash Safety, Migration & Rollback**:
    *   `OsRegistry` and `accounts.reg` use A/B dual-file generation slots (`*.a` / `*.b`) with header version, monotonic sequence number, and CRC32 checksum so mid-write power loss never corrupts system state or locks out `SYSTEM`.
    *   If `C:` is absent, read-only, or both A/B slots fail CRC32, the OS falls back to volatile in-memory defaults (`SYSTEM` passwordless, UTC, solid background) and logs a warning to serial rather than hanging or panicking.
    *   `YVolumeManager`'s v3 `YVMETA01` partition and `/.metaDisk` format remain untouched; legacy `C:\System\Settings\timezone.txt` is imported once into `OsRegistry` without deleting the source file on read failure.
*   **Build Portability & NativeAOT Compliance**:
    *   `cosmos build` (x64 primary) succeeds offline on any host without Windows host files; `src/` avoids x64-specific assumptions so ARM64 (`dotnet build -r linux-arm64`) remains viable.
    *   Zero reflection-based DI, zero `System.Text.Json` reflection, zero native `System.Security.Cryptography` P/Invoke calls, and zero ICU-dependent `DateTime` format specifiers in kernel/OS code.
    *   All new C# files comply with `Style.md` (file-scoped namespaces, K&R bracing, 4-space indentation, language type keywords, specific exception catches with diagnostic logging).

--------------------------------------------------------------------------------

### Additional Resources

*   [Concepts Brief (Published RFC)](./concepts-brief.md)
*   [Repository Coding Style](../../../../../Style.md)
*   [Cosmos Gen 3 References](../../../../../Cosmos-References.md)
*   [Cosmos Gen 3 Graphics, Keyboard, and Kernel Layout Docs](https://valentinbreiz.github.io/nativeaot-patcher/)

### Future Improvements

*   **Native Package Installer & Declarative Dependency Graph (`Docs/src/concepts/`)**: Install native Yggdrasil packages strictly via the built-in installer with immutable per-package manifests under `C:\Yindows\Packages\`, building an O(1) in-RAM reverse-dependency graph at boot/uninstall so uninstalling an app removes exclusively owned files/registry keys while protecting known declared dependencies.
*   **Sandboxed Foreign-OS Compatibility Environments (`Docs/src/concepts/`)**: Run Windows `.exe` and Linux ELF software inside isolated compatibility prefixes under `C:\Yindows\Compat\` with private registry/filesystem overlays and post-uninstall cleanup strictly limited to sandbox-owned files.
*   **Ring-3 Privilege Isolation, Syscalls & ACL Enforcement**: Move UI components and executable personalities across hardware address-space boundaries once Cosmos Gen 3 supports Ring-3 user processes, and replace Phase 1's interactive `SYSTEM` default with standard ACL-enforced user accounts and a non-interactive service `SYSTEM` principal.
*   **Built-In Graphical Shell Applications**: Add File Explorer, Settings, Task Manager, and Terminal as independent modules built on top of `UI.Core` once window management and input focus subsystems are introduced in Phase 2+.

--------------------------------------------------------------------------------

## Detailed Implementation Plan

Work is sequenced into eight verifiable milestones (`M0`–`M7`). Every file created, modified, or deleted in Phase 1 is enumerated below with its layer, milestone, and rationale. No implementation code is included here; all C# files follow `Style.md`.

### Target Files to Create, Modify, or Delete

#### Milestone M0 — Toolchain, Build Portability & Existing Defect Fixes

1.  **`run.ps1`** (Modify)
    *   **Scope**: QEMU launch script.
    *   **Changes**: Point ISO path to `$PSScriptRoot\Build\output-x64\yggdrasilKernel.iso`, resolve QEMU binary and `-L` share path via `$env:LOCALAPPDATA\Cosmos\Tools\qemu` (removing hardcoded user/drive paths), attach `$PSScriptRoot\Build\assets.seed.img` as `readonly=on` on `ahci0.2` when present, and keep `-serial stdio`.
2.  **`yggdrasilKernel.csproj`** (Modify)
    *   **Scope**: Cosmos Gen 3 project file.
    *   **Changes**: Remove the mandatory host-asset `<Target Name="ExtractWindowsCursor">` and `<Target Name="GenerateStartMenuLogo">` MSBuild targets (eliminating non-Windows and missing-file `<Error>` failures) and stale `<Compile Remove="CursorAsset.g.cs" />`. Keep `<Compile Include="src\**\*.cs" />` so `tools/` and `tests/` remain excluded from the kernel binary. Parameterize `<CosmosOutputDir>` / `<IsoFile>` cleanly if needed while keeping `Build\output-x64\` default.
3.  **`tools/ExtractCursor.ps1`** and **`tools/ExtractStartMenuLogo.ps1`** (Delete)
    *   **Scope**: Legacy build-time `.g.cs` asset extractors.
    *   **Changes**: Removed once `src/UI/Core/Fallbacks/FallbackAssets.cs` and `tools/AssetSeeder` supersede compile-time `PreOs.Desktop` `.g.cs` generation.
4.  **`tools/VerifyArchitecture.ps1`** (Create)
    *   **Scope**: Static layer-boundary and namespace validator.
    *   **Changes**: Scans `src/**/*.cs` to verify 1:1 folder-to-file-scoped-namespace parity and rejects any forbidden `using yggdrasilKernel.*` import violating the Layer 0–4 DAG (`Contracts`, `Kernel`, `PreOs`, `OS`, `UI`, `Boot`).

#### Milestone M1 — Contracts, Kernel Logging & Acyclic Layer Separation

5.  **`src/Contracts/Boot/BootContracts.cs`** (Create)
    *   **Scope**: Layer 0 boot/mode transition contracts.
    *   **Changes**: Define `BootTarget` (`PreOsShell`, `GraphicalOs`), `DisplayOwnerMode` (`BootMenu`, `PreOsConsole`, `GraphicalCompositor`, `Halted`), `IPreOsHost`, `IUiSessionHost`, and `IDisplayModeController`.
6.  **`src/Contracts/Kernel/KernelContracts.cs`** (Create)
    *   **Scope**: Layer 0 core kernel service contracts.
    *   **Changes**: Define `LogLevel`, `LogEntry`, `IKernelLog`, `IKernelLogSink`, `IClock`, `IPowerService`, `ISystemVolumeService`, and `IFileSystemService`.
7.  **`src/Contracts/OS/OsContracts.cs`** (Create)
    *   **Scope**: Layer 0 OS service contracts.
    *   **Changes**: Define `RegistryValueType`, `RegistryEntry`, `IRegistryService`, `PrivilegeLevel`, `UserAccount`, `AuthResult`, `IAccountService`, `SessionState`, `ISessionManager`, `ITimeService`, `BackgroundMode`, `BackgroundSettings`, `UiAssetKind`, `AssetLoadResult`, `IAssetService`, and `IAssetSeederService`.
8.  **`src/Contracts/OS/ExecutionContracts.cs`** (Create)
    *   **Scope**: Layer 0 execution-layer placeholder contracts.
    *   **Changes**: Define `ExecutableFormat`, `ExecutableProbeInfo`, `ExecutionStatus`, `ExecutionDispatchResult`, `IExecutableFormatDetector`, `IOsPersonality`, and `IExecutableDispatcher`.
9.  **`src/Contracts/UI/UiContracts.cs`** (Create)
    *   **Scope**: Layer 0 UI screen, input, and compositor contracts.
    *   **Changes**: Define `UiRect`, `UiKeyPress`, `UiInputSnapshot`, `UiTransitionIntent`, `UiTransitionRequest`, `ICompositor`, `IInputService`, and `IUiScreen`.
10. **`src/Kernel/Diagnostics/KernelLogger.cs`** (Create)
    *   **Scope**: Layer 1 centralized logging implementation (`IKernelLog`).
    *   **Changes**: Formats timestamped `[HH:mm:ss][LEVEL][Source] message` records, writes unconditionally to `Cosmos.Kernel.System.Diagnostics.Log.WriteString`, retains a 512-entry in-memory ring buffer (`GetRecentEntries`), and forwards to at most one attached `IKernelLogSink` (`AttachSink` / `DetachSink`).
11. **`src/Kernel/HAL/HardwareClock.cs`** (Modify)
    *   **Scope**: Layer 1 RTC/UTC clock.
    *   **Changes**: Align namespace to `yggdrasilKernel.Kernel.HAL` and add `HardwareClockService : IClock` wrapping `DateTime.UtcNow`.
12. **`src/Kernel/HAL/PowerControl.cs`** (Create)
    *   **Scope**: Layer 1 power control (`IPowerService`).
    *   **Changes**: Wraps `Cosmos.Kernel.System.Power.Shutdown()`, logging shutdown initiation to `IKernelLog` and returning control cleanly if firmware/QEMU does not power off so `BootCoordinator` can show the halt message and invoke `Stop()`.
13. **`src/Kernel/Display/DisplayModeController.cs`** (Create)
    *   **Scope**: Layer 1 framebuffer ownership arbitrator (`IDisplayModeController`).
    *   **Changes**: Lazily acquires `Canvas.GetFullScreen()` once and caches it; enforces mutually exclusive `DisplayOwnerMode` transitions; detaches `PreOsConsoleLogSink` before graphical mode; drains `KeyboardManager.TryReadKey` and resets `MouseManager` button/scroll state on every switch.
14. **`src/Kernel/Storage/DiskFormatter.cs`** (Modify)
    *   **Scope**: Layer 1 disk/partition formatting.
    *   **Changes**: Align namespace to `yggdrasilKernel.Kernel.Storage`; keep v3 `YVMETA01` partition layout untouched.
15. **`src/Kernel/Vfs/YindowsIO.cs`** (Modify)
    *   **Scope**: Layer 1 hybrid VFS & volume manager.
    *   **Changes**: Align namespace to `yggdrasilKernel.Kernel.Vfs`; remove `using yggdrasilKernel.PreOs.Shell;` and replace all 12 `ShellOutput.WriteLine` calls with injected/configured `IKernelLog`; add `SystemVolumeService : ISystemVolumeService` (resolving `C:` or first writable mounted volume, reporting read-only/diskless state); harden `SaveRegistryFiles` to skip read-only mounts; fix the `ReadRegistryFiles` record-matching bug (comparing `record.StartSector`/`record.SectorCount` instead of loop `partition`).
16. **`src/Kernel/Network/NetworkClock.cs`** (Move/Modify from `src/Kernel/network/NetworkClock.cs`)
    *   **Scope**: Layer 1 NTP helper.
    *   **Changes**: Align folder casing and namespace to `yggdrasilKernel.Kernel.Network` for `VerifyArchitecture.ps1` parity.

#### Milestone M2 — Crash-Safe `OsRegistry`, Legacy Timezone Migration & Local Accounts

17. **`src/OS/Paths/OsPaths.cs`** (Create)
    *   **Scope**: Layer 2B canonical disk path constants.
    *   **Changes**: Centralize `C:\Windows\...` asset paths, `C:\Yindows\Config\...` registry/account paths, `C:\System\Settings\timezone.txt` legacy path, and seed manifest filename `\.yggdrasil-seed-manifest.txt`.
18. **`src/OS/Registry/RegistryDocument.cs`** (Create)
    *   **Scope**: Layer 2B pure-logic `YREG01` text serializer, parser, and CRC32 validator.
    *   **Changes**: Deterministic UTF-8 serialization/parsing for `str`, `int`, `bool` typed registry entries with `# YREG01`, `version`, `sequence`, `crc32` header; zero reflection; compiled into host unit tests.
19. **`src/OS/Registry/OsRegistryService.cs`** (Create)
    *   **Scope**: Layer 2B `IRegistryService` implementation.
    *   **Changes**: Loads `C:\Yindows\Config\system.reg.a`/`.b` picking the highest valid-CRC32 sequence; seeds defaults (`TimeoutSeconds=10`, `TimeZone=UTC`, Desktop/Lock background settings); writes atomically to inactive A/B slot on `Save()`; falls back to volatile in-memory mode with `IKernelLog` warning if diskless or both slots corrupt.
20. **`src/OS/Accounts/ManagedCrypto.cs`** (Create)
    *   **Scope**: Layer 2B NativeAOT-safe pure managed cryptography.
    *   **Changes**: Pure C# `ManagedSha256`, `ManagedHmacSha256`, `ManagedPbkdf2` (10,000 iterations), hex encoding, and constant-time digest comparison (zero `System.Security.Cryptography` native P/Invoke); compiled into host unit tests.
21. **`src/OS/Accounts/AccountStoreSerializer.cs`** (Create)
    *   **Scope**: Layer 2B pure-logic `accounts.reg` A/B text serializer/parser with CRC32.
    *   **Changes**: Serializes/parses `UserAccount` records (`AccountId`, `Username`, `PrivilegeLevel`, `IsInteractive`, `PasswordSaltHex`, `PasswordHashHex`, `Pbkdf2Iterations`); compiled into host unit tests.
22. **`src/OS/Accounts/AccountService.cs`** (Create)
    *   **Scope**: Layer 2B `IAccountService` implementation.
    *   **Changes**: Loads/persists `C:\Yindows\Config\accounts.reg.a`/`.b`, seeds default non-deletable interactive `SYSTEM` account (empty initial password), provides `ListAccounts`, `Authenticate`, `CreateAccount`, `SetPassword`, and `DeleteAccount`, logging auth events to `IKernelLog` without plaintext secrets.
23. **`src/OS/Session/SessionManager.cs`** (Create)
    *   **Scope**: Layer 2B `ISessionManager` implementation.
    *   **Changes**: Tracks `SessionState` (`SignedOut`, `Locked`, `Active`) and active `UserAccount?`; implements `SignIn`, `Lock` (retains active user), and `SignOut` (clears active user).
24. **`src/OS/Time/TimeZones.cs`** and **`src/OS/Time/TimeZoneCatalog.Generated.cs`** (Move/Modify from `src/OS/TimeZones.cs`, `src/OS/TimeZoneCatalog.Generated.cs`)
    *   **Scope**: Layer 2B Windows timezone catalog and DST engine.
    *   **Changes**: Align namespace to `yggdrasilKernel.OS.Time`; clamp `ConvertUtcToLocal` ticks to `[DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks]` to prevent underflow exceptions.
25. **`src/OS/Time/TimeService.cs`** (Create) and **`src/OS/TimeZoneSettings.cs`** (Delete)
    *   **Scope**: Layer 2B `ITimeService` implementation.
    *   **Changes**: Replaces `TimeZoneSettings.cs`; performs one-time migration of `C:\System\Settings\timezone.txt` into `HKLM\System\TimeZone` when absent, exposes UTC/local `DateTime` and timezone selection backed by `IRegistryService`.

#### Milestone M3 — Independent `PreOs`, 10-Second Boot Menu & Mode Handoff

26. **`src/PreOs/BootMenu/BootMenuController.cs`** (Create)
    *   **Scope**: Layer 2A in-kernel 10-second boot countdown menu.
    *   **Changes**: Displays Windows/Linux-style text boot selection (`Enter`/`Space` = boot graphical OS now, `P`/`Esc`/`F8` = enter `PreOsShell`), counts down using wall-clock `IClock` seconds with `TimerManager.Wait(50)` pacing, and defaults to `BootTarget.GraphicalOs` on expiry.
27. **`src/PreOs/Shell/PreOsConsoleLogSink.cs`** (Create)
    *   **Scope**: Layer 2A `IKernelLogSink` adapter.
    *   **Changes**: Routes kernel log lines to `ShellOutput.WriteLine` strictly while `PreOs` owns the display.
28. **`src/PreOs/Shell/ShellOutput.cs`** (Modify)
    *   **Scope**: Layer 2A PreOs console scrollback buffer.
    *   **Changes**: Add `RedrawAfterModeReturn()` to clear `KernelConsole` and replay the logical scrollback buffer when returning from Graphical OS; fix `DrawPrompt` to clear full previous line length when input shrinks.
29. **`src/PreOs/Shell/PreOsShell.cs`** (Modify)
    *   **Scope**: Layer 2A maintenance shell (`IPreOsHost`).
    *   **Changes**: Inject `Contracts.OS` interfaces (`ITimeService`, `IRegistryService`, `IAccountService`, `IExecutableDispatcher`, `IKernelLog`) via constructor instead of direct `yggdrasilKernel.OS` concrete calls; fix `ListDirectory` to query `FileInfo.Length` instead of `YFile.ReadAllBytes`; fix `TestWrite` `/c/welcome.txt` path bug; expand `os` submenu with `reg`, `user`, `wallpaper`, `inspect`, `klog`, `timezone`, and `yindows`.
30. **`src/PreOs/Shell/ShellLineEditor.cs`**, **`src/PreOs/Shell/DiskManagerCli.cs`**, and **`src/PreOs/Shell/DiskSpaceQuery.cs`** (Modify)
    *   **Scope**: Layer 2A PreOs shell helpers.
    *   **Changes**: Update `using` namespaces to `yggdrasilKernel.Kernel.*`; route `DiskSpaceQuery` errors to `IKernelLog` and ensure background completion pumping runs only while `PreOsShell` owns the display.

#### Milestone M4 — Host Win10 Asset Seeder & Runtime Asset Loader

31. **`tools/AssetSeeder/AssetSeeder.csproj`**, **`tools/AssetSeeder/Program.cs`**, and **`tools/AssetSeeder/Fat32ImageBuilder.cs`** (Create)
    *   **Scope**: Standalone `.NET 10` host utility (zero admin rights, zero external binaries).
    *   **Changes**: Extracts host Windows 10 assets from `$(WINDIR)` (`segoeui.ttf`, `img0.jpg` -> 1920x1080 `img0.png`, `img100.jpg` -> 1920x1080 `img100.png`, `aero_arrow.cur` -> 32x32 RGBA `aero_arrow.png`, `@WLOGO_96x96.png` -> 32x32 `start_logo.png`) and writes a valid 64 MiB single-partition MBR (`0x0C`) FAT32 image at `Build\assets.seed.img` with `\.yggdrasil-seed-manifest.txt`.
32. **`tools/StageAssets.ps1`** (Create)
    *   **Scope**: Convenience PowerShell wrapper for `tools/AssetSeeder`.
    *   **Changes**: Invokes `dotnet run --project tools\AssetSeeder\AssetSeeder.csproj` on Windows to generate or refresh `Build\assets.seed.img`, emitting clear non-fatal warnings if specific host Win10 files are missing.
33. **`src/OS/Assets/AssetSeederService.cs`** (Create)
    *   **Scope**: Layer 2B first-boot / missing-asset seeder (`IAssetSeederService`).
    *   **Changes**: Scans mounted volumes for `\.yggdrasil-seed-manifest.txt`, copies any missing listed assets into `C:\Windows\...`, and logs copied/skipped/failed counts to `IKernelLog`.
34. **`src/OS/Assets/AssetService.cs`** (Create)
    *   **Scope**: Layer 2B runtime disk-asset loader (`IAssetService`).
    *   **Changes**: Loads `segoeui.ttf`, `aero_arrow.png`, `start_logo.png`, and configured Lock/Desktop PNG wallpapers from disk with strict safety ceilings (`<= 1920x1080`, `<= 16 MiB` PNG), returning structured fallback results when disk files are absent or invalid.

#### Milestone M5 — Shared Compositor & Separate Lock, Login, and Desktop Components

35. **`src/UI/Core/LayoutPrimitives.cs`** (Create)
    *   **Scope**: Layer 3A pure-logic unified layout and hit-testing geometry.
    *   **Changes**: Single source of truth for `LockScreenLayout`, `LoginScreenLayout` (account list rects, password/Sign-in rect, bottom-right power/PreOs rects), and `DesktopLayout` (48px taskbar, Start button, Start menu rail/actions, placeholder apps rect, clock tray rect); compiled into host unit tests.
36. **`src/UI/Core/FallbackAssets.cs`** (Create)
    *   **Scope**: Layer 3A unconditional compiled visual fallbacks.
    *   **Changes**: Embedded 32x32 RGBA geometric arrow cursor, 32x32 4-pane Start button icon, invariant weekday/month string arrays (avoiding ICU globalization), and default Windows 10 color palette.
37. **`src/UI/Core/InputRouter.cs`** (Create)
    *   **Scope**: Layer 3A non-blocking graphical input adapter (`IInputService`).
    *   **Changes**: Polls `KeyboardManager.TryReadKey` and `MouseManager` (tracking left-button rising edge, bounds-clamped coordinates, Caps Lock state), produces per-frame `UiInputSnapshot`, and exposes `DrainInputQueues()` invoked on every screen and mode switch.
38. **`src/UI/Core/SharedCompositor.cs`** (Create)
    *   **Scope**: Layer 3A software compositor (`ICompositor`).
    *   **Changes**: Owns one shared off-screen `Canvas` (`int[] GetBuffer()`, ~7.91 MiB), one active pre-baked wallpaper buffer (~7.91 MiB), cached `TrueTypeFont` (falling back to `PCScreenFont.DefaultFont`), dirty-rect invalidation, `TimerManager.Wait(16)` pacing, alpha-blended rect/icon/text helpers, and bounds-clamped 32x32 cursor save-under compositing.
39. **`src/UI/LockScreen/LockScreenView.cs`** (Create)
    *   **Scope**: Layer 3B isolated Lock Screen (`IUiScreen`).
    *   **Changes**: Renders Lock wallpaper or solid color, large bottom-left Win10 clock (`HH:mm`) and invariant date (`dddd, MMMM d`), updates clock dirty rect only when minute/date changes, and emits `UiTransitionIntent.ShowLogin` on any keypress or left click.
40. **`src/UI/LoginScreen/LoginScreenView.cs`** (Create)
    *   **Scope**: Layer 3B isolated Login Screen (`IUiScreen`).
    *   **Changes**: Renders darkened Lock wallpaper or solid color, bottom-left persisted account picker (default `SYSTEM` pre-selected), centered user badge + conditional `"Sign in"` button (empty password) or masked password box (`•`, `Backspace`, `Enter`, Caps Lock notice, inline error message), and bottom-right `Return to PreOs` and `Shutdown` controls.
41. **`src/UI/Desktop/DesktopView.cs`** (Create)
    *   **Scope**: Layer 3B isolated minimal Windows 10 Desktop (`IUiScreen`).
    *   **Changes**: Renders Desktop wallpaper or solid color, 48px dark taskbar, Start button, local time/date tray, and toggleable Start panel (`Lock`, `Sign Out`, `Return to PreOs`, `Shutdown`, active user badge, and static `"Applications (Phase 2+)"` placeholder panel). Click outside Start closes Start; zero desktop icons or context menus.
42. **`src/UI/Host/UiSessionHost.cs`** (Create)
    *   **Scope**: Layer 3C screen lifecycle coordinator (`IUiSessionHost`).
    *   **Changes**: Instantiates and tears down the active `IUiScreen` (`LockScreenView`, `LoginScreenView`, `DesktopView`), drains input queues on transitions, coordinates `ISessionManager`, and returns `ReturnToPreOs` / `Shutdown` requests to `BootCoordinator`.
43. **`src/PreOs/Desktop/WindowManager.cs`** and **`src/PreOs/Desktop/MouseHandler.cs`** (Delete)
    *   **Scope**: Legacy static desktop prototype.
    *   **Changes**: Deleted once `src/UI/` replaces them completely.

#### Milestone M6 — Execution-Layer Placeholders & Boot Composition Root

44. **`src/OS/Execution/BinaryHeaderDetector.cs`** (Create)
    *   **Scope**: Layer 2B pure-logic binary format inspector (`IExecutableFormatDetector`).
    *   **Changes**: Bounds-safe parser (reads up to 4096 bytes) identifying PE32, PE32+, ELF32, ELF64, and `# YAPP-MANIFEST` native placeholders with architecture/subsystem extraction and zero throws on malformed inputs; compiled into host unit tests.
45. **`src/OS/Execution/OsPersonalities.cs`** (Create)
    *   **Scope**: Layer 2B pluggable OS personality stubs (`IOsPersonality`, `IExecutableDispatcher`).
    *   **Changes**: Implements `WindowsPePersonality`, `LinuxElfPersonality`, `YggdrasilNativePersonality`, and `ExecutableDispatcher`, returning structured `NotExecutedInPhase1` diagnostics.
46. **`src/Boot/KernelServices.cs`** and **`src/Boot/BootCoordinator.cs`** (Create)
    *   **Scope**: Layer 4 compile-time typed composition root and top-level mode loop.
    *   **Changes**: Wires all Layer 0–3 services without reflection; runs `YVolumeManager.InitializeStorage()`, `AssetSeederService`, `OsRegistryService`, `TimeService`, `AccountService`, `BootMenuController`, and main loop dispatching between `PreOsShell`, `UiSessionHost`, and `Shutdown`.
47. **`src/Kernel.cs`** (Modify)
    *   **Scope**: Thin Cosmos kernel entry point.
    *   **Changes**: Removes all direct `PreOs`/`WindowManager`/`ShellOutput` calls and delegates `OnBoot()`, `BeforeRun()`, and `Run()` to `BootCoordinator`.

#### Host Unit Tests (Spanning M2, M5, M6)

48. **`tests/Yggdrasil.Core.Tests/Yggdrasil.Core.Tests.csproj`** (Create)
    *   **Scope**: Standard `net10.0` host test project (`xUnit`).
    *   **Changes**: Compiles pure-logic files (`Contracts/*`, `RegistryDocument.cs`, `ManagedCrypto.cs`, `AccountStoreSerializer.cs`, `BinaryHeaderDetector.cs`, `OsPersonalities.cs`, `LayoutPrimitives.cs`, `TimeZones.cs`, `TimeZoneCatalog.Generated.cs`) via `<Compile Include>` links so `dotnet test` validates logic without Cosmos bare-metal tooling.
49. **`tests/Yggdrasil.Core.Tests/RegistryAndCryptoTests.cs`** (Create)
    *   **Scope**: Unit tests for `OsRegistry`, A/B corruption recovery, timezone migration/underflow clamping, and managed SHA-256/PBKDF2 test vectors.
50. **`tests/Yggdrasil.Core.Tests/ExecutionAndLayoutTests.cs`** (Create)
    *   **Scope**: Unit tests for PE32, PE32+, ELF32, ELF64, YAPP, zero-byte/truncated/overflow-`e_lfanew` binary inspection, personality dispatch, and unified Lock/Login/Desktop hit-test geometry.

#### Milestone M7 — Full 5-Part `mdBook` `Docs/` Site

51. **`Docs/src/SUMMARY.md`** (Modify) and **`Docs/src/introduction.md`** (Modify)
    *   **Scope**: `mdBook` table of contents and landing page.
    *   **Changes**: Wire all 5 parts (`Current Implementation`, `Active Implementation`, `Architecture & Contracts`, `Concepts, Ideas & Potential Goals`, `Governance & EGM Specifications`) with zero broken or orphan links.
52. **`Docs/src/current/{overview,build-and-run,kernel-and-storage,preos,os-services,ui-shell}.md`** (Create)
    *   **Scope**: As-built implementation documentation matching compiled `src/`.
53. **`Docs/src/active/{README,phase-1-tracker,asset-staging-and-fallbacks}.md`** (Create)
    *   **Scope**: In-flight Phase 1 milestone status and `tools/AssetSeeder` staging guide.
54. **`Docs/src/architecture/{layered-dependency-model,boot-and-session-lifecycle,disk-layout-and-assets,registry-and-accounts,ui-compositor-and-screens,execution-layer-boundaries}.md`** and **`Docs/src/architecture/adr/{README,0001-layered-kernel-architecture}.md`** (Create)
    *   **Scope**: Stable contracts, diagrams, schemas, and ADR-0001.
55. **`Docs/src/concepts/{roadmap-and-goals,native-installer-and-ownership,foreign-os-compatibility-sandboxes,privilege-isolation-and-syscalls,ideas-backlog}.md`** (Create)
    *   **Scope**: Exploratory future designs carrying explicit `Status: Concept / Not Implemented` banners (immutable native package manifests + in-RAM reverse-dependency graph; `C:\Yindows\Compat\` sandboxed foreign-OS prefixes with sandbox-only leftover cleanup; Ring-3 prerequisites).
56. **`Docs/src/specs/{doc-lifecycle-and-drift-policy,coding-standards}.md`** (Create) and **`Docs/src/specs/egm/README.md`** (Modify)
    *   **Scope**: Governance rules, `\{{#include ../../../Style.md}}` single-source coding standard, and EGM specification index updated with this finalized design document.
57. **`README.md`** (Modify)
    *   **Scope**: Repository entrypoint.
    *   **Changes**: Link to `Docs/src/SUMMARY.md`, document `tools/StageAssets.ps1`, and fix the stale `yindows` top-level shell command reference.

### Verification Plan

*   **Compilation / Build**:
    *   `cosmos build` (x64 primary gate) completes with 0 errors.
    *   `dotnet build .\tools\AssetSeeder\AssetSeeder.csproj -c Debug` completes with 0 errors.
    *   Optional secondary check: `dotnet build .\yggdrasilKernel.csproj -c Debug -r linux-arm64 --verbosity minimal` verified architecture-neutral.
*   **Host Unit Tests**:
    *   `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj` passes 100% of Registry A/B CRC32, PBKDF2/SHA-256, timezone clamping, PE/ELF/YAPP bounds-safety, and UI layout hit-test cases.
*   **Static Architecture & Documentation Hygiene**:
    *   `.\tools\VerifyArchitecture.ps1` exits 0 (zero forbidden layer edges, 100% folder-to-namespace parity, zero `Kernel -> PreOs` imports).
    *   PowerShell link/orphan verification script confirms every link in `Docs/src/SUMMARY.md` resolves and zero orphan `.md` files exist under `Docs/src/`; run `mdbook build Docs` if `mdbook` CLI is installed.
*   **QEMU End-to-End Integration Matrix (`.\run.ps1` with `-serial stdio`)**:
    1.  **Diskless / Unmounted `C:`**: Boots into `BootMenu` -> `PreOs` and graphical `LockScreen` -> `LoginScreen` (`SYSTEM` volatile default) -> `Desktop` using compiled fallbacks with structured serial warnings.
    2.  **Blank `Fat.C.img` + `Build\assets.seed.img`**: Auto-seeds `C:\Windows\...` on boot, renders `segoeui.ttf` and 1920x1080 PNG wallpapers within 512 MiB RAM, survives `DiskManager` wipe and re-seed on next boot.
    3.  **Legacy Upgrade + A/B Corruption**: Imports `C:\System\Settings\timezone.txt` once into `C:\Yindows\Config\system.reg.a`/`.b`; truncating `.a` recovers cleanly from `.b` on next boot.
    4.  **Full Interactive Session Round-Trip**: `BootMenu` (10s timeout & `Enter` skip) -> `LockScreen` (verify key does not leak) -> `LoginScreen` (`SYSTEM` empty password + passworded test user + invalid password error) -> `Desktop` (Start toggle, click-outside dismiss, `Lock`, `Sign Out`, `Return to PreOs`, `os inspect`, `os klog`, `os yindows` re-entry, `Shutdown` via `Power.Shutdown()`).

--------------------------------------------------------------------------------

*Drafted with EGM*
