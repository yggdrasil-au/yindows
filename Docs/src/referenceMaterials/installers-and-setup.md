# OS Installers and Setup Pipelines

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

The three corpora in `.ignore/` illustrate the full evolution of NT-family OS installation: **file-copy two-stage setup** (Windows NT 5 / XP SP1 and ReactOS) and **image-based WinPE deployment** (Windows 10 22H2). Studying all three helps inform YggdrasilOS's installer in [Live Boot & OS Installer Plan](../concepts/live-boot-and-installer.md).

## 1. ReactOS Two-Stage Setup & LiveCD

ReactOS supports both a **BootCD** (installer) and a **LiveCD** (bootable desktop), controlled by FreeLDR INI entries and `HKLM\SYSTEM\Setup` registry flags.

```text
  [BootCD: boot/bootdata/bootcd.ini]
          |
          v  (BootType=ReactOSSetup)
  [FreeLDR setupldr.c]
    - Reads boot/bootdata/txtsetup.sif
    - Loads NLS tables + boot drivers flagged in [SourceDisksFiles]
          |
          v
  [Stage 1: base/setup/usetup (text-mode) OR base/setup/reactos (GUI)]
    - usetup front-end helpers: partlist.c, fmtchk.c, fslist.c
    - Both reuse shared library base/setup/lib/:
        * Partitioning & MBR/GPT layout (utils/partlist.c / fsutil.c)
        * File copy from txtsetup.sif & reactos.dff.in packages (install.c)
        * Initial hive creation from hive*.inf (registry.c)
        * Bootloader installation (bootcode.c / bootsup.c)
          |
          v  (Reboot into installed disk)
  [winlogon.exe checks HKLM\SYSTEM\Setup\SetupType != 0]
          |
          v  (Runs HKLM\SYSTEM\Setup\CmdLine)
  [Stage 2: base/setup/setup/setup.c -> dll/win32/syssetup!InstallWindowsNt]
    - Device/PnP class installation, security defaults, networking,
      user/timezone/display wizard, finalizes SetupType = 0
          |
          v
  [Normal desktop boot]
```

**LiveCD path:** `boot/bootdata/livecd.inf` empties `BootExecute` (skipping AutoChk in MiniNT), sets `Cdrom` `Start=0`, and sets `SYSTEM\Setup\CmdLine` to `"setup -mini"`, letting users run ReactOS directly or trigger the installer from the live session.

### ReactOS Installer File Index (`.ignore/reactos2/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/setupldr.c` | Loads `txtsetup.sif`, NLS data, and boot-critical setup drivers. |
| `.ignore/reactos2/boot/bootdata/bootcd.ini` | Deployed as `freeldr.ini` on BootCD (`Setup`, `LiveImg`, `LiveImg_RamDisk`, debug modes). |
| `.ignore/reactos2/boot/bootdata/bootcd_regtest.ini` | Unattended regression-test BootCD config (`TimeOut=0`, `MinimalUI=Yes`). |
| `.ignore/reactos2/boot/bootdata/txtsetup.sif` | Master manifest of source disks, directories, files, hardware IDs, NLS tables, and hive INFs. |
| `.ignore/reactos2/boot/bootdata/livecd.inf` | LiveCD registry delta (`BootExecute` cleared, `CmdLine = "setup -mini"`). |
| `.ignore/reactos2/boot/bootdata/packages` | Cabinet/package definitions (`reactos.dff.in`). |
| `.ignore/reactos2/boot/bootdata/bootcd` | Unattended BootCD answer file (`unattend.inf`). |
| `.ignore/reactos2/boot/bootdata/livecd` | Unattended LiveCD answer file (`unattend.inf`). |
| `.ignore/reactos2/base/setup/lib` | **Shared setup engine**: `bootcode.c`, `bootsup.c`, `fsutil.c`, `install.c`, `mui.c`, `registry.c`, `settings.c`, `setuplib.c`. |
| `.ignore/reactos2/base/setup/usetup` | Text-mode Stage-1 installer (`usetup.c`, `partlist.c`, `fmtchk.c`, `fslist.c`, `devinst.c`, `console.c`, `progress.c`, `cmdcons.c`). |
| `.ignore/reactos2/base/setup/reactos` | GUI Stage-1 installer (`reactos.c`, `drivepage.c`, `treelist.c`). |
| `.ignore/reactos2/base/setup/setup` | Stage-2 stub (`setup.c`) dispatching `syssetup.dll!InstallWindowsNt`. |
| `.ignore/reactos2/base/setup/welcome` | Welcome launcher (`welcome.c`; renamed to `setup.exe` at BootCD root). |
| `.ignore/reactos2/dll/win32/syssetup` | Stage-2 GUI setup implementation (`install.c`, `wizard.c`, `classinst.c`, `security.c`, `netinstall.c`, `addons.c`, `logfile.c`). |
| `.ignore/reactos2/base/system/winlogon/setup.c` | Reads `HKLM\SYSTEM\Setup\SetupType` and launches `CmdLine` before normal logon. |
| `.ignore/reactos2/drivers/setup/blue` | Text-mode setup display driver (`blue.c`, `font.c`). |

