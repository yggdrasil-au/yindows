# Phase 1 Milestone Tracker

* **Status:** Completed / Phase 1 Baseline
* **Scope:** Sequenced Phase 1 delivery milestones (`M0`–`M7`) plus post-M7 Cosmos `3.0.101` upgrade, DPI scaling, WHPX acceleration, and PreOS `display` support
* **Reference Spec:** [Phase 1 Formal Design Specification](../specs/egm/phase-1/design-spec.md)

Phase 1 converts YggdrasilOS from a statically coupled prototype into an acyclic 5-layer system with an independent `PreOs`, crash-safe `OsRegistry` and local accounts, staged Windows 10 visual assets, isolated `LockScreen`/`LoginScreen`/`Desktop` components, execution-layer inspection seams, and a 5-part `mdBook` site.

## Milestone Summary

| Milestone | Scope | Key Deliverables | Primary Verification Gate |
| --- | --- | --- | --- |
| **M0** | Toolchain & Defect Fixes | Fix `run.ps1` ISO/QEMU paths; remove mandatory host-asset `<Error>` targets from `yggdrasilKernel.csproj`; remove legacy `ExtractCursor.ps1` / `ExtractStartMenuLogo.ps1`; add `tools/VerifyArchitecture.ps1` | `cosmos build` succeeds offline; `VerifyArchitecture.ps1` runs |
| **M1** | Contracts, Logging & Layer Separation | Create `src/Contracts/{Boot,Kernel,OS,UI}`; create `KernelLogger` (`IKernelLog`), `PowerControl`, `DisplayModeController`; decouple `Kernel.cs` and `YindowsIO.cs` from `ShellOutput`; align folder/namespace casing | `VerifyArchitecture.ps1` exits `0`; zero `Kernel -> PreOs` imports |
| **M2** | `OsRegistry`, Migration & Accounts | `OsPaths`, A/B CRC32 `RegistryDocument` + `OsRegistryService`, `ManagedCrypto` (SHA-256 + PBKDF2-HMAC-SHA256), `AccountService` (default `SYSTEM`), `SessionManager`, `TimeService` + one-time `timezone.txt` migration | `dotnet test` passes Registry A/B recovery, crypto vectors, and timezone clamping |
| **M3** | `PreOs` Boot Menu & Mode Handoff | 10-second wall-clock `BootMenuController`, `PreOsConsoleLogSink`, `ShellOutput.RedrawAfterModeReturn()`, `PreOsShell` constructor injection + `ListDirectory` length fix + `os` commands | QEMU boot test enters `PreOsShell`, runs `os` commands, and switches `PreOs <-> Graphical` cleanly |
| **M4** | Asset Seeder & Runtime Loader | Standalone `tools/AssetSeeder` + `tools/StageAssets.ps1` building 64 MiB `Build\assets.seed.img`; `AssetSeederService` + `AssetService` (`<= 1920x1080`, `<= 16 MiB` PNG limits) | `dotnet build` on `AssetSeeder`; `StageAssets.ps1` builds `Build\assets.seed.img`; guest boots with and without seed disk |
| **M5** | Shared Compositor & Isolated UI | `LayoutPrimitives`, `FallbackAssets`, `InputRouter`, `SharedCompositor` (single ~7.91 MiB backbuffer, dirty rects, `TimerManager.Wait(16)`), `LockScreenView`, `LoginScreenView`, `DesktopView`, `UiSessionHost`; remove `src/PreOs/Desktop/` | `dotnet test` passes layout hit-tests; QEMU round-trip verifies `Lock`, `Sign Out`, `Return to PreOs`, `Shutdown` |
| **M6** | Execution Placeholders & Boot Root | `BinaryHeaderDetector` (PE32, PE32+, ELF32, ELF64, `# YAPP-MANIFEST`), `OsPersonalities`, `ExecutableDispatcher`, `KernelServices`, `BootCoordinator`, thin `Kernel.cs` | `dotnet test` passes bounds-safe header tests; `os inspect <path>` prints personality diagnostics |
| **M7** | 5-Part `mdBook` Documentation | Wire `Docs/src/SUMMARY.md`; author `current/`, `active/`, `architecture/` + ADR-0001, `concepts/`, `specs/` | Zero broken `SUMMARY.md` links; zero orphan `.md` files; `\{{#include ../../../Style.md}}` resolves |

## Integration Verification Matrix

Before closing Phase 1, the following checks from the [Formal Design Specification](../specs/egm/phase-1/design-spec.md#verification-plan) apply:

1. **Build & Tests**: `cosmos build`, `dotnet build .\tools\AssetSeeder\AssetSeeder.csproj -c Debug`, `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj`, and `.\tools\VerifyArchitecture.ps1`.
2. **Documentation Hygiene**: Link and orphan validation across `Docs/src/SUMMARY.md` and `mdbook build Docs`.
3. **QEMU Integration Matrix** (`.\run.ps1` with `-serial stdio`):
   - Diskless/unmounted `C:` booting cleanly using compiled fallbacks.
   - Blank `Fat.C.img` + `Build\assets.seed.img` auto-seeding `C:\Windows\...` and re-seeding after `DiskManager` wipes.
   - Legacy `timezone.txt` migration and single-slot A/B Registry recovery.
   - Full session round-trip (`BootMenu -> LockScreen -> LoginScreen -> Desktop -> Lock / Sign Out / Return to PreOs / Shutdown`).
