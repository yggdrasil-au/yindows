# How ReactOS Works

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

ReactOS is an open-source operating system designed to be binary-compatible with Windows NT-family applications and drivers (targeting Windows Server 2003 / NT 5.2 ABI semantics in core components, with selective Vista+ extensions). Because its full source is available, it is the clearest place in `.ignore/` to trace how NT-style booting, kernel initialization, drivers, Win32 subsystems, and setup fit together end-to-end.

## Which Local ReactOS Tree to Read

| Tree | Version | Notes |
| --- | --- | --- |
| `.ignore/reactos2` | `0.4.17-dev` (`COPYRIGHT_YEAR "2026"`) | **Primary reference tree** listed in `AGENTS.md`. Full Git checkout; includes `CMakePresets.json`. |
| `.ignore/ReactOS-0.4.16` | `0.4.16` release snapshot | Same top-level directory layout without `.git` or `CMakePresets.json`. Useful when comparing against a tagged release. |

All paths below are relative to `.ignore/reactos2/` unless stated otherwise.

## Layered Architecture Overview

```text
  +-------------------------------------------------------------------+
  |  User Mode (Ring 3)                                               |
  |  +----------------+  +------------------+  +-------------------+  |
  |  | Win32 Apps /   |  | Shell & Tools    |  | Services / Logon  |  |
  |  | base/          |  | explorer, rshell |  | services, lsass,  |  |
  |  | applications/  |  | cmd, filebrowser |  | winlogon, userinit|  |
  |  +-------+--------+  +--------+---------+  +---------+---------+  |
  |          |                    |                      |            |
  |  +-------v--------------------v----------------------v---------+  |
  |  | Win32 API DLLs (dll/win32/: kernel32, advapi32, shell32,    |  |
  |  | setupapi, syssetup) + user32 / gdi32 / win32u               |  |
  |  +-------+-------------------------------------------+---------+  |
  |          | LPC / CSRSS                               |            |
  |  +-------v----------------+  +-----------------------v---------+  |
  |  | smss (Session Manager) |  | csrss + csrsrv + basesrv +      |  |
  |  |                        |  | winsrv (console & Win32 server) |  |
  |  +-------+----------------+  +-----------------------+---------+  |
  |          +--------------------+----------------------+            |
  |                               v                                   |
  |               ntdll.dll (Native API, Loader, RTL)                 |
  +-------------------------------+-----------------------------------+
                                  | System Call Boundary
  +-------------------------------v-----------------------------------+
  |  Kernel Mode (Ring 0)                                             |
  |  +---------------------+  +------------------------------------+  |
  |  | win32k (win32ss/)   |  | ntoskrnl (Executive & Kernel Core) |  |
  |  | ntuser, ntgdi,      |  | ke, ex, mm, io, ob, ps, config,    |  |
  |  | display drivers     |  | se, cc/cache, lpc, fsrtl, inbv     |  |
  |  +---------------------+  +-----------------+------------------+  |
  |  +------------------------------------------+------------------+  |
  |  | Kernel Drivers (drivers/): storage, filesystems, setup/blue |  |
  |  +------------------------------------------+------------------+  |
  |  | HAL (hal/halx86/): PIC/APIC, ACPI, SMP, timers, buses       |  |
  |  +------------------------------------------+------------------+  |
  +---------------------------------------------+---------------------+
                                                |
  +---------------------------------------------v---------------------+
  |  Bootloader: FreeLDR (boot/freeldr/) — BIOS boot sectors & UEFI   |
  +-------------------------------------------------------------------+
```

## Boot-to-Desktop Lifecycle

