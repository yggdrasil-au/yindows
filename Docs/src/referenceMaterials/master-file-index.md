# Master Reference File Index

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

Use this cross-corpus table to jump straight to the right `.ignore/` directory or file when researching a specific YggdrasilOS / YindowsOS feature. All paths are verified on disk and relative to the repository root.

## 1. Bootloaders & Boot Configuration

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 (`.ignore/Windows1022H2_ISO`) | Recommended Start |
| --- | --- | --- | --- | --- |
| MBR / VBR / CD boot sectors | `.ignore/reactos2/boot/freeldr/bootsect` | `.ignore/Windows-NT-XP-SP1/base/boot/bootcode` | `.ignore/Windows1022H2_ISO/boot/etfsboot.com` | ReactOS `bootsect/` (clean ASM) |
| UEFI OS loader | `.ignore/reactos2/boot/freeldr/freeldr/arch/uefi` | `.ignore/Windows-NT-XP-SP1/base/boot/efi` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/EFI` | ReactOS `arch/uefi/` |
| NT OS loader core | `.ignore/reactos2/boot/freeldr/freeldr/ntldr/winldr.c` | `.ignore/Windows-NT-XP-SP1/base/boot/bldr` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Boot/winload.efi` | ReactOS `winldr.c` |
| Boot menu & F8 options | `.ignore/reactos2/boot/freeldr/freeldr/ntldr/advopts.c` | `.ignore/Windows-NT-XP-SP1/base/boot/bldr/advboot.c` | `.ignore/Windows1022H2_ISO/boot/bcd` | ReactOS `advopts.c` |
| Boot entry abstraction | `.ignore/reactos2/boot/bootdata/bootcd.ini` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/bootent` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/bcdedit.exe` | NT 5 `bootent/` |
| Boot video / fonts | `.ignore/reactos2/ntoskrnl/inbv` | `.ignore/Windows-NT-XP-SP1/base/boot/bootvid` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/Fonts` | ReactOS `inbv/` |
| Hardware detection at boot | `.ignore/reactos2/boot/freeldr/freeldr/arch/i386` | `.ignore/Windows-NT-XP-SP1/base/boot/detect` | *(Handled by UEFI/ACPI & `winload.efi`)* | ReactOS `arch/i386/` |

## 2. Storage, Partitioning & Filesystems

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 (`.ignore/Windows1022H2_ISO`) | Recommended Start |
| --- | --- | --- | --- | --- |
| MBR & GPT parsing | `.ignore/reactos2/boot/freeldr/freeldr/disk` | `.ignore/Windows-NT-XP-SP1/base/ntos/fstub` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/diskpart.exe` | ReactOS `freeldr/disk/` |
| Partition & mount managers | `.ignore/reactos2/drivers/storage/partmgr` | `.ignore/Windows-NT-XP-SP1/drivers/storage/partmgr` | *(Binary drivers inside `System32`)* | ReactOS `partmgr/` + `mountmgr/` |
| Disk / IDE / AHCI drivers | `.ignore/reactos2/drivers/storage` | `.ignore/Windows-NT-XP-SP1/drivers/storage` | *(Binary drivers inside `System32`)* | ReactOS `drivers/storage/` |
| FAT32 / NTFS / CDFS / Btrfs | `.ignore/reactos2/drivers/filesystems` | `.ignore/Windows-NT-XP-SP1/base/fs` | *(Binary drivers inside `System32`)* | ReactOS `fastfat/` & `fs_rec/` |
| Format / Chkdsk dispatcher | `.ignore/reactos2/dll/win32/fmifs` | `.ignore/Windows-NT-XP-SP1/base/fs/utils/fmifs` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/format.com` | ReactOS `fmifs/` + `ufat/` |
| Partition CLI (`diskpart`) | `.ignore/reactos2/base/system/diskpart` | `.ignore/Windows-NT-XP-SP1/base/efiutil/diskpart` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/diskpart.exe` | ReactOS `base/system/diskpart/` |
| RAM disk boot support | `.ignore/reactos2/boot/freeldr/freeldr/disk/ramdisk.c` | `.ignore/Windows-NT-XP-SP1/drivers/storage/ramdisk` | `.ignore/Windows1022H2_ISO/boot/boot.sdi` | ReactOS `ramdisk.c` |

