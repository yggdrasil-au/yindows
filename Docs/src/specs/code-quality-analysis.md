# Code Quality Analysis (CodebaseAnalyzer)

This specification documents the external static analysis tool **CodebaseAnalyzer**, its required usage workflow for yggdrasilOS, the pre-refactor baseline snapshot, the first targeted refactor pass inside `src/OS/Execution/`, and the prioritized refactoring backlog.

## 1. Tool Location and CLI Reference

- **Project path**: `A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj`
- **Invocation**:

```pwsh
dotnet run --no-build --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- <source-directory> [--summary | --functions]
```

*(Omit `--no-build` the first time or after editing `CodebaseAnalyzer` itself.)*

### Arguments

| Argument | Description |
| :--- | :--- |
| `<source-directory>` | Scan `.cs` files recursively from this relative or absolute directory. |
| `--summary` | Show aggregate metrics and review candidates without the project graph or file tree. |
| `-f`, `--functions` | Estimate method references and visibility using only the scanned source tree. |
| `-h`, `--help` | Print CLI usage and exit. |

### Exit Codes

| Code | Meaning |
| :---: | :--- |
| `0` | Report generated or help displayed. |
| `1` | Scan error or no C# source files found. |
| `2` | Invalid CLI arguments. |

### Threshold Heuristics

Review candidates are heuristic signals, not confirmed defects:

- `[COMPLEXITY]`: Syntax complexity `> 15` (includes `switch` labels and nested callable decisions).
- `[DISPATCH]`: Pure `switch`-dominated dispatch methods flagged separately from general branching complexity.
- `[DEEP NESTING]`: Block nesting depth `> 5` (includes method, `try`, lambda, and standalone blocks).
- `[LARGE IMPLEMENTATION]`: Files exceeding `600` total lines.

> **Important (`--functions` scope note):** When scanning a subfolder such as `src/OS/Execution` alone, `--functions` reports cross-folder entry points as `0` references (`[UNUSED]`) or `[DOWNGRADE TO ...]` because callers live outside that directory (e.g., `PowerShell`, `Apps`, `UI`, `Boot`, and `tests`). Always verify zero callers across the entire repository (e.g., via `Select-String`) before deleting code or tightening visibility.

## 2. Required Before/After Workflow

As documented in `AGENTS.md`, run `CodebaseAnalyzer` before and after non-trivial changes or refactors:

```pwsh
# Broad codebase summary
dotnet run --no-build --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src --summary

# Targeted subsystem summary and visibility scan
dotnet run --no-build --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src\OS\Execution --summary
dotnet run --no-build --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src\OS\Execution --functions
```

Compare before and after metrics (file sizes, max complexity, max nesting depth, parameter counts, and over-exposed / unused methods) alongside `VerifyArchitecture.ps1`, `dotnet test`, and `cosmos build`.

## 3. Baseline Snapshot (Pre-Refactor)

Scanned before the Steps 2.1–2.4 refactors:

| Scope | Files | Total Lines | Code Lines | Methods | Max Depth | Max Complexity | Max Params | Large Files (`>600` LOC) |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `src/` | 117 | 52,598 | 45,960 | 1,919 | 7 | 517 | 13 | 30 |
| `src/OS/Execution/` | 23 | 12,049 | 10,958 | 364 | 7 | 517 | 13 | 7 |
| `tools/` | 3 | 1,466 | 1,165 | 57 | 4 | 14 | 9 | 0 |

`tools/` (`AssetSeeder`: `Fat32ImageBuilder.cs`, `Program.cs`, `WasmSampleBuilder.cs`) had **zero** review candidates across all thresholds.

## 4. First Refactor Pass (Steps 2.1–2.4)

### Changes Applied

1. **Dead code & visibility cleanup** (`src/OS/Execution/`):
   - Removed unused `AddSegmentRegion` from `X64/X64VirtualMemory.cs` and `ClearCommands` from `Win32/Win32AppWindowClient.cs`.
   - Tightened `WasmBinaryDecoder.PrecomputeControlTargets` to `private` and `Win32SandboxEnvironment.SafeReadStackArg` to `private`.
   - Tightened `Win32Kernel32Api.Invoke`, `LinuxSyscallDispatcher.Dispatch`, and all 9 methods on `Win32ExtraApi` from `public` to `internal`.
2. **Deduplicated console-host delegation** (`ProcessManager.cs`):
   - Extracted `TryDelegateToConsoleHost(...)` to replace three duplicated `SpawnConsoleHost` blocks across `Launch`, `LaunchWin32Pe32Plus`, and `LaunchLinuxElf64`.
