# Reference Materials Overview

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

This section maps the local reference corpora stored inside the Git-ignored `.ignore/` directory at the repository root. Its goal is to give YggdrasilOS / YindowsOS contributors a conceptual understanding of how **ReactOS**, **Windows NT 5 (XP SP1)**, **Windows 10 (22H2)**, their **OS installers**, and their **recovery/diagnostic environments** work — along with a verified index of directories and key files for deeper clean-room study when designing similar features.

## Clean-Room & Repository Rules

- **Local study only:** `.ignore/` is excluded from Git and is never compiled into, linked with, or shipped by YggdrasilOS.
- **Conceptual documentation only:** Chapters in `Docs/src/referenceMaterials/` describe architecture, boot/install/recovery flows, file layouts, and module responsibilities. No proprietary source code from `.ignore/Windows-NT-XP-SP1/` is reproduced here.
- **Read-only corpora:** Do not edit, delete, or extract archives inside `.ignore/` unless explicitly asked.
- **Verified paths:** Every concrete `.ignore/...` path cited in this section was verified to exist on disk.

## `.ignore/` Corpus Inventory

| Folder | Version / Origin | Kind | Primary Study Value |
| --- | --- | --- | --- |
| `.ignore/reactos2` | ReactOS `0.4.17-dev` (Git checkout, `COPYRIGHT_YEAR "2026"`) | C/ASM source tree | Primary open-source NT-architecture reference (`AGENTS.md` default): FreeLDR, `ntoskrnl`, `win32ss`, setup library, text/GUI installers, recovery console. |
| `.ignore/ReactOS-0.4.16` | ReactOS `0.4.16` (release snapshot, no `.git`) | C/ASM source tree | Stable release comparison baseline alongside `reactos2` (same top-level layout, without `.git` or `CMakePresets.json`). |
| `.ignore/Windows-NT-XP-SP1` | Windows NT 5 (XP SP1 / Server 2003 era) | Source tree snapshot | Historical reference for classic NT boot (`NTLDR`), Executive, Registry, Win32, `setupdd`/`usetup`/`syssetup`, OOBE, and `spcmdcon.sys` Recovery Console (`AGENTS.md` default). |
| `.ignore/Windows1022H2_ISO` | Windows 10 22H2 (`10.0.19041.3803`, `vb_release`, `en-US`) | ISO payload + extracted trees + docs | Modern UEFI/BCD boot chain, WinPE, Windows Setup, WinRE (`Winre.wim`), `ReAgent.xml`, WinSxS servicing, and WIM/ESD format documentation. |
| `.ignore/ESD/WIM_extractor` | Custom `.NET 10` utility (`EsdWimExtractor`) | C# source project | Zero-dependency inspector/extractor for Classic WIM v1.13 (`LZX`) and Solid ESD v0.14 (`LZMS`) archives with SHA-1 verification. |
| `.ignore/WSL` | Canonical Ubuntu on WSL (`WSL-DistroLauncher`) | C++ / Go / MSIX source | Reference for packaging, registering, initializing, and launching a foreign-OS rootfs environment from a host OS. |
| `.ignore/tmp` | Local scratch screenshots (PNG files) | Non-code scratch | Local UI screenshots only; not a technical reference corpus. |

## Chapter Guide

