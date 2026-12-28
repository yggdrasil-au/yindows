# Build and Run

* **Status:** Current / Phase 1 Baseline
* **Scope:** Toolchain requirements, kernel builds, host unit tests, architecture checks, and QEMU execution
* **Primary Source Paths:** `yggdrasilKernel.csproj`, `build.ps1`, `run.ps1`, `Bootloader/limine.conf`, `tools/VerifyArchitecture.ps1`, `tests/Yggdrasil.Core.Tests/`

## Toolchain Requirements

- Windows with PowerShell (for `run.ps1` and optional Windows 10 host asset staging)
- .NET 10 SDK or later
- Cosmos Gen 3 toolchain (`Cosmos.Sdk` 3.0.101, ILC/LLVM/Limine/QEMU tools)

Verify the Cosmos installation from a terminal:

```pwsh
cosmos check
```

## Building the Kernel

From the repository root, build the primary x64 ISO:

```pwsh
cosmos build
```

`.\build.ps1` runs the same `cosmos build` command. `cosmos build` emits the x64 ISO to `output-x64\yggdrasilKernel.iso`, while `yggdrasilKernel.csproj` redirects `.NET` binary and intermediate artifacts into `Build\`:

- `output-x64\yggdrasilKernel.iso` (and `Build\bin\Debug\net10.0\linux-x64\cosmos\yggdrasilKernel.iso`) — bootable Limine ISO image
- `Build\bin\` — compiled binaries
- `Build\obj\` — intermediate build outputs

To check ARM64 compilation viability (C# compilation only, without x64 boot packaging):

```pwsh
dotnet build .\yggdrasilKernel.csproj -c Debug -r linux-arm64 --verbosity minimal
```

Builds are self-contained and succeed offline without proprietary Windows 10 files; when disk-staged assets are absent, the UI layer uses compiled fallbacks in `src/UI/Core/Fallbacks/`.

## Running in QEMU

Launch QEMU using the repository runner:

```pwsh
.\run.ps1
```

`run.ps1` builds the kernel, resolves QEMU from `%LOCALAPPDATA%\Cosmos\Tools\qemu`, selects the most recently built x64 ISO (`Build\output-x64\yggdrasilKernel.iso`, `output-x64\yggdrasilKernel.iso`, or `Build\bin\Debug\net10.0\linux-x64\cosmos\yggdrasilKernel.iso`), detects the host primary display resolution (overridable via `-Width` / `-Height`), advertises that EDID resolution via `-device VGA,vgamem_mb=64,edid=on,xres=...,yres=...`, enables hardware acceleration with automatic fallback (`-accel whpx -accel tcg,thread=multi`, or `-NoWhpx`), boots with `512 MiB` RAM (`-M q35`, `-cpu qemu64`, `-display sdl`, `-serial stdio`, `-no-reboot`, `-no-shutdown`), and attaches:

- `ahci0.0`: `Drives\Fat.C.img` (writable primary system disk, when present)
- `ahci0.1`: `Drives\Fat.D.img` (writable secondary disk, when present)
- `ahci0.2`: `Drives\Fat.A.img` (writable extra disk, when present)
- `ahci0.3`: `Build\assets.seed.img` (`snapshot=on`, attached when present)

> **Disk safety:** `Drives\Fat.*.img` files are attached writable. The kernel and `diskmanager` can modify partition tables and wipe disks. Never attach disk images containing important data.

> **QEMU `-no-reboot` behavior:** Because `run.ps1` passes `-no-reboot` and `-no-shutdown`, triggering **Restart** inside the OS displays `"Restarting computer..."` and stops instead of resetting the QEMU VM. VirtualBox performs a full VM reboot as expected.

Serial diagnostics from `IKernelLog` print directly to the terminal via `-serial stdio`.

## Running in VirtualBox

When booting `output-x64\yggdrasilKernel.iso` in VirtualBox:

- **Graphics Controller:** Set **Display -> Graphics Controller** to **VMSVGA** so Cosmos loads `VmwareSvgaDriver` (supporting runtime resolution switching via `display` / `os display` in PreOS). The legacy `VBoxVGA` adapter has no EDID or `IDisplayModes` support in Cosmos, so the kernel falls back to the firmware BIOS/UEFI GOP mode (such as `1024x768` or `800x600`).
- **Storage Controller:** If attaching persistent virtual disks alongside the boot ISO, use **SATA (AHCI)** (`AhciDriver`), matching Cosmos Gen 3 storage support.

## Optional Host Asset Staging

To package host Windows 10 fonts, wallpapers, cursor, and Start logo into `Build\assets.seed.img` without administrator privileges or external tools:

```pwsh
.\tools\StageAssets.ps1
```

See [Asset Staging and Fallbacks](../active/asset-staging-and-fallbacks.md) for extracted file details and fallback behavior.

## Host Unit Tests and Architecture Verification

Pure-logic components (`Contracts`, `RegistryDocument`, `ManagedCrypto`, `AccountStoreSerializer`, `BinaryHeaderDetector`, `OsPersonalities`, `LayoutPrimitives`, `TimeZones`) are compiled into a standard `net10.0` host test project:

```pwsh
dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj
```

Static layer-boundary and folder-to-namespace rules are verified with:

```pwsh
.\tools\VerifyArchitecture.ps1
```
