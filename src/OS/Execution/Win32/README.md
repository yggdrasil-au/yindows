# OS.Execution.Win32

Modular Windows PE32+ (`x86-64`) loader, isolated compatibility sandbox, private Registry hive, and Win32 API surface.

## Responsibilities
- Parse and map PE32+ (`x86-64`) executables, resolve static IAT imports and dynamic `GetProcAddress` thunks (`Pe32PlusLoader`).
- Redirect guest filesystem access into `C:\Yindows\Compat\Windows\<SandboxId>\drive_c\` and Registry writes into `reg\sandbox.reg` (`Win32SandboxEnvironment`, `Win32SandboxRegistry`).
- Emulate `kernel32`/`kernelbase`, `ntdll`, `advapi32`/`bcrypt`, `user32`/`gdi32`, `msvcrt`/`ucrtbase`, and extra desktop DLLs across focused subsystem handlers.

## Area Map
- `Pe32PlusLoader.cs`: PE32+ image parser, section mapper, and synthetic IAT thunk generator.
- `Win32SandboxEnvironment.cs`: Sandbox state, path redirection, handle tracking, and DLL router (`InvokeImport`).
- `Win32SandboxRegistry.cs`: Per-sandbox isolated Registry hive persistence.
- `Win32CallArgs.cs`: Compact 9-argument value struct (`in Win32CallArgs`) avoiding wide positional signatures.
- `Win32Kernel32Api.cs`: Thin router across `Win32Kernel32IoApi.cs`, `Win32Kernel32FileApi.cs`, `Win32Kernel32ProcessApi.cs`, `Win32Kernel32MemoryApi.cs`, and `Win32Kernel32SystemApi.cs`.
- `Win32NtApi.cs`, `Win32AdvapiApi.cs`, `Win32UserGdiApi.cs`, `Win32CrtApi.cs`, `Win32ExtraApi.cs`: Per-subsystem Win32 DLL handlers.
- `Win32AppWindowClient.cs`: Retained GDI canvas and dialog window client (`IWindowClient`).

## Dependency Boundary & Portability Tier
- **Tier 1 — Contracts + `OS.Execution.X64` Only**
- Allowed internal imports: `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.OS.Execution.X64`, `yggdrasilKernel.OS.Execution.Win32` (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Kernel.*`, and all other OS/UI/App layers.
- **Copy-out / sub-`.csproj` usage**: Copy `Contracts/`, `X64/`, and `Win32/` into any `net10.0` project (supplying fake `IFileSystemService`/`ISystemVolumeService`/`IClock`) with zero kernel dependency.

## Relationship To Other Modules
- Hosted by `OS.Execution.ProcessManager` via `IX64ExecutionBackend`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../../Docs/src/architecture/reusable-modules.md)
- [Execution-Layer Boundaries](../../../../Docs/src/architecture/execution-layer-boundaries.md)
- Verification: `pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\VerifyArchitecture.ps1 && dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
