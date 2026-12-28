#nullable enable
using System;

namespace yggdrasilKernel.Contracts.OS;

public sealed record UserVaultStatus(
    bool IsUnlocked,
    bool IsPasswordProtected,
    bool IsHardwareEntropyBacked,
    string AccountId,
    string Username
);

public interface IUserVaultService {
    UserVaultStatus Status { get; }
    bool UnlockForSession(UserAccount account, string? password, out string message);
    void LockSession();
    void ClearSession();
    bool TryRewrapOnPasswordChange(UserAccount account, string? oldPassword, string? newPassword, out string message);
    bool TryEncrypt(string domain, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad, out byte[] ciphertext);
    bool TryDecrypt(string domain, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> aad, out byte[] plaintext);
}
