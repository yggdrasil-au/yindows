# System Overview

* **Status:** Current / Phase 3 Wave 3
* **Scope:** High-level architecture, runtime model, and subsystem map for YggdrasilOS
* **Feature Coverage:** See [OS & Application Feature Matrix and Gaps](./feature-matrix.md) for current UX gaps (shortcuts, clipboard, context menus, encryption)
* **Primary Source Paths:** `src/Contracts/`, `src/Kernel/`, `src/PreOs/`, `src/OS/`, `src/UI/`, `src/Apps/`, `src/Boot/`, `src/Kernel.cs`

YggdrasilOS is a .NET 10 Cosmos Gen 3 operating system kernel compiled to a NativeAOT binary (`Cosmos.Sdk/3.0.101`). It boots via Limine in a Ring-0 single address space with dynamic EDID/VMSVGA framebuffer resolution (`1280x720` up to `3840x2160x32` with proportional `UiScaling`), targeting x64 as the primary architecture while keeping C# sources under `src/` architecture-neutral for ARM64 compilation.

## Core Design Principles

- **Windows-centered, non-Windows-bound internals**: Core kernel primitives (logging, VFS streams, block storage, clock, display ownership, input) have no knowledge of Win32, PE, or ELF structures. Windows conventions (drive letters, `C:\Windows\...` asset paths, `HKLM\`/`HKCU\` Registry semantics, local user accounts) live in the OS layer (`src/OS/`).
- **Acyclic 5-layer dependency model**: Source folders map 1:1 to file-scoped namespaces (`yggdrasilKernel.<Layer>.<Subsystem>`) across `Contracts` (Layer 0), `Kernel` (Layer 1), `PreOs` (Layer 2A) and `OS` (Layer 2B), `UI` (Layer 3), and `Boot` (Layer 4).
- **Reflection-free composition**: `src/Boot/KernelServices.cs` wires all subsystem interfaces at compile time with zero reflection or dynamic container scanning, compatible with NativeAOT trimming.
- **Separated recovery and graphical shell**: `PreOs` operates independently of `OS` concrete implementations and `UI`, allowing disk management, diagnostics, and Registry recovery even when `C:` is unmounted or blank.
- **Isolated graphical screens**: `LockScreen`, `LoginScreen`, and `Desktop` are separate `IUiScreen` modules under `src/UI/` with no direct references to each other, sharing one compositor backbuffer managed by `UiSessionHost`.

## Subsystem Map

| Layer | Folder | Responsibilities |
| --- | --- | --- |
| Layer 0 | `src/Contracts/` | Zero-dependency interfaces, DTOs, enums, `EdidParser`, and `Fat32SpaceParser` for `Boot`, `Kernel`, `OS`, and `UI`. |
| Layer 1 | `src/Kernel/` | Hardware clock, `Power.Shutdown()` control, `DisplayModeController` (EDID/VMSVGA telemetry), `KernelLogger`, `DiskFormatter`, `YVolumeManager`/`YindowsIO`, and `NetworkClock`. |
| Layer 2A | `src/PreOs/` | 10-second `BootMenuController`, `PreOsShell` command interpreter, `PreOsConsoleLogSink`, `DiskManagerCli`, and `DiskSpaceQuery`. |
| Layer 2B | `src/OS/` | Canonical paths (`OsPaths`), crash-safe A/B `OsRegistryService`, `AccountService` (`SYSTEM` default + `UAC-Only` admins, managed PBKDF2-HMAC-SHA256), `SessionManager`, `TimeService`, `AssetSeederService`, `AssetService`, `PowerShellEngine`, and execution-layer placeholders. |
| Layer 3 | `src/UI/`, `src/Apps/` | `SharedCompositor` (`DirtyRegionTracker`, `SetClipRect`, `UiScaling`), `LiveBackgroundController`/`LiveBackgroundEngine`, `InputRouter`, `LayoutPrimitives`, `FallbackAssets`, `UI.WindowManager`, isolated `BootMenuView`/`LockScreenView`/`LoginScreenView`/`DesktopView`, `UiSessionHost`, and Contracts-only GUI apps (`Settings`, `FileExplorer`, `SystemMonitor`, `PowerShell`, `Installer`). |
| Layer 4 | `src/Boot/` | Compile-time typed `KernelServices` container and `BootCoordinator` main loop invoked by `src/Kernel.cs`. |

## Current Ring-0 Boundaries

Currently, the kernel itself runs as native `x86-64` code in Ring 0 with no MMU user-mode process isolation, hardware syscall boundary, or per-file ACL enforcement (`SYSTEM` and `Admin` hold full privileges, while `Standard` users require UAC elevation for administrative actions). External WebAssembly (`.wasm`), `x86-64` Windows PE32+ (`.exe`), and `x86-64` Linux ELF64 (`.elf`) executables run safely inside pure-managed Ring-0 software sandboxes under `src/OS/Execution/` (see [External Execution Runtime](./execution-runtime.md)). Hardware Ring-0/Ring-3 privilege isolation and native `x86-64` guest execution are planned for Phase 3 Waves 4–6 in [Privilege Isolation and Syscall Boundaries](../concepts/privilege-isolation-and-syscalls.md) and [Phase 3 Milestone Tracker](../active/phase-3-tracker.md).
