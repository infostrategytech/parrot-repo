using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Parrot.Application.Auth;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Mcp;

/// <summary>
/// The agent's scheduling tools: check whether the workspace has a scheduling provider connected, and book,
/// cancel or reschedule an appointment from a conversation. Routes to Google Calendar or Calendly based on
/// what the workspace has connected. The workspace always comes from the agent's service token.
/// </summary>
[McpServerToolType]
public sealed class SchedulingTools(
    CalendarEventService calendarEvents,
    BookingLinkService bookingLinks,
    IAgentSchedulingProvider provider,
    IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [McpServerTool(Name = "get_calendar_status", Title = "Scheduling tool status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Whether the workspace has a scheduling tool connected. "
        + "Call it before offering to book an appointment; don't offer to book when status isn't \"connected\". "
        + "status: \"connected\" (you can book), \"not_connected\" (the owner hasn't connected a tool on the Tools page), "
        + "or \"needs_attention\" (the owner needs to reconnect the tool on the Tools page). "
        + "When connected, provider is either \"google_calendar\" (call create_calendar_event to book) "
        + "or \"calendly\" (call get_calendly_event_types then create_booking_link to book).")]
    public async Task<JsonElement> GetCalendarStatus(CancellationToken ct = default)
    {
        string workspace = Workspace();
        string? schedulingProvider = await provider.GetAsync(workspace, AgentId(), ct);

        if (schedulingProvider == ToolCatalog.GoogleCalendar)
        {
            CalendarStatusResponse response = await calendarEvents.GetStatusAsync(workspace, ct);
            string status = response.Status switch
            {
                CalendarStatus.Connected => "connected",
                CalendarStatus.NeedsAttention => "needs_attention",
                _ => "not_connected",
            };
            return response.Status == CalendarStatus.Connected
                ? JsonSerializer.SerializeToElement(new { status, provider = "google_calendar" }, Json)
                : JsonSerializer.SerializeToElement(new { status }, Json);
        }

        if (schedulingProvider == ToolCatalog.Calendly)
        {
            CalendlyStatusResponse response = await bookingLinks.GetStatusAsync(workspace, ct);
            return response.Connected
                ? JsonSerializer.SerializeToElement(new { status = "connected", provider = "calendly" }, Json)
                : JsonSerializer.SerializeToElement(new { status = "not_connected" }, Json);
        }

        return JsonSerializer.SerializeToElement(new { status = "not_connected" }, Json);
    }

    [McpServerTool(Name = "get_calendly_event_types", Title = "Calendly event types", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Lists the event types available for booking on the workspace's Calendly account. "
        + "Only call when get_calendar_status returns provider: \"calendly\". "
        + "Call this before create_booking_link to find the right event_type_uri. "
        + "Returns event_types, each with uri, name, and duration_minutes.")]
    public async Task<JsonElement> GetCalendlyEventTypes(CancellationToken ct = default)
    {
        CalendlyStatusResponse response = await bookingLinks.GetStatusAsync(Workspace(), ct);
        if (!response.Connected)
        {
            throw new McpException("Calendly isn't connected. The owner can connect it on the Tools page.");
        }

        var eventTypes = response.EventTypes
            .Where(e => !e.Hidden)
            .Select(e => new { uri = e.Uri, name = e.Name, duration_minutes = e.DurationMinutes });
        return JsonSerializer.SerializeToElement(new { event_types = eventTypes }, Json);
    }

    [McpServerTool(Name = "create_booking_link", Title = "Create Calendly booking link", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Creates a one-time scheduling link for a customer to pick their own time on Calendly. "
        + "Only call when get_calendar_status returns provider: \"calendly\". "
        + "Call get_calendly_event_types first to get the event type uri. "
        + "Returns booking_url — share this link with the customer so they can choose their slot. "
        + "Falls back to the event type's permanent scheduling URL when the workspace's Calendly plan doesn't support one-time links.")]
    public async Task<JsonElement> CreateBookingLink(
        [Description("The uri of the event type to book, from get_calendly_event_types.")] string event_type_uri,
        CancellationToken ct = default)
    {
        try
        {
            BookingLinkResponse link = await bookingLinks.CreateAsync(Workspace(), event_type_uri, ct);
            return JsonSerializer.SerializeToElement(
                new { booking_url = link.Url, event_type_name = link.EventTypeName, is_one_time_link = link.IsOneTimeLink },
                Json);
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "create_calendar_event", Title = "Book an appointment", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Adds an appointment to the workspace's Google Calendar from the open conversation. "
        + "Only call when get_calendar_status returns provider: \"google_calendar\". "
        + "The customer is not notified or invited; the team sees a note in the conversation with the event details and a link. "
        + "start_unix is the Unix timestamp (whole seconds, UTC) for when the event starts. "
        + "Returns the Google Calendar link; share it with the customer when they'd find it useful. "
        + "On a 503 (Google busy), wait a moment and retry with the same request_id to avoid a duplicate event.")]
    public async Task<JsonElement> CreateCalendarEvent(
        [Description("The conversation's connection id.")] Guid connection_id,
        [Description("The customer's sender id in this conversation.")] string sender,
        [Description("The event title, such as \"Appointment with Amaka\".")] string title,
        [Description("When the event starts, as a Unix timestamp (whole seconds, UTC).")] long start_unix,
        [Description("How long it lasts in minutes, 5 to 720. Defaults to 60.")] int duration_minutes = 60,
        [Description("Notes for the calendar event, such as what it's for. Up to 4000 characters. Leave out when you have nothing to add.")] string? notes = null,
        [Description("A UUID you chose for this event. Pass the same value if you retry on a 503, to avoid a duplicate event. Leave out to let the server pick one.")] string? request_id = null,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        DateTime startsAt = DateTime.UnixEpoch.AddSeconds(start_unix);
        Guid requestId = Guid.TryParse(request_id, out Guid parsed) ? parsed : Guid.NewGuid();
        CreateCalendarEventRequest request = new(requestId, title, startsAt, duration_minutes, "UTC", notes);
        try
        {
            CalendarEventResponse created = await calendarEvents.CreateAsync(Workspace(), null, agent_name ?? "Agent", connection_id, sender, request, ct);
            long startsAtUnix = new DateTimeOffset(created.StartsAt, TimeSpan.Zero).ToUnixTimeSeconds();
            long endsAtUnix = new DateTimeOffset(created.EndsAt, TimeSpan.Zero).ToUnixTimeSeconds();
            return JsonSerializer.SerializeToElement(
                new { event_id = created.Id, title = created.Title, starts_at_unix = startsAtUnix, ends_at_unix = endsAtUnix, link = created.Link },
                Json);
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException)
        {
            throw new McpException(ex.Message);
        }
        catch (ServiceUnavailableException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "cancel_calendar_event", Title = "Cancel an appointment", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Cancels an appointment that was previously booked with create_calendar_event. "
        + "Only call when get_calendar_status returns provider: \"google_calendar\". "
        + "Removes it from Google Calendar and leaves a cancellation note in the original conversation. "
        + "Safe to call more than once on the same event_id — calling it on an already-cancelled event does nothing. "
        + "On a 503 (Google busy), wait a moment and retry.")]
    public async Task<JsonElement> CancelCalendarEvent(
        [Description("The event_id returned by create_calendar_event.")] Guid event_id,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        try
        {
            await calendarEvents.CancelAsync(Workspace(), null, agent_name ?? "Agent", event_id, ct);
            return JsonSerializer.SerializeToElement(new { cancelled = true, event_id }, Json);
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException)
        {
            throw new McpException(ex.Message);
        }
        catch (ServiceUnavailableException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "reschedule_calendar_event", Title = "Reschedule an appointment", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Moves an existing appointment to a new time. "
        + "Only call when get_calendar_status returns provider: \"google_calendar\". "
        + "Updates Google Calendar and leaves a rescheduling note in the original conversation. "
        + "new_start_unix is the new start time as a Unix timestamp (whole seconds, UTC). "
        + "Returns the updated event details; share the link with the customer when they'd find it useful. "
        + "On a 503 (Google busy), wait a moment and retry.")]
    public async Task<JsonElement> RescheduleCalendarEvent(
        [Description("The event_id returned by create_calendar_event.")] Guid event_id,
        [Description("The new start time, as a Unix timestamp (whole seconds, UTC).")] long new_start_unix,
        [Description("How long it lasts in minutes, 5 to 720. Defaults to 60.")] int duration_minutes = 60,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        DateTime newStartsAt = DateTime.UnixEpoch.AddSeconds(new_start_unix);
        RescheduleCalendarEventRequest request = new(newStartsAt, duration_minutes, "UTC");
        try
        {
            CalendarEventResponse updated = await calendarEvents.RescheduleAsync(Workspace(), null, agent_name ?? "Agent", event_id, request, ct);
            long startsAtUnix = new DateTimeOffset(updated.StartsAt, TimeSpan.Zero).ToUnixTimeSeconds();
            long endsAtUnix = new DateTimeOffset(updated.EndsAt, TimeSpan.Zero).ToUnixTimeSeconds();
            return JsonSerializer.SerializeToElement(
                new { event_id = updated.Id, title = updated.Title, starts_at_unix = startsAtUnix, ends_at_unix = endsAtUnix, link = updated.Link },
                Json);
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException)
        {
            throw new McpException(ex.Message);
        }
        catch (ServiceUnavailableException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    private string Workspace() =>
        http.HttpContext?.User.FindFirstValue(ServiceScopes.TenantClaim) is { Length: > 0 } tenant
            ? tenant
            : throw new McpException("The token names no workspace.");

    private string? AgentId() =>
        http.HttpContext?.User.FindFirstValue(ServiceScopes.AgentIdClaim) is { Length: > 0 } agentId
            ? agentId
            : null;
}
