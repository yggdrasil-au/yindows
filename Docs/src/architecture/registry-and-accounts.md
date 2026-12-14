# Registry and Local Accounts

* **Status:** Architecture Contract / Phase 1
* **Scope:** `YREG01` A/B dual-file text format, legacy `timezone.txt` migration, `UserAccount` schema, and managed PBKDF2-HMAC-SHA256

Non-journaled FAT32 truncates files in place on overwrites, risking zero-byte corruption if QEMU or hardware loses power mid-write. `OsRegistry` and `AccountService` mitigate this with a dual-slot A/B generation protocol modeled after `YVolumeManager`'s dual-copy metadata pattern.

## `YREG01` Text Format

Registry hives (`C:\Yindows\Config\system.reg.{a,b}` and `accounts.reg.{a,b}`) use human-readable UTF-8 text inspectable via `PreOs` `cat`:

```text
# YREG01
version=1
sequence=42
crc32=8A1F3C9B
---
HKLM\Boot\TimeoutSeconds=int:10
HKLM\System\TimeZone=str:UTC
HKLM\System\Time\Use24HourClock=bool:false
HKLM\System\Desktop\BackgroundMode=str:Image
HKLM\System\Desktop\BackgroundColor=str:#005A9E
HKLM\System\Desktop\WallpaperPath=str:C:\Windows\Web\Wallpaper\Windows\img0.png
HKLM\System\LockScreen\BackgroundMode=str:Image
HKLM\System\LockScreen\BackgroundColor=str:#004275
HKLM\System\LockScreen\WallpaperPath=str:C:\Windows\Web\Screen\img100.png
```

Supported Phase 1 value types are `str`, `int`, and `bool`, serialized deterministically without reflection.

## A/B Atomic Save and Recovery Protocol

1. **Load**: `OsRegistryService` reads both `.a` and `.b`, verifies `# YREG01`, `version`, and the CRC32 digest computed over all payload bytes after `---\n`, and selects the valid slot with the highest `sequence`.
2. **Corrupt or Missing Fallback**: If one slot fails CRC32, the intact partner slot is used and a warning is logged to `IKernelLog`. If both slots are missing/corrupt or no writable `C:` volume exists, the service runs in volatile in-memory mode with safe defaults.
3. **Save**: Increments `sequence`, recomputes `crc32`, writes and flushes the *inactive* slot (`a -> b -> a`), leaving the previously valid slot untouched on disk until the new slot is complete.

## Legacy Timezone Migration

On first boot, if `HKLM\System\TimeZone` is absent in `OsRegistry` and `C:\System\Settings\timezone.txt` exists containing a valid catalog ID, `TimeService` imports that timezone once and persists it to `system.reg` without deleting `timezone.txt` on read error.

## Local `UserAccount` Schema and Cryptography

Each account persisted in `accounts.reg.{a,b}` stores:

| Field | Type | Notes |
| --- | --- | --- |
| `AccountId` | `string` | Deterministic GUID/UUID string |
| `Username` | `string` | Case-insensitive unique account name |
| `PrivilegeLevel` | `PrivilegeLevel` | `System`, `Admin`, or `Standard` |
| `IsInteractive` | `bool` | Whether the account can sign in at `LoginScreen` |
| `PasswordSaltHex` | `string` | 16-byte per-account salt encoded as hex |
| `PasswordHashHex` | `string` | 32-byte PBKDF2-HMAC-SHA256 digest encoded as hex |
| `Pbkdf2Iterations` | `int` | `10000` for non-empty passwords; `0` when password is empty |

### Default `SYSTEM` Policy and Hashing Rules

- If `accounts.reg` contains zero accounts, `AccountService` seeds an interactive, non-deletable `SYSTEM` account (`PrivilegeLevel.System`, `IsInteractive = true`) with an empty initial password (`Pbkdf2Iterations = 0`) until another interactive account is created.
- Accounts can be configured as interactive desktop users (`IsInteractive = true`) or non-interactive UAC/elevation-only accounts (`IsInteractive = false`, validated via `IAccountService.VerifyCredentials(...)` without appearing at `LoginScreen`). `UpdateAccount(...)` prevents disabling the last interactive login account.
- Passwords are never stored or logged in plaintext.
- Non-empty passwords use pure managed C# `ManagedSha256`, `ManagedHmacSha256`, and `ManagedPbkdf2` (`10,000` iterations) with constant-time digest comparison and zero native `System.Security.Cryptography` P/Invoke calls.
- Because bare-metal Cosmos lacks a hardware CSPRNG abstraction in Phase 1, salt generation combines `HardwareClock` UTC ticks, a monotonic counter, and username bytes as an explicit interim measure until HAL hardware RNG support is added.