## 2. Windows NT 5 / XP SP1 Setup Pipeline

XP SP1 separates pre-boot preparation (`winnt32`), native text-mode setup (`setupdd.sys` + `usetup.exe`), GUI-mode setup (`syssetup.dll`), and first-boot personalization (`oobe`).

```text
  [Optional: base/ntsetup/winnt32] (upgrade / pre-stage from running Windows)
          |
          v
  [base/boot/setup (setupldr)] ---> loads setupdd.sys + boot drivers + textmode usetup
          |
          v
  [Text-Mode Setup: base/ntsetup/textmode/kernel (setupdd.sys) + user/usetup.c]
    - Disk enumeration, MBR partitioning, FAT/NTFS formatting
    - File extraction (CAB / diamond.c) & copy queue
    - Initial registry hive population & upgrade config merge
    - Writes boot entry via base/ntsetup/bootent (boot.ini / EFI)
          |
          v  (Reboot into target disk)
  [GUI-Mode Setup: base/ntsetup/syssetup]
    - PnP hardware detection & class installers
    - Optional components (ocm.c), security/ACLs, services, product ID
    - Network setup, locale, unattend processing, ASR hooks
          |
          v
  [OOBE: base/ntsetup/oobe] ---> user creation & first logon desktop
```

### Windows NT 5 Installer File Index (`.ignore/Windows-NT-XP-SP1/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows-NT-XP-SP1/base/boot/setup` | `setupldr` boot-phase setup loader (`setup.c`, `arcdtect.c`, `config.c`, `decomp.c`, `oemdisk.c`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/winnt32` | Win32 setup host for upgrades and pre-staging (`exe/winnt32.c`, `dll/`, `apmupgrd/`, `fsfilter/`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/kernel` | `setupdd` export driver (58 `.c`, 53 `.h`): orchestration (`spsetup.c`, `spsif.c`), disks/FS (`spdisk.c`, `sppartit.c`, `spfatfmt.c`, `spfsrec.c`, `spcopy.c`, `spboot.c`), CAB (`diamond.c`, `spcab.c`), registry/upgrade (`spconfig.c`, `spreg.c`, `spntupg.c`, `spntfix.c`), DR (`spdr.c`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/user` | Native text-mode `usetup` host (`usetup.c`, `msg.mc`, `usetup.rc`, BMP/HTML assets). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/syssetup` | `syssetup.dll` GUI-mode setup (54 `.c` + 1 `.cpp`): `syssetup.c`, `wizard.c`, `syspnp.c`, `clasinst.c`, `ocm.c`, `unattend.c`, `registry.c`, `security.c`, `services.c`, `asrbkup.c`, `asrrest.c`, `oobe.c`. |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/oobe` | Out-of-Box Experience (`msoobe/`, `msobmain/`, `msobshel/`, `msobweb/`, `msobcomm/`, `oobebaln/`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/bootent` | Boot entry abstraction for `boot.ini` (`bootini/`) and EFI (`efi/`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/hives` | Per-SKU registry hive build inputs (`personal/`, `retail/`, `server/`, `enterprise/`, `mkhives.cmd`, `setupreg.ini`). |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/inf` | Setup INF templates and arch build makefiles. |
| `.ignore/Windows-NT-XP-SP1/base/ntsetup/opktools` | OEM Preinstallation Kit (`sysprep/`, `setupmgr/`, `factory/`, `winpeoc/`, `buildhive/`, `dskimage/`, `efinvram/`). |

