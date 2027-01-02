# External Code Execution Runtime (WebAssembly 1.0, Win32 PE32+ & Linux ELF64 Sandboxes)

* **Status:** Implemented / Phase 3 Wave 1 (`.wasm`), Wave 2 (PE32+ `x86-64` `.exe`), Wave 3 (Unified `X64` VM + expanded Win32 APIs + Linux ELF64 `x86-64` `.elf`), Wave 3.5 (Structural refactor, Ring-3 dual-backend seam, portable sub-module isolation, Cosmos `3.0.111`)
* **Scope:** Pure managed WebAssembly 1.0 (`.wasm`) VM, shared `X64VirtualMemory` + `X64CpuEmulator` (incl. `X64CpuEmulator.Sse.cs`, `X64ExecutionBackend.cs`), `ExecutionBackendContracts.cs` (`IAddressSpace`, `IHandleTable`, `ISyscallGate`), `ProcessHandleTable`, `X64SoftwareAddressSpace`, expanded Win32 PE32+ sandbox (`Win32Kernel32*Api.cs`, `Win32UserGdiApi`, `Win32AdvapiApi`, `Win32CrtApi`, `Win32NtApi`, `Win32ExtraApi`, `Win32AppWindowClient`), Linux ELF64 sandbox (`Elf64Loader`, `LinuxSandboxEnvironment`, `LinuxSyscallDispatcher`, `LinuxFileSyscalls`, `LinuxProcessMemorySyscalls`), `ProcessManager`, and staged sample executables
* **Primary Source Paths:** `src/Contracts/OS/ProcessContracts.cs`, `src/OS/Execution/X64/`, `src/OS/Execution/Wasm/`, `src/OS/Execution/Win32/`, `src/OS/Execution/Linux/`, `src/OS/Execution/ProcessManager.cs`, `tools/AssetSeeder/`, `Samples/win/`, `Samples/linux/`

Phase 3 Wave 1 brings real arbitrary external code execution to YggdrasilOS by plugging a pure managed, fuel-limited, bounds-checked **WebAssembly 1.0 (`.wasm`)** runtime directly into the existing `IOsPersonality` execution layer.

## Why WebAssembly First?

- **Sandboxed inside Ring 0**: Linear memory is hard-capped at `64` pages (`4 MiB`), every load/store/syscall pointer is bounds-checked, call/value/control stacks are bounded, and every instruction consumes fuel — buggy or infinite-loop binaries trap cleanly instead of crashing the kernel.
- **Portable across OSes & toolchains**: Standard `.wasm` modules can be compiled from C, Rust, or Zig (e.g., `clang --target=wasm32 -nostdlib`) or generated directly in C#.
- **Zero Cosmos runtime plug dependencies**: `WasmBinaryDecoder`, `WasmInstance`, and `WasmInterpreter` use zero LINQ, zero reflection, and pure managed bit-twiddling helpers (`Clz`/`Ctz`/`PopCnt`) for NativeAOT compatibility.

## Components

