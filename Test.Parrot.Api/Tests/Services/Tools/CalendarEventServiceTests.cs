using Parrot.Application.Audit;
using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

using Test.Parrot.Api.Tests.Audit;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Adding an event from a conversation: only on the workspace's own conversations, in the creator's time zone, once
// per request, with a note for the team and nothing to the customer; a calendar Google stopped accepting is marked
// for reconnecting, and Google being busy is said plainly.
public sealed class CalendarEventServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private const string Lagos = "Africa/Lagos";

    // 1 December 2026, 09:00 UTC (10:00 in Lagos).
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeToolConnectionRepository _connections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeGoogleAccessTokens _tokens = new(new FakeToolCredentialProtector());
    private readonly FakeGoogleCalendarClient _calendar = new();
    private readonly Guid _whatsApp = Guid.NewGuid();
    private readonly Guid _theirWhatsApp = Guid.NewGuid();
    private readonly ToolConnection _connection;

    public CalendarEventServiceTests()
    {
        _channels.Channels[Mine] = [_whatsApp];
        _channels.Channels[Theirs] = [_theirWhatsApp];
        _connection = new ToolConnection
        {
            WorkspaceId = Mine,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "owner@business.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-1",
            Revision = 4,
        };
        _connections.Connections.Add(_connection);
    }

    [Fact]
    public async Task CreateAsync_WhenConnected_AddsItToGoogleInTheCreatorsZoneAndNotesTheConversation()
    {
        CreateCalendarEventRequest request = Request();

        CalendarEventResponse added = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", request, default);

        (string accessToken, GoogleCalendarEvent sent) = Assert.Single(_calendar.Inserted);
        Assert.Equal("access-refresh-1-1", accessToken);
        Assert.Equal((request.RequestId.ToString("N"), "Appointment with Ada", Lagos), (sent.Id, sent.Summary, sent.TimeZone));
        Assert.Equal((new DateTime(2026, 12, 2, 10, 0, 0), new DateTime(2026, 12, 2, 11, 0, 0)), (sent.Start, sent.End));
        Assert.Equal((new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0)), (added.StartsAt, added.EndsAt));
        Assert.Equal($"https://www.google.com/calendar/event?eid={request.RequestId:N}", added.Link);
        CalendarEvent saved = Assert.Single(_events.Events);
        Assert.Equal((Mine, _whatsApp, "2348012345678", "user-1"), (saved.WorkspaceId, saved.ChannelConnectionId, saved.CustomerSender, saved.CreatedBy));
        (string Owner, Guid Connection, string Sender, string Text, string AuthorName) note = Assert.Single(_notes.Added);
        Assert.Equal((Mine, _whatsApp, "2348012345678", "ada@business.test"), (note.Owner, note.Connection, note.Sender, note.AuthorName));
        Assert.StartsWith("Added to Google Calendar: Appointment with Ada, Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)", note.Text);
        Assert.Contains(added.Link!, note.Text);
    }

    [Fact]
    public async Task CreateAsync_IsLoggedAsABookingByWhoAddedIt_WithWhen()
    {
        RecordingAuditTrail audit = new();

        await Service(audit).CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        RecordingAuditTrail.Entry logged = audit.Single(AuditActions.BookingCreated);
        Assert.Equal((Mine, "user-1", "Appointment with Ada", "Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)"),
            (logged.WorkspaceId, logged.Actor, logged.Subject, logged.Detail));
    }

    [Fact]
    public async Task CreateAsync_SendsTheNotesToGoogleOnlyNotToParrotsRecordOrTheNote()
    {
        await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(notes: "Bring the fabric swatches"), default);

        Assert.Equal("Bring the fabric swatches", Assert.Single(_calendar.Inserted).Event.Description);
        Assert.DoesNotContain("swatches", Assert.Single(_notes.Added).Text);
        Assert.DoesNotContain(typeof(CalendarEvent).GetProperties(), property => property.Name.Contains("Note", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateAsync_SentAgain_ReturnsTheSameEventWithoutAskingGoogleAgain()
    {
        CreateCalendarEventRequest request = Request();
        CalendarEventResponse first = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", request, default);

        CalendarEventResponse again = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", request, default);

        Assert.Equal(first, again);
        Assert.Single(_calendar.Inserted);
        Assert.Single(_notes.Added);
    }

    [Fact]
    public async Task CreateAsync_ForAnotherWorkspacesConversation_ThrowsTheSameNotFoundAsARandomOneAndSendsNothing()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _theirWhatsApp, "2348012345678", Request(), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", Guid.NewGuid(), "2348012345678", Request(), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(CalendarEventService.ConversationNotFound, foreign.Message);
        Assert.Empty(_calendar.Inserted);
        Assert.Equal(0, _tokens.Asked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task CreateAsync_WithoutACustomer_ThrowsNotFound(string? sender)
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, sender, Request(), default));

        Assert.Empty(_calendar.Inserted);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("unfinished")]
    public async Task CreateAsync_WhenNoCalendarIsConnected_SaysTheOwnerCanConnectIt(string which)
    {
        if (which == "none") _connections.Connections.Clear();
        else _connection.Status = ToolConnectionStatus.SetupIncomplete;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.NotConnected, error.Message);
        Assert.Equal(0, _tokens.Asked);
    }

    [Fact]
    public async Task CreateAsync_WhenItNeedsReconnecting_SaysSoWithoutAskingGoogle()
    {
        _connection.Status = ToolConnectionStatus.NeedsAttention;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(0, _tokens.Asked);
    }

    [Fact]
    public async Task CreateAsync_WhenGoogleRevokedAccess_MarksItForReconnectingAndSaysSo()
    {
        _tokens.Fails = new GoogleAccessRevokedException("Google answered 400 invalid_grant.");

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
        Assert.Empty(_calendar.Inserted);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task CreateAsync_WhenGoogleNoLongerLetsItAddEvents_MarksItForReconnecting()
    {
        _calendar.Fails = GoogleCalendarFailure.AccessLost;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
    }

    [Fact]
    public async Task CreateAsync_WhenGoogleRefusesAHeldAccessToken_TriesOnceMoreWithAFreshOne()
    {
        _calendar.Fails = GoogleCalendarFailure.TokenRejected;
        _calendar.FailFirst = 1;

        await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        Assert.Equal(1, _tokens.Forgotten);
        Assert.Equal("access-refresh-1-2", Assert.Single(_calendar.Inserted).AccessToken);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
    }

    [Fact]
    public async Task CreateAsync_WhenGoogleRefusesAFreshTokenToo_MarksItForReconnecting()
    {
        _calendar.Fails = GoogleCalendarFailure.TokenRejected;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(2, _calendar.Calls);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
    }

    [Theory]
    [InlineData("calendar")]
    [InlineData("token")]
    public async Task CreateAsync_WhenGoogleIsBusy_ThrowsServiceUnavailableKeepsItConnectedAndSavesNothing(string which)
    {
        if (which == "calendar") _calendar.Fails = GoogleCalendarFailure.Busy;
        else _tokens.Fails = new GoogleOAuthException("Google answered 503 (no error code).");

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
        Assert.Empty(_events.Events);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task CreateAsync_WhenGoogleRefusesTheEventItself_SaysSoWithoutCallingItBusy()
    {
        _calendar.Fails = GoogleCalendarFailure.Failed;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Refused, error.Message);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
        Assert.Empty(_events.Events);
    }

    [Theory]
    [InlineData(2027, 3, 28, 0, 30, 60)] // ends at 01:30, which London skips that night
    [InlineData(2027, 3, 28, 1, 15, 30)] // starts in the gap
    public async Task CreateAsync_WhenATimeDoesntExistBecauseTheClocksChange_SaysSoBeforeAskingGoogle(int year, int month, int day, int hour, int minute, int length)
    {
        CreateCalendarEventRequest request = Request() with { StartsAt = new DateTime(year, month, day, hour, minute, 0), DurationMinutes = length, TimeZone = "Europe/London" };

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", request, default));

        Assert.Equal(CalendarEventService.NoSuchTime, error.Message);
        Assert.Empty(_calendar.Inserted);
    }

    [Fact]
    public async Task CreateAsync_WithASenderLongerThanAnyConversations_ThrowsNotFoundBeforeAskingGoogle()
    {
        await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, new string('9', 257), Request(), default));

        Assert.Empty(_calendar.Inserted);
    }

    [Fact]
    public async Task CreateAsync_WhenTheNoteCantBeAdded_StillReturnsTheEvent()
    {
        _notes.Fails = true;

        CalendarEventResponse added = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        Assert.Single(_events.Events);
        Assert.NotNull(added.Link);
    }

    [Theory]
    [InlineData("empty-title", "Give the event a title.")]
    [InlineData("long-title", "Keep the title to 200 characters.")]
    [InlineData("too-short", "Choose how long it lasts, from 5 minutes to 12 hours.")]
    [InlineData("too-long", "Choose how long it lasts, from 5 minutes to 12 hours.")]
    [InlineData("bad-zone", "Your time zone couldn't be read. Refresh the page and try again.")]
    [InlineData("no-start", "Choose when it starts.")]
    [InlineData("past", "Choose a time from now on.")]
    [InlineData("far", "Choose a time within the next two years.")]
    [InlineData("long-notes", "Keep the notes to 4000 characters.")]
    public async Task CreateAsync_WithSomethingToFix_SaysWhatAndSendsNothing(string what, string message)
    {
        CreateCalendarEventRequest request = what switch
        {
            "empty-title" => Request() with { Title = "  " },
            "long-title" => Request() with { Title = new string('a', 201) },
            "too-short" => Request() with { DurationMinutes = 4 },
            "too-long" => Request() with { DurationMinutes = 721 },
            "bad-zone" => Request() with { TimeZone = "Lagos/Nowhere" },
            "no-start" => Request() with { StartsAt = null },
            "past" => Request() with { StartsAt = new DateTime(2026, 12, 1, 9, 0, 0) },
            "far" => Request() with { StartsAt = new DateTime(2029, 1, 1, 9, 0, 0) },
            _ => Request(notes: new string('n', 4001)),
        };

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", request, default));

        Assert.Equal(message, error.Message);
        Assert.Equal(0, _tokens.Asked);
        Assert.Empty(_calendar.Inserted);
    }

    [Theory]
    [InlineData(ToolConnectionStatus.Connected, CalendarStatus.Connected)]
    [InlineData(ToolConnectionStatus.NeedsAttention, CalendarStatus.NeedsAttention)]
    [InlineData(ToolConnectionStatus.SetupIncomplete, CalendarStatus.NotConnected)]
    public async Task GetStatusAsync_SaysWhetherEventsCanBeAdded(ToolConnectionStatus status, CalendarStatus expected)
    {
        _connection.Status = status;

        Assert.Equal(expected, (await Service().GetStatusAsync(Mine, default)).Status);
        Assert.Equal(CalendarStatus.NotConnected, (await Service().GetStatusAsync(Theirs, default)).Status);
    }

    private static CreateCalendarEventRequest Request(string? notes = null) =>
        new(Guid.NewGuid(), "Appointment with Ada", new DateTime(2026, 12, 2, 10, 0, 0), 60, Lagos, notes);

    private CalendarEventService Service() => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private CalendarEventService Service(IAuditTrail audit) => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>(), audit), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

