# How Windows Works (NT 5 & Windows 10)

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

This chapter connects two complementary Windows reference corpora in `.ignore/`:

- **Windows NT 5 / XP SP1 source tree** (`.ignore/Windows-NT-XP-SP1/`) — Shows the classic NT kernel, subsystem, registry, Win32, and shell source organization.
- **Windows 10 22H2 extracted Pro image** (`.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/`) — Shows how modern Windows reorganized booting (`bootmgfw.efi` + `BCD` + `winload.efi`), session isolation (`wininit` vs `winlogon`), composited UI (`dwm.exe`), recovery (`Winre.wim`), and servicing (`WinSxS`).

No proprietary source code is reproduced here; only verified directory layouts, filenames, and conceptual responsibilities are documented.

## Core Architectural Evolution: NT 5 vs. Windows 10

| Layer | Windows NT 5 (XP SP1) | Windows 10 22H2 (`6_Windows_10_Pro`) |
| --- | --- | --- |
| Firmware & Boot Manager | BIOS `NTLDR` (`base/boot/startup` + `base/boot/bldr`) + `NTDETECT` (`base/boot/detect`) + `boot.ini`; early IA-64 EFI in `base/boot/efi`. | UEFI `bootmgfw.efi` / `bootmgr.efi` or PCAT `bootmgr`, reading binary `BCD` hive (`boot/bcd`, `efi/microsoft/boot/bcd`). |
| OS Loader | Combined inside `NTLDR` (`osloader.c`). | Dedicated `Windows\System32\Boot\winload.efi` / `winload.exe` (and `winresume.efi` / `winresume.exe` for hibernation). |
| Kernel & HAL | `ntoskrnl` (`base/ntos/`) + HAL (`base/hals/`). | `Windows\System32\ntoskrnl.exe` + HAL + driver/kernel-debug transport DLLs under `Windows\Boot\EFI`. |
| Registry Hives | `SYSTEM`, `SOFTWARE`, `SAM`, `SECURITY`, `DEFAULT` (built from `base/ntsetup/hives`). | Adds `COMPONENTS` (WinSxS servicing), `DRIVERS`, `ELAM` (Early Launch Anti-Malware), `BCD-Template`, and `BBI` under `Windows\System32\config`. |
| Session 0 & Logon | `smss` starts `csrss` + `winlogon` in Session 0; `winlogon` hosts `services`, `lsass`, GINA (`msgina`), and interactive user desktop (`userinit` -> `explorer`). | **Session 0 isolation:** `smss` spawns Session 0 (`csrss` + `wininit` -> `services` + `lsass`) separately from interactive Session 1 (`csrss` + `winlogon` -> `LogonUI` + `dwm` + `userinit` -> `explorer`). |
| Graphics / Compositing | `win32k.sys` (`windows/core/kmode`, `ntuser`, `ntgdi`) draws directly to display driver surfaces. | Adds Desktop Window Manager (`dwm.exe`) compositing application surfaces. |
| Component Servicing | INF/CAB updates and Windows File Protection (`base/subsys/sm/sfc`). | Component-Based Servicing (CBS) backed by `Windows\WinSxS` and `Windows\servicing`. |

## Windows 10 Boot & Session 0 Isolation Flow

```text
  [UEFI Firmware] ---> [ESP: /EFI/BOOT/bootx64.efi or Windows\Boot\EFI\bootmgfw.efi]
                              |
                              v  (reads BCD hive)
                       [Windows\System32\Boot\winload.efi]
                              |  (loads ntoskrnl.exe, HAL, SYSTEM/DRIVERS/ELAM hives, boot drivers)
                              v
                       [ntoskrnl.exe]
                              |
                              v
                       [smss.exe (Master Session Manager)]
                         /                        \
                        v                          v
  [Session 0 — Non-Interactive]        [Session 1 — Interactive Desktop]
   - csrss.exe                          - csrss.exe
   - wininit.exe                        - winlogon.exe
       |-- services.exe (SCM)               |-- LogonUI.exe (lock/sign-in)
       +-- lsass.exe (LSA/Auth)             |-- dwm.exe (compositor)
                                            +-- userinit.exe -> explorer.exe
```

