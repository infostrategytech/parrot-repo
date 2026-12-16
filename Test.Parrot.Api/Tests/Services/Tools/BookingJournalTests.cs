using Parrot.Application.Audit;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Audit;

namespace Test.Parrot.Api.Tests.Services.Tools;

// The steps every booking tool shares: only the workspace's conversations and only the tool's own appointments are
// found, foreign ones read like random ids, and every change leaves the team a note and an audit line.
public sealed class BookingJournalTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _channels = new();
    private readonly FakeNoteStore _notes = new();
    private readonly RecordingAuditTrail _audit = new();
    private readonly Guid _myChat = Guid.NewGuid();
    private readonly Guid _theirChat = Guid.NewGuid();

    public BookingJournalTests()
    {
        _channels.Channels[Mine] = [_myChat];
        _channels.Channels[Theirs] = [_theirChat];
    }

    [Fact]
    public async Task GetCustomerAsync_InTheWorkspacesConversation_ReturnsTheTrimmedSender()
    {
        Assert.Equal("2348012345678", await Journal().GetCustomerAsync(Mine, _myChat, " 2348012345678 "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task GetCustomerAsync_WithNoSender_ReadsLikeAConversationThatDoesntExist(string? sender)
    {
        NotFoundException error = await Assert.ThrowsAsync<NotFoundException>(() => Journal().GetCustomerAsync(Mine, _myChat, sender));

        Assert.Equal(BookingJournal.ConversationNotFound, error.Message);
    }

    [Fact]
    public async Task GetCustomerAsync_InAnotherWorkspacesConversation_ReadsLikeARandomId()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Journal().GetCustomerAsync(Mine, _theirChat, "s"));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() => Journal().GetCustomerAsync(Mine, Guid.NewGuid(), "s"));

        Assert.Equal((BookingJournal.ConversationNotFound, BookingJournal.ConversationNotFound), (foreign.Message, random.Message));
    }

    [Theory]
    [InlineData(ToolCatalog.CalCom, ToolCatalog.CalCom, true)]
    [InlineData(ToolCatalog.GoogleCalendar, ToolCatalog.GoogleCalendar, true)]
    [InlineData(null, ToolCatalog.GoogleCalendar, true)] // from before tools were recorded on bookings
    [InlineData(null, ToolCatalog.CalCom, false)]
    [InlineData(ToolCatalog.GoogleCalendar, ToolCatalog.CalCom, false)]
    public async Task FindAsync_FindsOnlyTheToolsOwnAppointments(string? bookedWith, string askedBy, bool found)
    {
        CalendarEvent row = Add(Mine, bookedWith);

        Assert.Equal(found, await Journal().FindAsync(Mine, row.Id, askedBy, default) is not null);
    }

    [Fact]
    public async Task FindAsync_ForAnotherWorkspacesAppointment_FindsNothing()
    {
        CalendarEvent theirs = Add(Theirs, ToolCatalog.CalCom);

        Assert.Null(await Journal().FindAsync(Mine, theirs.Id, ToolCatalog.CalCom, default));
    }

    [Fact]
    public async Task BookedAsync_LeavesANoteWithTheLinkAndAnAuditLine()
    {
        CalendarEvent row = Add(Mine, ToolCatalog.CalCom, link: "https://app.cal.com/booking/uid-1");

        await Journal().BookedAsync(Mine, row, "user-1", "Ada", "Booked on Cal.com", default);

        (string Owner, Guid Connection, string Sender, string Text, string AuthorName) note = Assert.Single(_notes.Added);
        Assert.Equal((Mine, _myChat, "s", "Ada"), (note.Owner, note.Connection, note.Sender, note.AuthorName));
        Assert.Equal("Booked on Cal.com: Visit, Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)\nhttps://app.cal.com/booking/uid-1", note.Text);
        RecordingAuditTrail.Entry logged = _audit.Single(AuditActions.BookingCreated);
        Assert.Equal(("user-1", "Visit", "Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)"), (logged.Actor, logged.Subject, logged.Detail));
    }

    [Fact]
    public async Task RescheduledAsync_SaysWhenItWasAndIs()
    {
        CalendarEvent row = Add(Mine, ToolCatalog.GoogleCalendar);
        string was = BookingJournal.When(row);
        row.StartsAt = row.StartsAt.AddDays(1);
        row.EndsAt = row.EndsAt.AddDays(1);

        await Journal().RescheduledAsync(Mine, row, was, null, "Agent", "Rescheduled", null, default);

        Assert.Equal("Rescheduled: Visit, moved to Thu 3 Dec 2026, 10:00–11:00 (Africa/Lagos)", Assert.Single(_notes.Added).Text);
        AuditChange change = Assert.Single(_audit.Single(AuditActions.BookingRescheduled).Changes!);
        Assert.Equal(("Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)", "Thu 3 Dec 2026, 10:00–11:00 (Africa/Lagos)"), (change.From, change.To));
    }

    [Fact]
    public async Task CancelledAsync_WhenTheNoteCantBeAdded_StillRecordsTheAuditLine()
    {
        _notes.Fails = true;
        CalendarEvent row = Add(Mine, ToolCatalog.GoogleCalendar);

        await Journal().CancelledAsync(Mine, row, "user-1", "Ada", default);

        Assert.Empty(_notes.Added);
        Assert.Equal("Visit", _audit.Single(AuditActions.BookingCancelled).Subject);
    }

    [Fact]
    public void When_ForAZoneThatIsGone_SaysUtc()
    {
        CalendarEvent row = Add(Mine, null);
        row.TimeZone = "Nowhere/Gone";

        Assert.Equal("Wed 2 Dec 2026, 09:00–10:00 UTC (Nowhere/Gone)", BookingJournal.When(row));
    }

    private CalendarEvent Add(string workspaceId, string? toolId, string? link = null)
    {
        CalendarEvent row = new()
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ToolId = toolId, ChannelConnectionId = _myChat, CustomerSender = "s", Title = "Visit",
            StartsAt = new DateTime(2026, 12, 2, 9, 0, 0), EndsAt = new DateTime(2026, 12, 2, 10, 0, 0), TimeZone = "Africa/Lagos", Link = link,
        };
        _events.Events.Add(row);
        return row;
    }

    private BookingJournal Journal() => new(_events, _channels, _notes, new NullAppLogger<BookingJournal>(), _audit);
}