## 3. Windows 10 22H2 Image-Based Setup (WinPE + DISM + ESD)

Instead of copying tens of thousands of loose files from an INF manifest, modern Windows boots a lightweight RAM-disk OS (**Windows PE** inside `boot.wim` Image 2), partitions the disk, extracts a complete pre-built filesystem image (`install.esd`), writes bootloader entries with `bcdboot`, and completes machine-specific configuration on first boot.

```text
  [UEFI/BIOS ISO Media]
    x64/efi/boot/bootx64.efi  (or x64/bootmgr)
          |
          v  (reads BCD + boot.sdi, loads boot.wim Image 2 into RAM disk)
  [Windows Setup PE: Extracted/x64/sources/boot.wim/2_Windows_Setup_x64]
    - winpeshl.exe -> sources/setup.exe (or startnet.cmd -> wpeinit)
    - UI/Orchestration: winsetup.dll, SetupCore.dll, SetupHost.exe, SetupPlatform.dll
    - Servicing/Imaging: dismapi.dll, dismcore.dll, wimprovider.dll, vhdprovider.dll
          |
          |  1. Partition disk (GPT: WinRE / ESP / MSR / OS)
          |  2. Apply chosen edition index (1..7) from x64/sources/install.esd
          |  3. Stage WinRE (Windows/System32/Recovery/Winre.wim)
          |  4. Install boot files & BCD via bcdboot.exe
          v  (Reboot onto installed disk)
  [Specialize & Deploy Pass: Windows/System32/oobe/windeploy.exe]
    - Hardware/PnP specialization, Sysprep ActionFiles (Specialize.xml)
    - Creates machine SID, applies unattend.xml if present
          |
          v
  [OOBE Pass: Windows/System32/oobe/msoobe.exe + FirstLogonAnim.exe]
    - Region, keyboard, network, account creation, privacy choices
    - Transitions to explorer.exe desktop
```

