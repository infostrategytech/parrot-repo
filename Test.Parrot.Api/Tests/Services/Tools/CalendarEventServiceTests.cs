using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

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

    private CalendarEventService Service() => new(_connections, _events, _channels, _notes, _tokens, _calendar,
        new FixedClock(Now), new NullAppLogger<CalendarEventService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
