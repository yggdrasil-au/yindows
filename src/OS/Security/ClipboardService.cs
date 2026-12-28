#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Security;

/// <summary>
/// Encrypted in-RAM clipboard and bounded history service.
/// Encrypts every stored payload via IUserVaultService ("clipboard" HKDF subkey)
/// or an ephemeral ChaCha20-Poly1305 RAM key when no vault is active.
/// Excludes SensitiveSecret entries from history and auto-expires them via TTL.
/// </summary>
public sealed class ClipboardService : IClipboardService {
    /* :: :: Constants :: START :: */

    private const int MaxHistoryEntries = 25;
    private const int MaxPreviewChars = 48;
    private const string DomainName = "clipboard";

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private sealed class EncryptedClipItem {
        public EncryptedClipItem(
            int entryId,
            ClipboardContentKind kind,
            byte[] ciphertext,
            byte[] aad,
            bool encryptedWithVault,
            string previewText,
            DateTime createdUtc,
            DateTime? expiresUtc
        ) {
            EntryId = entryId;
            Kind = kind;
            Ciphertext = ciphertext;
            Aad = aad;
            EncryptedWithVault = encryptedWithVault;
            PreviewText = previewText;
            CreatedUtc = createdUtc;
            ExpiresUtc = expiresUtc;
        }

        public int EntryId { get; }
        public ClipboardContentKind Kind { get; }
        public byte[] Ciphertext { get; }
        public byte[] Aad { get; }
        public bool EncryptedWithVault { get; }
        public string PreviewText { get; }
        public DateTime CreatedUtc { get; }
        public DateTime? ExpiresUtc { get; }

        public void Zeroize() {
            Array.Clear(Ciphertext, 0, Ciphertext.Length);
        }
    }

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IUserVaultService? _vault;
    private readonly IEntropyProvider _entropy;
    private readonly IClock _clock;
    private readonly IKernelLog? _log;
    private readonly List<EncryptedClipItem> _history = new();

