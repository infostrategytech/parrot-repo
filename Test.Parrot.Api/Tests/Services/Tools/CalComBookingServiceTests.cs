using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// What an agent can offer from a workspace's Cal.com: only the services the owner chose and didn't hide, only once
// connecting is finished, and never another workspace's.
public sealed class CalComBookingServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();

    [Fact]
    public async Task GetStatusAsync_WhenConnected_ListsTheVisibleServices()
    {
        Add(Mine);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal(CalendarStatus.Connected, status.Status);
        CalComServiceItem service = Assert.Single(status.Services);
        Assert.Equal(("101", "Consultation", 30, "https://cal.com/ada-shop/consultation"), (service.Id, service.Name, service.DurationMinutes, service.BookingUrl));
    }

    [Fact]
    public async Task GetStatusAsync_WhileStillChoosingServices_IsNotConnected()
    {
        Add(Mine, pending: true);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal((CalendarStatus.NotConnected, 0), (status.Status, status.Services.Count));
    }

    [Fact]
    public async Task GetStatusAsync_WhenCalComStoppedAcceptingIt_NeedsAttentionAndOffersNothing()
    {
        Add(Mine, ToolConnectionStatus.NeedsAttention);

        CalComStatusResponse status = await Service().GetStatusAsync(Mine, default);

        Assert.Equal((CalendarStatus.NeedsAttention, 0), (status.Status, status.Services.Count));
    }

    [Fact]
    public async Task GetStatusAsync_ForAnotherWorkspacesCalCom_IsNotConnected()
    {
        Add(Theirs);

        Assert.Equal(CalendarStatus.NotConnected, (await Service().GetStatusAsync(Mine, default)).Status);
    }

    [Theory]
    [InlineData(ToolConnectionStatus.NeedsAttention, CalComBookingService.Reconnect)]
    [InlineData(ToolConnectionStatus.SetupIncomplete, CalComBookingService.NotConnected)]
    public async Task GetOptionsAsync_WhenCalComCantBeUsed_SaysWhatTheOwnerShouldDo(ToolConnectionStatus status, string message)
    {
        Add(Mine, status);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => ((IBookingLinks)Service()).GetOptionsAsync(Mine, default));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public async Task CreateLinkAsync_ReturnsTheServicesPublicBookingPage()
    {
        Add(Mine);

        BookingLinkResponse link = await Service().CreateLinkAsync(Mine, "101", default);

        Assert.Equal(new BookingLinkResponse("https://cal.com/ada-shop/consultation", "Consultation", false), link);
    }

    [Theory]
    [InlineData("999")] // not chosen by the owner
    [InlineData("102")] // hidden on Cal.com
    public async Task CreateLinkAsync_ForAServiceNotOffered_ThrowsNotFound(string optionId)
    {
        Add(Mine);

        NotFoundException error = await Assert.ThrowsAsync<NotFoundException>(() => Service().CreateLinkAsync(Mine, optionId, default));

        Assert.Equal(CalComBookingService.OptionNotFound, error.Message);
    }

    [Fact]
    public async Task CreateLinkAsync_WithAnotherWorkspacesService_ReadsAsNothingConnected()
    {
        Add(Theirs);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().CreateLinkAsync(Mine, "101", default));

        Assert.Equal(CalComBookingService.NotConnected, error.Message);
    }

    internal static ToolConnection Connection(string workspace, ToolConnectionStatus status = ToolConnectionStatus.Connected, bool pending = false) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.CalCom,
        Status = status,
        AccountName = "owner@business.test",
        GrantedActions = ["check-availability", "create-bookings"],
        RefreshTokenEncrypted = "enc:refresh-1",
        SettingsJson = new CalComConnectionSettings
        {
            Username = "ada-shop",
            TimeZone = "Africa/Lagos",
            Pending = pending,
            EventTypes =
            [
                new() { Id = "101", Slug = "consultation", Name = "Consultation", BookingUrl = "https://cal.com/ada-shop/consultation", DurationMinutes = 30 },
                new() { Id = "102", Slug = "fitting", Name = "Fitting", BookingUrl = "https://cal.com/ada-shop/fitting", DurationMinutes = 60, Hidden = true },
            ],
        }.ToJson(),
    };

    private void Add(string workspace, ToolConnectionStatus status = ToolConnectionStatus.Connected, bool pending = false) =>
        _repository.Connections.Add(Connection(workspace, status, pending));

    private CalComBookingService Service()
    {
        FakeCalendarEventRepository events = new();
        return new(_repository, events, new BookingJournal(events, new FakeConnectionDirectory(), new FakeNoteStore(), new NullAppLogger<BookingJournal>()),
            new FakeCalComAccessTokens(), new FakeCalComClient(), TimeProvider.System, new NullAppLogger<CalComBookingService>());
    }
}

