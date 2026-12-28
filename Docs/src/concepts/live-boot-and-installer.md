# Live Boot Mode & OS Installation Tool

* **Status:** Implemented (Phase A OS Volume & Raw Disk Installer + Phase B1 Standalone 4-Partition GPT/Limine Bootloader Complete; External OS Chainloading Planned)
* **Layer:** Contracts (`Contracts.OS`, `Contracts.Kernel`, `Contracts.UI`), Disk Storage (`Kernel.Storage.KernelDiskManagementService`), Service (`OS.Installer.OsInstallerService`), Clients (`Apps.Installer` Desktop Shortcut & `PreOsShell os install`)

## 1. Live Boot vs. Installed Operating Modes

`yggdrasilOS` distinguishes between booting from removable/optical Live ISO media and running against a persistent OS disk volume:

1. **Kernel Boot Marker (`Bootloader/limine.conf`)**:
   - The Live ISO passes `cmdline: yggdrasil.boot=live` via Limine (`BootCommandLine.ReadKernelCommandLine()`).
2. **Embedded Live Backup Assets (`ILiveAssetProvider` / `EmbeddedLiveAssetProvider`)**:
   - `tools/AssetSeeder` stages host Windows 10 assets into `Build/assets.seed.img` and mirrors them into `Build/LiveAssets/` (`Windows\Fonts\segoeui.ttf`, wallpapers, cursor, Start logo), which `yggdrasilKernel.csproj` embeds as `Yggdrasil.LiveAssets.*` resources inside the ISO kernel ELF.
   - When a writable OS disk is absent, blank, or mounted under another drive letter, `AssetService` and `AssetSeederService` fall back seamlessly to `live://...` resources so `segoeui.ttf`, cursors, wallpapers, and Start icons remain sharp even in single-ISO live sessions.
3. **Boot Environment Classification (`IBootEnvironmentService` / `BootEnvironmentService`)**:
   - `OsBootMode.LiveVolatile`: Booted from Live ISO with no disk installation found. Changes remain volatile until installed.
   - `OsBootMode.LiveWithExistingInstall`: Booted from Live ISO alongside a detected disk install (`Yindows\install.meta`, `system.reg.a`, or `system.reg.b`).
   - `OsBootMode.Installed`: Booted with `yggdrasil.boot=installed` (or standalone bootloader) and an active OS disk install.
   - Exposed in the Start menu (`LIVE` badge), **System Monitor → Overview**, PreOS `os bootinfo`, and PowerShell `Get-BootInfo`.

---

## 2. Installation Tool (`IOsInstallerService`)

### Design Principles

- **Shared Contract (`src/Contracts/OS/InstallerContracts.cs`) & Kernel Disk Management (`src/Contracts/Kernel/KernelContracts.cs`)**: Target discovery (`DiscoverTargets()`), validation, partitioning/formatting (`IDiskManagementService` -> `KernelDiskManagementService`), directory provisioning, asset deployment, registry/account hive seeding, and `install.meta` marker writing live in Layer 1 & Layer 2 (`OsInstallerService`), completely decoupled from GUI/CLI frontends.
- **Desktop-Only Live Media Shortcut (`src/Apps/Installer/`, `"Install Yggdrasil OS"`)**:
  - `InstallerAppDescriptor` sets `ShowInStartMenu => false` and `ShowOnDesktop => _bootEnvironment.GetInfo().IsLiveBootMedia`.
  - Consequently, `"Install Yggdrasil OS"` appears **only as an interactive desktop icon** in Live Boot mode (`LiveVolatile` / `LiveWithExistingInstall`), is **omitted from the Start Menu**, and **never launches automatically** on boot — keeping the Live environment usable standalone.
  - Supports single-click selection, `Enter` (when no window is focused), or double-click launch via `DesktopView`.
- **PreOS CLI (`os install`)**: Headless/recovery equivalent (`os install list`, `os install <drive:> [overwrite]`, `os install disk <index> FORMAT`) sharing `IOsInstallerService`.
- **Safe Destructive Actions & System File Protection**: Formatting a blank or unmounted physical disk (`InstallTargetKind.UnformattedPhysicalDisk`) requires explicit uppercase `"FORMAT"` confirmation, and `Yindows\install.meta` is protected by `ProtectedSystemPaths` against accidental deletion or modification.

### 4-Step Wizard Stages (`InstallerClient`)