    private byte[] _ephemeralKey = new byte[ChaCha20Poly1305.KeySize];
    private EncryptedClipItem? _active;
    private int _nextEntryId = 1;
    private bool _isLocked;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public ClipboardService(
        IUserVaultService? vault,
        IEntropyProvider entropy,
        IClock clock,
        IKernelLog? log = null
    ) {
        _vault = vault;
        _entropy = entropy ?? throw new ArgumentNullException(nameof(entropy));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log;
        _entropy.FillBytes(_ephemeralKey);
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public bool IsLocked => _isLocked;
    public bool IsEncrypted => true;
    public ClipboardContentKind CurrentKind => _isLocked || _active is null ? ClipboardContentKind.Empty : _active.Kind;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IClipboardService :: START :: */

    public bool SetText(string text, bool isSensitive = false, int ttlSeconds = 45) {
        if (_isLocked || text is null) {
            return false;
        }

        byte[] plain = Encoding.UTF8.GetBytes(text);
        try {
            ClipboardContentKind kind = isSensitive ? ClipboardContentKind.SensitiveSecret : ClipboardContentKind.PlainText;
            string preview = isSensitive ? "[Sensitive Secret]" : BuildPreview(text);
            DateTime now = _clock.GetUtcNow();
            DateTime? expires = isSensitive ? now.AddSeconds(Math.Clamp(ttlSeconds, 5, 300)) : null;

            EncryptedClipItem? item = CreateEncryptedItem(kind, plain, preview, now, expires);
            if (item is null) {
                return false;
            }

            ReplaceActive(item, addToHistory: !isSensitive);
            return true;
        } finally {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    public bool TryGetText(out string text) {
        text = string.Empty;
        if (_isLocked || _active is null) {
            return false;
        }

        PurgeExpired(_clock.GetUtcNow());
        if (_active is null || (_active.Kind != ClipboardContentKind.PlainText && _active.Kind != ClipboardContentKind.SensitiveSecret)) {
            return false;
        }

        if (!TryDecryptItem(_active, out byte[] plain)) {
            return false;
        }

        try {
            text = Encoding.UTF8.GetString(plain);
            return true;
        } finally {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    public bool SetFiles(IReadOnlyList<string> paths, bool isMove) {
        if (_isLocked || paths is null || paths.Count == 0) {
            return false;
        }

        StringBuilderEx payload = new();
        payload.Append(isMove ? "M|" : "C|");
        int validCount = 0;
        for (int i = 0; i < paths.Count; i++) {
            string p = paths[i];
            if (string.IsNullOrWhiteSpace(p)) {
                continue;
            }
            if (validCount > 0) {
                payload.Append("\n");
            }
            payload.Append(p.Trim());
            validCount++;
        }
        if (validCount == 0) {
            return false;
        }

        byte[] plain = Encoding.UTF8.GetBytes(payload.ToString());
        try {
            string label = validCount == 1 ? paths[0] : $"{validCount} item(s)";
            string preview = isMove ? $"Cut: {BuildPreview(label)}" : $"Copy: {BuildPreview(label)}";
            EncryptedClipItem? item = CreateEncryptedItem(
                ClipboardContentKind.FileDropList,
                plain,
                preview,
                _clock.GetUtcNow(),
                null
            );
            if (item is null) {
                return false;
            }

            ReplaceActive(item, addToHistory: true);
            return true;
        } finally {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    public bool TryGetFiles(out ClipboardFileDrop? files) {
        files = null;
        if (_isLocked || _active is null || _active.Kind != ClipboardContentKind.FileDropList) {
            return false;
        }

        if (!TryDecryptItem(_active, out byte[] plain)) {
            return false;
        }

        try {
            string decoded = Encoding.UTF8.GetString(plain);
            if (decoded.Length < 3 || decoded[1] != '|') {
                return false;
            }
            bool isMove = decoded[0] == 'M';
            string[] paths = decoded.Substring(2).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length == 0) {
                return false;
            }
            files = new ClipboardFileDrop(paths, isMove);
            return true;
        } finally {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    public IReadOnlyList<ClipboardEntrySummary> GetHistory(int maxCount = 20) {
        if (_isLocked || maxCount <= 0) {
            return Array.Empty<ClipboardEntrySummary>();
        }

        int count = Math.Min(maxCount, _history.Count);
        ClipboardEntrySummary[] result = new ClipboardEntrySummary[count];
        for (int i = 0; i < count; i++) {
            EncryptedClipItem item = _history[_history.Count - 1 - i];
            result[i] = new ClipboardEntrySummary(
                item.EntryId,
                item.Kind,
                item.PreviewText,
                item.CreatedUtc,
                IsEncrypted: true,
                IsSensitive: item.Kind == ClipboardContentKind.SensitiveSecret
            );
        }
        return result;
    }

    public bool RestoreHistoryEntry(int entryId) {
        if (_isLocked) {
            return false;
        }

        for (int i = 0; i < _history.Count; i++) {
            if (_history[i].EntryId == entryId) {
                _active = _history[i];
                return true;
            }
        }
        return false;
    }

    public void Clear() {
        _active?.Zeroize();
        _active = null;
        for (int i = 0; i < _history.Count; i++) {
            _history[i].Zeroize();
        }
        _history.Clear();
    }

    public void PurgeExpired(DateTime utcNow) {
        if (_active is not null && _active.ExpiresUtc.HasValue && utcNow >= _active.ExpiresUtc.Value) {
            _active.Zeroize();
            _active = null;
            _log?.Debug("Clipboard", "Expired sensitive clipboard entry zeroized.");
        }
    }

    public void SetLocked(bool locked) {
        _isLocked = locked;
        if (locked) {
            PurgeExpired(_clock.GetUtcNow());
        }
    }

    public void OnSignOut() {
        Clear();
        Array.Clear(_ephemeralKey, 0, _ephemeralKey.Length);
        _entropy.FillBytes(_ephemeralKey);
        _isLocked = false;
        _log?.Info("Clipboard", "Clipboard buffers and ephemeral key zeroized on sign-out.");
    }

    /* :: :: IClipboardService :: END :: */
    // //
    /* :: :: Encryption Helpers :: START :: */

    private EncryptedClipItem? CreateEncryptedItem(
        ClipboardContentKind kind,
        byte[] plaintext,
        string previewText,
        DateTime createdUtc,
        DateTime? expiresUtc
    ) {
        int id = _nextEntryId++;
        byte[] aad = Encoding.UTF8.GetBytes($"clip|{id}|{(int)kind}");

        if (_vault is not null && _vault.Status.IsUnlocked && _vault.TryEncrypt(DomainName, plaintext, aad, out byte[] vaultCt)) {
            return new EncryptedClipItem(id, kind, vaultCt, aad, encryptedWithVault: true, previewText, createdUtc, expiresUtc);
        }

        byte[] nonce = new byte[ChaCha20Poly1305.NonceSize];
        byte[] ct = new byte[ChaCha20Poly1305.NonceSize + ChaCha20Poly1305.TagSize + plaintext.Length];
        try {
            _entropy.FillBytes(nonce);
            Array.Copy(nonce, 0, ct, 0, ChaCha20Poly1305.NonceSize);
            ChaCha20Poly1305.Encrypt(
                _ephemeralKey,
                nonce,
                plaintext,
                aad,
                ct.AsSpan(ChaCha20Poly1305.NonceSize, plaintext.Length),
                ct.AsSpan(ChaCha20Poly1305.NonceSize + plaintext.Length, ChaCha20Poly1305.TagSize)
            );
            return new EncryptedClipItem(id, kind, ct, aad, encryptedWithVault: false, previewText, createdUtc, expiresUtc);
        } finally {
            Array.Clear(nonce, 0, nonce.Length);
        }
    }

    private bool TryDecryptItem(EncryptedClipItem item, out byte[] plaintext) {
        if (item.EncryptedWithVault) {
            if (_vault is null || !_vault.Status.IsUnlocked) {
                plaintext = Array.Empty<byte>();
                return false;
            }
            return _vault.TryDecrypt(DomainName, item.Ciphertext, item.Aad, out plaintext);
        }

        int overhead = ChaCha20Poly1305.NonceSize + ChaCha20Poly1305.TagSize;
        if (item.Ciphertext.Length < overhead) {
            plaintext = Array.Empty<byte>();
            return false;
        }
        int payloadLen = item.Ciphertext.Length - overhead;
        plaintext = new byte[payloadLen];
        bool ok = ChaCha20Poly1305.TryDecrypt(
            _ephemeralKey,
            item.Ciphertext.AsSpan(0, ChaCha20Poly1305.NonceSize),
            item.Ciphertext.AsSpan(ChaCha20Poly1305.NonceSize, payloadLen),
            item.Aad,
            item.Ciphertext.AsSpan(ChaCha20Poly1305.NonceSize + payloadLen, ChaCha20Poly1305.TagSize),
            plaintext
        );
        if (!ok) {
            Array.Clear(plaintext, 0, plaintext.Length);
            plaintext = Array.Empty<byte>();
        }
        return ok;
    }

    private void ReplaceActive(EncryptedClipItem item, bool addToHistory) {
        if (_active is not null && !IsInHistory(_active)) {
            _active.Zeroize();
        }
        _active = item;
        if (!addToHistory) {
            return;
        }
        _history.Add(item);
        while (_history.Count > MaxHistoryEntries) {
            EncryptedClipItem evicted = _history[0];
            _history.RemoveAt(0);
            if (!ReferenceEquals(evicted, _active)) {
                evicted.Zeroize();
            }
        }
    }

    private bool IsInHistory(EncryptedClipItem candidate) {
        for (int i = 0; i < _history.Count; i++) {
            if (ReferenceEquals(_history[i], candidate)) {
                return true;
            }
        }
        return false;
    }

    private static string BuildPreview(string text) {
        string clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length <= MaxPreviewChars) {
            return clean;
        }
        return clean.Substring(0, MaxPreviewChars - 3) + "...";
    }

    private sealed class StringBuilderEx {
        private readonly System.Text.StringBuilder _sb = new();
        public void Append(string value) => _sb.Append(value);
        public override string ToString() => _sb.ToString();
    }

    /* :: :: Encryption Helpers :: END :: */
}
