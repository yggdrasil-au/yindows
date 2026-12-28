# Recovery Environments and Diagnostics

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

When an operating system fails to boot, the recovery environment must run independently of the damaged installation while providing safe, direct access to disks, partition tables, bootloaders, filesystems, and registry hives. This chapter compares how **Windows XP SP1**, **ReactOS**, and **Windows 10 22H2** implement pre-OS recovery and offline repair tools.

## 1. Windows NT 5 Recovery Console (`spcmdcon.sys`) & ASR

In XP SP1, the Recovery Console is a **kernel-mode driver** (`TARGETNAME=spcmdcon`) loaded by text-mode setup rather than a full Win32 shell. It authenticates against an existing installation's registry hives (`logon.c`) and exposes a restricted command dispatch table (`dispatch.c`).

| File (under `.ignore/Windows-NT-XP-SP1/base/ntsetup/textmode/cmdcons/`) | Conceptual Role |
| --- | --- |
| `main.c` | `DriverEntry` bootstrap and top-level console loop. |
| `dispatch.c` | Command table and dispatcher (file ops, disk/boot/FS, services, session). |
| `cmdcons.h` | Shared types, command flags, and helper declarations. |
| `logon.c` | Scans NT installs, opens `SYSTEM`/`SOFTWARE` hives, validates Administrator credentials. |
| `bootsect.c` | Implements `FIXBOOT` (writes volume boot sector). |
| `mbr.c` | Implements `FIXMBR` (repairs Master Boot Record). |
| `map.c` | Implements `MAP` (lists ARC/drive-letter mappings and partition sizes). |
| `services.c` | Implements `LISTSVC`, `ENABLE`, `DISABLE` (toggles service/driver `Start` values offline). |
| `expand.c` | Implements `EXPAND` (extracts compressed cabinet files). |
| `extprog.c` | External/helper command dispatch including `BOOTCFG` (`boot.ini` inspection/repair, x86). |
| `cmds1.c` | Core built-in commands (`ATTRIB`, `CHKDSK`, `FORMAT`, `DISKPART`, `SET`, etc.). |
| `copy.c`, `dir.c`, `curdir.c` | Restricted filesystem browsing and file copy operations. |
| `batch.c`, `console.c`, `help.c`, `resource.c`, `util.c` | Script execution, text console I/O, help messages, and utilities. |
| `repair.c` | Repair helper (note: the `REPAIR` dispatch entry is compiled out via `#if 0` in `dispatch.c`). |

**Related NT 5 offline/diagnostic tools:**

- **Command classes in `cmdcons`:** File/dir ops (`ATTRIB`, `CD`, `COPY`, `DEL`, `DIR`, `EXPAND`, `MD`, `MORE`/`TYPE`, `RD`, `REN`, `SYSTEMROOT`); disk/boot/FS (`BOOTCFG`, `CHKDSK`, `DISKPART`, `FIXBOOT`, `FIXMBR`, `FORMAT`, `MAP`); services/auth (`DISABLE`, `ENABLE`, `LISTSVC`, `LOGON`); shell (`BATCH`, `CLS`, `EXIT`, `HELP`, `NET`, `SET`).
- **Hidden/conditional commands:** `ERASE`, `MKDISKRAW`, `SET`, `VERIFIER`, `?`, `/?` are marked hidden in `dispatch.c`.
- **Automated System Recovery (ASR) & FS repair:**
  - `.ignore/Windows-NT-XP-SP1/base/ntsetup/syssetup/asrbkup.c` and `asrrest.c` (with `asrpriv.h`, `asrclus.c`, `setupasr.c`) handle ASR backup/restore metadata.
  - `.ignore/Windows-NT-XP-SP1/base/fs/utils` contains `autochk/`, `autofmt/`, `autoconv/`, `chkdsk/`, `chkntfs/`, `format/`, `convert/`, `recover/`, `asr_fmt/`, `asrtools/`, `fmifs/`, `ufat/`, `untfs/`, `ifsutil/`, `mountvol/`, `reg/`, `regedit/`, `diskedit/`, `fdisk/`.

## 2. ReactOS Pre-Boot Options & Recovery Console

