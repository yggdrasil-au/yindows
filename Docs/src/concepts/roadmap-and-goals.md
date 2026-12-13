# Long-Term Roadmap and Goals

> **Status:** Concept / Exploratory — Not Implemented in Phase 1
>
> This document describes post-Phase 1 goals and architectural direction. None of the runtime systems described below exist in Phase 1 code.

YggdrasilOS Phase 1 establishes the layered foundation, crash-safe configuration, `PreOs`, and minimal graphical shell. Subsequent phases build upward from those boundaries without rewriting Layer 0–2 primitives.

## Phased Direction

1. **Phase 1 (Current Baseline)**: Acyclic 5-layer kernel, independent `PreOs`, A/B CRC32 `OsRegistry`, `SYSTEM` local accounts, host asset staging, shared compositor with isolated `LockScreen`/`LoginScreen`/`Desktop`, and bounds-safe PE/ELF/native inspection stubs.
2. **Phase 2 — Window Management & Core Shell Applications**: Overlapping/focusable windows on top of `UI.Core`, an event/focus broker in `UI.Host`, and built-in shell utilities (File Explorer, Settings, Task Manager, Terminal).
3. **Phase 3 — Ring-3 Isolation, Syscalls & ACL Enforcement**: Hardware MMU address-space isolation, syscall dispatch tables, non-interactive service `SYSTEM` separation, and per-file/per-key ACLs once Cosmos Gen 3 user-mode process primitives exist.
4. **Phase 4 — Native Package Installer & Foreign-OS Sandboxes**: Native Yggdrasil application installation with declarative manifests (`C:\Yindows\Packages\`), dependency-checked uninstallation, and sandboxed Windows/Linux compatibility prefixes (`C:\Yindows\Compat\`).

## Guiding Constraints

- **No speculative interfaces before hardware support**: Syscall numbers, virtual address-space tables, and runtime sandboxes wait until Ring-3 process primitives exist.
- **No non-journaled write amplification**: Future package tracking and compatibility overlays are designed around immutable install-time metadata and isolated directory prefixes rather than logging every runtime file read to FAT32.
