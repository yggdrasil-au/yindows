#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;

namespace yggdrasilKernel.OS.Accounts;

public sealed class AccountService : IAccountService {
    public const string SystemUsername = "SYSTEM";
    private const string SystemAccountId = "00000000-0000-0000-0000-000000000001";
    private const string LogSource = "AccountService";
    private const int MaxUsernameLength = 32;

    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly IClock _clock;
    private readonly IKernelLog? _log;
    private readonly List<UserAccount> _accounts = new();

    private ulong _sequence;
    private int _activeSlot = -1;
    private ulong _entropyCounter;

    /* :: :: Constructors :: START :: */

    public AccountService(
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        IClock clock,
        IKernelLog? log = null
    ) {
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public bool IsVolatileFallback { get; private set; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Load & Save :: START :: */

    public bool Load() {
        _accounts.Clear();
        _sequence = 0;
        _activeSlot = -1;

        if (!_volumeService.HasSystemVolume) {
            IsVolatileFallback = true;
            EnsureDefaultSystemAccount();
            _log?.Warning(LogSource, "No system volume mounted; using volatile default SYSTEM account.");
            return false;
        }

        string? driveRoot = _volumeService.SystemDriveRoot;
        string slotAPath = OsPaths.RebaseToDrive(OsPaths.AccountsRegistrySlotA, driveRoot);
        string slotBPath = OsPaths.RebaseToDrive(OsPaths.AccountsRegistrySlotB, driveRoot);

        bool slotAExists = SafeFileExists(slotAPath);
        bool slotBExists = SafeFileExists(slotBPath);

        ulong seqA = 0;
        ulong seqB = 0;
        List<UserAccount> accountsA = new();
        List<UserAccount> accountsB = new();
        bool slotAValid = slotAExists && TryLoadSlot(slotAPath, "A", out seqA, out accountsA);
        bool slotBValid = slotBExists && TryLoadSlot(slotBPath, "B", out seqB, out accountsB);

        if (slotAValid && slotBValid) {
            if (seqB > seqA) {
                ApplyLoadedAccounts(accountsB, seqB, 1);
            } else {
                ApplyLoadedAccounts(accountsA, seqA, 0);
            }
            EnsureDefaultSystemAccount();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded account store slot {(_activeSlot == 0 ? "A" : "B")} ({_accounts.Count} account(s)).");
            return true;
        }

        if (slotAValid) {
            if (slotBExists) {
                _log?.Warning(LogSource, "Account slot B failed validation; recovered from slot A.");
            }
            ApplyLoadedAccounts(accountsA, seqA, 0);
            EnsureDefaultSystemAccount();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded account store slot A ({_accounts.Count} account(s)).");
            return true;
        }

        if (slotBValid) {
            if (slotAExists) {
                _log?.Warning(LogSource, "Account slot A failed validation; recovered from slot B.");
            }
            ApplyLoadedAccounts(accountsB, seqB, 1);
            EnsureDefaultSystemAccount();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded account store slot B ({_accounts.Count} account(s)).");
            return true;
        }

        EnsureDefaultSystemAccount();

        if (slotAExists || slotBExists) {
            _log?.Warning(LogSource, "Both account store slots failed CRC32; falling back to default SYSTEM account.");
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            return false;
        }

        if (_volumeService.IsSystemVolumeReadOnly) {
            IsVolatileFallback = true;
            _log?.Warning(LogSource, "System volume is read-only; running accounts in volatile mode.");
            return false;
        }

        IsVolatileFallback = false;
        _log?.Info(LogSource, "No existing account store found; seeding default SYSTEM account.");
        return Save();
    }

    public bool Save() {
        if (!_volumeService.HasSystemVolume || _volumeService.IsSystemVolumeReadOnly) {
            IsVolatileFallback = true;
            _log?.Warning(LogSource, "Skipped account Save(): no writable system volume.");
            return false;
        }

        string? driveRoot = _volumeService.SystemDriveRoot;
        string configDir = OsPaths.RebaseToDrive(OsPaths.ConfigDirectory, driveRoot);
        string slotAPath = OsPaths.RebaseToDrive(OsPaths.AccountsRegistrySlotA, driveRoot);
        string slotBPath = OsPaths.RebaseToDrive(OsPaths.AccountsRegistrySlotB, driveRoot);

        int targetSlot = _activeSlot == 0 ? 1 : 0;
        string targetPath = targetSlot == 0 ? slotAPath : slotBPath;
        ulong nextSequence = _sequence + 1;

        try {
            _fileSystem.EnsureDirectory(configDir);
            string serialized = AccountStoreSerializer.Serialize(nextSequence, _accounts);
            _fileSystem.WriteAllText(targetPath, serialized);
            _sequence = nextSequence;
            _activeSlot = targetSlot;
            IsVolatileFallback = false;
            _log?.Debug(LogSource, $"Saved account store to slot {(targetSlot == 0 ? "A" : "B")} (sequence={_sequence}).");
            return true;
        } catch (IOException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Failed to write account slot {(targetSlot == 0 ? "A" : "B")}: {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Access denied writing account slot {(targetSlot == 0 ? "A" : "B")}: {exception.Message}");
            return false;
        } catch (NotSupportedException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Unsupported filesystem operation writing accounts: {exception.Message}");
            return false;
        }
    }

    /* :: :: Load & Save :: END :: */
    // //
    /* :: :: Queries & Auth :: START :: */

    public IReadOnlyList<UserAccount> ListAccounts() {
        return _accounts.ToArray();
    }

    public UserAccount? FindByUsername(string username) {
        if (string.IsNullOrWhiteSpace(username)) {
            return null;
        }

        string normalized = username.Trim();
        for (int index = 0; index < _accounts.Count; index++) {
            if (string.Equals(_accounts[index].Username, normalized, StringComparison.OrdinalIgnoreCase)) {
                return _accounts[index];
            }
        }
        return null;
    }

    public UserAccount GetDefaultAccount() {
        UserAccount? system = FindByUsername(SystemUsername);
        if (system is not null) {
            return system;
        }

        for (int index = 0; index < _accounts.Count; index++) {
            if (_accounts[index].IsInteractive) {
                return _accounts[index];
            }
        }

        if (_accounts.Count > 0) {
            return _accounts[0];
        }

        EnsureDefaultSystemAccount();
        return _accounts[0];
    }

    public AuthResult Authenticate(string username, string? password) {
        UserAccount? account = FindByUsername(username);
        if (account is null) {
            _log?.Warning(LogSource, $"Authentication failed: unknown user '{username}'.");
            return new AuthResult(false, null, "Account not found.");
        }

        if (!account.IsInteractive) {
            _log?.Warning(LogSource, $"Authentication denied for non-interactive user '{account.Username}'.");
            return new AuthResult(false, null, "Account is not enabled for interactive sign-in.");
        }

        if (!VerifyAccountPassword(account, password, out string error)) {
            return new AuthResult(false, null, error);
        }

        _log?.Info(LogSource, $"Authenticated user '{account.Username}'.");
        return new AuthResult(true, account, "Signed in.");
    }

    public bool VerifyCredentials(
        string username,
        string? password,
        out UserAccount? account,
        out string error
    ) {
        account = FindByUsername(username);
        if (account is null) {
            _log?.Warning(LogSource, $"Credential verification failed: unknown user '{username}'.");
            error = "Account not found.";
            return false;
        }

        if (!VerifyAccountPassword(account, password, out error)) {
            account = null;
            return false;
        }

        error = string.Empty;
        return true;
    }

    private bool VerifyAccountPassword(UserAccount account, string? password, out string error) {
        if (!account.HasPassword) {
            if (!string.IsNullOrEmpty(password)) {
                _log?.Warning(LogSource, $"Authentication failed for '{account.Username}': unexpected password supplied.");
                error = "Invalid username or password.";
                return false;
            }
            error = string.Empty;
            return true;
        }

        if (string.IsNullOrEmpty(password)) {
            _log?.Warning(LogSource, $"Authentication failed for '{account.Username}': password required.");
            error = "Password is required.";
            return false;
        }

        if (!ManagedCrypto.TryFromHex(account.PasswordSaltHex, out byte[] salt)
            || !ManagedCrypto.TryFromHex(account.PasswordHashHex, out byte[] expectedHash)
            || expectedHash.Length == 0) {
            _log?.Error(LogSource, $"Authentication failed for '{account.Username}': corrupt credential record.");
            error = "Account credential record is invalid.";
            return false;
        }

        byte[] actualHash = ManagedPbkdf2.DeriveKey(
            password,
            salt,
            account.Pbkdf2Iterations,
            expectedHash.Length
        );

        if (!ManagedCrypto.FixedTimeEquals(actualHash, expectedHash)) {
            _log?.Warning(LogSource, $"Authentication failed for '{account.Username}': invalid password.");
            error = "Invalid username or password.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /* :: :: Queries & Auth :: END :: */
    // //
    /* :: :: CRUD Operations :: START :: */

    public bool CreateAccount(
        string username,
        string? password,
        PrivilegeLevel privilegeLevel,
        bool isInteractive,
        out string error
    ) {
        if (!TryValidateUsername(username, out string normalizedUsername, out error)) {
            return false;
        }

        if (FindByUsername(normalizedUsername) is not null) {
            error = $"Account '{normalizedUsername}' already exists.";
            return false;
        }

        UserAccount? account = null;
        if (!TryCreateAccountRecord(
                normalizedUsername,
                password,
                privilegeLevel,
                isInteractive,
                _clock.GetUtcNow().Ticks,
                ++_entropyCounter,
                out account,
                out error) || account is null) {
            return false;
        }
        _accounts.Add(account);
        _log?.Info(LogSource, $"Created account '{normalizedUsername}' (privilege={privilegeLevel}, interactive={isInteractive}, hasPassword={account.HasPassword}).");
        error = string.Empty;
        return true;
    }

    public bool SetPassword(string username, string? newPassword, out string error) {
        if (string.IsNullOrWhiteSpace(username)) {
            error = "Username cannot be empty.";
            return false;
        }

        string normalized = username.Trim();
        int index = FindAccountIndex(normalized);
        if (index < 0) {
            error = $"Account '{normalized}' not found.";
            return false;
        }

        UserAccount existing = _accounts[index];
        CreatePasswordMaterial(
            existing.Username,
            newPassword,
            _clock.GetUtcNow().Ticks,
            ++_entropyCounter,
            out string saltHex,
            out string hashHex,
            out int iterations);

        _accounts[index] = existing with {
            PasswordSaltHex = saltHex,
            PasswordHashHex = hashHex,
            Pbkdf2Iterations = iterations,
        };
        _log?.Info(LogSource, $"Updated credentials for '{existing.Username}' (hasPassword={iterations > 0}).");
        error = string.Empty;
        return true;
    }

    public bool DeleteAccount(string username, out string error) {
        if (string.IsNullOrWhiteSpace(username)) {
            error = "Username cannot be empty.";
            return false;
        }

        string normalized = username.Trim();
        if (string.Equals(normalized, SystemUsername, StringComparison.OrdinalIgnoreCase)) {
            error = $"Cannot delete built-in '{SystemUsername}' account.";
            _log?.Warning(LogSource, $"Blocked attempt to delete '{SystemUsername}' account.");
            return false;
        }

        int index = FindAccountIndex(normalized);
        if (index < 0) {
            error = $"Account '{normalized}' not found.";
            return false;
        }

        string removedName = _accounts[index].Username;
        _accounts.RemoveAt(index);
        _log?.Info(LogSource, $"Deleted account '{removedName}'.");
        error = string.Empty;
        return true;
    }

    public bool UpdateAccount(
        string username,
        PrivilegeLevel privilegeLevel,
        bool isInteractive,
        out string error
    ) {
        if (string.IsNullOrWhiteSpace(username)) {
            error = "Username cannot be empty.";
            return false;
        }

        string normalized = username.Trim();
        int index = FindAccountIndex(normalized);
        if (index < 0) {
            error = $"Account '{normalized}' not found.";
            return false;
        }

        UserAccount existing = _accounts[index];
        if (string.Equals(existing.Username, SystemUsername, StringComparison.OrdinalIgnoreCase)
            && privilegeLevel != PrivilegeLevel.System) {
            error = $"Cannot change privilege level of built-in '{SystemUsername}' account.";
            return false;
        }

        if (existing.IsInteractive && !isInteractive) {
            int interactiveCount = 0;
            for (int i = 0; i < _accounts.Count; i++) {
                if (_accounts[i].IsInteractive) {
                    interactiveCount++;
                }
            }
            if (interactiveCount <= 1) {
                error = "At least one interactive login account must remain enabled.";
                return false;
            }
        }

        _accounts[index] = existing with {
            PrivilegeLevel = privilegeLevel,
            IsInteractive = isInteractive,
        };
        _log?.Info(LogSource, $"Updated account '{existing.Username}' (privilege={privilegeLevel}, interactive={isInteractive}).");
        error = string.Empty;
        return true;
    }

    /* :: :: CRUD Operations :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private bool SafeFileExists(string path) {
        try {
            return _fileSystem.FileExists(path);
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"File existence check failed for '{path}': {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied checking '{path}': {exception.Message}");
            return false;
        }
    }

    private bool TryLoadSlot(
        string path,
        string slotLabel,
        out ulong sequence,
        out List<UserAccount> accounts
    ) {
        sequence = 0;
        accounts = new List<UserAccount>();
        try {
            string text = _fileSystem.ReadAllText(path);
            if (!AccountStoreSerializer.TryParse(text, out sequence, out accounts, out string parseError)) {
                _log?.Warning(LogSource, $"Account slot {slotLabel} ('{path}') invalid: {parseError}");
                return false;
            }
            return true;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error reading account slot {slotLabel} ('{path}'): {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied reading account slot {slotLabel} ('{path}'): {exception.Message}");
            return false;
        }
    }

    private void ApplyLoadedAccounts(List<UserAccount> accounts, ulong sequence, int activeSlot) {
        _accounts.Clear();
        _accounts.AddRange(accounts);
        _sequence = sequence;
        _activeSlot = activeSlot;
    }

    public static UserAccount CreateDefaultSystemAccount() => new(
        SystemAccountId,
        SystemUsername,
        PrivilegeLevel.System,
        true,
        string.Empty,
        string.Empty,
        0
    );

    public static bool TryCreateAccountRecord(
        string username,
        string? password,
        PrivilegeLevel privilegeLevel,
        bool isInteractive,
        long utcTicks,
        ulong entropySeed,
        out UserAccount? account,
        out string error
    ) {
        account = null;
        if (!TryValidateUsername(username, out string normalizedUsername, out error)) {
            return false;
        }

        string accountId = GenerateDeterministicAccountId(normalizedUsername, utcTicks, entropySeed);
        CreatePasswordMaterial(
            normalizedUsername,
            password,
            utcTicks,
            entropySeed + 1,
            out string saltHex,
            out string hashHex,
            out int iterations);

        account = new UserAccount(
            accountId,
            normalizedUsername,
            privilegeLevel,
            isInteractive,
            saltHex,
            hashHex,
            iterations);
        error = string.Empty;
        return true;
    }

    public static bool TryUpdatePasswordRecord(
        UserAccount existing,
        string? newPassword,
        long utcTicks,
        ulong entropySeed,
        out UserAccount updated
    ) {
        CreatePasswordMaterial(existing.Username, newPassword, utcTicks, entropySeed, out string saltHex, out string hashHex, out int iterations);
        updated = existing with {
            PasswordSaltHex = saltHex,
            PasswordHashHex = hashHex,
            Pbkdf2Iterations = iterations,
        };
        return true;
    }

    private void EnsureDefaultSystemAccount() {
        if (FindByUsername(SystemUsername) is not null) {
            return;
        }

        _accounts.Insert(0, CreateDefaultSystemAccount());
    }

    private int FindAccountIndex(string username) {
        for (int index = 0; index < _accounts.Count; index++) {
            if (string.Equals(_accounts[index].Username, username, StringComparison.OrdinalIgnoreCase)) {
                return index;
            }
        }
        return -1;
    }

    private static bool TryValidateUsername(string? username, out string normalized, out string error) {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(username)) {
            error = "Username cannot be empty.";
            return false;
        }

        string candidate = username.Trim();
        if (candidate.Length > MaxUsernameLength) {
            error = $"Username cannot exceed {MaxUsernameLength} characters.";
            return false;
        }

        for (int index = 0; index < candidate.Length; index++) {
            char ch = candidate[index];
            if (char.IsControl(ch) || ch == '|' || ch == '/' || ch == '\\') {
                error = "Username contains invalid characters.";
                return false;
            }
        }

        normalized = candidate;
        error = string.Empty;
        return true;
    }

    private static void CreatePasswordMaterial(
        string username,
        string? password,
        long utcTicks,
        ulong entropySeed,
        out string saltHex,
        out string hashHex,
        out int iterations
    ) {
        if (string.IsNullOrEmpty(password)) {
            saltHex = string.Empty;
            hashHex = string.Empty;
            iterations = 0;
            return;
        }

        byte[] salt = GenerateSaltBytes(username, utcTicks, entropySeed);
        byte[] hash = ManagedPbkdf2.DeriveKey(password, salt, ManagedPbkdf2.DefaultIterations, ManagedPbkdf2.DerivedKeySizeBytes);
        saltHex = ManagedCrypto.ToHex(salt);
        hashHex = ManagedCrypto.ToHex(hash);
        iterations = ManagedPbkdf2.DefaultIterations;
    }

    // Interim bare-metal entropy source mixing RTC ticks, monotonic counter, and username bytes
    // until Cosmos HAL exposes a hardware RNG abstraction.
    private static byte[] GenerateSaltBytes(string context, long utcTicks, ulong entropySeed) {
        string seed = $"{utcTicks.ToString(CultureInfo.InvariantCulture)}:{entropySeed.ToString(CultureInfo.InvariantCulture)}:{context}";
        byte[] digest = ManagedSha256.ComputeHash(Encoding.UTF8.GetBytes(seed));
        byte[] salt = new byte[ManagedPbkdf2.SaltSizeBytes];
        Array.Copy(digest, 0, salt, 0, ManagedPbkdf2.SaltSizeBytes);
        return salt;
    }

    private static string GenerateDeterministicAccountId(string username, long utcTicks, ulong entropySeed) {
        byte[] bytes = GenerateSaltBytes("acct-id:" + username, utcTicks, entropySeed);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        string hex = ManagedCrypto.ToHex(bytes);
        return $"{hex.Substring(0, 8)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}-{hex.Substring(16, 4)}-{hex.Substring(20, 12)}";
    }

    /* :: :: Helpers :: END :: */
}
