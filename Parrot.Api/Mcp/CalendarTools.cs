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
/// The agent's scheduling tools: check whether the workspace has a scheduling tool connected, and book,
/// cancel or reschedule an appointment from a conversation. Routes to the right underlying provider based on
/// what the workspace has connected — the agent never needs to know which one. The workspace always comes
/// from the agent's service token.
/// </summary>
[McpServerToolType]
public sealed class SchedulingTools(
    CalendarEventService calendarEvents,
    BookingLinkService bookingLinks,
    CalComBookingService calCom,
    IAgentSchedulingProvider provider,
    IHttpContextAccessor http)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [McpServerTool(Name = "get_scheduling_status", Title = "Scheduling tool status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Whether the workspace has a scheduling tool connected. "
        + "Call it before offering to book an appointment; don't offer to book when status isn't \"connected\". "
        + "status: \"connected\" (you can book), \"not_connected\" (the owner hasn't connected a tool on the Tools page), "
        + "or \"needs_attention\" (the owner needs to reconnect the tool on the Tools page). "
        + "When connected, booking_type is either \"direct\" (you pick the time — call create_appointment) "
        + "or \"link\" (the customer picks their own time — call get_booking_options then create_scheduling_link). "
        + "When booking_options_required is true, direct booking is for one of the business's services: call get_booking_options, "
        + "then pass its uri as option_uri to check_availability and create_appointment, with the customer's name and email or phone. "
        + "You may also share that service's link with create_scheduling_link instead. "
        + "For direct booking, allow_overlapping_appointments tells you whether the workspace has turned off the overlap guard. "
        + "When false (default), create_appointment and reschedule_appointment reject a slot that is already booked — use check_availability first. "
        + "When true, bookings are added regardless of what is already on the calendar.")]
    public async Task<JsonElement> GetSchedulingStatus(CancellationToken ct = default)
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
                ? JsonSerializer.SerializeToElement(new { status, booking_type = "direct", allow_overlapping_appointments = response.AllowDoubleBooking }, Json)
                : JsonSerializer.SerializeToElement(new { status }, Json);
        }

        if (schedulingProvider == ToolCatalog.Calendly)
        {
            CalendlyStatusResponse response = await bookingLinks.GetStatusAsync(workspace, ct);
            return response.Connected
                ? JsonSerializer.SerializeToElement(new { status = "connected", booking_type = "link" }, Json)
                : JsonSerializer.SerializeToElement(new { status = "not_connected" }, Json);
        }

        if (schedulingProvider == ToolCatalog.CalCom)
        {
            CalComStatusResponse response = await calCom.GetStatusAsync(workspace, ct);
            return response.Status switch
            {
                CalendarStatus.Connected => JsonSerializer.SerializeToElement(new { status = "connected", booking_type = "direct", booking_options_required = true }, Json),
                CalendarStatus.NeedsAttention => JsonSerializer.SerializeToElement(new { status = "needs_attention" }, Json),
                _ => JsonSerializer.SerializeToElement(new { status = "not_connected" }, Json),
            };
        }

        return JsonSerializer.SerializeToElement(new { status = "not_connected" }, Json);
    }

    [McpServerTool(Name = "get_booking_options", Title = "Booking options", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Lists the available booking types in this workspace. "
        + "Only call when get_scheduling_status returns booking_type: \"link\" or booking_options_required: true. "
        + "Call this before create_scheduling_link (and, when booking_options_required, before create_appointment) to find the right option_uri. "
        + "Returns booking_options, each with uri, name, and duration_minutes.")]
    public async Task<JsonElement> GetBookingOptions(CancellationToken ct = default)
    {
        string workspace = Workspace();
        string? schedulingProvider = await provider.GetAsync(workspace, AgentId(), ct);
        if (schedulingProvider == ToolCatalog.CalCom)
        {
            CalComStatusResponse calComStatus = await calCom.GetStatusAsync(workspace, ct);
            if (calComStatus.Status != CalendarStatus.Connected)
            {
                throw new McpException(CalComBookingService.NotConnected);
            }

            var calComOptions = calComStatus.Services.Select(service => new { uri = service.Id, name = service.Name, duration_minutes = service.DurationMinutes });
            return JsonSerializer.SerializeToElement(new { booking_options = calComOptions }, Json);
        }

        // Only the agent's own booking tool: a workspace's Calendly isn't offered by an agent that books elsewhere.
        if (schedulingProvider != ToolCatalog.Calendly)
        {
            throw new McpException(NotLinkBased(schedulingProvider));
        }

        CalendlyStatusResponse response = await bookingLinks.GetStatusAsync(workspace, ct);
        if (!response.Connected)
        {
            throw new McpException(NoSchedulingTool);
        }

        var options = response.EventTypes
            .Where(e => !e.Hidden)
            .Select(e => new { uri = e.Uri, name = e.Name, duration_minutes = e.DurationMinutes });
        return JsonSerializer.SerializeToElement(new { booking_options = options }, Json);
    }

    [McpServerTool(Name = "create_scheduling_link", Title = "Create scheduling link", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Creates a one-time link for a customer to pick their own appointment time. "
        + "Only call when get_scheduling_status returns booking_type: \"link\" or booking_options_required: true. "
        + "Call get_booking_options first to get the option_uri. "
        + "Returns booking_url — share this link with the customer so they can choose their slot. "
        + "Falls back to the option's permanent scheduling URL when one-time links aren't supported on this plan.")]
    public async Task<JsonElement> CreateSchedulingLink(
        [Description("The uri of the booking option, from get_booking_options.")] string option_uri,
        CancellationToken ct = default)
    {
        try
        {
            string workspace = Workspace();
            string? schedulingProvider = await provider.GetAsync(workspace, AgentId(), ct);
            BookingLinkResponse link = schedulingProvider switch
            {
                ToolCatalog.CalCom => await calCom.CreateLinkAsync(workspace, option_uri, ct),
                ToolCatalog.Calendly => await bookingLinks.CreateAsync(workspace, option_uri, ct),
                _ => throw new McpException(NotLinkBased(schedulingProvider)),
            };
            return JsonSerializer.SerializeToElement(
                new { booking_url = link.Url, option_name = link.EventTypeName, is_one_time_link = link.IsOneTimeLink },
                Json);
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "check_availability", Title = "Check availability", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Checks whether the workspace calendar has a free slot at a given time. "
        + "Only call when get_scheduling_status returns booking_type: \"direct\". "
        + "Use it when a customer asks whether a specific time is available before committing to a booking. "
        + "start_unix is the proposed start as a Unix timestamp (whole seconds, UTC). "
        + "Returns available: true when the slot is free, or available: false with a conflicts list when it is not. "
        + "When booking_options_required is true, pass option_uri; the answer then also lists other_starts_unix, the next times the service can be booked. "
        + "Note: create_appointment and reschedule_appointment also enforce this — they reject an already-booked slot with an error.")]
    public async Task<JsonElement> CheckAvailability(
        [Description("When the slot starts, as a Unix timestamp (whole seconds, UTC).")] long start_unix,
        [Description("How long the slot is in minutes, 5 to 720. Defaults to 60.")] int duration_minutes = 60,
        [Description("The uri of the booking option, from get_booking_options. Needed when booking_options_required is true; leave out otherwise.")] string? option_uri = null,
        CancellationToken ct = default)
    {
        string workspace = Workspace();
        string? schedulingProvider = await provider.GetAsync(workspace, AgentId(), ct);
        if (schedulingProvider == ToolCatalog.CalCom)
        {
            return await AskAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(option_uri)) throw new ValidationException(CalComBookingService.ChooseOption);
                CalComAvailabilityResponse answer = await calCom.CheckAvailabilityAsync(workspace, option_uri, DateTime.UnixEpoch.AddSeconds(start_unix), ct);
                return JsonSerializer.SerializeToElement(new
                {
                    available = answer.Available,
                    conflicts = Array.Empty<object>(),
                    other_starts_unix = answer.OtherStarts.Select(Unix),
                }, Json);
            });
        }

        if (schedulingProvider != ToolCatalog.GoogleCalendar)
        {
            throw new McpException("check_availability is only available when booking_type is \"direct\". Use get_booking_options for link-based booking.");
        }

        DateTime fromUtc = DateTime.UnixEpoch.AddSeconds(start_unix);
        DateTime toUtc = fromUtc.AddMinutes(duration_minutes > 0 ? duration_minutes : 60);
        try
        {
            IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await calendarEvents.CheckAvailabilityAsync(workspace, fromUtc, toUtc, ct);
            return JsonSerializer.SerializeToElement(new
            {
                available = busy.Count == 0,
                conflicts = busy.Select(p => new
                {
                    starts_at_unix = new DateTimeOffset(p.StartsAt, TimeSpan.Zero).ToUnixTimeSeconds(),
                    ends_at_unix = new DateTimeOffset(p.EndsAt, TimeSpan.Zero).ToUnixTimeSeconds(),
                }),
            }, Json);
        }
        catch (Exception ex) when (ex is ValidationException or NotFoundException)
        {
            throw new McpException(ex.Message);
        }
        catch (ServiceUnavailableException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "create_appointment", Title = "Book an appointment", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Books an appointment at a specific time from the open conversation. "
        + "Only call when get_scheduling_status returns booking_type: \"direct\". "
        + "The team sees a note in the conversation with the event details and a link. "
        + "With Google Calendar the customer is not notified or invited. When booking_options_required is true, pass option_uri, "
        + "customer_name and customer_email or customer_phone; the booking takes the service's length, and the booking service may email the customer a confirmation. "
        + "start_unix is the Unix timestamp (whole seconds, UTC) for when the event starts. "
        + "Returns the calendar link; share it with the customer when they'd find it useful. "
        + "Returns an error when the slot is already booked — use check_availability first if you want to confirm a time before committing. "
        + "On a 503 (calendar service busy), wait a moment and retry with the same request_id to avoid a duplicate event.")]
    public async Task<JsonElement> CreateAppointment(
        [Description("The conversation's connection id.")] Guid connection_id,
        [Description("The customer's sender id in this conversation.")] string sender,
        [Description("The event title, such as \"Appointment with Amaka\".")] string title,
        [Description("When the event starts, as a Unix timestamp (whole seconds, UTC).")] long start_unix,
        [Description("How long it lasts in minutes, 5 to 720. Defaults to 60.")] int duration_minutes = 60,
        [Description("Notes for the calendar event, such as what it's for. Up to 4000 characters. Leave out when you have nothing to add.")] string? notes = null,
        [Description("A UUID you chose for this event. Pass the same value if you retry on a 503, to avoid a duplicate event. Leave out to let the server pick one.")] string? request_id = null,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        [Description("The uri of the booking option, from get_booking_options. Needed when booking_options_required is true; leave out otherwise.")] string? option_uri = null,
        [Description("The customer's name. Needed when booking_options_required is true.")] string? customer_name = null,
        [Description("The customer's email. When booking_options_required is true, give this or customer_phone.")] string? customer_email = null,
        [Description("The customer's phone number in international format, such as +2348012345678. When booking_options_required is true, give this or customer_email.")] string? customer_phone = null,
        [Description("The customer's time zone, such as Africa/Lagos, when you know it. Leave out to use the business's.")] string? customer_time_zone = null,
        CancellationToken ct = default)
    {
        DateTime startsAt = DateTime.UnixEpoch.AddSeconds(start_unix);
        Guid requestId = Guid.TryParse(request_id, out Guid parsed) ? parsed : Guid.NewGuid();
        string workspace = Workspace();
        if (await provider.GetAsync(workspace, AgentId(), ct) == ToolCatalog.CalCom)
        {
            CreateCalComBookingRequest booking = new(requestId, option_uri, title, startsAt, customer_name, customer_email, customer_phone, customer_time_zone, notes);
            return await AskAsync(async () => ToJson(await calCom.CreateAsync(workspace, agent_name ?? "Agent", connection_id, sender, booking, ct)));
        }

        CreateCalendarEventRequest request = new(requestId, title, startsAt, duration_minutes, "UTC", notes);
        try
        {
            CalendarEventResponse created = await calendarEvents.CreateAsync(workspace, null, agent_name ?? "Agent", connection_id, sender, request, ct);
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

    [McpServerTool(Name = "cancel_appointment", Title = "Cancel an appointment", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Cancels an appointment that was previously booked with create_appointment. "
        + "Only call when get_scheduling_status returns booking_type: \"direct\". "
        + "Removes it from the calendar and leaves a cancellation note in the original conversation. "
        + "Safe to call more than once on the same event_id — calling it on an already-cancelled event does nothing. "
        + "On a 503 (calendar service busy), wait a moment and retry.")]
    public async Task<JsonElement> CancelAppointment(
        [Description("The event_id returned by create_appointment.")] Guid event_id,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        try
        {
            string workspace = Workspace();
            if (await calCom.IsCalComEventAsync(workspace, event_id, ct))
            {
                await calCom.CancelAsync(workspace, agent_name ?? "Agent", event_id, ct);
            }
            else
            {
                await calendarEvents.CancelAsync(workspace, null, agent_name ?? "Agent", event_id, ct);
            }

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

    [McpServerTool(Name = "reschedule_appointment", Title = "Reschedule an appointment", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(
        "Moves an existing appointment to a new time. "
        + "Only call when get_scheduling_status returns booking_type: \"direct\". "
        + "Updates the calendar and leaves a rescheduling note in the original conversation. "
        + "new_start_unix is the new start time as a Unix timestamp (whole seconds, UTC). "
        + "A booking made for a service (booking_options_required) keeps the service's length, and duration_minutes is ignored. "
        + "Returns the updated event details; share the link with the customer when they'd find it useful. "
        + "Returns an error when the new slot is already booked — use check_availability first if you want to confirm the new time before committing. "
        + "On a 503 (calendar service busy), wait a moment and retry.")]
    public async Task<JsonElement> RescheduleAppointment(
        [Description("The event_id returned by create_appointment.")] Guid event_id,
        [Description("The new start time, as a Unix timestamp (whole seconds, UTC).")] long new_start_unix,
        [Description("How long it lasts in minutes, 5 to 720. Defaults to 60.")] int duration_minutes = 60,
        [Description("Your name as the business sees it, for the team's note. Leave out if you don't have it.")] string? agent_name = null,
        CancellationToken ct = default)
    {
        DateTime newStartsAt = DateTime.UnixEpoch.AddSeconds(new_start_unix);
        RescheduleCalendarEventRequest request = new(newStartsAt, duration_minutes, "UTC");
        try
        {
            string workspace = Workspace();
            CalendarEventResponse updated = await calCom.IsCalComEventAsync(workspace, event_id, ct)
                ? await calCom.RescheduleAsync(workspace, agent_name ?? "Agent", event_id, newStartsAt, ct)
                : await calendarEvents.RescheduleAsync(workspace, null, agent_name ?? "Agent", event_id, request, ct);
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

    private const string NoSchedulingTool = "No scheduling tool is connected. The owner can connect one on the Tools page.";

    // Google Calendar books directly; with no tool of its own there's nothing to offer.
    private static string NotLinkBased(string? schedulingProvider) => schedulingProvider is null
        ? NoSchedulingTool
        : "Booking options and links are only available when booking_type is \"link\" or booking_options_required is true. Use check_availability and create_appointment.";

    private static long Unix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    private static JsonElement ToJson(CalendarEventResponse booked) =>
        JsonSerializer.SerializeToElement(
            new { event_id = booked.Id, title = booked.Title, starts_at_unix = Unix(booked.StartsAt), ends_at_unix = Unix(booked.EndsAt), link = booked.Link },
            Json);

    // The agent sees the user-readable message of anything it can act on.
    private static async Task<JsonElement> AskAsync(Func<Task<JsonElement>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ex is NotFoundException or ValidationException or ServiceUnavailableException)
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
