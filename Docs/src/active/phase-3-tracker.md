# Phase 3 Milestone Tracker

* **Status:** In Progress / Phase 3 Waves 1–3 Complete; Waves 4–6 Planned (Ring-0/Ring-3 & Native x64)
* **Scope:** External execution runtime (WASM, Win32 PE32+, Linux ELF64), Ring-0/Ring-3 hardware isolation, hardware syscalls, and native hardware `x86-64` execution
* **Related Plans:** [Privilege Isolation and Syscall Boundaries](../concepts/privilege-isolation-and-syscalls.md) · [External Execution Runtime](../current/execution-runtime.md)

Phase 3 delivers arbitrary external executable support in two stages: first through pure-managed Ring-0 software sandboxes (Waves 1–3.5) for immediate memory safety and host-side testing, and then through hardware-enforced Ring-0/Ring-3 privilege isolation and native `x86-64` execution (Waves 4–6).

## Completed Waves (Software Sandboxes — Waves 1–3.5)

| Milestone | Scope | Key Deliverables | Verification State |
| --- | --- | --- | --- |
| **P3-W1** | WebAssembly 1.0 Runtime (`.wasm`) | Pure managed fuel-limited VM (`WasmBinaryDecoder`, `WasmInstance`, `WasmInterpreter`), `ProcessManager`, Yggdrasil Console + GUI syscall ABI, 3 staged samples (`hello.wasm`, `sysinfo.wasm`, `bounce.wasm`), PowerShell/PreOS/File Explorer/System Monitor integration | Implemented & verified (`Phase3WasmExecutionTests`, `VerifyArchitecture.ps1`, `cosmos build`) |
| **P3-W2** | Win32 PE32+ Sandbox (`.exe`) | `Pe32PlusLoader`, `Win32SandboxEnvironment` (`C:\Yindows\Compat\Windows\<SandboxId>\drive_c\` isolation), `Win32DialogWindowClient` (`MessageBoxA/W`), initial `#![no_std]` Rust sample binaries | Implemented & verified (`Phase3Win32SandboxTests`, `VerifyArchitecture.ps1`, `cosmos build`) |
| **P3-W3** | Shared `X64` VM, Expanded Win32 & Linux ELF64 (`.elf`) | Extracted shared `src/OS/Execution/X64/` (`X64VirtualMemory`, `X64CpuEmulator`), private `Win32SandboxRegistry` (`reg\sandbox.reg`), expanded Win32 APIs (`Win32Kernel32Api`, `Win32NtApi`, `Win32ExtraApi`, `Win32AppWindowClient` GDI canvas), Linux ELF64 sandbox (`Elf64Loader`, `LinuxSandboxEnvironment`, `LinuxSyscallDispatcher` 130+ syscalls), 8 Win32 + 6 Linux staged samples | Implemented & verified (`Phase3Win32SandboxTests`, `Phase3LinuxElfSandboxTests`, `cosmos build`) |
| **P3-W3.5** | Execution-Layer Structural Refactor, Dual-Backend Seam & Code Quality Baseline | Introduced `Win32CallArgs`, split `Win32UserAdvapiCrtApi` into `Win32UserGdiApi`/`Win32AdvapiApi`/`Win32CrtApi`, split `Win32Kernel32Api` into 5 subsystem files (`Io`/`File`/`Process`/`Memory`/`System`) and `LinuxSyscallDispatcher` into `LinuxFileSyscalls`/`LinuxProcessMemorySyscalls`, split SSE/SSE2 into `X64CpuEmulator.Sse.cs` with `DecodedPrefixes`, added `ExecutionBackendContracts.cs` (`IAddressSpace`, `IHandleTable`, `ISyscallGate`), `IX64ExecutionBackend`/`SoftwareX64ExecutionBackend`, `ProcessHandleTable`, `X64SoftwareAddressSpace`, strict `VerifyArchitecture.ps1` portable sub-module isolation, `EngineNet`-style module READMEs, Cosmos `3.0.111` upgrade, and recorded [Code Quality Analysis](../specs/code-quality-analysis.md) | Completed & verified (`VerifyArchitecture.ps1`, `dotnet test`, `CodebaseAnalyzer`, `cosmos build`) |

## Planned Waves (Ring-0/Ring-3 Hardware Isolation & Native x64 — Waves 4–6)

| Milestone | Scope | Key Deliverables | Primary Verification Gate |
| --- | --- | --- | --- |
| **P3-W4** | Ring-0 Hardware Foundation, MMU Paging & Preemption | Align with Cosmos Gen 3 Userland (`CosmosOS/Cosmos` #3271): Layer-1 x64 `GDT`/`TSS`/`IST` (Ring 0 & Ring 3 descriptors, `TSS.RSP0`, `#DF`/`NMI` `IST`), 4-level per-process `IAddressSpace` page tables with strict `W^X` (`U/S`, `NX`/`XD`), higher-half kernel / lower-half user layout, `#PF`/`#GP`/`#UD`/`#DE` Ring-3 fault containment, preemptive timer scheduling (`SchedulerManager`), and HAL `RDRAND` CSPRNG | Canary Ring-3 probe runs under QEMU, faults cleanly into `ProcessState.Trapped`, and is preempted on infinite loops without stalling Ring 0 |
| **P3-W5** | Hardware `SYSCALL`/`SYSRET` ABI & Native Ring-3 x64 Linux ELF64 | Configure `IA32_EFER.SCE`, `IA32_STAR`, `IA32_LSTAR`, `IA32_FMASK`; implement `CopyFromUser`/`CopyToUser` canonical lower-half validation; per-process integer handle tables; `IA32_FS_BASE` (`arch_prctl`); introduce `IExecutionBackend` (`SoftwareX64` vs. `NativeRing3X64`) behind `ProcessManager`; route native hardware `SYSCALL` into existing `LinuxSyscallDispatcher` + `LinuxSandboxEnvironment` | All 6 `Samples/linux/*.elf` run natively in Ring 3 in QEMU with stdout/exit-code parity against `SoftwareX64`, plus negative fault/bad-pointer tests |
| **P3-W6** | Native Ring-3 x64 Win32 PE32+, Shared-Surface IPC & ACLs | Map Ring-3 TEB/PEB (`IA32_GS_BASE` + `SWAPGS` on kernel entry); resolve IAT / `GetProcAddress` to Ring-3 user-mode stub thunks or shim DLLs calling the Win32 syscall gate into `Win32Kernel32Api`, `Win32UserGdiApi`, `Win32AdvapiApi`, `Win32CrtApi`, `Win32NtApi`, `Win32ExtraApi`, and `Win32SandboxRegistry`; shared-memory pixel buffers for GUI apps; enforce non-interactive `SYSTEM` and per-object VFS/Registry ACLs at the syscall boundary | All 8 `Samples/win/*.exe` run natively in Ring 3 in QEMU (including `msgbox_win.exe` & `win_canvas.exe` GUI IPC), plus negative ACL and privilege-isolation checks |

## Verification Criteria (Phase 3 Waves 4–6)

1. **Host CI Gates Stay Green (`SoftwareX64` Retained)**: `pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\VerifyArchitecture.ps1`, `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`, `CodebaseAnalyzer`, and `mdbook build Docs` continue passing without requiring a VM.
2. **Backend Parity**: Every sample binary under `Samples/linux/` and `Samples/win/` produces matching stdout, exit codes, and sandboxed filesystem/Registry side effects under both `SoftwareX64` and `NativeRing3X64`.
3. **Negative Hardware Isolation Suite (QEMU)**:
   - Ring-3 `HLT`, `CLI`, or control-register writes trap via `#GP` into `ProcessState.Trapped`.
   - Null/unmapped user reads/writes and higher-half kernel address probes trap via `#PF` into `ProcessState.Trapped` with full page and handle reclamation.
   - Invalid kernel-space syscall buffer pointers return `-EFAULT` / `STATUS_ACCESS_VIOLATION` without faulting Ring 0.
   - Infinite-loop Ring-3 binaries are preempted by timer interrupts and remain killable from `PowerShell` / `System Monitor`.
