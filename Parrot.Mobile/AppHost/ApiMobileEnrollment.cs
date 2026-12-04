using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>Uses the same registration and email verification endpoints as the web app.</summary>
public sealed class ApiMobileEnrollment(MobileApiSession api) : IMobileEnrollment
{
    public bool Available => true;

    public Task<MobileEnrollmentResult> RegisterAsync(string email, string password, string confirmation, CancellationToken cancellationToken) =>
        SubmitAsync("api/auth/register", new { email, password, confirmPassword = confirmation }, Action.Register, cancellationToken);

    public Task<MobileEnrollmentResult> VerifyAsync(string email, string code, CancellationToken cancellationToken) =>
        SubmitAsync("api/auth/verify-email", new { email, code }, Action.Verify, cancellationToken);

    public Task<MobileEnrollmentResult> ResendAsync(string email, CancellationToken cancellationToken) =>
        SubmitAsync("api/auth/resend-verification", new { email }, Action.Resend, cancellationToken);

    private enum Action { Register, Verify, Resend }

    private async Task<MobileEnrollmentResult> SubmitAsync(string path, object body, Action action, CancellationToken token)
    {
        try
        {
            using var response = await api.Http.PostAsJsonAsync(path, body, token);
            if (action == Action.Register && response.StatusCode == HttpStatusCode.Created ||
                action == Action.Resend && response.StatusCode == HttpStatusCode.NoContent)
                return new();

            if (action != Action.Resend && response.StatusCode == HttpStatusCode.OK)
            {
                var session = await api.AcceptSignInAsync(response, token);
                return session.Problem == MobileSignInProblem.None ? new(Session: session) : Problem(MobileEnrollmentProblem.Unexpected);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests) return Problem(MobileEnrollmentProblem.Wait);
            if (action == Action.Register && response.StatusCode == HttpStatusCode.Conflict)
                return Problem(MobileEnrollmentProblem.AlreadyRegistered);
            if (action == Action.Verify && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                // The server intentionally combines wrong and expired codes. Only explicit lockout
                // wording changes the recovery action; don't claim to know when a code expired.
                var message = await MobileApiSession.ProblemAsync(response, token);
                return Problem(message.Contains("too many", StringComparison.OrdinalIgnoreCase) || message.Contains("locked", StringComparison.OrdinalIgnoreCase)
                    ? MobileEnrollmentProblem.Wait : MobileEnrollmentProblem.InvalidCode);
            }
            return Problem(response.StatusCode == HttpStatusCode.BadRequest
                ? MobileEnrollmentProblem.InvalidDetails : MobileEnrollmentProblem.Unexpected);
        }
        catch (HttpRequestException) { return Problem(MobileEnrollmentProblem.Offline); }
        catch (TaskCanceledException) when (!token.IsCancellationRequested) { return Problem(MobileEnrollmentProblem.Offline); }
        catch (JsonException) { return Problem(MobileEnrollmentProblem.Unexpected); }
    }

    private static MobileEnrollmentResult Problem(MobileEnrollmentProblem problem) => new(problem);
}
