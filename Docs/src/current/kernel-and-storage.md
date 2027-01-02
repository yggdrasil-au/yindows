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

- Both `fat` (`FatFilesystemType`) and `iso9660` (`Iso9660FileSystemType`, read-only optical Live CD media) are registered at boot.
- Blank fixed disks `>= 1 GiB` receive a `204,800`-sector (`100 MiB`) raw metadata partition (`YVMETA01`, MBR type `0xDA`, GPT type `7E6D4A31-6E59-4D53-9A61-594D45544131`) starting at sector `2048`, followed by a `2048`-sector-aligned FAT32 data partition (`0x0C` / `BasicDataPartitionType`).
- **Windows 10-Style Bootable GPT Layout (`TryCreateWindows10BootableLayout`)**: Used by the OS Installer when clean-formatting a disk (`>= 256 MiB`, `"FORMAT"` confirmation required):
  1. **EFI System Partition (`ESP`)**: `100 MiB` (`64 MiB` on compact disks), FAT32 `SYSTEM` holding Limine `BOOTX64.EFI`, `limine-bios.sys`, `yggdrasilKernel.elf`, and `limine.conf` (`cmdline: yggdrasil.boot=installed yggdrasil.root=<VolumeKey>`).
  2. **BIOS Boot Partition**: `1 MiB` (`21686148-...`) receiving Limine stage 2 (`Bootloader/limine-bios-hdd.bin`) with LBA 0 patched via `LimineBiosBootPatcher`.
  3. **Yggdrasil Metadata Partition**: `100 MiB` (`16 MiB` compact) `YVMETA01` A/B ring.
  4. **Data Partition (`C:\`)**: FAT32 `YGGDRASIL` stamped with `SELF|C|<VolumeKey>`.
- Disks under `1 GiB` are classified as removable and never receive a metadata partition during auto-initialization.

## Volume Management and Hybrid VFS (`YVolumeManager` / `YindowsIO`)

`src/Kernel/Vfs/YindowsIO.cs` mounts FAT partitions under `/Device/HarddiskVolumeN` and maps Windows-style drive names (`C:`, `D:`, ..., up to two-letter names controlled by `YVolumeManager.MaxDriveNameLength`), Unix paths (`/Projects`), and NT paths.

Persistent drive-letter assignments are resolved via pure-C# `DriveLetterPolicy` (`src/Contracts/Kernel/DriveLetterPolicy.cs`) using hardware-independent `VolumeIdentity` (`src/Contracts/Kernel/VolumeIdentity.cs`) combining GPT Disk GUID or MBR NT Disk Signature + partition bounds + FAT Volume Serial/Label (never host controller/port names):

1. **Booted OS Drive Protection**: The active booted OS volume (matched via `yggdrasil.root=<hex16>` or primary installed drive) is **always** assigned `C:\`.
2. **Centralized OS-drive `.metaDisk`**: The full persisted mapping table is stored centrally on the active OS drive's `C:\.metaDisk` (and `YVMETA01` partition when present). Secondary drives claiming `SELF|C|` receive a persistent backup letter (`D:`, `E:`, ...) stored only in `C:\.metaDisk`, leaving their own on-disk `SELF|C|` tag intact. Non-OS data volumes store only their compact `SELF|<Letter>|<VolumeKey>` identity line, and optical/ISO9660 mounts receive transient letters without polluting persisted records.
3. Users can inspect, remove specific entries, or prune offline records via `os drives [list|remove|prune]` or `diskmanager meta [list|remove|prune]`.
4. ESP, BIOS Boot, and `YVMETA01` Metadata partitions are kept hidden from normal drive letters.

`SystemVolumeService` (`ISystemVolumeService`) resolves the writable system volume (`C:` first when it hosts an OS installation, then any writable OS install drive, then first writable mounted FAT volume), reports read-only or diskless states to `OS` services without writing to read-only mounts such as `Build\assets.seed.img`, and serves fast cached capacity lookups (`TryGetCachedDriveSpace` / `RequestDriveSpaceScan`):

- On FAT32 volumes with valid Boot Sector and FSInfo signatures, `TryReadFastFat32Space` uses `Fat32SpaceParser` (`src/Contracts/Kernel/Fat32SpaceParser.cs`) to read total and free capacity in O(1) (2 sectors per volume).
- Results are cached in RAM per mounted drive letter and invalidated on mount removal (`RemoveDriveLinksForMount`).
- Non-512-byte read-only optical media (ISO9660 CD-ROMs) immediately report O(1) capacity (`TotalBytes = BlockCount * BlockSize`, `FreeBytes = 0`) without scanning.
- Writable FAT32 volumes whose `FSInfo.FSI_Free_Count` is `0xFFFFFFFF` (unknown) are scanned cooperatively by `Fat32SpaceScanner` (`src/Kernel/Storage/Fat32SpaceScanner.cs`) in `64 KiB` (`128`-sector) batched reads pumped tick-by-tick by `BootSplashView`, `UiSessionHost`, and PreOS `DiskSpaceQuery` — eliminating the old blocking `AlarmManager` + 1-sector `VfsManager.TryStatFs` freeze — and the computed free-cluster count is written back to `FSInfo` so subsequent boots read in `<1 ms`. `DiskFormatter` also seeds valid `FSInfo` immediately after formatting new FAT32 volumes.

`ProtectedSystemPaths` (`src/Contracts/Kernel/ProtectedSystemPaths.cs`) marks `.metaDisk`, `.yggdrasil-seed-manifest.txt`, and OS registry store files (`Yindows\Config\{system,accounts}.reg.{a,b}`) as protected SYSTEM files across `YFileSystemService`, File Explorer, PowerShell cmdlets, and PreOS shell commands so users cannot delete, rename, or overwrite them (`YVolumeManager` and `RegistryStore` retain internal kernel/OS write access).

## Networking (`KernelNetworkService`)

`src/Kernel/Network/KernelNetworkService.cs` implements `INetworkService` (`src/Contracts/Kernel/NetworkContracts.cs`) on top of the Cosmos Gen 3 `3.0.111` network stack (`NetworkManager`, `NetworkAdapter`, `IPConfig`, `NetworkStack`, `DnsConfig`, `DhcpClient`, `IcmpClient`, `DnsClient`, and `System.Net.Sockets.TcpClient` plugs), paired with pure-managed `NetworkProtocolHelpers` (IPv4 parsing/formatting, DNS CSV parsing, HTTP/1.1 URL/response parsing; HTTPS/TLS is rejected cleanly until TLS exists).

- **Boot & Persistence**: `NetworkConfigStore` (`src/OS/Network/NetworkConfigStore.cs`) loads and persists `HKLM\System\Network\{Enabled,Mode,IpAddress,SubnetMask,Gateway,DnsServers,HostName}` via `OsRegistry` during `BootCoordinator.OnBoot()`.
- **No-NIC Graceful Degradation**: When no supported NIC (`e1000e`, `rtl8168`, or `virtio-net`) is attached (`DeviceCount == 0`), `KernelNetworkService` reports `NetworkConnectionState.Unavailable` immediately without delaying boot.
- **PreOs Diagnostics**: `PreOsShell` exposes `os net [status | dhcp | ping <host>]` for recovery-time inspection and connectivity checks.