// Booking, cancelling and moving a Cal.com booking from a conversation. Cal.com has no idempotency key, so a retry
// must find the booking a lost answer made rather than book twice; and another workspace's bookings read as none.
public sealed class CalComDirectBookingTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Ten = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Chat = Guid.NewGuid();
    private static readonly Guid TheirChat = Guid.NewGuid();

    private readonly FakeToolConnectionRepository _connections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeCalComAccessTokens _tokens = new();
    private readonly FakeCalComClient _calCom = new();
    private readonly ToolConnection _connection;

    public CalComDirectBookingTests()
    {
        _connection = CalComBookingServiceTests.Connection(Mine);
        _connections.Connections.Add(_connection);
        _connections.Connections.Add(CalComBookingServiceTests.Connection(Theirs));
        _channels.Channels[Mine] = [Chat];
        _channels.Channels[Theirs] = [TheirChat];
    }

    [Fact]
    public async Task BookAsync_BooksTheServiceForTheCustomerAndTellsTheTeam()
    {
        BookAppointmentRequest request = Request();

        CalendarEventResponse booked = await Service().BookAsync(Mine, "Ada's helper", Chat, "2348000000001", request, default);

        CalComNewBooking sent = Assert.Single(_calCom.Created);
        Assert.Equal((101L, Ten, "Amaka Obi", "amaka@example.test", "Africa/Lagos", request.RequestId),
            (sent.EventTypeId, sent.StartUtc, sent.AttendeeName, sent.AttendeeEmail, sent.AttendeeTimeZone, sent.RequestId));
        Assert.Equal((request.RequestId, Ten, Ten.AddMinutes(30), "https://app.cal.com/booking/uid-1"), (booked.Id, booked.StartsAt, booked.EndsAt, booked.Link));
        CalendarEvent row = Assert.Single(_events.Events);
        Assert.Equal((ToolCatalog.CalCom, "uid-1", Chat, "2348000000001"), (row.ToolId, row.ExternalId, row.ChannelConnectionId, row.CustomerSender));
        Assert.StartsWith("Booked on Cal.com: Consultation with Amaka, Wed 2 Dec 2026, 10:00–10:30 (Africa/Lagos)", Assert.Single(_notes.Added).Text);
    }

    [Fact]
    public async Task BookAsync_SentAgain_ReturnsTheSameBookingWithoutBookingTwice()
    {
        BookAppointmentRequest request = Request();
        CalendarEventResponse first = await Service().BookAsync(Mine, "Agent", Chat, "s", request, default);

        CalendarEventResponse second = await Service().BookAsync(Mine, "Agent", Chat, "s", request, default);

        Assert.Equal(first, second);
        Assert.Single(_calCom.Created);
    }

    [Fact]
    public async Task BookAsync_WhenCalComsAnswerWasLost_TheRetryFindsTheBookingInsteadOfBookingTwice()
    {
        BookAppointmentRequest request = Request();
        _calCom.LosesAnswer = CalComFailure.Busy;

        await Assert.ThrowsAsync<ServiceUnavailableException>(() => Service().BookAsync(Mine, "Agent", Chat, "s", request, default));
        Assert.Null(Assert.Single(_events.Events).ExternalId);

        CalendarEventResponse booked = await Service().BookAsync(Mine, "Agent", Chat, "s", request, default);

        Assert.Single(_calCom.Created);
        Assert.Contains("find", _calCom.Calls);
        Assert.Equal("https://app.cal.com/booking/uid-1", booked.Link);
        Assert.Equal("uid-1", Assert.Single(_events.Events).ExternalId);
    }

    [Fact]
    public async Task BookAsync_WhenRetriedAndNothingWasBooked_BooksOnce()
    {
        BookAppointmentRequest request = Request();
        _calCom.BookingFails.Enqueue(CalComFailure.Busy);
        await Assert.ThrowsAsync<ServiceUnavailableException>(() => Service().BookAsync(Mine, "Agent", Chat, "s", request, default));

        await Service().BookAsync(Mine, "Agent", Chat, "s", request, default);

        Assert.Single(_calCom.Created);
        Assert.Equal(["create", "find", "create"], _calCom.Calls);
    }

    [Theory]
    [InlineData(CalComFailure.SlotTaken, CalComBookingService.SlotTaken)]
    [InlineData(CalComFailure.Failed, CalComBookingService.Refused)]
    public async Task BookAsync_WhenCalComRefusesTheBooking_SaysWhyAndLeavesNothingBehind(CalComFailure failure, string message)
    {
        _calCom.BookingFails.Enqueue(failure);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default));

        Assert.Equal(message, error.Message);
        Assert.Empty(_events.Events);
        Assert.Empty(_notes.Added);
    }

    [Fact]
    public async Task BookAsync_WhenTheHeldTokenIsRefused_TriesOnceMoreWithAFreshOne()
    {
        _calCom.BookingFails.Enqueue(CalComFailure.TokenRejected);

        await Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default);

        Assert.Equal(1, _tokens.Forgotten);
        Assert.Equal(["calcom-access-1", "calcom-access-2"], _calCom.TokensUsed);
        Assert.Equal(ToolConnectionStatus.Connected, _connection.Status);
    }

    [Fact]
    public async Task BookAsync_WhenCalComNoLongerAllowsIt_AsksTheOwnerToReconnect()
    {
        _calCom.BookingFails.Enqueue(CalComFailure.AccessLost);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default));

        Assert.Equal(CalComBookingService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task BookAsync_WhenTheRefreshTokenWasRevoked_AsksTheOwnerToReconnect()
    {
        _tokens.Fails = new CalComAccessRevokedException("invalid_grant");

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default));

        Assert.Equal(CalComBookingService.Reconnect, error.Message);
        Assert.Equal(ToolConnectionStatus.NeedsAttention, _connection.Status);
    }

    [Fact]
    public async Task BookAsync_WithoutAnOption_AsksForOneBeforeCallingCalCom()
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(
            () => Service().BookAsync(Mine, "Agent", Chat, "s", Request() with { OptionId = null }, default));

        Assert.Equal(CalComBookingService.ChooseOption, error.Message);
        Assert.Empty(_calCom.Calls);
    }

    [Theory]
    [InlineData(null, null, "Give the customer's email or phone number.")]
    [InlineData("not-an-email", null, "The customer's email doesn't look right. Check it and try again.")]
    [InlineData(null, "08012345678", "Give the customer's phone number in international format, such as +2348012345678.")]
    public async Task BookAsync_WithoutAWayToReachTheCustomer_SaysWhatsMissing(string? email, string? phone, string message)
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(
            () => Service().BookAsync(Mine, "Agent", Chat, "s", Request() with { CustomerEmail = email, CustomerPhone = phone }, default));

        Assert.Equal(message, error.Message);
        Assert.Empty(_calCom.Calls);
    }

    [Fact]
    public async Task BookAsync_WithAPhoneOnly_SendsIt()
    {
        await Service().BookAsync(Mine, "Agent", Chat, "s", Request() with { CustomerEmail = null, CustomerPhone = "+234 801 234 5678" }, default);

        Assert.Equal(("+2348012345678", (string?)null), (_calCom.Created[0].AttendeePhone, _calCom.Created[0].AttendeeEmail));
    }

    [Fact]
    public async Task BookAsync_InAnotherWorkspacesConversation_ReadsLikeAConversationThatDoesntExist()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Service().BookAsync(Mine, "Agent", TheirChat, "s", Request(), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() => Service().BookAsync(Mine, "Agent", Guid.NewGuid(), "s", Request(), default));

        Assert.Equal((CalComBookingService.ConversationNotFound, random.Message), (foreign.Message, CalComBookingService.ConversationNotFound));
        Assert.Empty(_calCom.Calls);
    }

    [Fact]
    public async Task CheckAvailabilityAsync_SaysWhetherTheTimeIsFreeAndOffersOthers()
    {
        _calCom.FreeStarts.AddRange([Ten.AddHours(1), Ten.AddHours(2)]);

        SchedulingAvailability taken = await Service().CheckAvailabilityAsync(Mine, new AvailabilityRequest(Ten, 60, "101"), default);
        SchedulingAvailability free = await Service().CheckAvailabilityAsync(Mine, new AvailabilityRequest(Ten.AddHours(1), 60, "101"), default);

        Assert.Equal((false, 2), (taken.Available, taken.OtherStarts!.Count));
        Assert.True(free.Available);
        Assert.Equal([Ten.AddHours(2)], free.OtherStarts);
    }

    [Fact]
    public async Task CancelAsync_CancelsAtCalComAndHereOnce()
    {
        CalendarEventResponse booked = await Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default);

        await Service().CancelAsync(Mine, "Agent", booked.Id, default);
        await Service().CancelAsync(Mine, "Agent", booked.Id, default);

        Assert.Equal("cancelled", _calCom.Bookings["uid-1"].Booking.Status);
        Assert.Single(_calCom.Calls, call => call == "cancel");
        Assert.NotNull(_events.Events[0].CancelledAt);
        Assert.StartsWith("Cancelled appointment: Consultation with Amaka", _notes.Added[^1].Text);
    }

    [Fact]
    public async Task CancelAsync_WhenTheCustomerAlreadyCancelledOnCalCom_RecordsItCancelled()
    {
        CalendarEventResponse booked = await Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default);
        _calCom.Bookings["uid-1"] = _calCom.Bookings["uid-1"] with { Booking = _calCom.Bookings["uid-1"].Booking with { Status = "cancelled" } };

        await Service().CancelAsync(Mine, "Agent", booked.Id, default);

        Assert.NotNull(_events.Events[0].CancelledAt);
    }

    [Fact]
    public async Task RescheduleAsync_MovesTheBookingAsTheOwnerAndKeepsItsNewUid()
    {
        CalendarEventResponse booked = await Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default);

        CalendarEventResponse moved = await Service().RescheduleAsync(Mine, "Agent", booked.Id, Ten.AddDays(1), default);

        Assert.Equal(("uid-1", "owner@business.test"), _calCom.Rescheduled.Single());
        Assert.Equal((booked.Id, Ten.AddDays(1), Ten.AddDays(1).AddMinutes(30), "https://app.cal.com/booking/uid-2"), (moved.Id, moved.StartsAt, moved.EndsAt, moved.Link));
        Assert.Equal("uid-2", _events.Events[0].ExternalId);
    }

    [Fact]
    public async Task RescheduleAsync_WhenCancelled_SaysSo()
    {
        CalendarEventResponse booked = await Service().BookAsync(Mine, "Agent", Chat, "s", Request(), default);
        await Service().CancelAsync(Mine, "Agent", booked.Id, default);

        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() => Service().RescheduleAsync(Mine, "Agent", booked.Id, Ten.AddDays(1), default));

        Assert.Equal(CalComBookingService.AlreadyCancelled, error.Message);
    }

    [Fact]
    public async Task CancelAndReschedule_ForAnotherWorkspacesBooking_ReadLikeARandomId()
    {
        CalendarEventResponse theirs = await Service().BookAsync(Theirs, "Agent", TheirChat, "s", Request(), default);
        int calls = _calCom.Calls.Count;

        foreach (Guid id in new[] { theirs.Id, Guid.NewGuid() })
        {
            NotFoundException cancel = await Assert.ThrowsAsync<NotFoundException>(() => Service().CancelAsync(Mine, "Agent", id, default));
            NotFoundException move = await Assert.ThrowsAsync<NotFoundException>(() => Service().RescheduleAsync(Mine, "Agent", id, Ten.AddDays(1), default));
            Assert.Equal((CalComBookingService.EventNotFound, CalComBookingService.EventNotFound), (cancel.Message, move.Message));
        }

        Assert.Equal(calls, _calCom.Calls.Count);
        Assert.Null(_events.Events[0].CancelledAt);
    }

    [Fact]
    public async Task CancelAsync_ForAGoogleCalendarEvent_ReadsAsNotFound()
    {
        Guid google = Guid.NewGuid();
        _events.Events.Add(new CalendarEvent
        {
            Id = google, WorkspaceId = Mine, ToolId = ToolCatalog.GoogleCalendar, CustomerSender = "s", Title = "Visit", TimeZone = "UTC",
        });

        await Assert.ThrowsAsync<NotFoundException>(() => Service().CancelAsync(Mine, "Agent", google, default));
    }

    private static BookAppointmentRequest Request() =>
        new(Guid.NewGuid(), "Consultation with Amaka", Ten, Notes: "First visit", OptionId: "101", CustomerName: "Amaka Obi", CustomerEmail: "amaka@example.test");

    private CalComBookingService Service() => new(_connections, _events, new BookingJournal(_events, _channels, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calCom,
        new FixedClock(Now), new NullAppLogger<CalComBookingService>());

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
