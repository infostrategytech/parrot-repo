using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.TaskRequests;

namespace Test.Parrot.Api.Tests.Web.Tasks;

/// <summary>A task's status on screen (designer, 2 December 2026): each type's own words, and older values read sensibly.</summary>
public sealed class TaskWordsStatusTests
{
    [Fact]
    public void AnOrdersMenu_IsItsStatuses_WithTheDeliveryStepsUnderInProgress()
    {
        Assert.Equal(["Open", "InProgress", "OnItsWay", "ReadyForPickup", "Waiting", "Done", "Cancelled"], TaskWords.Menu(TaskKind.Order));
        Assert.Equal(["New", "In progress", "On its way", "Ready for pickup", "Waiting on customer", "Delivered", "Cancelled"],
            TaskWords.Menu(TaskKind.Order).Select(code => TaskWords.Label(TaskKind.Order, code)));
        Assert.True(TaskWords.IsStep(TaskKind.Order, "OnItsWay"));
        Assert.False(TaskWords.IsStep(TaskKind.Order, "InProgress"));
    }

    [Theory]
    [InlineData(TaskKind.Quote, new[] { "To prepare", "Sent", "Accepted", "Declined" })]
    [InlineData(TaskKind.Booking, new[] { "To confirm", "Waiting on customer", "Confirmed", "Completed", "Cancelled" })]
    [InlineData(TaskKind.Issue, new[] { "New", "In progress", "Waiting on customer", "Resolved", "Cancelled" })]
    [InlineData(TaskKind.CallBack, new[] { "To call", "Couldn't reach", "Called", "Cancelled" })]
    [InlineData(TaskKind.Other, new[] { "To do", "In progress", "Waiting", "Done", "Cancelled" })]
    public void EachTypesMenu_IsTheDesignersWords(TaskKind kind, string[] labels) =>
        Assert.Equal(labels, TaskWords.Menu(kind).Select(code => TaskWords.Label(kind, code)));

    [Theory]
    [InlineData(TaskKind.Quote, "OnItsWay", "To prepare")]
    [InlineData(TaskKind.Quote, "InProgress", "To prepare")]
    [InlineData(TaskKind.Order, "Confirmed", "In progress")]
    [InlineData(TaskKind.Order, "InFulfillment", "In progress")]
    [InlineData(TaskKind.CallBack, "NoAnswer", "Couldn't reach")]
    [InlineData(TaskKind.Question, "", "To do")]
    public void AnOlderOrAnotherTypesValue_ReadsAsThisTypesStatusForItsState(TaskKind kind, string value, string label) =>
        Assert.Equal(label, TaskWords.Label(kind, value));

    [Fact]
    public void UnderWay_IsInProgress_ButDoesntNeedTheBusiness()
    {
        TaskRequest Task(TaskKind kind, string stage) => new() { Id = "T-1", Kind = kind, Title = "x", RaisedBy = "Kora", RaisedAt = DateTime.UtcNow, Stage = stage };

        Assert.True(Task(TaskKind.Order, "InProgress").NeedsAction);
        Assert.False(Task(TaskKind.Order, "OnItsWay").NeedsAction);
        Assert.False(Task(TaskKind.Booking, "Confirmed").NeedsAction);
        Assert.Equal(TaskState.InProgress, Task(TaskKind.Booking, "Confirmed").State);
        Assert.True(Task(TaskKind.Order, "Open").NeedsAction);
        Assert.False(Task(TaskKind.Order, "Waiting").NeedsAction);
        Assert.Equal(StatusTone.Warning, TaskWords.Tone(TaskKind.Order, "Waiting"));
    }

    [Fact]
    public void ASentQuotePastItsLastDay_IsExpired()
    {
        TaskRequest quote = new() { Id = "T-1", Kind = TaskKind.Quote, Title = "x", RaisedBy = "Kora", RaisedAt = DateTime.UtcNow, Stage = "Waiting", ValidUntil = DateTime.UtcNow.AddDays(-1) };

        Assert.True(quote.IsExpired(DateTime.UtcNow));
        quote.Stage = "Done";
        Assert.False(quote.IsExpired(DateTime.UtcNow));
    }

    [Fact]
    public void TheWords_FollowTheType()
    {
        Assert.Equal("Mark delivered", TaskWords.Finish(TaskKind.Order));
        Assert.Equal("Mark accepted", TaskWords.Finish(TaskKind.Quote));
        Assert.Equal("Mark called", TaskWords.Finish(TaskKind.CallBack));
        Assert.Equal("Sent it out", TaskWords.Moved(TaskKind.Order, "OnItsWay", wasClosed: false));
        Assert.Equal("Marked it ready for pickup", TaskWords.Moved(TaskKind.Order, "ReadyForPickup", wasClosed: false));
        Assert.Equal("Confirmed it", TaskWords.Moved(TaskKind.Booking, "Confirmed", wasClosed: false));
        Assert.Equal("Couldn't reach them", TaskWords.Moved(TaskKind.CallBack, "Waiting", wasClosed: false));
        Assert.Equal("Called them", TaskWords.Moved(TaskKind.CallBack, "Done", wasClosed: false));
        Assert.Equal("Marked it sent", TaskWords.Moved(TaskKind.Quote, "Waiting", wasClosed: false));
        Assert.Equal("Marked it declined", TaskWords.Moved(TaskKind.Quote, "Cancelled", wasClosed: false));
        Assert.Equal("Cancelled it", TaskWords.Moved(TaskKind.Order, "Cancelled", wasClosed: false));
        Assert.Equal("Opened it again", TaskWords.Moved(TaskKind.Order, "Open", wasClosed: true));
        Assert.Equal("Marked delivered.", TaskWords.Toast(TaskKind.Order, "Done", wasClosed: false));
        Assert.Equal("Marked declined.", TaskWords.Toast(TaskKind.Quote, "Cancelled", wasClosed: false));
        Assert.Equal("Moved to Waiting on customer.", TaskWords.Toast(TaskKind.Order, "Waiting", wasClosed: false));
        Assert.Null(TaskWords.Toast(TaskKind.Order, "OnItsWay", wasClosed: false));
        Assert.Equal("Couldn't cancel it.", TaskWords.StateFailed(TaskKind.Order, "Cancelled", wasClosed: false));
    }

    [Fact]
    public void TheHistory_SaysTheQuotesLastDay_AndTheCalendarBooking()
    {
        static string What(string action, string? value) =>
            TaskWords.What(new TaskEventResponse(DateTime.UtcNow, action, "Kora", null, value, null, null), TaskKind.Quote);

        Assert.Equal("Made it valid until 12 Dec", What(WorkTaskActions.ValidUntil, "2026-12-12"));
        Assert.Equal("Took the end date off", What(WorkTaskActions.ValidUntil, "cleared"));
        Assert.Equal("Added it to Google Calendar and confirmed it", What(WorkTaskActions.Booked, "Confirmed"));
    }
}
