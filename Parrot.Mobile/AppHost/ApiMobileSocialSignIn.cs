using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// "Continue with Google / Facebook" on the real app: the web's own sign-in, opened in the phone's secure browser
/// screen (Custom Tabs on Android, ASWebAuthenticationSession on iOS), so the app never sees the person's Google or
/// Facebook password and holds no provider key. The API sends the browser back to <see cref="Callback"/> with a
/// one-time code, which the app trades for its session with the PKCE verifier only it holds
/// (POST api/auth/sso/mobile/redeem). The same way in creates the account on a first sign-in.
/// </summary>
public sealed class ApiMobileSocialSignIn(MobileApiSession api) : IMobileSocialSignIn
{
    /// <summary>Must match the API's MobileSsoCodes.AppCallback and the app's registered URL scheme.</summary>
    public static readonly Uri Callback = new("yara://auth");

    public bool IsAvailable(MobileSocialProvider provider) => true;

    public async Task<MobileSignInResult?> ContinueAsync(MobileSocialProvider provider, MobileSocialIntent intent, CancellationToken cancellationToken)
    {
        var verifier = NewVerifier();
        var path = provider == MobileSocialProvider.Facebook ? "facebook" : "google";
        var start = new Uri(api.Http.BaseAddress!, $"api/auth/sso/{path}?code_challenge={ChallengeFor(verifier)}");

        WebAuthenticatorResult back;
        try
        {
            back = await MainThread.InvokeOnMainThreadAsync(() => WebAuthenticator.Default.AuthenticateAsync(
                new WebAuthenticatorOptions { Url = start, CallbackUrl = Callback }));
        }
        // The person closed the browser screen: nothing to say.
        catch (TaskCanceledException) { return null; }
        catch (OperationCanceledException) { return null; }
        catch (FeatureNotSupportedException) { return Problem(MobileSignInProblem.Unavailable); }

        if (cancellationToken.IsCancellationRequested) return null;
        if (back.Properties.TryGetValue("error", out var error))
            return Problem(error.EndsWith("unavailable", StringComparison.Ordinal) ? MobileSignInProblem.Unavailable : MobileSignInProblem.Unexpected);
        if (!back.Properties.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
            return Problem(MobileSignInProblem.Unexpected);

        try
        {
            using var response = await api.Http.PostAsJsonAsync("api/auth/sso/mobile/redeem",
                new { code = Uri.UnescapeDataString(code), codeVerifier = verifier }, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    var said = await response.Content.ReadAsStringAsync(cancellationToken);
                    return Problem(said.Contains("locked", StringComparison.OrdinalIgnoreCase)
                        ? MobileSignInProblem.TooManyAttempts : MobileSignInProblem.Unexpected);
                case HttpStatusCode.TooManyRequests:
                    return Problem(MobileSignInProblem.TooManyAttempts);
            }
            if (!response.IsSuccessStatusCode) return Problem(MobileSignInProblem.Unexpected);

            return await api.AcceptSignInAsync(response, cancellationToken);
        }
        catch (HttpRequestException) { return Problem(MobileSignInProblem.Offline); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return Problem(MobileSignInProblem.Offline); }
        catch (JsonException) { return Problem(MobileSignInProblem.Unexpected); }
    }

    /// <summary>64 random bytes, base64url: within RFC 7636's 43–128 characters.</summary>
    internal static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(64));

    internal static string ChallengeFor(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static MobileSignInResult Problem(MobileSignInProblem problem) => new(null, problem);
}
