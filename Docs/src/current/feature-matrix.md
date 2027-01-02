# OS & Application Feature Matrix and Gaps

* **Status:** Current / Phase 3 Wave 3 Baseline
* **Scope:** Honest feature coverage and gap inventory across the OS shell, compositor, services, and built-in applications
* **Related Plans:** [Planned Desktop & Application UX Features](../concepts/desktop-ux-and-app-features.md) · [Per-User Data & Clipboard Encryption](../concepts/user-data-encryption.md) · [Privilege Isolation and Syscall Boundaries](../concepts/privilege-isolation-and-syscalls.md) · [Phase 3 Milestone Tracker](../active/phase-3-tracker.md)

This page tracks what actually works today versus basic everyday OS and application features that are still missing or partial.

## Status Legend

- **Implemented** — Built, wired into the kernel, and verified.
- **Partial** — Exists in limited form (for example, inside one app or without full editing/navigation support).
- **Missing / Planned** — Not yet implemented; design recorded in Part IV.

---

## 1. Input, Text Editing & Clipboard

| Feature | Status | Current Behavior | Gap / Target Plan |
| --- | --- | --- | --- |
| Single-line text typing | Implemented | Shared `TextEditState` (`src/Contracts/UI/TextEditState.cs`) used across `LoginScreen`, `Settings`, `File Explorer`, and `PowerShell` | Multi-line editor support still planned for text preview editing |
| Caret navigation (`Left`/`Right`/`Home`/`End`/`Ctrl+Arrows`) | Implemented | Supported via `TextEditState` across `LoginScreen`, `Settings`, `File Explorer`, and `PowerShell` | Add mouse click-to-place caret inside text fields |
| Text selection (keyboard `Shift+Arrows` & mouse drag/double-click) | Partial | Keyboard selection (`Shift+Arrows`, `Ctrl+A`) implemented in `TextEditState` with blue selection highlights & vertical caret bars rendered in `PowerShell`, `Settings`, `File Explorer`, and `LoginScreen` | Add mouse drag-select and double-click word select |
| Undo / Redo (`Ctrl+Z` / `Ctrl+Y`) | Implemented | Bounded 32-entry undo/redo stack in `TextEditState` (suppressed in masked password mode) | — |
| Basic editing shortcuts (`Ctrl+A`, `Ctrl+C`, `Ctrl+X`, `Ctrl+V`) | Implemented | Wired through `TextEditState` + `IClipboardService` (Copy/Cut disabled in masked password inputs) | — |
| System clipboard (`IClipboardService`) | Implemented | Typed RAM clipboard (`PlainText`, `FileDropList`, `SensitiveSecret`) in `src/OS/Security/ClipboardService.cs` | `ImageBitmap` payload type not yet added |
| Clipboard history (`Win+V`) | Implemented | Encrypted bounded 25-entry history accessible via `Win+V` and Desktop right-click menu | Optional disk persistence across reboots |
| Encrypted clipboard & sensitive TTL | Implemented | Every active & history entry encrypted with `ChaCha20-Poly1305` (`"clipboard"` HKDF subkey or ephemeral RAM key); sensitive items auto-expire & excluded from history; wiped on Sign Out | Backed by managed CTR-DRBG (`IsHardwareBacked = false`) until HAL `RDRAND` is added |
| Typing caret blink indicator | Implemented | `LoginScreen` password field blinks at `530 ms` interval and stays solid while typing | Extend consistent blinking caret to all shared text-input controls |

---

## 2. Global Shortcuts, Context Menus & Window UX

