using Parrot.Application.Contracts.CalendarEvents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// New bookings go to the agent's own booking tool; a booking already made is changed by the tool that made it; a tool
// that can't do what's asked says which way to book instead; another workspace's booking reads like a random id.
public sealed class SchedulingServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeDirect _google = new(ToolCatalog.GoogleCalendar, requiresOption: false);
    private readonly FakeDirect _calCom = new(ToolCatalog.CalCom, requiresOption: true);
    private readonly FakeLinks _calendly = new();
    private string? _agentTool;

    [Theory]
    [InlineData(ToolCatalog.GoogleCalendar, "direct", false)]
    [InlineData(ToolCatalog.CalCom, "direct", true)]
    [InlineData(ToolCatalog.Calendly, "link", false)]
    public async Task GetStatusAsync_WhenConnected_SaysHowTheAgentBooks(string toolId, string bookingType, bool optionsRequired)
    {
        _agentTool = toolId;

        AgentSchedulingStatus status = await Service().GetStatusAsync(Mine, "agent", default);

        Assert.Equal((CalendarStatus.Connected, bookingType, optionsRequired), (status.Status.Status, status.BookingType, status.OptionsRequired));
    }

    [Fact]
    public async Task GetStatusAsync_WhenTheToolNeedsReconnecting_GivesNoWayToBook()
    {
        _agentTool = ToolCatalog.Calendly;
        _calendly.Status = CalendarStatus.NeedsAttention;

        AgentSchedulingStatus status = await Service().GetStatusAsync(Mine, "agent", default);

        Assert.Equal((CalendarStatus.NeedsAttention, (string?)null), (status.Status.Status, status.BookingType));
    }

    [Fact]
    public async Task GetStatusAsync_WithNoToolForTheAgent_IsNotConnected()
    {
        AgentSchedulingStatus status = await Service().GetStatusAsync(Mine, "agent", default);

        Assert.Equal((CalendarStatus.NotConnected, (string?)null), (status.Status.Status, status.BookingType));
    }

    [Fact]
    public async Task BookAsync_GoesToTheAgentsOwnTool()
    {
        _agentTool = ToolCatalog.CalCom;

        await Service().BookAsync(Mine, "agent", "Agent", Guid.NewGuid(), "s", Request(), default);

        Assert.Equal((0, 1), (_google.Booked, _calCom.Booked));
    }

    [Fact]
    public async Task BookAndCheck_ForALinkOnlyTool_SayToUseALinkAndBookNothing()
    {
        _agentTool = ToolCatalog.Calendly;

        ValidationException book = await Assert.ThrowsAsync<ValidationException>(() => Service().BookAsync(Mine, "agent", "Agent", Guid.NewGuid(), "s", Request(), default));
        ValidationException check = await Assert.ThrowsAsync<ValidationException>(() => Service().CheckAvailabilityAsync(Mine, "agent", new AvailabilityRequest(DateTime.UtcNow, 60, null), default));

        Assert.Equal((SchedulingService.BookNotDirect, SchedulingService.CheckNotDirect), (book.Message, check.Message));
        Assert.Equal((0, 0), (_google.Booked, _calCom.Booked));
    }

    [Fact]
    public async Task OptionsAndLinks_ForADirectOnlyTool_SayToBookDirectly()
    {
        _agentTool = ToolCatalog.GoogleCalendar;

        ValidationException options = await Assert.ThrowsAsync<ValidationException>(() => Service().GetOptionsAsync(Mine, "agent", default));
        ValidationException link = await Assert.ThrowsAsync<ValidationException>(() => Service().CreateLinkAsync(Mine, "agent", "x", default));

        Assert.Equal((SchedulingService.NotLinkBased, SchedulingService.NotLinkBased), (options.Message, link.Message));
    }

    [Fact]
    public async Task EveryCall_WithNoToolForTheAgent_SaysNoneIsConnected()
    {
        SchedulingService service = Service();

        foreach (Func<Task> call in new Func<Task>[]
        {
            () => service.GetOptionsAsync(Mine, "agent", default),
            () => service.CreateLinkAsync(Mine, "agent", "x", default),
            () => service.CheckAvailabilityAsync(Mine, "agent", new AvailabilityRequest(DateTime.UtcNow, 60, null), default),
            () => service.BookAsync(Mine, "agent", "Agent", Guid.NewGuid(), "s", Request(), default),
        })
        {
            Assert.Equal(SchedulingService.NoSchedulingTool, (await Assert.ThrowsAsync<ValidationException>(call)).Message);
        }
    }

    [Theory]
    [InlineData(ToolCatalog.CalCom)]
    [InlineData(ToolCatalog.GoogleCalendar)]
    [InlineData(null)] // booked before tools were recorded on bookings: Google Calendar's
    public async Task CancelAndReschedule_GoToTheToolThatMadeTheBooking_WhateverTheAgentUsesNow(string? bookedWith)
    {
        _agentTool = ToolCatalog.Calendly;
        Guid id = Add(Mine, bookedWith);

        await Service().CancelAsync(Mine, "Agent", id, default);
        await Service().RescheduleAsync(Mine, "Agent", id, DateTime.UtcNow.AddDays(1), 60, default);

        FakeDirect expected = bookedWith == ToolCatalog.CalCom ? _calCom : _google;
        FakeDirect other = expected == _calCom ? _google : _calCom;
        Assert.Equal((1, 1), (expected.Cancelled, expected.Moved));
        Assert.Equal((0, 0), (other.Cancelled, other.Moved));
    }

    [Fact]
    public async Task CancelAndReschedule_ForAnotherWorkspacesBooking_ReadLikeARandomId()
    {
        Guid theirs = Add(Theirs, ToolCatalog.CalCom);

        foreach (Guid id in new[] { theirs, Guid.NewGuid() })
        {
            NotFoundException cancel = await Assert.ThrowsAsync<NotFoundException>(() => Service().CancelAsync(Mine, "Agent", id, default));
            NotFoundException move = await Assert.ThrowsAsync<NotFoundException>(() => Service().RescheduleAsync(Mine, "Agent", id, DateTime.UtcNow.AddDays(1), 60, default));
            Assert.Equal((CalendarEventService.EventNotFound, CalendarEventService.EventNotFound), (cancel.Message, move.Message));
        }

        Assert.Equal((0, 0, 0, 0), (_google.Cancelled, _google.Moved, _calCom.Cancelled, _calCom.Moved));
    }

    private Guid Add(string workspaceId, string? toolId)
    {
        Guid id = Guid.NewGuid();
        _events.Events.Add(new CalendarEvent { Id = id, WorkspaceId = workspaceId, ToolId = toolId, CustomerSender = "s", Title = "Visit", TimeZone = "UTC" });
        return id;
    }

    private static BookAppointmentRequest Request() => new(Guid.NewGuid(), "Visit", DateTime.UtcNow.AddDays(1));

    private SchedulingService Service() => new([_google, _calCom, _calendly], new AgentTool(this), _events);

    private sealed class AgentTool(SchedulingServiceTests test) : IAgentSchedulingProvider
    {
        public Task<string?> GetAsync(string workspaceId, string? agentId, CancellationToken ct) => Task.FromResult(test._agentTool);
    }

    private sealed class FakeDirect(string toolId, bool requiresOption) : IDirectBooking
    {
        public int Booked { get; private set; }
        public int Cancelled { get; private set; }
        public int Moved { get; private set; }

        public string ToolId => toolId;
        public bool RequiresOption => requiresOption;

        public Task<SchedulingStatus> GetStatusAsync(string workspaceId, CancellationToken ct) => Task.FromResult(new SchedulingStatus(CalendarStatus.Connected));

        public Task<SchedulingAvailability> CheckAvailabilityAsync(string workspaceId, AvailabilityRequest request, CancellationToken ct) =>
            Task.FromResult(new SchedulingAvailability(true, []));

        public Task<CalendarEventResponse> BookAsync(
            string workspaceId, string authorName, Guid channelConnectionId, string? sender, BookAppointmentRequest request, CancellationToken ct)
        {
            Booked++;
            return Task.FromResult(Response(request.RequestId));
        }

        public Task CancelAsync(string workspaceId, string authorName, Guid eventId, CancellationToken ct)
        {
            Cancelled++;
            return Task.CompletedTask;
        }

        public Task<CalendarEventResponse> RescheduleAsync(
            string workspaceId, string authorName, Guid eventId, DateTime newStartUtc, int durationMinutes, CancellationToken ct)
        {
            Moved++;
            return Task.FromResult(Response(eventId));
        }

        private static CalendarEventResponse Response(Guid id) => new(id, "Visit", DateTime.UtcNow, DateTime.UtcNow.AddHours(1), "UTC", null);
    }

    private sealed class FakeLinks : IBookingLinks
    {
        public CalendarStatus Status { get; set; } = CalendarStatus.Connected;

        public string ToolId => ToolCatalog.Calendly;

        public Task<SchedulingStatus> GetStatusAsync(string workspaceId, CancellationToken ct) => Task.FromResult(new SchedulingStatus(Status));

        public Task<IReadOnlyList<BookingOption>> GetOptionsAsync(string workspaceId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<BookingOption>>([new BookingOption("et1", "Consultation", 30)]);

        public Task<BookingLinkResponse> CreateLinkAsync(string workspaceId, string optionId, CancellationToken ct) =>
            Task.FromResult(new BookingLinkResponse("https://calendly.com/x", "Consultation", true));
    }
}
