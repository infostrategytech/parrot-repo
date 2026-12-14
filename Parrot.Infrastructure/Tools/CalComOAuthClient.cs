using System.Text.Json;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Cal.com's OAuth token endpoint. Errors are reported by status and Cal.com's error code only: a response body can
/// echo a token, so it's never put in a message.
/// </summary>
public sealed class CalComOAuthClient(HttpClient http, IOptions<CalComSettings> settings) : ICalComOAuthClient
{
    private const string TokenUrl = "https://api.cal.com/v2/auth/oauth2/token";

    public async Task<CalComGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        CalComSettings cs = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = cs.ClientId ?? string.Empty,
            // No code_verifier: Cal.com answers 400 "property code_verifier should not exist" when the secret is sent.
            ["client_secret"] = cs.ClientSecret ?? string.Empty,
        });
        return await PostAsync(form, null, ct);
    }

    public async Task<CalComGrant> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        CalComSettings cs = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = cs.ClientId ?? string.Empty,
            ["client_secret"] = cs.ClientSecret ?? string.Empty,
        });
        return await PostAsync(form, refreshToken, ct);
    }

    // currentRefreshToken: on a refresh, kept if Cal.com's answer has no new one (it rotates, but don't count on it).
    private async Task<CalComGrant> PostAsync(FormUrlEncodedContent form, string? currentRefreshToken, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(TokenUrl, form, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new CalComOAuthException("Cal.com couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new CalComOAuthException("Cal.com didn't answer in time.", ex);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string errorCode = ErrorCodeOf(text);
                string message = $"Cal.com answered {(int)response.StatusCode} {errorCode}.";
                throw currentRefreshToken is not null && errorCode == "invalid_grant"
                    ? new CalComAccessRevokedException(message)
                    : new CalComOAuthException(message);
            }

            JsonDocument body;
            try { body = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); }
            catch (JsonException ex) { throw new CalComOAuthException("Cal.com's answer couldn't be read.", ex); }

            using (body)
            {
                // Read the token fields from the top level, or from "data" if Cal.com wraps them as its other answers.
                JsonElement root = body.RootElement.ValueKind == JsonValueKind.Object
                    && body.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
                    ? data
                    : body.RootElement;
                string? accessToken = StringOf(root, "access_token");
                string? refreshToken = StringOf(root, "refresh_token") is { Length: > 0 } rotated ? rotated : currentRefreshToken;
                int expiresIn = root.TryGetProperty("expires_in", out JsonElement exp) && exp.TryGetInt32(out int seconds) ? seconds : 1800;
                string[] scopes = (StringOf(root, "scope") ?? string.Empty)
                    .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(refreshToken))
                {
                    throw new CalComOAuthException("Cal.com's answer had no access or refresh token.");
                }

                return new CalComGrant(accessToken, refreshToken, TimeSpan.FromSeconds(expiresIn), scopes);
            }
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Cal.com answers OAuth errors as { error, error_description }; only the short code is kept.
    private static string ErrorCodeOf(string text)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(text);
            return StringOf(body.RootElement, "error") is { Length: > 0 and <= 64 } code ? code : "(no error code)";
        }
        catch (JsonException) { return "(no error code)"; }
    }
}