## Windows NT 5 Top-Level Source Tree (`.ignore/Windows-NT-XP-SP1/`)

All 21 top-level source directories verified present:

| Directory | Conceptual Purpose |
| --- | --- |
| `.ignore/Windows-NT-XP-SP1/base` | Core OS: kernel (`ntos`), HALs, bootloader, `ntdll`, subsystems, Win32 client/server, filesystems, PnP, setup, services/registry (`screg`), WOW64, WMI. |
| `.ignore/Windows-NT-XP-SP1/drivers` | Hardware & WDM drivers: storage, video, input, serial/parallel, sound, smartcard, net, filters, `watchdog`, `sac`, `ksfilter`. |
| `.ignore/Windows-NT-XP-SP1/ds` | Directory Services & Security: Active Directory, DNS, LDAP/ADSI, `ese98`/`edb500`, `netapi`, and `security/` (LSA, crypto, GINA, auth protocols). |
| `.ignore/Windows-NT-XP-SP1/windows` | Win32 windowing/graphics subsystem (`core/`), accessibility (`oleacc`), IME (`feime`), RichEdit, AppCompat, `advcore`, `netdde`, `winstate`. |
| `.ignore/Windows-NT-XP-SP1/shell` | Windows Shell UI: `explorer`, `shell32`, `comctl32`, `comdlg32`, `shdocvw`, `browseui`, `cpls`, `osshell`, themes, applets. |
| `.ignore/Windows-NT-XP-SP1/com` | COM/DCOM, RPC (`rpc`, `rpcutil`), OLE (`ole32`), COM+ (`mts`), mobile/sync, and service DLLs (`svcdlls`). |
| `.ignore/Windows-NT-XP-SP1/net` | Networking stack: TCP/IP, TDI, NDIS, DHCP, RRAS, IPSec, sockets, UPnP, IrDA, 1394, ATM, QoS, NetBIOS/NetBT. |
| `.ignore/Windows-NT-XP-SP1/admin` | Admin tools, MMC snap-ins, AD admin, WMI providers, `pchealth`, `dcpromo`, Windows Installer (`darwin`), `cmdline`. |
| `.ignore/Windows-NT-XP-SP1/mergedcomponents` | Cross-component build units: `advapi32`, `actxprxy`, `setupinfs`, `uuid`, `wlnotify`, `wmistub`, `dlcheck`, `dload`. |
| `.ignore/Windows-NT-XP-SP1/multimedia` | DirectX, DirectShow (`dshow`), OpenGL, `media`, `netshow`, `danim`, resource manager. |
| `.ignore/Windows-NT-XP-SP1/printscan` | Print spooler/UI, Fax (`fax`, `faxsrv`), scanning, and WIA. |
| `.ignore/Windows-NT-XP-SP1/public` | Public/internal build headers & kits (`sdk`, `ddk`, `halkit`, `ifskit`, `oak`, `processorkit`, `internal`, `tst`). |
| `.ignore/Windows-NT-XP-SP1/published` | Published build-time headers/interfaces (`sdk`, `ddk`, `oak`, `genxddk`, `genxwin`). |
| `.ignore/Windows-NT-XP-SP1/sdktools` | Developer, debugging, and resource utilities (`build`, `gflags`, `verifier`, `windiff`, etc.). |
| `.ignore/Windows-NT-XP-SP1/termsrv` | Terminal Services / RDP stack, licensing, `remdsk`, session directory. |
| `.ignore/Windows-NT-XP-SP1/tools` | Build/postbuild scripts, cross-arch toolchains (`x86`, `ia64`, `win64`, `tools16`), SP/QFE lists, WPP config. |
| `.ignore/Windows-NT-XP-SP1/inetcore` | Browser engine & protocols: `mshtml`, `urlmon`, `wininet`, `winhttp`, `outlookexpress`, `passport`, `digest`. |
| `.ignore/Windows-NT-XP-SP1/inetsrv` | Server Internet components: IIS, MSMQ, Indexing/Query (`query`), international word breakers (`intlwb`). |
| `.ignore/Windows-NT-XP-SP1/enduser` | Bundled end-user components: NetMeeting, Speech, Windows Update (`windows.com`), Internet Games, troubleshooting, redistributables. |
| `.ignore/Windows-NT-XP-SP1/loc` | Localization binaries (`bin/`). |
| `.ignore/Windows-NT-XP-SP1/developer` | Developer sample/test area (`sam/`). |

