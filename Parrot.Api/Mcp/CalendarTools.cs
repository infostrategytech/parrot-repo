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
/// cancel or reschedule an appointment from a conversation. SchedulingService picks the tool; these only turn
/// its answers into what the agent reads. The workspace always comes from the agent's service token.
/// </summary>
[McpServerToolType]
public sealed class SchedulingTools(SchedulingService scheduling, IHttpContextAccessor http)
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
        AgentSchedulingStatus answer = await scheduling.GetStatusAsync(Workspace(), AgentId(), ct);
        string status = answer.Status.Status switch
        {
            CalendarStatus.Connected => "connected",
            CalendarStatus.NeedsAttention => "needs_attention",
            _ => "not_connected",
        };
        if (answer.BookingType is null)
        {
            return JsonSerializer.SerializeToElement(new { status }, Json);
        }

        Dictionary<string, object> connected = new() { ["status"] = status, ["booking_type"] = answer.BookingType };
        if (answer.Status.AllowOverlappingAppointments is bool allow)
        {
            connected["allow_overlapping_appointments"] = allow;
        }

        if (answer.OptionsRequired)
        {
            connected["booking_options_required"] = true;
        }

        return JsonSerializer.SerializeToElement(connected, Json);
    }

    [McpServerTool(Name = "get_booking_options", Title = "Booking options", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description(
        "Lists the available booking types in this workspace. "
        + "Only call when get_scheduling_status returns booking_type: \"link\" or booking_options_required: true. "
        + "Call this before create_scheduling_link (and, when booking_options_required, before create_appointment) to find the right option_uri. "
        + "Returns booking_options, each with uri, name, and duration_minutes.")]
    public async Task<JsonElement> GetBookingOptions(CancellationToken ct = default)
    {
        return await AskAsync(async () =>
        {
            IReadOnlyList<BookingOption> options = await scheduling.GetOptionsAsync(Workspace(), AgentId(), ct);
            return JsonSerializer.SerializeToElement(
                new { booking_options = options.Select(option => new { uri = option.Id, name = option.Name, duration_minutes = option.DurationMinutes }) },
                Json);
        });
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
        return await AskAsync(async () =>
        {
            BookingLinkResponse link = await scheduling.CreateLinkAsync(Workspace(), AgentId(), option_uri, ct);
            return JsonSerializer.SerializeToElement(
                new { booking_url = link.Url, option_name = link.EventTypeName, is_one_time_link = link.IsOneTimeLink },
                Json);
        });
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
        AvailabilityRequest request = new(DateTime.UnixEpoch.AddSeconds(start_unix), duration_minutes, option_uri);
        return await AskAsync(async () =>
        {
            SchedulingAvailability answer = await scheduling.CheckAvailabilityAsync(Workspace(), AgentId(), request, ct);
            var conflicts = answer.Conflicts.Select(period => new { starts_at_unix = Unix(period.StartsAt), ends_at_unix = Unix(period.EndsAt) });
            return answer.OtherStarts is { } otherStarts
                ? JsonSerializer.SerializeToElement(new { available = answer.Available, conflicts, other_starts_unix = otherStarts.Select(Unix) }, Json)
                : JsonSerializer.SerializeToElement(new { available = answer.Available, conflicts }, Json);
        });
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
        [Description("The catalog service this is a booking for: its product_id from search_products or get_prices. Pass it for every booking of a service, then pass the returned event_id to create_cart as appointment_id.")] Guid? product_id = null,
        CancellationToken ct = default)
    {
        Guid requestId = Guid.TryParse(request_id, out Guid parsed) ? parsed : Guid.NewGuid();
        BookAppointmentRequest request = new(
            requestId, title, DateTime.UnixEpoch.AddSeconds(start_unix), duration_minutes, notes,
            option_uri, customer_name, customer_email, customer_phone, customer_time_zone);
        return await AskAsync(async () =>
            ToJson(await scheduling.BookAsync(Workspace(), AgentId(), agent_name ?? "Agent", connection_id, sender, request, ct, product_id)));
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
        return await AskAsync(async () =>
        {
            await scheduling.CancelAsync(Workspace(), agent_name ?? "Agent", event_id, ct);
            return JsonSerializer.SerializeToElement(new { cancelled = true, event_id }, Json);
        });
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
        return await AskAsync(async () =>
            ToJson(await scheduling.RescheduleAsync(Workspace(), agent_name ?? "Agent", event_id, newStartsAt, duration_minutes, ct)));
    }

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
