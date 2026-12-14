using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Cal.com's API v2 over plain HTTP. Each endpoint has its own cal-api-version: without it Cal.com quietly answers
/// with an older shape. Failures are reported by status only: an answer can repeat account details, so they're never
/// put in log messages.
/// </summary>
public sealed class CalComClient(HttpClient http) : ICalComClient
{
    private const string BaseUrl = "https://api.cal.com/v2";

    /// <summary>The version of GET /v2/event-types this parser reads.</summary>
    public const string EventTypesVersion = "2026-06-12";

    public async Task<CalComUser> GetCurrentUserAsync(string accessToken, CancellationToken ct)
    {
        using JsonDocument body = await GetAsync("me", null, accessToken, ct);
        JsonElement data = Data(body);
        string username = StringOf(data, "username") ?? string.Empty;
        if (string.IsNullOrEmpty(username))
        {
            // Event types are looked up by username, so an account without one can't be used.
            throw new CalComException(CalComFailure.Failed, "Cal.com's account answer had no username.");
        }

        return new CalComUser(username, StringOf(data, "email") ?? string.Empty, StringOf(data, "timeZone"));
    }

    public async Task<IReadOnlyList<CalComEventType>> GetEventTypesAsync(string accessToken, string username, CancellationToken ct)
    {
        using JsonDocument body = await GetAsync($"event-types?username={Uri.EscapeDataString(username)}", EventTypesVersion, accessToken, ct);
        JsonElement data = Data(body);
        JsonElement list = data.ValueKind == JsonValueKind.Array
            ? data
            : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("eventTypes", out JsonElement nested) && nested.ValueKind == JsonValueKind.Array
                ? nested
                : default;

        List<CalComEventType> results = [];
        if (list.ValueKind != JsonValueKind.Array) return results;

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out JsonElement idElement) || !idElement.TryGetInt64(out long id)) continue;
            string slug = StringOf(item, "slug") ?? string.Empty;
            string name = StringOf(item, "title") ?? slug;
            if (string.IsNullOrEmpty(name)) continue;

            int duration = item.TryGetProperty("lengthInMinutes", out JsonElement length) && length.TryGetInt32(out int minutes) ? minutes : 0;
            bool hidden = item.TryGetProperty("hidden", out JsonElement h) && h.ValueKind == JsonValueKind.True;
            string bookingUrl = StringOf(item, "bookingUrl") is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && parsed.Scheme == Uri.UriSchemeHttps
                ? url
                : string.IsNullOrEmpty(slug) ? string.Empty : $"https://cal.com/{Uri.EscapeDataString(username)}/{Uri.EscapeDataString(slug)}";

            results.Add(new CalComEventType(id, slug, name, duration, bookingUrl, hidden));
        }

        return results;
    }

    private async Task<JsonDocument> GetAsync(string path, string? apiVersion, string accessToken, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"{BaseUrl}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (apiVersion is not null) request.Headers.Add("cal-api-version", apiVersion);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new CalComException(CalComFailure.Busy, "Cal.com couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new CalComException(CalComFailure.Busy, "Cal.com didn't answer in time.", ex);
        }

        using (response)
        {
            HttpStatusCode status = response.StatusCode;
            if ((int)status is < 200 or >= 300)
            {
                CalComFailure failure = status switch
                {
                    HttpStatusCode.Unauthorized => CalComFailure.TokenRejected,
                    HttpStatusCode.Forbidden => CalComFailure.AccessLost,
                    HttpStatusCode.TooManyRequests => CalComFailure.Busy,
                    _ when (int)status >= 500 => CalComFailure.Busy,
                    _ => CalComFailure.Failed,
                };
                throw new CalComException(failure, string.Create(CultureInfo.InvariantCulture, $"Cal.com answered {(int)status}."));
            }

            string text = await response.Content.ReadAsStringAsync(ct);
            try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); }
            catch (JsonException ex) { throw new CalComException(CalComFailure.Failed, "Cal.com's answer couldn't be read.", ex); }
        }
    }

    // Cal.com answers { status, data }.
    private static JsonElement Data(JsonDocument body) =>
        body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("data", out JsonElement data) ? data : default;

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
