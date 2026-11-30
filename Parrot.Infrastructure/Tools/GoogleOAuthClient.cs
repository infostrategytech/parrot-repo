using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Google's token and revoke endpoints, over plain HTTP. Errors are reported by status and Google's error code only:
/// a response body can echo a token, so it's never put in a message.
/// </summary>
public sealed class GoogleOAuthClient(HttpClient http, IOptions<GoogleCalendarSettings> settings) : IGoogleOAuthClient
{
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";

    public async Task<GoogleGrant> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct)
    {
        GoogleCalendarSettings google = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["client_id"] = google.ClientId ?? string.Empty,
            ["client_secret"] = google.ClientSecret ?? string.Empty,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
        });
        using JsonDocument body = await PostAsync(TokenUrl, form, ct);
        JsonElement root = body.RootElement;
        string? refreshToken = root.TryGetProperty("refresh_token", out JsonElement refresh) ? refresh.GetString() : null;
        string[] scopes = root.TryGetProperty("scope", out JsonElement scope) ? (scope.GetString() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        string? email = root.TryGetProperty("id_token", out JsonElement idToken) ? EmailOf(idToken.GetString()) : null;
        return new GoogleGrant(refreshToken, scopes, email);
    }

    public async Task<GoogleAccessToken> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        GoogleCalendarSettings google = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["client_id"] = google.ClientId ?? string.Empty,
            ["client_secret"] = google.ClientSecret ?? string.Empty,
            ["grant_type"] = "refresh_token",
        });
        using JsonDocument body = await PostAsync(TokenUrl, form, ct);
        JsonElement root = body.RootElement;
        if (!root.TryGetProperty("access_token", out JsonElement access) || access.GetString() is not { Length: > 0 } token)
        {
            throw new GoogleOAuthException("Google's answer had no access token.");
        }

        // Google says an hour; an answer without it is taken as a short one.
        int seconds = root.TryGetProperty("expires_in", out JsonElement expires) && expires.TryGetInt32(out int value) ? value : 300;
        return new GoogleAccessToken(token, TimeSpan.FromSeconds(seconds));
    }

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        using FormUrlEncodedContent form = new(new Dictionary<string, string> { ["token"] = token });
        using JsonDocument _ = await PostAsync(RevokeUrl, form, ct);
    }

    // The ID token came straight from Google's token endpoint over TLS, so its claims are read without checking its
    // signature (as Google allows for this case). Only the email is taken, to show which account is connected.
    private static string? EmailOf(string? idToken)
    {
        string[] parts = (idToken ?? string.Empty).Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            using JsonDocument claims = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return claims.RootElement.TryGetProperty("email", out JsonElement email) ? email.GetString() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private async Task<JsonDocument> PostAsync(string url, HttpContent content, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(url, content, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new GoogleOAuthException("Google couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new GoogleOAuthException("Google didn't answer in time.", ex);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string code = ErrorCodeOf(text);
                throw code == "invalid_grant"
                    ? new GoogleAccessRevokedException($"Google answered {(int)response.StatusCode} {code}.")
                    : new GoogleOAuthException($"Google answered {(int)response.StatusCode} {code}.");
            }

            try
            {
                return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            }
            catch (JsonException ex)
            {
                throw new GoogleOAuthException("Google's answer couldn't be read.", ex);
            }
        }
    }

    private static string ErrorCodeOf(string text)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(text);
            return body.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String ? error.GetString()! : "(no error code)";
        }
        catch (JsonException)
        {
            return "(no error code)";
        }
    }
}
