using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>The person who last logged in on this phone, kept so the next log-in starts from them: their name, email and
/// picture, and whether their fingerprint logs them in. Never a password or a token.</summary>
public sealed record MobileReturningAccount(string Email, string? Name = null, string? UserId = null, string? ImageUrl = null,
    bool Fingerprint = false, bool FingerprintOffered = false)
{
    public string FirstName => Name?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}

/// <summary>Where the phone keeps small things between launches: the phone's preferences in the app, memory in the browser
/// preview.</summary>
public interface IMobileDeviceMemory
{
    string? Get(string key);
    void Set(string key, string? value);
}

public sealed class InMemoryDeviceMemory : IMobileDeviceMemory
{
    private readonly Dictionary<string, string> _values = [];
    public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;
    public void Set(string key, string? value) { if (value is null) _values.Remove(key); else _values[key] = value; }
}

public enum MobileBiometricState { Unavailable, NotEnrolled, Ready }

/// <summary>How a fingerprint check ended. UsePassword: the person chose the prompt's own way out.</summary>
public enum MobileBiometricResult { Passed, Cancelled, UsePassword, Locked, Failed }

/// <summary>The phone's own fingerprint (or face) check. yára never sees the fingerprint: the phone only says whether it
/// matched one enrolled on it.</summary>
public interface IMobileBiometrics
{
    Task<MobileBiometricState> StateAsync();
    Task<MobileBiometricResult> AuthenticateAsync(string title, string subtitle, CancellationToken cancellationToken);
}

public sealed class UnavailableMobileBiometrics : IMobileBiometrics
{
    public Task<MobileBiometricState> StateAsync() => Task.FromResult(MobileBiometricState.Unavailable);
    public Task<MobileBiometricResult> AuthenticateAsync(string title, string subtitle, CancellationToken cancellationToken) =>
        Task.FromResult(MobileBiometricResult.Failed);
}

/// <summary>The browser preview has no sensor: it pretends one, and every touch matches.</summary>
public sealed class PreviewMobileBiometrics : IMobileBiometrics
{
    public Task<MobileBiometricState> StateAsync() => Task.FromResult(MobileBiometricState.Ready);
    public async Task<MobileBiometricResult> AuthenticateAsync(string title, string subtitle, CancellationToken cancellationToken)
    {
        await Task.Delay(700, cancellationToken);
        return MobileBiometricResult.Passed;
    }
}

/// <summary>
/// What a fingerprint unlocks: a log-in for the account remembered on this phone, without its password. Turning it on
/// registers this phone with the account; the API then trusts the phone's key, which only a matching fingerprint can
/// use. The API has no such device log-in yet (settings-backend-requests, "Fingerprint log-in"), so only the demo offers it.
/// </summary>
public interface IMobileDeviceSignIn
{
    bool Available { get; }
    Task<bool> RegisterAsync(string email, CancellationToken cancellationToken);
    Task<MobileSignInResult> SignInAsync(string email, CancellationToken cancellationToken);
    Task ForgetAsync(string email, CancellationToken cancellationToken);
}

public sealed class UnavailableMobileDeviceSignIn : IMobileDeviceSignIn
{
    public bool Available => false;
    public Task<bool> RegisterAsync(string email, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<MobileSignInResult> SignInAsync(string email, CancellationToken cancellationToken) =>
        Task.FromResult(new MobileSignInResult(null, MobileSignInProblem.Unavailable));
    public Task ForgetAsync(string email, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Logging back in as the person who was here last (designer, 25 November 2026, as PayPal does): "Welcome back, Adaeze",
/// with their fingerprint, or their password if they'd rather. "Not you?" forgets them and shows the usual log-in.
/// </summary>
public sealed class MobileReturningSignIn(IMobileDeviceMemory memory)
{
    private const string Key = "yara.returning.account";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public MobileReturningAccount? Account
    {
        get
        {
            try { return memory.Get(Key) is { Length: > 0 } saved ? JsonSerializer.Deserialize<MobileReturningAccount>(saved, Json) : null; }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>Where a signed-out person starts: their own log-in when the phone remembers them, the welcome otherwise.</summary>
    public string EntryRoute => Account is null ? MobileRoutes.Welcome : MobileRoutes.SignIn;

    /// <summary>After a log-in: the same person keeps their fingerprint choice; someone else starts afresh.</summary>
    public void Remember(string? email, string? name = null, string? userId = null, string? imageUrl = null)
    {
        if (string.IsNullOrWhiteSpace(email)) return;
        var current = Account;
        var same = current is not null && string.Equals(current.Email, email, StringComparison.OrdinalIgnoreCase);
        var next = same
            ? current! with { Email = email, Name = Clean(name) ?? current!.Name, UserId = userId ?? current!.UserId, ImageUrl = imageUrl ?? current!.ImageUrl }
            : new MobileReturningAccount(email, Clean(name), userId, imageUrl);
        if (next != current) Save(next);
    }

    /// <summary>Once the app knows them: the name and picture to greet the remembered person with.</summary>
    public void RememberProfile(string? name, string? userId, string? imageUrl)
    {
        if (Account is not { } account) return;
        var next = account with { Name = Clean(name) ?? account.Name, UserId = userId ?? account.UserId, ImageUrl = imageUrl ?? account.ImageUrl };
        if (next != account) Save(next);
    }

    public void SetFingerprint(bool on) { if (Account is { } account) Save(account with { Fingerprint = on, FingerprintOffered = true }); }
    public void MarkFingerprintOffered() { if (Account is { } account) Save(account with { FingerprintOffered = true }); }
    public void Forget() => memory.Set(Key, null);

    private void Save(MobileReturningAccount account) => memory.Set(Key, JsonSerializer.Serialize(account, Json));
    // The shell says "Your account" when the profile has no name yet; that isn't a name to greet.
    private static string? Clean(string? name) => string.IsNullOrWhiteSpace(name) || name == "Your account" ? null : name.Trim();
}
