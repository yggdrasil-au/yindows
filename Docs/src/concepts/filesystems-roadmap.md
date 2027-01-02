# Filesystems Support Roadmap

* **Status:** Planned (Docs Only — Not Yet Implemented beyond `FAT32` and `ISO9660`)
* **Cosmos Baseline:** Cosmos Gen 3 `3.0.111` (`net10.0` NativeAOT)
* **Related Docs:** [Kernel, VFS, and Storage](../current/kernel-and-storage.md) · [Archive and Disc Image Formats](./archive-and-disc-image-formats.md) · [Disk Layout and Assets](../architecture/disk-layout-and-assets.md)

This document records which filesystems **Cosmos Gen 3 `3.0.111`** provides natively, what **YggdrasilOS** currently registers and uses, and the phased engineering plan for supporting modern Windows and Linux drive filesystems.

---

## 1. Cosmos Gen 3 (`3.0.111`) Native Filesystems vs. Current Project Usage

Inspected directly in `Cosmos.Kernel.System.dll` (`3.0.111`), Cosmos exposes **4 native `IVfsFilesystemType` implementations**:

| Cosmos Type | Namespace | YggdrasilOS Status | Notes |
| --- | --- | --- | --- |
| `FatFileSystemType` | `Cosmos.Kernel.System.FileSystem.Fat` | **Registered & In Use** (`"fat"`) | Primary read/write volume FS in `BootCoordinator.cs`; used for `C:\` and test disk images (`Fat.C.img`, `Fat.D.img`). Augmented by `Fat32SpaceParser` + cooperative `Fat32SpaceScanner` with self-healing `FSInfo` write-back. |
| `Iso9660FileSystemType` | `Cosmos.Kernel.System.FileSystem.Iso9660` | **Registered & In Use** (`"iso9660"`) | Read-only optical Live CD/ISO volume FS in `BootCoordinator.cs` (`cdrom0p0`). O(1) capacity reporting in `YindowsIO.cs`. |
| `Ext2FileSystemType` | `Cosmos.Kernel.System.FileSystem.Ext2` | **Available Natively — Not Registered** | Present in Cosmos `3.0.111`, not yet registered in `BootCoordinator.cs` or wired into `DiskFormatter`/`Disk Management`. |
| `TmpFileSystemType` | `Cosmos.Kernel.System.FileSystem.Tmp` | **Available Natively — Not Registered** | In-memory temporary filesystem present in Cosmos `3.0.111`; useful future backing store for `/tmp`, scratch caches, or RAM disks. |

**Not natively supported in Cosmos Gen 3 `3.0.111`:** `NTFS`, `exFAT`, `ReFS`, `ext4`, `Btrfs`, `XFS`, and `F2FS`. Each requires a custom YggdrasilOS driver implementing Cosmos's `IVfsFilesystemType` (or a portable Tier-0 parser behind a thin Cosmos adapter).

---

## 2. Target Filesystem Matrix

### Windows Filesystems

| Filesystem | Primary Role | Key Technical Characteristics | Planned Support |
| --- | --- | --- | --- |
| **FAT32** | Legacy, ESP (EFI System Partition), current YggdrasilOS `C:\` | Widely compatible, simple cluster table, **4 GiB max file size**, no journaling, no ACLs, no encryption | **Current (R/W)** — Keep as ESP & compatibility FS; maintain `FSInfo` self-healing and cooperative scanning. |
| **exFAT** | Flash drives, SD cards, removable media | No 4 GiB file size limit, 64-bit file sizes, UTC timestamps, allocation bitmap (fast free-space check), lightweight metadata, no journaling | **Wave FS-1 (R/O → R/W)** — Highest-value removable-media upgrade after `ext2`; much simpler than `NTFS`. |
| **NTFS** | Default modern Windows system & data filesystem | Master File Table (`$MFT`), resident & non-resident data runs, journaling (`$LogFile`), ACLs/security descriptors, alternate data streams (ADS), LZNT1/XPRESS compression, EFS/BitLocker encryption | **Wave FS-2 (R/O → Safe Subset R/W)** — Mount existing Windows drives read-only first; defer journaling replay, EFS/BitLocker decryption, and full ACL writes to later waves. |
| **ReFS** | Microsoft Resilient File System (Windows Server / Dev Drives) | Copy-on-write B+trees, metadata/data checksums (integrity streams), block cloning, massive volume limits, no compression/EFS parity with NTFS | **Wave FS-4 (Long-Term R/O Inspection)** — Superblock/container identification and read-only tree browsing; write support deferred until CoW journaling is mature. |

### Linux Filesystems

| Filesystem | Primary Role | Key Technical Characteristics | Planned Support |
| --- | --- | --- | --- |
| **ext2** *(native Cosmos)* | Legacy Linux / stepping stone to `ext4` | Inodes, block groups, direct/indirect blocks, POSIX permissions; **already built into Cosmos `3.0.111`** | **Wave FS-0 (Enable Native)** — Register `Ext2FileSystemType` in `BootCoordinator.cs`, validate mounting, `File Explorer` browsing, and `Disk Management` labels. |
| **ext4** | Default Linux filesystem (Ubuntu, Debian, etc.) | Builds on ext2/ext3 with **extents** (instead of indirect blocks), 64-bit block counts, `jbd2` journaling, `htree` directory indexing, delayed allocation, checksums | **Wave FS-2 (R/O → Safe Subset R/W)** — Start with read-only extents + `htree` + symlink traversal; require clean journal or read-only replay before enabling writes. |
| **F2FS** | Flash-Friendly File System (Samsung; SSDs/eMMC/Android) | Log-structured FS optimized for NAND flash, main/node/segment areas, NAT/SIT tables, checkpointing | **Wave FS-3 (R/O First)** — Checkpoint + NAT/SIT + inode/data-block reader for inspecting removable/mobile flash images. |
| **XFS** | High-performance enterprise Linux (RHEL, Fedora Server) | Allocation Groups (AGs), B+trees for free space/inodes/extents, v5 CRC32C metadata checksums, reflink/CoW | **Wave FS-3 (R/O First)** — AG superblock/B+tree extent reader for inspecting Linux data volumes. |
| **Btrfs** | Modern CoW Linux (Fedora, openSUSE) | Copy-on-write B-trees, subvolumes & snapshots, transparent compression (`zlib`/`lzo`/`zstd`), checksums (CRC32C/xxHash/SHA256), RAID profiles | **Wave FS-4 (Long-Term R/O Inspection)** — Chunk tree → root tree → FS tree read-only walker; decompression via pure-managed codecs where available. |

---

## 3. Architecture & Layering Rules

To keep filesystem drivers modular, host-testable, and safe inside Cosmos NativeAOT:

1. **Pure Tier-0 Parsers (`src/Contracts/OS/` or `src/OS/Filesystems/<FsName>/`)**
   - Follow the proven `Fat32SpaceParser` pattern: zero `Cosmos.*` imports, operate on `ReadOnlySpan<byte>` or block-reader delegates (`Func<ulong, Span<byte>, bool>`).
   - No LINQ, no reflection, no unbounded heap allocations in hot sector loops.
   - Unit-testable directly on the host with `dotnet test` against tiny fixture images.
2. **Thin Cosmos Adapters (`src/OS/Storage/` or `src/Kernel/Storage/`)**
   - Wrap each parser in a Cosmos `IVfsFilesystemType` / `IBlockDevice` adapter.
   - Register drivers in `BootCoordinator.cs` with explicit read-only vs. read-write capability flags.
3. **Cooperative Scanning & O(1) Free-Space Reporting**
   - Never run unbounded synchronous full-disk scans on the UI thread (avoiding the `FAT32` `FSInfo = 0xFFFFFFFF` freeze pattern already fixed via `Fat32SpaceScanner`).
   - Prefer filesystem allocation metadata (`FAT32` `FSInfo`, `exFAT` bitmap, `NTFS` `$Bitmap`, `ext4` block-group descriptors) and fall back to chunked cooperative background scans.
4. **Disk Management & Installer Integration**
   - Expose detected FS name, version/features, dirty-journal flag, and read-only reason in `Disk Management` (`diskmgmt.msc`), `File Explorer` (`This PC`), and `PreOS` `DiskManager`.
   - **`OsInstaller` / `DiskFormatter`** should only offer formatting for filesystems with **verified, crash-safe write support** (initially `FAT32`, later `exFAT` and `ext2`/`ext4`).

---

## 4. Safety Policy & Phased Rollout

- **Read-Only First Rule:** Every new non-Cosmos filesystem mounts **read-only by default** until host fixture tests, dirty-flag handling, and QEMU crash-consistency tests pass.
- **Dirty Journal / Unsupported Feature Guard:** If a volume reports an unclean journal (`NTFS` `$LogFile`, `ext4` `jbd2`, `XFS`, `Btrfs`, `F2FS`) or unsupported incompatible feature flags (e.g., encryption), refuse writes automatically and display the exact reason in `Disk Management` and `File Explorer`.
- **Phased Sequence:**
  1. **FS-0 (Quick Win):** Register native Cosmos `Ext2FileSystemType` and optional `TmpFileSystemType`; verify `File Explorer`, `Disk Management`, and `PowerShell` support.
  2. **FS-1 (Removable Media):** Pure-managed `exFAT` reader → writer + `DiskFormatter` support.
  3. **FS-2 (Primary Host OS Interop):** Read-only `NTFS` (`$MFT` + data runs + resident files + LZNT1) and read-only `ext4` (extents + `htree` + symlinks).
  4. **FS-3 (Secondary Linux/Flash):** Read-only `F2FS` and `XFS` inspection and file extraction.
  5. **FS-4 (Advanced CoW & Server):** Read-only `Btrfs` (subvolumes/snapshots + compression) and `ReFS` inspection; evaluate safe write subsets for `NTFS` and `ext4`.