| Component | Path | Responsibility |
| --- | --- | --- |
| `IProcessManager` / `ProcessInfo` | `src/Contracts/OS/ProcessContracts.cs` | PID tracking (`Running`, `Exited`, `Trapped`, `Terminated`), `Console` vs `Gui`, `Launch`, `KillProcess`, `ClearExitedProcesses` |
| `WasmBinaryDecoder` | `src/OS/Execution/Wasm/WasmBinaryDecoder.cs` | Validates `\0asm` v1 header, LEB128 readers, sections `0..11`, precomputed structured branch jump tables (`EndTargets`/`ElseTargets`) |
| `WasmInstance` | `src/OS/Execution/Wasm/WasmInstance.cs` | Sandboxed linear memory (`<= 4 MiB`), globals, indirect function table, active data segments, bounds-checked syscall helpers |
| `WasmInterpreter` | `src/OS/Execution/Wasm/WasmInterpreter.cs` | Full WebAssembly 1.0 MVP stack machine (`i32`/`i64`/`f32`/`f64`, control flow, memory ops, conversions), fuel limit, clean traps |
| `WasmSyscallContext` | `src/OS/Execution/WasmSyscallContext.cs` | Binds `"yggdrasil"` / `"env"` host imports for stdio, clock, PID, args, filesystem (protecting read-only & system files), GUI drawing, and input |
| `WasmGuiWindowClient` | `src/OS/Execution/WasmGuiWindowClient.cs` | Hosts modules exporting `ygg_render` in standard OS windows (`ygg_init`, `ygg_update(dtMs)`, `ygg_render()` with per-frame fuel caps and red trap fallback panel) |
| `ProcessManager` | `src/OS/Execution/ProcessManager.cs` | Allocates PIDs (starting at `100`), tracks up to `64` processes, dispatches Console & GUI `.wasm` modules, updates telemetry, handles `KillProcess` |

## Yggdrasil Syscall ABI (`"yggdrasil"` / `"env"`)

| Import Name | Signature | Behavior |
| --- | --- | --- |
| `stdout_write` / `stderr_write` | `(ptr, len) -> i32` | Appends UTF-8 output (64 KiB cap) |
| `exit` | `(code) -> ()` | Exits cleanly with `code` |
| `clock_utc_ms` | `() -> i64` | Current UTC Unix timestamp in milliseconds |
| `get_pid` | `() -> i32` | Running process PID |
| `get_arg_count` | `() -> i32` | Number of CLI arguments |
| `get_arg` | `(index, dstPtr, maxLen) -> i32` | Copies argument UTF-8 bytes into linear memory |
| `fs_read_file` | `(pathPtr, pathLen, dstPtr, maxLen) -> i32` | Reads up to `512 KiB` via `IFileSystemService` (`-1` on failure) |
| `fs_write_file` | `(pathPtr, pathLen, srcPtr, dataLen) -> i32` | Writes via `IFileSystemService` (blocks read-only volumes & protected system files) |
| `window_create` | `(titlePtr, titleLen, width, height) -> i32` | Sets requested GUI window title and dimensions (`240..1280` × `160..800`) |
| `window_set_title` | `(titlePtr, titleLen) -> ()` | Updates window title live |
| `window_width` / `window_height` | `() -> i32` | Active window client bounds dimensions |
| `gfx_fill_rect` | `(x, y, w, h, argb) -> ()` | Draws client-relative filled rectangle |
| `gfx_draw_rect` | `(x, y, w, h, argb, thickness) -> ()` | Draws client-relative outlined rectangle |
| `gfx_fill_circle` | `(cx, cy, r, argb) -> ()` | Draws client-relative filled circle |
| `gfx_draw_text` | `(ptr, len, x, y, fontSize, argb) -> ()` | Draws client-relative UTF-8 text |
| `input_mouse_x` / `input_mouse_y` | `() -> i32` | Client-relative mouse coordinates |
| `input_mouse_buttons` | `() -> i32` | Bitmask (`1` = left, `2` = leftJustPressed, `4` = right, `8` = rightJustPressed) |
| `input_last_key` | `() -> i32` | Last pressed ASCII char or `ConsoleKey` code |

## Sample `.wasm` Executables (`C:\Yindows\Samples\`)

