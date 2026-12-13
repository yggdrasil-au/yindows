# ADR-0001: Acyclic 5-Layer Kernel Architecture and Compile-Time Composition Root

* **Status:** Accepted (Phase 1)
* **Date:** 2026-12-12
* **Context Reference:** [Phase 1 Formal Design Specification](../../specs/egm/phase-1/design-spec.md)

## Context

Prior to Phase 1, YggdrasilOS subsystems (`YVolumeManager`, `WindowManager`, `MouseHandler`, `TimeZones`, `ShellOutput`) were implemented as static classes calling across architectural boundaries:

- `Kernel.cs` and `YindowsIO.cs` wrote directly to `PreOs.Shell.ShellOutput`, coupling Layer 1 kernel/VFS code to the `PreOs` console.
- The graphical desktop lived inside `src/PreOs/Desktop/`, coupling `PreOs` recovery tooling to GUI state.
- `yggdrasilKernel.csproj` compiles all `src/**/*.cs` into a single NativeAOT binary, so C# project boundaries did not prevent circular or upward imports.

## Decision

1. Partition `src/` into a strict 5-layer acyclic dependency graph:
   - Layer 0: `Contracts`
   - Layer 1: `Kernel`
   - Layer 2A / 2B: `PreOs` and `OS` (mutually independent; `PreOs` receives `Contracts.OS` interfaces only by injection)
   - Layer 3: `UI` (`UI.Core`, isolated `LockScreen`/`LoginScreen`/`Desktop` modules, and `UI.Host`)
   - Layer 4: `Boot` (`BootCoordinator` and `KernelServices`)
2. Enforce 1:1 folder-to-file-scoped-namespace parity (`yggdrasilKernel.<Layer>.<Subsystem>`) and validate forbidden edges in CI/builds via `tools/VerifyArchitecture.ps1`.
3. Wire all subsystem interfaces through a compile-time typed `KernelServices` container in `src/Boot/KernelServices.cs` with zero reflection or dynamic `GetService<T>()` service location.

## Alternatives Considered

- **Dynamic reflection-based DI container (`GetService<T>()`)**: Rejected due to NativeAOT trimming hazards and turning missing-dependency wiring mistakes into runtime boot panics instead of compile-time errors.
- **Splitting `src/` into separate `.csproj` assemblies**: Deferred in Phase 1 to preserve `Cosmos.Sdk`'s default single-kernel project layout while achieving equivalent boundary enforcement through `VerifyArchitecture.ps1`.

## Consequences

- `PreOs` remains operational even when `C:` is unmounted, unformatted, or corrupt.
- `Kernel` diagnostics flow through `IKernelLog` (serial + ring buffer + attachable `PreOs`-only sink), eliminating framebuffer corruption from kernel log calls during graphical mode.
- Pure-logic modules (`Contracts`, `RegistryDocument`, `ManagedCrypto`, `BinaryHeaderDetector`, `LayoutPrimitives`, `TimeZones`) can be compiled directly into a standard `net10.0` host test project (`tests/Yggdrasil.Core.Tests/`).