```text
  [BIOS boot sector / UEFI firmware]
                 |
                 v
  [FreeLDR: boot/freeldr/freeldr/ntldr/winldr.c]
    - Reads freeldr.ini (or txtsetup.sif via setupldr.c for Setup)
    - Detects hardware, builds memory descriptors (wlmemory.c)
    - Loads SYSTEM registry hive (wlregistry.c) & boot-start drivers
    - Transfers control to ntoskrnl + HAL
                 |
                 v
  [ntoskrnl initialization: ke/, ex/, mm/, ob/, ps/, se/, io/, config/]
    - Mounts boot volume via storage + filesystem drivers
    - Loads PnP/boot drivers & starts first user-mode process: smss.exe
                 |
                 v
  [smss.exe: base/system/smss/]
    - Initializes paging files, environment, and subsystems
    - Starts csrss.exe (loads csrsrv + basesrv + winsrv)
    - Starts winlogon.exe
                 |
                 v
  [winlogon.exe: base/system/winlogon/]
    - Reads HKLM\SYSTEM\Setup\SetupType (setup.c)
      - If SetupType != 0 -> launches Setup CmdLine (e.g. setup -mini)
      - Otherwise -> starts services.exe (SCM) & lsass.exe
    - Loads GINA (msgina) / logonui -> spawns userinit.exe
                 |
                 v
  [userinit.exe -> explorer.exe (shell) + Win32 desktop]
```

## Verified Subsystem & File Index (`.ignore/reactos2/`)

### 1. Bootloader & Boot Configuration

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/boot/freeldr/bootsect` | BIOS/MBR/VBR assembly boot sectors (`btrfs.S`, `dosmbr.S`, `ext.S`, `extldr.S`, `fat.S`, `fat32.S`, `faty.S`, `isoboot.S`, `isobtrt.S`, `isombr.S`, `ntfs.S`, `pc98/`). |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/winldr.c` | Windows-compatible NT OS loader (`LoadWindowsCore`, `LoadAndBootWindows`, `LoadAndBootWindowsCommon`). |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/setupldr.c` | Setup loader: locates `txtsetup.sif`, reads `[SetupData]` and `[NLS]`, scans `[SourceDisksFiles]` for boot drivers, adds `BootFileSystem`. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/advopts.c` | F8 Advanced Boot Options menu (Safe Mode, debugging, etc.). |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/wlregistry.c` | Loads and parses registry hives for the NT loader. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/wlmemory.c` | Memory descriptor and paging setup before handing off to `ntoskrnl`. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/inffile.c` | In-memory INF/SIF parser used by FreeLDR and `setupldr`. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/conversion.c` | Physical-to-virtual addressing mode conversion helpers. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/headless.c` | Headless / Emergency Management Services (EMS) serial console support. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/ntldropts.c` | NT kernel command-line load option parsing. |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/registry.c` | CMLib-backed registry hive helpers (`cmboot.h`). |
| `.ignore/reactos2/boot/freeldr/freeldr/disk` | Block device, partitioning, and ramdisk support (`disk.c`, `part_mbr.c`, `part_gpt.c`, `part_brfr.c`, `partition.c`, `ramdisk.c`, `scsiport.c`). |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/uefi` | UEFI FreeLoader backend (`uefildr.c`, `uefisetup.c`, `ueficon.c`, `uefidisk.c`, `uefihw.c`, `uefimem.c`, `uefivid.c`, `uefiutil.c`, `stubs.c`). |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/i386` | x86 entry, HAL stubs, BIOS/PCI/ACPI/APM detection, traps, and multiboot loaders (`pc/`, `pc98/`, `xbox/`). |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/amd64` | x64 entry and low-level helpers (`entry.S`, `int386.S`, `linux.S`, `misc.S`, `pnpbios.S`). |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/arm` | ARM boot/entry/debug/machine support (`boot.S`, `debug.c`, `entry.c`, `macharm.c`). |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/realmode` | Real-mode BIOS/PXE/relocator transition helpers. |
| `.ignore/reactos2/boot/freeldr/freeldr/arch/drivers` | Minimal loader IDE driver (`hwide.c`, `hwidep.h`). |
| `.ignore/reactos2/boot/bootdata` | BootCD/LiveCD manifests & base registry hive INFs (`bootcd.ini`, `bootcd_regtest.ini`, `livecd.inf`, `txtsetup.sif`, `setupreg.inf`, `hivebcd.inf`, `hivecls.inf`, `hivedef.inf`, `hivesft.inf`, `hivesys.inf`, `hiveinst.inf`, `hiveinst_pc98.inf`, `hiveinst_xbox.inf`). |