ReactOS splits recovery across three lightweight layers:

| Path | Responsibility |
| --- | --- |
| `.ignore/reactos2/boot/freeldr/freeldr/ntldr/advopts.c` | F8 Advanced Boot Options menu (Safe Mode, debugging, boot logging, etc.) before `ntoskrnl` starts. |
| `.ignore/reactos2/base/setup/usetup/cmdcons.c` | Native text-mode Recovery Console embedded in `usetup`. Its `Commands[]` table implements 5 commands: `cls`, `dumpsector`, `exit`, `help`, `partinfo`. |
| `.ignore/reactos2/base/system/autochk` | Native boot-time filesystem checker executed by `smss` via `BootExecute`. |
| `.ignore/reactos2/base/system/chkdsk` | Interactive filesystem check CLI. |
| `.ignore/reactos2/base/system/format` | Interactive volume format CLI. |
| `.ignore/reactos2/base/system/diskpart` | Full partition management CLI (`active.c`, `assign.c`, `clean.c`, `convert.c`, `create.c`, `delete.c`, `detail.c`). |
| `.ignore/reactos2/base/system/bootok` | Marks a successful boot for Last Known Good tracking. |
| `.ignore/reactos2/drivers/setup/blue` | Text-mode console/screen driver used by `usetup` and `cmdcons`. |

## 3. Windows 10 WinPE & WinRE Architecture

Modern Windows replaces the single-driver Recovery Console with **Windows Recovery Environment (WinRE)** — a stripped-down WinPE RAM-disk OS (`Winre.wim`) staged alongside the OS or in a dedicated recovery partition.

```text
  [Failed boots / Shift+Restart / Boot from ISO]
          |
          v  (BCD entry configured via ReAgent.xml + reagentc.exe)
  [RAM-disk OS: Winre.wim  OR  boot.wim[1] (WinPE) / boot.wim[2] (Setup)]
    - Windows/System32/winpeshl.exe -> launches shell or startnet.cmd
    - startnet.cmd runs wpeinit.exe (PnP + networking init)
          |
          +---> [sources/recovery/RecEnv.exe]  (Graphical WinRE menu)
          |        |-- Startup Repair -> sources/recovery/StartRep.exe
          |        |-- Command Prompt -> cmd.exe + offline repair CLI
          |        +-- Uninstall Updates / System Restore / Reset
          |
          +---> [Offline Repair CLI Toolkit (Windows/System32/)]
                   bootrec.exe, bcdboot.exe, bcdedit.exe, bootsect.exe,
                   diskpart.exe, dism.exe, sfc.exe, chkdsk.exe, format.com,
                   reg.exe, robocopy.exe, drvload.exe, pnputil.exe
```

### Verified On-Disk `Winre.wim` & `ReAgent.xml` Facts

Inspected read-only from `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Recovery/`:

- **`Winre.wim`:** Classic WIM v1.13 (`0x00010D00`), LZX compressed (`0x00040082`), `466,404,365` B (`0.43 GiB`), `Boot Index = 1`, `10.0.19041.3562`, *Microsoft Windows Recovery Environment (x64)* (`3,667` dirs, `16,563` files, `2,244,440,228` B uncompressed).
- **`ReAgent.xml` (`837` B, `<WindowsRE version="2.0">`):** Records the recovery configuration state (all locations empty and `InstallState = 0` in the un-deployed install image before Setup stages WinRE onto a partition):
  - `<WinreBCD id="">` — BCD GUID pointing to the WinRE boot entry.
  - `<WinreLocation path="" id="0" offset="0">` — Partition/offset holding `Winre.wim`.
  - `<ImageLocation>` / `<PBRImageLocation>` / `<PBRCustomImageLocation>` — Push-Button Reset (PBR) image locations.
  - `<InstallState state="0">` / `<WinREStaged state="0">` / `<OsInstallAvailable state="0">` / `<CustomImageAvailable state="0">` — Deployment state flags.
  - `<ScheduledOperation state="4">` / `<OperationParam>` / `<OperationPermanent>` — Pending recovery operation for next boot.
  - `<OsBuildVersion path="">` / `<OemTool state="0">` — Recorded OS build string and OEM custom recovery-tool toggle.

