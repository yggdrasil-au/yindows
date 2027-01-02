# OS.Execution.Wasm

Pure-managed, zero-dependency WebAssembly 1.0 binary decoder, instance state, and fuel-limited interpreter.

## Responsibilities
- Decode binary `.wasm` modules (types, imports, functions, tables, linear memory, globals, exports, data/element segments, and precomputed control targets).
- Execute WebAssembly 1.0 instructions deterministically with explicit instruction fuel limits and host-function callback dispatch.

## Area Map
- `WasmTypes.cs`: Core AST/runtime DTOs, value types, opcodes, module definitions, and trap exceptions.
- `WasmBinaryDecoder.cs`: Bounds-checked LEB128/section decoder and control-target precomputation (`PrecomputeControlTargets`).
- `WasmInstance.cs`: Mutable linear memory (`<= 4 MiB`), globals, call stack, and export resolution.
- `WasmInterpreter.cs`: Fuel-limited WebAssembly 1.0 execution engine and host-call bridge.

## Dependency Boundary & Portability Tier
- **Tier 0 — Zero External Dependencies**
- Allowed internal imports: `yggdrasilKernel.OS.Execution.Wasm` only (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.Kernel.*`, and all other OS/UI/App layers.
- Zero LINQ, zero reflection, zero unsafe pointers (NativeAOT-safe).
- **Copy-out / sub-`.csproj` usage**: Copy the `Wasm/` folder into any `net10.0` project (or wrap it in a standalone library `.csproj` mirroring `EngineNet.Shared.csproj`) with zero code edits.

## Relationship To Other Modules
- Consumed by `OS.Execution.ProcessManager`, `OS.Execution.WasmSyscallContext`, and `tests/Yggdrasil.Core.Tests/Phase3WasmExecutionTests.cs`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../../Docs/src/architecture/reusable-modules.md)
- [External Execution Runtime](../../../../Docs/src/current/execution-runtime.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
