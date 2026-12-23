using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// What the AI says once a form is approved (AI team's sample, 23 December 2026): shown in the chat only when it was
// said there, not aloud in a call, and kept once by its message id.
public class OrientationMessageTests
{
    private const string Resume = """
        {"kind":"resume","message_id":"resume:opening_hours:1734954100000-0","topic":"opening_hours","text":"Thanks for confirming your opening hours! Where do you deliver?","channel":"text","required":["products_services","opening_hours","handover_contact"],"reviewed":["opening_hours"],"remaining_required":["products_services","handover_contact"],"complete":false,"ready":false,"required_count":3,"reviewed_count":1}
        """;

    [Fact]
    public void Read_TheServicesSample_KeepsWhatTheChatNeeds()
    {
        OrientationMessage message = OrientationMessage.Read("1734954123456-0", Resume)!;

        Assert.Equal("1734954123456-0", message.EventId);
        Assert.Equal("resume:opening_hours:1734954100000-0", message.MessageId);
        Assert.Equal("Thanks for confirming your opening hours! Where do you deliver?", message.Text);
        Assert.True(message.ShowsInChat);
    }

    [Fact]
    public void ShowsInChat_WhenACallSaidItAloud_IsFalse()
    {
        OrientationMessage message = OrientationMessage.Read("1-0", Resume.Replace("\"channel\":\"text\"", "\"channel\":\"voice\""))!;

        Assert.False(message.ShowsInChat);
    }

    [Fact]
    public void ShowsInChat_WhenItIsOnlyReady_IsFalse()
    {
        OrientationMessage message = OrientationMessage.Read("1-0",
            """{"kind":"ready","message_id":"resume:handover_contact:2-0","text":"","channel":"text","ready":true}""")!;

        Assert.False(message.ShowsInChat);
    }

    [Theory]
    [InlineData("1-0", "not json")]
    [InlineData("1-0", """{"text":"Hello","channel":"text"}""")]
    [InlineData(null, """{"message_id":"resume:prices:1-0","text":"Hello","channel":"text"}""")]
    public void Read_WithoutAnIdOrData_IsSkipped(string? eventId, string json)
    {
        Assert.Null(OrientationMessage.Read(eventId, json));
    }
}