### 2. HAL & Kernel (`hal/`, `ntoskrnl/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/hal/halx86` | x86/x64 HAL implementations: `acpi/`, `apic/`, `generic/`, `legacy/`, `minihal/`, `mp/`, `pc98/`, `pic/`, `smp/`, `x2apic/`, `xbox/`. |
| `.ignore/reactos2/ntoskrnl/ke` | Kernel core: thread scheduling, IRQL, interrupts, timers, APC/DPC, traps, bugchecks. |
| `.ignore/reactos2/ntoskrnl/ex` | Executive: pool allocator, handle tables, sync primitives, worker threads, atoms, time, EFI helpers. |
| `.ignore/reactos2/ntoskrnl/mm` | Memory Manager: virtual memory, paging, sections, working sets, ARM3 VM. |
| `.ignore/reactos2/ntoskrnl/io/iomgr` | I/O Manager: IRPs, device/driver objects, file I/O routing. |
| `.ignore/reactos2/ntoskrnl/io/pnpmgr` | Plug and Play Manager: device enumeration, bus relations, driver loading. |
| `.ignore/reactos2/ntoskrnl/ob` | Object Manager: object types, namespace, handles, reference counts. |
| `.ignore/reactos2/ntoskrnl/ps` | Process and Thread Manager: process creation, jobs, quotas, thread state. |
| `.ignore/reactos2/ntoskrnl/config` | Configuration Manager: Registry hives, lazy flushing, key control blocks, boot hive loading. |
| `.ignore/reactos2/ntoskrnl/se` | Security Reference Monitor: tokens, ACLs, privileges, access checks. |
| `.ignore/reactos2/ntoskrnl/cc` | Default Cache Manager (compiled when `NEWCC` is `FALSE`). |
| `.ignore/reactos2/ntoskrnl/cache` | Alternative `NEWCC` Cache Manager (`cache/section/io.c` and `sptab.c` are always compiled in `ntos.cmake`; the rest requires `-DNEWCC`). |
| `.ignore/reactos2/ntoskrnl/lpc` | Local Procedure Call IPC used between user-mode processes and CSRSS/services. |
| `.ignore/reactos2/ntoskrnl/fsrtl` | File System Runtime Library shared by filesystem drivers. |
| `.ignore/reactos2/ntoskrnl/fstub` | Disk geometry and MBR/GPT partition table helper stubs. |
| `.ignore/reactos2/ntoskrnl/inbv` | Boot video driver (boot logo / blue screen text output). |
| `.ignore/reactos2/ntoskrnl/kd64` | WinDbg-compatible KD64 kernel debugger. |
| `.ignore/reactos2/ntoskrnl/kdbg` | Built-in interactive kernel debugger. |

### 3. Storage, Filesystem & Setup Drivers (`drivers/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/drivers/storage/partmgr` | Partition manager (`partmgr.c`, `partition.c`, `guid.c`, `utils.c`). |
| `.ignore/reactos2/drivers/storage/mountmgr` | Volume mount point manager (`mountmgr.c`, `database.c`, `device.c`, `point.c`, `symlink.c`, `uniqueid.c`). |
| `.ignore/reactos2/drivers/storage/class` | Storage class drivers (`cdrom`, `classpnp`, `disk`, `ramdisk`, `sfloppy`). |
| `.ignore/reactos2/drivers/storage/ide` | IDE/ATA drivers (`atapi`, `atapi_old`, `legide`, `pciide`, `pciidex`, `uniata`). |
| `.ignore/reactos2/drivers/storage/port` | Port drivers (`buslogic`, `scsiport`, `storahci`, `storport`). |
| `.ignore/reactos2/drivers/storage/floppy` | Floppy controller and disk drivers (`fdc`, `floppy`, `flpydisk`). |
| `.ignore/reactos2/drivers/filesystems` | Filesystems and IPC FS drivers: `btrfs`, `cdfs`, `ext2`, `fastfat` (NT-style FastFAT), `fs_rec` (FS recognizer), `msfs` (mailslot), `mup`, `nfs`, `npfs` (named pipe), `ntfs`, `udfs`, `vfatfs` (legacy ReactOS VFAT). |
| `.ignore/reactos2/drivers/setup/blue` | Text-mode console/screen driver used during text-mode setup (`blue.c`, `font.c`). |

