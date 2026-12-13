# Disk Layout and Assets

* **Status:** Architecture Contract / Phase 1
* **Scope:** Separation of host Win10 assets, YggdrasilOS configuration files, `YVMETA01` volume metadata, and `Build\assets.seed.img`

YggdrasilOS keeps Microsoft Windows 10 visual assets separate from YggdrasilOS-native state and low-level volume metadata so each category has clear ownership and lifecycle rules.

## Canonical System Volume (`C:`) Layout

| Path | Owner / Role | Lifecycle in Phase 1 |
| --- | --- | --- |
| `C:\Windows\Fonts\segoeui.ttf` | Host Win10 UI font | Copied from seed disk if absent |
| `C:\Windows\Web\Wallpaper\Windows\img0.png` | Host Win10 Desktop wallpaper (`1920x1080` PNG) | Copied from seed disk if absent |
| `C:\Windows\Web\Screen\img100.png` | Host Win10 Lock Screen wallpaper (`1920x1080` PNG) | Copied from seed disk if absent |
| `C:\Windows\Cursors\aero_arrow.png` | Host Win10 cursor (`32x32` RGBA PNG, hotspot `(0,0)`) | Copied from seed disk if absent |
| `C:\Windows\System32\start_logo.png` | Host Win10 Start button logo (`32x32` RGBA PNG) | Copied from seed disk if absent |
| `C:\Yindows\Config\system.reg.a` / `.b` | YggdrasilOS system Registry hive | Crash-safe A/B CRC32 text files |
| `C:\Yindows\Config\accounts.reg.a` / `.b` | YggdrasilOS local account database | Crash-safe A/B CRC32 text files |
| `C:\Yindows\Packages\` | Future native package manifests | Conceptual only in Phase 1 |
| `C:\Yindows\Compat\` | Future foreign-OS sandbox prefixes | Conceptual only in Phase 1 |
| `C:\System\Settings\timezone.txt` | Legacy timezone file | Read-once migration input into `OsRegistry` |

## Volume Metadata Boundary (`YVMETA01` and `/.metaDisk`)

`YVolumeManager` and `DiskFormatter` retain the existing v3 raw metadata partition (`YVMETA01`, `204,800` sectors on fixed disks `>= 1 GiB`) and `/.metaDisk` drive-letter markers (`> 500 MiB` FAT volumes or removable FAT volumes) unchanged:

- `YVMETA01` stores low-level partition-to-drive-letter bindings and is strictly independent of `OsRegistry`.
- `YVolumeManager.SaveRegistryFiles` skips read-only volumes so attaching a read-only seed disk never emits write errors.

## Secondary FAT Seed Disk (`Build\assets.seed.img`)

- Built on Windows by `tools/AssetSeeder` as a `64 MiB` (`131,072` sectors) single-partition MBR (`0x0C` FAT32 LBA starting at LBA `2048`) image.
- Size is intentionally under `1 GiB` so `YVolumeManager` treats it as removable and never creates a `YVMETA01` partition on it.
- Attached in QEMU by `run.ps1` on `ahci0.2` with `readonly=on`.
- Contains `\Windows\...` assets and `\.yggdrasil-seed-manifest.txt`, which `AssetSeederService` uses to populate missing files under `C:\Windows\...` on boot.