// Cancelling and rescheduling events that the team already added to Google Calendar.
public sealed class CalendarEventCancelTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private const string Lagos = "Africa/Lagos";

    // 1 December 2026, 09:00 UTC (10:00 in Lagos).
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeToolConnectionRepository _connections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeGoogleAccessTokens _tokens = new(new FakeToolCredentialProtector());
    private readonly FakeGoogleCalendarClient _calendar = new();
    private readonly ToolConnection _connection;
    private readonly CalendarEvent _event;

    public CalendarEventCancelTests()
    {
        _channels.Channels[Mine] = [Guid.NewGuid()];
        _connection = new ToolConnection
        {
            WorkspaceId = Mine,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "owner@business.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-1",
            Revision = 4,
        };
        _connections.Connections.Add(_connection);

        // An event already in Google Calendar (created 30 Nov, starts 2 Dec 10:00 Lagos = 09:00 UTC).
        _event = new CalendarEvent
        {
            Id = Guid.NewGuid(),
            WorkspaceId = Mine,
            ToolConnectionId = _connection.Id,
            ChannelConnectionId = Guid.NewGuid(),
            CustomerSender = "2348012345678",
            Title = "Appointment with Ada",
            StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),  // UTC
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0),   // UTC
            TimeZone = Lagos,
            Link = "https://www.google.com/calendar/event?eid=test",
            CreatedBy = "user-1",
        };
        _events.Events.Add(_event);
    }

    [Fact]
    public async Task CancelAsync_WhenConnected_DeletesItFromGoogleMarksItCancelledAndNotesTheConversation()
    {
        await Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default);

        (string accessToken, string eventId) = Assert.Single(_calendar.Deleted);
        Assert.Equal("access-refresh-1-1", accessToken);
        Assert.Equal(_event.Id.ToString("N"), eventId);
        Assert.NotNull(_events.Events.Single().CancelledAt);
        (string Owner, Guid Connection, string Sender, string Text, string AuthorName) note = Assert.Single(_notes.Added);
        Assert.Equal((Mine, _event.ChannelConnectionId, "2348012345678", "ada@business.test"), (note.Owner, note.Connection, note.Sender, note.AuthorName));
        Assert.StartsWith("Cancelled appointment: Appointment with Ada", note.Text);
    }

    [Fact]
    public async Task CancelAsync_CalledAgainOnAlreadyCancelledEvent_ReturnsWithoutTouchingGoogle()
    {
        _event.CancelledAt = Now.UtcDateTime.AddMinutes(-5);

        await Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default);

        Assert.Empty(_calendar.Deleted);
        Assert.Equal(0, _tokens.Asked);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task CancelAsync_ForAnotherWorkspacesEvent_ThrowsSameNotFoundAsARandomId()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CancelAsync(Theirs, "user-1", "ada@business.test", _event.Id, default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().CancelAsync(Mine, "user-1", "ada@business.test", Guid.NewGuid(), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(CalendarEventService.EventNotFound, foreign.Message);
        Assert.Empty(_calendar.Deleted);
    }

    [Fact]
    public async Task CancelAsync_WhenItNeedsReconnecting_SaysSoWithoutAskingGoogle()
    {
        _connection.Status = ToolConnectionStatus.NeedsAttention;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(0, _tokens.Asked);
    }

    [Fact]
    public async Task CancelAsync_WhenGoogleNoLongerAllowsIt_MarksItForReconnecting()
    {
        _calendar.Fails = GoogleCalendarFailure.AccessLost;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
        Assert.Null(_events.Events.Single().CancelledAt);
    }

    [Fact]
    public async Task CancelAsync_WhenGoogleRefusesAHeldToken_TriesOnceMoreWithAFreshOne()
    {
        _calendar.Fails = GoogleCalendarFailure.TokenRejected;
        _calendar.FailFirst = 1;

        await Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default);

        Assert.Equal(1, _tokens.Forgotten);
        Assert.Equal("access-refresh-1-2", Assert.Single(_calendar.Deleted).AccessToken);
    }

    [Fact]
    public async Task CancelAsync_WhenGoogleIsBusy_ThrowsServiceUnavailableAndLeavesEventActive()
    {
        _calendar.Fails = GoogleCalendarFailure.Busy;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Null(_events.Events.Single().CancelledAt);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task CancelAsync_WhenTheNoteFails_StillMarksItCancelled()
    {
        _notes.Fails = true;

        await Service().CancelAsync(Mine, "user-1", "ada@business.test", _event.Id, default);

        Assert.NotNull(_events.Events.Single().CancelledAt);
    }

    private CalendarEventService Service() => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

// Rescheduling an existing Google Calendar event to a new time.
public sealed class CalendarEventRescheduleTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private const string Lagos = "Africa/Lagos";

    // 1 December 2026, 09:00 UTC (10:00 in Lagos).
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeToolConnectionRepository _connections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeGoogleAccessTokens _tokens = new(new FakeToolCredentialProtector());
    private readonly FakeGoogleCalendarClient _calendar = new();
    private readonly ToolConnection _connection;
    private readonly CalendarEvent _event;

    public CalendarEventRescheduleTests()
    {
        _channels.Channels[Mine] = [Guid.NewGuid()];
        _connection = new ToolConnection
        {
            WorkspaceId = Mine,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "owner@business.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-1",
            Revision = 4,
        };
        _connections.Connections.Add(_connection);

        _event = new CalendarEvent
        {
            Id = Guid.NewGuid(),
            WorkspaceId = Mine,
            ToolConnectionId = _connection.Id,
            ChannelConnectionId = Guid.NewGuid(),
            CustomerSender = "2348012345678",
            Title = "Appointment with Ada",
            StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),  // UTC
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0),   // UTC
            TimeZone = Lagos,
            Link = "https://www.google.com/calendar/event?eid=test",
            CreatedBy = "user-1",
        };
        _events.Events.Add(_event);
    }

    [Fact]
    public async Task RescheduleAsync_WhenConnected_UpdatesGoogleAndDBAndNotesTheConversation()
    {
        // Move to 3 Dec 2026, 14:00 Lagos (13:00 UTC), 90 minutes.
        RescheduleCalendarEventRequest request = new(new DateTime(2026, 12, 3, 14, 0, 0), 90, Lagos);

        CalendarEventResponse result = await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, request, default);

        (string accessToken, string eventId, DateTime start, DateTime end, string zone) = Assert.Single(_calendar.Updated);
        Assert.Equal("access-refresh-1-1", accessToken);
        Assert.Equal(_event.Id.ToString("N"), eventId);
        Assert.Equal((new DateTime(2026, 12, 3, 14, 0, 0), new DateTime(2026, 12, 3, 15, 30, 0), Lagos), (start, end, zone));
        Assert.Equal((new DateTime(2026, 12, 3, 13, 0, 0), new DateTime(2026, 12, 3, 14, 30, 0)), (result.StartsAt, result.EndsAt));
        CalendarEvent saved = _events.Events.Single();
        Assert.Equal(new DateTime(2026, 12, 3, 13, 0, 0), saved.StartsAt);
        (string Owner, Guid Connection, string Sender, string Text, string AuthorName) note = Assert.Single(_notes.Added);
        Assert.Equal((Mine, _event.ChannelConnectionId, "2348012345678", "ada@business.test"), (note.Owner, note.Connection, note.Sender, note.AuthorName));
        Assert.StartsWith("Rescheduled: Appointment with Ada, moved to Thu 3 Dec 2026, 14:00–15:30", note.Text);
    }

    [Fact]
    public async Task Moving_and_cancelling_are_logged_with_the_old_and_new_time()
    {
        RecordingAuditTrail audit = new();

        await Service(audit).RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default);
        await Service(audit).CancelAsync(Mine, "user-2", "bisi@business.test", _event.Id, default);

        RecordingAuditTrail.Entry moved = audit.Single(AuditActions.BookingRescheduled);
        Assert.Equal(("user-1", "Appointment with Ada", "Thu 3 Dec 2026, 14:00–15:00 (Africa/Lagos)"), (moved.Actor, moved.Subject, moved.Detail));
        Assert.Equal(new AuditChange("Time", "Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)", "Thu 3 Dec 2026, 14:00–15:00 (Africa/Lagos)"), Assert.Single(moved.Changes!));
        RecordingAuditTrail.Entry cancelled = audit.Single(AuditActions.BookingCancelled);
        Assert.Equal(("user-2", "Thu 3 Dec 2026, 14:00–15:00 (Africa/Lagos)"), (cancelled.Actor, cancelled.Detail));
    }

    [Fact]
    public async Task RescheduleAsync_WhenAlreadyCancelled_SaysSoWithoutTouchingGoogle()
    {
        _event.CancelledAt = Now.UtcDateTime.AddMinutes(-5);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.AlreadyCancelled, error.Message);
        Assert.Empty(_calendar.Updated);
        Assert.Equal(0, _tokens.Asked);
    }

    [Fact]
    public async Task RescheduleAsync_ForAnotherWorkspacesEvent_ThrowsSameNotFoundAsARandomId()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().RescheduleAsync(Theirs, "user-1", "ada@business.test", _event.Id, NewTime(), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", Guid.NewGuid(), NewTime(), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(CalendarEventService.EventNotFound, foreign.Message);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task RescheduleAsync_WhenGoogleNoLongerAllowsIt_MarksItForReconnecting()
    {
        _calendar.Fails = GoogleCalendarFailure.AccessLost;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), _events.Events.Single().StartsAt); // unchanged
    }

    [Fact]
    public async Task RescheduleAsync_WhenGoogleRefusesAHeldToken_TriesOnceMoreWithAFreshOne()
    {
        _calendar.Fails = GoogleCalendarFailure.TokenRejected;
        _calendar.FailFirst = 1;

        await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default);

        Assert.Equal(1, _tokens.Forgotten);
        Assert.Equal("access-refresh-1-2", Assert.Single(_calendar.Updated).AccessToken);
    }

    [Fact]
    public async Task RescheduleAsync_WhenGoogleIsBusy_ThrowsServiceUnavailableAndLeavesTimesUnchanged()
    {
        _calendar.Fails = GoogleCalendarFailure.Busy;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), _events.Events.Single().StartsAt);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task RescheduleAsync_WhenGoogleRefusesTheUpdate_SaysCheckTheTime()
    {
        _calendar.Fails = GoogleCalendarFailure.Failed;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.UpdateRefused, error.Message);
    }

    [Theory]
    [InlineData("too-short", "Choose how long it lasts, from 5 minutes to 12 hours.")]
    [InlineData("too-long", "Choose how long it lasts, from 5 minutes to 12 hours.")]
    [InlineData("bad-zone", "Your time zone couldn't be read. Refresh the page and try again.")]
    [InlineData("past", "Choose a time from now on.")]
    [InlineData("far", "Choose a time within the next two years.")]
    public async Task RescheduleAsync_WithAnInvalidNewTime_SaysWhatAndSendsNothing(string what, string message)
    {
        RescheduleCalendarEventRequest request = what switch
        {
            "too-short" => NewTime() with { DurationMinutes = 4 },
            "too-long" => NewTime() with { DurationMinutes = 721 },
            "bad-zone" => NewTime() with { TimeZone = "Lagos/Nowhere" },
            "past" => NewTime() with { NewStartsAt = new DateTime(2026, 12, 1, 8, 0, 0) },
            _ => NewTime() with { NewStartsAt = new DateTime(2029, 1, 1, 10, 0, 0) },
        };

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, request, default));

        Assert.Equal(message, error.Message);
        Assert.Equal(0, _tokens.Asked);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task RescheduleAsync_WhenTheNoteFails_StillReturnsTheUpdatedEvent()
    {
        _notes.Fails = true;

        CalendarEventResponse result = await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", _event.Id, NewTime(), default);

        Assert.Equal(_event.Id, result.Id);
        Assert.Single(_calendar.Updated);
    }

    // 3 Dec 2026, 14:00 Lagos (13:00 UTC), 60 minutes — a valid future slot.
    private static RescheduleCalendarEventRequest NewTime() =>
        new(new DateTime(2026, 12, 3, 14, 0, 0), 60, Lagos);

    private CalendarEventService Service() => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private CalendarEventService Service(IAuditTrail audit) => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>(), audit), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