Generated by `tools/AssetSeeder/WasmSampleBuilder.cs` and staged into both `Build\assets.seed.img` and `Build\LiveAssets\Yindows\Samples\`:

1. **`hello.wasm`** (`353` bytes, Console): Queries `get_pid()`, computes `Fibonacci(10) = 55` in a Wasm `loop`, formats decimal ASCII in linear memory, prints via `stdout_write`.
2. **`sysinfo.wasm`** (`549` bytes, Console + File Syscall): Reads CLI arg 0 (or defaults to `C:\Yindows\install.meta`) via `get_arg` and prints file contents via `fs_read_file`.
3. **`bounce.wasm`** (`755` bytes, Interactive GUI): Opens `"WASM Bounce Demo"` window (`520x340`), animates a bouncing cyan ball in `ygg_update`/`ygg_render`, and teleports the ball on left-click.

## Launching & Monitoring

- **PowerShell**: Run directly (`C:\Yindows\Samples\hello.wasm`), or use `Start-Process` (`run`/`exec`), `Get-Process` (`gproc`), and `Stop-Process <pid>` (`killproc`).
- **PreOS (`os` menu)**: `run <path> [args...]` (console-only) and `ps`.
- **File Explorer**: Double-click or right-click → **Run Executable** on `.wasm` files (GUI apps open in their own window; console apps launch inside a new **PowerShell** terminal window via `IConsoleHostLauncher` / `TerminalConsoleHostLauncher`, falling back to the preview pane only when no terminal host is available).
- **System Monitor**: Open the **Processes** tab to inspect PID, kind, state, exit code, linear memory KiB, instructions executed, **Kill Process**, and **Clear Exited**.

---

## Shared `x86-64` Engine (`src/OS/Execution/X64/`) (Phase 3 Wave 3)

Both the Win32 PE32+ and Linux ELF64 sandboxes share a single pure managed, fuel-limited `x86-64` execution engine:

- **`X64VirtualMemory`** (`src/OS/Execution/X64/X64VirtualMemory.cs`): Bounds-checked virtual memory (`StackBytes` `256 KiB`, `HeapBytes` `2 MiB` with bump + Linux `brk`, `TebBytes` `4 KiB`, dynamic `mmap`/`VirtualAlloc` region list capped at `8 MiB`, `FsBase`/`GsBase`, synthetic IAT thunk range, and `EntryReturnSentinel`).
- **`X64CpuEmulator`** (`src/OS/Execution/X64/X64CpuEmulator.cs`, `src/OS/Execution/X64/X64CpuEmulator.Sse.cs`): Fuel-limited interpreter with `SYSCALL` (`0x0F 0x05`), `FS:`/`GS:` prefixes, `LEAVE`, `PUSHFQ`/`POPFQ`, `CLC`/`STC`/`CMC`, `ENDBR64`, `BSWAP`, `CMPXCHG`, `XADD`, `SHLD`/`SHRD`, `BSF`/`TZCNT`, `BSR`/`LZCNT`, `POPCNT`, `REPE`/`REPNE` string ops (`MOVS`/`CMPS`/`STOS`/`LODS`/`SCAS`), pure managed 128-bit unsigned `DIV`, scalar & integer SSE/SSE2 (`MOVD`/`MOVQ`, `ADDSS`/`ADDSD`, `SUBSS`/`SUBSD`, `MULSS`/`MULSD`, `DIVSS`/`DIVSD`, `UCOMISS`/`UCOMISD`, `CVTSI2SD`/`CVTTSD2SI`, `PCMPEQB`/`PCMPEQD`, `PMOVMSKB`, `PSHUFD`, `PUNPCKL*`, `PSLLDQ`/`PSRLDQ`), and `InvokeCallback` for guest `WndProc` execution.

### Current Ring-0 Execution Boundary (Native Kernel vs. Software Guest Interpreter)

`yggdrasilKernel` itself already compiles via .NET 10 NativeAOT / Cosmos Gen 3 to **native `x86-64` machine code running in Ring 0**. External `.wasm`, PE32+ (`.exe`), and ELF64 (`.elf`) binaries currently run inside **pure-managed Ring-0 software interpreters** (`WasmInterpreter` and `X64CpuEmulator`) so memory bounds, instruction fuel, and syscall/API interception are enforced safely without hardware Ring-3 isolation. For the planned upgrade to hardware Ring-0/Ring-3 isolation (`GDT`/`TSS`/`IST`, MMU page tables, `SYSCALL`/`SYSRET`) and native `x86-64` guest execution, see [Privilege Isolation and Syscall Boundaries](../concepts/privilege-isolation-and-syscalls.md) and [Phase 3 Milestone Tracker](../active/phase-3-tracker.md).

---

## Win32 PE32+ (`x86-64` `.exe`) Compatibility Sandbox (Phase 3 Waves 2–3)

YggdrasilOS executes real Windows PE32+ (`x86-64`) `.exe` binaries inside a pure managed, fuel-limited, sandboxed compatibility layer without requiring Ring-3 MMU hardware paging or host Windows DLLs.

### Win32 Components (`src/OS/Execution/Win32/`)

| Component | Path | Responsibility |
| --- | --- | --- |
| `Pe32PlusLoader` | `src/OS/Execution/Win32/Pe32PlusLoader.cs` | `PeekSubsystem` + `Load` + dynamic `RegisterDynamicThunk` for `GetProcAddress` |
| `Win32SandboxRegistry` | `src/OS/Execution/Win32/Win32SandboxRegistry.cs` | Private per-sandbox hive at `C:\Yindows\Compat\Windows\<SandboxId>\reg\sandbox.reg` (never touches host `OsRegistry`) |
| `Win32SandboxEnvironment` | `src/OS/Execution/Win32/Win32SandboxEnvironment.cs` | Core sandbox state, env vars, virtual CWD, TLS/FLS slots, DLL normalization & router (`drive_c\` path isolation, blocks `..` escape) |
| `Win32CallArgs` | `src/OS/Execution/Win32/Win32CallArgs.cs` | Shared call-argument value struct passed into split Win32 API modules |
| `Win32Kernel32Api` | `src/OS/Execution/Win32/Win32Kernel32Api.cs` | Thin router delegating `kernel32`/`kernelbase` calls across `Win32Kernel32IoApi.cs` (console/pipes/mappings), `Win32Kernel32FileApi.cs` (files/dirs/find/paths), `Win32Kernel32ProcessApi.cs` (process/module/env/locale), `Win32Kernel32MemoryApi.cs` (heap/VirtualAlloc/TLS), and `Win32Kernel32SystemApi.cs` (time/sync/strings) |
| `Win32UserGdiApi` | `src/OS/Execution/Win32/Win32UserGdiApi.cs` | `user32`/`gdi32` windowing, dialogs, and retained-mode GDI drawing APIs |
| `Win32AdvapiApi` | `src/OS/Execution/Win32/Win32AdvapiApi.cs` | `advapi32` Registry, user/token, RNG, and `bcrypt` APIs |
| `Win32CrtApi` | `src/OS/Execution/Win32/Win32CrtApi.cs` | `msvcrt`/`ucrtbase`/`api-ms-win-crt-*` streams (`FILE*`), string/ctype, and CRT helpers |
| `Win32NtApi` | `src/OS/Execution/Win32/Win32NtApi.cs` | `ntdll.dll` native NT APIs (`RtlGetVersion`, `NtQuerySystemInformation`, `NtQueryInformationProcess`, `RtlInitAnsiString`/`UnicodeString`, `RtlAllocateHeap`, `RtlRandomEx`, `NtClose`) |
| `Win32ExtraApi` | `src/OS/Execution/Win32/Win32ExtraApi.cs` | `shlwapi`, `shell32`, `winmm`, `ole32`, `version`, `psapi`, `uxtheme`, `iphlpapi`, and offline `ws2_32` helpers |
| `Win32AppWindowClient` | `src/OS/Execution/Win32/Win32AppWindowClient.cs` | Retained-mode GDI window client for `CreateWindowExA/W` + `FillRect`/`Rectangle`/`TextOut`/`SetPixel` |
| `Win32DialogWindowClient` | `src/OS/Execution/Win32/Win32DialogWindowClient.cs` | Renders `user32!MessageBoxA/W` dialogs as native OS windows (`yggdrasil.win32.<pid>`) |

### Sample Windows `.exe` Binaries (`Samples/win/` → `C:\Yindows\Samples\Win\`)

Built with zero Windows SDK using local `#![no_std]` Rust (`rustc` + bundled `rust-lld.exe`, `raw-dylib` imports, and `Samples/win/win_crt.rs`):

