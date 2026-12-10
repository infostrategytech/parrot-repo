using System.Net;
using System.Net.Http.Json;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Auth.TwoFactor;

/// <summary>
/// The second step against the API (POST /api/auth/two-factor/verify and /resend). Codes come by email only: there's
/// no authenticator app, no recovery codes, and no remembered browser, so every sign-in asks.
/// </summary>
public sealed class ApiTwoFactorSignIn(HttpClient http) : ITwoFactorSignIn
{
    public async Task<TwoFactorSignInResult> VerifyAsync(string challengeId, string code, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/two-factor/verify", new { challengeId, code }, ct);
        await ThrowProblemAsync(response);
        var session = await response.Content.ReadFromJsonAsync<AuthResponse>(ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
        return new TwoFactorSignInResult(session);
    }

    public Task<TwoFactorSignInResult> RecoverAsync(string challengeId, string recoveryCode, CancellationToken ct = default) =>
        throw new TwoFactorSignInException("Recovery codes aren't available. Use the code we emailed you.", TwoFactorProblem.WrongCode);

    public async Task<string?> SendEmailCodeAsync(string challengeId, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/auth/two-factor/resend", new { challengeId }, ct);
        await ThrowProblemAsync(response);
        try
        {
            var resent = await response.Content.ReadFromJsonAsync<Resent>(ct);
            return string.IsNullOrEmpty(resent?.Id) ? null : resent.Id;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private sealed record Resent(string? Id);

    // The API's errorCode says which problem it is; the page decides from that whether a retry can work.
    private static async Task ThrowProblemAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new TwoFactorSignInException("Too many attempts. Wait a few minutes, then sign in again.", TwoFactorProblem.TooManyAttempts);

        try
        {
            await response.EnsureApiSuccessAsync();
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_WRONG_CODE")
        {
            throw new TwoFactorSignInException(ex.UserMessage, TwoFactorProblem.WrongCode);
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_LOCKED")
        {
            throw new TwoFactorSignInException(ex.UserMessage, TwoFactorProblem.TooManyAttempts);
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_EXPIRED")
        {
            throw new TwoFactorSignInException(ex.UserMessage, TwoFactorProblem.SignInExpired);
        }
        catch (ApiException ex) when (ex.ErrorCode is "TWO_FACTOR_RESEND_WAIT" or "TWO_FACTOR_NOT_SENT")
        {
            // A new code can be asked for again shortly: the sign-in goes on.
            throw new TwoFactorSignInException(ex.UserMessage, TwoFactorProblem.NotSent);
        }
    }
}
