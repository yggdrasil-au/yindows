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

## 5. Prioritized Refactoring Backlog

Remaining high-impact hotspots identified by the baseline scan (excluding already-split files):

| Priority | File | Size / Depth / Top Complexity | Suggested Next Refactor |
| :---: | :--- | :--- | :--- |
| 1 | `src/OS/Execution/Win32/Win32Kernel32Api.cs` | 1,196 LOC, depth 7, `Invoke` complexity 517 (262 cases) | Partition by subsystem (file I/O, memory/heap, process/thread, sync/TLS, console/env) with `in Win32CallArgs`. |
| 2 | `src/OS/Execution/Linux/LinuxSyscallDispatcher.cs` | 957 LOC, `Dispatch` complexity 247 (179 cases), `SysRead` 25, `SysWrite` 22, `SysOpenAt` 21 | Split syscall categories (`fs`, `mm`, `proc`, `time/net`) into focused internal helpers. |
| 3 | `src/Kernel/Storage/KernelDiskManagementService.cs` | 901 LOC, depth 7, `ProbeFixedOrRemovableDrive` 51, `GetDetailedDiskInventory` 46 | Flatten nested partition/volume probing with early returns and extracted helpers. |
| 4 | `src/Contracts/Kernel/DriveLetterPolicy.cs` | Depth 6, `Resolve` complexity 59 | Extract rule phases (existing boot letter, persistent metadata, fallback assignment). |
| 5 | `src/Kernel/Vfs/YindowsIO.cs` | 2,487 LOC (6 classes), depth 6, `AssignLetters` 44 | Separate volume manager, path helpers, and filesystem facade into individual files. |
| 6 | `src/Apps/FileExplorer/FileExplorerClient.cs` | 2,238 LOC, 14 complex methods (`RenderControls` 53, `HandleKeyboard` 42) | Split rendering, input handling, and file operations into partial files or view helpers. |
| 7 | `src/Apps/Settings/SettingsClient.cs` | 1,968 LOC (`ExecuteButtonAction` 51, `Update` 35) | Split settings pages (`Display`, `Personalization`, `Accounts`, `Time`) into partial files. |
| 8 | `src/PreOs/Shell/PreOsShell.cs` | 1,775 LOC | Group shell command families into modular command handlers. |
| 9 | `src/UI/Desktop/DesktopView.cs` | 1,488 LOC, depth 6, `Update` complexity 70 | Separate taskbar, start menu, and desktop icon hit-testing/rendering. |
| 10 | `src/OS/PowerShell/PsBuiltInCmdlets.cs` | 1,429 LOC, depth 6 | Split cmdlets by noun family (filesystem, registry, process/execution, system). |
