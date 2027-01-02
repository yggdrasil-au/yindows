# Documentation Lifecycle and Drift Policy

* **Status:** Governance Policy
* **Scope:** Keeping `Docs/` synchronized with `src/`, `tools/`, and EGM specifications

Documentation under `Docs/src/` is partitioned strictly by lifecycle stage so readers never mistake exploratory concepts for implemented behavior.

## Six-Part Partition Rules

| Directory | Purpose | Allowed Content |
| --- | --- | --- |
| `Docs/src/current/` | As-built baseline | Implemented modules, commands, and paths present in `src/` and `tools/`. No speculative features. |
| `Docs/src/active/` | In-flight work | Active milestone trackers and developer workflows currently in progress. |
| `Docs/src/architecture/` | Contracts & ADRs | Stable dependency rules, state machines, disk/file formats, interface seams, and accepted ADRs. |
| `Docs/src/concepts/` | Exploratory designs | Future post-Phase 1 proposals. **Every chapter must display a top `Status: Concept / Exploratory — Not Implemented in Phase 1` banner.** |
| `Docs/src/specs/` | Governance & EGM | Repository policies, single-source coding standards, and published EGM RFCs and formal design specs. |
| `Docs/src/referenceMaterials/` | External reference study | Conceptual/educational guides and verified file indexes for `.ignore/` corpora (no proprietary source code). **Every chapter must display a top `Status: Reference Material — Conceptual & Educational Only` banner.** |

## Anti-Drift Requirements

1. **Single source of truth for code style**: `Docs/src/specs/coding-standards.md` includes the repository root `Style.md` via `mdBook` `\{{#include ../../../Style.md}}` rather than duplicating style rules.
2. **Mandatory `SUMMARY.md` completeness**: Because `Docs/book.toml` sets `create-missing = false`, every `.md` file under `Docs/src/` (except `SUMMARY.md` itself) must be linked in `Docs/src/SUMMARY.md`, and every link in `Docs/src/SUMMARY.md` must resolve to an existing file on disk.
3. **Update docs with milestone completion**: When a milestone in `Docs/src/active/phase-1-tracker.md` completes or an architectural contract changes, update the corresponding `current/` and `architecture/` chapters in the same change set.
4. **Accurate verification claims**: Never mark runtime checks or milestones complete until the build, host tests, static architecture check, or QEMU verification actually passes.
