using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Teams;
using Parrot.Application.Tools;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// Events the team adds from a conversation to the workspace's Google Calendar: for whoever may reply in the inbox,
/// on conversations their channels reach. The workspace is always the session's.
/// </summary>
[ApiController]
[Authorize]
[Route("api")]
[RequirePermission(WorkspacePermissions.ConversationsReply)]
public sealed class CalendarEventsController(CalendarEventService events) : ControllerBase
{
    private string WorkspaceId => User.WorkspaceId() ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet("calendar-events/status")]
    [EndpointSummary("Whether events can be added to Google Calendar")]
    [EndpointDescription("status: Connected, NotConnected (the owner connects it on the Tools page) or NeedsAttention (the owner reconnects it there).")]
    [ProducesResponseType(typeof(CalendarStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<CalendarStatusResponse>> GetStatus(CancellationToken ct) =>
        Ok(await events.GetStatusAsync(WorkspaceId, ct));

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
}
