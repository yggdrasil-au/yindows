# Pre-OS Boot Menu and Shell

* **Status:** Current / Phase 2 Wave 2
* **Scope:** Layer 2A boot countdown gate, maintenance shell, and DiskManager CLI
* **Primary Source Paths:** `src/PreOs/BootMenu/`, `src/PreOs/Shell/`

`src/PreOs/` is Layer 2A: an independent kernel-mode recovery and maintenance environment. It depends only on `Contracts` and `Kernel`, never on `UI`, `Boot`, or concrete `OS` classes. Optional OS commands receive `Contracts.OS` interfaces injected through `KernelServices`, so `PreOs` remains functional even when `C:` is unmounted or unformatted.

## Boot Countdown Menu

Because `Bootloader/limine.conf` sets `timeout: 0`, `src/PreOs/BootMenu/BootMenuController.cs` provides an in-kernel boot selection gate using wall-clock seconds from `IClock` (paced by `TimerManager.Wait(50)` when initialized):

- Default timeout is `10` seconds (configurable via `HKLM\Boot\TimeoutSeconds` in `OsRegistry`).
- Lists discovered targets via `IBootEnvironmentService.DiscoverBootEntries()` (defaulting to **Installed Yggdrasil OS** over **Live CD**, plus `PreOs Recovery Shell` and preview-only external Windows/Linux partitions; default overridable via `HKLM\Boot\DefaultEntryId`).
- `Up` / `Down` arrows select an entry and pause the countdown; `1`–`9` or `Enter` / `Spacebar` boots the chosen entry; `D` saves the highlighted bootable entry as default; `G` switches to the graphical `BootMenuView` (when launched from `os boot`).
- Pressing `P`, `Escape`, or `F8` cancels the countdown and enters `PreOsShell`.
- Letting the countdown reach `0` boots the default entry (Installed OS over Live CD).

## Pre-OS Maintenance Shell (`PreOsShell`)

`PreOsShell` (`src/PreOs/Shell/PreOsShell.cs`) drives `ShellLineEditor` and `ShellOutput` (which maintains a logical scrollback buffer replayed by `RedrawAfterModeReturn()` when returning from graphical mode).

### Filesystem and System Commands

- Navigation and files: `ls`/`dir`, `cd`, `pwd`, `cat`/`type`, `tree`, `mkdir`, `rm`/`del`, `rmdir`, `write`
- Volumes and diagnostics: `drives`, `space [drive:]` (runs `DiskSpaceQuery` via `AlarmManager`, using `SystemVolumeService.TryReadFastFat32Space` O(1) FAT32 FSInfo reads before falling back to `VfsManager.TryStatFs`, only while `PreOsShell` is active), `diskmanager`, `display [current | list | set <index|WxH|auto> | scale <auto|100..200>]`, `clear`/`cls`, `halt`/`shutdown`

`ListDirectory` inspects `FileInfo.Length` metadata directly rather than reading file contents into RAM.

### `os` Submenu Commands

When `Contracts.OS` services are wired, `PreOsShell` exposes OS management under `os`:

- `os yindows` — transitions display ownership to `UiSessionHost` (`LockScreen`).
- `os timezone list | current | set <index|ID> | format 12|24` — views or updates the active Windows timezone and 12-hour/24-hour clock format via `ITimeService`.
- `os reg list [prefix] | get <key> | set <key> <type:value> | del <key>` — inspects and edits `OsRegistry` (`str`, `int`, `bool`).
- `os user list | add <name> [password] | passwd <name> [newPassword] | del <name>` — manages local accounts via `IAccountService`.
- `os wallpaper desktop|lock image <path> | color <#RRGGBB> | live <packId> | dynamic [packId]` — configures Desktop and Lock Screen still, solid, live animated (`procedural.aurora`, `procedural.ocean`, `procedural.cosmos`, `ybg.*`), or circadian dynamic (`procedural.solar`, `dynamic.*`) backgrounds.
- `os wallpaper behavior settle|always` & `os wallpaper fps <5..30>` — sets Desktop live motion behavior (`SettleOnUnlock` vs. `AlwaysAnimate`) and target FPS cap.
- `os display [current | list | set <index|WxH|auto> | scale <auto|100..200>]` — inspects the active display driver (`IDisplayModes`), lists hardware modes, or selects and saves the preferred graphical OS resolution (`HKLM\System\Display\Width` / `Height`) and custom display scale (`HKLM\System\Display\ScalePercent`).
- `os inspect <path>` — runs `IExecutableDispatcher` / `IExecutableFormatDetector` on a file and prints header and personality diagnostics.
- `os klog [count]` — displays recent structured log entries from `IKernelLog`'s 512-entry ring buffer.
- `os bootinfo` — reports `IBootEnvironmentService` Live vs. Installed boot mode, active/default boot target, detected OS volume, Limine command line, and embedded backup asset count.
- `os boot [cli | gui | list | drives | switch <idx|id> | default <idx|id|auto>]` — opens the interactive CLI Boot Manager (`cli`, default), switches to the graphical Boot Manager UI (`gui`), prints all detected drives with **OS**, **PreOS**, and **Bootloader** status (`list` / `drives`), switches active OS drive (`switch` / `<idx|id>`), or persists/resets default boot target (`default`).
- `os drives [list | remove <letter|volumeKey> | prune]` — lists all persisted drive-letter entries in the active OS drive's centralized `C:\.metaDisk` (`Online [Boot OS]`, `Online`, `Offline`), removes a specific old entry, or prunes all offline entries.
- `os install [list | <drive:> [overwrite] | disk <index> FORMAT]` — lists eligible install volumes and raw physical disks or runs `IOsInstallerService` directly from the maintenance shell (`FORMAT` required to partition/format raw disks).
- `os pwsh [command]` — enters an interactive [Yggdrasil PowerShell 7](./powershell.md) (`PS ...> `) session using `IPowerShellEngine` (type `exit` to return to `PreOsShell`), or executes a single PowerShell command/pipeline when given arguments.

## DiskManager CLI

`src/PreOs/Shell/DiskManagerCli.cs` provides interactive partition and filesystem management (`list`, `info <disk#>`, `format`, `init <disk#>`, `reset <disk#>`, `wipe <disk#>`, `assign <disk#> <part#> <drive>`, `rescan`, `space`, `home`). Destructive operations require explicit typed confirmation naming the disk index, partition, or disk label.
