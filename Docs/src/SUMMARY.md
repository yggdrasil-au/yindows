# Summary

[Introduction](./introduction.md)

# Part I — Current Implementation

- [System Overview](./current/overview.md)
- [Build and Run](./current/build-and-run.md)
- [Kernel, VFS, and Storage](./current/kernel-and-storage.md)
- [Pre-OS Boot Menu and Shell](./current/preos.md)
- [OS Services (Registry, Accounts, Time, Execution)](./current/os-services.md)
- [Yggdrasil PowerShell 7 Engine](./current/powershell.md)
- [External Execution Runtime (WASM, Win32 & Linux)](./current/execution-runtime.md)
- [Graphical Shell and Compositor](./current/ui-shell.md)
- [OS & Application Feature Matrix and Gaps](./current/feature-matrix.md)

# Part II — Active Implementation

- [Active Work Overview](./active/README.md)
- [Phase 1 Milestone Tracker](./active/phase-1-tracker.md)
- [Phase 2 Milestone Tracker](./active/phase-2-tracker.md)
- [Phase 3 Milestone Tracker](./active/phase-3-tracker.md)
- [Asset Staging and Fallbacks](./active/asset-staging-and-fallbacks.md)

# Part III — Architecture & Contracts

- [Layered Dependency Model](./architecture/layered-dependency-model.md)
- [Boot and Session Lifecycle](./architecture/boot-and-session-lifecycle.md)
- [Disk Layout and Assets](./architecture/disk-layout-and-assets.md)
- [Registry and Local Accounts](./architecture/registry-and-accounts.md)
- [UI Compositor and Isolated Screens](./architecture/ui-compositor-and-screens.md)
- [Execution-Layer Boundaries](./architecture/execution-layer-boundaries.md)
- [Reusable Modules and Portability Tiers](./architecture/reusable-modules.md)
- [Architecture Decision Records](./architecture/adr/README.md)
  - [ADR-0001: Layered Kernel Architecture](./architecture/adr/0001-layered-kernel-architecture.md)
  - [ADR-0002: Window Manager and App Isolation](./architecture/adr/0002-window-manager-and-app-isolation.md)

# Part IV — Concepts, Ideas & Potential Goals

- [Long-Term Roadmap and Goals](./concepts/roadmap-and-goals.md)
- [Live Boot & OS Installer Plan](./concepts/live-boot-and-installer.md)
- [macOS-Style Live Backgrounds Plan](./concepts/live-backgrounds.md)
- [Planned Desktop & Application UX Features](./concepts/desktop-ux-and-app-features.md)
- [Per-User Data & Clipboard Encryption](./concepts/user-data-encryption.md)
- [Native Installer and Package Ownership](./concepts/native-installer-and-ownership.md)
- [Foreign-OS Compatibility Sandboxes](./concepts/foreign-os-compatibility-sandboxes.md)
- [Privilege Isolation and Syscall Boundaries](./concepts/privilege-isolation-and-syscalls.md)
- [Filesystems Support Roadmap](./concepts/filesystems-roadmap.md)
- [Archive, Text, and Disc Image Format Plans](./concepts/archive-and-disc-image-formats.md)
- [Basic Notepad App Plan (Notepad++ Style)](./concepts/notepad-app-plan.md)
- [Ideas Backlog](./concepts/ideas-backlog.md)

# Part V — Governance & Specifications

- [Documentation Lifecycle and Drift Policy](./specs/doc-lifecycle-and-drift-policy.md)
- [Coding Standards](./specs/coding-standards.md)
- [Code Quality Analysis (CodebaseAnalyzer)](./specs/code-quality-analysis.md)
- [EGM Specification Index](./specs/egm/README.md)
  - [Phase 1: Modular Foundation & Minimal Windows 10 Visual Shell (RFC)](./specs/egm/phase-1/concepts-brief.md)
  - [Phase 1: Formal Design Specification](./specs/egm/phase-1/design-spec.md)
  - [Phase 2: Modular Window Manager & Settings App](./specs/egm/phase-2/design-spec.md)

# Part VI — Reference Materials

- [Reference Materials Overview](./referenceMaterials/README.md)
- [How ReactOS Works](./referenceMaterials/reactos-architecture.md)
- [How Windows Works (NT 5 & Windows 10)](./referenceMaterials/windows-nt-architecture.md)
- [OS Installers and Setup Pipelines](./referenceMaterials/installers-and-setup.md)
- [Recovery Environments and Diagnostics](./referenceMaterials/recovery-and-diagnostics.md)
- [WIM/ESD Image Packaging and ISO Media](./referenceMaterials/wim-esd-and-iso-packaging.md)
- [WSL and Foreign-OS Launchers](./referenceMaterials/wsl-and-foreign-os-launchers.md)
- [Master Reference File Index](./referenceMaterials/master-file-index.md)
