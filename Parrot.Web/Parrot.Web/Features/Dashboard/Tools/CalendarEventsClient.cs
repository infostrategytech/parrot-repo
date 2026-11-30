using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.Tools;

/// <summary>NotConnected: the owner connects Google Calendar on the Tools page; NeedsAttention: they reconnect it there.</summary>
public enum CalendarStatus { NotConnected, Connected, NeedsAttention }

/// <summary>An event added to Google Calendar. StartsAt and EndsAt are UTC; Link opens it in Google Calendar.</summary>
public sealed record CalendarEvent(Guid Id, string Title, DateTime StartsAt, DateTime EndsAt, string TimeZone, string? Link);

/// <summary>What the inbox's form sends: StartsAt is the wall-clock time in TimeZone (the person's browser zone).</summary>
public sealed record NewCalendarEvent(Guid RequestId, string Title, DateTime StartsAt, int DurationMinutes, string TimeZone, string? Notes);

/// <summary>
/// Adding events to the workspace's Google Calendar from a conversation (api/calendar-events). Available with the
/// Tools switch (Tools__Enabled). Failures throw the ApiException the screens show the message of.
/// </summary>
public sealed class CalendarEventsClient(HttpClient http, AuthState auth, ToolsOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public bool Available => options.Enabled;

    public async Task<CalendarStatus> StatusAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Get, "api/calendar-events/status");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return (await ReadAsync<StatusReply>(response, ct)).Status;
    }

    public async Task<CalendarEvent> CreateAsync(Guid connectionId, string sender, NewCalendarEvent calendarEvent, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Post, $"api/conversations/{connectionId}/calendar-events?sender={Uri.EscapeDataString(sender)}");
        request.Content = JsonContent.Create(new
        {
            requestId = calendarEvent.RequestId,
            title = calendarEvent.Title,
            // The wall-clock time with no offset: the API reads it in timeZone.
            startsAt = calendarEvent.StartsAt.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            durationMinutes = calendarEvent.DurationMinutes,
            timeZone = calendarEvent.TimeZone,
            notes = calendarEvent.Notes,
        }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync<CalendarEvent>(response, ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await response.EnsureApiSuccessAsync();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    private HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        string token = auth.CurrentUser?.Token
            ?? throw new InvalidOperationException("Calendar events are only reachable while signed in.");
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private sealed record StatusReply(CalendarStatus Status);
}
