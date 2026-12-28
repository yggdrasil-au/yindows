# Per-User Data & Clipboard Encryption

> **Status:** Core Vault & Encrypted Clipboard Implemented (`UserVaultService`, `ClipboardService`, `ChaCha20Poly1305`, `HkdfSha256`); Hardware `RDRAND` CSPRNG & Disk History/HKCU Encryption Planned
>
> This document designs user-password-derived encryption for the clipboard, clipboard history, command history, credential vault, per-user Registry (`HKCU\`), and private user files. It builds on `ManagedCrypto.cs` and requires hardware CSPRNG entropy before enabling production at-rest confidentiality.

## 1. Threat Model & Ring-0 Honesty

Clearly stating what encryption protects at each architecture phase avoids false security claims:

| Threat | Before Ring-3 (Current Single Address Space) | After Phase 3 (Ring-3 MMU + Syscall Isolation) |
| --- | --- | --- |
| Offline disk / VHD / dual-boot inspection of user files, clipboard history, or `HKCU\` | **Protected** (ciphertext at rest, unreadable without user password or Recovery Key) | **Protected** |
| Cross-user separation across sessions (User A signing out, User B signing in) | **Protected** (User A's DEK & clipboard buffers are zeroized on Sign Out; User B cannot unwrap User A's vault) | **Protected** |
| Lock-screen shoulder surfing / local physical access while locked | **Protected** (clipboard sealed while locked; optional DEK eviction on Lock) | **Protected** |
| Malicious native code executing inside the same Ring-0 kernel address space | **Not Protected** (all Ring-0 code can read kernel RAM while unlocked) | **Protected** (per-process virtual address spaces + handle-gated IPC) |

## 2. Envelope Encryption Key Hierarchy (KEK / DEK Separation)

Login verification and data encryption **never** reuse the same salt or raw password hash. Instead, YggdrasilOS uses standard **envelope encryption**:

```mermaid
flowchart TD
    Pwd["User Password"] --> Auth["LoginAuthSalt -> ManagedPbkdf2 -> Login Verifier (accounts.reg)"]
    Pwd --> Kek["VaultSalt (domain-separated) -> ManagedPbkdf2 -> KEK (256-bit)"]
    Rec["Optional Recovery Key"] --> RecWrap["Wrapped DEK Copy (Recovery Slot)"]
    Kek --> KeyFile["vault.key.{a,b} (A/B crash-safe wrapped DEK)"]
    RecWrap --> KeyFile
    KeyFile --> Dek["DEK (256-bit User Master Key, RAM only)"]
    Dek --> KClip["HKDF-SHA256 ('clipboard') -> Clipboard & History"]
    Dek --> KHist["HKDF-SHA256 ('history') -> PowerShell & Input MRU"]
    Dek --> KSec["HKDF-SHA256 ('secrets') -> Credential & App Secret Vault"]
    Dek --> KHkcu["HKDF-SHA256 ('hkcu') -> Encrypted User Registry"]
    Dek --> KFile["HKDF-SHA256 ('files') -> Private User Folders"]
```

Why this separation matters:

- **Independent Auth vs. Encryption:** Compromising `accounts.reg.{a,b}` exposes only the login verifier hash, never the `KEK` or `DEK`.
- **Fast Password Changes:** Changing a user's password only re-wraps the single `256-bit DEK` inside `vault.key.{a,b}` — encrypted history, secrets, and user files do **not** need to be re-encrypted.
- **Crash-Safe Storage:** `C:\Yindows\Users\<AccountId>\vault.key.{a,b}` reuses the same A/B generation + CRC32 pattern as [Registry and Local Accounts](../architecture/registry-and-accounts.md) so mid-write power loss never destroys the wrapped key.

## 3. Pure Managed Cryptography & Entropy Prerequisite

Consistent with Cosmos Gen 3 NativeAOT rules (zero native `System.Security.Cryptography` P/Invoke dependencies):

- **KDF:** Reuse `ManagedPbkdf2` (HMAC-SHA256) with a configurable iteration target tuned to hardware speed (and domain-separated `VaultSalt` prefixed with `"yggdrasil.vault.v1|"`).
- **Subkey Derivation:** Pure managed `HKDF-SHA256` expanding the `DEK` into independent 256-bit domain keys (`"clipboard"`, `"history"`, `"secrets"`, `"hkcu"`, `"files"`).
- **Authenticated Encryption (AEAD):** Pure managed **ChaCha20-Poly1305** — fast in software on both x64 and ARM64 without AES-NI instructions, using unique 96-bit nonces and strict Associated Authenticated Data (`AAD = AccountId | Category | PathOrRecordId`) to detect tampering and prevent cross-record ciphertext swaps.
- **Hard Prerequisite — Hardware CSPRNG:** `ManagedCrypto.cs` currently mixes UTC ticks, a monotonic counter, and username bytes for interim salt generation. Real `DEK`s, nonces, and recovery keys **must wait for a HAL CSPRNG provider** (`RDRAND`/`RDSEED` on x64, `RNDR` on ARM64, or `virtio-rng` in QEMU).

## 4. Protected User-Data Scopes

| Data Scope | Storage Location | Subkey / Policy |
| --- | --- | --- |
| **Clipboard (Active)** | RAM only | Encrypted with `"clipboard"` subkey; sealed while locked; zeroized on Sign Out; `SensitiveSecret` entries auto-expire after short TTL (default `30–60 s`) |
| **Clipboard History (`Win+V`)** | RAM ring buffer + optional `clipboard.enc.{a,b}` | Bounded (`25` entries); opt-in persistence across reboots; `SensitiveSecret` entries never written to history |
| **Shell & Input History** | `C:\Yindows\Users\<AccountId>\history\ps_history.enc` (+ address/search MRU) | `"history"` subkey; encrypted before writing to FAT32; optional clear-on-signout |
| **Credential & App Secret Vault** | `C:\Yindows\Users\<AccountId>\vault\secrets.enc.{a,b}` | `"secrets"` subkey; `AAD` binds each entry to owning native `PackageId` or system component |
| **Per-User Registry (`HKCU\`)** | `C:\Yindows\Users\<AccountId>\ntuser.reg.enc.{a,b}` | `"hkcu"` subkey; A/B generation atomic updates mirroring `system.reg.{a,b}` |
| **Private User Folders** | `C:\Yindows\Users\<AccountId>\Protected\` | `"files"` subkey; chunked AEAD streaming so large files stay within bounded RAM |

## 5. Account Lifecycle & Edge Cases

- **Passwordless Accounts (including default `SYSTEM`):**
  - Persistent disk encryption is **not** derived from an empty password (which offers no confidentiality).
  - Instead, Settings displays an explicit unencrypted-profile indicator, and the in-memory clipboard uses an **ephemeral random RAM key** discarded on Lock and Sign Out.
  - Setting a password prompts to initialize `vault.key.{a,b}` and optionally generate a Recovery Key.
- **Lock vs. Sign Out Policy:**
  - **Lock:** Clipboard reads/pastes are immediately blocked. By default, the `DEK` is evicted from RAM and re-unwrapped from the user's password on unlock (configurable to keep unlocked in RAM only for fast wake when explicitly opted in).
  - **Sign Out / Shutdown / Reboot:** Always overwrites (`Array.Clear`) the `DEK`, derived subkeys, and clipboard RAM buffers before ending the session.
- **Password Change vs. Admin Reset & Recovery Key:**
  - **User self-change:** Verifies old password, unwraps `DEK`, re-wraps `DEK` with a fresh `VaultSalt` and new `KEK`. Zero data loss.
  - **Recovery Key (recommended):** At vault creation, optionally generate a 256-bit Recovery Key (displayed once as grouped hex or 24 words) wrapping a second independent slot inside `vault.key.{a,b}`.
  - **Admin force-reset without Recovery Key:** Administrator can restore sign-in access, but cannot decrypt the old `DEK`. The old vault is quarantined/archived (`vault.archived.<timestamp>/`) and a new empty vault is initialized so no silent data corruption occurs.
