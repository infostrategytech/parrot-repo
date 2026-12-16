using Parrot.Web.Features.Dashboard.AiAgents;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// The phone's test chat shows the AI service's reply as one line under the bubble, and counts only an answered reply
// as tested (as the web does).
public sealed class AgentTestRepliesTests
{
    [Fact]
    public void ToTryReply_WhenItCouldNotAnswer_ReadsAsNotKnowingAndDoesNotCountAsTested()
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.NoAnswer));

        Assert.Equal(AgentTryBasis.Unknown, reply.Basis);
        Assert.False(reply.Answered);
    }

    [Fact]
    public void ToTryReply_WhenItWouldHandOver_SaysWhyAndDoesNotCountAsTested()
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.Escalated, escalation: new("refund", "The customer wants a refund.")));

        Assert.Equal("Why it would hand over: The customer wants a refund.", reply.Why);
        Assert.False(reply.Answered);
    }

    [Fact]
    public void ToTryReply_WhenItHandsOverWithoutASummary_GivesTheReason()
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.Escalated, escalation: new("refund", null)));

        Assert.Equal("Why it would hand over: refund", reply.Why);
    }

    [Fact]
    public void ToTryReply_WhenItAnsweredFromKnowledge_QuotesItAndCountsAsTested()
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.Answered, knowledge: [new("kn_1", "Lagos deliveries take one working day.")]));

        Assert.Equal(AgentTryBasis.Knowledge, reply.Basis);
        Assert.Equal("From your business knowledge: “Lagos deliveries take one working day.”", reply.Why);
        Assert.True(reply.Answered);
    }

    [Theory]
    [InlineData("orders.lookup", AgentTryBasis.Orders, "Used: Orders lookup")]
    [InlineData("calendar.check_availability", AgentTryBasis.Calendar, "Used: Calendar check availability")]
    [InlineData("products.search", AgentTryBasis.Products, "Used: Products search")]
    [InlineData("weather", AgentTryBasis.Brief, "Used: Weather")]
    public void ToTryReply_WhenItAnsweredWithATool_NamesIt(string tool, AgentTryBasis basis, string why)
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.Answered, tools: [tool]));

        Assert.Equal(basis, reply.Basis);
        Assert.Equal(why, reply.Why);
        Assert.True(reply.Answered);
    }

    [Fact]
    public void ToTryReply_WhenItAnsweredFromItsJob_SaysSoAndKeepsTheText()
    {
        AgentTryReply reply = AgentTestReplies.ToTryReply(Reply(AgentTestOutcome.Answered));

        Assert.Equal("We open at 9.", reply.Reply);
        Assert.Equal(AgentTryBasis.Brief, reply.Basis);
        Assert.True(reply.Answered);
    }

    [Fact]
    public void HistoryPath_EscapesTheIdsAndAsksForTheMostItReadsAtOnce()
    {
        Assert.Equal("api/v1/agents/agt%2F1/test/sessions/s%201/messages?limit=100", AgentTestReplies.HistoryPath("agt/1", "s 1"));
        Assert.Equal("api/agents/agt%2F1/test/messages", AgentTestReplies.SendPath("agt/1"));
    }

    private static AgentTestReply Reply(AgentTestOutcome outcome, IReadOnlyList<string>? tools = null, IReadOnlyList<AgentTestKnowledge>? knowledge = null,
        AgentTestEscalation? escalation = null) =>
        new("demo:omni_1", " We open at 9. ", outcome, tools ?? [], knowledge ?? [], escalation);
}
