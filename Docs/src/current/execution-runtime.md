# External Code Execution Runtime (WebAssembly 1.0 & Win32 PE32+ Sandbox)

* **Status:** Implemented / Phase 3 Wave 1 (`.wasm`) & Wave 2 (PE32+ `x86-64` `.exe`)
* **Scope:** Pure managed WebAssembly 1.0 (`.wasm`) VM, Win32 PE32+ (`x86-64`) compatibility sandbox (`X64CpuEmulator`, `Pe32PlusLoader`, `Win32SandboxEnvironment`, `Win32DialogWindowClient`), `ProcessManager`, and staged sample executables
* **Primary Source Paths:** `src/Contracts/OS/ProcessContracts.cs`, `src/OS/Execution/Wasm/`, `src/OS/Execution/Win32/`, `src/OS/Execution/WasmSyscallContext.cs`, `src/OS/Execution/WasmGuiWindowClient.cs`, `src/OS/Execution/ProcessManager.cs`, `tools/AssetSeeder/WasmSampleBuilder.cs`, `Samples/win/`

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

## Win32 PE32+ (`x86-64` `.exe`) Compatibility Sandbox (Phase 3 Wave 2)

YggdrasilOS executes basic real Windows PE32+ (`x86-64`) `.exe` binaries inside a pure managed, fuel-limited, sandboxed compatibility layer without requiring Ring-3 MMU hardware paging or host Windows DLLs.

### Win32 Components (`src/OS/Execution/Win32/`)

| Component | Path | Responsibility |
| --- | --- | --- |
| `Win32VirtualMemory` | `src/OS/Execution/Win32/Win32VirtualMemory.cs` | Isolated managed address space: Image, Stack (`128 KiB`), Heap (`1 MiB`), TEB/PEB (`4 KiB`), synthetic IAT thunk range (`0x7FFF_0000_0000..0x7FFF_0010_0000`), and `EntryReturnSentinel` |
| `Pe32PlusLoader` | `src/OS/Execution/Win32/Pe32PlusLoader.cs` | `PeekSubsystem` + `Load`: validates PE32+ (`0x8664`, `0x20B`), maps sections, and binds `DataDirectory[1]` imports to synthetic thunk VAs |
| `X64CpuEmulator` | `src/OS/Execution/Win32/X64CpuEmulator.cs` | Pure managed, integer/bitwise, fuel-limited `x86-64` interpreter; traps cleanly on fuel exhaustion, unmapped access, or unsupported instructions |
| `Win32SandboxEnvironment` | `src/OS/Execution/Win32/Win32SandboxEnvironment.cs` | MS x64 ABI import dispatcher + filesystem isolation redirecting `C:\...` to `C:\Yindows\Compat\Windows\<SandboxId>\drive_c\` (blocks `..` escape and `ProtectedSystemPaths`) |
| `Win32DialogWindowClient` | `src/OS/Execution/Win32/Win32DialogWindowClient.cs` | Renders `user32!MessageBoxA/W` dialogs as native OS windows (`yggdrasil.win32.<pid>`) with `OK` button, `Enter`/`Esc` dismiss, and sandbox prefix badge |

### Supported Win32 APIs

- **`kernel32.dll` / `kernelbase.dll`**: `GetStdHandle`, `WriteFile`, `WriteConsoleA`, `ReadFile`, `CreateFileA`, `CreateFileW`, `CloseHandle`, `DeleteFileA`, `GetFileSize`, `SetFilePointer`, `GetCommandLineA`, `GetTickCount`, `GetTickCount64`, `QueryPerformanceCounter`, `QueryPerformanceFrequency`, `GetCurrentProcessId`, `GetLastError`, `SetLastError`, `GetProcessHeap`, `HeapAlloc`, `HeapReAlloc`, `HeapFree`, `VirtualAlloc`, `VirtualFree`, `GetModuleHandleA`, `ExitProcess`.
- **`user32.dll`**: `MessageBoxA`, `MessageBoxW`.

### Sample Windows `.exe` Binaries (`Samples/win/` → `C:\Yindows\Samples\Win\`)

Built with zero Windows SDK using local `#![no_std]` Rust (`rustc` + bundled `rust-lld.exe`, `raw-dylib` imports, and `Samples/win/win_crt.rs`):

```pwsh
.\Samples\win\BuildWinSamples.ps1
.\tools\StageAssets.ps1
```

1. **`hello_win.exe`** (`7,168` bytes, Console `CUI`): Calls `GetStdHandle`, `WriteFile`, `ExitProcess`; prints greeting and `Sum 1..10 = 55`.
2. **`sandbox_io.exe`** (`8,192` bytes, Console `CUI`): Writes and reads back `C:\Windows\win_test.txt` via `CreateFileA`/`WriteFile`/`ReadFile`/`CloseHandle` and prints `GetTickCount64()`. Inside YggdrasilOS, the write is transparently redirected to `C:\Yindows\Compat\Windows\sandbox_io\drive_c\Windows\win_test.txt`, leaving host `C:\Windows\` untouched.
3. **`msgbox_win.exe`** (`2,560` bytes, GUI `WINDOWS`): Calls `user32!MessageBoxA` to open a native `"Yggdrasil Win32 Sandbox"` dialog window and `kernel32!ExitProcess(0)`.

### Launching Win32 Executables

- **PowerShell**: Run directly (`C:\Yindows\Samples\Win\hello_win.exe`) or via `run "<path>"`.
- **File Explorer**: Double-click or right-click → **Run Executable** on `.exe` files. Console (`CUI`) `.exe` binaries delegate to a dedicated **PowerShell** terminal window via `IConsoleHostLauncher` with a single PID; GUI (`WINDOWS`) `.exe` binaries open directly as sandboxed dialog windows.
- **System Monitor**: Appears under **Processes** with format `Windows PE32+`, memory bytes, instructions executed, and **Kill Process** support.
