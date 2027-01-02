# Long-Term Roadmap and Goals

* **Status:** Active Roadmap (Phase 1–2 Complete; Phase 3 Waves 1–3 Complete; Phase 3 Waves 4–6 & Phase 4 Planned)

YggdrasilOS builds upward from a strict acyclic 5-layer architecture, crash-safe configuration, an independent `PreOs`, and a decoupled graphical shell without rewriting Layer 0–2 primitives.

## Phased Direction

1. **Phase 1 — Foundation & Minimal Shell (Completed)**: Acyclic 5-layer kernel, independent `PreOs`, A/B CRC32 `OsRegistry`, `SYSTEM` local accounts, host asset staging, shared compositor with isolated `LockScreen`/`LoginScreen`/`Desktop`, and bounds-safe PE/ELF/native inspection stubs.
2. **Phase 2 — Window Management, Core Apps & Bootable Installer (Completed — Waves 1–4)**: Overlapping/resizable windows via `UI.WindowManager`, contract-isolated built-in apps (`Settings`, `File Explorer` with actions/preview & protected system files, `System Monitor`, `PowerShell 7`, Desktop-only Live `Install Yggdrasil OS` wizard), Windows 10-style 4-partition GPT layout with Limine BIOS/UEFI standalone bootloader, centralized `.metaDisk` drive-letter persistence, multi-target CLI + GUI Boot Manager, `long`-precision bilinear PNG scaling, and redesigned spacious Start Menu with 6-icon bottom bar (`Lock`, `Sign Out`, `Boot Menu`, `Return to PreOs`, `Restart`, `Shutdown`) and hover tooltips.
3. **Phase 2.5–2.7 — Shell Polish, Editing UX & Per-User Vault (Mostly Implemented)**:
   - **[macOS-Style Live Backgrounds (Lock Screen & Desktop)](./live-backgrounds.md)** *(Implemented)*: Procedural ambient scenes (`procedural.aurora`, `procedural.ocean`, `procedural.cosmos`), circadian/manifest dynamic wallpapers (`procedural.solar` + `manifest.txt`), and lightweight `YBG1` motion loops with `SettleOnUnlock` cubic ease-out deceleration, occlusion pausing, and Settings/PreOS controls.
   - **Multi-Region Damage Tracking** *(Implemented)*: Bounded `8`-region `DirtyRegionTracker` inside `SharedCompositor`.
   - **[Planned Desktop & Application UX Features](./desktop-ux-and-app-features.md)** *(Core Implemented; Polish Planned)*: Shared `TextEditState` (caret/selection/undo), global & per-app keyboard shortcuts (`Ctrl+C/X/V/A/Z/Y`, `Alt+Tab`, `Alt+F4`, `Win+L/D/E/I/V/Arrows`), typed `IClipboardService`, layered right-click `IContextMenuService`, window snapping, `Key Debugger`, and `diskmgmt.msc` are implemented. File drag-and-drop, toast notifications, and a reusable modal UAC dialog remain planned.
   - **[Per-User Data & Clipboard Encryption](./user-data-encryption.md)** *(Core Implemented; Hardware CSPRNG Planned)*: Password-derived KEK/DEK envelope encryption (`ChaCha20-Poly1305` + `HKDF-SHA256`) and Lock/SignOut zeroization protect clipboard and history today via `UserVaultService`, backed by a managed CTR-DRBG until HAL `RDRAND`/`RNDR` hardware entropy is added.
   - **External OS Chainloading** *(Planned)*: Extend the multi-target Boot Manager beyond preview entries to hand off boot execution to detected external Windows/Linux partitions.
