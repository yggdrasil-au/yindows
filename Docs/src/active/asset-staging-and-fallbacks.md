# Asset Staging and Fallbacks

* **Status:** Active / Phase 1
* **Scope:** Extracting host Windows 10 assets into `Build\assets.seed.img` and runtime fallback behavior

YggdrasilOS never commits copyrighted Microsoft Windows 10 binary files to Git and never requires host Windows files for `cosmos build` to succeed. Instead, visual assets are optionally staged on Windows into a secondary FAT32 seed disk (`Build\assets.seed.img`) that the kernel copies onto `C:\Windows\...` on boot.

## Host Extraction (`tools/AssetSeeder`)

Run the staging script from the repository root on Windows:

```pwsh
.\tools\StageAssets.ps1
```

`tools/StageAssets.ps1` invokes `tools/AssetSeeder/AssetSeeder.csproj` (a standalone `.NET 10` utility excluded from `yggdrasilKernel.csproj`) with zero administrator rights, no WSL dependency, and no external disk tools. It reads from `%WINDIR%` and warns and skips rather than crashing if any source file is absent:

| Host Source (`%WINDIR%`) | Conversion | Seed Image Path |
| --- | --- | --- |
| `Fonts\segoeui.ttf` | Copied directly | `Windows\Fonts\segoeui.ttf` |
| `Web\Wallpaper\Windows\img0.jpg` | Center-cropped/scaled `1920x1080` 32-bit PNG | `Windows\Web\Wallpaper\Windows\img0.png` |
| `Web\Screen\img100.jpg` | Center-cropped/scaled `1920x1080` 32-bit PNG | `Windows\Web\Screen\img100.png` |
| `Cursors\aero_arrow.cur` | Rendered `32x32` RGBA PNG | `Windows\Cursors\aero_arrow.png` |
| `System32\@WLOGO_96x96.png` | Scaled `32x32` RGBA PNG | `Windows\System32\start_logo.png` |

`Fat32ImageBuilder` writes a `64 MiB` (`131,072` 512-byte sectors) single-partition MBR (`0x0C` FAT32 LBA starting at LBA `2048`) image to `Build\assets.seed.img` along with `\.yggdrasil-seed-manifest.txt` listing every staged relative path. Because the image is under `1 GiB`, `YVolumeManager` treats it as removable and never attempts to create a `YVMETA01` metadata partition on it.

## First-Boot Guest Seeding

`run.ps1` attaches `Build\assets.seed.img` on `ahci0.2` with `readonly=on` when present. During startup:

1. `YVolumeManager` mounts volumes (skipping metadata writes on read-only mounts).
2. `AssetSeederService` scans mounted volumes for `\.yggdrasil-seed-manifest.txt`.
3. For each listed file missing from `C:\Windows\...`, `AssetSeederService` copies it to `C:` and records copied/skipped counts in `IKernelLog`.

If `Fat.C.img` is wiped via `DiskManager`, the next boot with `Build\assets.seed.img` attached automatically restores `C:\Windows\...`.

## Offline Compiled Fallbacks

When `Build\assets.seed.img` is not attached, `C:` is unmounted, or a PNG on disk exceeds `1920x1080` or `16 MiB`, `AssetService` and `SharedCompositor` fall back automatically to compiled resources in `src/UI/Core/Fallbacks/FallbackAssets.cs`:

- **Font**: `PCScreenFont.DefaultFont`
- **Backgrounds**: Solid `#004275` (Lock/Login) and `#005A9E` (Desktop)
- **Cursor**: Embedded `32x32` geometric arrow bitmap
- **Start Icon**: Embedded `32x32` 4-pane window bitmap
