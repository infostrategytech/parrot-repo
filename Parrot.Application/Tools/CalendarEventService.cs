using System.Globalization;
using System.Security.Cryptography;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Conversations;
using Parrot.Application.Logging;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// A team member adds an event to the workspace's Google Calendar from a conversation. The conversation must be the
/// workspace's; the event goes to the connected account's main calendar in the creator's time zone; the team sees a
/// note on the conversation; the customer gets nothing. Sending the same request again returns the same event.
/// </summary>
public sealed class CalendarEventService(
    IToolConnectionRepository connections,
    ICalendarEventRepository events,
    IWorkspaceConnectionDirectory channels,
    IConversationNoteStore notes,
    IToolCredentialProtector protector,
    IGoogleOAuthClient oauth,
    IGoogleCalendarClient calendar,
    TimeProvider clock,
    IAppLogger<CalendarEventService> logger)
{
    public const int MaxTitle = 200;
    public const int MaxNotes = 4000;
    public const int MinMinutes = 5;
    public const int MaxMinutes = 720;

    // Same words as the inbox's own check, so a conversation that isn't the workspace's reads like one that doesn't exist.
    public const string ConversationNotFound = "Conversation not found.";
    public const string NotConnected = "Google Calendar isn't connected. The owner can connect it on the Tools page.";
    public const string Reconnect = "Google Calendar needs reconnecting. The owner can reconnect it on the Tools page.";
    public const string Busy = "Google Calendar didn't answer. Try again in a moment.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<CalendarStatusResponse> GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        ToolConnection? connection = await FindCalendarAsync(workspaceId, ct);
        return new CalendarStatusResponse(connection switch
        {
            { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } => CalendarStatus.Connected,
            { Status: ToolConnectionStatus.NeedsAttention } => CalendarStatus.NeedsAttention,
            _ => CalendarStatus.NotConnected,
        });
    }

    public async Task<CalendarEventResponse> CreateAsync(
        string workspaceId, string? userId, string authorName, Guid channelConnectionId, string? sender, CreateCalendarEventRequest request, CancellationToken ct)
    {
        string customer = sender?.Trim() ?? string.Empty;
        if (customer.Length == 0 || !(await channels.ListAsync(workspaceId)).Any(channel => channel.Id == channelConnectionId))
        {
            throw new NotFoundException(ConversationNotFound);
        }

        Event wanted = Validate(request);

        // Sent again (a retry, a double press): the event is already made.
        if (await events.FindAsync(workspaceId, request.RequestId, ct) is { } earlier)
        {
            return ToResponse(earlier);
        }

        ToolConnection connection = await FindCalendarAsync(workspaceId, ct) ?? throw new ValidationException(NotConnected);
        if (connection.Status == ToolConnectionStatus.NeedsAttention)
        {
            throw new ValidationException(Reconnect);
        }

        if (connection.Status != ToolConnectionStatus.Connected || connection.RefreshTokenEncrypted is null)
        {
            throw new ValidationException(NotConnected);
        }

        string accessToken = await AccessTokenAsync(workspaceId, connection, ct);
        string? link;
        try
        {
            link = await calendar.InsertEventAsync(
                accessToken, new GoogleCalendarEvent(request.RequestId.ToString("N"), wanted.Title, wanted.Notes, wanted.Start, wanted.End, wanted.Zone.Id), ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.AccessLost)
        {
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleCalendarException ex)
        {
            logger.LogWarning(ex, "Calendar event not added: Google refused. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure}",
                workspaceId, connection.Id, ex.Failure);
            throw new ServiceUnavailableException(Busy, ex);
        }

        CalendarEvent saved = new ()
        {
            Id = request.RequestId,
            WorkspaceId = workspaceId,
            ToolConnectionId = connection.Id,
            ChannelConnectionId = channelConnectionId,
            CustomerSender = customer,
            Title = wanted.Title,
            StartsAt = TimeZoneInfo.ConvertTimeToUtc(wanted.Start, wanted.Zone),
            EndsAt = TimeZoneInfo.ConvertTimeToUtc(wanted.End, wanted.Zone),
            TimeZone = wanted.Zone.Id,
            Link = link,
            CreatedBy = userId,
            CreatedAt = Now,
        };
        if (!await events.TryAddAsync(saved, ct))
        {
            // The same request finished first elsewhere; Google kept one event for both.
            return ToResponse(await events.FindAsync(workspaceId, request.RequestId, ct) ?? saved);
        }

        logger.LogInformation("Calendar event added. WorkspaceId={WorkspaceId} EventId={EventId} ChannelConnectionId={ChannelConnectionId} UserId={UserId}",
            workspaceId, saved.Id, channelConnectionId, userId);
        await AddNoteAsync(workspaceId, channelConnectionId, customer, saved, wanted, userId, authorName, ct);
        return ToResponse(saved);
    }

    // The note says what was added and where to see it. Best effort: the event is in Google and recorded here, so a
    // missing note only means the team doesn't see the line in this conversation.
    private async Task AddNoteAsync(
        string workspaceId, Guid channelConnectionId, string customer, CalendarEvent saved, Event wanted, string? userId, string authorName, CancellationToken ct)
    {
        string when = string.Create(CultureInfo.InvariantCulture, $"{wanted.Start:ddd d MMM yyyy, HH:mm}–{wanted.End:HH:mm}");
        string text = $"Added to Google Calendar: {saved.Title}, {when} ({saved.TimeZone})" + (saved.Link is { } link ? $"\n{link}" : string.Empty);
        try
        {
            await notes.AddAsync(workspaceId, channelConnectionId, customer, text, userId ?? string.Empty, authorName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Calendar event added but its note wasn't. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, saved.Id);
        }
    }

    private async Task<string> AccessTokenAsync(string workspaceId, ToolConnection connection, CancellationToken ct)
    {
        try
        {
            return await oauth.RefreshAsync(protector.Unprotect(connection.RefreshTokenEncrypted!), ct);
        }
        catch (Exception ex) when (ex is GoogleAccessRevokedException or CryptographicException)
        {
            // Google dropped it, or the stored token can't be read: either way only signing in again fixes it.
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Calendar event not added: Google's token endpoint failed. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            throw new ServiceUnavailableException(Busy, ex);
        }
    }

    private async Task MarkNeedsAttentionAsync(string workspaceId, ToolConnection connection, Exception why)
    {
        logger.LogWarning(why, "Google Calendar needs reconnecting. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);

        // Not the request's token: the mark should land even if the person has gone.
        await connections.TryMarkNeedsAttentionAsync(workspaceId, connection.Id, Now, CancellationToken.None);
    }

    private async Task<ToolConnection?> FindCalendarAsync(string workspaceId, CancellationToken ct) =>
        (await connections.GetByWorkspaceAsync(workspaceId, ct)).FirstOrDefault(c => c.ToolId == ToolCatalog.GoogleCalendar);

    private Event Validate(CreateCalendarEventRequest request)
    {
        List<string> errors = [];
        string title = request.Title?.Trim() ?? string.Empty;
        string? notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (request.RequestId == Guid.Empty)
        {
            errors.Add("Something went wrong preparing this event. Close the window and try again.");
        }

        if (title.Length == 0)
        {
            errors.Add("Give the event a title.");
        }
        else if (title.Length > MaxTitle)
        {
            errors.Add($"Keep the title to {MaxTitle} characters.");
        }

        if (notes?.Length > MaxNotes)
        {
            errors.Add($"Keep the notes to {MaxNotes} characters.");
        }

        if (request.DurationMinutes is < MinMinutes or > MaxMinutes)
        {
            errors.Add("Choose how long it lasts, from 5 minutes to 12 hours.");
        }

        TimeZoneInfo? zone = null;
        if (string.IsNullOrWhiteSpace(request.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out zone))
        {
            errors.Add("Your time zone couldn't be read. Refresh the page and try again.");
        }

        DateTime start = DateTime.SpecifyKind(request.StartsAt ?? default, DateTimeKind.Unspecified);
        if (request.StartsAt is null)
        {
            errors.Add("Choose when it starts.");
        }
        else if (zone is not null)
        {
            DateTime startUtc = zone.IsInvalidTime(start) ? DateTime.MinValue : TimeZoneInfo.ConvertTimeToUtc(start, zone);
            // A few minutes' grace for the time spent filling the form.
            if (startUtc < Now.AddMinutes(-5))
            {
                errors.Add("Choose a time from now on.");
            }
            else if (startUtc > Now.AddYears(2))
            {
                errors.Add("Choose a time within the next two years.");
            }
        }

        if (errors.Count > 0)
        {
            throw errors.Count == 1 ? new ValidationException(errors[0]) : new ValidationException(errors);
        }

        return new Event(title, notes, start, start.AddMinutes(request.DurationMinutes), zone!);
    }

    private static CalendarEventResponse ToResponse(CalendarEvent saved) =>
        new (saved.Id, saved.Title, saved.StartsAt, saved.EndsAt, saved.TimeZone, saved.Link);

    private sealed record Event(string Title, string? Notes, DateTime Start, DateTime End, TimeZoneInfo Zone);
}
