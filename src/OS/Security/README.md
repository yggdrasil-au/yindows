# OS.Security

Pure-managed authenticated encryption (`HKDF-SHA256`, `ChaCha20-Poly1305`), per-user DEK/KEK vault, and encrypted clipboard service.

## Responsibilities
- Provide pure-managed RFC 8439 `ChaCha20-Poly1305` AEAD and `HKDF-SHA256` key derivation (`ManagedAead`) backed by `ManagedCrypto`.
- Manage password-derived per-user encryption keys with Lock/SignOut zeroization (`UserVaultService`).
- Encrypt clipboard payloads and bounded history entries (`ClipboardService`).

## Area Map
- `ManagedAead.cs`: RFC 8439 `ChaCha20`, `Poly1305`, `ChaCha20Poly1305`, and `HkdfSha256` (zero OS/Cosmos dependencies beyond `OS.Accounts.ManagedCrypto`).
- `UserVaultService.cs`: `# YVLT01` A/B wrapped DEK store and session key lifecycle.
- `ClipboardService.cs`: Encrypted text, file-list, and TTL secret clipboard manager.

## Dependency Boundary & Portability Tier
- **Tier 2 — OS-Local** (`ManagedAead.cs` + `OS/Accounts/ManagedCrypto.cs` together form a **zero-dependency pure crypto pair** with zero Cosmos/OS/Contracts imports).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Kernel.*`, `yggdrasilKernel.UI.*`, `yggdrasilKernel.Apps.*`.
- **Copy-out / sub-`.csproj` usage**: Lift `ManagedAead.cs` + `src/OS/Accounts/ManagedCrypto.cs` into any `net10.0` project for zero-dependency managed SHA-256, HMAC, PBKDF2, HKDF, and ChaCha20-Poly1305.

## Relationship To Other Modules
- Uses `OS.Accounts`, `OS.Paths`, `OS.Registry`, and `Contracts.OS`/`Contracts.Kernel`.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../Docs/src/architecture/reusable-modules.md)
- [Per-User Data & Clipboard Encryption](../../../Docs/src/concepts/user-data-encryption.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
