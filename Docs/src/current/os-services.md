# OS Services

* **Status:** Current / Phase 3 Wave 3
* **Scope:** Layer 2B headless OS services (paths, Registry, accounts, sessions, time, assets, execution stubs)
* **Primary Source Paths:** `src/OS/Paths/`, `src/OS/Registry/`, `src/OS/Accounts/`, `src/OS/Session/`, `src/OS/Time/`, `src/OS/Assets/`, `src/OS/Execution/`

`src/OS/` implements Windows-centered operating system semantics on top of Layer 1 storage and kernel primitives, without importing `PreOs`, `UI`, or `Boot`.

## Canonical Paths (`OsPaths`)

`src/OS/Paths/OsPaths.cs` centralizes system paths:

- `C:\Windows\...` for host-extracted Windows 10 visual assets (`Fonts\segoeui.ttf`, `Web\Wallpaper\Windows\img0.png`, `Web\Screen\img100.png`, `Cursors\aero_arrow.png`, `System32\start_logo.png`)
- `C:\Yindows\Config\system.reg.a` / `.b` and `accounts.reg.a` / `.b` for OS configuration and accounts
- `C:\System\Settings\timezone.txt` for one-time legacy timezone import
- `\.yggdrasil-seed-manifest.txt` for automatic first-boot asset seeding

## Crash-Safe `OsRegistry`

`src/OS/Registry/RegistryDocument.cs` and `OsRegistryService.cs` implement `IRegistryService` using human-readable UTF-8 text files (`# YREG01`, `version`, `sequence`, `crc32`, typed `str`/`int`/`bool` entries):

- Writes alternate between `.a` and `.b` generation files so an interrupted write never destroys the last valid slot.
- On load, `OsRegistryService` validates header and CRC32 on both slots and selects the valid slot with the highest `sequence`.
- If no writable volume is mounted or both slots are invalid, `OsRegistryService` falls back to volatile in-memory defaults (`TimeoutSeconds=10`, `TimeZone=UTC`, default wallpaper/color keys) and logs a warning via `IKernelLog`.

## Local Accounts and Session State

- **Accounts (`src/OS/Accounts/`)**: `AccountService` persists `UserAccount` records (`AccountId`, `Username`, `PrivilegeLevel`, `IsInteractive`, `PasswordSaltHex`, `PasswordHashHex`, `Pbkdf2Iterations`) in `accounts.reg.a` / `.b`. If zero accounts exist, it seeds an interactive, non-deletable `SYSTEM` account with an empty initial password (`Pbkdf2Iterations = 0`). Supports toggling `Standard` / `Admin` roles and `IsInteractive` (`Login` vs. `UAC-Only` authentication-only admin accounts hidden from `LoginScreen`) via `UpdateAccount` and `VerifyCredentials`.
- **NativeAOT Cryptography (`ManagedCrypto.cs`)**: Non-empty passwords are hashed with pure managed C# `ManagedSha256`, `ManagedHmacSha256`, and `ManagedPbkdf2` (`10,000` iterations, 16-byte salt) and verified in constant time, avoiding native `System.Security.Cryptography` P/Invoke dependencies. Salt generation mixes `HardwareClock` UTC ticks, a monotonic counter, and username bytes as a documented interim mechanism until HAL hardware RNG exists.
- **Sessions (`src/OS/Session/SessionManager.cs`)**: Tracks `SessionState` (`SignedOut`, `Locked`, `Active`) and the signed-in `UserAccount?`, separating `Lock()` (keeps active user) from `SignOut()` (clears active user).

## Timezone Service (`ITimeService`)

`src/OS/Time/TimeService.cs` wraps `TimeZones` and `TimeZoneCatalog.Generated.cs` (with tick clamping to `[DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks]` to prevent underflow). Defaults to 12-hour AM/PM display and persists `HKLM\System\Time\Use24HourClock` across timezone changes (`TrySetUse24HourClock`). On first load, if `HKLM\System\TimeZone` is unset and `C:\System\Settings\timezone.txt` contains a valid catalog ID, `TimeService` imports it once into `OsRegistry`.

## Runtime Asset Seeding and Loading

- `AssetSeederService.cs` scans mounted volumes for `\.yggdrasil-seed-manifest.txt` and copies any missing assets into `C:\Windows\...`.
- `AssetService.cs` loads `segoeui.ttf` and PNG images (`<= 3840x2160`, `<= 16 MiB` ceiling) from disk, returning structured fallback results when files are missing or invalid.

## Execution Layer & Process Manager

`src/OS/Execution/` combines bounds-safe binary inspection with pure-managed sandboxed execution (see [External Execution Runtime](./execution-runtime.md)):

- `BinaryHeaderDetector.cs` (`IExecutableFormatDetector`) reads up to `4096` bytes with strict bounds checks to classify `Wasm`, `Pe32`, `Pe32Plus`, `Elf32`, `Elf64`, and `# YAPP-MANIFEST` placeholders without throwing on truncated or malformed files.
- `OsPersonalities.cs` (`WasmPersonality`, `WindowsPePersonality`, `LinuxElfPersonality`, `YggdrasilNativePersonality`, and `ExecutableDispatcher`) matches detected formats: `Wasm`, `Pe32Plus (x86-64)`, and `Elf64 (x86-64)` return `ExecutionStatus.Executed` while `Pe32`, `Elf32`, and `YggdrasilNativePersonality` remain `ExecutionStatus.NotExecutedInPhase1` stubs.
- `ProcessManager.cs` (`IProcessManager`) manages PID allocation, console/GUI launch delegation, telemetry, and termination across the WebAssembly 1.0 interpreter (`Wasm/`) and shared `X64` software sandbox (`X64/`, `Win32/`, `Linux/`).