### 4. Subsystems, Native Runtime & Win32 (`dll/`, `subsystems/`, `win32ss/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/dll/ntdll` | Native API stubs, PE image loader (`ldr/`), RTL (`rtl/`), exception/syscall dispatch, debug/ETW support. |
| `.ignore/reactos2/dll/win32/kernel32` | Core Win32 base API DLL. |
| `.ignore/reactos2/dll/win32/advapi32` | Registry, SCM client, security, and crypto Win32 APIs. |
| `.ignore/reactos2/dll/win32/shell32` | Windows Shell namespace, file dialogs, icons, and Explorer integration. |
| `.ignore/reactos2/dll/win32/setupapi` | Device/INF installation engine and setup queues. |
| `.ignore/reactos2/dll/win32/syssetup` | Stage-2 GUI setup DLL (`install.c`, `wizard.c`, `classinst.c`, `security.c`, `netinstall.c`, `addons.c`, `logfile.c`). |
| `.ignore/reactos2/dll/win32/fmifs` | File Management Installable File System dispatcher (`format.c`, `chkdsk.c`, `extend.c`, `compress.c`, `media.c`). |
| `.ignore/reactos2/dll/win32/ufat` | User-mode FAT check/format wrapper (`VfatChkdsk`/`VfatFormat`). |
| `.ignore/reactos2/dll/win32/untfs` | User-mode NTFS check/format wrapper (`NtfsChkdsk`/`NtfsFormat`). |
| `.ignore/reactos2/dll/win32/uext2` | User-mode Ext2 check/format wrapper (`Ext2Chkdsk`/`Ext2Format`). |
| `.ignore/reactos2/dll/win32/ubtrfs` | User-mode Btrfs check/format/info wrapper (`BtrfsChkdsk`/`BtrfsFormat`). |
| `.ignore/reactos2/dll/win32/ucdfs` | User-mode CDFS check/format wrapper (`CdfsChkdsk`/`CdfsFormat`). |
| `.ignore/reactos2/dll/win32/userenv` | User profile and environment block management. |
| `.ignore/reactos2/dll/win32/msgina` | Graphical Identification and Authentication DLL used by `winlogon`. |
| `.ignore/reactos2/subsystems/csr` | Client/Server Runtime Subsystem (`csrlib`, `csrsrv`, `csrss`). |
| `.ignore/reactos2/subsystems/win/basesrv` | Base Win32 CSR server (`dosdev.c`, `nls.c`, `proc.c`, `appcompat.c`, `vdm.c`). |
| `.ignore/reactos2/win32ss/user/ntuser` | Kernel-mode USER window manager, messages, hooks, desktops, input. |
| `.ignore/reactos2/win32ss/user/winsrv` | Win32 CSR server hosting console (`consrv`, `concfg`) and user/desktop UI (`usersrv`). |
| `.ignore/reactos2/win32ss/user/user32` | User-mode USER32 windowing/UI API (plus `user32_vista`, `imm32`). |
| `.ignore/reactos2/win32ss/gdi/ntgdi` | Kernel-mode GDI graphics engine. |
| `.ignore/reactos2/win32ss/gdi/gdi32` | User-mode GDI32 drawing API (plus `gdi32_vista`, `dib`, `diblib`, `eng`). |
| `.ignore/reactos2/win32ss/drivers` | Video/font drivers (`displays`, `font`, `miniport`, `videoprt`, `watchdog`). |
| `.ignore/reactos2/win32ss/win32u` | Low-level `win32k` syscall stub DLL (`main.c`, `sys-stubs.S`, `win32u.spec`). |

