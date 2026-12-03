using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.TaskRequests;

namespace Test.Parrot.Api.Tests.Web.Tasks;

/// <summary>A task's status on screen: the type's own statuses from the one list, and older values read sensibly.</summary>
public sealed class TaskWordsStatusTests
{
    [Fact]
    public void AnOrdersMenu_IsItsStatuses_WithTheDeliveryStepsUnderInFulfillment()
    {
        Assert.Equal(["Created", "Confirmed", "InFulfillment", "OnItsWay", "ReadyForPickup", "OnHold", "Completed", "Cancelled", "Failed"],
            TaskWords.Menu(TaskKind.Order));
        Assert.True(TaskWords.IsStep(TaskKind.Order, "OnItsWay"));
        Assert.False(TaskWords.IsStep(TaskKind.Order, "InFulfillment"));
        Assert.Equal("In fulfillment", TaskWords.Label(TaskKind.Order, "InFulfillment"));
    }

    [Theory]
    [InlineData(TaskKind.Order, "Done", "Completed")]
    [InlineData(TaskKind.Quote, "Waiting", "Sent")]
    [InlineData(TaskKind.CallBack, "Waiting", "No answer")]
    [InlineData(TaskKind.Order, "InProgress", "Confirmed")]
    [InlineData(TaskKind.Quote, "OnItsWay", "Draft")]
    [InlineData(TaskKind.Question, "", "Pending")]
    public void AnOlderValue_ReadsAsTheTypesFirstStatusInThatState(TaskKind kind, string value, string label) =>
        Assert.Equal(label, TaskWords.Label(kind, value));

    [Fact]
    public void WhereAStatusSits_DrivesTheListsAndTheTone()
    {
        TaskRequest held = new() { Id = "T-1", Kind = TaskKind.Order, Title = "Totes", RaisedBy = "Kora", RaisedAt = DateTime.UtcNow, Stage = "OnHold" };
        TaskRequest failed = new() { Id = "T-2", Kind = TaskKind.Order, Title = "Totes", RaisedBy = "Kora", RaisedAt = DateTime.UtcNow, Stage = "Failed" };

        Assert.Equal(TaskState.Waiting, held.State);
        Assert.False(held.NeedsAction);
        Assert.True(failed.IsClosed);
        Assert.Equal(StatusTone.Warning, TaskWords.Tone(TaskKind.Order, "OnHold"));
        Assert.Equal(StatusTone.Neutral, TaskWords.Tone(TaskKind.Order, "Failed"));
    }

    [Fact]
    public void TheWords_FollowTheType()
    {
        Assert.Equal("Mark accepted", TaskWords.Finish(TaskKind.Quote));
        Assert.Equal("Accepted", TaskWords.Finished(TaskKind.Quote));
        Assert.Equal("Requested", TaskWords.First(TaskKind.CallBack));
        Assert.Equal("Sent it out", TaskWords.Moved(TaskKind.Order, "OnItsWay", wasClosed: false));
        Assert.Equal("Couldn't reach them", TaskWords.Moved(TaskKind.CallBack, "NoAnswer", wasClosed: false));
        Assert.Equal("Marked it no show", TaskWords.Moved(TaskKind.Booking, "NoShow", wasClosed: false));
        Assert.Equal("Opened it again", TaskWords.Moved(TaskKind.Order, "Created", wasClosed: true));
        Assert.Equal("Marked completed.", TaskWords.Toast(TaskKind.Order, "Completed", wasClosed: false));
        Assert.Equal("Moved to On hold.", TaskWords.Toast(TaskKind.Order, "OnHold", wasClosed: false));
        Assert.Null(TaskWords.Toast(TaskKind.Order, "InFulfillment", wasClosed: false));
        Assert.Equal("Couldn't cancel it.", TaskWords.StateFailed(TaskKind.Order, "Cancelled", wasClosed: false));
    }
}
