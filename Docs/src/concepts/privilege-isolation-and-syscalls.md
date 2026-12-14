# Privilege Isolation and Syscall Boundaries

> **Status:** Concept / Exploratory — Not Implemented in Phase 1
>
> This document describes future hardware isolation and security mechanisms. In Phase 1, all code runs in Ring 0 with `SYSTEM` holding full privileges.

## Current Phase 1 State

In Phase 1, Cosmos Gen 3 compiles `src/` into one Ring-0 NativeAOT kernel binary running in a single address space. `AccountService` and `SessionManager` establish logical identity (`SYSTEM`, `Admin`, `Standard`) and `OsRegistry` persistence, while `DisplayModeController` and `UiSessionHost` enforce software module boundaries rather than hardware memory protection.

## Prerequisites for Ring-3 Isolation

Moving applications, foreign personalities, and graphical shell components out of Ring 0 requires the following milestones in Cosmos Gen 3 and YggdrasilOS:

1. **Per-Process Virtual Address Spaces**: Page-table isolation via the MMU so a crashing or untrusted Ring-3 process cannot read or overwrite kernel memory or another process's heap.
2. **Syscall Dispatch Boundary**: A defined Ring-3 to Ring-0 transition mechanism (such as `syscall`/`sysret` on x64 or `svc` on ARM64) validating user pointers, handle tables, and buffer lengths before touching VFS, Registry, or compositor memory.
3. **Handle & Capability Tables**: Replacing direct object references with kernel-validated integer handles scoped per process and security token.

## Solitary-User Personal Device Model & UAC Elevation Accounts

YggdrasilOS targets personal devices (laptops, desktops, tablets) centered around a **single unprivileged primary user** plus separate **elevation/authorization-only administrator accounts**:

- **Interactive Standard User (`IsInteractive = true`, `PrivilegeLevel.Standard`)**: The everyday desktop login account does **not** hold unrestricted administrator privileges by default.
- **UAC / Elevation-Only Admin Accounts (`IsInteractive = false`, `PrivilegeLevel.Admin`)**: Hidden from `LoginScreen` so the user never logs directly into an admin desktop, yet verified via `IAccountService.VerifyCredentials(...)` whenever a UAC / `sudo`-style administrative action requires elevation.
- **Toggleable Account Roles & Login Eligibility**: Administrators can toggle accounts between `Login` (`IsInteractive = true`) and `UAC-Only` (`IsInteractive = false`), provided at least one interactive login account remains active so the device can never lock itself out.
- **Future Elevation Password Policy**: Once password policies are enforced for elevation, restricting `SYSTEM` to `UAC-Only` or disabling empty-password UAC requires that at least one other password-protected `Admin` account exists so Standard sessions cannot become locked out of administrative elevation.

## Future ACL Enforcement and `SYSTEM` Separation

Once Ring-3 processes and syscall handle validation exist:

- **Non-interactive `SYSTEM` principal**: Reserve `SYSTEM` for non-interactive kernel/OS services (`IsInteractive = false`), enforcing that unprivileged `Standard` users can modify only their own profile/password while administrative operations require UAC elevation against an `Admin` / `System` principal.
- **Per-object ACL enforcement**: Enforce read/write/execute permissions on VFS paths, `OsRegistry` subtrees, and `C:\Yindows\Packages\` / `C:\Yindows\Compat\` prefixes at the syscall boundary.
- **Out-of-process UI surfaces**: Move `LockScreen`, `LoginScreen`, and `Desktop` into separate Ring-3 processes communicating with a privileged compositor/display server over IPC handles, preserving the `IUiScreen` and `UiTransitionIntent` seams introduced in Phase 1.
