# Reusable Modules and Portability Tiers

* **Status:** Active Architecture Contract (Enforced by `tools/VerifyArchitecture.ps1`)
* **Scope:** Drop-in code reuse boundaries across YggdrasilOS without requiring a separate `.csproj` per folder inside Cosmos NativeAOT

YggdrasilOS follows the single-project Cosmos NativeAOT build model (`yggdrasilKernel.csproj`), yet enforces **strict sub-module isolation** modeled after the multi-project discipline in `EngineNet` (`A:\RemakeEngine\Main\EngineNet\source\`). Each portable component lives in a self-contained folder with a standardized `README.md` manifest (`Responsibilities`, `Area Map`, `Dependency Boundary & Portability Tier`, `Relationship To Other Modules`, `Related Docs`) so external developers or AI agents can copy a segment out—or wrap it in a standalone `net10.0` library `.csproj`—without understanding the rest of the OS.

## Portability Tiers

### Tier 0 — Zero External Dependencies
Zero `Cosmos.*`, zero `Contracts.*`, zero `Kernel.*`, and zero other `yggdrasilKernel.*` imports. Copy the folder straight into any `net10.0` project as-is.

| Module | Path | Manifest | Primary Reuse Value |
| :--- | :--- | :--- | :--- |
| **`OS.Execution.X64`** | `src/OS/Execution/X64/` | [README.md](../../../src/OS/Execution/X64/README.md) | Pure-managed `x86-64` CPU emulator (incl. SSE/SSE2), sparse virtual memory, and `IX64ExecutionBackend` seam |
| **`OS.Execution.Wasm`** | `src/OS/Execution/Wasm/` | [README.md](../../../src/OS/Execution/Wasm/README.md) | Fuel-limited WebAssembly 1.0 binary decoder, linear memory instance, and interpreter |
| **`OS.Paths`** | `src/OS/Paths/` | *(single file `OsPaths.cs`)* | Centralized Windows/Yindows OS directory and hive path constants |
| **Pure Crypto Pair** | `src/OS/Accounts/ManagedCrypto.cs` + `src/OS/Security/ManagedAead.cs` | [Security README](../../../src/OS/Security/README.md) | Pure-managed SHA-256, HMAC, PBKDF2, HKDF-SHA256, and RFC 8439 ChaCha20-Poly1305 |

### Tier 1 — Contracts-Only (Plus Optional Tier-0 Engine)
Depends solely on `yggdrasilKernel.Contracts.*` (and `OS.Execution.X64` for foreign-OS sandboxes, or `UI.Core` for window management). Zero `Cosmos.*` or `Kernel.*` coupling.

| Module | Path | Manifest | Allowed Imports |
| :--- | :--- | :--- | :--- |
| **`OS.Execution.Win32`** | `src/OS/Execution/Win32/` | [README.md](../../../src/OS/Execution/Win32/README.md) | `Contracts.*`, `OS.Execution.X64`, `OS.Execution.Win32` |
| **`OS.Execution.Linux`** | `src/OS/Execution/Linux/` | [README.md](../../../src/OS/Execution/Linux/README.md) | `Contracts.*`, `OS.Execution.X64`, `OS.Execution.Linux` |
| **`OS.PowerShell`** | `src/OS/PowerShell/` | [README.md](../../../src/OS/PowerShell/README.md) | `Contracts.*`, `OS.PowerShell` |
| **`UI.WindowManager`** | `src/UI/WindowManager/` | [README.md](../../../src/UI/WindowManager/README.md) | `Contracts.*`, `UI.Core`, `UI.WindowManager` |
| **`Apps.*`** | `src/Apps/<Name>/` | — | `Contracts.*`, `Apps.<Name>` |

### Tier 2 — OS-Local Services
Combines `Contracts.*` with sibling `OS.*` helpers (`OS.Paths`, `OS.Registry`, `OS.Accounts`) while remaining completely free of `Cosmos.*` and `Kernel.*`.

| Module | Path | Manifest | Notes |
| :--- | :--- | :--- | :--- |
| **`OS.Registry`** | `src/OS/Registry/` | [README.md](../../../src/OS/Registry/README.md) | `RegistryDocument.cs` alone is Tier 1 (`Contracts.OS` only) |
| **`OS.Security`** | `src/OS/Security/` | [README.md](../../../src/OS/Security/README.md) | `ManagedAead.cs` + `ManagedCrypto.cs` are zero-dep pure crypto |

## Automated Enforcement (`tools/VerifyArchitecture.ps1`)

`VerifyArchitecture.ps1` enforces both namespace-to-folder alignment and strict dependency rules on every run:

- **`Contracts`, `OS.Execution.X64`, `OS.Execution.Wasm`, `OS.Paths`, `OS.Execution.Win32`, `OS.Execution.Linux`, `OS.PowerShell`** are all banned from importing or qualifying any `Cosmos.*` symbol.
- **`OS.Execution.X64`**, **`OS.Execution.Wasm`**, and **`OS.Paths`** may only reference their own namespace.
- **`OS.Execution.Win32`** and **`OS.Execution.Linux`** may only reference `Contracts.*`, `OS.Execution.X64`, and themselves.
- **`OS.PowerShell`** may only reference `Contracts.*` and itself.

## Promoting a Module to a Standalone `.csproj`

Because Tier 0 and Tier 1 modules compile cleanly without Cosmos or kernel internals (already verified by linked compilation in `tests/Yggdrasil.Core.Tests/Yggdrasil.Core.Tests.csproj`), any external consumer can either copy the folder directly or wrap it in a minimal `net10.0` library project following the `EngineNet.Shared.csproj` pattern (`OutputType=Library`, `Nullable=enable`, `ImplicitUsings=disable`, `LangVersion=latest`, zero NuGet dependencies).
