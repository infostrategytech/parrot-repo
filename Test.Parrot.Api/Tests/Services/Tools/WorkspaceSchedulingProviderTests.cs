using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Which booking tool an agent uses. A workspace may connect several, but each agent books through one: its own when
// it has one, otherwise the workspace's only booking tool. With several and none of its own, it never guesses.
public sealed class WorkspaceSchedulingProviderTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeAgentOrchestratorClient _orchestrator = new();

    [Fact]
    public async Task GetAsync_WithNoAgentAndOneBookingTool_UsesIt()
    {
        Add(Mine, ToolCatalog.CalCom);

        Assert.Equal(ToolCatalog.CalCom, await Provider().GetAsync(Mine, null, default));
    }

    [Fact]
    public async Task GetAsync_WithNoAgentAndSeveralBookingTools_UsesNone()
    {
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.CalCom);

        Assert.Null(await Provider().GetAsync(Mine, null, default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWithItsOwnBookingTool_UsesThatOneAmongSeveral()
    {
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.CalCom);
        _orchestrator.Specialists["agent-1"] = ["google-sheets", ToolCatalog.CalCom];

        Assert.Equal(ToolCatalog.CalCom, await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWhoseOnlyToolIsNotForBooking_NeverReturnsIt()
    {
        Add(Mine, "google-sheets");
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.Calendly);
        _orchestrator.Specialists["agent-1"] = ["google-sheets"];

        Assert.Null(await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWithNoBookingToolAndOneInTheWorkspace_FallsBackToIt()
    {
        Add(Mine, "google-sheets");
        Add(Mine, ToolCatalog.Calendly);

        Assert.Equal(ToolCatalog.Calendly, await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_WhenTheOrchestratorIsDownAndSeveralBookingToolsAreConnected_UsesNone()
    {
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.CalCom);
        _orchestrator.Unavailable = true;

        Assert.Null(await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_CountsAToolThatNeedsReconnectingSoTheAgentCanSaySo()
    {
        Add(Mine, ToolCatalog.CalCom, ToolConnectionStatus.NeedsAttention);

        Assert.Equal(ToolCatalog.CalCom, await Provider().GetAsync(Mine, null, default));
    }

    [Fact]
    public async Task GetAsync_IgnoresUnfinishedToolsAndAnotherWorkspacesTools()
    {
        Add(Mine, ToolCatalog.GoogleCalendar, ToolConnectionStatus.SetupIncomplete);
        Add(Theirs, ToolCatalog.CalCom);
        Add(Mine, ToolCatalog.Calendly);

        Assert.Equal(ToolCatalog.Calendly, await Provider().GetAsync(Mine, null, default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWhoseBookingToolIsOnlyInAnotherWorkspace_DoesNotUseIt()
    {
        Add(Theirs, ToolCatalog.CalCom);
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.CalCom];

        Assert.Null(await Provider().GetAsync(Mine, "agent-1", default));
    }

    private void Add(string workspace, string toolId, ToolConnectionStatus status = ToolConnectionStatus.Connected) =>
        _repository.Connections.Add(new ToolConnection { WorkspaceId = workspace, ToolId = toolId, Status = status });

    private WorkspaceSchedulingProvider Provider() => new(_repository, _orchestrator, new NullAppLogger<WorkspaceSchedulingProvider>());
}
