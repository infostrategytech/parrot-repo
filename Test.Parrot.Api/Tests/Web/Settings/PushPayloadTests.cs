using Parrot.Web.Features.Notifications;
using Xunit;

namespace Test.Parrot.Api.Tests.Web.Settings;

// A push as the API sends it (data-only Firebase message) and the phone reads it: its channel, group, headline, page,
// count and detail.
public class PushPayloadTests
{
    [Fact]
    public void A_push_reads_as_sent()
    {
        PushPayload push = NotificationPush.Read(new Dictionary<string, string>
        {
            [PushPayloadKeys.Channel] = "urgent-tasks",
            [PushPayloadKeys.Group] = "task-urgent",
            [PushPayloadKeys.Title] = " 3 tasks need your attention. ",
            [PushPayloadKeys.Link] = "/dashboard/tasks/T-1042",
            [PushPayloadKeys.Count] = "3",
            [PushPayloadKeys.Detail] = "Blue bag for Ada",
        })!;

        Assert.Equal(new PushPayload(PushChannel.UrgentTasks, "task-urgent", "3 tasks need your attention.", "/dashboard/tasks/T-1042", 3, "Blue bag for Ada"), push);
    }

    [Fact]
    public void Only_a_headline_is_needed()
    {
        PushPayload push = NotificationPush.Read(new Dictionary<string, string> { [PushPayloadKeys.Title] = "Your agent has a question for you." })!;

        Assert.Equal(new PushPayload(PushChannel.NeedsYou, "update", "Your agent has a question for you.", null, 1, null), push);
    }

    [Theory]
    [InlineData("a-channel-from-a-newer-api", "0")]
    [InlineData("", "-2")]
    [InlineData("needs-you", "many")]
    public void An_unknown_channel_or_count_still_shows(string channel, string count)
    {
        PushPayload push = NotificationPush.Read(new Dictionary<string, string>
        {
            [PushPayloadKeys.Title] = "Headline", [PushPayloadKeys.Channel] = channel, [PushPayloadKeys.Count] = count,
        })!;

        Assert.Equal((PushChannel.NeedsYou, 1), (push.Channel, push.Count));
    }

    [Fact]
    public void Without_a_headline_there_is_nothing_to_show()
    {
        Assert.Null(NotificationPush.Read(null));
        Assert.Null(NotificationPush.Read(new Dictionary<string, string> { [PushPayloadKeys.Title] = " ", [PushPayloadKeys.Detail] = "x" }));
    }

    [Fact]
    public void Every_channel_is_read_by_its_id()
    {
        foreach (PushChannelInfo info in NotificationPush.Channels)
        {
            Assert.Equal(info.Channel, NotificationPush.Read(new Dictionary<string, string> { [PushPayloadKeys.Title] = "t", [PushPayloadKeys.Channel] = info.Id })!.Channel);
        }
    }
}
