# Privilege Isolation and Syscall Boundaries

> **Status:** Concept / Exploratory — Planned for Phase 3 Waves 4–6 (Not Yet Implemented)
>
> The YggdrasilOS kernel itself already compiles to native `x86-64` machine code running in Ring 0 (`Cosmos.Sdk/3.0.101`, .NET 10 NativeAOT, Limine). External WebAssembly, Win32 PE32+, and Linux ELF64 executables currently run inside **pure-managed Ring-0 software sandboxes** rather than hardware-isolated Ring-3 processes.

## Current Execution Baseline (Phase 3 Waves 1–3)

YggdrasilOS separates **kernel execution** from **guest binary execution**:

- **Native `x86-64` Ring-0 kernel**: Cosmos Gen 3 compiles `src/` directly into a single native `x86-64` (and ARM64-capable) NativeAOT kernel binary executing in Ring 0 (`CPL=0`) inside a single shared address space. `AccountService` and `SessionManager` enforce logical identity (`SYSTEM`, `Admin`, `Standard`), while `DisplayModeController` and `UiSessionHost` enforce software module boundaries rather than hardware memory protection.
- **Ring-0 software guest interpreters (`src/OS/Execution/`)**: External `.wasm` modules execute inside `WasmInterpreter` (`<= 4 MiB` linear memory), and external `x86-64` Windows PE32+ (`.exe`) and Linux ELF64 (`.elf`) binaries execute inside the shared pure-managed `X64CpuEmulator` + `X64VirtualMemory` backend (`src/OS/Execution/X64/`). See [External Execution Runtime](../current/execution-runtime.md).

### Why Software Emulation Was Built First

Running unmodified guest binaries inside a pure-managed interpreter was chosen as a safe stepping stone before Ring-3 hardware primitives exist:

1. **Instant memory safety without an MMU**: Guest reads, writes, heaps, stacks, and dynamic regions are bounds-checked inside `X64VirtualMemory` or `WasmInstance`, so a buggy or malicious binary traps cleanly instead of corrupting kernel RAM.
2. **Deterministic fuel & fault limits**: Instruction budgets catch infinite loops without needing preemptive hardware timer switching out of Ring-3 threads.
3. **Direct C# syscall & import interception**: `SYSCALL` instructions and synthetic IAT thunk calls route straight into `LinuxSyscallDispatcher` and the Win32 API modules without low-level assembly trampolines or ABI switching.
4. **Host-side CI testability**: `Phase3WasmExecutionTests`, `Phase3Win32SandboxTests`, and `Phase3LinuxElfSandboxTests` execute real compiled binaries inside `dotnet test` with zero VM overhead.

### Why Dedicating a CPU Core Does Not Isolate the OS

Assigning an application to its own physical CPU core **cannot** protect the OS from crashing or being hijacked. All CPU cores in a symmetric multiprocessor (SMP) machine share the same physical RAM and hardware buses: an unprivileged bug running on Core 1 in Ring 0 can still overwrite kernel memory owned by Core 0 or execute privileged instructions (e.g., `HLT`, `CLI`, port I/O, or modifying control registers). True isolation requires **CPU-enforced privilege levels** (`CPL=3` on x64 / `EL0` on ARM64), **per-process MMU page tables**, and **timer-interrupt preemption**.

---

## Hardware Privilege Architecture (Ring 0 vs. Ring 3 & ARM64 Parity)

```text
+-----------------------------------------------------------------------+
| Ring -1 (Hardware Virtualization — Hypervisor: QEMU / WHPX / VBox)    |
|  +-----------------------------------------------------------------+  |
|  | Ring 0 / CPL=0 (ARM64 EL1) — YggdrasilOS Kernel & Core Services |  |
|  |  - Layer 1 (src/Kernel/): GDT/TSS/IST, MMU pager, fault traps,  |  |
|  |    SYSCALL/SYSRET (SVC #0), timer preemption, HAL, VFS, display |  |
|  |  - Layer 2B (src/OS/): ProcessManager, handle/ACL checks,       |  |
|  |    Win32/Linux compat dispatchers, OsRegistry, AccountService   |  |
|  +-------------------------------+---------------------------------+  |
|                                  |  SYSCALL / SYSRET  (x64)           |
|                                  |  SVC #0            (ARM64)         |
|                                  v                                    |
|  +-----------------------------------------------------------------+  |
|  | Ring 3 / CPL=3 (ARM64 EL0) — Isolated User-Mode Processes       |  |
|  |  - Native x86-64 Linux ELF64 (.elf)  [Phase 3 Wave 5]           |  |
|  |  - Native x86-64 Win32 PE32+ (.exe)  [Phase 3 Wave 6]           |  |
|  |  - Native Yggdrasil (.yapp) & out-of-process UI/Apps [Phase 4]  |  |
|  +-----------------------------------------------------------------+  |
+-----------------------------------------------------------------------+
```

