using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Which booking tool an agent uses. A workspace may connect several, but each agent books through one: the one Parrot
// keeps for it when that is still connected, otherwise the workspace's only booking tool. With several and none of
// its own, it never guesses. The AI service isn't asked: it knows only "bookings", not which tool.
public sealed class WorkspaceSchedulingProviderTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeAgentBookingToolRepository _bookingTools = new();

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
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.CalCom;

        Assert.Equal(ToolCatalog.CalCom, await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWithNoChoiceAndSeveralBookingTools_UsesNone()
    {
        Add(Mine, "google-sheets");
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.Calendly);

        Assert.Null(await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWhoseChosenToolWasDisconnected_FallsBackToTheOnlyOneLeft()
    {
        Add(Mine, ToolCatalog.Calendly);
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.CalCom;

        Assert.Equal(ToolCatalog.Calendly, await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWhoseChosenToolNeedsReconnecting_StillUsesItSoTheAgentCanSaySo()
    {
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.CalCom, ToolConnectionStatus.NeedsAttention);
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.CalCom;

        Assert.Equal(ToolCatalog.CalCom, await Provider().GetAsync(Mine, "agent-1", default));
    }

    [Fact]
    public async Task GetAsync_ForAnAgentWithNoBookingToolAndOneInTheWorkspace_FallsBackToIt()
    {
        Add(Mine, "google-sheets");
        Add(Mine, ToolCatalog.Calendly);

        Assert.Equal(ToolCatalog.Calendly, await Provider().GetAsync(Mine, "agent-1", default));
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
        Add(Mine, ToolCatalog.GoogleCalendar);
        Add(Mine, ToolCatalog.Calendly);
        _bookingTools.Tools[(Theirs, "agent-1")] = ToolCatalog.CalCom;

        Assert.Null(await Provider().GetAsync(Mine, "agent-1", default));
    }

    private void Add(string workspace, string toolId, ToolConnectionStatus status = ToolConnectionStatus.Connected) =>
        _repository.Connections.Add(new ToolConnection { WorkspaceId = workspace, ToolId = toolId, Status = status });

    private WorkspaceSchedulingProvider Provider() => new(_repository, _bookingTools, new NullAppLogger<WorkspaceSchedulingProvider>());
}