4. **Phase 3 — External Execution, Ring-0/Ring-3 Hardware Isolation & Native x64 Execution (In Progress)**:
   - **Wave 1 — Sandboxed WebAssembly 1.0 (`.wasm`) Execution** *(Implemented)*: Pure managed fuel-limited VM, `ProcessManager` with PID tracking, Console + GUI syscall ABI, staged samples (`C:\Yindows\Samples\hello.wasm`, `sysinfo.wasm`, `bounce.wasm`), and launch/monitoring across PowerShell, PreOS, File Explorer, and System Monitor. See [External Execution Runtime](../current/execution-runtime.md).
   - **Waves 2–3 — Shared `X64` Software Sandbox, Win32 PE32+ & Linux ELF64** *(Implemented)*: Shared `X64VirtualMemory` + `X64CpuEmulator` executing `x86-64` Windows PE32+ (`.exe`, private `reg\sandbox.reg`, GDI window client, 8 Rust samples) and Linux ELF64 (`.elf`, `rootfs\` isolation, 130+ syscalls, 6 Clang samples) safely inside Ring 0.
   - **Wave 4 — Ring-0 Hardware Foundation, MMU Paging & Preemption** *(Planned)*: Align with Cosmos Gen 3 Userland (`CosmosOS/Cosmos` #3271): x64 `GDT`/`TSS`/`IST`, 4-level per-process `IAddressSpace` page tables (W^X), `#PF`/`#GP` Ring-3 fault containment, preemptive timer scheduling, and HAL `RDRAND` CSPRNG.
   - **Wave 5 — Hardware `SYSCALL`/`SYSRET` & Native Ring-3 x64 Linux ELF64** *(Planned)*: `IA32_EFER`/`STAR`/`LSTAR`/`FMASK`, `CopyFromUser`/`CopyToUser`, per-process handle tables, `IExecutionBackend` (`SoftwareX64` vs. `NativeRing3X64`), and executing `Samples/linux/*.elf` natively on x64 hardware in Ring 3.
   - **Wave 6 — Native Ring-3 x64 Win32 PE32+, Shared-Surface IPC & ACLs** *(Planned)*: Ring-3 TEB/PEB (`IA32_GS_BASE`/`SWAPGS`), user-mode IAT stub thunks/shim DLLs, shared-memory GUI window surfaces, non-interactive `SYSTEM` enforcement, and per-object VFS/Registry ACLs. See [Privilege Isolation and Syscall Boundaries](./privilege-isolation-and-syscalls.md) and [Phase 3 Milestone Tracker](../active/phase-3-tracker.md).
5. **Phase 4 — Native `.yapp` Packages, Out-of-Process UI & ARM64 EL0/EL1 Parity (Planned)**: Native Yggdrasil Ring-3 application installation with declarative manifests (`C:\Yindows\Packages\`), dependency-checked uninstallation, migrating `src/Apps/*` and UI screens out of Ring 0 over IPC handles, dynamic `.so`/`.dll` loading, ARM64 `EL0`/`EL1` parity (`SVC #0`, `TTBR0_EL0`), and expanded foreign-OS compatibility prefixes (`C:\Yindows\Compat\`).

### Cross-Phase Planned Expansions (Docs Only)

- **[Filesystems Support Roadmap](./filesystems-roadmap.md)**: Cosmos `3.0.111` native filesystem inventory (`FAT32`, `ISO9660` active; `ext2`, `tmpfs` unused) plus phased plans for `exFAT`, `NTFS`, `ReFS`, `ext4`, `F2FS`, `XFS`, and `Btrfs`.
- **[Archive, Text, and Disc Image Format Plans](./archive-and-disc-image-formats.md)**: Pure-managed `.txt` encoding/BOM handling, `.zip` archive browsing/extraction/creation, and `.iso` game/platform/version identification (`XGD1`–`XGD3`, `XISO`, `PS2`, `PS3`, `STANDARD_ISO9660`) referencing `EngineNet`.
- **[Basic Notepad App Plan (Notepad++ Style)](./notepad-app-plan.md)**: Multi-tab plain-text editor (`src/Apps/Notepad/`) with line numbers, Find/Replace, encoding/line-ending status bar, and optional lightweight syntax tinting.

## Guiding Constraints

- **Dual-backend hardware discipline**: Pure-managed software sandboxes execute external binaries safely inside Ring 0 without faking hardware page tables; Ring-3 MMU, `SYSCALL`/`SYSRET`, and ACL contracts activate only alongside real hardware privilege primitives.
- **No non-journaled write amplification**: Future package tracking and compatibility overlays are designed around immutable install-time metadata and isolated directory prefixes rather than logging every runtime file read to FAT32.
