using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Logging in on the real app: the web's POST /api/auth/login, read the way the web's log-in page reads it, so the
/// same account gets the same answers on both. A phone with fingerprint log-in for the account sends its token, so the
/// API knows it; without one the API treats it as a new device and answers with a code to enter first.
/// </summary>
public sealed class ApiMobileSignIn(MobileApiSession api) : IMobileSignIn
{
    public bool Available => true;

    public async Task<MobileSignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        try
        {
            var deviceToken = await ApiMobileDeviceSignIn.TokenForAsync(email);
            using var response = await api.Http.PostAsJsonAsync("api/auth/login", new { identifier = email, password, deviceToken }, cancellationToken);
            switch (response.StatusCode)
            {
                // The API sends a lockout as a 401 too: "wrong password" there would send them round the loop that locked them out.
                case HttpStatusCode.Unauthorized:
                    var said = await response.Content.ReadAsStringAsync(cancellationToken);
                    return Problem(said.Contains("locked", StringComparison.OrdinalIgnoreCase)
                        ? MobileSignInProblem.TooManyAttempts : MobileSignInProblem.InvalidCredentials);
                // Right password, address not verified yet: the API has sent a fresh code.
                case HttpStatusCode.Forbidden:
                    return Problem(MobileSignInProblem.VerificationRequired);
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

    private static MobileSignInResult Problem(MobileSignInProblem problem) => new(null, problem);
}
