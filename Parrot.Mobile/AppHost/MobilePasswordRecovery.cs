namespace Parrot.Mobile.AppHost;

public enum MobileChangeProblem { None, WrongCurrent, InvalidNew, Unavailable, Wait, SessionExpired, Unconfirmed }
public interface IMobilePasswordChange
{
    bool CanChange { get; }
    Task<MobileChangeProblem> ChangeAsync(string current, string password, string confirmation, CancellationToken token);
}
public sealed class UnavailableMobilePasswordChange : IMobilePasswordChange
{
    public bool CanChange => false;
    public Task<MobileChangeProblem> ChangeAsync(string current, string password, string confirmation, CancellationToken token) =>
        Task.FromResult(MobileChangeProblem.Unavailable);
}

public enum MobileRecoveryProblem { None, InvalidLink, WeakPassword, Wait, Offline, Unavailable, Unexpected }

public sealed record MobileResetLink(string UserId, string Token);

/// <summary>Request a reset without disclosing account existence. Reset validates the one-use link on the service.</summary>
public interface IMobilePasswordRecovery
{
    bool Available { get; }
    Task<MobileRecoveryProblem> RequestAsync(string email, CancellationToken cancellationToken);
    Task<MobileRecoveryProblem> ResetAsync(MobileResetLink link, string password, string confirmation, CancellationToken cancellationToken);
}

/// <summary>The local preview exposes its own sample link, never a live reset link.</summary>
public interface IMobileDemoRecovery
{
    MobileResetLink? PreviewLink { get; }
}

public sealed class UnavailableMobilePasswordRecovery : IMobilePasswordRecovery
{
    public bool Available => false;
    public Task<MobileRecoveryProblem> RequestAsync(string email, CancellationToken cancellationToken) => Task.FromResult(MobileRecoveryProblem.Unavailable);
    public Task<MobileRecoveryProblem> ResetAsync(MobileResetLink link, string password, string confirmation, CancellationToken cancellationToken) =>
        Task.FromResult(MobileRecoveryProblem.Unavailable);
}

/// <summary>Only email prefill and completion state. Never holds a password or reset link.</summary>
public sealed class MobileRecoveryDraft
{
    public string? Email { get; set; }
    public bool Completed { get; set; }
}