```pwsh
.\Samples\win\BuildWinSamples.ps1
.\tools\StageAssets.ps1
```

1. **`hello_win.exe`** (`7,168` bytes, Console `CUI`): Calls `GetStdHandle`, `WriteFile`, `ExitProcess`; prints greeting and `Sum 1..10 = 55`.
2. **`sandbox_io.exe`** (`8,192` bytes, Console `CUI`): Writes and reads back `C:\Windows\win_test.txt` redirected to `C:\Yindows\Compat\Windows\sandbox_io\drive_c\Windows\win_test.txt`.
3. **`msgbox_win.exe`** (`2,560` bytes, GUI `WINDOWS`): Opens native `"Yggdrasil Win32 Sandbox"` dialog via `user32!MessageBoxA`.
4. **`win_sysinfo.exe`** (`9,728` bytes, Console `CUI`): Exercises private Registry (`RegCreateKeyExA`/`RegSetValueExA`/`RegQueryValueExA`), env vars, `GetSystemInfo`, `GetComputerNameA`, `GetUserNameA`, `GetProcAddress`, `HeapAlloc`, `GetSystemTime`, and `FindFirstFileA`/`FindNextFileA`.
5. **`win_canvas.exe`** (`3,584` bytes, GUI `WINDOWS`): Calls `CreateWindowExA`, `ShowWindow`, `GetDC`, `CreateSolidBrush`, `FillRect`, `SetTextColor`, `SetBkMode`, and `TextOutA` to render a colorful Win32 GDI window.
6. **`win_extras.exe`** (`9,728` bytes, Console `CUI`): Exercises `shlwapi` (`PathFindFileNameA`/`PathFindExtensionA`/`PathCombineA`), `shell32` (`SHGetFolderPathA`/`IsUserAnAdmin`), `winmm` (`timeGetTime`), `ole32` (`CoInitialize`/`CoTaskMemAlloc`), `ws2_32` (`gethostname`/`htons`), `ExpandEnvironmentStringsA`, `GlobalMemoryStatusEx`, and `GetDiskFreeSpaceExA`.
7. **`win_nt_crt.exe`** (`9,216` bytes, Console `CUI`): Exercises `ntdll` (`RtlGetVersion`, `RtlInitAnsiString`, `RtlRandomEx`, `NtQueryInformationProcess`, `RtlAllocateHeap`), `GetLogicalDriveStringsA`, `GetTimeZoneInformation`, `gdi32!GetDeviceCaps`, and `user32` helpers.
8. **`win_crt_filemap.exe`** (`9,216` bytes, Console `CUI`): Exercises `CreatePipe`, `CreateFileMappingA`/`MapViewOfFile`, sandboxed `msvcrt` `FILE*` streams (`fopen`/`fwrite`/`fseek`/`fread`/`fclose`), `ctype`/`strlen`, `RegGetValueA`, and `OpenProcessToken`/`GetTokenInformation`.