| Feature | Status | Current Behavior | Gap / Target Plan |
| --- | --- | --- | --- |
| Start menu toggle (`Win` / `Esc`) | Implemented | `InputRouter` emits bare `Win` immediately on `Make` with a non-sticky `650 ms` chord window (so missing `Break` events never break `Win`, `Ctrl+Shift+Esc`, `Alt+Tab`, or `Alt+F4`); supports `Win+L/D/E/I/V/Tab/Arrows` | — |
| Live Key Logger & Visual Keyboard Debugger | Implemented | `KeyDebugLogService` (`src/UI/Core/KeyDebugLogService.cs`) + `Key Debugger` app (`src/Apps/KeyboardDebugger/`) showing live 104-key ANSI highlights, Lock LEDs, and side-by-side `Key Presses` and `Detected Combinations` logs with independent Clear buttons | — |
| Disk Management (`diskmgmt.msc`) | Implemented | `MscConsoleParser` (`src/Contracts/OS/MscConsoleParser.cs`) decodes host MMC 2.0 XML & 11 Base64 `BinaryStorage` blobs; `Disk Management` app (`src/Apps/DiskManagement/`) renders 10-col Volumes, 7-col Disks, Blob `[6]` exact colored graphical disk map (logarithmic disk-capacity & region scaling, selectable unallocated spaces, independent pane scrolling), Blob Inspector, and right-click disk/partition actions | Add volume shrink/extend and NTFS/exFAT support |
| Windows-standard scroll wheel direction | Implemented | `InputRouter` (GUI) and `ShellLineEditor` (PreOS) negate raw PS/2 `MouseManager.ScrollDelta` so wheel down scrolls down and wheel up scrolls up across all views | — |
| Per-user Desktop vs. global Lock Screen | Implemented | `AssetService` persists Desktop background under `HKCU\<AccountId>\Desktop\*` (fallback `HKLM\System\Desktop\*`) while Lock Screen remains global under `HKLM\System\LockScreen\*` | — |
| External Code Execution (WebAssembly `.wasm`) | Implemented | Pure managed WebAssembly 1.0 VM (`WasmBinaryDecoder`, `WasmInstance`, `WasmInterpreter`), `ProcessManager`, Yggdrasil Console + GUI syscall ABI, 3 staged samples in `C:\Yindows\Samples\`, plus PowerShell/PreOS/File Explorer launch and `System Monitor -> Processes` | Add native `.yapp` package runtime in future phase |
| External Code Execution (Win32 PE32+ `.exe` Sandbox) | Implemented | Shared `X64VirtualMemory`/`X64CpuEmulator` (incl. `X64CpuEmulator.Sse.cs`), `Pe32PlusLoader`, private Registry (`reg\sandbox.reg`), `Win32CallArgs`, `Win32Kernel32Api` (incl. `CreatePipe`/`MapViewOfFile`), `Win32NtApi` (`ntdll`), `Win32UserGdiApi`, `Win32AdvapiApi`, `Win32CrtApi` (incl. `FILE*`, ctype, tokens), `Win32ExtraApi` (`shlwapi`/`shell32`/`winmm`/`ole32`/`version`/`psapi`/`uxtheme`/`iphlpapi`/offline `ws2_32`), `Win32DialogWindowClient` + `Win32AppWindowClient` (GDI canvas), 8 Rust `#![no_std]` samples in `C:\Yindows\Samples\Win\` | Upgrade to Native Ring-3 x64 execution (Phase 3 Wave 6); expand Win32 API coverage & PE32 (32-bit) support |
| External Code Execution (Linux ELF64 `.elf` Sandbox) | Partial (Experimental) | Shared `X64VirtualMemory`/`X64CpuEmulator` (incl. `X64CpuEmulator.Sse.cs`), `Elf64Loader` (`ET_EXEC` & `ET_DYN` PIE + `argc`/`argv`/`envp`/`auxv`), `LinuxSandboxEnvironment` (`C:\Yindows\Compat\Linux\<SandboxId>\rootfs\` + virtual `/dev`, `/proc`, `/etc`), `LinuxSyscallDispatcher` (see 3-tier support matrix in `execution-runtime.md`: real `mprotect`/`munmap` split, fd/path validation, explicit `-ENOSYS` for `epoll`/`pselect`/`ppoll`/NUMA), 6 Clang-compiled samples in `C:\Yindows\Samples\Linux\` | Upgrade to Native Ring-3 x64 execution (Phase 3 Wave 5); add ELF32, dynamic `.so` loader, and networking/socket syscalls |
| Window dragging, resizing & min/max bounds | Implemented | Titlebar drag, edge/corner resize, minimize/maximize/close, plus `Win+Left`/`Right`/`Up`/`Down` snapping & `Win+D` Show Desktop | Add edge-drag snap preview ghost rect |
| `Alt+Tab` window switcher | Partial | `Alt+Tab` / `Alt+Shift+Tab` cycles focus & restores minimized windows via `WindowManagerService.CycleFocus` | Add visual thumbnail/icon switcher overlay |
| `Alt+F4` / `Ctrl+Shift+Esc` | Implemented | Global shortcuts in `UiSessionHost` close focused window and launch `System Monitor` (`Ctrl+Alt+L` also locks) | — |
| Right-click context menus | Implemented | Shared topmost `ContextMenuOverlay` (`IContextMenuService`) on Desktop, Taskbar icons, Window titlebars, File Explorer (items & background), PowerShell, and Settings text fields | Add submenu expansion and Desktop icon right-click properties |
| File/window drag-and-drop | Missing / Planned | Dragging applies only to window titlebars and resize edges | Drag files onto folders, desktop, or apps |
| Toast notifications & notification center | Missing / Planned | Apps display only local inline status banners | Non-blocking toast queue + taskbar tray notification center |
| Modal UAC elevation prompt dialog | Partial | Standard users elevate inside **Settings → Accounts** using an Admin/UAC-Only account's credentials | Reusable system-wide modal UAC dialog triggered from any privileged action |
| Live & dynamic backgrounds | Implemented | `DirtyRegionTracker` (8 disjoint regions) + `LiveBackgroundController` (`procedural.aurora`, `ocean`, `cosmos`, `solar`, Tier 2 `manifest.txt`, Tier 3 `YBG1` loops, `SettleOnUnlock`) | Add optional host `.ybg` / dynamic pack converter tool |
| Desktop shortcut icons | Implemented | Filtered via `IAppDescriptor.ShowOnDesktop`; single-click select, double-click or `Enter` launch | Add custom user shortcuts, icon repositioning, and right-click context menu |
| Taskbar Gregorian calendar flyout | Implemented | Clicking the taskbar time/date opens a Windows 10 dark-mode Gregorian calendar popup (`GregorianCalendarModel` + `CalendarFlyoutController`) with live ticking clock, timezone label, clickable today link, 42-cell Sunday-first month grid, Month/Year/Decade drill-down, wheel & keyboard paging (`PageUp`/`PageDown`/`Home`/`Esc`), and leap-year/day-of-year footer | Add persistent calendar events/reminders if desired later |
| Networking stack & taskbar flyout | Implemented | `KernelNetworkService` (`src/Kernel/Network/`) on Cosmos `3.0.111` (`e1000e`, `rtl8168`, `virtio-net`), `NetworkConfigStore` (`HKLM\System\Network\*`), 11 PowerShell networking cmdlets + aliases (`ipconfig`, `ping`, `nslookup`, `dhcp`, `curl`, `tnc`, `hostname`, etc.), PreOs `os net [status|dhcp|ping]`, taskbar network icon & popup flyout (`NetworkFlyoutController`), **Settings → Network & Internet**, and `System Monitor` Overview network row | HTTP/1.1 only (no HTTPS/TLS yet); no Wi-Fi or Linux/Win32 socket passthrough yet |

---

## 3. Built-In Application Feature Gaps

| Application | Implemented Today | Key Missing Features |
| --- | --- | --- |
| **Settings** (`src/Apps/Settings/`) | Display telemetry/EDID, scale presets (`Auto`, `100%`–`200%`), VMSVGA mode switching, Personalization (wallpaper, colors, Live/Dynamic scenes, FPS cap, `SettleOnUnlock`), Time & Language (`12h`/`24h` + timezones), Accounts (`Standard`/`Admin`, `Login`/`UAC-Only`, integrated UAC elevate/drop), Network & Internet (status, DHCP/Static IPv4, DNS, Enable/Disable, Ping/DNS diagnostics) | Search bar; copy/paste/caret editing in username/password fields; encryption/vault & recovery key page; keyboard shortcut reference page; custom wallpaper file browser picker |
| **File Explorer** (`src/Apps/FileExplorer/`) | `This PC` with RAM-cached O(1) FAT32 space bars, `Locations` sidebar, Back/Forward/Up/Reload, editable Address Bar, Sort (`Name`, `Size`, `Type`), List & Grid views, New Dir, Rename (files), Delete (protecting `.metaDisk` & OS registry files), PE/ELF inspection, read-only text preview (`<= 64 KiB`) | Right-click context menus; multi-select (`Ctrl+Click`, `Shift+Click`, marquee); Copy/Cut/Paste files; folder rename; Recycle Bin / undo delete; file search/filter box; inline text editor; drag-and-drop move/copy; properties dialog |
| **PowerShell** (`src/Apps/Terminal/`) | Shared `PowerShell 7` engine (`PS C:\>` prompt, pipelines, aliases, `Format-Table`/`Format-List`, `HKLM:\` navigation, `Up`/`Down` command history, scrollback, `Clear`/`PgUp`/`PgDn`, multi-instance) | Mouse text selection + `Ctrl+C`/`Ctrl+Shift+C` copy & `Ctrl+V`/right-click paste; Tab completion inside GUI terminal; `Left`/`Right`/`Home`/`End` mid-line editing; `Ctrl+C` interrupt for running commands; `Ctrl+R` reverse history search; encrypted persistent command history |
| **System Monitor** (`src/Apps/SystemMonitor/`) | `Overview` (uptime, UTC, user, boot mode, display/EDID, registry, window/drive/log counts), `Windows` (focus/min/close), `Storage` (cached usage bars + manual refresh), `Kernel Log` (512-entry viewer with severity filters & auto-follow) | Real-time CPU/memory/frame-time sparkline graphs; clipboard/vault status & wipe controls; export log to file; `Ctrl+C` copying of selected log entries |
| **Install Yggdrasil OS** (`src/Apps/Installer/`) | Desktop-only Live Boot icon, 4-step wizard, Windows 10-style 4-partition GPT layout (`ESP`, `BIOS Boot`, `Meta`, `Data C:\`), Limine BIOS/UEFI staging, centralized `.metaDisk` setup | Caret/copy/paste editing in setup fields; optional disk encryption / recovery key step; dual-boot external OS chainload setup |
| **Notepad** (`src/Apps/Notepad/`, Planned) | *Not yet implemented* (`File Explorer` currently has read-only text preview) | Planned Notepad++-style basic multi-tab editor with line numbers, Find/Replace, encoding/line-ending status bar, and optional syntax tinting ([plan](../concepts/notepad-app-plan.md)) |

---

## 3.5 Planned Filesystems & File Format Support

| Area | Implemented Today | Gap / Planned Architecture |
| --- | --- | --- |
| **Drive filesystems** | `FAT32` (R/W, self-healing `FSInfo`) and `ISO9660` (read-only optical) via Cosmos `3.0.111` | Enable native Cosmos `ext2`/`tmpfs`; add custom read-only-first drivers for `exFAT`, `NTFS`, `ReFS`, `ext4`, `F2FS`, `XFS`, and `Btrfs` ([plan](../concepts/filesystems-roadmap.md)) |
| **Text, ZIP & ISO formats** | Read-only `File Explorer` text preview (`<= 64 KiB`); basic `ISO9660` Live CD mount | UTF-8/UTF-16/ANSI `.txt` encoding detector, `.zip` browse/extract/create with zip-slip guard, and `.iso` game/platform/version detection (`XGD1`–`XGD3`, `XISO`, `PS2`, `PS3`, `STANDARD_ISO9660`) ([plan](../concepts/archive-and-disc-image-formats.md)) |

---

## 4. Security & User Data Protection Gaps

| Area | Implemented Today | Gap / Planned Architecture |
| --- | --- | --- |
| Password hashing | Pure-managed PBKDF2-HMAC-SHA256 (`10,000` iterations, 16-byte salt, constant-time compare) in `ManagedCrypto.cs` | Salt entropy currently relies on UTC ticks + monotonic counter + username |
| Account role separation | `System`, `Admin`, `Standard` roles + `IsInteractive` (`UAC-Only` admin accounts hidden from Login) | Ring-0 single address space means permissions are OS-enforced conventions, not MMU-enforced hardware boundaries |
| Hardware Ring-0/Ring-3 & Native x64 Execution | Missing / Planned | Native `x86-64` Ring-0 kernel; guest `.wasm`, PE32+ `.exe`, and ELF64 `.elf` binaries run inside pure-managed Ring-0 software interpreters | Phase 3 Waves 4–6: MMU page tables, `GDT`/`TSS`/`IST`, `SYSCALL`/`SYSRET`, fault containment, preemptive scheduling, and `NativeRing3X64` backend ([plan](../concepts/privilege-isolation-and-syscalls.md)) |
| Hardware CSPRNG entropy | Missing | Requires `RDRAND`/`RDSEED` (x64), `RNDR` (ARM64), or `virtio-rng` before production key generation |
| Per-user encrypted clipboard & history | Implemented | `UserVaultService` (`# YVLT01` A/B wrapped DEK, `HKDF-SHA256`, RFC 8439 `ChaCha20-Poly1305`) + `ClipboardService` (ephemeral RAM key for passwordless accounts) | Requires HAL `RDRAND` CSPRNG for production entropy |
| Per-user encrypted `HKCU\` & secret vault | Partial | Domain-separated HKDF subkey infrastructure ready in `UserVaultService` | Persist `ntuser.reg.enc`, `ps_history.enc`, and `secrets.enc` in future wave |
| Memory zeroization on Lock / Sign Out | Implemented | `UserVaultService` zeroizes DEK on Lock & Sign Out; `ClipboardService` zeroizes buffers & rotates ephemeral key on Sign Out | Extend to hardware-isolated Ring-3 address spaces in Phase 3 |
