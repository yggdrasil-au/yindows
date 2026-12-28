#nullable enable
using System;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Security;

/// <summary>
/// Per-user KEK/DEK envelope encryption vault.
/// Domain-separates vault KEK derivation from login auth hashes, persists wrapped DEKs
/// in A/B crash-safe # YVLT01 files, uses ephemeral RAM keys for passwordless accounts,
/// and zeroizes key material on Lock / Sign Out.
/// </summary>
public sealed class UserVaultService : IUserVaultService {
    /* :: :: Constants :: START :: */

    private const string LogSource = "UserVault";
    private const string VaultHeader = "# YVLT01";
    private const string SaltDomainPrefix = "yggdrasil.vault.v1|";
    private const int DekSizeBytes = 32;
    private const int VaultSaltSizeBytes = 16;
    private const int EnvelopeOverheadBytes = ChaCha20Poly1305.NonceSize + ChaCha20Poly1305.TagSize;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly IEntropyProvider _entropy;
    private readonly IKernelLog? _log;

    private byte[]? _dek;
    private string _activeAccountId = string.Empty;
    private string _activeUsername = string.Empty;
    private bool _isPasswordProtected;
    private ulong _sequence;
    private int _activeSlot = -1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public UserVaultService(
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        IEntropyProvider entropy,
        IKernelLog? log = null
    ) {
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _entropy = entropy ?? throw new ArgumentNullException(nameof(entropy));
        _log = log;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public UserVaultStatus Status => new(
        IsUnlocked: _dek is not null,
        IsPasswordProtected: _isPasswordProtected,
        IsHardwareEntropyBacked: _entropy.IsHardwareBacked,
        AccountId: _activeAccountId,
        Username: _activeUsername
    );

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Session Lifecycle :: START :: */

    public bool UnlockForSession(UserAccount account, string? password, out string message) {
        if (account is null) {
            message = "Account is required.";
            return false;
        }

        ClearSession();
        _activeAccountId = account.AccountId;
        _activeUsername = account.Username;
        _entropy.StirEntropy(unchecked((ulong)account.Username.GetHashCode()));

        if (!account.HasPassword || string.IsNullOrEmpty(password)) {
            byte[] ephemeral = new byte[DekSizeBytes];
            _entropy.FillBytes(ephemeral);
            _dek = ephemeral;
            _isPasswordProtected = false;
            message = "Opened ephemeral RAM vault (account has no password).";
            _log?.Info(LogSource, $"Opened ephemeral RAM vault for passwordless account '{account.Username}'.");
            return true;
        }

        if (TryLoadAndUnwrapDek(account.AccountId, password, out byte[]? loadedDek) && loadedDek is not null) {
            _dek = loadedDek;
            _isPasswordProtected = true;
            message = "Unlocked password-protected user vault.";
            _log?.Info(LogSource, $"Unlocked persistent vault for '{account.Username}'.");
            return true;
        }

        // First unlock for a password-protected account (or missing/corrupt vault file): create a fresh DEK.
        byte[] newDek = new byte[DekSizeBytes];
        _entropy.FillBytes(newDek);
        _dek = newDek;
        _isPasswordProtected = true;
        if (TryWrapAndSaveDek(account.AccountId, password, newDek)) {
            message = "Initialized and unlocked password-protected user vault.";
            _log?.Info(LogSource, $"Initialized persistent vault for '{account.Username}'.");
        } else {
            message = "Unlocked user vault in RAM (disk persistence unavailable).";
            _log?.Warning(LogSource, $"Vault initialized in RAM only for '{account.Username}'.");
        }
        return true;
    }

    public void LockSession() {
        if (_dek is not null) {
            Array.Clear(_dek, 0, _dek.Length);
            _dek = null;
        }
        _log?.Info(LogSource, $"Locked vault for '{_activeUsername}' (key material zeroized).");
    }

    public void ClearSession() {
        if (_dek is not null) {
            Array.Clear(_dek, 0, _dek.Length);
            _dek = null;
        }
        _activeAccountId = string.Empty;
        _activeUsername = string.Empty;
        _isPasswordProtected = false;
        _sequence = 0;
        _activeSlot = -1;
    }

    public bool TryRewrapOnPasswordChange(
        UserAccount account,
        string? oldPassword,
        string? newPassword,
        out string message
    ) {
        if (account is null) {
            message = "Account is required.";
            return false;
        }

        if (string.IsNullOrEmpty(newPassword)) {
            // Transitioning to passwordless: keep ephemeral RAM key only.
            if (_dek is not null && string.Equals(_activeAccountId, account.AccountId, StringComparison.OrdinalIgnoreCase)) {
                _isPasswordProtected = false;
            }
            message = "Password cleared; persistent vault wrapping disabled until a password is set.";
            return true;
        }

        byte[]? dekToWrap = null;
        bool ownTemp = false;

        if (_dek is not null && string.Equals(_activeAccountId, account.AccountId, StringComparison.OrdinalIgnoreCase)) {
            dekToWrap = _dek;
        } else if (!string.IsNullOrEmpty(oldPassword)
            && TryLoadAndUnwrapDek(account.AccountId, oldPassword, out byte[]? unwrapped)
            && unwrapped is not null) {
            dekToWrap = unwrapped;
            ownTemp = true;
        } else {
            dekToWrap = new byte[DekSizeBytes];
            _entropy.FillBytes(dekToWrap);
            ownTemp = true;
        }

        bool saved = TryWrapAndSaveDek(account.AccountId, newPassword, dekToWrap);
        if (ownTemp) {
            if (string.Equals(_activeAccountId, account.AccountId, StringComparison.OrdinalIgnoreCase)) {
                if (_dek is not null) {
                    Array.Clear(_dek, 0, _dek.Length);
                }
                _dek = dekToWrap;
                _isPasswordProtected = true;
            } else {
                Array.Clear(dekToWrap, 0, dekToWrap.Length);
            }
        } else {
            _isPasswordProtected = true;
        }

        message = saved
            ? "Re-wrapped user vault key with updated password."
            : "Updated vault key in RAM (disk persistence unavailable).";
        return saved;
    }

    /* :: :: Session Lifecycle :: END :: */
    // //
    /* :: :: Encrypt / Decrypt :: START :: */

    public bool TryEncrypt(string domain, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad, out byte[] ciphertext) {
        ciphertext = Array.Empty<byte>();
        if (_dek is null || string.IsNullOrWhiteSpace(domain)) {
            return false;
        }

        byte[] subkey = DeriveSubkey(_dek, domain);
        byte[] nonce = new byte[ChaCha20Poly1305.NonceSize];
        byte[] output = new byte[EnvelopeOverheadBytes + plaintext.Length];
        try {
            _entropy.FillBytes(nonce);
            Array.Copy(nonce, 0, output, 0, ChaCha20Poly1305.NonceSize);

            Span<byte> ctSpan = output.AsSpan(ChaCha20Poly1305.NonceSize, plaintext.Length);
            Span<byte> tagSpan = output.AsSpan(ChaCha20Poly1305.NonceSize + plaintext.Length, ChaCha20Poly1305.TagSize);
            ChaCha20Poly1305.Encrypt(subkey, nonce, plaintext, aad, ctSpan, tagSpan);
            ciphertext = output;
            return true;
        } finally {
            Array.Clear(subkey, 0, subkey.Length);
            Array.Clear(nonce, 0, nonce.Length);
        }
    }

    public bool TryDecrypt(string domain, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> aad, out byte[] plaintext) {
        plaintext = Array.Empty<byte>();
        if (_dek is null || string.IsNullOrWhiteSpace(domain) || ciphertext.Length < EnvelopeOverheadBytes) {
            return false;
        }

        byte[] subkey = DeriveSubkey(_dek, domain);
        int payloadLen = ciphertext.Length - EnvelopeOverheadBytes;
        byte[] output = new byte[payloadLen];
        try {
            ReadOnlySpan<byte> nonce = ciphertext.Slice(0, ChaCha20Poly1305.NonceSize);
            ReadOnlySpan<byte> ctSpan = ciphertext.Slice(ChaCha20Poly1305.NonceSize, payloadLen);
            ReadOnlySpan<byte> tagSpan = ciphertext.Slice(ChaCha20Poly1305.NonceSize + payloadLen, ChaCha20Poly1305.TagSize);
            if (!ChaCha20Poly1305.TryDecrypt(subkey, nonce, ctSpan, aad, tagSpan, output)) {
                Array.Clear(output, 0, output.Length);
                return false;
            }
            plaintext = output;
            return true;
        } finally {
            Array.Clear(subkey, 0, subkey.Length);
        }
    }

    /* :: :: Encrypt / Decrypt :: END :: */
    // //
    /* :: :: Persistence Helpers :: START :: */

    private static byte[] DeriveSubkey(byte[] dek, string domain) {
        byte[] info = Encoding.UTF8.GetBytes(domain.Trim().ToLowerInvariant());
        return HkdfSha256.Expand(dek, info, DekSizeBytes);
    }

    private static byte[] DeriveKek(string password, ReadOnlySpan<byte> vaultSalt) {
        byte[] prefix = Encoding.UTF8.GetBytes(SaltDomainPrefix);
        byte[] domainSalt = new byte[prefix.Length + vaultSalt.Length];
        Array.Copy(prefix, 0, domainSalt, 0, prefix.Length);
        vaultSalt.CopyTo(domainSalt.AsSpan(prefix.Length));
        try {
            return ManagedPbkdf2.DeriveKey(password, domainSalt, ManagedPbkdf2.DefaultIterations, DekSizeBytes);
        } finally {
            Array.Clear(domainSalt, 0, domainSalt.Length);
        }
    }

    private bool TryLoadAndUnwrapDek(string accountId, string password, out byte[]? dek) {
        dek = null;
        if (!_volumeService.HasSystemVolume) {
            return false;
        }

        string userDir = GetUserVaultDir(accountId);
        string slotA = userDir + @"\vault.key.a";
        string slotB = userDir + @"\vault.key.b";

        bool okA = TryReadVaultFile(slotA, out ulong seqA, out byte[]? saltA, out byte[]? wrappedA);
        bool okB = TryReadVaultFile(slotB, out ulong seqB, out byte[]? saltB, out byte[]? wrappedB);

        if (!okA && !okB) {
            return false;
        }

        byte[] salt;
        byte[] wrapped;
        if (okA && (!okB || seqA >= seqB)) {
            salt = saltA!;
            wrapped = wrappedA!;
            _sequence = seqA;
            _activeSlot = 0;
        } else {
            salt = saltB!;
            wrapped = wrappedB!;
            _sequence = seqB;
            _activeSlot = 1;
        }

        if (wrapped.Length != EnvelopeOverheadBytes + DekSizeBytes) {
            return false;
        }

        byte[] kek = DeriveKek(password, salt);
        byte[] aad = Encoding.UTF8.GetBytes($"vault|{accountId}");
        byte[] unwrapped = new byte[DekSizeBytes];
        try {
            ReadOnlySpan<byte> nonce = wrapped.AsSpan(0, ChaCha20Poly1305.NonceSize);
            ReadOnlySpan<byte> ct = wrapped.AsSpan(ChaCha20Poly1305.NonceSize, DekSizeBytes);
            ReadOnlySpan<byte> tag = wrapped.AsSpan(ChaCha20Poly1305.NonceSize + DekSizeBytes, ChaCha20Poly1305.TagSize);
            if (!ChaCha20Poly1305.TryDecrypt(kek, nonce, ct, aad, tag, unwrapped)) {
                Array.Clear(unwrapped, 0, unwrapped.Length);
                return false;
            }
            dek = unwrapped;
            return true;
        } finally {
            Array.Clear(kek, 0, kek.Length);
        }
    }

    private bool TryWrapAndSaveDek(string accountId, string password, byte[] dek) {
        if (!_volumeService.HasSystemVolume || _volumeService.IsSystemVolumeReadOnly) {
            return false;
        }

        byte[] salt = new byte[VaultSaltSizeBytes];
        byte[] nonce = new byte[ChaCha20Poly1305.NonceSize];
        byte[] wrapped = new byte[EnvelopeOverheadBytes + DekSizeBytes];
        _entropy.FillBytes(salt);
        _entropy.FillBytes(nonce);

        byte[] kek = DeriveKek(password, salt);
        byte[] aad = Encoding.UTF8.GetBytes($"vault|{accountId}");
        try {
            Array.Copy(nonce, 0, wrapped, 0, ChaCha20Poly1305.NonceSize);
            Span<byte> ct = wrapped.AsSpan(ChaCha20Poly1305.NonceSize, DekSizeBytes);
            Span<byte> tag = wrapped.AsSpan(ChaCha20Poly1305.NonceSize + DekSizeBytes, ChaCha20Poly1305.TagSize);
            ChaCha20Poly1305.Encrypt(kek, nonce, dek, aad, ct, tag);
        } finally {
            Array.Clear(kek, 0, kek.Length);
            Array.Clear(nonce, 0, nonce.Length);
        }

        string userDir = GetUserVaultDir(accountId);
        int targetSlot = _activeSlot == 0 ? 1 : 0;
        string targetPath = targetSlot == 0 ? userDir + @"\vault.key.a" : userDir + @"\vault.key.b";
        ulong nextSeq = _sequence + 1;

        string payload = $"salt={ManagedCrypto.ToHex(salt)}\nwrapped={ManagedCrypto.ToHex(wrapped)}\n";
        uint crc = RegistryDocument.ComputeCrc32(Encoding.UTF8.GetBytes(payload));
        string document = $"{VaultHeader}\nversion=1\nsequence={nextSeq}\ncrc32={crc:X8}\n---\n{payload}";

        try {
            _fileSystem.EnsureDirectory(userDir);
            _fileSystem.WriteAllText(targetPath, document);
            _sequence = nextSeq;
            _activeSlot = targetSlot;
            return true;
        } catch (IOException ex) {
            _log?.Warning(LogSource, $"Failed writing vault key '{targetPath}': {ex.Message}");
            return false;
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning(LogSource, $"Access denied writing vault key '{targetPath}': {ex.Message}");
            return false;
        }
    }

    private bool TryReadVaultFile(string path, out ulong sequence, out byte[]? salt, out byte[]? wrapped) {
        sequence = 0;
        salt = null;
        wrapped = null;
        try {
            if (!_fileSystem.FileExists(path)) {
                return false;
            }
            string raw = _fileSystem.ReadAllText(path).Replace("\r\n", "\n");
            int sep = raw.IndexOf("\n---\n", StringComparison.Ordinal);
            if (sep <= 0 || !raw.StartsWith(VaultHeader + "\n", StringComparison.Ordinal)) {
                return false;
            }

            string header = raw.Substring(0, sep);
            string payload = raw.Substring(sep + 5);
            uint expectedCrc = 0;
            bool hasCrc = false;
            foreach (string line in header.Split('\n')) {
                if (line.StartsWith("sequence=", StringComparison.Ordinal)) {
                    ulong.TryParse(line.Substring(9), out sequence);
                } else if (line.StartsWith("crc32=", StringComparison.Ordinal)) {
                    hasCrc = uint.TryParse(line.Substring(6), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out expectedCrc);
                }
            }
            if (!hasCrc || RegistryDocument.ComputeCrc32(Encoding.UTF8.GetBytes(payload)) != expectedCrc) {
                return false;
            }

            string saltHex = string.Empty;
            string wrappedHex = string.Empty;
            foreach (string line in payload.Split('\n')) {
                if (line.StartsWith("salt=", StringComparison.Ordinal)) {
                    saltHex = line.Substring(5).Trim();
                } else if (line.StartsWith("wrapped=", StringComparison.Ordinal)) {
                    wrappedHex = line.Substring(8).Trim();
                }
            }

            if (!ManagedCrypto.TryFromHex(saltHex, out byte[] s) || s.Length != VaultSaltSizeBytes) {
                return false;
            }
            if (!ManagedCrypto.TryFromHex(wrappedHex, out byte[] w) || w.Length != EnvelopeOverheadBytes + DekSizeBytes) {
                return false;
            }

            salt = s;
            wrapped = w;
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private string GetUserVaultDir(string accountId) {
        string safeId = string.IsNullOrWhiteSpace(accountId) ? "default" : accountId.Trim();
        return OsPaths.RebaseToDrive($@"{OsPaths.UsersDirectory}\{safeId}", _volumeService.SystemDriveRoot);
    }

    /* :: :: Persistence Helpers :: END :: */
}
