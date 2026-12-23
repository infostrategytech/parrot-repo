using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// The rules of a workspace's tools: another workspace's connection answers exactly like a missing one, a disconnect
// made from an old screen is refused, and disconnecting removes the stored token without revoking at Google.
public sealed class WorkspaceToolsServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly GoogleCalendarSettings _settings = new();
    private readonly CalComSettings _calComSettings = new();
    private readonly FakeAgentOrchestratorClient _orchestrator = new();
    private readonly FakeAgentBookingToolRepository _bookingTools = new();
    private readonly ToolConnection _calendar = Connection(Mine);
    private readonly ToolConnection _theirCalendar = Connection(Theirs);

    public WorkspaceToolsServiceTests() => _repository.Connections.AddRange([_calendar, _theirCalendar]);

    [Fact]
    public async Task GetAsync_ReturnsOnlyThisWorkspacesConnectionsWithoutTheirTokens()
    {
        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        ToolConnectionResponse connection = Assert.Single(tools.Connections);
        Assert.Equal((_calendar.Id, "calendar@example.test", 2), (connection.Id, connection.AccountName, connection.Revision));
        Assert.DoesNotContain(typeof(ToolConnectionResponse).GetProperties(), property => property.Name.Contains("Token", StringComparison.Ordinal));
        Assert.True(tools.CanManage);
    }

    [Fact]
    public async Task GetAsync_WhenGoogleIsNotSetUp_ListsNoToolAsConnectable()
    {
        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Empty(tools.Connectable);
    }

    [Fact]
    public async Task GetAsync_WhenGoogleIsSetUp_ListsGoogleCalendarAsConnectable()
    {
        _settings.Enabled = true;
        _settings.WebBaseUrl = "https://app.example.test";
        _settings.ClientId = "123-abc.apps.googleusercontent.com";
        _settings.ClientSecret = "controlled-secret";

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Equal([ToolCatalog.GoogleCalendar], tools.Connectable);
    }

    [Fact]
    public async Task DisconnectAsync_WithTheRevisionRead_RemovesTheConnectionAndItsToken()
    {
        await Service().DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision, default);
        Assert.Equal((Mine, "owner", "Google Calendar (calendar@example.test)"),
            (_audit.Single(global::Parrot.Application.Audit.AuditActions.ToolDisconnected).WorkspaceId, _audit.Entries[0].Actor, _audit.Entries[0].Subject));

        Assert.Equal([_theirCalendar], _repository.Connections);
    }

    [Fact]
    public async Task DisconnectAsync_WhenConnectionIsAnotherWorkspaces_ThrowsTheSameNotFoundAsARandomIdAndKeepsIt()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().DisconnectAsync(Mine, "owner", _theirCalendar.Id, _theirCalendar.Revision, default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().DisconnectAsync(Mine, "owner", Guid.NewGuid(), 1, default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(WorkspaceToolsService.ConnectionNotFound, foreign.Message);
        Assert.Contains(_theirCalendar, _repository.Connections);
    }

    [Fact]
    public async Task DisconnectAsync_WhenRevisionIsStale_ThrowsConflictAndKeepsTheConnection()
    {
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() =>
            Service().DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision - 1, default));

        Assert.Equal(WorkspaceToolsService.ConnectionChanged, error.Message);
        Assert.Contains(_calendar, _repository.Connections);
    }

    [Fact]
    public async Task GetAsync_WhenCalComIsSetUp_ListsCalComAsConnectable()
    {
        _calComSettings.Enabled = true;
        _calComSettings.WebBaseUrl = "https://app.example.test";
        _calComSettings.ClientId = "cal-client-1";
        _calComSettings.ClientSecret = "controlled-cal-secret";

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Equal([ToolCatalog.CalCom], tools.Connectable);
    }

    [Fact]
    public async Task GetAsync_ForAConfirmedCalCom_ReturnsItsChosenServicesButNotItsToken()
    {
        ToolConnection calCom = CalCom(Mine, pending: false);
        _repository.Connections.Add(calCom);

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        ToolConnectionResponse response = Assert.Single(tools.Connections, connection => connection.ToolId == ToolCatalog.CalCom);
        Assert.Contains("Consultation", response.SettingsJson);
        Assert.DoesNotContain("refresh", response.SettingsJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAsync_ForACalComStillChoosingServices_ReturnsNoSettings()
    {
        _repository.Connections.Add(CalCom(Mine, pending: true));

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Null(Assert.Single(tools.Connections, connection => connection.ToolId == ToolCatalog.CalCom).SettingsJson);
    }

    // The AI service knows every booking tool as one specialist, "bookings" (Omni, 23 December 2026): which tool an
    // agent books through is Parrot's to know, not the AI service's.
    [Theory]
    [InlineData(ToolCatalog.GoogleCalendar)]
    [InlineData(ToolCatalog.Calendly)]
    [InlineData(ToolCatalog.CalCom)]
    public async Task SetAgentAccessAsync_ForABookingTool_ConnectsTheBookingsSpecialist(string toolId)
    {
        ToolConnection tool = Connection(Mine);
        tool.ToolId = toolId;
        _repository.Connections.Add(tool);

        await Service().SetAgentAccessAsync(Mine, "agent-1", tool.Id, Grant("create-bookings"), default);

        Assert.Equal([ToolCatalog.BookingsSpecialist], _orchestrator.Specialists["agent-1"]);
        Assert.Empty(_orchestrator.Disconnected);
        Assert.Equal(toolId, _bookingTools.Tools[(Mine, "agent-1")]);
    }

    [Fact]
    public async Task SetAgentAccessAsync_WhenTheAgentAlreadyHasBookings_KeepsOneAndRemovesNothing()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant("create-events"), default);

        Assert.Equal([ToolCatalog.BookingsSpecialist], _orchestrator.Specialists["agent-1"]);
        Assert.Empty(_orchestrator.Disconnected);
    }

    [Fact]
    public async Task SetAgentAccessAsync_ForANonBookingTool_ConnectsItUnderItsOwnIdAndLeavesBookingsAlone()
    {
        ToolConnection sheets = Connection(Mine);
        sheets.ToolId = "google-sheets";
        _repository.Connections.Add(sheets);
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        await Service().SetAgentAccessAsync(Mine, "agent-1", sheets.Id, Grant("find-information"), default);

        Assert.Equal([ToolCatalog.BookingsSpecialist, "google-sheets"], _orchestrator.Specialists["agent-1"]);
        Assert.Empty(_orchestrator.Disconnected);
    }

    [Fact]
    public async Task SetAgentAccessAsync_TakingABookingToolAway_DisconnectsBookingsOnly()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist, "google-sheets"];

        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant(), default);

        Assert.Equal(["google-sheets"], _orchestrator.Specialists["agent-1"]);
        Assert.Equal([("agent-1", ToolCatalog.BookingsSpecialist)], _orchestrator.Disconnected);
    }

    [Fact]
    public async Task GetAsync_WhenTheAgentHasBookings_ShowsTheWorkspacesOnlyBookingTool()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        AgentAccessResponse access = Assert.Single(tools.AgentAccess!);
        Assert.Equal((_calendar.Id, "AskFirst"), (access.ConnectionId, access.Mode));
    }

    // An agent from before Parrot kept its choice: with several booking tools, which one it is can't be told.
    [Fact]
    public async Task GetAsync_WhenTheAgentHasBookingsButNoChoiceAndTheWorkspaceHasSeveral_ShowsNoBookingTool()
    {
        _repository.Connections.Add(CalCom(Mine, pending: false));
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Empty(tools.AgentAccess!);
    }

    [Fact]
    public async Task SetAgentAccessAsync_GivingAnotherBookingTool_ReplacesTheAgentsChoice()
    {
        ToolConnection calCom = CalCom(Mine, pending: false);
        _repository.Connections.Add(calCom);
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.GoogleCalendar;

        await Service().SetAgentAccessAsync(Mine, "agent-1", calCom.Id, Grant("create-bookings"), default);

        Assert.Equal(ToolCatalog.CalCom, _bookingTools.Tools[(Mine, "agent-1")]);
        Assert.Equal([ToolCatalog.BookingsSpecialist], _orchestrator.Specialists["agent-1"]);
        Assert.Empty(_orchestrator.Disconnected);
    }

    [Fact]
    public async Task SetAgentAccessAsync_TakingAwayTheAgentsBookingTool_DisconnectsBookingsAndForgetsIt()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.GoogleCalendar;

        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant(), default);

        Assert.Equal([("agent-1", ToolCatalog.BookingsSpecialist)], _orchestrator.Disconnected);
        Assert.Empty(_bookingTools.Tools);
    }

    // Bookings is one switch for every booking tool: switching off a tool the agent doesn't book through must not
    // take away the one it does.
    [Fact]
    public async Task SetAgentAccessAsync_TakingAwayABookingToolTheAgentDoesntUse_ChangesNothing()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.CalCom;

        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant(), default);

        Assert.Empty(_orchestrator.Disconnected);
        Assert.Equal([ToolCatalog.BookingsSpecialist], _orchestrator.Specialists["agent-1"]);
        Assert.Equal(ToolCatalog.CalCom, _bookingTools.Tools[(Mine, "agent-1")]);
    }

    [Fact]
    public async Task GetAsync_WhenTheAgentChoseOneOfSeveralBookingTools_ShowsThatOne()
    {
        ToolConnection calCom = CalCom(Mine, pending: false);
        _repository.Connections.Add(calCom);
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.CalCom;

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Equal(calCom.Id, Assert.Single(tools.AgentAccess!).ConnectionId);
    }

    [Fact]
    public async Task GetAsync_WhenTheAgentsChosenToolIsNoLongerConnected_ShowsTheWorkspacesOnlyBookingTool()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.Calendly;

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Equal(_calendar.Id, Assert.Single(tools.AgentAccess!).ConnectionId);
    }

    [Fact]
    public async Task GetAsync_ReadsOnlyThisWorkspacesChoiceForTheAgent()
    {
        _repository.Connections.Add(CalCom(Mine, pending: false));
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];
        _bookingTools.Tools[(Theirs, "agent-1")] = ToolCatalog.CalCom;

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Empty(tools.AgentAccess!);
    }

    // The Tools page reads without naming an agent: who uses each booking tool comes from Parrot's own record, in one
    // query, so the page shows faces and ticks, and unticking someone is seen as a change.
    [Fact]
    public async Task GetAsync_WithoutAnAgent_ListsEveryAgentsBookingToolInThisWorkspaceOnly()
    {
        ToolConnection calCom = CalCom(Mine, pending: false);
        _repository.Connections.Add(calCom);
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.GoogleCalendar;
        _bookingTools.Tools[(Mine, "agent-2")] = ToolCatalog.CalCom;
        _bookingTools.Tools[(Theirs, "agent-3")] = ToolCatalog.GoogleCalendar;

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Equal(
            [("agent-1", _calendar.Id, "AskFirst"), ("agent-2", calCom.Id, "AskFirst")],
            tools.AgentAccess!.Select(access => (access.AgentId, access.ConnectionId, access.Mode)).OrderBy(access => access.AgentId));
        Assert.Empty(_orchestrator.CalledAs);
    }

    [Fact]
    public async Task GetAsync_WithoutAnAgent_LeavesOutAToolThatIsNotConnected()
    {
        _bookingTools.Tools[(Mine, "agent-1")] = ToolCatalog.Calendly;
        _bookingTools.Tools[(Mine, "agent-2")] = ToolCatalog.GoogleCalendar;
        _calendar.Status = ToolConnectionStatus.NeedsAttention;

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default);

        Assert.Empty(tools.AgentAccess!);
    }

    [Fact]
    public async Task GetAsync_WhenTheAgentHasNoBookings_ShowsNoBookingTool()
    {
        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Empty(tools.AgentAccess!);
    }

    [Fact]
    public async Task SetAgentAccessAsync_ForAnotherWorkspacesConnection_ThrowsTheSameNotFoundAsARandomIdAndChangesNothing()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().SetAgentAccessAsync(Mine, "agent-1", _theirCalendar.Id, Grant("create-events"), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().SetAgentAccessAsync(Mine, "agent-1", Guid.NewGuid(), Grant("create-events"), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal([ToolCatalog.BookingsSpecialist], _orchestrator.Specialists["agent-1"]);
        Assert.Empty(_orchestrator.Disconnected);
        Assert.Empty(_bookingTools.Tools);
    }

    // The AI service keeps agents under the workspace they were made in. Asking as the owner's user id named their
    // first workspace instead, so in any other workspace every agent read as "no record" (404).
    [Fact]
    public async Task SetAgentAccessAsync_InAnyWorkspace_AsksTheAiServiceAsThatWorkspace()
    {
        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant("create-events"), default);
        await Service().SetAgentAccessAsync(Mine, "agent-1", _calendar.Id, Grant(), default);

        Assert.NotEmpty(_orchestrator.CalledAs);
        Assert.All(_orchestrator.CalledAs, calledAs => Assert.Equal(Mine, calledAs));
    }

    [Fact]
    public async Task GetAsync_ForAnAgent_ReadsItsToolsAsThisWorkspace()
    {
        _orchestrator.Specialists["agent-1"] = [ToolCatalog.BookingsSpecialist];

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, default, "agent-1");

        Assert.Equal([Mine], _orchestrator.CalledAs);
        Assert.Equal(_calendar.Id, Assert.Single(tools.AgentAccess!).ConnectionId);
    }

    private static SetAgentAccessRequest Grant(params string[] actions) => new(actions, "AskFirst");

    private static ToolConnection CalCom(string workspace, bool pending) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.CalCom,
        Status = pending ? ToolConnectionStatus.SetupIncomplete : ToolConnectionStatus.Connected,
        AccountName = "owner@business.test",
        GrantedActions = ["check-availability", "create-bookings"],
        RefreshTokenEncrypted = "enc:refresh-1",
        Revision = 3,
        SettingsJson = new CalComConnectionSettings
        {
            Username = "ada-shop",
            EventTypes = [new() { Id = "101", Slug = "consultation", Name = "Consultation", BookingUrl = "https://cal.com/ada-shop/consultation", DurationMinutes = 30 }],
            Pending = pending,
        }.ToJson(),
    };

    private static ToolConnection Connection(string workspace) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.GoogleCalendar,
        Status = ToolConnectionStatus.Connected,
        AccountName = "calendar@example.test",
        GrantedActions = ["create-events"],
        RefreshTokenEncrypted = "enc:refresh-1",
        ConnectedAt = DateTime.UtcNow,
        Revision = 2,
    };

    private readonly Test.Parrot.Api.Tests.Audit.RecordingAuditTrail _audit = new();

    private WorkspaceToolsService Service() =>
        new(_repository, _bookingTools, _orchestrator, ToolConnectors.For(_settings, new CalendlySettings(), _calComSettings), new NullAppLogger<WorkspaceToolsService>(), _audit);
}
