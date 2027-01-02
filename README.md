# YggdrasilOS

YggdrasilOS is an x64/ARM64 Cosmos Gen 3 kernel project targeting .NET 10. It includes a 10-second boot menu, a PreOs recovery shell (`PreOsShell`), a FAT-backed VFS with Windows-style drive-letter path resolution, a DiskManager CLI, crash-safe A/B registry and local accounts, and a minimal Windows 10-style graphical shell (`LockScreen`, `LoginScreen`, `Desktop`).

See [Docs/src/SUMMARY.md](Docs/src/SUMMARY.md) for the full project documentation (`mdBook`).

## Requirements

- Windows with PowerShell
- .NET SDK 10 or later
- Cosmos Gen 3 toolchain and QEMU

Install Cosmos using the current Windows installer from the [Cosmos releases](https://github.com/CosmosOS/Cosmos/releases), open a new terminal, and verify the toolchain:

```powershell
cosmos check
```

## Build and Run

Build the default x64 kernel:

```powershell
.\build.ps1
```

This runs `cosmos build`. To build ARM64 directly:

```powershell
dotnet build .\yggdrasilKernel.csproj -c Debug -r linux-arm64 --verbosity minimal
```

Stage optional Windows 10 UI assets (`segoeui.ttf`, `img0.png`, `img100.png`, `aero_arrow.png`, `start_logo.png`) into `Build\assets.seed.img` on Windows (no elevation required; clean builds still boot using compiled fallbacks when omitted):

```powershell
.\tools\StageAssets.ps1
```

Run the kernel in QEMU:

```powershell
.\run.ps1             # prompts for Live ISO vs Disk-only mode
.\run.ps1 -WithIso    # boot Live ISO + attached disks (builds first unless -NoBuild)
.\run.ps1 -DiskOnly   # boot installed disk only (no ISO, skips ISO build)
.\run.ps1 -DiskOnly -DiskPath .\Build\test.img -Firmware uefi
```

When booted with `-WithIso`, the kernel can write partition tables, metadata, and filesystems to attached writable images (`Drives\Fat.C.img`, `Drives\Fat.D.img`, `Drives\Fat.A.img`, plus `Build\assets.seed.img` read-only snapshot on `ahci0.3` when present). Use disposable copies for development and never point the DiskManager at a disk containing data you need.

## Shell

The shell accepts simple commands and Windows, Unix-style, and NT-style paths. Drive names are case-insensitive; one-letter names are assigned first, followed by two-letter names such as `AA:`. The supported name length is controlled by `YVolumeManager.MaxDriveNameLength`. A leading `/` is rooted at the current drive; use a colon-qualified path such as `AA:/Projects` to select another drive. Examples:

```text
C:\> help
C:\> dir
C:\> cd D:\Projects
D:\Projects> cat notes.txt
D:\Projects> diskmanager
AA:\> dir
AA:\> cd /Projects
```

The line editor supports command history, Tab completion, quoted paths, PageUp/PageDown and mouse-wheel scrollback, and numpad navigation. Up/Down navigate command history; with NumLock on, the numpad enters numbers.

Available top-level commands include `ls`/`dir`, `cd`, `pwd`, `cat`/`type`, `tree`, `mkdir`, `rm`/`del`, `rmdir`, `write`, `drives`, `space [drive:]`, `diskmanager`, `os`, `clear`/`cls`, and `shutdown`/`halt`.

Enter `os` to open the OS submenu (`OS> `) or run `os <subcommand>` directly:

- `os yindows`: launch the graphical OS (`LockScreen` -> `LoginScreen` -> `Desktop`)
- `os timezone list | current | set <index|ID>`: inspect or change the system timezone
- `os reg list [prefix] | get <key> | set <key> <str|int|bool>:<value> | del <key>`: inspect or edit `OsRegistry`
- `os user list | add <name> [password] | passwd <name> [newPassword] | del <name>`: manage local user accounts (default `SYSTEM`)
- `os wallpaper desktop|lock image <path> | color <#RRGGBB>`: configure Desktop or Lock Screen backgrounds
- `os inspect <path>`: inspect an executable binary header (PE32, PE32+, ELF32, ELF64, Yggdrasil native manifest)
- `os net [status | dhcp | ping <host>]`: inspect network adapter status, renew DHCP, or send an ICMP ping
- `os klog [count]`: display recent entries from the kernel log ring buffer

`drives` and DiskManager volume listings show total capacity without scanning FAT allocation tables. Use `space` or `space D:` to request exact used/free space; the scan runs in the background and reports results when complete.

## DiskManager

Enter `diskmanager` in the shell. Use `help` in DiskManager for the full command list. Common commands:

```text
DiskManager> list
DiskManager> info 0
DiskManager> format
DiskManager> format 0 0
DiskManager> assign 0 0 AA
DiskManager> reset 0
DiskManager> wipe 1
DiskManager> rescan
DiskManager> home
```

Bare `format` opens an operation chooser for formatting a volume, initializing a blank disk, resetting a disk layout, or erasing a disk. `format <drive:> [filesystem]` and `format <disk#> <part#> [filesystem]` format only the selected partition; they do not move or recreate partition entries. The filesystem list currently contains FAT only. Recognized EFI, boot, recovery, reserved, and Yggdrasil metadata partitions require a typed confirmation naming the disk and partition, but can still be formatted.

`init <disk#>` initializes a blank disk. `reset <disk#>` replaces the existing partition layout with the default Yggdrasil layout without overwriting all data sectors. `wipe <disk#>` overwrites every addressable sector and leaves the disk blank; this software operation is not a hardware secure erase. Reset and wipe require typing the operation, disk index, and disk name to confirm. Disks under 1 GiB are treated as removable and do not receive a metadata partition.

Persistent drive assignments use the v3 raw metadata partition when available and `.metaDisk` files on eligible data volumes. FAT volumes larger than 500 MiB receive the file; smaller volumes on disks treated as removable also receive it. The raw registry format is v3-only; recreate older raw metadata partitions with DiskManager if upgrading from a development build that used an earlier format. Sizes are displayed in binary units such as `MiB` and `GiB`.

## Project Layout

- `src/Kernel.cs` and `src/Boot/`: Cosmos kernel entry point, compile-time composition root (`KernelServices`), and top-level boot/mode coordinator (`BootCoordinator`)
- `src/Contracts/`: Layer 0 pure .NET BCL interfaces and shared data types (`Boot`, `Kernel`, `OS`, `UI`)
- `src/Kernel/`: Layer 1 HAL, diagnostics (`KernelLogger`), display ownership (`DisplayModeController`), storage formatting, and FAT-backed VFS (`YindowsIO`)
- `src/PreOs/`: Layer 2A 10-second boot menu (`BootMenuController`), recovery shell (`PreOsShell`), line editor, scrollback, DiskManager CLI, and background disk-space query
- `src/OS/`: Layer 2B headless OS services (`Paths`, crash-safe A/B `Registry`, `Accounts`, experimental `Security` vault/clipboard backed by managed CTR-DRBG, `Session`, `Time`, `Assets`, `Installer`, `PowerShell`, and `Execution` pure-managed Ring-0 software sandboxes for WebAssembly 1.0, Win32 PE32+, and Linux ELF64 — see [execution-runtime.md](Docs/src/current/execution-runtime.md))
- `src/UI/`: Layer 3 shared off-screen compositor (`UI/Core`), isolated `LockScreen`, `LoginScreen`, and `Desktop` screens, and `UiSessionHost`
- `Bootloader/`: Limine boot configuration
- `Docs/`: `mdBook` documentation site ([Docs/src/SUMMARY.md](Docs/src/SUMMARY.md))
- `tools/`: host tooling (`StageAssets.ps1`, `AssetSeeder/`, `VerifyArchitecture.ps1`, `GenerateTimeZoneCatalog.ps1`)

The pre-Yindows shell is a kernel-mode maintenance environment, not firmware and not a user-mode process. The shell, DiskManager, storage layer, current Yindows desktop, and external executable sandboxes (`.wasm`, `.exe`, `.elf`) all run in the same Cosmos Ring-0 kernel with the same privilege level. On Live ISO media, `SYSTEM` remains interactive for recovery; when installing with a named primary user (defaulting to `Standard`), `SYSTEM` becomes non-interactive (recovery/UAC-only). Hardware-isolated Ring-3 user processes and hardware-backed CSPRNG entropy (`IsHardwareBacked = false`) remain planned. Source folders are organized by responsibility; namespaces are declared as file-scoped namespaces matching folder paths.

## Cosmos Gen 3 References

- [Installation](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/install.html)
- [Kernel startup](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/startup.html)
- [Filesystem](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/filesystem.html)
- [Keyboard](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/keyboard.html)
- [Mouse](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/mouse.html)
- [Graphics](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/graphics.html)
- [Debugging with VS Code and QEMU](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/debugging.html)
