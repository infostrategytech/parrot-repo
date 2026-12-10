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
    private const string BusyFields = "nextPageToken,timeZone,items(status,transparency,eventType,start,end,attendees(self,responseStatus))";

    // A window is at most 12 hours, so one page of 250 nearly always does; the cap only bounds a runaway.
    private const int MaxBusyPages = 10;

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

    // Read from the events list rather than freeBusy: freeBusy needs a scope Parrot doesn't ask for, while the events
    // list works with calendar.events and calendar.events.owned. Only the fields that decide busy-ness are asked for,
    // so no titles or attendee emails come back.
    public async Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> ListBusyPeriodsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        DateTime from = DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc);
        DateTime to = DateTime.SpecifyKind(toUtc, DateTimeKind.Utc);
        List<(DateTime, DateTime)> result = [];
        string? pageToken = null;
        for (int page = 0; page < MaxBusyPages; page++)
        {
            string url = $"{Events}?timeMin={Uri.EscapeDataString(Rfc3339Utc(from))}&timeMax={Uri.EscapeDataString(Rfc3339Utc(to))}"
                + $"&singleEvents=true&maxResults=250&fields={Uri.EscapeDataString(BusyFields)}"
                + (pageToken is null ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            (HttpStatusCode status, JsonDocument answer) = await SendAsync(request, ct);
            using (answer)
            {
                ThrowIfFailed(status, answer);
                AddBusyPeriods(answer.RootElement, from, to, result);
                pageToken = Text(answer.RootElement, "nextPageToken");
            }

            if (string.IsNullOrEmpty(pageToken))
            {
                break;
            }
        }

        return result;
    }

    private static void AddBusyPeriods(JsonElement root, DateTime from, DateTime to, List<(DateTime, DateTime)> result)
    {
        if (!root.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        TimeZoneInfo zone = Text(root, "timeZone") is { Length: > 0 } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? found)
            ? found
            : TimeZoneInfo.Utc;
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (!MakesBusy(item) || TimeOf(item, "start", zone) is not { } start || TimeOf(item, "end", zone) is not { } end)
            {
                continue;
            }

            // Clipped to the window asked about, as freeBusy did.
            DateTime startsAt = start < from ? from : start;
            DateTime endsAt = end > to ? to : end;
            if (endsAt > startsAt)
            {
                result.Add((DateTime.SpecifyKind(startsAt, DateTimeKind.Unspecified), DateTime.SpecifyKind(endsAt, DateTimeKind.Unspecified)));
            }
        }
    }

    // Leaves out what Google's own free/busy leaves out: cancelled, marked "free", working location, and invitations
    // the account declined.
    private static bool MakesBusy(JsonElement item)
    {
        if (Text(item, "status") == "cancelled" || Text(item, "transparency") == "transparent" || Text(item, "eventType") == "workingLocation")
        {
            return false;
        }

        if (item.TryGetProperty("attendees", out JsonElement attendees) && attendees.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement attendee in attendees.EnumerateArray())
            {
                if (attendee.TryGetProperty("self", out JsonElement self) && self.ValueKind == JsonValueKind.True)
                {
                    return Text(attendee, "responseStatus") != "declined";
                }
            }
        }

        return true;
    }

    // A timed event has dateTime with an offset; an all-day one has only a date, read as midnight in the calendar's zone.
    private static DateTime? TimeOf(JsonElement item, string property, TimeZoneInfo zone)
    {
        if (!item.TryGetProperty(property, out JsonElement bound))
        {
            return null;
        }

        if (Text(bound, "dateTime") is { } dateTime
            && DateTimeOffset.TryParse(dateTime, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at))
        {
            return at.UtcDateTime;
        }

        if (Text(bound, "date") is { } date
            && DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day))
        {
            return TimeZoneInfo.ConvertTimeToUtc(day, zone);
        }

        return null;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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