---

## Linux ELF64 (`x86-64` `.elf`) Compatibility Sandbox (Phase 3 Wave 3)

YggdrasilOS executes real static/PIE `x86-64` Linux ELF64 binaries inside an isolated POSIX rootfs prefix (`C:\Yindows\Compat\Linux\<SandboxId>\rootfs\`) using the shared `X64VirtualMemory` and `X64CpuEmulator`.

### Linux Components (`src/OS/Execution/Linux/`)

| Component | Path | Responsibility |
| --- | --- | --- |
| `Elf64Loader` | `src/OS/Execution/Linux/Elf64Loader.cs` | Validates ELF64 header, maps `PT_LOAD` segments (`ET_EXEC` & `ET_DYN` PIE with `R_X86_64_RELATIVE`), builds System V AMD64 stack (`argc`/`argv`/`envp`/`auxv`) |
| `LinuxSandboxEnvironment` | `src/OS/Execution/Linux/LinuxSandboxEnvironment.cs` | Clamps `/` strictly into `C:\Yindows\Compat\Linux\<SandboxId>\rootfs\`; provides virtual `/dev/null`, `/dev/zero`, `/dev/urandom`, `/etc/hostname`, `/proc/self/*`, `/proc/cpuinfo`, `/proc/uptime`; FD & pipe table |
| `LinuxSyscallDispatcher` | `src/OS/Execution/Linux/LinuxSyscallDispatcher.cs` | Shared errno/flag constants and top-level syscall router delegating across `LinuxFileSyscalls.cs`, `LinuxPathSyscalls.cs`, and `LinuxProcessMemorySyscalls.cs` |

### Compatibility Support Classification (3-Tier Matrix)

All compatibility surfaces run inside **pure-managed Ring-0 software sandboxes** (not hardware Ring-3 isolation). Raw syscall/API routing counts do not imply full POSIX/Win32 fidelity:

| Subsystem | Implemented & Behaviorally Tested | Partially Implemented / Approximated | Unsupported (Returns Error / `-ENOSYS`) |
| --- | --- | --- | --- |
| **Linux ELF64** | `read`/`write`/`writev`/`pread64`/`pwrite64`, `openat`/`openat2`/`close`/`lseek`/`ftruncate`, `pipe`/`eventfd2`/`memfd_create`/`sendfile`/`copy_file_range`, `stat`/`fstat`/`statfs`/`getdents64`/`getcwd`/`mkdir`/`link`/`unlink`/`renameat2`/`faccessat2`, `mmap`/`munmap` (page-granular split), `mprotect` (enforces read-only write faults), `brk`/`mremap`, `arch_prctl` (FS/GS TLS), `uname`/`sysinfo`/`getpid`/`getpgid`/`getsid`/`clock_gettime`/`getrandom`, `prctl` name, `sched_getaffinity`, `getcpu`, `getrusage`, `exit`/`exit_group`; fd checks on `fsync`/`fdatasync`/`syncfs`/`flock`/`fchmod`/`fchown`; path existence checks on `chmod`/`chown`/`lchown`/`utime*`/`*at`; `set*uid`/`set*gid` enforce `1000`/`-1` vs `-EPERM` | `nanosleep`/`clock_nanosleep` (validate `timespec`, wake immediately), `personality` (query `0`/`0xFFFFFFFF` only), `futex` (`FUTEX_WAKE` returns `0`; `FUTEX_WAIT` checks `*uaddr != val` -> `-EAGAIN`, else `-ENOSYS`), single-process no-ops (`mlock*`, `munlock*`, `madvise`, `fadvise64`, `sched_yield`, `sync`, `rt_sigaction`/`rt_sigprocmask`/`sigaltstack`, `set_robust_list`, `membarrier`, `rseq`, `setrlimit`, `*priority`, `sched_set*`) | `epoll_wait`/`epoll_ctl`/`epoll_pwait`/`epoll_pwait2`, `pselect6`/`ppoll`, `mbind`/`set_mempolicy`/`get_mempolicy`, sockets (`socket`/`connect` return `-EAFNOSUPPORT`/`-ENETUNREACH`), `wait4`/`waitid` (`-ECHILD`), `fork`/`clone`/`execve`, dynamic `PT_INTERP` (`.so`) |
| **Win32 PE32+** | Core `kernel32` file/dir/find/pipe/mapping/heap/TLS/env/time/process APIs (sandboxed to `drive_c\`), private `advapi32` Registry (`sandbox.reg`), `ntdll` version/string/heap/RNG queries, `msvcrt` `FILE*`/ctype helpers, `user32`/`gdi32` retained-mode windows & `MessageBox`, `shlwapi`/`shell32`/`winmm`/`ole32` helpers used by staged Rust samples | Offline `ws2_32` helpers, simplified window message loop (initial paint + callback), single-threaded sync handles | Network sockets, multi-threading, hardware Ring-3 isolation, PE32 (32-bit), full Win32 DLL loading |
| **PowerShell** | Core parser/pipeline/variables, `PS` filesystem & `HKLM:\` providers, process cmdlets (`Start-Process`, `Get-Process`, `Stop-Process`), account/session inspection | Subset of PowerShell 7 built-in cmdlets and formatting options | Full .NET reflection/interop, background jobs, remoting, full script module ecosystem |

> **Security Note:** `HardwareEntropyProvider.IsHardwareBacked` is currently `false` (software CTR-DRBG only). Treat vault/clipboard encryption features as experimental until hardware RNG (`RDRAND`/`RDSEED`/`virtio-rng`) and Ring-3 MMU isolation are wired.

### Sample Linux `.elf` Binaries (`Samples/linux/` → `C:\Yindows\Samples\Linux\`)

Compiled with zero Linux sysroot using the bundled Cosmos LLVM toolchain (`clang.exe --target=x86_64-unknown-linux-gnu` + `ld.lld.exe`):

```pwsh
.\Samples\linux\BuildLinuxSamples.ps1
.\tools\StageAssets.ps1
```

1. **`hello_linux.elf`** (`2,416` bytes): Tests `uname`, `getpid`, `clock_gettime`, `getrandom`, `write`, `exit_group`, and prime counting (`Primes <= 100: 25`).
2. **`linux_fs.elf`** (`2,688` bytes): Tests `getcwd`, `/etc/hostname`, `/proc/cpuinfo`, `mkdir`, `openat`, `write`, `fstat`, `lseek`, `read`, `getdents64`, and rootfs clamping of `/../../../Windows/win_escape.txt`.
3. **`linux_mem.elf`** (`3,064` bytes): Tests `brk`, `mmap`/`munmap`, `arch_prctl(ARCH_SET_FS/ARCH_GET_FS)` + `%fs:8` TLS reads, `writev`, `pipe`, `sysinfo`, and scalar SSE2 double arithmetic.
4. **`linux_sys_ext.elf`** (`3,000` bytes): Tests `prctl(PR_SET_NAME/PR_GET_NAME)`, `statfs`, `getcpu`, `getrusage`, `memfd_create` + `close_range`, and virtual `/etc/os-release`, `/proc/version`, `/proc/meminfo`.
5. **`linux_pipe_copy.elf`** (`3,240` bytes): Tests `openat2`, `sendfile`, `copy_file_range`, `renameat2`, `faccessat2`, `eventfd2`, `fadvise64`, `mlock`/`munlock`, `syncfs`, and `futex`.
6. **`linux_pie_args.elf`** (`3,376` bytes, `ET_DYN` PIE): Tests PIE loading with `R_X86_64_RELATIVE`, System V stack `argc`/`argv` passing, `personality`, `sched_getaffinity`, `flock`, `pwrite64`/`pread64`, `ftruncate`, `link`, and `unlink`.

### Launching Win32 & Linux Executables

- **PowerShell**: Run directly (`C:\Yindows\Samples\Win\win_sysinfo.exe`, `C:\Yindows\Samples\Linux\hello_linux.elf`) or via `run "<path>"`.
- **File Explorer**: Double-click or right-click → **Run Executable** on `.wasm`, `.exe`, or `.elf` files. Console apps launch inside a dedicated **PowerShell** terminal window via `IConsoleHostLauncher` with a single PID; GUI apps open directly in native windows.
- **System Monitor**: Open **Processes** to inspect format (`WebAssembly (WASM)`, `Windows PE32+`, `Linux ELF64`), memory bytes, instructions executed, and **Kill Process**.
