# Execution-Layer Boundaries

* **Status:** Architecture Contract / Phase 3 Waves 1–3 (Ring-3 Native x64 Seam Planned)
* **Scope:** Windows-centered, non-Windows-bound binary detection, pluggable OS personality dispatch, process contracts, and planned dual-backend execution seam

YggdrasilOS adopts Windows conventions (drive letters, `C:\Windows\...`, `OsRegistry`) at the OS layer without hardcoding PE or Win32 semantics into Layer 0 (`Contracts`) or Layer 1 (`Kernel`). Phase 1 introduces a narrow executable inspection and personality dispatch seam under `src/Contracts/OS/ExecutionContracts.cs` and `src/OS/Execution/`.

## Design Boundary

```text
  PreOs (`os inspect <path>`) / Future Loader
                     |
                     v
         IExecutableDispatcher
                     |
        +------------+------------+
        v                         v
IExecutableFormatDetector    IOsPersonality[]
  (BinaryHeaderDetector)       - WasmPersonality (Implemented — Phase 3 Wave 1)
                               - WindowsPePersonality (PE32+ x86-64 Executed via Win32 Sandbox — Waves 2–3; PE32 stub)
                               - LinuxElfPersonality (ELF64 x86-64 Executed via Linux Sandbox — Wave 3; ELF32 stub)
                               - YggdrasilNativePersonality (Stub)
```

- **No speculative Ring-3 abstractions**: Phase 1 explicitly avoids fake syscall tables, virtual address-space structs, or process schedulers before hardware MMU support exists.
- **Pluggable format support**: Adding a new executable format or OS personality requires implementing `IOsPersonality` (and extending `IExecutableFormatDetector` if a new container format is added) without modifying `Kernel`, `PreOs`, or `UI`.

## Execution & Process Contracts (`ExecutionContracts.cs`, `ProcessContracts.cs`)

- **`ExecutableFormat`**: `Unknown`, `Pe32`, `Pe32Plus`, `Elf32`, `Elf64`, `YggdrasilNativeManifest`, `Wasm`.
- **`ExecutableProbeInfo`**: `Path`, `Format`, `TargetArchitecture`, `SubsystemHint`, `IsValidHeader`, `DiagnosticMessage`.
- **`ExecutionStatus`**: `NotExecutedInPhase1`, `UnsupportedFormat`, `InvalidImage`, `Executed`, `LaunchedGui`, `RuntimeTrap`, `Terminated`.
- **`ExecutionDispatchResult`**: `Handled`, `PersonalityName`, `Status`, `ProbeInfo`, `Message`.
- **`ProcessContracts.cs`**: `IProcessManager`, `ProcessStartRequest`, `ProcessInfo`, `ProcessExecutionResult`, `ProcessState` (`Running`, `Exited`, `Trapped`, `Terminated`), `ProcessKind` (`Console`, `Gui`), and `IConsoleHostLauncher` for delegating console executables to a terminal window with a single PID.

## Bounds-Safe Header Detection and Stub Personalities

`BinaryHeaderDetector` reads at most `4096` bytes from the target file and validates every offset before indexing:

- **PE32 / PE32+**: Checks `MZ` (`0x5A4D`), bounds-validates `e_lfanew` within the read buffer, verifies `PE\0\0`, extracts COFF `Machine`, and distinguishes Optional Header magic `0x10B` (`Pe32`) vs. `0x20B` (`Pe32Plus`).
- **ELF32 / ELF64**: Checks `0x7F 'E' 'L' 'F'`, validates `EI_CLASS` (`1` = `Elf32`, `2` = `Elf64`), and extracts `e_machine` respecting `EI_DATA` endianness.
- **Native Manifest Placeholder**: Detects `# YAPP-MANIFEST` text headers.
- **Malformed Inputs**: Zero-byte, truncated, or out-of-range `e_lfanew` inputs return `IsValidHeader = false` without throwing exceptions.

`WasmPersonality` (Wave 1), `WindowsPePersonality` for `PE32+ (x86-64)` (Waves 2–3), and `LinuxElfPersonality` for `ELF64 (x86-64)` (Wave 3) return `ExecutionStatus.Executed` and delegate runtime execution to `ProcessManager` (`WasmInterpreter` or the shared `X64CpuEmulator` + `X64VirtualMemory`). Remaining stub personalities (`Pe32`, `Elf32`, `YggdrasilNativePersonality`) return `ExecutionStatus.NotExecutedInPhase1`.

## Dual-Backend Seam & Hardware-Ready Contracts (Implemented in P3-W3.5; NativeRing3X64 Planned for Waves 4–6)

`ProcessManager` now executes `x86-64` guest images through `IX64ExecutionBackend` (`src/OS/Execution/X64/X64ExecutionBackend.cs`), backed by Layer-0 contracts in `src/Contracts/OS/ExecutionBackendContracts.cs` (`ExecutionBackendKind`, `MemoryProtection`, `HandleKind`, `HandleRights`, `ProcessHandleEntry`, `ExecutionBackendInfo`, `IAddressSpace`, `IHandleTable`, `ISyscallGate`):

- **`SoftwareX64ExecutionBackend`** (`src/OS/Execution/X64/`): Implemented default pure-managed fuel-limited interpreter retained permanently for host tests, deterministic debugging, and cross-architecture execution.
- **`X64SoftwareAddressSpace`** (`src/OS/Execution/X64SoftwareAddressSpace.cs`): Adapts `X64VirtualMemory` to `IAddressSpace` with canonical lower-half user-pointer validation (`0x0000_7FFF_FFFF_F000UL` limit, rejecting null, higher-half kernel addresses, unmapped ranges, and wrap-around).
- **`ProcessHandleTable`** (`src/OS/Execution/ProcessHandleTable.cs`): Bounded (`256` slots) rights-enforced `IHandleTable` with non-widening duplication.
- **`NativeRing3X64`** *(planned)*: Hardware MMU + `SYSCALL`/`SYSRET` backend executing unmodified `x86-64` ELF64 (Wave 5) and PE32+ (Wave 6) images directly in Ring 3 while reusing existing loaders, `Compat\` overlays, and syscall/API dispatchers.

See [Reusable Modules and Portability Tiers](./reusable-modules.md), [Privilege Isolation and Syscall Boundaries](../concepts/privilege-isolation-and-syscalls.md), and [Phase 3 Milestone Tracker](../active/phase-3-tracker.md).