### Windows 10 Setup File Index (`.ignore/Windows1022H2_ISO/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows1022H2_ISO/x64/sources/boot.wim` | Dual-image WinPE boot image: `[1]` *Windows PE (x64)*, `[2]` *Windows Setup (x64)* (`bootIdx=2`). |
| `.ignore/Windows1022H2_ISO/x64/sources/install.esd` | Solid LZMS archive containing 7 Windows 10 editions (`10.0.19041.3803`; `install.wim` is absent). |
| `.ignore/Windows1022H2_ISO/x64/sources/setup.exe` | Media setup entry binary. |
| `.ignore/Windows1022H2_ISO/x64/sources/setupplatform.cfg` | Declares footprint dependency graph (`Basic`, `Servicing`, `ICB`, `Migration`) and extracted DLL list. |
| `.ignore/Windows1022H2_ISO/x64/sources/setupplatform.dll` | Core modern setup engine (with `setupplatform.exe`). |
| `.ignore/Windows1022H2_ISO/x64/sources/winsetup.dll` | Windows Setup logic, disk prep, and UI workflow. |
| `.ignore/Windows1022H2_ISO/x64/sources/dismapi.dll` | DISM servicing/imaging API (with `dismcore.dll`). |
| `.ignore/Windows1022H2_ISO/x64/sources/wimprovider.dll` | WIM/ESD image apply/capture provider (with `vhdprovider.dll`, `imagingprovider.dll`). |
| `.ignore/Windows1022H2_ISO/x64/sources/unattend.dll` | Answer-file (`unattend.xml`) parser and evaluator. |
| `.ignore/Windows1022H2_ISO/x64/sources/cmisetup.dll` | Component-based offline registry/component setup helper. |
| `.ignore/Windows1022H2_ISO/x64/sources/appraiser.dll` | Upgrade compatibility appraiser (with `compatctrl.dll`). |
| `.ignore/Windows1022H2_ISO/x64/sources/product.ini` | Default generic edition product keys (`ei.cfg` and `pid.txt` are not present on this ISO). |
| `.ignore/Windows1022H2_ISO/x64/sources/cversion.ini` | Minimum host build check for upgrades (`MinClient=9458.0`, `MinServer=9458.0`). |
| `.ignore/Windows1022H2_ISO/x64/sources/idwbinfo.txt` | Build identity (`amd64`, `fre`, `vb_release`, `OfficialBuild=TRUE`). |
| `.ignore/Windows1022H2_ISO/x64/sources/lang.ini` | Available UI and fallback language list (`en-us`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64/sources` | Full in-PE Setup runtime (`setup.exe`, `SetupCore.dll`, `SetupHost.exe`, `SetupMgr.dll`, `SetupPrep.exe`, `winsetup.dll`, `MediaSetupUIMgr.dll`, `dism.exe`, `rollback.exe`, `win32ui.dll`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/oobe` | First-boot deployment & OOBE (`windeploy.exe`, `msoobe.exe`, `oobeldr.exe`, `FirstLogonAnim.exe`, `audit.exe`, `UserOOBEBroker.exe`). |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Sysprep` | Image generalization/specialization (`sysprep.exe`, `ActionFiles/Cleanup.xml`, `Generalize.xml`, `Respecialize.xml`, `Specialize.xml`). |

## Side-by-Side Design Comparison

| Aspect | ReactOS | Windows NT 5 (XP SP1) | Windows 10 22H2 | YggdrasilOS Today |
| --- | --- | --- | --- | --- |
| Payload format | Loose files + CABs (`txtsetup.sif`) | Loose/CAB files (`dosnet`/`txtsetup`) | Single-instance `install.esd` | Embedded `Yggdrasil.LiveAssets.*` + seed img |
| Shared installer core | `base/setup/lib` (shared by text & GUI) | `setupdd.sys` + `syssetup.dll` | `SetupPlatform` + DISM providers | `IOsInstallerService` (shared by GUI & PreOS CLI) |
| Live-boot vs install | Separate BootCD / LiveCD INIs (`livecd.inf`) | Install-only (WinPE came via OPK) | `boot.wim` RAM disk | Single ISO (`yggdrasil.boot=live`), desktop-only installer icon |
| Disk layout | MBR (GPT evolving in FreeLDR) | MBR (IA-64 GPT via `efiutil`) | 4-part GPT (WinRE, ESP, MSR, OS) | 4-part GPT (ESP, BIOS Boot, `YVMETA01`, Data `C:\`) |
| Post-install first boot | `winlogon` `SetupType != 0` -> `syssetup` | `syssetup` -> `oobe` | `windeploy` -> `msoobe` | Seeded registry/account hives + `Yindows\install.meta` |

## Relevant to YggdrasilOS

- **Shared core + dual frontends:** Mirror ReactOS's `base/setup/lib` split by keeping partitioning, formatting, and provisioning in `IOsInstallerService` while letting both the GUI wizard and `PreOs` CLI (`os install`) remain thin callers.
- **Image-based deployment option:** Windows 10's WinPE + `install.esd` + `bcdboot` pattern outlines a clean path if YggdrasilOS later moves beyond loose embedded assets to a single verified OS archive.
- **Current contract:** See [Live Boot & OS Installer Plan](../concepts/live-boot-and-installer.md) for YggdrasilOS's 4-step wizard, standalone GPT/Limine layout, and `PreOs` CLI (`os install`).
