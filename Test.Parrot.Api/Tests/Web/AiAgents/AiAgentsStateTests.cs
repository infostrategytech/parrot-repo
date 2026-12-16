using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents.State;
using Parrot.Web.Services.Realtime;

namespace Test.Parrot.Api.Tests.Web.AiAgents;

// The Agents page, an agent's page and the Overview show the waiting questions from the operations feed. Questions
// answered in the inbox are reported by no agent, so each visit has to read them again.
public sealed class AiAgentsStateTests
{
    private readonly Mock<IAgentStore> _store = new();
    private readonly Mock<IAiOperationsFeed> _feed = new();

    private AiAgentsState State() =>
        new(_store.Object, _feed.Object, new RealtimeClient(new AuthState(), new ConfigurationBuilder().Build(), NullLogger<RealtimeClient>.Instance));

    [Fact]
    public async Task LoadAsync_OnALaterVisit_ReadsTheWaitingQuestionsAgainWithoutListingTheAgentsAgain()
    {
        _store.Setup(s => s.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync([new AiAgent { Id = "agent-tolu", Name = "Tolu" }]);
        AiAgentsState state = State();
        await state.LoadAsync();

        await state.LoadAsync();

        _store.Verify(s => s.ListAsync(It.IsAny<CancellationToken>()), Times.Once);
        _feed.Verify(f => f.RefreshAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // The AI service rewrites the summary a few seconds after the job changes: a read in between still brings the old
    // one, which must not show for the new job.
    [Fact]
    public async Task SaveAsync_WhenTheJobChanged_ShowsNoSummaryUntilAReadBringsANewOne()
    {
        _store.SetupSequence(s => s.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([Agent("Tolu sells shoes.", "Tolu answers questions about shoes.")])
            .ReturnsAsync([Agent("Tolu sells shoes and bags.", "Tolu answers questions about shoes.")])
            .ReturnsAsync([Agent("Tolu sells shoes and bags.", "Tolu answers questions about shoes and bags.")]);
        AiAgentsState state = State();
        await state.LoadAsync();
        AiAgent changed = AiAgentsState.Copy(state.GetAgent("agent-tolu")!);
        changed.Settings.Brief = new AgentBrief { Summary = "Tolu sells shoes and bags." };

        await state.SaveAsync(changed);
        string afterSave = state.GetAgent("agent-tolu")!.JobSummary;
        await state.LoadAsync(again: true);
        string beforeRewrite = state.GetAgent("agent-tolu")!.JobSummary;
        await state.LoadAsync(again: true);

        Assert.Equal(string.Empty, afterSave);
        Assert.Equal(string.Empty, beforeRewrite);
        Assert.Equal("Tolu answers questions about shoes and bags.", state.GetAgent("agent-tolu")!.JobSummary);
    }

    private static AiAgent Agent(string brief, string jobSummary) => new()
    {
        Id = "agent-tolu",
        Name = "Tolu",
        Settings = new AgentSettings { Brief = new AgentBrief { Summary = brief } },
        JobSummary = jobSummary,
    };

    // The pages keep the questions reachable when the agents can't be listed (the AI service is down, say).
    [Fact]
    public async Task LoadAsync_WhenTheAgentsCannotBeListed_StillReadsTheWaitingQuestions()
    {
        _store.Setup(s => s.ListAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("down"));
        AiAgentsState state = State();

        await state.LoadAsync();

        Assert.True(state.LoadFailed);
        _feed.Verify(f => f.RefreshAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
