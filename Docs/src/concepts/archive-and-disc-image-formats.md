# Archive, Text, and Disc Image Format Plans

* **Status:** Planned (Docs Only — Not Yet Implemented beyond basic `File Explorer` read-only text preview and `ISO9660` live-boot mounting)
* **Local C# Reference Sources:**
  * `A:\RemakeEngine\Main\RemakeEngineDocs\src\index.md`
  * `A:\RemakeEngine\Main\EngineNet\source\Core\DiscImages\` (`IIsoReader.cs`, `IsoEntry.cs`, `IsoFactory.cs`, `Readers/Iso9660Reader.cs`, `Readers/IsoReaderBase.cs`, `Readers/XdvdfsReader.cs`, `Streams/SubStream.cs`)
* **Related Docs:** [Filesystems Support Roadmap](./filesystems-roadmap.md) · [Basic Notepad App Plan](./notepad-app-plan.md) · [Reusable Modules and Portability Tiers](../architecture/reusable-modules.md)

This document plans first-class format support for **plain text (`.txt`)**, **ZIP archives (`.zip`)**, and **optical/game ISO disc images (`.iso`)** including automatic platform, format, and version identification.

---

## 1. Plain Text Format (`.txt` and Text-Based Files)

### Goals
- Reliable reading and saving across Windows, Linux, and legacy text files without garbled characters or corrupted line endings.
- Shared helper reused by **`File Explorer` preview**, **`Notepad`**, **`PowerShell`** (`Get-Content` / `Set-Content`), and **`System Monitor` log export**.

### Planned Capabilities
1. **Encoding & BOM Detection**
   - `UTF-8` with BOM (`EF BB BF`) and BOM-less `UTF-8` validation.
   - `UTF-16 LE` (`FF FE`) and `UTF-16 BE` (`FE FF`) decode/encode.
   - `ASCII` / Windows-1252 fallback for non-UTF-8 byte sequences (never crash or truncate silently).
2. **Line-Ending Handling**
   - Detect dominant ending (`CRLF`, `LF`, or mixed).
   - Preserve original line ending on save by default, with explicit conversion option in `Notepad`.
3. **Bounded Streaming & Binary Guard**
   - Check leading bytes for NUL/control ratio before rendering as text so binary files don't stall the UI.
   - Keep `File Explorer` quick preview bounded (e.g., `64 KiB`–`256 KiB` head view) while `Notepad` handles larger files via paged line indexing.

---

## 2. ZIP Archive Format (`.zip`)

### Goals
- Pure-managed, zero-external-dependency ZIP reader/writer compatible with Cosmos NativeAOT.
- Virtual folder browsing inside `File Explorer`, plus extract/compress actions from context menus and `PowerShell` (`Expand-Archive` / `Compress-Archive`).

### Planned Architecture (`src/OS/Formats/Zip/`)
1. **Phase Z-1 — Read & Extract (Bounded RAM)**
   - Parse End of Central Directory (`EOCD`, signature `0x06054B50`), Central Directory headers (`0x02014B50`), and Local File Headers (`0x04034B50`).
   - Support **Store (method `0`)** and **Deflate (method `8`)** decompression (pure-managed RFC 1951 Inflate).
   - **Zip-Slip Security Guard:** Normalize and reject any entry path containing `..` escapes, rooted drive letters, or invalid path segments before extraction.
   - **Bomb / RAM Cap:** Track uncompressed size and enforce a configurable per-entry/extraction limit during streaming.
2. **Phase Z-2 — Create & Update**
   - Write Store first, then Deflate (method `8`) archives with CRC32 checksums and DOS timestamps.
   - Add `ZIP64` headers (`0x06064B50`) for archives exceeding 4 GiB or 65,535 entries (critical alongside `exFAT`/`NTFS`/`ext4`).
3. **Phase Z-3 — Shell Integration**
   - Double-click `.zip` in `File Explorer` to browse entries as a read-only virtual folder (matching Windows Explorer behavior).
   - Right-click **Extract All…** / **Extract Here** / **Compress to ZIP**.
   - `PowerShell` `Expand-Archive` and `Compress-Archive` cmdlets.

---

## 3. ISO Disc Image Format & Game / Platform Identification (`.iso`)

### Reuse of RemakeEngine C# Reference (`A:\RemakeEngine\Main\EngineNet\source\Core\DiscImages\`)

The user's existing **`EngineNet`** library provides a clean, pure-C# optical disc architecture with zero unmanaged dependencies:
- **`Streams/SubStream.cs`** — Seekable windowed slice over a backing stream, avoiding full extraction or RAM blowup on multi-gigabyte images.
- **`IIsoReader.cs` / `IsoEntry.cs` / `Readers/IsoReaderBase.cs`** — Unified directory tree, entry metadata, and stream-open interface.
- **`Readers/Iso9660Reader.cs`** — ECMA-119 / Joliet ISO9660 reader (used for standard ISOs, PS2, and PS3 hybrid discs).
- **`Readers/XdvdfsReader.cs`** — Xbox Disc Virtual File System reader (`XISO`, `XGD1`, `XGD2`, `XGD3`).
- **`IsoFactory.cs`** — Automatic magic-byte and partition-offset probe selecting the correct reader.

### Format & Platform Detection Matrix

Based on `IsoFactory.cs` and `Readers/`:

| Format ID | Platform | Detection Signature / Offset | Primary Metadata Source |
| --- | --- | --- | --- |
| **`XGD3`** | Xbox 360 | Partition offset `0x02080000` + descriptor `0x10000`, magic `"MICROSOFT*XBOX*MEDIA"` | `default.xex` (title/media/version IDs) & XDVDFS root |
| **`XGD2`** | Xbox 360 | Partition offset `0x0FD90000` + descriptor `0x10000`, magic `"MICROSOFT*XBOX*MEDIA"` | `default.xex` & XDVDFS root |
| **`XGD1`** | Original Xbox | Partition offset `0x18300000` + descriptor `0x10000`, magic `"MICROSOFT*XBOX*MEDIA"` | `default.xbe` (title ID, name, region) |
| **`XISO`** | Original Xbox / 360 (trimmed) | Partition offset `0x00000000` + descriptor `0x10000`, magic `"MICROSOFT*XBOX*MEDIA"` | `default.xbe` / `default.xex` |
| **`PS3_HYBRID`** | PlayStation 3 | ISO9660 `CD001` at `0x8001` + `PS3VOLUME` or `PLAYSTATION` + UDF bridge (`NSR02`/`NSR03` at `0xA001`/`0x9801`) | `PS3_GAME/PARAM.SFO` (`TITLE`, `TITLE_ID`, `APP_VER`, `PS3_SYSTEM_VER`, `CATEGORY`) |
| **`PS2_ISO9660`** | PlayStation 2 | ISO9660 `CD001` at `0x8001` + system ID starting with `PLAYSTATION` | `SYSTEM.CNF` (`BOOT2`, `VER`, `VMODE`) |
| **`STANDARD_ISO9660`** | Data / OS Installers | ISO9660 `CD001` at `0x8001` (optional Joliet SVD) | Volume descriptor (`VolumeId`, `SystemId`, `PublisherId`, creation date), El Torito boot record (bootable OS ISOs) |

**Optional future game platforms** (beyond current `EngineNet` readers):
- **PSP (UMD ISO):** `CD001` + `PSP GAME` system ID → `PSP_GAME/PARAM.SFO`.
- **GameCube / Wii:** GameCube magic `0xC2339F3D` at `0x1C` / Wii magic `0x5D1C9EA3` at `0x18` (title ID + region + disc/version byte in header).
- **Dreamcast / Saturn / PS1:** Track-0 / raw-sector CD headers (`.cue`/`.bin`/`.chd` deferred).

### Planned Metadata Record (`DiscImageInfo`)

A read-only probe returns a compact, UI-ready summary without extracting the image:
- `Format` (`XGD3`, `XGD2`, `XGD1`, `XISO`, `PS3_HYBRID`, `PS2_ISO9660`, `STANDARD_ISO9660`, `Unknown`)
- `Platform` (`Xbox 360`, `Xbox`, `PlayStation 3`, `PlayStation 2`, `Bootable OS`, `Data ISO`)
- `VolumeLabel`, `Title`, `TitleId`, `Version`, `Region`
- `IsBootable`, `BootCatalogSummary` (for El Torito / Limine OS ISOs)
- `PartitionOffset`, `TotalSize`, `SectorSize`

### Integration & Portability Strategy
- **Module Path:** Tier-0/1 portable module `src/OS/Formats/DiscImages/` (zero `Cosmos.*` imports, strict NativeAOT safety — replace any LINQ/reflection with simple loops and fixed buffers).
- **`File Explorer`:**
  - Selecting an `.iso` shows the `DiscImageInfo` badge (platform, title/ID, version, size) in the preview/details pane.
  - Opening an `.iso` browses its virtual directory tree using `SubStream` windowed reads and supports extracting single files or folders.
- **`PowerShell`:** `Get-DiscInfo <path>` (or `Inspect <path>` extension in `PreOS` `OS>` menu).
