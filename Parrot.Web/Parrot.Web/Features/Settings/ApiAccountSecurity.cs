using System.Net.Http.Headers;
using System.Net.Http.Json;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Settings;

/// <summary>
/// Settings › Security against the API: email two-factor (GET /api/auth/security, /api/auth/two-factor/…) and the
/// signed-in devices (/api/auth/sessions). Codes come by email only, so the authenticator app and recovery codes are
/// never offered; their calls say so if reached.
/// </summary>
public sealed class ApiAccountSecurity(HttpClient http, AuthState authState) : IAccountSecurity
{
    private const string AppUnavailable = "Authenticator apps aren't available yet. Use email codes.";

    public bool Available => true;

    public async Task<AccountSecurityInfo> ReadAsync(CancellationToken ct = default)
    {
        var security = await SendAsync<SecurityDto>(HttpMethod.Get, "api/auth/security", null, ct);
        var sessions = await SendAsync<List<SessionDto>>(HttpMethod.Get, "api/auth/sessions", null, ct);
        return new AccountSecurityInfo(
            security.HasPassword,
            security.SignInProviders ?? [],
            security.TwoFactorEnabled,
            RecoveryCodesRemaining: 0,
            sessions.Select(ToSession).ToList(),
            security.TwoFactorEnabled ? [TwoFactorMethod.Email] : []);
    }

    public Task<AuthenticatorSetup> BeginSetupAsync(string currentPassword, CancellationToken ct = default) =>
        throw new SecurityOperationException(AppUnavailable);

    public async Task<EmailCodeSetup> BeginEmailSetupAsync(string currentPassword, CancellationToken ct = default)
    {
        var setup = await SendAsync<SetupDto>(HttpMethod.Post, "api/auth/two-factor/setup", new { currentPassword }, ct);
        return new EmailCodeSetup(setup.Id, setup.Email, setup.ExpiresAt);
    }

    public async Task<EmailCodeSetup> ResendEmailCodeAsync(string setupId, CancellationToken ct = default)
    {
        var setup = await SendAsync<SetupDto>(HttpMethod.Post, "api/auth/two-factor/setup/resend", new { setupId }, ct);
        return new EmailCodeSetup(setup.Id, setup.Email, setup.ExpiresAt);
    }

    public async Task<TwoFactorResult> ConfirmEmailSetupAsync(string setupId, string code, CancellationToken ct = default)
    {
        await SendAsync<SecurityDto>(HttpMethod.Post, "api/auth/two-factor/setup/confirm", new { setupId, code }, ct);
        // No recovery codes: the dialog closes with a toast rather than showing codes to save.
        return new TwoFactorResult(await ReadAsync(ct), []);
    }

    public Task<TwoFactorResult> ConfirmSetupAsync(string setupId, string code, CancellationToken ct = default) =>
        throw new SecurityOperationException(AppUnavailable);

    // Nothing is kept on the server for a setup that wasn't finished: its code simply runs out.
    public Task CancelSetupAsync(string setupId, CancellationToken ct = default) => Task.CompletedTask;

    public Task<AccountSecurityInfo> RemoveMethodAsync(string currentPassword, TwoFactorMethod method, CancellationToken ct = default) =>
        method == TwoFactorMethod.Email ? DisableAsync(currentPassword, "", ct) : throw new SecurityOperationException(AppUnavailable);

    public async Task<AccountSecurityInfo> DisableAsync(string currentPassword, string code, CancellationToken ct = default)
    {
        await SendAsync<SecurityDto>(HttpMethod.Post, "api/auth/two-factor/disable", new { currentPassword }, ct);
        return await ReadAsync(ct);
    }

    public Task<TwoFactorResult> ReplaceRecoveryCodesAsync(string currentPassword, string code, CancellationToken ct = default) =>
        throw new SecurityOperationException("Recovery codes aren't available.");

    public async Task RevokeSessionAsync(string sessionId, CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Delete, $"api/auth/sessions/{Uri.EscapeDataString(sessionId)}");
        using var response = await http.SendAsync(request, ct);
        await ThrowProblemAsync(response);
    }

    public async Task RevokeOtherSessionsAsync(CancellationToken ct = default)
    {
        using var request = Authorized(HttpMethod.Post, "api/auth/sessions/sign-out-others");
        using var response = await http.SendAsync(request, ct);
        await ThrowProblemAsync(response);
    }

    // The API knows the app (web or phone), the phone's name and the address it was last used from; no browser name.
    internal static AccountSession ToSession(SessionDto session)
    {
        var mobile = string.Equals(session.Client, "mobile", StringComparison.OrdinalIgnoreCase);
        var web = string.Equals(session.Client, "web", StringComparison.OrdinalIgnoreCase);
        var browser = mobile ? "yára app" : web ? "Web browser" : "Unknown app";
        var device = mobile
            ? session.DeviceName is { Length: > 0 } phone ? phone : "a phone"
            : session.IpAddress is { Length: > 0 } address ? address : "an unknown device";
        return new AccountSession(session.Id.ToString(), browser, device, mobile, session.Current,
            new DateTimeOffset(DateTime.SpecifyKind(session.LastUsedAt, DateTimeKind.Utc)));
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = Authorized(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        await ThrowProblemAsync(response);
        return await response.Content.ReadFromJsonAsync<T>(ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    // The dialog shows a problem by the field it belongs to: the password, the code, or (setup ran out) start again.
    private static async Task ThrowProblemAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            throw new SecurityOperationException("Too many attempts. Wait a few minutes, then try again.");

        try
        {
            await response.EnsureApiSuccessAsync();
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_WRONG_CODE")
        {
            throw new SecurityOperationException(ex.UserMessage, SecurityField.Code);
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_EXPIRED" or "TWO_FACTOR_LOCKED")
        {
            throw new SecurityOperationException(ex.UserMessage, SecurityField.Code, restartSetup: true);
        }
        catch (ApiException ex) when (ex.ErrorCode is "VALIDATION_ERROR")
        {
            // The only thing these calls validate is the current password.
            throw new SecurityOperationException(ex.UserMessage, SecurityField.Password);
        }
        catch (ApiException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.NotFound)
        {
            throw new SecurityOperationException(ex.UserMessage);
        }
    }

    private HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        var token = authState.CurrentUser?.Token
            ?? throw new SecurityOperationException("Sign in again to manage security.");
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private sealed record SecurityDto(bool HasPassword, List<string>? SignInProviders, bool TwoFactorEnabled);
    private sealed record SetupDto(string Id, string Email, DateTimeOffset ExpiresAt);
    internal sealed record SessionDto(Guid Id, string? Client, string? DeviceName, string? IpAddress, DateTime LastUsedAt, bool Current);
}
