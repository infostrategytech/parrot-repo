using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>Changes the password of the signed-in account. Never saves passwords or retries the request.</summary>
public sealed class ApiMobilePasswordChange(MobileApiSession api) : IMobilePasswordChange
{
    public bool CanChange => api.Current is { } session && session.Expiry > DateTimeOffset.UtcNow;

    public async Task<MobileChangeProblem> ChangeAsync(string current, string password, string confirmation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (api.Current is not { } session || session.Expiry <= DateTimeOffset.UtcNow)
            return MobileChangeProblem.SessionExpired;
        if (string.IsNullOrEmpty(current)) return MobileChangeProblem.WrongCurrent;
        if (password.Length is < 8 or > 128 || password != confirmation || password == current)
            return MobileChangeProblem.InvalidNew;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = api.Authorized(HttpMethod.Post, "api/auth/change-password");
            if (!ReferenceEquals(api.Current, session)) return MobileChangeProblem.SessionExpired;
            request.Content = JsonContent.Create(new { currentPassword = current, newPassword = password, confirmNewPassword = confirmation });
            using var response = await api.SendAsync(request, timeout.Token);
            if (!ReferenceEquals(api.Current, session)) return MobileChangeProblem.SessionExpired;
            return response.StatusCode switch
            {
                HttpStatusCode.NoContent => MobileChangeProblem.None,
                HttpStatusCode.BadRequest => await ValidationAsync(response, timeout.Token),
                HttpStatusCode.Unauthorized => MobileChangeProblem.SessionExpired,
                HttpStatusCode.TooManyRequests => MobileChangeProblem.Wait,
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound => MobileChangeProblem.Unavailable,
                _ => MobileChangeProblem.Unconfirmed,
            };
        }
        catch (UnauthorizedAccessException) { return MobileChangeProblem.SessionExpired; }
        catch (HttpRequestException) { return MobileChangeProblem.Unconfirmed; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return MobileChangeProblem.Unconfirmed; }
    }

    private static async Task<MobileChangeProblem> ValidationAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ChangeError>(token);
            if (string.Equals(error?.ErrorCode, "PasswordMismatch", StringComparison.OrdinalIgnoreCase) ||
                IsWrongCurrent(error?.Message) || error?.Errors?.Any(IsWrongCurrent) == true)
                return MobileChangeProblem.WrongCurrent;
        }
        catch (JsonException) { }
        return MobileChangeProblem.InvalidNew;
    }

    private static bool IsWrongCurrent(string? message)
    {
        var text = message?.Trim().TrimEnd('.').Replace('’', '\'');
        return string.Equals(text, "Current password is incorrect", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(text, "Your current password isn't right", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record ChangeError(string? ErrorCode, string? Message, string[]? Errors);
}
