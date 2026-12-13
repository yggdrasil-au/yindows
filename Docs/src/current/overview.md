# System Overview

* **Status:** Current / Phase 1 Baseline
* **Scope:** High-level architecture, runtime model, and subsystem map for YggdrasilOS Phase 1
* **Primary Source Paths:** `src/Contracts/`, `src/Kernel/`, `src/PreOs/`, `src/OS/`, `src/UI/`, `src/Boot/`, `src/Kernel.cs`

YggdrasilOS is a .NET 10 Cosmos Gen 3 operating system kernel compiled to a NativeAOT binary (`Cosmos.Sdk/3.0.89`). It boots via Limine in a Ring-0 single address space at a fixed `1920x1080x32` linear framebuffer resolution, targeting x64 as the primary architecture while keeping C# sources under `src/` architecture-neutral for ARM64 compilation.

## Core Design Principles

- **Windows-centered, non-Windows-bound internals**: Core kernel primitives (logging, VFS streams, block storage, clock, display ownership, input) have no knowledge of Win32, PE, or ELF structures. Windows conventions (drive letters, `C:\Windows\...` asset paths, `HKLM\`/`HKCU\` Registry semantics, local user accounts) live in the OS layer (`src/OS/`).
- **Acyclic 5-layer dependency model**: Source folders map 1:1 to file-scoped namespaces (`yggdrasilKernel.<Layer>.<Subsystem>`) across `Contracts` (Layer 0), `Kernel` (Layer 1), `PreOs` (Layer 2A) and `OS` (Layer 2B), `UI` (Layer 3), and `Boot` (Layer 4).
- **Reflection-free composition**: `src/Boot/KernelServices.cs` wires all subsystem interfaces at compile time with zero reflection or dynamic container scanning, compatible with NativeAOT trimming.
- **Separated recovery and graphical shell**: `PreOs` operates independently of `OS` concrete implementations and `UI`, allowing disk management, diagnostics, and Registry recovery even when `C:` is unmounted or blank.
- **Isolated graphical screens**: `LockScreen`, `LoginScreen`, and `Desktop` are separate `IUiScreen` modules under `src/UI/` with no direct references to each other, sharing one compositor backbuffer managed by `UiSessionHost`.

## Subsystem Map

| Layer | Folder | Responsibilities |
| --- | --- | --- |
| Layer 0 | `src/Contracts/` | Zero-dependency interfaces, DTOs, and enums for `Boot`, `Kernel`, `OS`, and `UI`. |
| Layer 1 | `src/Kernel/` | Hardware clock, `Power.Shutdown()` control, `DisplayModeController`, `KernelLogger`, `DiskFormatter`, `YVolumeManager`/`YindowsIO`, and `NetworkClock`. |
| Layer 2A | `src/PreOs/` | 10-second `BootMenuController`, `PreOsShell` command interpreter, `PreOsConsoleLogSink`, `DiskManagerCli`, and background `DiskSpaceQuery`. |
| Layer 2B | `src/OS/` | Canonical paths (`OsPaths`), crash-safe A/B `OsRegistryService`, `AccountService` (`SYSTEM` default, managed PBKDF2-HMAC-SHA256), `SessionManager`, `TimeService`, `AssetSeederService`, `AssetService`, and execution-layer placeholders. |
| Layer 3 | `src/UI/` | `SharedCompositor`, `InputRouter`, `LayoutPrimitives`, `FallbackAssets`, isolated `LockScreenView`/`LoginScreenView`/`DesktopView`, and `UiSessionHost`. |
| Layer 4 | `src/Boot/` | Compile-time typed `KernelServices` container and `BootCoordinator` main loop invoked by `src/Kernel.cs`. |

## Phase 1 Boundaries

In Phase 1, all code executes in Ring 0 with no MMU user-mode process isolation, syscall boundary, or per-file ACL enforcement (`SYSTEM` holds full privileges). Executable format detection and OS personality dispatch exist as bounds-safe inspection contracts (`NotExecutedInPhase1`) rather than a live program loader.
