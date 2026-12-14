using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Fingerprint log-in on the real app. Turning it on (signed in) asks the API to trust this phone
/// (POST api/auth/devices) and keeps the device token it answers with in the phone's secure storage. Logging in, after
/// the phone's own fingerprint check, trades the token for a session (POST api/auth/device-login), with no password and
/// no two-factor code. Turning it off, or "Not you?", ends the token on the API (POST api/auth/devices/forget) and
/// forgets it here. A token the API refuses (turned off elsewhere, the password changed, 90 days unused) is forgotten,
/// and the person logs in with their password.
/// </summary>
public sealed class ApiMobileDeviceSignIn(MobileApiSession api, MobileReturningSignIn returning) : IMobileDeviceSignIn
{
    public bool Available => true;

    public async Task<bool> RegisterAsync(string email, CancellationToken cancellationToken)
    {
        var device = await api.RequestAsync<Device>(HttpMethod.Post, "api/auth/devices", null, cancellationToken);
        if (string.IsNullOrEmpty(device.DeviceToken)) return false;
        // An earlier token for this person on this phone has just been ended by the API; this one replaces it.
        try { await SecureStorage.Default.SetAsync(Key(email), device.DeviceToken); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not kept, it can't be used: end it rather than leave it working on the API.
            await ForgetOnApiAsync(device.DeviceToken, cancellationToken);
            return false;
        }
        return true;
    }

    public async Task<MobileSignInResult> SignInAsync(string email, CancellationToken cancellationToken)
    {
        var token = await ReadAsync(email);
        if (token is null) return Ended();
        try
        {
            using var response = await api.Http.PostAsJsonAsync("api/auth/device-login", new { deviceToken = token }, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return new(null, MobileSignInProblem.TooManyAttempts);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                var said = await response.Content.ReadAsStringAsync(cancellationToken);
                if (said.Contains("locked", StringComparison.OrdinalIgnoreCase)) return new(null, MobileSignInProblem.TooManyAttempts);
                Remove(email);
                return Ended();
            }
            if (!response.IsSuccessStatusCode) return new(null, MobileSignInProblem.Unexpected);
            return await api.AcceptSignInAsync(response, cancellationToken);
        }
        catch (HttpRequestException) { return new(null, MobileSignInProblem.Offline); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(null, MobileSignInProblem.Offline); }
        catch (JsonException) { return new(null, MobileSignInProblem.Unexpected); }
    }

    public async Task ForgetAsync(string email, CancellationToken cancellationToken)
    {
        var token = await ReadAsync(email);
        Remove(email);
        if (token is not null) await ForgetOnApiAsync(token, cancellationToken);
    }

    // Its fingerprint log-in has ended: the sign-in screen stops offering it, and asks for the password.
    private MobileSignInResult Ended()
    {
        returning.SetFingerprint(false);
        return new(null, MobileSignInProblem.FingerprintEnded);
    }

    // Best effort: offline, the token stays on the API until it runs out unused.
    private async Task ForgetOnApiAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            using var _ = await api.Http.PostAsJsonAsync("api/auth/devices/forget", new { deviceToken = token }, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
    }

    /// <summary>This phone's fingerprint log-in token for <paramref name="email"/>, if it has one: sent with a password log-in, it says the phone isn't new.</summary>
    internal static Task<string?> TokenForAsync(string email) => ReadAsync(email);

    private static async Task<string?> ReadAsync(string email)
    {
        try { return await SecureStorage.Default.GetAsync(Key(email)) is { Length: > 0 } token ? token : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static void Remove(string email)
    {
        try { SecureStorage.Default.Remove(Key(email)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private static string Key(string email) => "yara.device." + email.Trim().ToLowerInvariant();

    private sealed record Device(Guid DeviceId, string DeviceToken, DateTime ExpiresAt);
}
