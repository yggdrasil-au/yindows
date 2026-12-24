# Kernel, VFS, and Storage

* **Status:** Current / Phase 2 Wave 2
* **Scope:** Layer 1 HAL, diagnostics, framebuffer mode arbitration, FAT VFS, and disk formatting
* **Primary Source Paths:** `src/Kernel/Diagnostics/`, `src/Kernel/HAL/`, `src/Kernel/Display/`, `src/Kernel/Storage/`, `src/Kernel/Vfs/`, `src/Kernel/Network/`

Layer 1 (`src/Kernel/`) provides hardware-facing services and storage abstractions without importing `PreOs`, `OS`, `UI`, or `Boot`.

## Diagnostics (`IKernelLog`)

`src/Kernel/Diagnostics/KernelLogger.cs` implements `IKernelLog` with three outputs:

1. **Always-on serial sink**: Formats `[HH:mm:ss][LEVEL][Source] message` lines and writes them to `Cosmos.Kernel.System.Diagnostics.Log.WriteString`, appearing on QEMU `-serial stdio`.
2. **Bounded in-memory ring buffer**: Retains the latest 512 structured `LogEntry` records (`GetRecentEntries`), inspectable from `PreOs` via `os klog`.
3. **Optional console sink**: Forwards log lines to at most one attached `IKernelLogSink` (`PreOsConsoleLogSink` while `PreOs` owns the display).

Catch blocks throughout the kernel log failures via `IKernelLog.Error` instead of calling `ShellOutput` directly or swallowing exceptions.

## HAL and Display Ownership

- **Clock (`src/Kernel/HAL/HardwareClock.cs`)**: Exposes UTC time (`DateTime.UtcNow`) through `IClock` for boot countdown timing, log timestamps, and OS time conversion.
- **Power (`src/Kernel/HAL/PowerControl.cs`)**: Implements `IPowerService` around `Cosmos.Kernel.System.Power.Shutdown()`. If QEMU or firmware does not power off after `Shutdown()`, control returns to `BootCoordinator` to display a halt message and call `Kernel.Stop()`.
- **Display Arbitration (`src/Kernel/Display/DisplayModeController.cs`)**: Owns exclusive access to the primary framebuffer (`DisplayOwnerMode`: `BootMenu`, `PreOsConsole`, `GraphicalCompositor`, `Halted`). Negotiates dynamic EDID/GOP modes via Limine (`1280x720` through `3840x2160x32`), supports live VMSVGA `IDisplayModes` resolution switching with compositor rebind, exposes hardware telemetry (driver/bus node, `IDisplayModes` count, `IHardwareCursor`, color bitmasks, stride/framebuffer MiB, and Limine EDID 1.4 parsed via `EdidParser`), detaches `PreOsConsoleLogSink` before entering graphical mode, and drains `KeyboardManager` and `MouseManager` queues on every transition.

## Storage and Disk Formatting (`DiskFormatter`)

`src/Kernel/Storage/DiskFormatter.cs` handles MBR/GPT disk initialization, partition creation, FAT formatting, and sector-level disk wiping:

- Only `fat` (`FatFilesystemType`) is registered and supported in Phase 1.
- Blank fixed disks `>= 1 GiB` receive a `204,800`-sector (`100 MiB`) raw metadata partition (`YVMETA01`, MBR type `0xDA`, GPT type `7E6D4A31-6E59-4D53-9A61-594D45544131`) starting at sector `2048`, followed by a `2048`-sector-aligned FAT32 data partition (`0x0C` / `BasicDataPartitionType`).
- Disks under `1 GiB` are classified as removable and never receive a metadata partition.

## Volume Management and Hybrid VFS (`YVolumeManager` / `YindowsIO`)

`src/Kernel/Vfs/YindowsIO.cs` mounts FAT partitions under `/Device/HarddiskVolumeN` and maps Windows-style drive names (`C:`, `D:`, ..., up to two-letter names controlled by `YVolumeManager.MaxDriveNameLength`), Unix paths (`/Projects`), and NT paths.

Persistent drive-letter assignments use hardware-independent `VolumeIdentity` (`src/Contracts/Kernel/VolumeIdentity.cs`) combining GPT Disk GUID or MBR NT Disk Signature + partition bounds + FAT Volume Serial/Label (never host controller/port names):

1. The v3 raw `YVMETA01` metadata partition (`RegistryVersion = 3`, dual-copy header + records, pruning stale unmounted `StartSector == 0` entries and migrating legacy records cleanly across `.img` ↔ `.vhd` clones).
2. `/.metaDisk` marker files on FAT volumes larger than `500 MiB`, or smaller FAT volumes on removable disks, stamped with a per-volume `SELF|<Letter>|<VolumeKey>` identity line.

`SystemVolumeService` (`ISystemVolumeService`) resolves the writable system volume (`C:` first when it hosts an OS installation, then any writable OS install drive, then first writable mounted FAT volume), reports read-only or diskless states to `OS` services without writing to read-only mounts such as `Build\assets.seed.img`, and serves fast cached capacity lookups (`TryGetCachedDriveSpace` / `RequestDriveSpaceScan`):

- On FAT32 volumes with valid Boot Sector and FSInfo signatures, `TryReadFastFat32Space` uses `Fat32SpaceParser` (`src/Contracts/Kernel/Fat32SpaceParser.cs`) to read total and free capacity in O(1) (2 sectors per volume instead of walking ~204,500 FAT sectors on 100 GiB images).
- Results are cached in RAM per mounted drive letter and invalidated on mount removal (`RemoveDriveLinksForMount`).
- Volumes without a valid FSInfo free-cluster count fall back asynchronously via `AlarmManager.Schedule` -> `VfsManager.TryStatFs` without blocking the UI thread.

`ProtectedSystemPaths` (`src/Contracts/Kernel/ProtectedSystemPaths.cs`) marks `.metaDisk`, `.yggdrasil-seed-manifest.txt`, and OS registry store files (`Yindows\Config\{system,accounts}.reg.{a,b}`) as protected SYSTEM files across `YFileSystemService`, File Explorer, PowerShell cmdlets, and PreOS shell commands so users cannot delete, rename, or overwrite them (`YVolumeManager` and `RegistryStore` retain internal kernel/OS write access).
