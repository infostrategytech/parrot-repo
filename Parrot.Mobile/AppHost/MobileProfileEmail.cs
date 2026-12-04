namespace Parrot.Mobile.AppHost;

public enum MobileEmailChangeProblem { None, InvalidAddress, SameAddress, AddressInUse, WrongPassword, Wait, Unavailable }
public sealed record MobileEmailCodeResult(string? Error = null, bool Locked = false);

/// <summary>The server owns pending requests, verification and session updates in a live adapter.</summary>
public interface IMobileProfileEmail
{
    bool Available { get; }
    Task<string?> PendingAsync(CancellationToken token);
    Task<MobileEmailChangeProblem> StartAsync(string email, string password, CancellationToken token);
    Task<MobileEmailChangeProblem> ResendAsync(CancellationToken token);
    Task<MobileEmailCodeResult> ConfirmAsync(string code, CancellationToken token);
    Task CancelAsync(CancellationToken token);
}

public interface IMobileProfileEmailPreview { string? Code { get; } }

public sealed class UnavailableMobileProfileEmail : IMobileProfileEmail
{
    public bool Available => false;
    public Task<string?> PendingAsync(CancellationToken token) => Task.FromResult<string?>(null);
    public Task<MobileEmailChangeProblem> StartAsync(string email, string password, CancellationToken token) => Task.FromResult(MobileEmailChangeProblem.Unavailable);
    public Task<MobileEmailChangeProblem> ResendAsync(CancellationToken token) => Task.FromResult(MobileEmailChangeProblem.Unavailable);
    public Task<MobileEmailCodeResult> ConfirmAsync(string code, CancellationToken token) => Task.FromResult(new MobileEmailCodeResult("Email changes are unavailable.", true));
    public Task CancelAsync(CancellationToken token) => throw new NotSupportedException();
}
