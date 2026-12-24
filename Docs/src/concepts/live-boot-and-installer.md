# Live Boot Mode & OS Installation Tool

* **Status:** Implemented (Phase A OS Volume & Raw Disk Installer Live-Media Desktop Shortcut + PreOS CLI Complete; Phase B Standalone Disk Bootloader Planned)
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
   - **Option A — Install onto existing writable FAT volume** (recommending `C:\`; existing installs require explicitly toggling **Overwrite existing Yindows installation**).
   - **Option B — Prepare & format a raw/unmounted physical disk** (calls `KernelDiskManagementService.PrepareAndFormatDisk` after typing `FORMAT`: initializes `YVMETA01` metadata + FAT data partition, assigns `C:\` when available or next free letter, invalidates space cache).
3. **Step 3 — Initial System Configuration**:
   - Optional local admin username (default `admin`; leave blank for `SYSTEM`-only) and optional password, toggles for deploying embedded assets (`ILiveAssetProvider`), seeding default registry/account hives (`system.reg.a`/`.b` and `accounts.reg.a`/`.b`), `12-hour` / `24-hour` clock format, and inherited timezone.
4. **Step 4 — Summary, Logs & Completion**:
   - Executes `IOsInstallerService.Install(...)`, refreshes `IBootEnvironmentService`, displays deployed asset counts and scrollable logs, and offers **Reboot**, **Shutdown**, or **Close** to stay in the Live session.

---

## 3. Standalone Bootloader Roadmap

- **Phase A (OS Volume Installer)**: Install OS files, assets, registry, and `Yindows\install.meta` to user-chosen `C:` from the Live ISO. Booting the ISO sees `LiveWithExistingInstall` and mounts the installed `C:` with persistent configuration and user accounts.
- **Phase B (Standalone Disk Boot — ISO-Free VM Booting)**: Reserve an EFI System Partition (FAT32 `/EFI/BOOT/BOOTX64.EFI` + `limine.conf` with `cmdline: yggdrasil.boot=installed` + `yggdrasilKernel.elf`) during **Option B** disk preparation so VMs (QEMU OVMF & VirtualBox EFI) boot directly from `Fat.C.img` / `Fat.C.vhd` with no ISO attached.