## Verified Deep-Research Index: NT 5 Core (`.ignore/Windows-NT-XP-SP1/`)

### Boot, Firmware & Boot Entries

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows-NT-XP-SP1/base/boot/bldr` | Classic NT OS loader (`osloader.c`, `advboot.c`, `bootstat.c`, `hiber.c`, `netboot.c`, `regboot.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/bootcode` | MBR, FAT, NTFS, and El Torito CD (`etfs/`) boot sectors plus `nlspatch/patchbc.c`. |
| `.ignore/Windows-NT-XP-SP1/base/boot/setup` | `setupldr` implementation (`setup.c`, `arcdtect.c`, `arcdisp.c`, `config.c`, `decomp.c`, `oemdisk.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/efi` | Early IA-64 EFI loader layer (`entry.c`, `sumain.c`, `arcemul.c`, `arctree.c`, `acpidtct.c`, `efiutil.c`, `netboot2.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/detect` | `NTDETECT` real-mode hardware detection (`hwdetect.c`, `pcibios.c`, `pcienum.c`, `diskc.c`, `keybdc.c`, `mousec.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/bootvid` | Boot-time VGA display driver (`bootvid.c`, `vga.c`, `bootdata.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/oschoice` | Remote Installation Services (RIS) OS chooser. |
| `.ignore/Windows-NT-XP-SP1/base/boot/startup` | Real-mode x86 `ntldr` startup stub (`i386/su.asm`, `i386/main.c`, `i386/a20.asm`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/startrom` | PXE network boot ROM loader (`i386/main.c`, `i386/mtftp.c`). |
| `.ignore/Windows-NT-XP-SP1/base/boot/tftplib` | TFTP/UDP client library for network boot (`tftp.c`, `udp.c`, `conn.c`). |
| `.ignore/Windows-NT-XP-SP1/base/efiutil` | EFI utilities: `diskpart`, `efichk`, `efifmt`, `efintldr`, `efinvram`, `cdboot`, `launcher`. |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/bootent` | Shared boot-entry abstraction (`sbentry.c`, `bootini/bootient.c`, `efi/efisbent.c`). |

### Kernel, HAL, Storage, Filesystems & PnP

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows-NT-XP-SP1/base/ntos/init` | Kernel bootstrap, MP/PAE build variants, boot logo animation (`init.c`, `ntoskrnl.c`, `bootvid.c`, `anim.c`). |
| `.ignore/Windows-NT-XP-SP1/base/ntos/ke` | Kernel core: scheduler, interrupts, DPCs, APCs, traps, synchronization. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/ex` | Executive: pools, handles, worker threads, atoms, executive sync, system info *(ReactOS counterpart: `.ignore/reactos2/ntoskrnl/ex`)*. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/mm` | Memory Manager: paging, VADs, sections, working sets. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/io` | I/O Manager (`iomgr/`) and Kernel PnP Manager (`pnpmgr/`). |
| `.ignore/Windows-NT-XP-SP1/base/ntos/ob` | Object Manager: types, namespace, reference counting, security hooks. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/ps` | Process and Thread Manager. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/config` | Configuration Manager / Registry hives (`cmboot.c`, `cminit.c`, `cmapi.c`, `cmchek.c`, `cmhvlist.c`, `cmnotify.c`, plus `chkreg/`, `cmkd/`, `utils/`). |
| `.ignore/Windows-NT-XP-SP1/base/ntos/se` | Security Reference Monitor (tokens, ACLs, privileges, auditing). |
| `.ignore/Windows-NT-XP-SP1/base/ntos/cache` | Cache Manager. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/lpc` | Local Procedure Call facility. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/fsrtl` | File System Runtime Library (oplocks, locks, MCBs, tunneling). |
| `.ignore/Windows-NT-XP-SP1/base/ntos/fstub` | Disk geometry and partition-table helper stubs. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/po` | Power Manager. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/wmi` | WMI kernel support and ETW. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/kd64` | Kernel debugger protocol and transport. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/dbgk` | User-mode debugging subsystem support. |
| `.ignore/Windows-NT-XP-SP1/base/ntos/rtl` | Kernel/user shared Runtime Library. |
| `.ignore/Windows-NT-XP-SP1/base/hals` | HAL implementations (`halacpi`, `halmps`, `halsp`, `halx86`, `halia64`, `halssc`). |
| `.ignore/Windows-NT-XP-SP1/base/fs` | Filesystems and redirectors: `fastfat`, `ntfs`, `cdfs`, `udfs`, `npfs`, `mailslot`, `mup`, `srv`, `utils/` (see [Recovery](./recovery-and-diagnostics.md)). |
| `.ignore/Windows-NT-XP-SP1/drivers/storage` | Storage stack: `classpnp`, `disk`, `cdrom`, `ide`, `partmgr`, `port`, `scsiport`, `ramdisk`, `volsnap`, `newft`, `mpath`, `iscsiprt`. |
| `.ignore/Windows-NT-XP-SP1/base/pnp` | User-mode PnP stack: `cfgmgr32`, `umpnpmgr`, `setupapi`, `newdev`, `hdwwiz`. |

### Native Runtime, Subsystems, Security, Win32 & Shell

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows-NT-XP-SP1/base/ntdll` | Native user-mode runtime, PE loader (`ldrapi.c`, `ldrinit.c`, `ldrsnap.c`), CSR client helpers, SxS activation contexts. |
| `.ignore/Windows-NT-XP-SP1/base/subsys/sm` | Session Manager (`smss`) and Windows File Protection (`sfc/`). |
| `.ignore/Windows-NT-XP-SP1/base/subsys/csr` | Client/Server Runtime Subsystem (`csrss/`, `server/`). |
| `.ignore/Windows-NT-XP-SP1/base/subsys/posix` | POSIX subsystem (`psxss/`). |
| `.ignore/Windows-NT-XP-SP1/base/win32` | Win32 base client (`client/` = `kernel32`), server (`server/` = `basesrv`), SxS (`fusion/`), NLS (`winnls/`). |
| `.ignore/Windows-NT-XP-SP1/base/screg/sc` | Service Control Manager (`services.exe`), `sc.exe`, `svchost.exe`, `bootok/`, `bootvrfy/`. |
| `.ignore/Windows-NT-XP-SP1/base/screg/winreg` | Local/remote Registry API server, client, and performance counters (`perflib/`). |
| `.ignore/Windows-NT-XP-SP1/ds/security/base` | LSA (`lsa/`), audit, and credential/key management. |
| `.ignore/Windows-NT-XP-SP1/ds/security/gina` | Logon/GINA components (`msgina/`, `userinit/`, `userenv/`, `policy/`, `profmap/`, `shutdown/`, `sunlogon/`, `wlballoon/`). |
| `.ignore/Windows-NT-XP-SP1/windows/core` | `win32k.sys` and Win32 core (`kmode/`, `umode/`, `ntuser/`, `ntgdi/`, `ntcon/`, `winsrv/`, `dxkernel/`, `wow6432/`, `wow64win/`). |
| `.ignore/Windows-NT-XP-SP1/shell` | Shell UI: `explorer/`, `shell32/`, `osshell/`, `comctl32/`, `comdlg32/`, `shdocvw/`, `browseui/`, `cpls/`. |

