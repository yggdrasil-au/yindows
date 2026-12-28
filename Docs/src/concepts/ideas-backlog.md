# Ideas Backlog

> **Status:** Concept / Exploratory — Planned Beyond Current Baseline
>
> This backlog collects unscheduled and planned ideas for evaluation after Phase 2. Entries without an EGM design specification are subject to refinement before implementation.

## Candidate Areas

- **Hardware CSPRNG Entropy**: Add a HAL random-number provider (`RDRAND`/`RDSEED` on x64, `RNDR` on ARM64, or virtio-rng in QEMU) to replace the interim UTC-tick + monotonic-counter salt seeding in `ManagedCrypto`.
- **Compositor Evolution**: Double-buffered hardware page-flipping when Cosmos exposes surface flip APIs (multi-region damage tracking via `DirtyRegionTracker` and live backgrounds are now implemented).
- **External OS Boot Chainloading**: Upgrade detected Windows/Linux preview entries in `BootMenuView` and `BootMenuController` to actual boot handoff/chainloading.
- **Network Time Sync (`NTP`)**: Wire `src/Kernel/Network/NetworkClock.cs` into `ITimeService` for optional boot-time UTC synchronization when a NIC is present in QEMU.
- **Persistent Journaled Filesystem**: Evaluate a crash-safe journaled filesystem beyond FAT32 to eliminate in-place file truncation hazards for general user data, not only `OsRegistry`.
- **ARM64 Boot & QEMU Runner**: Add an ARM64 Limine/UEFI boot configuration and QEMU runner alongside x64 once `Cosmos.Sdk` ARM64 boot packaging is exercised end-to-end.