1. **[How ReactOS Works](./reactos-architecture.md)** — NT-compatible open-source stack from FreeLDR through `ntoskrnl`, drivers, `win32ss`, session services, and `explorer`/`rshell`.
2. **[How Windows Works (NT 5 & Windows 10)](./windows-nt-architecture.md)** — Core Windows architecture and its evolution from NT 5 (`NTLDR`, single-session `winlogon`) to Windows 10 22H2 (`bootmgfw.efi`/`BCD`/`winload.efi`, Session 0 isolation, `dwm`, `WinSxS`).
3. **[OS Installers and Setup Pipelines](./installers-and-setup.md)** — Side-by-side comparison of ReactOS two-stage setup, Windows NT 5 text-mode/GUI setup, and Windows 10 image-based WinPE/DISM/OOBE setup.
4. **[Recovery Environments and Diagnostics](./recovery-and-diagnostics.md)** — How XP Recovery Console (`cmdcons`), ReactOS `cmdcons` / FreeLDR F8 options, and Windows 10 WinPE / WinRE (`Winre.wim`, `ReAgent.xml`, `bootrec`, `bcdboot`) recover unbootable systems.
5. **[WIM/ESD Image Packaging and ISO Media](./wim-esd-and-iso-packaging.md)** — Classic WIM v1.13 vs Solid ESD v0.14, single-instance SHA-1 deduplication, Windows 10 ISO layout, and the `.ignore/ESD/WIM_extractor` codebase.
6. **[WSL and Foreign-OS Launchers](./wsl-and-foreign-os-launchers.md)** — How Canonical/Microsoft's `WSL-DistroLauncher` registers, initializes, and runs Linux user space via `wslapi.dll` and MSIX packaging.
7. **[Master Reference File Index](./master-file-index.md)** — Cross-corpus lookup table indexed by YggdrasilOS feature domain.

## Quick Lookup by YggdrasilOS Subsystem

| YggdrasilOS Area | Existing Project Doc | Best Reference Chapter |
| --- | --- | --- |
| Bootloader, boot menu & session gate | [Boot and Session Lifecycle](../architecture/boot-and-session-lifecycle.md) | [How ReactOS Works](./reactos-architecture.md), [How Windows Works](./windows-nt-architecture.md) |
| Disk layout, GPT/MBR, VFS & storage | [Kernel, VFS, and Storage](../current/kernel-and-storage.md), [Disk Layout and Assets](../architecture/disk-layout-and-assets.md) | [Master Reference File Index](./master-file-index.md) |
| `PreOs` recovery shell & diagnostics | [Pre-OS Boot Menu and Shell](../current/preos.md) | [Recovery Environments and Diagnostics](./recovery-and-diagnostics.md) |
| Live boot, OS installer & multi-target boot | [Live Boot & OS Installer Plan](../concepts/live-boot-and-installer.md) | [OS Installers and Setup Pipelines](./installers-and-setup.md) |
| Registry, hives & local accounts | [OS Services](../current/os-services.md), [Registry and Local Accounts](../architecture/registry-and-accounts.md) | [How ReactOS Works](./reactos-architecture.md), [How Windows Works](./windows-nt-architecture.md) |
| Compositor, windowing & desktop shell | [Graphical Shell and Compositor](../current/ui-shell.md), [UI Compositor and Isolated Screens](../architecture/ui-compositor-and-screens.md) | [How ReactOS Works](./reactos-architecture.md), [How Windows Works](./windows-nt-architecture.md) |
| Image-based deployment & asset staging | [Asset Staging and Fallbacks](../active/asset-staging-and-fallbacks.md) | [WIM/ESD Image Packaging and ISO Media](./wim-esd-and-iso-packaging.md) |
| Foreign-OS compatibility sandboxes | [Foreign-OS Compatibility Sandboxes](../concepts/foreign-os-compatibility-sandboxes.md) | [WSL and Foreign-OS Launchers](./wsl-and-foreign-os-launchers.md) |
| Native package ownership & servicing | [Native Installer and Package Ownership](../concepts/native-installer-and-ownership.md) | [How Windows Works](./windows-nt-architecture.md) (`WinSxS` / `servicing`) |
| Execution layers & syscall boundaries | [Execution-Layer Boundaries](../architecture/execution-layer-boundaries.md), [Privilege Isolation and Syscalls](../concepts/privilege-isolation-and-syscalls.md) | [How ReactOS Works](./reactos-architecture.md), [How Windows Works](./windows-nt-architecture.md) |