> **Snapshot gap note:** In `.ignore/Windows-NT-XP-SP1/`, `ds/security/gina/dirs` lists `winlogon` (the canonical XP SP1 location), but the `winlogon/` subdirectory is **not present** in this snapshot. Study ReactOS's `.ignore/reactos2/base/system/winlogon` alongside `ds/security/gina/sunlogon` and `mergedcomponents/wlnotify` instead.

## Verified Deep-Research Index: Windows 10 22H2 Pro

Base root: `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/`

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/EFI` | UEFI boot manager (`bootmgfw.efi`, `bootmgr.efi`), `memtest.efi`, `winsipolicy.p7b`, `boot.stl`, and 11 KD transport DLLs. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/PCAT` | BIOS/PCAT `bootmgr`, `bootnxt`, `bootuwf.dll`, `bootvhd.dll`, `memtest.exe`. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/Fonts` | 16 boot-phase `.ttf` fonts (including `segoe_slboot.ttf`, `segmono_boot.ttf`, `wgl4_boot.ttf`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/Resources/bootres.dll` | Boot UI visual resources and spinner/logo assets. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Boot` | `winload.efi`, `winload.exe`, `winresume.efi`, `winresume.exe`. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/config` | Core registry hives: `SYSTEM`, `SOFTWARE`, `SAM`, `SECURITY`, `DEFAULT`, `COMPONENTS`, `DRIVERS`, `ELAM`, `BCD-Template`, `BBI` (plus `.LOG1`/`.LOG2`, `TxR/`, `RegBack/`, `Journal/`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/smss.exe` | Master Session Manager spawning Session 0 and Session 1+. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/wininit.exe` | Session 0 initializer (`services.exe`, `lsass.exe`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/winlogon.exe` | Interactive session logon controller (`LogonUI.exe`, `userinit.exe`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/services.exe` | Service Control Manager (Session 0). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/lsass.exe` | Local Security Authority Subsystem (Session 0). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/dwm.exe` | Desktop Window Manager compositor. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/LogonUI.exe` | Lock screen and credential prompt UI. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/userinit.exe` | Post-logon user shell launcher. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/explorer.exe` | Desktop shell, taskbar, and File Explorer. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/WinSxS` | Side-by-side component store powering Component-Based Servicing (CBS). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/servicing` | CBS servicing packages, manifests, and update state. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Recovery` | On-disk `Winre.wim` and `ReAgent.xml` (see [Recovery](./recovery-and-diagnostics.md)). |

## Relevant to YggdrasilOS

- **Session/compositor separation:** Windows 10's split between `LogonUI.exe`, `dwm.exe`, and `explorer.exe` aligns conceptually with YggdrasilOS's isolated screens (`LockScreen`, `LoginScreen`, `Desktop`) over `SharedCompositor` in [UI Compositor and Isolated Screens](../architecture/ui-compositor-and-screens.md).
- **Boot metadata separation:** Windows's `BCD` hive + `winload.efi` mirrors YggdrasilOS's split between Limine configuration (`limine.conf`), `BootMenuController`, and `HKLM\Boot\*` registry keys.
- **Registry hives & servicing:** Compare `Windows\System32\config` hives against YggdrasilOS's `system.reg.a`/`.b` and `accounts.reg.a`/`.b` design in [Registry and Local Accounts](../architecture/registry-and-accounts.md), and `WinSxS` against [Native Installer and Package Ownership](../concepts/native-installer-and-ownership.md).
