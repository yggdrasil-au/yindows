# Ideas Backlog

> **Status:** Concept / Exploratory — Planned Beyond Current Baseline
>
> This backlog collects unscheduled and planned ideas for evaluation after Phase 2. Entries without an EGM design specification are subject to refinement before implementation.

## Candidate Areas

- **Hardware CSPRNG Entropy**: Add a HAL random-number provider (`RDRAND`/`RDSEED` on x64, `RNDR` on ARM64, or virtio-rng in QEMU) to replace the interim UTC-tick + monotonic-counter salt seeding in `ManagedCrypto`. Direct prerequisite for [Per-User Data & Clipboard Encryption](./user-data-encryption.md).
- **Desktop & App Editing UX**: Shared text editing/selection, global shortcuts (`Alt+Tab`, `Win+L`, `Ctrl+C/X/V/A/Z/Y`), right-click context menus, encrypted clipboard & history (`Win+V`), and window snapping. See [Planned Desktop & Application UX Features](./desktop-ux-and-app-features.md) and [OS & Application Feature Matrix and Gaps](../current/feature-matrix.md).
- **Per-User Vault & Encrypted Clipboard**: KEK/DEK envelope encryption (`ManagedPbkdf2` + `HKDF-SHA256` + pure-managed `ChaCha20-Poly1305`) for clipboard, history, secrets, and `HKCU\`. See [Per-User Data & Clipboard Encryption](./user-data-encryption.md).
- **Compositor Evolution**: Double-buffered hardware page-flipping when Cosmos exposes surface flip APIs (multi-region damage tracking via `DirtyRegionTracker` and live backgrounds are now implemented).
- **External OS Boot Chainloading**: Upgrade detected Windows/Linux preview entries in `BootMenuView` and `BootMenuController` to actual boot handoff/chainloading.
- **Network Time Sync (`NTP`)**: Wire `src/Kernel/Network/NetworkClock.cs` into `ITimeService` for optional boot-time UTC synchronization when a NIC is present in QEMU.
- **Persistent Journaled Filesystem**: Evaluate a crash-safe journaled filesystem beyond FAT32 to eliminate in-place file truncation hazards for general user data, not only `OsRegistry`.
- **ARM64 Boot & QEMU Runner**: Add an ARM64 Limine/UEFI boot configuration and QEMU runner alongside x64 once `Cosmos.Sdk` ARM64 boot packaging is exercised end-to-end.
