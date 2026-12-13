#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Session;

public sealed class SessionManager : ISessionManager {
    private const string LogSource = "Session";
    private readonly IKernelLog? _log;

    public SessionManager(IKernelLog? log = null) {
        _log = log;
    }

    public SessionState State { get; private set; } = SessionState.SignedOut;
    public UserAccount? ActiveAccount { get; private set; }

    public void SignIn(UserAccount account) {
        if (account is null) {
            throw new ArgumentNullException(nameof(account));
        }

        ActiveAccount = account;
        State = SessionState.Active;
        _log?.Info(LogSource, $"Session active for '{account.Username}'.");
    }

    public void Lock() {
        if (ActiveAccount is null) {
            _log?.Warning(LogSource, "Lock() requested with no active account; remaining SignedOut.");
            State = SessionState.SignedOut;
            return;
        }

        State = SessionState.Locked;
        _log?.Info(LogSource, $"Session locked for '{ActiveAccount.Username}'.");
    }

    public void Unlock() {
        if (ActiveAccount is null) {
            _log?.Warning(LogSource, "Unlock() requested with no active account; remaining SignedOut.");
            State = SessionState.SignedOut;
            return;
        }

        State = SessionState.Active;
        _log?.Info(LogSource, $"Session unlocked for '{ActiveAccount.Username}'.");
    }

    public void SignOut() {
        string? previousUser = ActiveAccount?.Username;
        ActiveAccount = null;
        State = SessionState.SignedOut;
        if (previousUser is not null) {
            _log?.Info(LogSource, $"Signed out '{previousUser}'.");
        } else {
            _log?.Debug(LogSource, "SignOut() called while already signed out.");
        }
    }
}
