# YggdrasilOS Documentation

* **Status:** Active Documentation Root
* **Scope:** Repository documentation for YggdrasilOS (.NET 10 / Cosmos Gen 3)

This `mdBook` site organizes YggdrasilOS documentation into six lifecycle-separated parts so readers can distinguish Phase 1 baseline behavior from active work, stable architectural contracts, exploratory long-term concepts, formal specifications, and external reference materials:

- **[Part I — Current Implementation](./current/overview.md)**: As-built Phase 2.5 documentation covering the layered kernel, storage, `PreOs` shell, OS services, PowerShell 7 engine, graphical shell/compositor, live backgrounds, build workflow, and the [OS & Application Feature Matrix and Gaps](./current/feature-matrix.md).
- **[Part II — Active Implementation](./active/README.md)**: Phase 1–2 milestone trackers (`Wave 1`–`Wave 4`) and the host Windows 10 asset-staging workflow.
- **[Part III — Architecture & Contracts](./architecture/layered-dependency-model.md)**: Dependency DAG rules, boot/session lifecycle, canonical disk layout, `OsRegistry`/account schemas, compositor contracts, execution-layer seams, and Architecture Decision Records.
- **[Part IV — Concepts, Ideas & Potential Goals](./concepts/roadmap-and-goals.md)**: Planned and exploratory designs including [Desktop & Application UX Features](./concepts/desktop-ux-and-app-features.md) (shared text editing, keyboard shortcuts, clipboard, right-click context menus), [Per-User Data & Clipboard Encryption](./concepts/user-data-encryption.md), macOS-style live backgrounds, native installer & dependency-protected uninstall, foreign-OS sandboxes, and Ring-3 process isolation.
- **[Part V — Governance & Specifications](./specs/doc-lifecycle-and-drift-policy.md)**: Documentation anti-drift rules, repository coding standards (included directly from root `Style.md`), and published Elephant-Goldfish Model (EGM) specifications.
- **[Part VI — Reference Materials](./referenceMaterials/README.md)**: Conceptual and educational guides plus verified file indexes covering the local reference trees under `.ignore/` (ReactOS, Windows NT 5 / XP SP1, Windows 10 22H2 ISO/WinPE/WinRE, WIM/ESD tooling, and WSL). Every reference chapter carries an explicit educational-only banner.

## Building Locally

Install `mdbook` and build or preview from the repository root:

```pwsh
mdbook build Docs
mdbook serve Docs --open
```

Generated HTML is written to `Build/docs/` (ignored by Git). With `create-missing = false` in `Docs/book.toml`, `mdbook build` fails immediately if any link in `Docs/src/SUMMARY.md` is missing on disk.
