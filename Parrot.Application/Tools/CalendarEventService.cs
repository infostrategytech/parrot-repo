using System.Globalization;
using System.Security.Cryptography;
using Parrot.Application.Audit;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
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
    IGoogleAccessTokens tokens,
    IGoogleCalendarClient calendar,
    TimeProvider clock,
    IAppLogger<CalendarEventService> logger,
    IAuditTrail? audit = null) : IDirectBooking
{
    public const int MaxTitle = 200;
    public const int MaxNotes = 4000;
    public const int MinMinutes = 5;
    public const int MaxMinutes = 720;
    public const int MaxSender = 256;

    // Same words as the inbox's own check, so a conversation that isn't the workspace's reads like one that doesn't exist.
    public const string ConversationNotFound = "Conversation not found.";
    public const string EventNotFound = "Calendar event not found.";
    public const string AlreadyCancelled = "This appointment has already been cancelled.";
    public const string CancelRefused = "Google Calendar couldn't remove this event. Try again.";
    public const string UpdateRefused = "Google Calendar couldn't update this event. Check the new time and try again.";
    public const string NotConnected = "Google Calendar isn't connected. The owner can connect it on the Tools page.";
    public const string Reconnect = "Google Calendar needs reconnecting. The owner can reconnect it on the Tools page.";
    public const string Busy = "Google Calendar didn't answer. Try again in a moment.";
    public const string Refused = "Google Calendar couldn't add this event. Check the time and details, then try again.";
    public const string NoSuchTime = "That time doesn't exist in your time zone (the clocks change then). Choose another time.";
    public const string SlotTaken = "That time is already booked. Please choose another time.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public string ToolId => ToolCatalog.GoogleCalendar;

    // Any length the agent asks for; the time is the agent's to choose.
    bool IDirectBooking.RequiresOption => false;

    public async Task<CalendarStatusResponse> GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        ToolConnection? connection = await FindCalendarAsync(workspaceId, ct);
        CalendarStatus status = connection switch
        {
            { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } => CalendarStatus.Connected,
            { Status: ToolConnectionStatus.NeedsAttention } => CalendarStatus.NeedsAttention,
            _ => CalendarStatus.NotConnected,
        };
        bool allowDoubleBooking = status == CalendarStatus.Connected
            && GoogleCalendarConnectionSettings.TryParse(connection!.SettingsJson) is { AllowDoubleBooking: true };
        return new CalendarStatusResponse(status, allowDoubleBooking);
    }

    public async Task<CalendarEventResponse> CreateAsync(
        string workspaceId, string? userId, string authorName, Guid channelConnectionId, string? sender, CreateCalendarEventRequest request, CancellationToken ct)
    {
        string customer = sender?.Trim() ?? string.Empty;

        // No conversation has a sender longer than the column that keeps it; it reads like any missing conversation.
        if (customer.Length is 0 or > MaxSender || !(await channels.ListAsync(workspaceId)).Any(channel => channel.Id == channelConnectionId))
        {
            throw new NotFoundException(ConversationNotFound);
        }

        Event wanted = Validate(request);

        // Sent again (a retry, a double press): the event is already made.
        if (await events.FindAsync(workspaceId, request.RequestId, ct) is { } earlier)
        {
            ToolMetrics.CalendarEvent("repeated");
            return ToResponse(earlier);
        }

        ToolConnection? found = await FindCalendarAsync(workspaceId, ct);
        if (found?.Status == ToolConnectionStatus.NeedsAttention)
        {
            ToolMetrics.CalendarEvent("needs_reconnect");
            throw new ValidationException(Reconnect);
        }

        if (found is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } connection)
        {
            ToolMetrics.CalendarEvent("not_connected");
            throw new ValidationException(NotConnected);
        }

        GoogleCalendarEvent sent = new(request.RequestId.ToString("N"), wanted.Title, wanted.Notes, wanted.Start, wanted.End, wanted.Zone.Id);

        // Skip the overlap guard when the workspace has opted into double booking.
        if (GoogleCalendarConnectionSettings.TryParse(connection.SettingsJson) is { AllowDoubleBooking: true })
        {
            logger.LogInformation("Availability check skipped: overlapping appointments are allowed. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        }
        else
        {
            // Check our own records first — fast, and catches the common race where two requests
            // ask Google at the same moment before either has written its event.
            if (await events.HasOverlapAsync(workspaceId, wanted.StartUtc, wanted.EndUtc, null, ct))
            {
                logger.LogInformation("Booking rejected: local records already have an event in this window. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
                ToolMetrics.CalendarEvent("slot_taken");
                throw new ValidationException(SlotTaken);
            }

            // Also check Google for events that exist outside our system.
            try
            {
                IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await ListBusyWithRetryAsync(workspaceId, connection, wanted.StartUtc, wanted.EndUtc, ct);
                if (busy.Count > 0)
                {
                    logger.LogInformation("Booking rejected: slot already busy. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
                    ToolMetrics.CalendarEvent("slot_taken");
                    throw new ValidationException(SlotTaken);
                }
            }
            catch (ValidationException) { throw; }
            catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
            {
                await MarkNeedsAttentionAsync(workspaceId, connection, ex);
                throw new ValidationException(Reconnect);
            }
            catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.AccessLost)
            {
                // Don't mark NeedsAttention — the insert below will catch a genuine access revocation.
                logger.LogWarning(ex, "Availability check skipped: Google refused reading the calendar events. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            }
            catch (GoogleCalendarException ex)
            {
                logger.LogWarning(ex, "Availability check failed: Google busy or unreachable. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure}",
                    workspaceId, connection.Id, ex.Failure);
                ToolMetrics.CalendarEvent("google_busy");
                throw new ServiceUnavailableException(Busy, ex);
            }
        }

        string? link;
        try
        {
            link = await InsertAsync(workspaceId, connection, sent, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure is GoogleCalendarFailure.AccessLost or GoogleCalendarFailure.TokenRejected)
        {
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.Failed)
        {
            // Google refused the event itself (a 400): trying again won't help, so it isn't "busy".
            logger.LogWarning(ex, "Calendar event not added: Google refused the event. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            ToolMetrics.CalendarEvent("google_refused");
            throw new ValidationException(Refused);
        }
        catch (GoogleCalendarException ex)
        {
            logger.LogWarning(ex, "Calendar event not added: Google busy or unreachable. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure}",
                workspaceId, connection.Id, ex.Failure);
            ToolMetrics.CalendarEvent("google_busy");
            throw new ServiceUnavailableException(Busy, ex);
        }

        CalendarEvent saved = new ()
        {
            Id = request.RequestId,
            WorkspaceId = workspaceId,
            ToolConnectionId = connection.Id,
            ToolId = ToolCatalog.GoogleCalendar,
            ChannelConnectionId = channelConnectionId,
            CustomerSender = customer,
            Title = wanted.Title,
            StartsAt = wanted.StartUtc,
            EndsAt = wanted.EndUtc,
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

        ToolMetrics.CalendarEvent("added");
        logger.LogInformation("Calendar event added. WorkspaceId={WorkspaceId} EventId={EventId} ChannelConnectionId={ChannelConnectionId} UserId={UserId}",
            workspaceId, saved.Id, channelConnectionId, userId);
        await AddNoteAsync(workspaceId, channelConnectionId, customer, saved, wanted, userId, authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingCreated, saved.Title,
                string.Create(CultureInfo.InvariantCulture, $"{wanted.Start:ddd d MMM yyyy, HH:mm}–{wanted.End:HH:mm} ({saved.TimeZone})"), ct: ct);
        }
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

    // A held access token Google refuses (it was revoked early) is dropped and the event tried once more with a fresh
    // one; the event's own id makes that safe. Refused again, it's taken as the connection's access being gone.
    private async Task<string?> InsertAsync(string workspaceId, ToolConnection connection, GoogleCalendarEvent sent, CancellationToken ct)
    {
        try
        {
            return await calendar.InsertEventAsync(await AccessTokenAsync(workspaceId, connection, ct), sent, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
        {
            tokens.Forget(connection);
            return await calendar.InsertEventAsync(await AccessTokenAsync(workspaceId, connection, ct), sent, ct);
        }
    }

    private async Task<string> AccessTokenAsync(string workspaceId, ToolConnection connection, CancellationToken ct)
    {
        try
        {
            return await tokens.GetAsync(connection, ct);
        }
        catch (Exception ex) when (ex is GoogleAccessRevokedException or CryptographicException)
        {
            // Google dropped it, or the stored token can't be read: either way only signing in again fixes it.
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Google Calendar token request failed. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            ToolMetrics.CalendarEvent("google_busy");
            throw new ServiceUnavailableException(Busy, ex);
        }
    }

    private async Task MarkNeedsAttentionAsync(string workspaceId, ToolConnection connection, Exception why)
    {
        logger.LogWarning(why, "Google Calendar needs reconnecting. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);

        ToolMetrics.CalendarEvent("needs_reconnect");
        tokens.Forget(connection);

        // Not the request's token: the mark should land even if the person has gone.
        if (await connections.TryMarkNeedsAttentionAsync(workspaceId, connection.Id, Now, CancellationToken.None))
        {
            ToolMetrics.NeedsAttention.Add(1);
        }
    }

    public async Task CancelAsync(string workspaceId, string? userId, string authorName, Guid eventId, CancellationToken ct)
    {
        logger.LogInformation("Calendar event cancel requested. WorkspaceId={WorkspaceId} EventId={EventId} UserId={UserId}", workspaceId, eventId, userId);

        CalendarEvent? ev = await FindGoogleEventAsync(workspaceId, eventId, ct);
        if (ev is null)
        {
            throw new NotFoundException(EventNotFound);
        }

        // Idempotent: already cancelled; no need to touch Google again.
        if (ev.CancelledAt is not null)
        {
            logger.LogInformation("Calendar event already cancelled, skipping. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
            return;
        }

        ToolConnection? found = await FindCalendarAsync(workspaceId, ct);
        if (found?.Status == ToolConnectionStatus.NeedsAttention)
        {
            throw new ValidationException(Reconnect);
        }

        if (found is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } connection)
        {
            throw new ValidationException(NotConnected);
        }

        try
        {
            await DeleteWithRetryAsync(workspaceId, connection, ev.Id.ToString("N"), ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure is GoogleCalendarFailure.AccessLost or GoogleCalendarFailure.TokenRejected)
        {
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.Failed)
        {
            logger.LogWarning(ex, "Calendar event not cancelled: Google refused. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
            ToolMetrics.CalendarEvent("cancel_refused");
            throw new ValidationException(CancelRefused);
        }
        catch (GoogleCalendarException ex)
        {
            logger.LogWarning(ex, "Calendar event not cancelled: Google busy. WorkspaceId={WorkspaceId} EventId={EventId} Failure={Failure}", workspaceId, eventId, ex.Failure);
            ToolMetrics.CalendarEvent("cancel_busy");
            throw new ServiceUnavailableException(Busy, ex);
        }

        await events.TryCancelAsync(workspaceId, eventId, Now, ct);
        ToolMetrics.CalendarEvent("cancelled");
        logger.LogInformation("Calendar event cancelled. WorkspaceId={WorkspaceId} EventId={EventId} UserId={UserId}", workspaceId, eventId, userId);
        await AddCancelNoteAsync(workspaceId, ev, userId, authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingCancelled, ev.Title, $"{FormatEventWhen(ev)} ({ev.TimeZone})", ct: ct);
        }
    }

    public async Task<CalendarEventResponse> RescheduleAsync(
        string workspaceId, string? userId, string authorName, Guid eventId, RescheduleCalendarEventRequest request, CancellationToken ct)
    {
        logger.LogInformation("Calendar event reschedule requested. WorkspaceId={WorkspaceId} EventId={EventId} UserId={UserId}", workspaceId, eventId, userId);

        CalendarEvent? ev = await FindGoogleEventAsync(workspaceId, eventId, ct);
        if (ev is null)
        {
            throw new NotFoundException(EventNotFound);
        }

        if (ev.CancelledAt is not null)
        {
            throw new ValidationException(AlreadyCancelled);
        }

        Event newTime = ValidateNewTime(request);

        ToolConnection? found = await FindCalendarAsync(workspaceId, ct);
        if (found?.Status == ToolConnectionStatus.NeedsAttention)
        {
            throw new ValidationException(Reconnect);
        }

        if (found is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } connection)
        {
            throw new ValidationException(NotConnected);
        }

        // Skip the overlap guard when the workspace has opted into double booking.
        if (GoogleCalendarConnectionSettings.TryParse(connection.SettingsJson) is { AllowDoubleBooking: true })
        {
            logger.LogInformation("Availability check skipped: overlapping appointments are allowed. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
        }
        else
        {
            // Check our own records first (excluding this event), then Google for events outside our system.
            if (await events.HasOverlapAsync(workspaceId, newTime.StartUtc, newTime.EndUtc, eventId, ct))
            {
                logger.LogInformation("Reschedule rejected: local records already have an event in this window. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
                ToolMetrics.CalendarEvent("slot_taken");
                throw new ValidationException(SlotTaken);
            }

            try
            {
                IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await ListBusyWithRetryAsync(workspaceId, connection, newTime.StartUtc, newTime.EndUtc, ct);
                if (busy.Count > 0)
                {
                    logger.LogInformation("Reschedule rejected: slot already busy. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
                    ToolMetrics.CalendarEvent("slot_taken");
                    throw new ValidationException(SlotTaken);
                }
            }
            catch (ValidationException) { throw; }
            catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
            {
                await MarkNeedsAttentionAsync(workspaceId, connection, ex);
                throw new ValidationException(Reconnect);
            }
            catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.AccessLost)
            {
                // Don't mark NeedsAttention — the update below will catch a genuine access revocation.
                logger.LogWarning(ex, "Availability check skipped: Google refused reading the calendar events. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
            }
            catch (GoogleCalendarException ex)
            {
                logger.LogWarning(ex, "Availability check failed: Google busy or unreachable. WorkspaceId={WorkspaceId} EventId={EventId} Failure={Failure}",
                    workspaceId, eventId, ex.Failure);
                ToolMetrics.CalendarEvent("reschedule_busy");
                throw new ServiceUnavailableException(Busy, ex);
            }
        }

        // When it was, for the log: read before anything saves the new time.
        string was = $"{FormatEventWhen(ev)} ({ev.TimeZone})";
        try
        {
            await UpdateWithRetryAsync(workspaceId, connection, ev.Id.ToString("N"), newTime.Start, newTime.End, newTime.Zone.Id, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure is GoogleCalendarFailure.AccessLost or GoogleCalendarFailure.TokenRejected)
        {
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.Failed)
        {
            logger.LogWarning(ex, "Calendar event not rescheduled: Google refused. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
            ToolMetrics.CalendarEvent("reschedule_refused");
            throw new ValidationException(UpdateRefused);
        }
        catch (GoogleCalendarException ex)
        {
            logger.LogWarning(ex, "Calendar event not rescheduled: Google busy. WorkspaceId={WorkspaceId} EventId={EventId} Failure={Failure}", workspaceId, eventId, ex.Failure);
            ToolMetrics.CalendarEvent("reschedule_busy");
            throw new ServiceUnavailableException(Busy, ex);
        }

        // If a concurrent cancel won the race between our load and this update, treat it as already cancelled.
        if (!await events.TryUpdateTimesAsync(workspaceId, eventId, newTime.StartUtc, newTime.EndUtc, newTime.Zone.Id, ct))
        {
            throw new ValidationException(AlreadyCancelled);
        }

        ev.StartsAt = newTime.StartUtc;
        ev.EndsAt = newTime.EndUtc;
        ev.TimeZone = newTime.Zone.Id;

        ToolMetrics.CalendarEvent("rescheduled");
        logger.LogInformation("Calendar event rescheduled. WorkspaceId={WorkspaceId} EventId={EventId} UserId={UserId}", workspaceId, eventId, userId);
        await AddRescheduleNoteAsync(workspaceId, ev, newTime, userId, authorName, ct);
        if (audit is not null)
        {
            string now = string.Create(CultureInfo.InvariantCulture, $"{newTime.Start:ddd d MMM yyyy, HH:mm}–{newTime.End:HH:mm} ({ev.TimeZone})");
            await audit.RecordInWorkspaceAsync(workspaceId, userId, AuditActions.BookingRescheduled, ev.Title, now,
                [new AuditChange("Time", was, now)], ct);
        }
        return ToResponse(ev);
    }

    private async Task AddCancelNoteAsync(string workspaceId, CalendarEvent ev, string? userId, string authorName, CancellationToken ct)
    {
        string when = FormatEventWhen(ev);
        string text = $"Cancelled appointment: {ev.Title}, {when} ({ev.TimeZone})";
        try
        {
            await notes.AddAsync(workspaceId, ev.ChannelConnectionId, ev.CustomerSender, text, userId ?? string.Empty, authorName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Calendar event cancelled but its note wasn't. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, ev.Id);
        }
    }

    private async Task AddRescheduleNoteAsync(string workspaceId, CalendarEvent ev, Event newTime, string? userId, string authorName, CancellationToken ct)
    {
        string when = string.Create(CultureInfo.InvariantCulture, $"{newTime.Start:ddd d MMM yyyy, HH:mm}–{newTime.End:HH:mm}");
        string text = $"Rescheduled: {ev.Title}, moved to {when} ({ev.TimeZone})";
        try
        {
            await notes.AddAsync(workspaceId, ev.ChannelConnectionId, ev.CustomerSender, text, userId ?? string.Empty, authorName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Calendar event rescheduled but its note wasn't. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, ev.Id);
        }
    }

    // The cancel note shows the original time in the event's zone. Falls back to UTC labels if the zone is gone.
    private static string FormatEventWhen(CalendarEvent ev)
    {
        try
        {
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(ev.TimeZone);
            DateTime start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ev.StartsAt, DateTimeKind.Utc), zone);
            DateTime end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ev.EndsAt, DateTimeKind.Utc), zone);
            return string.Create(CultureInfo.InvariantCulture, $"{start:ddd d MMM yyyy, HH:mm}–{end:HH:mm}");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{ev.StartsAt:ddd d MMM yyyy, HH:mm}–{ev.EndsAt:HH:mm} UTC");
        }
    }

    private async Task DeleteWithRetryAsync(string workspaceId, ToolConnection connection, string eventId, CancellationToken ct)
    {
        try
        {
            await calendar.DeleteEventAsync(await AccessTokenAsync(workspaceId, connection, ct), eventId, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
        {
            tokens.Forget(connection);
            await calendar.DeleteEventAsync(await AccessTokenAsync(workspaceId, connection, ct), eventId, ct);
        }
    }

    private async Task UpdateWithRetryAsync(string workspaceId, ToolConnection connection, string eventId, DateTime start, DateTime end, string timeZone, CancellationToken ct)
    {
        try
        {
            await calendar.UpdateEventTimesAsync(await AccessTokenAsync(workspaceId, connection, ct), eventId, start, end, timeZone, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
        {
            tokens.Forget(connection);
            await calendar.UpdateEventTimesAsync(await AccessTokenAsync(workspaceId, connection, ct), eventId, start, end, timeZone, ct);
        }
    }

    private async Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> ListBusyWithRetryAsync(
        string workspaceId, ToolConnection connection, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        try
        {
            return await calendar.ListBusyPeriodsAsync(await AccessTokenAsync(workspaceId, connection, ct), fromUtc, toUtc, ct);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
        {
            tokens.Forget(connection);
            return await calendar.ListBusyPeriodsAsync(await AccessTokenAsync(workspaceId, connection, ct), fromUtc, toUtc, ct);
        }
    }

    /// <summary>Returns the busy intervals (UTC) on the workspace's Google Calendar within [fromUtc, toUtc).
    /// An empty list means the slot is free. Throws ValidationException when the calendar isn't connected.</summary>
    public async Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> CheckAvailabilityAsync(
        string workspaceId, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        ToolConnection? found = await FindCalendarAsync(workspaceId, ct);
        if (found?.Status == ToolConnectionStatus.NeedsAttention)
        {
            throw new ValidationException(Reconnect);
        }

        if (found is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } connection)
        {
            throw new ValidationException(NotConnected);
        }

        try
        {
            IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await ListBusyWithRetryAsync(workspaceId, connection, fromUtc, toUtc, ct);
            logger.LogInformation("Availability checked. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Free={Free} BusyCount={BusyCount}",
                workspaceId, connection.Id, busy.Count == 0, busy.Count);
            return busy;
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.TokenRejected)
        {
            // The token is genuinely invalid; the owner must reconnect.
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (GoogleCalendarException ex) when (ex.Failure == GoogleCalendarFailure.AccessLost)
        {
            // Don't mark NeedsAttention — the booking tools catch genuine access loss on the write call.
            logger.LogWarning(ex, "Availability check skipped: Google refused reading the calendar events. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            throw new ServiceUnavailableException("Calendar availability couldn't be checked. Try booking directly with create_appointment.", ex);
        }
        catch (GoogleCalendarException ex)
        {
            logger.LogWarning(ex, "Availability check failed: Google busy or unreachable. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure}",
                workspaceId, connection.Id, ex.Failure);
            throw new ServiceUnavailableException(Busy, ex);
        }
    }

    private Event ValidateNewTime(RescheduleCalendarEventRequest request)
    {
        List<string> errors = [];

        if (request.DurationMinutes is < MinMinutes or > MaxMinutes)
        {
            errors.Add("Choose how long it lasts, from 5 minutes to 12 hours.");
        }

        TimeZoneInfo? zone = null;
        if (string.IsNullOrWhiteSpace(request.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out zone))
        {
            errors.Add("Your time zone couldn't be read. Refresh the page and try again.");
        }

        DateTime start = DateTime.SpecifyKind(request.NewStartsAt, DateTimeKind.Unspecified);
        DateTime end = start.AddMinutes(request.DurationMinutes is >= MinMinutes and <= MaxMinutes ? request.DurationMinutes : MinMinutes);
        DateTime startUtc = default, endUtc = default;
        if (zone is not null)
        {
            if (zone.IsInvalidTime(start) || zone.IsInvalidTime(end))
            {
                errors.Add(NoSuchTime);
            }
            else
            {
                startUtc = TimeZoneInfo.ConvertTimeToUtc(start, zone);
                endUtc = TimeZoneInfo.ConvertTimeToUtc(end, zone);

                if (startUtc < Now.AddMinutes(-5))
                {
                    errors.Add("Choose a time from now on.");
                }
                else if (startUtc > Now.AddYears(2))
                {
                    errors.Add("Choose a time within the next two years.");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw errors.Count == 1 ? new ValidationException(errors[0]) : new ValidationException(errors);
        }

        return new Event(string.Empty, null, start, end, startUtc, endUtc, zone!);
    }

    async Task<SchedulingStatus> ISchedulingProvider.GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        CalendarStatusResponse response = await GetStatusAsync(workspaceId, ct);
        return new SchedulingStatus(response.Status, response.Status == CalendarStatus.Connected ? response.AllowDoubleBooking : null);
    }

    async Task<SchedulingAvailability> IDirectBooking.CheckAvailabilityAsync(string workspaceId, AvailabilityRequest request, CancellationToken ct)
    {
        DateTime toUtc = request.StartUtc.AddMinutes(request.DurationMinutes > 0 ? request.DurationMinutes : 60);
        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> busy = await CheckAvailabilityAsync(workspaceId, request.StartUtc, toUtc, ct);
        return new SchedulingAvailability(busy.Count == 0, [.. busy.Select(period => new BusyPeriod(period.StartsAt, period.EndsAt))]);
    }

    // The agent gives times in UTC, so the event is made in UTC.
    Task<CalendarEventResponse> IDirectBooking.BookAsync(
        string workspaceId, string authorName, Guid channelConnectionId, string? sender, BookAppointmentRequest request, CancellationToken ct) =>
        CreateAsync(workspaceId, null, authorName, channelConnectionId, sender,
            new CreateCalendarEventRequest(request.RequestId, request.Title, request.StartsAt, request.DurationMinutes, "UTC", request.Notes), ct);

    Task IDirectBooking.CancelAsync(string workspaceId, string authorName, Guid eventId, CancellationToken ct) =>
        CancelAsync(workspaceId, null, authorName, eventId, ct);

    Task<CalendarEventResponse> IDirectBooking.RescheduleAsync(
        string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, int durationMinutes, CancellationToken ct) =>
        RescheduleAsync(workspaceId, null, authorName, eventId, new RescheduleCalendarEventRequest(newStartUtc, durationMinutes, "UTC"), ct);

    // A booking made through another tool (Cal.com) isn't in Google: here it reads like one that doesn't exist.
    private async Task<CalendarEvent?> FindGoogleEventAsync(string workspaceId, Guid id, CancellationToken ct) =>
        await events.FindAsync(workspaceId, id, ct) is { ToolId: null or ToolCatalog.GoogleCalendar } found ? found : null;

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
        DateTime end = start.AddMinutes(request.DurationMinutes is >= MinMinutes and <= MaxMinutes ? request.DurationMinutes : MinMinutes);
        DateTime startUtc = default, endUtc = default;
        if (request.StartsAt is null)
        {
            errors.Add("Choose when it starts.");
        }
        else if (zone is not null)
        {
            // Worked out here, before Google is asked, so nothing can fail after the event is made.
            if (zone.IsInvalidTime(start) || zone.IsInvalidTime(end))
            {
                errors.Add(NoSuchTime);
            }
            else
            {
                startUtc = TimeZoneInfo.ConvertTimeToUtc(start, zone);
                endUtc = TimeZoneInfo.ConvertTimeToUtc(end, zone);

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
        }

        if (errors.Count > 0)
        {
            throw errors.Count == 1 ? new ValidationException(errors[0]) : new ValidationException(errors);
        }

        return new Event(title, notes, start, end, startUtc, endUtc, zone!);
    }

    private static CalendarEventResponse ToResponse(CalendarEvent saved) =>
        new (saved.Id, saved.Title, saved.StartsAt, saved.EndsAt, saved.TimeZone, saved.Link);

    private sealed record Event(string Title, string? Notes, DateTime Start, DateTime End, DateTime StartUtc, DateTime EndUtc, TimeZoneInfo Zone);
}