## 3. Kernel, Executive, HAL & Registry

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 (`.ignore/Windows1022H2_ISO`) | Recommended Start |
| --- | --- | --- | --- | --- |
| HAL (PIC/APIC/ACPI/SMP) | `.ignore/reactos2/hal/halx86` | `.ignore/Windows-NT-XP-SP1/base/hals` | *(Binary HAL in `System32`)* | ReactOS `hal/halx86/` |
| Kernel core & scheduler | `.ignore/reactos2/ntoskrnl/ke` | `.ignore/Windows-NT-XP-SP1/base/ntos/ke` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/ntoskrnl.exe` | ReactOS `ntoskrnl/ke/` |
| Executive & Object Manager | `.ignore/reactos2/ntoskrnl/ex` | `.ignore/Windows-NT-XP-SP1/base/ntos/ex` | *(Inside `ntoskrnl.exe`)* | ReactOS `ex/` + `ob/` |
| Memory Manager | `.ignore/reactos2/ntoskrnl/mm` | `.ignore/Windows-NT-XP-SP1/base/ntos/mm` | *(Inside `ntoskrnl.exe`)* | ReactOS `ntoskrnl/mm/` |
| I/O & PnP Managers | `.ignore/reactos2/ntoskrnl/io/iomgr` | `.ignore/Windows-NT-XP-SP1/base/ntos/io` | *(Inside `ntoskrnl.exe`)* | ReactOS `io/iomgr/` + `io/pnpmgr/` |
| Process, Thread & Security | `.ignore/reactos2/ntoskrnl/ps` | `.ignore/Windows-NT-XP-SP1/base/ntos/ps` | *(Inside `ntoskrnl.exe`)* | ReactOS `ps/` + `se/` |
| Cache Manager | `.ignore/reactos2/ntoskrnl/cc` | `.ignore/Windows-NT-XP-SP1/base/ntos/cache` | *(Inside `ntoskrnl.exe`)* | ReactOS `cc/` (default) & `cache/` (`NEWCC`) |
| Registry / Config Manager | `.ignore/reactos2/ntoskrnl/config` | `.ignore/Windows-NT-XP-SP1/base/ntos/config` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/config` | ReactOS `config/` + Win10 hive layout |
| Base hive seed definitions | `.ignore/reactos2/boot/bootdata/hivesys.inf` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/hives` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/config/BCD-Template` | ReactOS `boot/bootdata/` |
| Kernel debugger | `.ignore/reactos2/ntoskrnl/kd64` | `.ignore/Windows-NT-XP-SP1/base/ntos/kd64` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/Boot/EFI/kdstub.dll` | ReactOS `kdbg/` + `kd64/` |

## 4. Subsystems, Session, Services, Win32 & Shell

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 (`.ignore/Windows1022H2_ISO`) | Recommended Start |
| --- | --- | --- | --- | --- |
| Native API / PE loader | `.ignore/reactos2/dll/ntdll` | `.ignore/Windows-NT-XP-SP1/base/ntdll` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/ntdll.dll` | ReactOS `dll/ntdll/` |
| Session Manager (`smss`) | `.ignore/reactos2/base/system/smss` | `.ignore/Windows-NT-XP-SP1/base/subsys/sm` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/smss.exe` | ReactOS `base/system/smss/` |
| CSRSS & Win32 server | `.ignore/reactos2/subsystems/csr` | `.ignore/Windows-NT-XP-SP1/base/subsys/csr` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/csrss.exe` | ReactOS `csr/` + `basesrv/` |
| Logon & Session 0 split | `.ignore/reactos2/base/system/winlogon` | `.ignore/Windows-NT-XP-SP1/ds/security/gina` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/wininit.exe` | ReactOS `winlogon/` (NT 5 `winlogon/` absent) |
| Service Control Manager | `.ignore/reactos2/base/system/services` | `.ignore/Windows-NT-XP-SP1/base/screg/sc` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/services.exe` | ReactOS `base/system/services/` |
| Windowing, GDI & compositor | `.ignore/reactos2/win32ss` | `.ignore/Windows-NT-XP-SP1/windows/core` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/dwm.exe` | ReactOS `win32ss/` |
| Desktop shell (`explorer`) | `.ignore/reactos2/base/shell/explorer` | `.ignore/Windows-NT-XP-SP1/shell/explorer` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/explorer.exe` | ReactOS `explorer/` + `rshell/` |
| Command interpreter (`cmd`) | `.ignore/reactos2/base/shell/cmd` | `.ignore/Windows-NT-XP-SP1/base/cmd` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64/Windows/System32/cmd.exe` | ReactOS `base/shell/cmd/` |

## 5. Installers, Setup, OOBE & Servicing

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 (`.ignore/Windows1022H2_ISO`) | Recommended Start |
| --- | --- | --- | --- | --- |
| Setup bootloader | `.ignore/reactos2/boot/freeldr/freeldr/ntldr/setupldr.c` | `.ignore/Windows-NT-XP-SP1/base/boot/setup` | `.ignore/Windows1022H2_ISO/x64/sources/boot.wim` | ReactOS `setupldr.c` |
| Shared setup engine | `.ignore/reactos2/base/setup/lib` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/kernel` | `.ignore/Windows1022H2_ISO/x64/sources/setupplatform.dll` | ReactOS `base/setup/lib/` |
| Text / GUI Stage-1 installer | `.ignore/reactos2/base/setup/usetup` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/user` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64/sources` | ReactOS `usetup/` + `reactos/` |
| Stage-2 setup & PnP config | `.ignore/reactos2/dll/win32/syssetup` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/syssetup` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/oobe/windeploy.exe` | ReactOS `syssetup/` |
| OOBE & first-run wizard | `.ignore/reactos2/base/setup/welcome` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/oobe` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/oobe` | NT 5 `oobe/` |
| Sysprep / generalization | *(Not applicable)* | `.ignore/Windows-NT-XP-SP1/base/ntsetup/opktools` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Sysprep` | Win10 `Sysprep/ActionFiles` |
| Component servicing store | *(INF-based)* | `.ignore/Windows-NT-XP-SP1/base/win32/fusion` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/WinSxS` | Win10 `WinSxS` + `servicing` |

