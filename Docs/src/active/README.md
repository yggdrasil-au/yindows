# Active Implementation Overview

* **Status:** Active / Phase 1
* **Scope:** Ongoing Phase 1 milestone tracking and host-to-guest asset provisioning workflow

Part II tracks the implementation work defined in the [Phase 1 Formal Design Specification](../specs/egm/phase-1/design-spec.md). Once a milestone is verified and merged, its architectural contracts belong in [Part III](../architecture/layered-dependency-model.md) and its as-built behavior belongs in [Part I](../current/overview.md).

## Contents

- [Phase 1 Milestone Tracker](./phase-1-tracker.md) — Milestone breakdown (`M0`–`M7`), target files, and acceptance gates.
- [Asset Staging and Fallbacks](./asset-staging-and-fallbacks.md) — Zero-admin host Windows 10 asset extraction (`tools/AssetSeeder`), `Build\assets.seed.img`, first-boot guest seeding, and offline compiled fallbacks.
