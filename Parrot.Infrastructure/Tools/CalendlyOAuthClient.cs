using System.Text.Json;
using Microsoft.Extensions.Options;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Calendly's OAuth token endpoint. Errors are reported by status and Calendly's error code only: a response body
/// can echo a token, so it's never put in a message.
/// </summary>
public sealed class CalendlyOAuthClient(HttpClient http, IOptions<CalendlySettings> settings) : ICalendlyOAuthClient
{
    private const string TokenUrl = "https://auth.calendly.com/oauth/token";

    public async Task<CalendlyGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        CalendlySettings cs = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = cs.ClientId ?? string.Empty,
            ["client_secret"] = cs.ClientSecret ?? string.Empty,
            ["grant_type"] = "authorization_code",
        });
        using JsonDocument body = await PostAsync(form, ct);
        JsonElement root = body.RootElement;
        string? accessToken = root.TryGetProperty("access_token", out JsonElement at) ? at.GetString() : null;
        string? refreshToken = root.TryGetProperty("refresh_token", out JsonElement rt) ? rt.GetString() : null;
        int expiresIn = root.TryGetProperty("expires_in", out JsonElement exp) && exp.TryGetInt32(out int v) ? v : 7200;

        if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(refreshToken))
        {
            throw new CalendlyOAuthException("Calendly's answer had no access or refresh token.");
        }

        return new CalendlyGrant(accessToken, refreshToken, TimeSpan.FromSeconds(expiresIn));
    }

    public async Task<CalendlyAccessToken> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        CalendlySettings cs = settings.Value;
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["client_id"] = cs.ClientId ?? string.Empty,
            ["client_secret"] = cs.ClientSecret ?? string.Empty,
            ["grant_type"] = "refresh_token",
        });
        using JsonDocument body = await PostAsync(form, ct);
        JsonElement root = body.RootElement;
        string? token = root.TryGetProperty("access_token", out JsonElement at) && at.GetString() is { Length: > 0 } t ? t : null;
        int expiresIn = root.TryGetProperty("expires_in", out JsonElement exp) && exp.TryGetInt32(out int v) ? v : 7200;

        if (string.IsNullOrEmpty(token))
        {
            throw new CalendlyOAuthException("Calendly's answer had no access token.");
        }

        return new CalendlyAccessToken(token, TimeSpan.FromSeconds(expiresIn));
    }

    private async Task<JsonDocument> PostAsync(HttpContent content, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(TokenUrl, content, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new CalendlyOAuthException("Calendly couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new CalendlyOAuthException("Calendly didn't answer in time.", ex);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string errorCode = ErrorCodeOf(text);
                throw errorCode == "invalid_grant"
                    ? new CalendlyAccessRevokedException($"Calendly answered {(int)response.StatusCode} {errorCode}.")
                    : new CalendlyOAuthException($"Calendly answered {(int)response.StatusCode} {errorCode}.");
            }

            try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); }
            catch (JsonException ex) { throw new CalendlyOAuthException("Calendly's answer couldn't be read.", ex); }
        }
    }

    private static string ErrorCodeOf(string text)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(text);
            return body.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String ? error.GetString()! : "(no error code)";
        }
        catch (JsonException) { return "(no error code)"; }
    }
}
