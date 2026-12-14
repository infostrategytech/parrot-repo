using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
/// Booking through a workspace's Cal.com, for its agents. The workspace always comes from the caller (the agent's
/// service token); another workspace's Cal.com, or its bookings, read exactly like none. Services are the event types
/// the owner chose when connecting, kept on the connection, so offering them needs no call to Cal.com.
/// </summary>
/// <remarks>
/// Cal.com has no idempotency key. A booking is recorded here as pending (no Cal.com uid) before Cal.com is asked,
/// with our request id in its metadata; a retry of a pending one looks it up at Cal.com before booking again.
/// </remarks>
public sealed partial class CalComBookingService(
    IToolConnectionRepository connections,
    ICalendarEventRepository events,
    IWorkspaceConnectionDirectory channels,
    IConversationNoteStore notes,
    ICalComAccessTokens tokens,
    ICalComClient calCom,
    TimeProvider clock,
    IAppLogger<CalComBookingService> logger,
    IAuditTrail? audit = null) : IDirectBooking, IBookingLinks
{
    public const string NotConnected = "Cal.com is not connected for this workspace. The owner can connect it on the Tools page.";
    public const string Reconnect = "Cal.com needs reconnecting. The owner can reconnect it on the Tools page.";
    public const string Busy = "Cal.com didn't answer. Try again in a moment with the same request_id.";
    public const string OptionNotFound = "Booking option not found.";
    public const string ChooseOption = "Choose a booking option first: call get_booking_options and pass its uri as option_uri.";
    public const string SlotTaken = "That time can't be booked. Please choose another time.";
    public const string Refused = "Cal.com couldn't book this. Check the time and the customer's details, then try again.";
    public const string CancelRefused = "Cal.com couldn't cancel this booking. Try again.";
    public const string UpdateRefused = "Cal.com couldn't move this booking. Check the new time and try again.";
    public const string StillBooking = "This appointment is still being booked. Try again in a moment.";

    // Same words as the Google path's, so the two can't be told apart by a caller guessing ids.
    public const string ConversationNotFound = CalendarEventService.ConversationNotFound;
    public const string EventNotFound = CalendarEventService.EventNotFound;
    public const string AlreadyCancelled = CalendarEventService.AlreadyCancelled;

    public const int MaxName = 100;
    public const int MaxEmail = 254;
    public const int MaxTitle = CalendarEventService.MaxTitle;
    public const int MaxNotes = CalendarEventService.MaxNotes;

    // How far ahead check_availability looks for other times, and how many it offers.
    private static readonly TimeSpan SearchAhead = TimeSpan.FromDays(7);
    private const int MaxOtherStarts = 5;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public string ToolId => ToolCatalog.CalCom;

    // Cal.com books event types, so a booking is always for one of the services the owner chose.
    public bool RequiresOption => true;

    public async Task<CalComStatusResponse> GetStatusAsync(string workspaceId, CancellationToken ct)
    {
        (ToolConnection? connection, CalComConnectionSettings? settings) = await FindAsync(workspaceId, ct);
        CalendarStatus status = connection switch
        {
            { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } when settings is { Pending: false } => CalendarStatus.Connected,
            { Status: ToolConnectionStatus.NeedsAttention } => CalendarStatus.NeedsAttention,
            _ => CalendarStatus.NotConnected,
        };

        IReadOnlyList<CalComServiceItem> services = status == CalendarStatus.Connected
            ? [.. Offered(settings!).Select(eventType => new CalComServiceItem(eventType.Id, eventType.Name, eventType.DurationMinutes, eventType.BookingUrl))]
            : [];
        return new CalComStatusResponse(status, services);
    }

    async Task<SchedulingStatus> ISchedulingProvider.GetStatusAsync(string workspaceId, CancellationToken ct) =>
        new((await GetStatusAsync(workspaceId, ct)).Status);

    async Task<IReadOnlyList<BookingOption>> IBookingLinks.GetOptionsAsync(string workspaceId, CancellationToken ct)
    {
        CalComStatusResponse status = await GetStatusAsync(workspaceId, ct);
        if (status.Status != CalendarStatus.Connected)
        {
            throw new ValidationException(NotConnected);
        }

        return [.. status.Services.Select(service => new BookingOption(service.Id, service.Name, service.DurationMinutes))];
    }

    /// <summary>The service's public booking page, where the customer picks their own time. Cal.com has no one-time
    /// links, so it's always the permanent page.</summary>
    public async Task<BookingLinkResponse> CreateLinkAsync(string workspaceId, string optionId, CancellationToken ct)
    {
        (_, CalComStoredEventType eventType) = await FindOptionAsync(workspaceId, optionId, ct);
        logger.LogInformation("Cal.com booking link shared. WorkspaceId={WorkspaceId} EventTypeId={EventTypeId}", workspaceId, eventType.Id);
        return new BookingLinkResponse(eventType.BookingUrl, eventType.Name, false);
    }

    /// <summary>Whether the service can be booked at the start asked, and the next times it can within a week. The
    /// service sets the length, so the request's is ignored.</summary>
    public async Task<SchedulingAvailability> CheckAvailabilityAsync(string workspaceId, AvailabilityRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OptionId))
        {
            throw new ValidationException(ChooseOption);
        }

        DateTime startUtc = request.StartUtc;
        (ToolConnection connection, CalComStoredEventType eventType) = await FindOptionAsync(workspaceId, request.OptionId, ct);
        long eventTypeId = EventTypeId(eventType);
        DateTime from = startUtc < Now ? Now : startUtc;

        IReadOnlyList<DateTime> starts = await CallAsync(workspaceId, connection, "availability_busy",
            token => calCom.GetAvailableStartsAsync(token, eventTypeId, from, from + SearchAhead, ct), ct);
        bool available = starts.Contains(startUtc);
        logger.LogInformation("Cal.com availability checked. WorkspaceId={WorkspaceId} EventTypeId={EventTypeId} Free={Free} OtherCount={OtherCount}",
            workspaceId, eventType.Id, available, starts.Count);
        return new SchedulingAvailability(available, [], [.. starts.Where(start => start != startUtc).Take(MaxOtherStarts)]);
    }

    public async Task<CalendarEventResponse> BookAsync(
        string workspaceId, string authorName, Guid channelConnectionId, string? sender, BookAppointmentRequest request, CancellationToken ct)
    {
        string customer = sender?.Trim() ?? string.Empty;
        if (customer.Length is 0 or > CalendarEventService.MaxSender || !(await channels.ListAsync(workspaceId)).Any(channel => channel.Id == channelConnectionId))
        {
            throw new NotFoundException(ConversationNotFound);
        }

        if (string.IsNullOrWhiteSpace(request.OptionId))
        {
            throw new ValidationException(ChooseOption);
        }

        (ToolConnection connection, CalComStoredEventType eventType) = await FindOptionAsync(workspaceId, request.OptionId, ct);
        CalComConnectionSettings settings = CalComConnectionSettings.TryParse(connection.SettingsJson)!;
        Booking wanted = Validate(request, settings.TimeZone);
        long eventTypeId = EventTypeId(eventType);

        CalendarEvent? earlier = await events.FindAsync(workspaceId, request.RequestId, ct);
        if (earlier is not null && (earlier.ExternalId is not null || earlier.CancelledAt is not null || earlier.ToolId != ToolCatalog.CalCom))
        {
            // Sent again (a retry, a double press): it's already booked.
            ToolMetrics.CalendarEvent("repeated");
            return ToResponse(earlier);
        }

        CalendarEvent row = earlier ?? new CalendarEvent
        {
            Id = request.RequestId,
            WorkspaceId = workspaceId,
            ToolConnectionId = connection.Id,
            ToolId = ToolCatalog.CalCom,
            ChannelConnectionId = channelConnectionId,
            CustomerSender = customer,
            Title = wanted.Title ?? eventType.Name,
            StartsAt = wanted.StartUtc,
            EndsAt = wanted.StartUtc.AddMinutes(eventType.DurationMinutes > 0 ? eventType.DurationMinutes : 30),
            TimeZone = wanted.TimeZone,
            CreatedAt = Now,
        };

        // Recorded before Cal.com is asked: if its answer is lost, the retry finds this and looks the booking up.
        bool pendingBefore = earlier is not null;
        if (!pendingBefore && !await events.TryAddAsync(row, ct))
        {
            pendingBefore = true;
            row = await events.FindAsync(workspaceId, request.RequestId, ct) ?? row;
            if (row.ExternalId is not null) return ToResponse(row);
        }

        CalComBooking? booked = null;
        if (pendingBefore)
        {
            booked = await CallAsync(workspaceId, connection, "booking_busy",
                token => calCom.FindBookingAsync(token, eventTypeId, row.StartsAt, request.RequestId, ct), ct);
            if (booked is not null)
            {
                logger.LogInformation("Cal.com booking found for a retried request. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, row.Id);
            }
        }

        if (booked is null)
        {
            CalComNewBooking sent = new(eventTypeId, wanted.StartUtc, wanted.Name, wanted.Email, wanted.Phone, wanted.TimeZone, wanted.Notes, request.RequestId);
            try
            {
                booked = await CallAsync(workspaceId, connection, "booking_busy", token => calCom.CreateBookingAsync(token, sent, ct), ct);
            }
            catch (ValidationException)
            {
                // Cal.com refused it outright, so nothing was booked: drop the pending row and let a retry start afresh.
                await events.TryDeleteUnbookedAsync(workspaceId, row.Id, CancellationToken.None);
                throw;
            }
        }

        string link = BookingUrl(booked.Uid);
        if (!await events.TrySetBookingAsync(workspaceId, row.Id, booked.Uid, booked.StartUtc, booked.EndUtc, link, ct))
        {
            // Cancelled here while Cal.com was booking it: the booking is real, so say so in the log for the team.
            logger.LogWarning("Cal.com booked an appointment that had been cancelled here. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, row.Id);
        }

        row.ExternalId = booked.Uid;
        row.StartsAt = booked.StartUtc;
        row.EndsAt = booked.EndUtc;
        row.Link = link;

        ToolMetrics.CalendarEvent("cal_com_booked");
        logger.LogInformation("Cal.com booking made. WorkspaceId={WorkspaceId} EventId={EventId} EventTypeId={EventTypeId} ChannelConnectionId={ChannelConnectionId}",
            workspaceId, row.Id, eventType.Id, channelConnectionId);
        string when = $"{FormatWhen(row)} ({row.TimeZone})";
        await AddNoteAsync(workspaceId, row, $"Booked on Cal.com: {row.Title}, {when}\n{link}", authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, null, AuditActions.BookingCreated, row.Title, when, ct: ct);
        }

        return ToResponse(row);
    }

    public async Task CancelAsync(string workspaceId, string authorName, Guid eventId, CancellationToken ct)
    {
        CalendarEvent row = await FindCalComEventAsync(workspaceId, eventId, ct) ?? throw new NotFoundException(EventNotFound);
        if (row.CancelledAt is not null)
        {
            return;
        }

        if (row.ExternalId is not { } uid)
        {
            throw new ValidationException(StillBooking);
        }

        ToolConnection connection = await ConnectedAsync(workspaceId, ct);
        try
        {
            await CallAsync(workspaceId, connection, "cancel_busy", async token =>
            {
                await calCom.CancelBookingAsync(token, uid, ct);
                return true;
            }, ct);
        }
        catch (ValidationException ex) when (ex.Message == Refused)
        {
            // Cancelled at Cal.com already (by the customer, say): what was asked is done.
            if (!await IsCancelledAtCalComAsync(workspaceId, connection, uid, ct))
            {
                throw new ValidationException(CancelRefused);
            }

            logger.LogInformation("Cal.com booking was already cancelled there. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
        }

        await events.TryCancelAsync(workspaceId, eventId, Now, ct);
        ToolMetrics.CalendarEvent("cal_com_cancelled");
        logger.LogInformation("Cal.com booking cancelled. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
        string when = $"{FormatWhen(row)} ({row.TimeZone})";
        await AddNoteAsync(workspaceId, row, $"Cancelled appointment: {row.Title}, {when}", authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, null, AuditActions.BookingCancelled, row.Title, when, ct: ct);
        }
    }

    Task<CalendarEventResponse> IDirectBooking.RescheduleAsync(
        string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, int durationMinutes, CancellationToken ct) =>
        RescheduleAsync(workspaceId, authorName, eventId, newStartUtc, ct);

    /// <summary>Moves the booking. Cal.com sets the length from the service, so only the start is asked for.</summary>
    public async Task<CalendarEventResponse> RescheduleAsync(string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, CancellationToken ct)
    {
        CalendarEvent row = await FindCalComEventAsync(workspaceId, eventId, ct) ?? throw new NotFoundException(EventNotFound);
        if (row.CancelledAt is not null)
        {
            throw new ValidationException(AlreadyCancelled);
        }

        if (row.ExternalId is not { } uid)
        {
            throw new ValidationException(StillBooking);
        }

        ValidateStart(newStartUtc, []);
        ToolConnection connection = await ConnectedAsync(workspaceId, ct);

        // The owner moves it, so Cal.com doesn't hold it for the owner to confirm.
        string? owner = connection.AccountName is { } account && account.Contains('@') ? account : null;
        string was = $"{FormatWhen(row)} ({row.TimeZone})";
        CalComBooking moved;
        try
        {
            moved = await CallAsync(workspaceId, connection, "reschedule_busy", token => calCom.RescheduleBookingAsync(token, uid, newStartUtc, owner, ct), ct);
        }
        catch (ValidationException ex) when (ex.Message == Refused)
        {
            throw new ValidationException(UpdateRefused);
        }

        string link = BookingUrl(moved.Uid);
        if (!await events.TrySetBookingAsync(workspaceId, eventId, moved.Uid, moved.StartUtc, moved.EndUtc, link, ct))
        {
            throw new ValidationException(AlreadyCancelled);
        }

        row.ExternalId = moved.Uid;
        row.StartsAt = moved.StartUtc;
        row.EndsAt = moved.EndUtc;
        row.Link = link;

        ToolMetrics.CalendarEvent("cal_com_rescheduled");
        logger.LogInformation("Cal.com booking rescheduled. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, eventId);
        string now = $"{FormatWhen(row)} ({row.TimeZone})";
        await AddNoteAsync(workspaceId, row, $"Rescheduled on Cal.com: {row.Title}, moved to {now}\n{link}", authorName, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, null, AuditActions.BookingRescheduled, row.Title, now, [new AuditChange("Time", was, now)], ct);
        }

        return ToResponse(row);
    }

    /// <summary>
    /// Runs a Cal.com call with the connection's access token. A token Cal.com refuses is dropped and the call made
    /// once more with a fresh one (a refused call changed nothing). Failures become the errors the agent sees:
    /// ValidationException when trying again won't help, ServiceUnavailableException when it might.
    /// </summary>
    private async Task<T> CallAsync<T>(string workspaceId, ToolConnection connection, string busyOutcome, Func<string, Task<T>> call, CancellationToken ct)
    {
        try
        {
            try
            {
                return await call(await AccessTokenAsync(workspaceId, connection, ct));
            }
            catch (CalComException ex) when (ex.Failure == CalComFailure.TokenRejected)
            {
                tokens.Forget(connection);
                return await call(await AccessTokenAsync(workspaceId, connection, ct));
            }
        }
        catch (CalComException ex) when (ex.Failure is CalComFailure.TokenRejected or CalComFailure.AccessLost)
        {
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (CalComException ex) when (ex.Failure == CalComFailure.SlotTaken)
        {
            logger.LogInformation("Cal.com refused the time: not free. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            ToolMetrics.CalendarEvent("slot_taken");
            throw new ValidationException(SlotTaken);
        }
        catch (CalComException ex) when (ex.Failure == CalComFailure.Failed)
        {
            logger.LogWarning(ex, "Cal.com refused the request. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            ToolMetrics.CalendarEvent("cal_com_refused");
            throw new ValidationException(Refused);
        }
        catch (CalComException ex)
        {
            logger.LogWarning(ex, "Cal.com busy or unreachable. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure}", workspaceId, connection.Id, ex.Failure);
            ToolMetrics.CalendarEvent(busyOutcome);
            throw new ServiceUnavailableException(Busy, ex);
        }
    }

    private async Task<string> AccessTokenAsync(string workspaceId, ToolConnection connection, CancellationToken ct)
    {
        try
        {
            return await tokens.GetAsync(connection, ct);
        }
        catch (Exception ex) when (ex is CalComAccessRevokedException or CryptographicException)
        {
            // Cal.com dropped it, or the stored token can't be read: either way only signing in again fixes it.
            await MarkNeedsAttentionAsync(workspaceId, connection, ex);
            throw new ValidationException(Reconnect);
        }
        catch (CalComOAuthException ex)
        {
            logger.LogWarning(ex, "Cal.com token request failed. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
            ToolMetrics.CalendarEvent("cal_com_token_busy");
            throw new ServiceUnavailableException(Busy, ex);
        }
    }

    private async Task MarkNeedsAttentionAsync(string workspaceId, ToolConnection connection, Exception why)
    {
        logger.LogWarning(why, "Cal.com needs reconnecting. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        ToolMetrics.CalendarEvent("needs_reconnect");
        tokens.Forget(connection);

        // Not the request's token: the mark should land even if the caller has gone.
        if (await connections.TryMarkNeedsAttentionAsync(workspaceId, connection.Id, Now, CancellationToken.None))
        {
            ToolMetrics.NeedsAttention.Add(1);
        }
    }

    private async Task<bool> IsCancelledAtCalComAsync(string workspaceId, ToolConnection connection, string uid, CancellationToken ct)
    {
        try
        {
            CalComBooking? booking = await CallAsync(workspaceId, connection, "cancel_busy", token => calCom.GetBookingAsync(token, uid, ct), ct);
            return booking?.Status is "cancelled" or "rejected";
        }
        catch (Exception ex) when (ex is ValidationException or ServiceUnavailableException)
        {
            return false;
        }
    }

    // Best effort: the booking is made and recorded, so a missing note only means the team doesn't see the line.
    private async Task AddNoteAsync(string workspaceId, CalendarEvent row, string text, string authorName, CancellationToken ct)
    {
        try
        {
            await notes.AddAsync(workspaceId, row.ChannelConnectionId, row.CustomerSender, text, string.Empty, authorName, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cal.com booking changed but its note wasn't added. WorkspaceId={WorkspaceId} EventId={EventId}", workspaceId, row.Id);
        }
    }

    /// <summary>A service the owner offers, on a connected Cal.com. Throws ValidationException when Cal.com can't be
    /// used and NotFoundException for an option it doesn't offer.</summary>
    private async Task<(ToolConnection Connection, CalComStoredEventType EventType)> FindOptionAsync(string workspaceId, string? optionId, CancellationToken ct)
    {
        ToolConnection connection = await ConnectedAsync(workspaceId, ct);
        CalComConnectionSettings settings = CalComConnectionSettings.TryParse(connection.SettingsJson)!;
        CalComStoredEventType eventType = Offered(settings).FirstOrDefault(eventType => eventType.Id == optionId?.Trim())
            ?? throw new NotFoundException(OptionNotFound);
        return (connection, eventType);
    }

    private async Task<ToolConnection> ConnectedAsync(string workspaceId, CancellationToken ct)
    {
        (ToolConnection? connection, CalComConnectionSettings? settings) = await FindAsync(workspaceId, ct);
        if (connection?.Status == ToolConnectionStatus.NeedsAttention)
        {
            throw new ValidationException(Reconnect);
        }

        if (connection is not { Status: ToolConnectionStatus.Connected, RefreshTokenEncrypted: not null } || settings is not { Pending: false })
        {
            throw new ValidationException(NotConnected);
        }

        return connection;
    }

    private static IEnumerable<CalComStoredEventType> Offered(CalComConnectionSettings settings) =>
        settings.EventTypes.Where(eventType => !eventType.Hidden && Uri.TryCreate(eventType.BookingUrl, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps);

    // Ids come from Cal.com as numbers; one that isn't reads like an option that doesn't exist.
    private static long EventTypeId(CalComStoredEventType eventType) =>
        long.TryParse(eventType.Id, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : throw new NotFoundException(OptionNotFound);

    private async Task<(ToolConnection? Connection, CalComConnectionSettings? Settings)> FindAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> all = await connections.GetByWorkspaceAsync(workspaceId, ct);
        ToolConnection? connection = all.FirstOrDefault(c => c.ToolId == ToolCatalog.CalCom);
        return (connection, connection is null ? null : CalComConnectionSettings.TryParse(connection.SettingsJson));
    }

    // Another tool's appointment, or another workspace's, reads like one that doesn't exist.
    private async Task<CalendarEvent?> FindCalComEventAsync(string workspaceId, Guid id, CancellationToken ct) =>
        await events.FindAsync(workspaceId, id, ct) is { ToolId: ToolCatalog.CalCom } found ? found : null;

    private Booking Validate(BookAppointmentRequest request, string? accountTimeZone)
    {
        List<string> errors = [];
        if (request.RequestId == Guid.Empty)
        {
            errors.Add("Something went wrong preparing this booking. Try again.");
        }

        string? title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        if (title?.Length > MaxTitle)
        {
            errors.Add($"Keep the title to {MaxTitle} characters.");
        }

        string? notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (notes?.Length > MaxNotes)
        {
            errors.Add($"Keep the notes to {MaxNotes} characters.");
        }

        string name = request.CustomerName?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            errors.Add("Give the customer's name.");
        }
        else if (name.Length > MaxName)
        {
            errors.Add($"Keep the customer's name to {MaxName} characters.");
        }

        string? email = string.IsNullOrWhiteSpace(request.CustomerEmail) ? null : request.CustomerEmail.Trim();
        string? phone = string.IsNullOrWhiteSpace(request.CustomerPhone) ? null : request.CustomerPhone.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (email is null && phone is null)
        {
            errors.Add("Give the customer's email or phone number.");
        }

        if (email is not null && (email.Length > MaxEmail || !EmailPattern().IsMatch(email)))
        {
            errors.Add("The customer's email doesn't look right. Check it and try again.");
        }

        if (phone is not null && !PhonePattern().IsMatch(phone))
        {
            errors.Add("Give the customer's phone number in international format, such as +2348012345678.");
        }

        string timeZone = request.TimeZone?.Trim() is { Length: > 0 } asked ? asked : accountTimeZone ?? "UTC";
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            errors.Add("The customer's time zone couldn't be read. Use a name such as Africa/Lagos.");
        }

        DateTime startUtc = DateTime.SpecifyKind(request.StartsAt, DateTimeKind.Utc);
        ValidateStart(startUtc, errors);
        return new Booking(title, notes, name, email, phone, timeZone, startUtc);
    }

    // Collects into errors when given some to add to; throws on its own otherwise.
    private void ValidateStart(DateTime startUtc, List<string> errors)
    {
        if (startUtc < Now.AddMinutes(-5))
        {
            errors.Add("Choose a time from now on.");
        }
        else if (startUtc > Now.AddYears(2))
        {
            errors.Add("Choose a time within the next two years.");
        }

        if (errors.Count > 0)
        {
            throw errors.Count == 1 ? new ValidationException(errors[0]) : new ValidationException(errors);
        }
    }

    private static string BookingUrl(string uid) => $"https://app.cal.com/booking/{Uri.EscapeDataString(uid)}";

    private static string FormatWhen(CalendarEvent row)
    {
        try
        {
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(row.TimeZone);
            DateTime start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.StartsAt, DateTimeKind.Utc), zone);
            DateTime end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.EndsAt, DateTimeKind.Utc), zone);
            return string.Create(CultureInfo.InvariantCulture, $"{start:ddd d MMM yyyy, HH:mm}–{end:HH:mm}");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{row.StartsAt:ddd d MMM yyyy, HH:mm}–{row.EndsAt:HH:mm} UTC");
        }
    }

    private static CalendarEventResponse ToResponse(CalendarEvent row) =>
        new(row.Id, row.Title, row.StartsAt, row.EndsAt, row.TimeZone, row.Link);

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^\+[1-9]\d{6,14}$")]
    private static partial Regex PhonePattern();

    private sealed record Booking(string? Title, string? Notes, string Name, string? Email, string? Phone, string TimeZone, DateTime StartUtc);
}
