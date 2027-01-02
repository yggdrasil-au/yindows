# Foreign-OS Compatibility Sandboxes

> **Status:** Win32 PE32+ (with private Registry overlay) & Linux ELF64 Sandboxes Implemented in Phase 3 Waves 2–3.
>
> `x86-64` Windows PE32+ (`.exe`) binaries execute inside `C:\Yindows\Compat\Windows\<SandboxId>\drive_c\` (with private hive `reg\sandbox.reg`) and `x86-64` Linux ELF64 (`.elf`) binaries execute inside `C:\Yindows\Compat\Linux\<SandboxId>\rootfs\` using the shared `X64VirtualMemory` + `X64CpuEmulator` (see [External Code Execution Runtime](../current/execution-runtime.md)). 32-bit PE32 and ELF32 remain header-inspection stubs.

Foreign applications (Windows `.exe` binaries and Linux ELF binaries) often rely on opaque third-party installers, ad-hoc config files, and shared system mutations that do not fit YggdrasilOS's native declarative package manifest model.

## Sandboxed Compatibility Prefixes (`C:\Yindows\Compat\`)

Each foreign application or compatibility environment runs inside an isolated prefix under `C:\Yindows\Compat\<SandboxId>\`:

- **Private filesystem overlay**: Foreign writes targeting system locations (`C:\Windows\`, `C:\Program Files\`, `/usr/`, `/etc/`, `/var/`) are redirected into the prefix's private overlay directory (e.g., `C:\Yindows\Compat\<SandboxId>\fs\`).
- **Private Registry / config hive overlay**: Mutations to Windows Registry keys or Unix dotfiles are captured inside the prefix's private hive (e.g., `C:\Yindows\Compat\<SandboxId>\reg\`) rather than polluting the host OS `OsRegistry`.
- **Isolated personality adapter**: The matching `IOsPersonality` translates foreign API/syscall semantics inside the prefix without exposing core kernel internals.

## Post-Uninstall Leftover Cleanup Boundary

When a user uninstalls or removes a foreign application prefix:

1. **Strictly bounded to sandbox-owned files**: Cleanup deletes only files and private hive entries created inside `C:\Yindows\Compat\<SandboxId>\` (the sandbox overlay itself).
2. **Never delete external user documents**: Files outside the sandbox overlay (for example, documents under a user's Documents or Desktop folders that the foreign app opened, read, or explicitly saved via a user-granted file picker) are **never** classified as app leftovers and are never automatically deleted on uninstall.

This strict boundary prevents data loss while guaranteeing that foreign installers cannot leave hidden residue in the host operating system.

## Execution Backends: Software x64 Sandbox vs. Planned Native Ring-3 x64

The compatibility prefix layout (`C:\Yindows\Compat\Windows\<SandboxId>\` and `C:\Yindows\Compat\Linux\<SandboxId>\`), binary loaders, private Registry hive (`reg\sandbox.reg`), and API/syscall dispatchers are decoupled from how guest CPU instructions execute:

- **Today (`SoftwareX64` — Implemented)**: `X64CpuEmulator` and `X64VirtualMemory` interpret guest `x86-64` instructions inside Ring 0 with strict bounds checks and instruction fuel limits.
- **Planned (`NativeRing3X64` — Phase 3 Waves 5–6)**: Once Layer-1 hardware Ring-3 isolation, per-process MMU page tables, and `SYSCALL`/`SYSRET` land, unmodified `x86-64` ELF64 and PE32+ binaries will run directly on the CPU in Ring 3 while keeping the exact same `Compat\` overlays, handle scoping, and API/syscall dispatchers. `SoftwareX64` remains available for host-side `dotnet test` CI and cross-architecture fallback.

See [Privilege Isolation and Syscall Boundaries](./privilege-isolation-and-syscalls.md) and [Phase 3 Milestone Tracker](../active/phase-3-tracker.md) for the transition plan.