```mermaid
flowchart LR
    S1["1. Welcome & Live Status"] --> S2["2. Target Disk / Volume"]
    S2 --> S3["3. Configure Accounts & Assets"]
    S3 --> S4["4. Summary & Log"]
```

1. **Step 1 — Welcome & Environment Check**:
   - Displays active `BootEnvironmentInfo` mode (`LiveVolatile` / `LiveWithExistingInstall`), detected on-disk installs, and embedded `ILiveAssetProvider` asset count.
2. **Step 2 — Target Disk or Existing Volume Choice**:
   - **Option A — Clean Format & Bootable GPT Layout (Recommended, `"FORMAT"` confirmation)**: Wipes/recreates a Windows 10-style 4-partition GPT disk layout (`DiskFormatter.TryCreateWindows10BootableLayout`):
     1. **EFI System Partition (`ESP`)**: FAT32 `SYSTEM` (`100 MiB` on >=1 GiB disks / `64 MiB` on 256 MiB–1 GiB), holding `/EFI/BOOT/BOOTX64.EFI`, `/boot/limine/limine-bios.sys`, `/boot/yggdrasilKernel.elf`, and `limine.conf` (`cmdline: yggdrasil.boot=installed yggdrasil.root=<VolumeKey>`).
     2. **BIOS Boot Partition**: `1 MiB` (`21686148-...`) receiving Limine stage 2 (`Bootloader/limine-bios-hdd.bin` embedded resource) alongside LBA 0 MBR patching via `LimineBiosBootPatcher`.
     3. **Yggdrasil Metadata Partition**: `100 MiB` (or `16 MiB` compact) `YVMETA01` A/B ring storage.
     4. **Data Partition (`C:\`)**: FAT32 `YGGDRASIL` preset with `SELF|C|<VolumeKey>` so standalone boots always claim `C:\`.
   - **Option B — In-Place File Refresh (Optional)**: Keeps the existing partition table and updates OS files/config when **Overwrite existing Yindows files** is toggled.
3. **Step 3 — Initial System Configuration**:
   - Optional local admin username (default `admin`; leave blank for `SYSTEM`-only) and optional password, toggles for deploying embedded assets (`ILiveAssetProvider`), seeding default registry/account hives (`system.reg.a`/`.b` and `accounts.reg.a`/`.b`), `12-hour` / `24-hour` clock format, and inherited timezone.
4. **Step 4 — Summary, Logs & Completion**:
   - Executes `IOsInstallerService.Install(...)`, refreshes `IBootEnvironmentService`, displays deployed asset counts and scrollable logs, and offers **Reboot**, **Shutdown**, or **Close** to stay in the Live session.

---

## 3. Multi-Target Boot Selection & Standalone Bootloader Roadmap

- **Phase A (OS Volume Installer & Multi-Target Boot Manager — Implemented)**:
  - Install OS files, assets, registry, and `Yindows\install.meta` to user-chosen `C:` from the Live ISO.
  - `IBootEnvironmentService.DiscoverBootEntries()` enumerates installed Yggdrasil volumes (`installed:<letter>`), Live CD media (`live`), `PreOs Recovery Shell` (`preos`), and preview-only external Windows/Linux OS partitions (`foreign-win:*` / `foreign-linux:*`).
  - **Default Priority**: Automatically defaults to the **Installed Yggdrasil OS** over the **Live CD** unless overridden via `HKLM\Boot\DefaultEntryId` (`os boot default <id|auto>` or GUI **Set Default**).
  - Accessible both at startup (`BootMenuController`), via PreOS `os boot [cli | gui | list | default <idx|id|auto> | <idx|id>]`, and via the full-screen graphical `BootMenuView`.
- **Phase B1 (Standalone Disk Boot — Implemented)**: `DiskFormatter.TryCreateWindows10BootableLayout` creates a 4-partition GPT disk (`ESP`, `BIOS Boot`, `Yggdrasil Metadata`, `Data C:\`) and installs Limine BIOS (`Bootloader/limine-bios-hdd.bin` + LBA 0 MBR patching via `LimineBiosBootPatcher`) and UEFI (`/EFI/BOOT/BOOTX64.EFI`, `limine.conf`, `yggdrasilKernel.elf`) so VMs boot directly from the installed disk with no ISO attached.
- **Phase B2 (External OS Chainloading — Planned)**: Extend the multi-target Boot Manager to chainload detected external Windows/Linux OS partitions rather than listing them as preview-only entries.