## 6. Recovery, Diagnostics, Packaging & Foreign-OS Launchers

| Feature / Question | ReactOS (`.ignore/reactos2`) | Windows NT 5 (`.ignore/Windows-NT-XP-SP1`) | Windows 10 22H2 / Other (`.ignore/...`) | Recommended Start |
| --- | --- | --- | --- | --- |
| Recovery console / WinRE | `.ignore/reactos2/base/setup/usetup/cmdcons.c` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/cmdcons` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64/sources/recovery` | NT 5 `cmdcons/` + Win10 `Winre.wim` |
| Recovery state config | `.ignore/reactos2/base/system/bootok` | `.ignore/Windows-NT-XP-SP1/base/ntsetup/syssetup/asrbkup.c` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Recovery/ReAgent.xml` | Win10 `ReAgent.xml` |
| Boot repair CLI (`bootrec`) | *(Via `usetup` bootloader page)* | `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/cmdcons/mbr.c` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64/Windows/System32/bootrec.exe` | NT 5 `bootsect.c` + `mbr.c` |
| WIM / ESD format & reader | *(Not applicable)* | *(CAB only: `diamond.c`)* | `.ignore/Windows1022H2_ISO/Docs/WIM-ESD-Format-Specification.md` | `.ignore/ESD/WIM_extractor` |
| Foreign-OS distro launcher | *(Not applicable)* | `.ignore/Windows-NT-XP-SP1/base/subsys/posix` | `.ignore/WSL/DistroLauncher` | `.ignore/WSL/DistroLauncher` |