// Availability guard: CreateAsync and RescheduleAsync reject a slot that Google says is busy.
// CheckAvailabilityAsync: a standalone query that returns busy intervals.
public sealed class CalendarEventAvailabilityTests
{
    private const string Mine = "ws-mine";
    private const string Lagos = "Africa/Lagos";

    // 1 December 2026, 09:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeToolConnectionRepository _connections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeGoogleAccessTokens _tokens = new(new FakeToolCredentialProtector());
    private readonly FakeGoogleCalendarClient _calendar = new();
    private readonly Guid _whatsApp = Guid.NewGuid();
    private readonly ToolConnection _connection;

    public CalendarEventAvailabilityTests()
    {
        _channels.Channels[Mine] = [_whatsApp];
        _connection = new ToolConnection
        {
            WorkspaceId = Mine,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "owner@business.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-1",
            Revision = 4,
        };
        _connections.Connections.Add(_connection);
    }

    // --- CreateAsync guard ---

    [Fact]
    public async Task CreateAsync_WhenSlotIsAlreadyBooked_ThrowsValidationAndDoesNotCallGoogle()
    {
        // 2 Dec 10:00–11:00 Lagos = 09:00–10:00 UTC.
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0)));

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Empty(_calendar.Inserted);
        Assert.Empty(_events.Events);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task CreateAsync_WhenSlotIsPartiallyOverlapping_ThrowsValidation()
    {
        // A meeting that starts 30 min into the requested slot.
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 2, 9, 30, 0), new DateTime(2026, 12, 2, 10, 30, 0)));

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Empty(_calendar.Inserted);
    }

    [Fact]
    public async Task CreateAsync_WhenBusyCheckFailsWithGoogleBusy_ThrowsServiceUnavailable()
    {
        _calendar.BusyFails = GoogleCalendarFailure.Busy;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Empty(_calendar.Inserted);
    }

    [Fact]
    public async Task CreateAsync_WhenBusyCheckReturnsAccessLost_SkipsCheckAndProceedsWithInsert()
    {
        // Protects against calendar.events.owned not covering FreeBusy in production:
        // the check should degrade gracefully so the booking still goes through.
        _calendar.BusyFails = GoogleCalendarFailure.AccessLost;

        CalendarEventResponse result = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        Assert.Single(_calendar.Inserted);
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status); // must NOT be marked NeedsAttention
    }

    // --- RescheduleAsync guard ---

    [Fact]
    public async Task RescheduleAsync_WhenNewSlotIsAlreadyBooked_ThrowsValidationAndDoesNotUpdateGoogle()
    {
        CalendarEvent ev = AddEvent();
        // 3 Dec 14:00–15:00 Lagos = 13:00–14:00 UTC — same as NewTime().
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 3, 13, 0, 0), new DateTime(2026, 12, 3, 14, 0, 0)));

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Empty(_calendar.Updated);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), _events.Events.Single().StartsAt);  // unchanged
    }

    [Fact]
    public async Task RescheduleAsync_WhenBusyCheckFailsWithGoogleBusy_ThrowsServiceUnavailable()
    {
        CalendarEvent ev = AddEvent();
        _calendar.BusyFails = GoogleCalendarFailure.Busy;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task RescheduleAsync_WhenBusyCheckReturnsAccessLost_SkipsCheckAndProceedsWithUpdate()
    {
        CalendarEvent ev = AddEvent();
        _calendar.BusyFails = GoogleCalendarFailure.AccessLost;

        CalendarEventResponse result = await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, NewTime(), default);

        Assert.Single(_calendar.Updated);
        Assert.Equal(ev.Id, result.Id);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status); // must NOT be marked NeedsAttention
    }

    // --- CheckAvailabilityAsync ---

    [Fact]
    public async Task CheckAvailabilityAsync_WhenFree_ReturnsEmpty()
    {
        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> result = await Service().CheckAvailabilityAsync(
            Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default);

        Assert.Empty(result);
        Assert.Equal(1, _calendar.BusyCalls);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenBusy_ReturnsBusyPeriods()
    {
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0)));

        IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)> result = await Service().CheckAvailabilityAsync(
            Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default);

        (DateTime StartsAt, DateTime EndsAt) period = Assert.Single(result);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 0, 0), period.StartsAt);
        Assert.Equal(new DateTime(2026, 12, 2, 10, 0, 0), period.EndsAt);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenNotConnected_ThrowsValidation()
    {
        _connections.Connections.Clear();

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CheckAvailabilityAsync(Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default));

        Assert.Equal(CalendarEventService.NotConnected, error.Message);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenNeedsReconnecting_ThrowsValidation()
    {
        _connection.Status = ToolConnectionStatus.NeedsAttention;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CheckAvailabilityAsync(Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenGoogleIsBusy_ThrowsServiceUnavailable()
    {
        _calendar.BusyFails = GoogleCalendarFailure.Busy;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().CheckAvailabilityAsync(Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default));

        Assert.Equal(CalendarEventService.Busy, error.Message);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenFreeBusyReturnsAccessLost_ThrowsServiceUnavailableWithoutMarkingNeedsAttention()
    {
        // AccessLost on FreeBusy likely means insufficient scope (calendar.events.owned doesn't cover /freeBusy),
        // not genuine revocation — so the connection must NOT be marked NeedsAttention.
        _calendar.BusyFails = GoogleCalendarFailure.AccessLost;

        ServiceUnavailableException error = await Assert.ThrowsAsync<ServiceUnavailableException>(() =>
            Service().CheckAvailabilityAsync(Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default));

        Assert.Contains("create_appointment", error.Message);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_WhenTokenRejected_MarksNeedsAttentionAndThrowsValidation()
    {
        _calendar.BusyFails = GoogleCalendarFailure.TokenRejected;

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CheckAvailabilityAsync(Mine, new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), default));

        Assert.Equal(CalendarEventService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
    }

    // --- Local-record overlap guard (runs before Google) ---

    [Fact]
    public async Task CreateAsync_WhenLocalRecordAlreadyCoversTheSlot_RejectsWithoutCallingGoogle()
    {
        // A previously booked event at exactly the same time (09:00–10:00 UTC).
        _events.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Mine, ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp, CustomerSender = "2348000000000",
            Title = "Earlier appointment", StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0), TimeZone = Lagos,
        });

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Equal(0, _calendar.BusyCalls); // Google was not asked
        Assert.Equal(0, _calendar.Calls);     // Google insert was not attempted
    }

    [Fact]
    public async Task CreateAsync_WhenLocalRecordIsPartiallyOverlapping_RejectsWithoutCallingGoogle()
    {
        // A meeting that overlaps by 30 minutes (09:30–10:30 UTC, overlaps our 09:00–10:00 slot).
        _events.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Mine, ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp, CustomerSender = "2348000000000",
            Title = "Overlapping appointment", StartsAt = new DateTime(2026, 12, 2, 9, 30, 0),
            EndsAt = new DateTime(2026, 12, 2, 10, 30, 0), TimeZone = Lagos,
        });

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    [Fact]
    public async Task CreateAsync_WhenLocalRecordWasCancelled_DoesNotCountItAsOverlap()
    {
        _events.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Mine, ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp, CustomerSender = "2348000000000",
            Title = "Cancelled appointment", StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0), TimeZone = Lagos,
            CancelledAt = new DateTime(2026, 12, 1, 8, 0, 0),
        });

        CalendarEventResponse result = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Single(_calendar.Inserted);
    }

    [Fact]
    public async Task RescheduleAsync_WhenLocalRecordAlreadyCoversTheNewSlot_RejectsWithoutCallingGoogle()
    {
        CalendarEvent ev = AddEvent();
        // Another event that occupies the new slot (3 Dec 13:00–14:00 UTC = same as NewTime()).
        _events.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Mine, ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp, CustomerSender = "2348000000000",
            Title = "Another appointment", StartsAt = new DateTime(2026, 12, 3, 13, 0, 0),
            EndsAt = new DateTime(2026, 12, 3, 14, 0, 0), TimeZone = Lagos,
        });

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, NewTime(), default));

        Assert.Equal(CalendarEventService.SlotTaken, error.Message);
        Assert.Equal(0, _calendar.BusyCalls);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task RescheduleAsync_WhenReschedulingToTheSameSlotAsItself_DoesNotCountItselfAsAnOverlap()
    {
        // The event lives at 09:00–10:00 UTC (2 Dec). NewTime() is a different slot, so this test uses the
        // event's own current slot as the target to prove the self-exclusion is wired up.
        CalendarEvent ev = AddEvent();
        RescheduleCalendarEventRequest sameTime = new(new DateTime(2026, 12, 2, 10, 0, 0), 60, Lagos); // 09:00 UTC

        CalendarEventResponse result = await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, sameTime, default);

        Assert.Single(_calendar.Updated);
        Assert.Equal(ev.Id, result.Id);
    }

    // --- AllowDoubleBooking bypass ---

    [Fact]
    public async Task CreateAsync_WhenAllowDoubleBookingIsOn_SkipsCheckAndProceedsWithInsert()
    {
        _connection.SettingsJson = new GoogleCalendarConnectionSettings { AllowDoubleBooking = true }.ToJson();
        // Both a local record and a Google busy period overlap the requested slot.
        _events.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Mine, ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp, CustomerSender = "2348000000000",
            Title = "Earlier appointment", StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0), TimeZone = Lagos,
        });
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0)));

        CalendarEventResponse result = await Service().CreateAsync(Mine, "user-1", "ada@business.test", _whatsApp, "2348012345678", Request(), default);

        Assert.Single(_calendar.Inserted);
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(0, _calendar.BusyCalls); // neither local nor Google guard was called
    }

    [Fact]
    public async Task RescheduleAsync_WhenAllowDoubleBookingIsOn_SkipsCheckAndProceedsWithUpdate()
    {
        _connection.SettingsJson = new GoogleCalendarConnectionSettings { AllowDoubleBooking = true }.ToJson();
        CalendarEvent ev = AddEvent();
        _calendar.BusyPeriods.Add((new DateTime(2026, 12, 3, 13, 0, 0), new DateTime(2026, 12, 3, 14, 0, 0)));

        CalendarEventResponse result = await Service().RescheduleAsync(Mine, "user-1", "ada@business.test", ev.Id, NewTime(), default);

        Assert.Single(_calendar.Updated);
        Assert.Equal(ev.Id, result.Id);
        Assert.Equal(0, _calendar.BusyCalls); // guard was not called
    }

    // 2 Dec 2026, 10:00 Lagos = 09:00 UTC, 60 minutes.
    private static CreateCalendarEventRequest Request() =>
        new(Guid.NewGuid(), "Appointment with Ada", new DateTime(2026, 12, 2, 10, 0, 0), 60, Lagos, null);

    // 3 Dec 2026, 14:00 Lagos = 13:00 UTC, 60 minutes.
    private static RescheduleCalendarEventRequest NewTime() =>
        new(new DateTime(2026, 12, 3, 14, 0, 0), 60, Lagos);

    private CalendarEvent AddEvent()
    {
        CalendarEvent ev = new()
        {
            Id = Guid.NewGuid(),
            WorkspaceId = Mine,
            ToolConnectionId = _connection.Id,
            ChannelConnectionId = _whatsApp,
            CustomerSender = "2348012345678",
            Title = "Appointment with Ada",
            StartsAt = new DateTime(2026, 12, 2, 9, 0, 0),
            EndsAt = new DateTime(2026, 12, 2, 10, 0, 0),
            TimeZone = Lagos,
        };
        _events.Events.Add(ev);
        return ev;
    }

    private CalendarEventService Service() => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
