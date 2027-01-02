# OS.Registry

Crash-safe A/B CRC32 key-value registry serializer and persistent service (`system.reg.a` / `system.reg.b`).

## Responsibilities
- Serialize, parse, validate, and CRC32-check typed registry documents (`string`, `int`, `bool`) via `RegistryDocument`.
- Persist atomic dual-slot A/B registry files with automatic corruption fallback via `OsRegistryService`.

## Area Map
- `RegistryDocument.cs`: Pure managed serialization, escaping, typed value storage, and CRC32 validation (depends only on `Contracts.OS`).
- `OsRegistryService.cs`: A/B slot manager implementing `IRegistryService` over `IFileSystemService` and `OS.Paths`.

## Dependency Boundary & Portability Tier
- **Tier 2 — Contracts + `OS.Paths`** (note: `RegistryDocument.cs` alone is Tier 1 — `Contracts.OS` only, zero filesystem dependencies).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Kernel.*`, `yggdrasilKernel.UI.*`, `yggdrasilKernel.Apps.*`.
- **Copy-out / sub-`.csproj` usage**: Lift `RegistryDocument.cs` + `Contracts/OS/RegistryContracts.cs` directly for an in-memory/custom-backed A/B registry format, or include `OS/Paths/OsPaths.cs` and `OsRegistryService.cs` for the full persistent store.

## Relationship To Other Modules
- Consumed by `OS.Accounts`, `OS.Assets`, `OS.Session`, `OS.Time`, `OS.Security`, and `OS.Installer`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../Docs/src/architecture/reusable-modules.md)
- [Registry and Local Accounts](../../../Docs/src/architecture/registry-and-accounts.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
