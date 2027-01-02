# OS.Execution.X64

Pure-managed, zero-dependency x86-64 user-mode CPU emulator, virtual memory subsystem, and execution-backend seam.

## Responsibilities
- Emulate `x86-64` integer, control-flow, string, and SSE/SSE2 instructions under deterministic fuel limits (`X64CpuEmulator`).
- Provide bounds-checked guest virtual memory, dynamic `mmap`/`brk` region tracking, heap allocation, and string marshaling (`X64VirtualMemory`).
- Define the portable `IX64ExecutionBackend` seam and default `SoftwareX64ExecutionBackend` so hosts can swap between software emulation and future Ring-3 hardware execution.

## Area Map
- `X64CpuEmulator.cs`: Core fetch/decode/execute loop, GPR/RFLAGS/ModR/M decoding, `DecodedPrefixes` struct, and primary/secondary opcode dispatch.
- `X64CpuEmulator.Sse.cs`: Partial class containing SSE/SSE2 scalar and integer SIMD opcode handlers (`TryDispatchSse`) and 128-bit shift helpers.
- `X64VirtualMemory.cs`: Sparse page/region memory map, bounds-checked primitive/string read/write helpers, and `X64TrapException` / `X64ExitException`.
- `X64ExecutionBackend.cs`: `IX64ExecutionBackend`, `X64ExecutionRequest`, `X64ExecutionOutcome`, and `SoftwareX64ExecutionBackend`.

## Dependency Boundary & Portability Tier
- **Tier 0 — Zero External Dependencies**
- Allowed internal imports: `yggdrasilKernel.OS.Execution.X64` only (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.Kernel.*`, and all other OS/UI/App layers.
- Zero LINQ, zero reflection, zero unsafe pointers, zero float libc calls (NativeAOT-safe).
- **Copy-out / sub-`.csproj` usage**: Copy the `X64/` folder into any `net10.0` project (or wrap it in a standalone class library `.csproj` mirroring `EngineNet.Shared.csproj`) with zero code edits.

## Relationship To Other Modules
- Consumed by `OS.Execution.Win32`, `OS.Execution.Linux`, `OS.Execution.ProcessManager`, and `OS.Execution.X64SoftwareAddressSpace`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../../Docs/src/architecture/reusable-modules.md)
- [Execution-Layer Boundaries](../../../../Docs/src/architecture/execution-layer-boundaries.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
