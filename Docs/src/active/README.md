# Active Implementation Overview

* **Status:** Active / Phase 2 Wave 2 Complete
* **Scope:** Phase 2 planning tracker, completed Phase 1 baseline tracker, and host-to-guest asset provisioning workflow

Part II tracks active and queued implementation work defined in the [EGM Specifications](../specs/egm/README.md). Once a milestone is verified and merged, its architectural contracts belong in [Part III](../architecture/layered-dependency-model.md) and its as-built behavior belongs in [Part I](../current/overview.md).

## Contents

- [Phase 2 Milestone Tracker](./phase-2-tracker.md) — Completed Phase 2 Wave 1 & Wave 2 milestones (`P2-M0`–`P2-M5` and Wave 2 UX, EDID, UAC, resizing, `File Explorer`, and O(1) drive-space caching) for the Window Manager, `Settings`, and `File Explorer`.
- [Phase 1 Milestone Tracker](./phase-1-tracker.md) — Completed Phase 1 milestone baseline (`M0`–`M7`) and verification gates.
- [Asset Staging and Fallbacks](./asset-staging-and-fallbacks.md) — Zero-admin host Windows 10 asset extraction (`tools/AssetSeeder`), `Build\assets.seed.img`, first-boot guest seeding, and offline compiled fallbacks.
