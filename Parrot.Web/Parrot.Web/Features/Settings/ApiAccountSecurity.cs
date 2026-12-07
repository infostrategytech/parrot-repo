using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Features.Auth.State;

namespace Parrot.Web.Features.Settings;

/// <summary>
/// Where the person is signed in, from the API's sessions (api/auth/sessions): each device or browser, and signing one
/// out or every other one. Two-factor has no API yet, so it stays unavailable (<see cref="TwoFactorAvailable"/>) and is
/// never shown as on or off.
/// </summary>
public sealed class ApiAccountSecurity(HttpClient http, AuthState auth) : IAccountSecurity
{
    public bool Available => true;

    public bool TwoFactorAvailable => false;

    public async Task<AccountSecurityInfo> ReadAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Get, "api/auth/sessions");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await EnsureAsync(response, ct);
        List<SessionDto> sessions = await response.Content.ReadFromJsonAsync<List<SessionDto>>(Json, ct) ?? [];
        // Whether the account has a password isn't known here: the page offers Change password, which says so if not.
        return new AccountSecurityInfo(null, [], false, 0, [.. sessions.Select(ToSession)]);
    }

    public async Task RevokeSessionAsync(string sessionId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Delete, $"api/auth/sessions/{Uri.EscapeDataString(sessionId)}");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        // Already signed out (404) is what was asked for.
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, ct);
    }

    public async Task RevokeOtherSessionsAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Post, "api/auth/sessions/sign-out-others");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await EnsureAsync(response, ct);
    }

    // Two-factor: no API yet, and the page offers none of these while TwoFactorAvailable is false.
    private static Exception NoTwoFactor() => new SecurityOperationException("Two-factor authentication isn't available yet.");
    public Task<AuthenticatorSetup> BeginSetupAsync(string currentPassword, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<EmailCodeSetup> BeginEmailSetupAsync(string currentPassword, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<EmailCodeSetup> ResendEmailCodeAsync(string setupId, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<TwoFactorResult> ConfirmEmailSetupAsync(string setupId, string code, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<TwoFactorResult> ConfirmSetupAsync(string setupId, string code, CancellationToken ct = default) => throw NoTwoFactor();
    public Task CancelSetupAsync(string setupId, CancellationToken ct = default) => Task.CompletedTask;
    public Task<AccountSecurityInfo> RemoveMethodAsync(string currentPassword, TwoFactorMethod method, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<AccountSecurityInfo> DisableAsync(string currentPassword, string code, CancellationToken ct = default) => throw NoTwoFactor();
    public Task<TwoFactorResult> ReplaceRecoveryCodesAsync(string currentPassword, string code, CancellationToken ct = default) => throw NoTwoFactor();

    /// <summary>
    /// "Chrome on macOS" for a browser, the phone's name for the app. The page shows "{Browser} on {Device}".
    /// </summary>
    public static AccountSession ToSession(SessionDto session)
    {
        bool mobile = string.Equals(session.Client, "mobile", StringComparison.OrdinalIgnoreCase);
        string name = string.IsNullOrWhiteSpace(session.DeviceName) ? (mobile ? "a phone" : "a browser") : session.DeviceName.Trim();
        (string browser, string device) = mobile
            ? ("yára app", name)
            : name.LastIndexOf(" on ", StringComparison.Ordinal) is var at and > 0
                ? (name[..at], name[(at + 4)..])
                : (name, "the web");
        return new AccountSession(session.Id.ToString(), browser, device, mobile, session.Current,
            new DateTimeOffset(DateTime.SpecifyKind(session.LastUsedAt, DateTimeKind.Utc)));
    }

    private HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        string token = auth.CurrentUser?.Token is { Length: > 0 } t ? t : throw new SecurityOperationException("Sign in again to manage where you're signed in.");
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string message = "Something went wrong. Check your connection and try again.";
        try
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("message", out JsonElement m) && m.GetString() is { Length: > 0 } text)
                message = text;
        }
        catch (JsonException) { }
        throw new SecurityOperationException(message);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A session as api/auth/sessions lists it.</summary>
    public sealed record SessionDto(Guid Id, string Client, string? DeviceName, string? IpAddress, DateTime SignedInAt, DateTime LastUsedAt, DateTime ExpiresAt, bool Current);
}
