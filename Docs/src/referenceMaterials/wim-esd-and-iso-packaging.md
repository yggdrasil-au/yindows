# WIM/ESD Image Packaging and ISO Media

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

Modern Windows installation and recovery media store entire operating system filesystems inside **single-instance, SHA-1-deduplicated disk archives**: **Classic WIM v1.13** (`boot.wim`, `Winre.wim`) and **Solid ESD v0.14** (`install.esd`). Detailed byte-level specifications already live under `.ignore/Windows1022H2_ISO/Docs/`; this chapter summarizes the concepts and indexes both the ISO layout and the standalone `.NET 10` extractor.

## Conceptual Structure of WIM & ESD Archives

```text
  [0x00: 208-byte Header ("MSWIM\0\0\0", dwVersion = 0x00010D00 or 0x00000E00)]
          |
          +---> [File Resources]
          |        - Classic WIM (LZX, 32 KiB chunks): individual compressed blobs
          |        - Solid ESD   (LZMS, 64 MiB chunks): concatenated solid packs
          |
          +---> [Metadata Resources] (1 per image, always non-solid)
          |        - Security descriptors + directory tree (_DIRENTRY) + SHA-1 refs
          |
          +---> [Lookup / Offset Table] (50-byte entries keyed by SHA-1 digest)
          |
          +---> [XML Descriptor] (UTF-16LE image names, editions, file/byte counts)
```

- **Why single-instancing matters:** Windows 10 Pro (`install.esd` Image 6, `14.55 GiB` logical) contains `103,377` regular files but only `69,033` unique non-zero SHA-1 blobs (`34,333` duplicates plus `11` zero-byte files). Across all 7 shared editions, the deduplicated solid uncompressed payload is `10.39 GiB` (`11,161,438,137` B), which LZMS compresses in `64 MiB` solid chunks down to a `3.87 GiB` `install.esd`.
- **Two compression profiles:**
  - **Classic WIM v1.13 (`0x00010D00`):** Used where fast random/boot access matters (`boot.wim`, `Winre.wim`). Uses LZX (`32 KiB` independent chunks).
  - **Solid ESD v0.14 (`0x00000E00`):** Used for compact distribution (`install.esd`). Uses LZMS (`128 KiB` non-solid, `64 MiB` solid packs).

## Windows 10 22H2 ISO Archive Summary

All figures below are taken directly from `.ignore/Windows1022H2_ISO/Docs/ISO-Sources-and-Extraction-Log.md` and `EsdWimExtractor info` on `Winre.wim`:

| Archive Path | Format / Compression | Size | Images | Notes |
| --- | --- | ---: | :---: | --- |
| `.ignore/Windows1022H2_ISO/x64/sources/install.esd` | Solid ESD v0.14 / LZMS | `3.87 GiB` | 7 | Editions: Home, Home N, Home SL, Education, Education N, **Pro (`[6]`, extracted)**, Pro N (`10.0.19041.3803`). |
| `.ignore/Windows1022H2_ISO/x64/sources/boot.wim` | Classic WIM v1.13 / LZX | `0.42 GiB` | 2 (`bootIdx=2`) | `[1]` *Windows PE (x64)* and `[2]` *Windows Setup (x64)* — **both extracted**. |
| `.ignore/Windows1022H2_ISO/x86/sources/install.esd` | Solid ESD v0.14 / LZMS | `2.76 GiB` | 7 | Same 7 editions for x86 (`Arch=0`). |
| `.ignore/Windows1022H2_ISO/x86/sources/boot.wim` | Classic WIM v1.13 / LZX | `0.30 GiB` | 2 (`bootIdx=2`) | `[1]` *Windows PE (x86)* and `[2]` *Windows Setup (x86)*. |
| `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro/Windows/System32/Recovery/Winre.wim` | Classic WIM v1.13 / LZX | `0.43 GiB` | 1 (`bootIdx=1`) | *Microsoft Windows Recovery Environment (x64)* (`10.0.19041.3562`, `16,563` files, `2.09 GiB` uncompressed). |

### Verified Extraction Totals (`report_*.json`)

| Image | Extracted Path | Dirs | Files | Unique Blobs | SHA-1 Failures |
| --- | --- | ---: | ---: | ---: | :---: |
| `boot.wim [1]` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/1_Windows_PE_x64` | 5,101 | 17,808 | 12,152 | 0 |
| `boot.wim [2]` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/boot.wim/2_Windows_Setup_x64` | 5,152 | 18,320 | 12,493 | 0 |
| `install.esd [6]` | `.ignore/Windows1022H2_ISO/Extracted/x64/sources/install.esd/6_Windows_10_Pro` | 28,568 | 103,377 | 69,033 | 0 |

*(In `install.esd [6]`, two directory reparse points — `Users\All Users` and `Users\Default User` — were recorded and skipped.)*

