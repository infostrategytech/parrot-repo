using System.Net;
using System.Net.Http.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Forgot password on the real app: the web's POST /api/auth/forgot-password and /api/auth/reset-password, read the
/// way the web reads them. The email's link opens the web's reset page; the phone resets only if it's given the link.
/// </summary>
public sealed class ApiMobilePasswordRecovery(MobileApiSession api) : IMobilePasswordRecovery
{
    public bool Available => true;

    public async Task<MobileRecoveryProblem> RequestAsync(string email, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await api.Http.PostAsJsonAsync("api/auth/forgot-password", new { email }, cancellationToken);
            return response.IsSuccessStatusCode ? MobileRecoveryProblem.None
                : response.StatusCode == HttpStatusCode.TooManyRequests ? MobileRecoveryProblem.Wait : MobileRecoveryProblem.Unexpected;
        }
        catch (HttpRequestException) { return MobileRecoveryProblem.Offline; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return MobileRecoveryProblem.Offline; }
    }

    public async Task<MobileRecoveryProblem> ResetAsync(MobileResetLink link, string password, string confirmation, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await api.Http.PostAsJsonAsync("api/auth/reset-password",
                new { userId = link.UserId, token = link.Token, newPassword = password, confirmNewPassword = confirmation }, cancellationToken);
            if (response.IsSuccessStatusCode) return MobileRecoveryProblem.None;
            var said = await MobileApiSession.ProblemAsync(response, cancellationToken);
            return response.StatusCode switch
            {
                // As the web: a token or link problem means the link is spent; another field message is about the password.
                HttpStatusCode.BadRequest when said.Contains("token", StringComparison.OrdinalIgnoreCase) || said.Contains("link", StringComparison.OrdinalIgnoreCase) => MobileRecoveryProblem.InvalidLink,
                HttpStatusCode.BadRequest when said.Contains("password", StringComparison.OrdinalIgnoreCase) => MobileRecoveryProblem.WeakPassword,
                HttpStatusCode.BadRequest or HttpStatusCode.NotFound => MobileRecoveryProblem.InvalidLink,
                HttpStatusCode.TooManyRequests => MobileRecoveryProblem.Wait,
                _ => MobileRecoveryProblem.Unexpected,
            };
        }
        catch (HttpRequestException) { return MobileRecoveryProblem.Offline; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return MobileRecoveryProblem.Offline; }
    }
}