### Where Key Recovery Binaries Live in Windows 10

Note the split between **WinPE/Setup (`boot.wim`)** and the **installed OS (`install.esd[6]`)**:

| Binary / Path | In `boot.wim[1]` & `[2]`? | In `install.esd[6]`? | Role |
| --- | :---: | :---: | --- |
| `sources/recovery/RecEnv.exe` | Yes | *(Inside `Winre.wim`)* | Graphical Windows Recovery Environment UI shell. |
| `sources/recovery/StartRep.exe` | Yes | *(Inside `Winre.wim`)* | Automated Startup Repair engine. |
| `Windows/System32/winpeshl.exe` | Yes | No | WinPE shell launcher (runs `winpeshl.ini` if present, else `startnet.cmd` + `cmd.exe`). |
| `Windows/System32/startnet.cmd` | Yes (`wpeinit`) | No | Default WinPE startup script. |
| `Windows/System32/wpeinit.exe` | Yes | No | Initializes WinPE networking, PnP, and unattend settings. |
| `Windows/System32/wpeutil.exe` | Yes | No | WinPE runtime utility (reboot, shutdown, firewall, profiling). |
| `Windows/System32/bootrec.exe` | **Yes** | **No** | WinRE/WinPE boot repair (`/FixMbr`, `/FixBoot`, `/ScanOs`, `/RebuildBcd`). |
| `Windows/System32/reagentc.exe` | **No** | **Yes** | Configures `ReAgent.xml`, stages/enables/disables `Winre.wim` from the live OS. |
| `Windows/System32/bcdboot.exe` | Yes | Yes | Copies boot files and builds/updates BCD store on ESP/system partition. |
| `Windows/System32/bcdedit.exe` | Yes | Yes | Edits Boot Configuration Data (BCD) store entries. |
| `Windows/System32/bootsect.exe` | Yes | Yes | Updates VBR/MBR boot code (`nt52`/`nt60`). |
| `Windows/System32/diskpart.exe` | Yes | Yes | Scriptable MBR/GPT partitioning and volume assignment. |
| `Windows/System32/dism.exe` | Yes | Yes | Image apply/capture, offline driver/package servicing, health repair. |
| `Windows/System32/sfc.exe` | Yes | Yes | System File Checker (verifies/repairs protected OS files). |
| `Windows/System32/chkdsk.exe` | Yes | Yes | Filesystem integrity checker (with `autochk.exe`). |
| `Windows/System32/format.com` | Yes | Yes | Volume formatter. |
| `Windows/System32/reg.exe` | Yes | Yes | CLI registry query/edit (including offline hive load/unload). |
| `Windows/System32/robocopy.exe` | Yes | Yes | Resilient file backup/copy utility for recovery data rescue. |
| `Windows/Boot/EFI/memtest.efi` | *(On ISO `efi/microsoft/boot/`)* | Yes | Pre-OS memory diagnostic (also `Windows/Boot/PCAT/memtest.exe`). |

*(Note: `Windows\System32\winpeshl.ini` and `Windows\System32\regedit.exe` are absent from both extracted `boot.wim[1]` and `boot.wim[2]` images; `regedit.exe` is instead located at `Windows\regedit.exe` in both images.)*

## Relevant to YggdrasilOS (`PreOs`)

YggdrasilOS's `PreOs` recovery shell ([Pre-OS Boot Menu and Shell](../current/preos.md)) already parallels these classic tools conceptually:

- **Boot selection & default override:** `os boot` / `BootMenuController` corresponds to `bootcfg` (XP) and `bcdedit` (Win10).
- **Disk & sector inspection:** ReactOS `cmdcons.c` (`partinfo`, `dumpsector`) and XP `MAP`/`DISKPART` mirror YggdrasilOS's `diskmanager` inventory commands.
- **Offline repair roadmap:** Future YggdrasilOS recovery features can model `ReAgent.xml`'s declarative recovery-state file (e.g., pending safe-boot or repair operation) and `bootrec`'s scan-and-rebuild flow against `Yindows\install.meta` and `limine.conf`.