### 5. Session, Services, Shell & Applications (`base/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/base/system/smss` | Session Manager: creates pagefiles, crash dump config, subsystems, `csrss`, and `winlogon`. |
| `.ignore/reactos2/base/system/winlogon` | Logon/session controller; dispatches Setup (`SetupType != 0` in `setup.c`) or loads GINA/`services`/`lsass`/`userinit`. |
| `.ignore/reactos2/base/system/services` | Service Control Manager (SCM) database, driver loading, control sets, RPC server. |
| `.ignore/reactos2/base/system/lsass` | Local Security Authority Subsystem process. |
| `.ignore/reactos2/base/system/userinit` | Post-logon initializer that sets user environment and launches the shell. |
| `.ignore/reactos2/base/system/logonui` | Logon UI shell component. |
| `.ignore/reactos2/base/system/autochk` | Boot-time native filesystem integrity checker. |
| `.ignore/reactos2/base/system/chkdsk` | Interactive filesystem check utility. |
| `.ignore/reactos2/base/system/format` | Interactive volume formatter. |
| `.ignore/reactos2/base/system/diskpart` | Partitioning CLI (`active.c`, `assign.c`, `clean.c`, `convert.c`, `create.c`, `delete.c`, `detail.c`, etc.). |
| `.ignore/reactos2/base/system/bootok` | Marks current boot as Last Known Good. |
| `.ignore/reactos2/base/services` | Core user-mode services: `umpnpmgr`, `svchost`, `eventlog`, `rpcss`, `w32time`, `netlogon`, `schedsvc`, `seclogon`, `dhcpcsvc`, `dnsrslvr`, `srvsvc`, `wkssvc`, `wmisvc`, `wuauserv`, and others. |
| `.ignore/reactos2/base/shell/explorer` | Desktop shell, taskbar, Start menu, and notification area. |
| `.ignore/reactos2/base/shell/rshell` | Shared ReactOS shell menus and desktop helpers. |
| `.ignore/reactos2/base/shell/cmd` | Command Prompt interpreter (`cmd.exe`). |
| `.ignore/reactos2/base/shell/filebrowser` | Standalone file browser host. |
| `.ignore/reactos2/base/shell/progman` | Legacy Program Manager. |
| `.ignore/reactos2/base/applications` | Admin/diagnostic apps including `regedit`, `regedt32`, `taskmgr`, `msconfig`, `msconfig_new`, `mmc`, `mmc_new`, `sc`, `shutdown`, `logoff`, `runas`, `cacls`, `atactl`, `cleanmgr`, `drwtsn32`, `dxdiag`, `fltmc`, and `cmdutils/`. |

See [OS Installers and Setup Pipelines](./installers-and-setup.md) and [Recovery Environments and Diagnostics](./recovery-and-diagnostics.md) for detailed coverage of `.ignore/reactos2/base/setup`.

## Relevant to YggdrasilOS

- **Bootloader & partition discovery:** Compare `boot/freeldr/freeldr/disk/part_gpt.c` and `part_mbr.c` with YggdrasilOS's standalone GPT/Limine layout in [Live Boot & OS Installer Plan](../concepts/live-boot-and-installer.md).
- **Volume formatting & `PreOs` CLI:** `dll/win32/fmifs` and `base/system/diskpart` show a clean separation between CLI/UI frontends and filesystem/partition helpers, mirroring `IDiskManagementService` in YggdrasilOS.
- **Registry-driven boot/setup switch:** `winlogon/setup.c`'s `SetupType` check is a simple, robust pattern for distinguishing normal boots from live/setup sessions.
