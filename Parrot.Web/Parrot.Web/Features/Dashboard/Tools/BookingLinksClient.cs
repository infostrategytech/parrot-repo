using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.Tools;

/// <summary>An event type the workspace can book, from the connected Calendly account.</summary>
public sealed record BookingEventType(string Uri, string Name, int DurationMinutes, bool Hidden, bool Paid);

/// <summary>A booking link returned from the API: either a one-time scheduling link or the event type's permanent URL.</summary>
public sealed record BookingLink(string Url, string EventTypeName, bool IsOneTimeLink);

/// <summary>
/// Creating Calendly booking links from a conversation (api/tools/booking-links). Offered when
/// Tools__Enabled is true and the workspace has a connected Calendly account that is not pending setup.
/// Failures throw the ApiException the screens show the message of.
/// </summary>
public sealed class BookingLinksClient(HttpClient http, AuthState auth, ToolsOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public bool Available => options.Enabled;

    /// <summary>Returns the workspace's Calendly event types, or null when Calendly is not connected.</summary>
    public async Task<CalendlyStatus?> GetStatusAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Get, "api/tools/calendly/status");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
        StatusReply? reply = await response.Content.ReadFromJsonAsync<StatusReply>(Json, ct);
        if (reply is null || !reply.Connected) return null;
        return new CalendlyStatus(reply.BooksInChat, reply.EventTypes ?? []);
    }

    /// <summary>Creates a booking link for the given event type URI.</summary>
    public async Task<BookingLink> CreateAsync(string eventTypeUri, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Post, "api/tools/booking-links");
        request.Content = JsonContent.Create(new { eventTypeUri }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync<BookingLink>(response, ct);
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
            ?? throw new InvalidOperationException("Booking links are only reachable while signed in.");
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private sealed record StatusReply(bool Connected, bool BooksInChat, IReadOnlyList<BookingEventType>? EventTypes);
}

/// <summary>Calendly status for a workspace: whether scheduling links are supported and which event types are configured.</summary>
public sealed record CalendlyStatus(bool BooksInChat, IReadOnlyList<BookingEventType> EventTypes);
