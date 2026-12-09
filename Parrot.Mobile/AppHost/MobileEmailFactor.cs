namespace Parrot.Mobile.AppHost;

public sealed record MobileAuthenticatorSetup(string ManualKey, string ProvisioningUri);
public enum MobileFactorErrorField { General, Password, Code }
public sealed record MobileRecoveryCodesResult(IReadOnlyList<string> Codes, string? Error = null, MobileFactorErrorField Field = MobileFactorErrorField.General);

/// <summary>Account-scoped management. Unknown/unavailable is distinct from protection being off.</summary>
public interface IMobileEmailFactor
{
    bool CanManage { get; }
    bool Enabled { get; }
    bool AppEnabled { get; }
    int RecoveryCodesRemaining { get; }
    /// <summary>Replace the entire set after reauthentication. App enabled: require a fresh app or unused recovery code.
    /// Old codes stop working only on confirmed success. Never return existing plaintext codes.</summary>
    Task<MobileRecoveryCodesResult> ReplaceRecoveryCodesAsync(string password, string proof, CancellationToken token);
    Task<(string? Error, MobileAuthenticatorSetup? Setup)> BeginAppAsync(string password, CancellationToken token);
    Task<(string? Error, IReadOnlyList<string> Codes)> EnableAppAsync(string code, CancellationToken token);
    Task<string?> RemoveAppAsync(string password, string proof, CancellationToken token);
    Task<string?> BeginAsync(string password, CancellationToken token);
    Task<string?> ResendSetupAsync(CancellationToken token);
    Task<(string? Error, IReadOnlyList<string> Codes)> EnableAsync(string code, CancellationToken token);
    Task<string?> DisableAsync(string password, CancellationToken token);
    void CancelSetup();
    /// <summary>False for an account made with Google or Facebook, which has no password: the emailed code alone
    /// turns two-factor on, and an emailed code of its own turns it off. Known after <see cref="LoadAsync"/>.</summary>
    bool NeedsPassword => true;
    /// <summary>Reads what the page needs to know before it asks for anything (whether the account has a password).</summary>
    Task LoadAsync(CancellationToken token) => Task.CompletedTask;
    /// <summary>No password: emails the code that turns two-factor off. Again for a new code.</summary>
    Task<string?> BeginDisableAsync(CancellationToken token) => Task.FromResult<string?>("Enter your password to turn it off.");
    /// <summary>No password: turns two-factor off with the code <see cref="BeginDisableAsync"/> emailed.</summary>
    Task<string?> DisableWithCodeAsync(string code, CancellationToken token) => Task.FromResult<string?>("Enter your password to turn it off.");
}

/// <summary>Account-bound login challenge with email/app choices, issued after the first sign-in step succeeds.</summary>
public interface IMobileEmailChallenge
{
    bool HasOwnerChallenge { get; }
    bool IsEmailChallenge { get; }
    bool CanSwitchMethod { get; }
    Task<string?> SwitchMethodAsync(CancellationToken token);
    Task<string?> ResendLoginAsync(CancellationToken token);
}
public interface IMobilePreviewFactorHints
{
    string? SetupHint { get; }
    string? LoginHint { get; }
}