- **Why Rings 1 and 2 are intentionally unused**: Like Windows and Linux, YggdrasilOS uses a two-level privilege model (`Ring 0` kernel vs. `Ring 3` userland). Avoiding Rings 1 and 2 eliminates unnecessary descriptor/transition complexity and preserves direct 1:1 parity with ARM64 Exception Levels (`EL1` kernel vs. `EL0` userland).
- **5-layer DAG placement**:
  - **Layer 0 (`src/Contracts/Kernel/`, `src/Contracts/OS/`)**: Architecture-neutral interfaces (`IAddressSpace`, `ISyscallDispatcher`, `IExecutionBackend`, handle/fault DTOs).
  - **Layer 1 (`src/Kernel/`)**: Hardware-specific x64/ARM64 GDT/TSS/IST setup, page-table management, `SYSCALL`/`SVC` entry trampolines, CPU fault recovery, preemptive scheduler hooks, and `RDRAND`/`RNDR` entropy.
  - **Layer 2B (`src/OS/Execution/`)**: Process lifecycle (`ProcessManager`), per-process handle/capability tables, ACL validation, `SoftwareX64` vs. `NativeRing3X64` backends, and existing PE32+/ELF64 loaders and API dispatchers.
- **Upstream Cosmos Gen 3 alignment (`CosmosOS/Cosmos` #3271 — Userland)**: The planned Layer-1 primitives mirror Cosmos Gen 3's upstream userland architecture: higher-half kernel layout (x64 HHDM and ARM64 higher-half leaving `TTBR0` free for user processes), a platform-agnostic pager API for x64 and ARM64, per-process integer handle tables, a core syscall routing layer, and validated user-pointer copy helpers.

---

## Six Hardware & Kernel Prerequisites for Ring-3 Isolation

Moving external binaries and future built-in apps out of Ring 0 requires six concrete hardware-backed capabilities:

1. **GDT, TSS & `IST` (x64)**:
   - Configure Ring-0 (`CPL=0`) and Ring-3 (`CPL=3`) code/data segment descriptors ordered for `SYSCALL`/`SYSRET` (`IA32_STAR`).
   - Maintain a per-CPU Task State Segment (`TSS`) with `RSP0` pointing to the active thread's Ring-0 kernel stack for interrupts and exceptions arriving from Ring 3.
   - Assign dedicated Interrupt Stack Table (`IST`) stacks for critical faults (`#DF`, `NMI`, `#MC`) so stack corruption cannot trigger a triple fault.
2. **Per-Process Virtual Address Spaces (MMU Page Tables & W^X)**:
   - 4-level paging (`PML4` loaded via `CR3` on x64; `TTBR0_EL0` on ARM64) giving every process an isolated lower-half virtual address space while mapping the kernel solely in the supervisor-only higher half (`U/S = 0`).
   - Enforce Write-XOR-Execute (`W^X`) using `R/W` and `NX`/`XD` page bits across code, read-only data, heap, stack, TEB/TLS, and shared IPC regions.
   - Track owned physical frames per process so exit, trap, or `KillProcess` cleanly unmaps page tables and reclaims all memory.
3. **Hardware Syscall Boundary & User-Pointer Validation**:
   - **x64**: Enable `IA32_EFER.SCE`, configure `IA32_STAR`, `IA32_LSTAR`, and `IA32_FMASK`; preserve ABI conventions (`rax` syscall number; `rdi, rsi, rdx, r10, r8, r9` arguments; `rcx`/`r11` saved across `SYSCALL`/`SYSRET`).
   - **ARM64**: Route `SVC #0` through `VBAR_EL1` (`x8` syscall number; `x0..x5` arguments).
   - **Mandatory `CopyFromUser` / `CopyToUser`**: Kernel syscall handlers must never dereference raw user pointers directly; every pointer and byte range is validated to lie strictly inside mapped, canonical lower-half user pages belonging to the calling process before reading or writing kernel VFS, Registry, or compositor memory.
4. **User-Mode Fault Containment & Recovery**:
   - Exception handlers for `#PF` (Page Fault), `#GP` (General Protection Fault), `#UD` (Invalid Opcode), and `#DE` (Divide Error) inspect the faulting privilege level (`CS & 3 == 3` on x64 / `EL0` on ARM64).
   - **Ring-3 fault**: Transition only the offending PID to `ProcessState.Trapped`, record vector/error code/`CR2`/faulting `RIP` in `IKernelLog`, close handles, reclaim pages, notify any attached window/console host, and keep the kernel and desktop running.
   - **Ring-0 fault**: Treat as a fatal kernel bug — log full diagnostic dump to serial/`IKernelLog` and halt safely.
5. **Preemptive Timer Interrupts & Multicore Scheduling**:
   - Drive preemptive Ring-3 context switching from hardware timer interrupts (`SchedulerManager` / `IScheduler`) so an infinite loop in a native binary yields on quantum expiry and never freezes the UI or shell.
   - Once Ring 3 + MMU isolation are active, SMP core affinity scheduling can safely spread user processes across cores without risking shared-RAM corruption.
6. **Per-Process Handle & Capability Tables**:
   - Replace direct managed object references exposed to guests with kernel-validated integer handles scoped per process and security token (covering files, pipes, registry overlays, sync objects, IPC channels, and window surfaces).

---

## Dual-Backend Execution Plan: Software `X64` Sandbox → Native Hardware Ring-3 x64

Rather than throwing away `X64CpuEmulator`, YggdrasilOS introduces an `IExecutionBackend` seam behind `ProcessManager` supporting two complementary backends:

| Backend | Status | Purpose |
| --- | --- | --- |
| **`SoftwareX64`** (`X64CpuEmulator` + `X64VirtualMemory`) | **Implemented** (Phase 3 Waves 2–3) | Permanently retained for host-side `dotnet test` CI, deterministic fuel-bounded debugging, and cross-architecture execution (e.g., running `x86-64` binaries on ARM64 builds). |
| **`NativeRing3X64`** (hardware MMU + `SYSCALL`/`SYSRET`) | **Planned** (Phase 3 Waves 5–6) | Runs unmodified `x86-64` guest instructions directly on the physical CPU in Ring 3 while reusing existing loaders, compatibility overlays, and API/syscall dispatchers. |

### Per-Format Transition Path

- **Linux ELF64 (`.elf`) — Phase 3 Wave 5**:
  - `Elf64Loader` maps `PT_LOAD` segments (`ET_EXEC` and `ET_DYN` PIE with `R_X86_64_RELATIVE`; `PT_INTERP` dynamic linker deferred to Phase 4) directly into Ring-3 MMU pages with `W^X` permissions.
  - Program `IA32_FS_BASE` for TLS (`arch_prctl`), populate the System V AMD64 stack (`argc`/`argv`/`envp`/`auxv`), and enter the image via `SYSRET`.
  - Hardware `SYSCALL` traps into `IA32_LSTAR` → Ring-0 trampoline → existing `LinuxSyscallDispatcher` and `LinuxSandboxEnvironment` (`C:\Yindows\Compat\Linux\<SandboxId>\rootfs\`).
- **Windows PE32+ (`.exe`) — Phase 3 Wave 6**:
  - `Pe32PlusLoader` maps PE sections with `W^X` into Ring-3 MMU pages and allocates a real Ring-3 TEB/PEB pointed to by `IA32_GS_BASE` (using `SWAPGS` on Ring-3/Ring-0 transitions).
  - Resolve IAT imports and `GetProcAddress` lookups to Ring-3 user-mode stub thunks (or user-mapped shim DLLs such as `ntdll.dll`, `kernel32.dll`, `user32.dll`) that issue YggdrasilOS native syscalls into existing `Win32Kernel32Api`, `Win32UserGdiApi`, `Win32AdvapiApi`, `Win32CrtApi`, `Win32NtApi`, `Win32ExtraApi`, and `Win32SandboxRegistry`.
  - GUI apps (`msgbox_win.exe`, `win_canvas.exe`) render into shared-memory pixel buffers exchanged via IPC with `Win32AppWindowClient` / `Win32DialogWindowClient` and the compositor.
- **Yggdrasil Native (`.yapp`, x64 / ARM64) — Phase 4**:
  - Native Ring-3 executables compiled directly against the YggdrasilOS syscall ABI.
  - Gradually migrate `src/Apps/*` and UI screens (`LockScreen`, `LoginScreen`, `Desktop`) out of Ring 0 via the existing `Contracts.*` and `IUiScreen` / `UiTransitionIntent` seams.
- **WebAssembly (`.wasm`)**:
  - Remains portable inside `WasmInterpreter` (optionally hosted inside a Ring-3 worker process or paired with a future AOT backend).

---

## Phased Rollout & QEMU Fault-Containment Verification

Full milestone tracking lives in [Phase 3 Milestone Tracker](../active/phase-3-tracker.md).

| Wave | Focus | Key Exit Gate |
| --- | --- | --- |
| **Phase 3 Wave 4** | Ring-0 hardware foundation (`GDT`/`TSS`/`IST`, `IAddressSpace` 4-level paging, W^X, `#PF`/`#GP` containment, preemptive timer scheduling, HAL `RDRAND`) | Ring-3 canary probe runs, triggers faults, and exits cleanly without crashing Ring 0 |
| **Phase 3 Wave 5** | Hardware `SYSCALL`/`SYSRET`, `CopyFromUser`/`CopyToUser`, handle tables, `IExecutionBackend`, native Ring-3 Linux ELF64 | All 6 `Samples/linux/*.elf` match `SoftwareX64` output natively in Ring 3 |
| **Phase 3 Wave 6** | Ring-3 TEB/PEB (`IA32_GS_BASE`/`SWAPGS`), Win32 IAT stub thunks/shim DLLs, shared-surface IPC, non-interactive `SYSTEM` & ACL checks | All 8 `Samples/win/*.exe` run natively in Ring 3 (including `msgbox_win.exe` & `win_canvas.exe`) |
| **Phase 4** | Native `.yapp` packages, dynamic `.so`/`.dll` loader, out-of-process UI/Apps, ARM64 `EL0`/`EL1` parity | Built-in apps run outside Ring 0 over IPC handles |

### Required Negative Hardware Isolation Tests (QEMU)

Every Ring-3 milestone must verify that misbehaving Ring-3 code cannot compromise Ring 0:

1. **Privileged instruction trap**: A Ring-3 binary executing `HLT`, `CLI`, or writing a control register triggers `#GP` → `ProcessState.Trapped`; the kernel and desktop remain responsive.
2. **Null / unmapped dereference**: Reading or writing `0x0` or an unmapped user address triggers `#PF` → `ProcessState.Trapped` with full page/handle cleanup.
3. **Kernel higher-half access**: Attempting to read or write any supervisor-only higher-half kernel address triggers `#PF` (`U/S` violation) → `ProcessState.Trapped`.
4. **Bad syscall pointers**: Passing kernel-space or overflowing buffer pointers into `SYSCALL` returns `-EFAULT` / `STATUS_ACCESS_VIOLATION` via `CopyFromUser`/`CopyToUser` without faulting Ring 0.
5. **Infinite loop preemption**: A non-terminating `jmp .` Ring-3 binary is preempted by the timer interrupt, remains killable via `Stop-Process` / `System Monitor`, and does not freeze input or rendering.

---

## Solitary-User Personal Device Model & UAC Elevation Accounts

YggdrasilOS targets personal devices (laptops, desktops, tablets) centered around a **single unprivileged primary user** plus separate **elevation/authorization-only administrator accounts**:

- **Interactive Standard User (`IsInteractive = true`, `PrivilegeLevel.Standard`)**: The everyday desktop login account does **not** hold unrestricted administrator privileges by default.
- **UAC / Elevation-Only Admin Accounts (`IsInteractive = false`, `PrivilegeLevel.Admin`)**: Hidden from `LoginScreen` so the user never logs directly into an admin desktop, yet verified via `IAccountService.VerifyCredentials(...)` whenever a UAC / `sudo`-style administrative action requires elevation *(implemented in software via `Settings -> Accounts`; reusable system-wide modal UAC dialog planned)*.
- **Toggleable Account Roles & Login Eligibility**: Administrators can toggle accounts between `Login` (`IsInteractive = true`) and `UAC-Only` (`IsInteractive = false`), provided at least one interactive login account remains active so the device can never lock itself out.
- **Future Elevation Password Policy**: Once password policies are enforced for elevation, restricting `SYSTEM` to `UAC-Only` or disabling empty-password UAC requires that at least one other password-protected `Admin` account exists so Standard sessions cannot become locked out of administrative elevation.

## Future ACL Enforcement and `SYSTEM` Separation

Once Ring-3 processes and syscall handle validation exist (Phase 3 Wave 6):

- **Non-interactive `SYSTEM` principal**: Reserve `SYSTEM` for non-interactive kernel/OS services (`IsInteractive = false`), enforcing that unprivileged `Standard` users can modify only their own profile/password while administrative operations require UAC elevation against an `Admin` / `System` principal.
- **Per-object ACL enforcement**: Enforce read/write/execute permissions on VFS paths, `OsRegistry` subtrees, and `C:\Yindows\Packages\` / `C:\Yindows\Compat\` prefixes at the syscall boundary.
- **Out-of-process UI surfaces**: Move `LockScreen`, `LoginScreen`, and `Desktop` into separate Ring-3 processes communicating with a privileged compositor/display server over IPC handles, preserving the `IUiScreen` and `UiTransitionIntent` seams introduced in Phase 1.
