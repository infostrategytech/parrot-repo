using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Google Calendar's events API over plain HTTP, for the account's main calendar ("primary"). Failures are reported
/// by status and Google's reason only: an answer can repeat the event's details, which stay out of logs.
/// </summary>
public sealed class GoogleCalendarClient(HttpClient http) : IGoogleCalendarClient
{
    private const string Events = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
    private const string FreeBusy = "https://www.googleapis.com/calendar/v3/freeBusy";

    public async Task<string?> InsertEventAsync(string accessToken, GoogleCalendarEvent calendarEvent, CancellationToken ct)
    {
        object body = new
        {
            id = calendarEvent.Id,
            summary = calendarEvent.Summary,
            description = calendarEvent.Description,
            start = new { dateTime = WallClock(calendarEvent.Start), timeZone = calendarEvent.TimeZone },
            end = new { dateTime = WallClock(calendarEvent.End), timeZone = calendarEvent.TimeZone },
        };
        using HttpRequestMessage insert = new(HttpMethod.Post, Events) { Content = JsonContent.Create(body) };
        insert.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        (HttpStatusCode status, JsonDocument answer) = await SendAsync(insert, ct);
        using (answer)
        {
            if (status == HttpStatusCode.Conflict)
            {
                // Already there with this id: an earlier try of the same request got through. Read its link.
                using HttpRequestMessage get = new(HttpMethod.Get, $"{Events}/{Uri.EscapeDataString(calendarEvent.Id)}");
                get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                (HttpStatusCode found, JsonDocument existing) = await SendAsync(get, ct);
                using (existing)
                {
                    ThrowIfFailed(found, existing);
                    return LinkOf(existing);
                }
            }

            ThrowIfFailed(status, answer);
            return LinkOf(answer);
        }
    }

    public async Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        string url = $"{Events}/{Uri.EscapeDataString(eventId)}";
        using HttpRequestMessage delete = new(HttpMethod.Delete, url);
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        (HttpStatusCode status, JsonDocument answer) = await SendAsync(delete, ct);
        using (answer)
        {
            // 404 means already gone — treat as success (idempotent).
            if (status == HttpStatusCode.NotFound)
            {
                return;
            }

            // 204 No Content on success; SendAsync gives "{}" for empty bodies.
            if (status == HttpStatusCode.NoContent || (int)status is >= 200 and < 300)
            {
                return;
            }

            ThrowIfFailed(status, answer);
        }
    }

    public async Task UpdateEventTimesAsync(string accessToken, string eventId, DateTime start, DateTime end, string timeZone, CancellationToken ct)
    {
        string url = $"{Events}/{Uri.EscapeDataString(eventId)}";
        object body = new
        {
            start = new { dateTime = WallClock(start), timeZone },
            end = new { dateTime = WallClock(end), timeZone },
        };
        using HttpRequestMessage patch = new(HttpMethod.Patch, url) { Content = JsonContent.Create(body) };
        patch.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        (HttpStatusCode status, JsonDocument answer) = await SendAsync(patch, ct);
        using (answer)
        {
            ThrowIfFailed(status, answer);
        }
    }

    public async Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> ListBusyPeriodsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        object body = new
        {
            timeMin = Rfc3339Utc(fromUtc),
            timeMax = Rfc3339Utc(toUtc),
            items = new[] { new { id = "primary" } },
        };
        using HttpRequestMessage request = new(HttpMethod.Post, FreeBusy) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        (HttpStatusCode status, JsonDocument answer) = await SendAsync(request, ct);
        using (answer)
        {
            ThrowIfFailed(status, answer);
            return ParseBusyPeriods(answer);
        }
    }

    private static IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> ParseBusyPeriods(JsonDocument answer)
    {
        List<(DateTime, DateTime)> result = [];
        if (!answer.RootElement.TryGetProperty("calendars", out JsonElement calendars)
            || !calendars.TryGetProperty("primary", out JsonElement primary)
            || !primary.TryGetProperty("busy", out JsonElement busy))
        {
            return result;
        }

        foreach (JsonElement period in busy.EnumerateArray())
        {
            if (period.TryGetProperty("start", out JsonElement start) && period.TryGetProperty("end", out JsonElement end)
                && DateTimeOffset.TryParse(start.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset s)
                && DateTimeOffset.TryParse(end.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset e))
            {
                result.Add((s.UtcDateTime, e.UtcDateTime));
            }
        }

        return result;
    }

    // Google reads a dateTime without an offset as a time in the event's timeZone.
    private static string WallClock(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Rfc3339Utc(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? LinkOf(JsonDocument answer) =>
        answer.RootElement.TryGetProperty("htmlLink", out JsonElement link) ? link.GetString() : null;

    private static void ThrowIfFailed(HttpStatusCode status, JsonDocument answer)
    {
        if ((int)status is >= 200 and < 300)
        {
            return;
        }

        string reason = ReasonOf(answer);
        GoogleCalendarFailure failure = (status, reason) switch
        {
            (HttpStatusCode.TooManyRequests, _) => GoogleCalendarFailure.Busy,
            (HttpStatusCode.Forbidden, "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded") => GoogleCalendarFailure.Busy,
            (HttpStatusCode.Unauthorized, _) => GoogleCalendarFailure.TokenRejected,
            (HttpStatusCode.Forbidden, "insufficientPermissions" or "forbidden" or "accessNotConfigured") => GoogleCalendarFailure.AccessLost,
            (HttpStatusCode.NotFound, _) => GoogleCalendarFailure.AccessLost,
            (>= HttpStatusCode.InternalServerError, _) => GoogleCalendarFailure.Busy,
            _ => GoogleCalendarFailure.Failed,
        };
        throw new GoogleCalendarException(failure, $"Google Calendar answered {(int)status} {reason}.");
    }

    private static string ReasonOf(JsonDocument answer)
    {
        JsonElement root = answer.RootElement;
        if (root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
            && errors[0].TryGetProperty("reason", out JsonElement reason))
        {
            return reason.GetString() ?? "(no reason)";
        }

        return "(no reason)";
    }

    private async Task<(HttpStatusCode Status, JsonDocument Answer)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new GoogleCalendarException(GoogleCalendarFailure.Busy, "Google Calendar couldn't be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new GoogleCalendarException(GoogleCalendarFailure.Busy, "Google Calendar didn't answer in time.", ex);
        }

        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            try
            {
                return (response.StatusCode, JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text));
            }
            catch (JsonException)
            {
                return (response.StatusCode, JsonDocument.Parse("{}"));
            }
        }
    }
}
