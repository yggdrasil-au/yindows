# Ideas Backlog

> **Status:** Concept / Exploratory — Not Implemented in Phase 1
>
> This backlog collects unscheduled ideas for evaluation after Phase 1. Entries here are not commitments and have no formal EGM design specification yet.

## Candidate Areas

- **Hardware CSPRNG Entropy**: Add a HAL random-number provider (`RDRAND`/`RDSEED` on x64, `RNDR` on ARM64, or virtio-rng in QEMU) to replace Phase 1's interim UTC-tick + monotonic-counter salt seeding in `ManagedCrypto`.
- **Built-In GUI Shell Utilities**: File Explorer, Settings (replacing `PreOs` `os` CLI configuration for everyday users), Task Manager (backed by `IKernelLog` and Cosmos scheduler metrics), and a graphical Terminal hosting `PreOsShell`.
- **Window Manager & Compositor Evolution**: Z-ordered draggable windows, titlebars, multi-region damage tracking, and double-buffered hardware page-flipping when Cosmos exposes surface flip APIs.
- **Network Time Sync (`NTP`)**: Wire `src/Kernel/Network/NetworkClock.cs` into `ITimeService` for optional boot-time UTC synchronization when a NIC is present in QEMU.
- **Persistent Journaled Filesystem**: Evaluate a crash-safe journaled filesystem beyond FAT32 to eliminate in-place file truncation hazards for general user data, not only `OsRegistry`.
- **ARM64 Boot & QEMU Runner**: Add an ARM64 Limine/UEFI boot configuration and QEMU runner alongside x64 once `Cosmos.Sdk` ARM64 boot packaging is exercised end-to-end.
