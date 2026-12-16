using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// The Job tab shows the AI service's summary of an agent's job. Between a change to the job and the service's rewrite,
// the old summary describes a job the agent no longer has, so the owner's words show instead.
public sealed class AgentJobSummariesTests
{
    [Theory]
    [InlineData("brief")]
    [InlineData("use_case")]
    [InlineData("role")]
    [InlineData("description")]
    public void SetAsideIfJobChanged_WhenWhatTheSummaryIsWrittenFromChanged_HidesIt(string field)
    {
        AgentJobSummaries summaries = new();
        AiAgent agent = Read(summaries);

        switch (field)
        {
            case "brief": agent.Settings.Brief = new AgentBrief { Summary = "Kora sells shoes and bags." }; break;
            case "use_case": agent.Settings.UseCase = "sales"; break;
            case "role": agent.Settings.CustomRole = "Shop assistant"; break;
            case "description": agent.Description = "Sells bags too."; break;
        }
        summaries.SetAsideIfJobChanged(agent);

        Assert.Equal(string.Empty, agent.JobSummary);
    }

    [Fact]
    public void SetAsideIfJobChanged_WhenOnlyItsNameOrSettingsChanged_KeepsIt()
    {
        AgentJobSummaries summaries = new();
        AiAgent agent = Read(summaries);

        agent.Name = "Kora B";
        agent.Settings.Greeting = "Hello!";
        summaries.SetAsideIfJobChanged(agent);

        Assert.Equal("Kora answers questions about shoes.", agent.JobSummary);
    }

    [Fact]
    public void Track_WhenTheServiceStillHasTheOldSummary_KeepsItHidden()
    {
        AgentJobSummaries summaries = new();
        AiAgent agent = Read(summaries);
        agent.Settings.Brief = new AgentBrief { Summary = "Kora sells shoes and bags." };
        summaries.SetAsideIfJobChanged(agent);

        AiAgent readAgain = Agent("Kora sells shoes and bags.", "Kora answers questions about shoes.");
        summaries.Track([readAgain]);

        Assert.Equal(string.Empty, readAgain.JobSummary);
    }

    [Fact]
    public void Track_WhenTheServiceHasRewrittenIt_ShowsTheNewOneFromThenOn()
    {
        AgentJobSummaries summaries = new();
        AiAgent agent = Read(summaries);
        agent.Settings.Brief = new AgentBrief { Summary = "Kora sells shoes and bags." };
        summaries.SetAsideIfJobChanged(agent);

        summaries.Track([Agent("Kora sells shoes and bags.", "Kora answers questions about shoes and bags.")]);
        AiAgent later = Agent("Kora sells shoes and bags.", "Kora answers questions about shoes.");
        summaries.Track([later]);

        // Set aside once only: a later summary is the service's to show, even words it used before.
        Assert.Equal("Kora answers questions about shoes.", later.JobSummary);
    }

    [Fact]
    public void Track_WhenAnotherAgentsSummaryWasSetAside_LeavesThisOneAlone()
    {
        AgentJobSummaries summaries = new();
        AiAgent agent = Read(summaries);
        agent.Settings.Brief = new AgentBrief { Summary = "Kora sells shoes and bags." };
        summaries.SetAsideIfJobChanged(agent);

        AiAgent other = Agent("Tobi sells shoes.", "Kora answers questions about shoes.", id: "agent-tobi");
        summaries.Track([other]);

        Assert.Equal("Kora answers questions about shoes.", other.JobSummary);
    }

    private static AiAgent Read(AgentJobSummaries summaries)
    {
        AiAgent agent = Agent("Kora sells shoes.", "Kora answers questions about shoes.");
        summaries.Track([agent]);
        return agent;
    }

    private static AiAgent Agent(string brief, string jobSummary, string id = "agent-kora") => new()
    {
        Id = id,
        Name = "Kora",
        Description = "Answers customers.",
        Settings = new AgentSettings { UseCase = "support", Brief = new AgentBrief { Summary = brief } },
        JobSummary = jobSummary,
    };
}
