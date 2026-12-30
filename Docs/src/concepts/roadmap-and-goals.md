# Long-Term Roadmap and Goals

* **Status:** Active Roadmap (Phase 1 & Phase 2 Waves 1–4 Complete; Phase 2.5–4 Planned)

YggdrasilOS builds upward from a strict acyclic 5-layer architecture, crash-safe configuration, an independent `PreOs`, and a decoupled graphical shell without rewriting Layer 0–2 primitives.

## Phased Direction

1. **Phase 1 — Foundation & Minimal Shell (Completed)**: Acyclic 5-layer kernel, independent `PreOs`, A/B CRC32 `OsRegistry`, `SYSTEM` local accounts, host asset staging, shared compositor with isolated `LockScreen`/`LoginScreen`/`Desktop`, and bounds-safe PE/ELF/native inspection stubs.
2. **Phase 2 — Window Management, Core Apps & Bootable Installer (Completed — Waves 1–4)**: Overlapping/resizable windows via `UI.WindowManager`, contract-isolated built-in apps (`Settings`, `File Explorer` with actions/preview & protected system files, `System Monitor`, `PowerShell 7`, Desktop-only Live `Install Yggdrasil OS` wizard), Windows 10-style 4-partition GPT layout with Limine BIOS/UEFI standalone bootloader, centralized `.metaDisk` drive-letter persistence, multi-target CLI + GUI Boot Manager, `long`-precision bilinear PNG scaling, and redesigned spacious Start Menu with 6-icon bottom bar (`Lock`, `Sign Out`, `Boot Menu`, `Return to PreOs`, `Restart`, `Shutdown`) and hover tooltips.
3. **Phase 2.5 — Shell Polish & Visual Experience (Live Backgrounds & Multi-Region Compositor Implemented; UX & Chainloading Planned)**:
   - **[macOS-Style Live Backgrounds (Lock Screen & Desktop)](./live-backgrounds.md)** *(Implemented)*: Procedural ambient scenes (`procedural.aurora`, `procedural.ocean`, `procedural.cosmos`), circadian/manifest dynamic wallpapers (`procedural.solar` + `manifest.txt`), and lightweight `YBG1` motion loops with `SettleOnUnlock` cubic ease-out deceleration, occlusion pausing, and Settings/PreOS controls.
   - **Multi-Region Damage Tracking** *(Implemented)*: Bounded `8`-region `DirtyRegionTracker` inside `SharedCompositor`.
   - **[Planned Desktop & Application UX Features](./desktop-ux-and-app-features.md)** *(Planned)*: Shared `TextEditState` (caret/selection/undo), global & per-app keyboard shortcuts (`Ctrl+C/X/V/A/Z/Y`, `Alt+Tab`, `Alt+F4`, `Win+L/D/E/I/Arrows`, `Win+V`), typed `IClipboardService`, layered right-click `IContextMenuService`, window snapping, toast notifications, and modal UAC dialog.
   - **[Per-User Data & Clipboard Encryption](./user-data-encryption.md)** *(Planned, requires Hardware CSPRNG)*: Password-derived KEK/DEK envelope encryption (`ChaCha20-Poly1305` + `HKDF-SHA256`) protecting clipboard/history, shell history, secret vault, `HKCU\`, and private user folders with Lock/SignOut zeroization and optional Recovery Key.
   - **External OS Chainloading** *(Planned)*: Extend the multi-target Boot Manager beyond preview entries to hand off boot execution to detected external Windows/Linux partitions.
4. **Phase 3 — External Execution, Ring-3 Isolation, Syscalls & ACL Enforcement (In Progress)**:
   - **Wave 1 — Sandboxed WebAssembly 1.0 (`.wasm`) Execution** *(Implemented)*: Pure managed fuel-limited VM, `ProcessManager` with PID tracking, Console + GUI syscall ABI, staged samples (`C:\Yindows\Samples\hello.wasm`, `sysinfo.wasm`, `bounce.wasm`), and launch/monitoring across PowerShell, PreOS, File Explorer, and System Monitor. See [External Execution Runtime](../current/execution-runtime.md).
   - **Wave 2+ — Hardware Ring-3 Isolation & ACLs** *(Planned)*: MMU address-space isolation, syscall dispatch tables, native ELF64/PE32+ execution, non-interactive service `SYSTEM` separation, and per-file/per-key ACLs once Cosmos Gen 3 user-mode process primitives exist.
5. **Phase 4 — Native Package Installer & Foreign-OS Sandboxes (Planned)**: Native Yggdrasil application installation with declarative manifests (`C:\Yindows\Packages\`), dependency-checked uninstallation, and sandboxed Windows/Linux compatibility prefixes (`C:\Yindows\Compat\`).

## Guiding Constraints

- **No speculative interfaces before hardware support**: Syscall numbers, virtual address-space tables, and runtime sandboxes wait until Ring-3 process primitives exist.
- **No non-journaled write amplification**: Future package tracking and compatibility overlays are designed around immutable install-time metadata and isolated directory prefixes rather than logging every runtime file read to FAT32.
