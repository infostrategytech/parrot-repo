using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// The rules of a workspace's tools: another workspace's connection answers exactly like a missing one, and a
// disconnect made from an old screen is refused.
public sealed class WorkspaceToolsServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly WorkspaceToolsService _service;
    private readonly ToolConnection _calendar = Connection(Mine);
    private readonly ToolConnection _theirCalendar = Connection(Theirs);

    public WorkspaceToolsServiceTests()
    {
        _service = new WorkspaceToolsService(_repository, new NullAppLogger<WorkspaceToolsService>());
        _repository.Connections.AddRange([_calendar, _theirCalendar]);
    }

    [Fact]
    public async Task GetAsync_ReturnsOnlyThisWorkspacesConnections()
    {
        WorkspaceToolsResponse tools = await _service.GetAsync(Mine, canManage: true, default);

        ToolConnectionResponse connection = Assert.Single(tools.Connections);
        Assert.Equal((_calendar.Id, "calendar@example.test", 2), (connection.Id, connection.AccountName, connection.Revision));
        Assert.True(tools.CanManage);
    }

    [Fact]
    public async Task GetAsync_BeforeAnySignInIsBuilt_ListsNoToolAsConnectable()
    {
        WorkspaceToolsResponse tools = await _service.GetAsync(Mine, canManage: true, default);

        Assert.Empty(tools.Connectable);
    }

    [Fact]
    public async Task DisconnectAsync_WithTheRevisionRead_RemovesTheConnection()
    {
        await _service.DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision, default);

        Assert.Equal([_theirCalendar], _repository.Connections);
    }

    [Fact]
    public async Task DisconnectAsync_WhenConnectionIsAnotherWorkspaces_ThrowsTheSameNotFoundAsARandomIdAndKeepsIt()
    {
        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.DisconnectAsync(Mine, "owner", _theirCalendar.Id, _theirCalendar.Revision, default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.DisconnectAsync(Mine, "owner", Guid.NewGuid(), 1, default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(WorkspaceToolsService.ConnectionNotFound, foreign.Message);
        Assert.Contains(_theirCalendar, _repository.Connections);
    }

    [Fact]
    public async Task DisconnectAsync_WhenRevisionIsStale_ThrowsConflictAndKeepsTheConnection()
    {
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() =>
            _service.DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision - 1, default));

        Assert.Equal(WorkspaceToolsService.ConnectionChanged, error.Message);
        Assert.Contains(_calendar, _repository.Connections);
    }

    private static ToolConnection Connection(string workspace) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.GoogleCalendar,
        Status = ToolConnectionStatus.Connected,
        AccountName = "calendar@example.test",
        GrantedActions = ["create-events"],
        ConnectedAt = DateTime.UtcNow,
        Revision = 2,
    };
}
