# Native Installer and Package Ownership

> **Status:** Concept / Exploratory — Not Implemented in Phase 1
>
> This document describes a future native package management design. Neither the OS installer nor `C:\Yindows\Packages\` manifest enforcement is implemented in Phase 1.

A central long-term goal of YggdrasilOS is eliminating orphaned DLLs, broken shared libraries, and registry clutter across native software installs and uninstalls without paying runtime read-tracking costs on FAT32.

## Native-Only Installation Through the OS Installer

Native Yggdrasil applications (`YAPP` packages) will be installed exclusively through the built-in OS package installer rather than arbitrary self-extracting setup scripts mutating system directories directly:

- Installing a package requires a signed or locally verified declarative manifest listing every file path, `OsRegistry` key, and package dependency the application owns.
- Files and Registry keys written outside an active installer transaction are not treated as package-owned shared assets.

## Immutable Per-Package Manifests (`C:\Yindows\Packages\`)

Each installed native package stores one immutable manifest file under `C:\Yindows\Packages\<PackageId>\manifest.yapp` containing:

- `PackageId` and semantic version
- `OwnedFiles`: explicit list of files installed by the package
- `OwnedRegistryKeys`: explicit `OsRegistry` paths created for the package
- `Dependencies`: explicit list of required `PackageId`s (and version ranges)

Because manifests are written once at install time and removed only at uninstall time, normal application execution causes zero metadata writes on non-journaled FAT32.

## In-RAM Reverse-Dependency Graph

At OS boot (and updated in memory on install/uninstall), the package service scans `C:\Yindows\Packages\` and builds an in-RAM reverse-dependency graph mapping each `PackageId` and shared file/component to the set of installed packages that declare a dependency on it.

## Dependency-Protected Uninstall Rule

When a user or administrator requests uninstallation of package `P`:

1. **Block ONLY for declared dependencies**: The installer checks the in-RAM reverse-dependency graph. Deletion is blocked (or warned with explicit dependent package names) **only** if another installed package declares `P` (or a file owned by `P`) as a dependency in its manifest.
2. **Never block for arbitrary readers**: Runtime file reads by file browsers, search indexers, backup tools, or unrelated applications are never recorded on disk and never pin a package against uninstallation.
3. **Clean removal**: When no installed package declares a dependency on `P`, the installer deletes `P`'s `OwnedFiles`, `OwnedRegistryKeys`, and its manifest under `C:\Yindows\Packages\`.