## ISO Media Layout (`.ignore/Windows1022H2_ISO/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/Windows1022H2_ISO/autorun.inf` | Root autorun descriptor pointing to `setup.exe`. |
| `.ignore/Windows1022H2_ISO/bootmgr` | Dual-arch BIOS boot manager (also mirrored under `x64/bootmgr`). |
| `.ignore/Windows1022H2_ISO/bootmgr.efi` | Dual-arch UEFI boot manager (also mirrored under `x64/bootmgr.efi`). |
| `.ignore/Windows1022H2_ISO/setup.exe` | Dual-arch setup stub launcher. |
| `.ignore/Windows1022H2_ISO/boot` | BIOS boot store: `bcd`, `boot.sdi`, `bootfix.bin`, `bootsect.exe`, `etfsboot.com`, `memtest.exe`, `fonts/`, `resources/bootres.dll`. |
| `.ignore/Windows1022H2_ISO/efi` | UEFI boot store: `boot/bootia32.efi`, `boot/bootx64.efi`, and `microsoft/boot/` (`bcd`, `cdboot.efi`, `efisys.bin`, `memtest.efi`, `fonts/`, `resources/bootres.dll`). |
| `.ignore/Windows1022H2_ISO/x64/sources/sxs` | On-demand feature `.cab` packages (.NET Framework 3.5, IE optional package). |
| `.ignore/Windows1022H2_ISO/x64/sources/uup` | UUP composition database metadata (`metadata/desktoptargetcompdb_neutral.xml.cab`). |
| `.ignore/Windows1022H2_ISO/x64/sources/migration` | Upgrade migration rules (alongside `dlmanifests/`, `replacementmanifests/`, `vista/`, `xp/`). |
| `.ignore/Windows1022H2_ISO/Docs/README.md` | Hub and CLI usage guide for `EsdWimExtractor`. |
| `.ignore/Windows1022H2_ISO/Docs/WIM-ESD-Format-Specification.md` | Clean-room 6-section binary format specification for WIM v1.13 and ESD v0.14. |
| `.ignore/Windows1022H2_ISO/Docs/ISO-Sources-and-Extraction-Log.md` | Complete inventory of editions, ISO metadata files, and empirical verification log. |
| `.ignore/Windows1022H2_ISO/Docs/report_boot_wim_1.json` | Extraction report for `boot.wim` Image 1. |
| `.ignore/Windows1022H2_ISO/Docs/report_boot_wim_2.json` | Extraction report for `boot.wim` Image 2. |
| `.ignore/Windows1022H2_ISO/Docs/report_install_esd_6.json` | Extraction report for `install.esd` Image 6. |

## `.ignore/ESD/WIM_extractor/` Index (`.NET 10`, Zero NuGet Deps)

| Path | Responsibility |
| --- | --- |
| `.ignore/ESD/WIM_extractor/EsdWimExtractor.csproj` | `.NET 10` console project (`Nullable=enable`, zero external NuGet dependencies). |
| `.ignore/ESD/WIM_extractor/Program.cs` | CLI entry point supporting `info` and `extract` (`--image`, `--out`, `--threads`, `--no-hardlink`, `--no-verify`, `--report`). |
| `.ignore/ESD/WIM_extractor/WimStructures.cs` | Format constants (`WimConstants`: `0x00010D00`, `0x00000E00`, flags, solid sentinel) and binary record structs. |
| `.ignore/ESD/WIM_extractor/WimArchiveReader.cs` | Read-only parser for WIM/ESD headers, UTF-16LE XML metadata, lookup table, non-solid blobs, and solid packs. |
| `.ignore/ESD/WIM_extractor/WimExtractor.cs` | Image extractor with NTFS hardlink deduplication, `\\?\` long-path handling, incremental SHA-1 checks, and JSON reporting. |
| `.ignore/ESD/WIM_extractor/LzxDecompressor.cs` | Clean-room managed decompressor for Microsoft WIM LZX chunks (independent chunks, fixed E8 filesize `12,000,000`). |
| `.ignore/ESD/WIM_extractor/CabinetDecompressor.cs` | Disposable single-threaded wrapper over Win32 `cabinet.dll` raw decompression. |
| `.ignore/ESD/WIM_extractor/NativeInterop.cs` | Win32 P/Invoke declarations for `cabinet.dll` Compression API (`XPRESS`, `XPRESS_HUFF`, `LZMS`, `COMPRESS_RAW`) and `CreateHardLinkW`. |

## Relevant to YggdrasilOS

- **Pure C# imaging reference:** `LzxDecompressor.cs` and `WimArchiveReader.cs` demonstrate a compact, zero-dependency `.NET 10` binary archive reader and decompressor — directly relevant if YggdrasilOS later adopts a deduplicated install or recovery image format instead of loose embedded resources ([Asset Staging and Fallbacks](../active/asset-staging-and-fallbacks.md)).
- **Integrity-first deployment:** Verifying every extracted blob with SHA-1 and recording skipped reparse points provides a solid template for safe OS deployment.
