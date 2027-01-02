# YggdrasilOS CLI and Development Tools

This guide covers host-side PowerShell commands and the interactive shell inside the YggdrasilOS kernel. Run host commands from the repository root.

## Tool Discovery

YggdrasilOS targets .NET 10 and Cosmos Gen 3. Install the Cosmos toolchain and QEMU as described in the [README](README.md), then check the available tools:

```pwsh
Get-Command cosmos, dotnet, git, qemu-system-x86_64 -All -ErrorAction SilentlyContinue
dotnet --version
cosmos check
cosmos --help
cosmos build --help
cosmos run --help
```

`Get-Command` only searches the current PATH; a missing result does not necessarily mean a tool is not installed.

### Versioned Paths

Tool installation folders and internal paths can change with upgrades. If a versioned path is missing, inspect its parent directory for the installed version before reporting the tool unavailable. For example, optional tools from a separate Remake Engine checkout may be found under `A:\RemakeEngine\Main\EngineApps\Tools`; they are not YggdrasilOS dependencies.

```pwsh
Get-ChildItem -LiteralPath 'A:\RemakeEngine\Main\EngineApps\Tools' -Directory
```

### Optional Local Utilities

These are machine-specific locations, not repository dependencies. Check that they exist on your machine; use PowerShell's call operator (`&`) with quoted executable or script paths.

**Get-Commands** classifies executable matches found on the current PATH by user, machine, or process-only PATH entries:

```pwsh
& 'B:\System_Path\Flat-Path\Get-Commands.ps1' dotnet
```

**environment-manager** can inspect registry environment variables, PATH entries, and shadowed tools. Always provide a command or flag: running without arguments or with `--gui` opens its GUI.

```pwsh
$envManager = 'A:\environment-manager\Build\win-x64-Release\environment-manager.exe'
& $envManager --help
& $envManager summary
& $envManager search qemu
& $envManager which dotnet
& $envManager paths --valid-only --flat
& $envManager get Path --scope user
& $envManager validate --json
```

`--json` produces structured output and `--scope` filters supported scopes. These examples are read-only; modification commands can change the environment and require GUI confirmation.

**BetterGit** is an optional Git wrapper. Inspect its installed help before use; ordinary Git remains available:

```pwsh
& 'A:\BetterVscode\BetterGitNet\publish\win-x64\BetterGit.exe' --help
```

Its commands include history inspection as well as operations that commit, restore, or publish changes; check their effects before running them.

**Everything** searches indexed file and folder names through its GUI. For a graphical search, if installed:

```pwsh
& 'B:\Installed_Apps\Program_Files\Everything\Everything.exe' -search 'search text'
```

This opens a GUI rather than returning command-line search results. For repository searches, use `rg` when available.

## Build

Build the default x64 kernel:

```pwsh
cosmos build
```

`.\build.ps1` runs the same command. For an ARM64 build, the repository also documents:

```pwsh
dotnet build .\yggdrasilKernel.csproj -c Debug -r linux-arm64 --verbosity minimal
```

The project requires Windows to generate the Start menu logo from `System32\@WLOGO_96x96.png`. It also generates a cursor asset when the Windows cursor file is present. Generated build output is ignored by Git.

## Run and Debug

`cosmos run` boots an already-built ISO in QEMU; it does not replace the build step. Its default ISO lookup is under `output-<arch>`. The project and VS Code tasks also configure output paths, so check the location and timestamp of the ISO from the current build rather than assuming an older ISO is current:

```pwsh
Get-ChildItem -LiteralPath .\output-x64, .\Build -Filter '*.iso' -Recurse -ErrorAction SilentlyContinue |
    Select-Object FullName, LastWriteTime
```

Pass the current ISO explicitly, replacing the placeholder with its actual path:

```pwsh
cosmos run --iso '<path-to-current-build.iso>'
```

To attach a **disposable** disk image, add `--disk '<path-to-disposable.img>'`. Disk arguments can be repeated; use `cosmos run --help` for supported device kinds. `--debug` starts QEMU waiting for GDB on port 1234; see the [Cosmos debugging guide](https://valentinbreiz.github.io/nativeaot-patcher/articles/user/debugging.html).

`.\run.ps1` launches QEMU directly with support for interactive or scripted boot modes:

```pwsh
.\run.ps1                                       # prompts for Live ISO vs Disk-only
.\run.ps1 -WithIso [-NoBuild] [-Width W] [-Height H] [-NoWhpx] [-Firmware bios|uefi] [-Headless] [-NoNetwork] [-NicModel e1000e|virtio-net]
.\run.ps1 -DiskOnly [-DiskPath <path>] [-Firmware bios|uefi] [-NoWhpx] [-Headless] [-NoNetwork] [-NicModel e1000e|virtio-net]
```

Passing `-WithIso` or `-DiskOnly` skips the interactive prompt. By default QEMU attaches a SLiRP user-mode NIC (`-netdev user,id=net0 -device e1000e,netdev=net0`); use `-NicModel virtio-net` to switch to `virtio-net-pci` or `-NoNetwork` to omit networking. `-DiskOnly` skips rebuilding the ISO, omits `ide-cd` and `assets.seed.img`, and boots the primary disk directly (`-boot c`). By default `-WithIso` uses the newest built `yggdrasilKernel.iso` and attaches `Drives\Fat.C.img`, `Fat.D.img`, `Fat.A.img`, and `Build\assets.seed.img` (snapshot/read-only) when present.

**Disk safety:** The kernel and DiskManager can modify attached disk images, including partition tables and filesystems. Never attach a real disk or an image containing data you need when testing destructive operations.

## Kernel Shell

These commands are entered at the kernel prompt, not in PowerShell. Use `help` for the current command list.

```text
C:\> help
C:\> drives
C:\> dir
C:\> cd D:\Projects
D:\Projects> cat notes.txt
D:\Projects> space D:
```

The shell also supports `ls`, `pwd`, `tree`, `mkdir`, `rm`/`del`, `rmdir`, `write`, `clear`/`cls`, and `halt`/`shutdown`. `rmdir` deletes a directory tree, and `write <file> <text>` writes to a file. `space [drive:]` scans free space in the background. Paths can be quoted; drive names are case-insensitive.

Enter `os` to open the OS menu, then use `help` for its commands. `yindows` launches the desktop from that menu, while `timezone list`, `timezone current`, and `timezone set <index or quoted Windows ID>` manage the timezone. Use `back` to return to the shell.

## DiskManager

Enter `diskmanager` from the kernel shell. These inventory commands do not format disks:

```text
DiskManager> help
DiskManager> list
DiskManager> info 0
DiskManager> space C:
DiskManager> home
```

`format`, `init`, `reset`, and `wipe` are destructive; `assign` changes drive assignments. Use `help` in DiskManager for their syntax and inspect the disk and partition numbers before proceeding. Formatting currently supports FAT. See the [README's DiskManager section](README.md#diskmanager) for operation and confirmation details.

## Other Repository Tools

- [tools](tools/) contains build-time cursor and logo extractors, plus `GenerateTimeZoneCatalog.ps1` for regenerating the Windows timezone catalog.
- [mount_imgs.sh](mount_imgs.sh) is a Linux/WSL helper that mounts matching images with elevated privileges. Its unmount mode also detaches loop devices pointing to `.img` files beyond this repository; inspect it before use, especially on a shared system. Never mount an image concurrently with QEMU.
- [CONTRIBUTING.md](CONTRIBUTING.md) describes validation and disk-safety expectations. There is currently no separate automated test project.
