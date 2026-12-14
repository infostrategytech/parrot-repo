using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

    /// <summary>The versions the booking calls are written against.</summary>
    public const string SlotsVersion = "2024-09-04";
    public const string BookingsVersion = "2026-02-25";
    public const string ListBookingsVersion = "2026-05-01";

    // Our request id on the booking, so a retry after a lost answer finds the booking instead of making another.
    private const string RequestIdKey = "parrotRequestId";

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

    public async Task<IReadOnlyList<DateTime>> GetAvailableStartsAsync(string accessToken, long eventTypeId, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        string path = string.Create(CultureInfo.InvariantCulture,
            $"slots?eventTypeId={eventTypeId}&start={Uri.EscapeDataString(Iso(fromUtc))}&end={Uri.EscapeDataString(Iso(toUtc))}&format=range");
        using JsonDocument body = (await SendAsync(HttpMethod.Get, path, SlotsVersion, null, accessToken, ct))!;
        JsonElement data = Data(body);

        // Keyed by date: { "2050-09-05": [ { "start": ..., "end": ... } ] }.
        List<DateTime> starts = [];
        if (data.ValueKind != JsonValueKind.Object) return starts;
        foreach (JsonProperty day in data.EnumerateObject())
        {
            if (day.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (JsonElement slot in day.Value.EnumerateArray())
            {
                string? text = slot.ValueKind == JsonValueKind.String ? slot.GetString() : StringOf(slot, "start");
                if (TryUtc(text, out DateTime start) && start >= fromUtc && start < toUtc) starts.Add(start);
            }
        }

        starts.Sort();
        return starts;
    }

    public async Task<CalComBooking> CreateBookingAsync(string accessToken, CalComNewBooking booking, CancellationToken ct)
    {
        Dictionary<string, object> attendee = new() { ["name"] = booking.AttendeeName, ["timeZone"] = booking.AttendeeTimeZone };
        if (booking.AttendeeEmail is { Length: > 0 } email) attendee["email"] = email;
        if (booking.AttendeePhone is { Length: > 0 } phone) attendee["phoneNumber"] = phone;

        Dictionary<string, object> payload = new()
        {
            ["start"] = Iso(booking.StartUtc),
            ["eventTypeId"] = booking.EventTypeId,
            ["attendee"] = attendee,
            ["metadata"] = new Dictionary<string, string> { [RequestIdKey] = booking.RequestId.ToString("N") },
        };
        if (booking.Notes is { Length: > 0 } notes) payload["bookingFieldsResponses"] = new Dictionary<string, string> { ["notes"] = notes };

        using JsonDocument body = (await SendAsync(HttpMethod.Post, "bookings", BookingsVersion, payload, accessToken, ct))!;
        return ReadBooking(Data(body)) ?? throw new CalComException(CalComFailure.Failed, "Cal.com's booking answer couldn't be read.");
    }

    public async Task<CalComBooking?> FindBookingAsync(string accessToken, long eventTypeId, DateTime startUtc, Guid requestId, CancellationToken ct)
    {
        // A narrow window around the start, for one event type: a handful of bookings at most.
        string path = string.Create(CultureInfo.InvariantCulture,
            $"bookings?eventTypeId={eventTypeId}&afterStart={Uri.EscapeDataString(Iso(startUtc.AddMinutes(-1)))}&beforeEnd={Uri.EscapeDataString(Iso(startUtc.AddDays(1)))}");
        using JsonDocument body = (await SendAsync(HttpMethod.Get, path, ListBookingsVersion, null, accessToken, ct))!;
        JsonElement data = Data(body);
        if (data.ValueKind != JsonValueKind.Array) return null;

        string wanted = requestId.ToString("N");
        foreach (JsonElement item in data.EnumerateArray())
        {
            if (item.TryGetProperty("metadata", out JsonElement metadata) && StringOf(metadata, RequestIdKey) == wanted)
            {
                return ReadBooking(item);
            }
        }

        return null;
    }

    public async Task<CalComBooking?> GetBookingAsync(string accessToken, string uid, CancellationToken ct)
    {
        using JsonDocument? body = await SendAsync(HttpMethod.Get, $"bookings/{Uri.EscapeDataString(uid)}", BookingsVersion, null, accessToken, ct, notFoundIsNull: true);
        return body is null ? null : ReadBooking(Data(body));
    }

    public async Task CancelBookingAsync(string accessToken, string uid, CancellationToken ct)
    {
        Dictionary<string, string> payload = new() { ["cancellationReason"] = "Cancelled from the conversation." };
        using JsonDocument? _ = await SendAsync(HttpMethod.Post, $"bookings/{Uri.EscapeDataString(uid)}/cancel", BookingsVersion, payload, accessToken, ct);
    }

    public async Task<CalComBooking> RescheduleBookingAsync(string accessToken, string uid, DateTime startUtc, string? rescheduledBy, CancellationToken ct)
    {
        Dictionary<string, string> payload = new() { ["start"] = Iso(startUtc), ["reschedulingReason"] = "Moved from the conversation." };
        if (rescheduledBy is { Length: > 0 } by) payload["rescheduledBy"] = by;

        using JsonDocument body = (await SendAsync(HttpMethod.Post, $"bookings/{Uri.EscapeDataString(uid)}/reschedule", BookingsVersion, payload, accessToken, ct))!;
        return ReadBooking(Data(body)) ?? throw new CalComException(CalComFailure.Failed, "Cal.com's reschedule answer couldn't be read.");
    }

    private Task<JsonDocument> GetAsync(string path, string? apiVersion, string accessToken, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, path, apiVersion, null, accessToken, ct)!;

    private async Task<JsonDocument?> SendAsync(
        HttpMethod method, string path, string? apiVersion, object? payload, string accessToken, CancellationToken ct, bool notFoundIsNull = false)
    {
        using HttpRequestMessage request = new(method, $"{BaseUrl}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (apiVersion is not null) request.Headers.Add("cal-api-version", apiVersion);
        if (payload is not null) request.Content = JsonContent.Create(payload);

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
            if (status == HttpStatusCode.NotFound && notFoundIsNull) return null;
            if ((int)status is < 200 or >= 300)
            {
                CalComFailure failure = status switch
                {
                    HttpStatusCode.Unauthorized => CalComFailure.TokenRejected,
                    HttpStatusCode.Forbidden => CalComFailure.AccessLost,
                    HttpStatusCode.TooManyRequests => CalComFailure.Busy,
                    _ when (int)status >= 500 => CalComFailure.Busy,
                    HttpStatusCode.BadRequest or HttpStatusCode.Conflict when IsSlotTaken(await response.Content.ReadAsStringAsync(ct)) => CalComFailure.SlotTaken,
                    _ => CalComFailure.Failed,
                };
                throw new CalComException(failure, string.Create(CultureInfo.InvariantCulture, $"Cal.com answered {(int)status}."));
            }

            string text = await response.Content.ReadAsStringAsync(ct);
            try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text); }
            catch (JsonException ex) { throw new CalComException(CalComFailure.Failed, "Cal.com's answer couldn't be read.", ex); }
        }
    }

    // Cal.com says so in words only: "User either already has booking at this time or is not available",
    // "No available users found." Read here and never logged.
    private static bool IsSlotTaken(string body) =>
        body.Contains("not available", StringComparison.OrdinalIgnoreCase)
        || body.Contains("already has booking", StringComparison.OrdinalIgnoreCase)
        || body.Contains("no available users", StringComparison.OrdinalIgnoreCase);

    private static CalComBooking? ReadBooking(JsonElement item)
    {
        // A recurring event type answers with a list; the first is the one asked for.
        if (item.ValueKind == JsonValueKind.Array) item = item.EnumerateArray().FirstOrDefault();
        string? uid = StringOf(item, "uid");
        if (string.IsNullOrEmpty(uid) || !TryUtc(StringOf(item, "start"), out DateTime start) || !TryUtc(StringOf(item, "end"), out DateTime end)) return null;
        return new CalComBooking(uid, start, end, StringOf(item, "status")?.ToLowerInvariant());
    }

    private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static bool TryUtc(string? text, out DateTime utc)
    {
        bool parsed = DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset value);
        utc = parsed ? value.UtcDateTime : default;
        return parsed;
    }

    // Cal.com answers { status, data }.
    private static JsonElement Data(JsonDocument body) =>
        body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("data", out JsonElement data) ? data : default;

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
