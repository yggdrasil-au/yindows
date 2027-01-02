# Active Implementation Overview

* **Status:** Active / Phase 3 Waves 1–3 Complete; Waves 4–6 Planned
* **Scope:** Phase 3 execution & Ring-0/Ring-3 tracker, completed Phase 1–2 trackers, and host-to-guest asset provisioning workflow

Part II tracks active and queued implementation work defined in the [EGM Specifications](../specs/egm/README.md). Once a milestone is verified and merged, its architectural contracts belong in [Part III](../architecture/layered-dependency-model.md) and its as-built behavior belongs in [Part I](../current/overview.md).

## Contents

- [Phase 3 Milestone Tracker](./phase-3-tracker.md) — Completed Phase 3 Waves 1–3.5 software sandboxes (WebAssembly, Win32 PE32+, Linux ELF64, execution-layer refactor) and planned Waves 4–6 (Ring-0/Ring-3 hardware isolation, `SYSCALL`/`SYSRET`, and native `x86-64` guest execution).
- [Phase 2 Milestone Tracker](./phase-2-tracker.md) — Completed Phase 2 Wave 1–4 milestones (`Settings`, `File Explorer`, `System Monitor`, `PowerShell 7`, Live Boot & 4-Partition GPT/Limine Installer, Multi-Target Boot Manager, and redesigned Start Menu) on top of `UI.WindowManager`.
- [Phase 1 Milestone Tracker](./phase-1-tracker.md) — Completed Phase 1 milestone baseline (`M0`–`M7`) and verification gates.
- [Asset Staging and Fallbacks](./asset-staging-and-fallbacks.md) — Zero-admin host Windows 10 asset extraction (`tools/AssetSeeder`), `Build\assets.seed.img`, first-boot guest seeding, and offline compiled fallbacks.
