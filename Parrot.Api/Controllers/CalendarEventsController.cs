using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Teams;
using Parrot.Application.Tools;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// Tool actions the team takes from conversations in the inbox: Google Calendar events and Calendly booking links.
/// For whoever may reply in the inbox, on conversations their channels reach. The workspace is always the session's.
/// </summary>
[ApiController]
[Authorize]
[Route("api")]
[RequirePermission(WorkspacePermissions.ConversationsReply)]
public sealed class CalendarEventsController(CalendarEventService events, BookingLinkService bookingLinks) : ControllerBase
{
    private string WorkspaceId => User.WorkspaceId() ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet("calendar-events/status")]
    [EndpointSummary("Whether events can be added to Google Calendar")]
    [EndpointDescription("status: Connected, NotConnected (the owner connects it on the Tools page) or NeedsAttention (the owner reconnects it there).")]
    [ProducesResponseType(typeof(CalendarStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<CalendarStatusResponse>> GetStatus(CancellationToken ct) =>
        Ok(await events.GetStatusAsync(WorkspaceId, ct));

    [HttpGet("tools/calendly/status")]
    [EndpointSummary("Calendly connection status for the inbox")]
    [EndpointDescription("Returns whether Calendly is connected and which event types are available. Connected is false when no active Calendly connection exists or the workspace has not finished selecting event types.")]
    [ProducesResponseType(typeof(CalendlyStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<CalendlyStatusResponse>> GetCalendlyStatus(CancellationToken ct) =>
        Ok(await bookingLinks.GetStatusAsync(WorkspaceId, ct));

    [HttpPost("tools/booking-links")]
    [Monitor(Area = "tools", SlowMs = 2000)] // Calendly API call
    [EndpointSummary("Create a Calendly booking link")]
    [EndpointDescription("Returns a one-time Calendly scheduling link for the given event type. When the workspace plan does not support one-time links, falls back to the event type's permanent scheduling URL (IsOneTimeLink: false).")]
    [ProducesResponseType(typeof(BookingLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BookingLinkResponse>> CreateBookingLink([FromBody] CreateBookingLinkRequest request, CancellationToken ct) =>
        Ok(await bookingLinks.CreateAsync(WorkspaceId, request.EventTypeUri, ct));

    [HttpPost("conversations/{connectionId:guid}/calendar-events")]
    [Monitor(Area = "tools.calendar", SlowMs = 3000)] // two round trips to Google
    [EndpointSummary("Add an event to Google Calendar from a conversation")]
    [EndpointDescription("Adds the event to the connected account's main calendar and a note for the team on the conversation; the customer gets nothing. startsAt is the wall-clock time in timeZone (IANA). Sending the same requestId again returns the same event. A conversation that isn't this workspace's, or outside the caller's channels, is a 404 like one that doesn't exist; Google not answering is a 503.")]
    [ProducesResponseType(typeof(CalendarEventResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<CalendarEventResponse>> CreateEvent(
        Guid connectionId, [FromQuery] string? sender, [FromBody] CreateCalendarEventRequest request, CancellationToken ct)
    {
        HttpContext.RequireReach(connectionId);
        string author = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("email") ?? "Team member";
        return Ok(await events.CreateAsync(WorkspaceId, User.UserId(), author, connectionId, sender, request, ct));
    }

    [HttpDelete("calendar-events/{eventId:guid}")]
    [Monitor(Area = "tools.calendar", SlowMs = 3000)]
    [EndpointSummary("Cancel a Google Calendar event from a conversation")]
    [EndpointDescription("Removes the event from Google Calendar and adds a cancellation note to the original conversation. The workspace must own the event. Calling it on an already-cancelled event is a no-op. Google not answering is a 503.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CancelEvent(Guid eventId, CancellationToken ct)
    {
        string author = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("email") ?? "Team member";
        await events.CancelAsync(WorkspaceId, User.UserId(), author, eventId, ct);
        return NoContent();
    }

    [HttpPatch("calendar-events/{eventId:guid}")]
    [Monitor(Area = "tools.calendar", SlowMs = 3000)]
    [EndpointSummary("Reschedule a Google Calendar event to a new time")]
    [EndpointDescription("Updates the event's start and end time in Google Calendar and adds a rescheduling note to the original conversation. newStartsAt is the wall-clock time in timeZone (IANA). The workspace must own the event and it must not be cancelled. Google not answering is a 503.")]
    [ProducesResponseType(typeof(CalendarEventResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<CalendarEventResponse>> RescheduleEvent(
        Guid eventId, [FromBody] RescheduleCalendarEventRequest request, CancellationToken ct)
    {
        string author = User.FindFirstValue(ClaimTypes.Email) ?? User.FindFirstValue("email") ?? "Team member";
        return Ok(await events.RescheduleAsync(WorkspaceId, User.UserId(), author, eventId, request, ct));
    }
}
