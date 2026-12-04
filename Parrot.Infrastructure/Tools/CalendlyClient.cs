using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Calendly's REST API over plain HTTP. Failures are reported by status and Calendly's error type only: an answer can
/// repeat event details, so they're never put in log messages.
/// </summary>
public sealed class CalendlyClient(HttpClient http) : ICalendlyClient
{
    private const string BaseUrl = "https://api.calendly.com";

    public async Task<CalendlyUser> GetCurrentUserAsync(string accessToken, CancellationToken ct)
    {
        (HttpStatusCode status, JsonDocument body) = await GetAsync("users/me", accessToken, ct);
        using (body)
        {
            ThrowIfFailed(status, body);
            JsonElement resource = body.RootElement.GetProperty("resource");
            return new CalendlyUser(
                resource.GetProperty("uri").GetString() ?? string.Empty,
                resource.GetProperty("email").GetString() ?? string.Empty,
                resource.GetProperty("current_organization").GetString() ?? string.Empty);
        }
    }

    public async Task<IReadOnlyList<CalendlyEventType>> GetEventTypesAsync(string accessToken, string userUri, CancellationToken ct)
    {
        string path = $"event_types?user={Uri.EscapeDataString(userUri)}&count=100&active=true";
        (HttpStatusCode status, JsonDocument body) = await GetAsync(path, accessToken, ct);
        using (body)
        {
            ThrowIfFailed(status, body);
            List<CalendlyEventType> results = [];
            if (!body.RootElement.TryGetProperty("collection", out JsonElement collection)) return results;
            foreach (JsonElement item in collection.EnumerateArray())
            {
                string uri = item.TryGetProperty("uri", out JsonElement u) ? u.GetString() ?? string.Empty : string.Empty;
                string name = item.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
                string schedulingUrl = item.TryGetProperty("scheduling_url", out JsonElement su) ? su.GetString() ?? string.Empty : string.Empty;
                int duration = item.TryGetProperty("duration", out JsonElement d) && d.TryGetInt32(out int dv) ? dv : 0;
                bool active = item.TryGetProperty("active", out JsonElement a) && a.GetBoolean();
                bool secret = item.TryGetProperty("secret", out JsonElement s) && s.GetBoolean();
                bool paid = item.TryGetProperty("kind", out JsonElement k) && k.GetString() == "group"; // Calendly marks paid types differently

                if (!string.IsNullOrEmpty(uri) && !string.IsNullOrEmpty(name))
                {
                    results.Add(new CalendlyEventType(uri, name, schedulingUrl, duration, active, secret, paid));
                }
            }

            return results;
        }
    }

    public async Task<CalendlySchedulingLink> CreateSchedulingLinkAsync(string accessToken, string eventTypeUri, CancellationToken ct)
    {
        object requestBody = new { max_event_count = 1, owner = eventTypeUri, owner_type = "EventType" };
        using HttpRequestMessage request = new(HttpMethod.Post, $"{BaseUrl}/scheduling_links")
        {
            Content = JsonContent.Create(requestBody),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        (HttpStatusCode status, JsonDocument body) = await SendAsync(request, ct);
        using (body)
        {
            ThrowIfFailed(status, body);
            string? url = body.RootElement.TryGetProperty("resource", out JsonElement res) && res.TryGetProperty("booking_url", out JsonElement bu) ? bu.GetString() : null;
            return new CalendlySchedulingLink(url ?? string.Empty);
        }
    }

    private async Task<(HttpStatusCode Status, JsonDocument Body)> GetAsync(string path, string accessToken, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"{BaseUrl}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await SendAsync(request, ct);
    }

    private async Task<(HttpStatusCode Status, JsonDocument Body)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new CalendlyException(CalendlyFailure.Busy, "Calendly couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new CalendlyException(CalendlyFailure.Busy, "Calendly didn't answer in time.", ex);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            try { return (response.StatusCode, JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text)); }
            catch (JsonException) { return (response.StatusCode, JsonDocument.Parse("{}")); }
        }
    }

    private static void ThrowIfFailed(HttpStatusCode status, JsonDocument body)
    {
        if ((int)status is >= 200 and < 300) return;

        string title = body.RootElement.TryGetProperty("title", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
        CalendlyFailure failure = status switch
        {
            HttpStatusCode.Unauthorized => CalendlyFailure.TokenRejected,
            HttpStatusCode.Forbidden when title.Contains("upgrade", StringComparison.OrdinalIgnoreCase)
                || title.Contains("plan", StringComparison.OrdinalIgnoreCase) => CalendlyFailure.PlanNotSupported,
            HttpStatusCode.Forbidden => CalendlyFailure.AccessLost,
            HttpStatusCode.TooManyRequests => CalendlyFailure.Busy,
            _ when (int)status >= 500 => CalendlyFailure.Busy,
            _ => CalendlyFailure.Failed,
        };
        throw new CalendlyException(failure, $"Calendly answered {(int)status}.");
    }
}