3. **Introduced `Win32CallArgs` & split `Win32UserAdvapiCrtApi.cs`**:
   - Added `internal readonly struct Win32CallArgs` (`A1..A9`) to collapse long positional parameter lists.
   - Split `Win32UserAdvapiCrtApi.cs` (`896` LOC) into three focused files under 600 lines: `Win32AdvapiApi.cs`, `Win32UserGdiApi.cs`, and `Win32CrtApi.cs`.
   - Updated `Win32NtApi.Invoke` and `Win32SandboxEnvironment.InvokeImport` to pass `in Win32CallArgs`.
4. **Introduced `DecodedPrefixes` & split SSE emulation** (`X64/`):
   - Added `private readonly struct DecodedPrefixes` on `partial class X64CpuEmulator`, reducing `DispatchPrimary` (13 → 5 params), `DispatchSecondary` (13 → 4 params), and `DecodeModRm` (9 → 6 params).
   - Moved SSE/SSE2 opcode dispatch and 128-bit helpers into `X64CpuEmulator.Sse.cs` (`TryDispatchSse`), updating all 47 remaining `DecodeModRm` call sites to pass `in p`.

### Before vs. After Metrics

#### Global & Subsystem Summaries

| Metric | `src/` Before | `src/` After | `Execution/` Before | `Execution/` After |
| :--- | ---: | ---: | ---: | ---: |
| C# Files Scanned | 117 | 121 | 23 | 27 |
| Total Lines | 52,598 | 52,592 | 12,049 | 12,043 |
| Code Lines | 45,960 | 45,939 | 10,958 | 10,937 |
| Largest Method Param Count | 13 | 11 | 13 | 9 |
| Large Files (`>600` LOC) | 30 | 29 | 7 | 6 |
| Public Methods | 948 | 930 | 137 | 119 |
| Internal Methods | 32 | 47 | 26 | 41 |
| Private Methods | 936 | 939 | 201 | 204 |
| Potential Unused (`--functions`) | — | — | 38 | 36 |
| Over-exposed (`--functions`) | — | — | 91 | 74 |

#### Targeted File & Method Changes

| Target | Before | After |
| :--- | :--- | :--- |
| `Win32UserAdvapiCrtApi.cs` | 896 LOC (flagged `[LARGE IMPLEMENTATION]`) | Deleted; split into `Win32AdvapiApi.cs`, `Win32UserGdiApi.cs`, `Win32CrtApi.cs` (none `>600` LOC) |
| `Win32UserGdiApi.Invoke` | Complexity 152 (95 cases), 11 params | Complexity 146 (93 cases), 3 params (`in Win32CallArgs`) |
| `ProcessManager.cs` | 770 LOC | 720 LOC (−50) |
| `ProcessManager.Launch` | Complexity 28 | Complexity 23 |
| `ProcessManager.LaunchWin32Pe32Plus` | Complexity 19 (flagged) | Below threshold (not flagged) |
| `Win32SandboxEnvironment.InvokeImport` | Complexity 26 | Complexity 24 |
| `X64CpuEmulator.cs` | 1,777 LOC | 1,475 LOC (−302; SSE moved to `X64CpuEmulator.Sse.cs`) |
| `X64CpuEmulator.DispatchSecondary` | Complexity 202 (67 cases), 13 params | Complexity 90 (30 cases), 4 params (`TryDispatchSse`: 114, 37 cases) |

### Verification Status

- `tools/VerifyArchitecture.ps1`: passed (`122 file(s) checked, 0 violations`).
- `dotnet test tests/Yggdrasil.Core.Tests/Yggdrasil.Core.Tests.csproj --no-restore`: `142/142` passed, `0` failed.
- Note: `src/OS/Execution/` `--functions` still reports expected cross-folder false positives (`ProcessManager.*`, `ExecutableDispatcher.*`, `BinaryHeaderDetector.InspectFile`, `IOsPersonality.Dispatch`, etc.) because their callers reside outside `src/OS/Execution/`.

## 5. Second Refactor Pass (P3-W3.5 Completion + Ring-3 Seam)

### Changes Applied

1. **Split `Win32Kernel32Api.cs` (1,196 LOC, complexity 517, depth 7)**:
   - Partitioned into 5 focused subsystem handlers under 550 LOC each: `Win32Kernel32IoApi.cs` (console/pipes/mappings), `Win32Kernel32FileApi.cs` (files/dirs/find/paths), `Win32Kernel32ProcessApi.cs` (process/module/env/locale), `Win32Kernel32MemoryApi.cs` (heap/VirtualAlloc/TLS), and `Win32Kernel32SystemApi.cs` (time/sync/strings), routed through thin `Win32Kernel32Api.Invoke(..., in Win32CallArgs)`.
   - Extracted `BuildFindEntries`, `TryGetFileLength`, and `ExpandEnvVars`, reducing `src/OS/Execution/` max block depth from `7` to `5` (`0` `[DEEP NESTING]` findings).
   - Updated `Win32SandboxEnvironment`, `Win32NtApi`, and `Win32CrtApi` call sites to pass `in Win32CallArgs`.
