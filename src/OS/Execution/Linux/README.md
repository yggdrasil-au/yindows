# OS.Execution.Linux

Modular Linux ELF64 (`x86-64`) loader, isolated POSIX rootfs sandbox, and System V AMD64 syscall dispatcher.

## Responsibilities
- Parse and load static `ET_EXEC` and PIE `ET_DYN` ELF64 images (`R_X86_64_RELATIVE` relocations, initial System V stack with `argc`/`argv`/`envp`/`auxv`).
- Redirect POSIX filesystem calls into `C:\Yindows\Compat\Linux\<SandboxId>\rootfs\` with virtual `/dev/*` and `/proc/self/exe` nodes.
- Route 130+ Linux `x86-64` syscalls cleanly across focused file/I/O and process/memory modules.

## Area Map
- `Elf64Loader.cs`: Bounds-checked ELF64 header/program-header loader and stack builder.
- `LinuxSandboxEnvironment.cs`: POSIX path normalization, FD table, pipe buffers, virtual files, and `IX64ExecutionHost` entry point.
- `LinuxSyscallDispatcher.cs`: Shared errno/flag constants and top-level syscall router.
- `LinuxFileSyscalls.cs`: File-descriptor, pipe, read/write, open/close/seek, and scatter-gather I/O syscalls.
- `LinuxPathSyscalls.cs`: `stat`/`statx`/`statfs`, `getdents64`, access, chdir, mkdir/unlink/rename/link/readlink/truncate helpers.
- `LinuxProcessMemorySyscalls.cs`: Memory (`mmap`/`brk`/`mremap`), TLS (`arch_prctl`), process identity, time, and stub syscalls.

## Dependency Boundary & Portability Tier
- **Tier 1 — Contracts + `OS.Execution.X64` Only**
- Allowed internal imports: `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.OS.Execution.X64`, `yggdrasilKernel.OS.Execution.Linux` (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Kernel.*`, and all other OS/UI/App layers.
- **Copy-out / sub-`.csproj` usage**: Copy `Contracts/`, `X64/`, and `Linux/` into any `net10.0` project (supplying `IFileSystemService`/`ISystemVolumeService`/`IClock`) with zero kernel dependency.

## Relationship To Other Modules
- Hosted by `OS.Execution.ProcessManager` via `IX64ExecutionBackend`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../../Docs/src/architecture/reusable-modules.md)
- [Execution-Layer Boundaries](../../../../Docs/src/architecture/execution-layer-boundaries.md)
- Verification: `pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\VerifyArchitecture.ps1 && dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
