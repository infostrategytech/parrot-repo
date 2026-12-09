namespace Parrot.Mobile.AppHost;

public enum MobileSignInProblem { None, InvalidCredentials, VerificationRequired, TooManyAttempts, Offline, Unavailable, Unexpected, TwoFactorRequired, InvalidCode, ExpiredCode, FingerprintEnded }

/// <summary>Only the session lifetime reaches the UI. A real client owns any token and secure storage.</summary>
public sealed record MobileSignInResult(DateTimeOffset? ExpiresAt, MobileSignInProblem Problem = MobileSignInProblem.None,
    string? Email = null, bool? NeedsWorkspaceSetup = null);

public interface IMobileSignIn
{
    bool Available { get; }
    Task<MobileSignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken);
}

public interface IMobileDemoSignIn
{
    Task<MobileSignInResult> SignInDemoAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The second step at sign-in, when two-factor is on (the web's "Confirm it's you", 9 November 2026): the code from the
/// authenticator app finishes the sign-in that the password started. The API has no challenge yet
/// (settings-backend-requests, "Two-factor at sign-in"), so only the demo asks.
/// </summary>
public interface IMobileTwoFactorSignIn
{
    bool Available { get; }
    Task<MobileSignInResult> ConfirmAsync(string code, CancellationToken cancellationToken);
}

public sealed class UnavailableMobileTwoFactorSignIn : IMobileTwoFactorSignIn
{
    public bool Available => false;
    public Task<MobileSignInResult> ConfirmAsync(string code, CancellationToken cancellationToken) =>
        Task.FromResult(new MobileSignInResult(null, MobileSignInProblem.Unavailable));
}

/// <summary>The email a sign-in started with, carried to the two-factor step. Nothing is persisted on the device.</summary>
public sealed class MobileSignInDraft
{
    public string? Email { get; set; }
}

public sealed class UnavailableMobileSignIn : IMobileSignIn
{
    public bool Available => false;
    public Task<MobileSignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken) =>
        Task.FromResult(new MobileSignInResult(null, MobileSignInProblem.Unavailable));
}

/// <summary>Authentication state for the UI. The API session owns the actual token.</summary>
public sealed class MobileAuthSession(bool requireSignIn, TimeProvider? clock = null) : IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private MobileSignInResult? _session;
    private ITimer? _expiryTimer;
    private bool _expired;
    private bool _needsWorkspaceSetup;
    private string? _email;
    private long _signInVersion;

    public bool RequiresSignIn { get; } = requireSignIn;
    public string? Email { get { lock (_gate) return _session?.ExpiresAt > _clock.GetUtcNow() ? _email : null; } }
    public long SignInVersion { get { lock (_gate) return _signInVersion; } }
    public bool SignedIn { get { lock (_gate) return _session?.ExpiresAt > _clock.GetUtcNow(); } }
    public bool NeedsWorkspaceSetup { get { lock (_gate) return _needsWorkspaceSetup && _session?.ExpiresAt > _clock.GetUtcNow(); } }
    public bool Expired { get { lock (_gate) return _expired || (_session is not null && _session.ExpiresAt <= _clock.GetUtcNow()); } }
    public event Action? Changed;

    public bool Start(MobileSignInResult result)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (result.Problem != MobileSignInProblem.None || result.ExpiresAt is not { } expiry || expiry <= now) return false;
            _expiryTimer?.Dispose();
            _session = result;
            _email = result.Email;
            _needsWorkspaceSetup = result.NeedsWorkspaceSetup == true;
            _signInVersion++;
            _expired = false;
            _expiryTimer = _clock.CreateTimer(_ => Expire(result), null, expiry - now, Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The session was renewed (a refresh moved its end on): it now lasts until <paramref name="expiresAt"/>. Not a new
    /// sign-in, so nothing that waits on one (SignInVersion) is disturbed.
    /// </summary>
    public bool ExtendTo(DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_session is not { ExpiresAt: { } current } || current <= now || expiresAt <= current) return false;
            var extended = _session with { ExpiresAt = expiresAt };
            _expiryTimer?.Dispose();
            _session = extended;
            _expiryTimer = _clock.CreateTimer(_ => Expire(extended), null, expiresAt - now, Timeout.InfiniteTimeSpan);
        }
        return true;
    }

    public bool TryUpdateEmail(string expected, string email)
    {
        lock (_gate)
        {
            if (_session?.ExpiresAt is not { } expiry || expiry <= _clock.GetUtcNow() || !string.Equals(_email, expected, StringComparison.OrdinalIgnoreCase)) return false;
            _email = email;
        }
        Changed?.Invoke();
        return true;
    }

    public void End()
    {
        lock (_gate) { Clear(); _expired = false; }
        Changed?.Invoke();
    }

    public void CompleteWorkspaceSetup()
    {
        lock (_gate) _needsWorkspaceSetup = false;
        Changed?.Invoke();
    }

    private void Expire(MobileSignInResult session)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)) return;
            Clear();
            _expired = true;
        }
        Changed?.Invoke();
    }

    private void Clear() { _session = null; _email = null; _needsWorkspaceSetup = false; _expiryTimer?.Dispose(); _expiryTimer = null; }
    public void Dispose() { lock (_gate) Clear(); }
}