2. **Split `LinuxSyscallDispatcher.cs` (957 LOC, complexity 247)**:
   - Partitioned into `LinuxFileSyscalls.cs` (fd/pipe/I/O), `LinuxPathSyscalls.cs` (`stat`/`statx`/`statfs`/dirs/paths), and `LinuxProcessMemorySyscalls.cs` (mmap/brk/mremap/TLS/process/time/stubs) behind a thin errno/constants router.
3. **Ring-3 Dual-Backend Contracts & Adapters**:
   - Added `Contracts/OS/ExecutionBackendContracts.cs` (`IAddressSpace`, `IHandleTable`, `ISyscallGate`), `OS/Execution/X64/X64ExecutionBackend.cs` (`IX64ExecutionBackend`, `SoftwareX64ExecutionBackend`), `OS/Execution/ProcessHandleTable.cs`, and `OS/Execution/X64SoftwareAddressSpace.cs`.
   - Wired `IX64ExecutionBackend` into `ProcessManager` with `ActiveX64BackendInfo`.
4. **Portable Sub-Module Isolation & Cosmos `3.0.111`**:
   - Upgraded `Cosmos.Sdk` / `Cosmos.Kernel` / `Cosmos.Kernel.System` from `3.0.101` to `3.0.111` and refreshed `Cosmos-References.md`.
   - Extended `tools/VerifyArchitecture.ps1` with strict no-Cosmos and sub-module isolation rules for `OS.Execution.{X64,Wasm,Win32,Linux}`, `OS.PowerShell`, and `OS.Paths`.

### Before vs. After Metrics (Pass 2)

| Metric | `src/` Before | `src/` After | `Execution/` Before | `Execution/` After |
| :--- | ---: | ---: | ---: | ---: |
| C# Files Scanned | 121 | 133 | 27 | 38 |
| Total / Code Lines | 52,592 / 45,939 | 53,390 / 46,611 | 12,043 / 10,937 | 12,762 / 11,540 |
| Deepest Block Level | 7 | 7 | **7** | **5** (`0` findings) |
| Max Syntax Complexity | **517** | **256** | **517** | **256** |
| Largest Param Count | 11 | 11 | 9 | 9 |
| Large Files (`>600` LOC) | 29 | **27** | 6 | **4** |
| Public / Internal / Private | 930 / 47 / 939 | 955 / 69 / 960 | 119 / 41 / 204 | 133 / 63 / 225 |
| Potential Unused (`--functions`) | — | — | 36 | 46* |
| Over-exposed (`--functions`) | — | — | 74 | 76* |

*\*New `IAddressSpace`/`IHandleTable`/`IX64ExecutionBackend` public contract members are called from outside `src/OS/Execution/` (including unit tests and future Ring-3 backends).*

## 6. Prioritized Refactoring Backlog

Remaining high-impact hotspots identified after Pass 2 (completed `Win32Kernel32Api.cs` and `LinuxSyscallDispatcher.cs` removed):

| Priority | File | Size / Depth / Top Complexity | Suggested Next Refactor |
| :---: | :--- | :--- | :--- |
| 1 | `src/Kernel/Storage/KernelDiskManagementService.cs` | 901 LOC, depth 7, `ProbeFixedOrRemovableDrive` 51, `GetDetailedDiskInventory` 46 | Flatten nested partition/volume probing with early returns and extracted helpers. |
| 2 | `src/Contracts/Kernel/DriveLetterPolicy.cs` | Depth 6, `Resolve` complexity 59 | Extract rule phases (existing boot letter, persistent metadata, fallback assignment). |
| 3 | `src/Kernel/Vfs/YindowsIO.cs` | 2,487 LOC (6 classes), depth 6, `AssignLetters` 44 | Separate volume manager, path helpers, and filesystem facade into individual files. |
| 4 | `src/Apps/FileExplorer/FileExplorerClient.cs` | 2,238 LOC, 14 complex methods (`RenderControls` 53, `HandleKeyboard` 42) | Split rendering, input handling, and file operations into partial files or view helpers. |
| 5 | `src/Apps/Settings/SettingsClient.cs` | 1,968 LOC (`ExecuteButtonAction` 51, `Update` 35) | Split settings pages (`Display`, `Personalization`, `Accounts`, `Time`) into partial files. |
| 6 | `src/PreOs/Shell/PreOsShell.cs` | 1,775 LOC | Group shell command families into modular command handlers. |
| 7 | `src/UI/Desktop/DesktopView.cs` | 1,488 LOC, depth 6, `Update` complexity 70 | Separate taskbar, start menu, and desktop icon hit-testing/rendering. |
| 8 | `src/OS/PowerShell/PsBuiltInCmdlets.cs` | 1,429 LOC, depth 6 | Split cmdlets by noun family (filesystem, registry, process/execution, system). |
