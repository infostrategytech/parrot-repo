using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

// The rules of a workspace's tools: another workspace's connection answers exactly like a missing one, a disconnect
// made from an old screen is refused, and disconnecting ends Parrot's access at Google.
public sealed class WorkspaceToolsServiceTests
{
    private const string Mine = "ws-mine";
    private const string Theirs = "ws-theirs";

    private readonly FakeToolConnectionRepository _repository = new();
    private readonly FakeGoogleOAuthClient _google = new();
    private readonly GoogleCalendarSettings _settings = new();
    private readonly ToolConnection _calendar = Connection(Mine);
    private readonly ToolConnection _theirCalendar = Connection(Theirs);

    public WorkspaceToolsServiceTests() => _repository.Connections.AddRange([_calendar, _theirCalendar]);

    [Fact]
    public async Task GetAsync_ReturnsOnlyThisWorkspacesConnectionsWithoutTheirTokens()
    {
        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, canManage: true, default);

        ToolConnectionResponse connection = Assert.Single(tools.Connections);
        Assert.Equal((_calendar.Id, "calendar@example.test", 2), (connection.Id, connection.AccountName, connection.Revision));
        Assert.DoesNotContain(typeof(ToolConnectionResponse).GetProperties(), property => property.Name.Contains("Token", StringComparison.Ordinal));
        Assert.True(tools.CanManage);
    }

    [Fact]
    public async Task GetAsync_WhenGoogleIsNotSetUp_ListsNoToolAsConnectable()
    {
        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, canManage: true, default);

        Assert.Empty(tools.Connectable);
    }

    [Fact]
    public async Task GetAsync_WhenGoogleIsSetUp_ListsGoogleCalendarAsConnectable()
    {
        _settings.Enabled = true;
        _settings.WebBaseUrl = "https://app.example.test";
        _settings.ClientId = "123-abc.apps.googleusercontent.com";
        _settings.ClientSecret = "controlled-secret";

        WorkspaceToolsResponse tools = await Service().GetAsync(Mine, canManage: true, default);

        Assert.Equal([ToolCatalog.GoogleCalendar], tools.Connectable);
    }

    [Fact]
    public async Task DisconnectAsync_WithTheRevisionRead_RemovesTheConnectionAndRevokesItsToken()
    {
        await Service().DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision, default);

        Assert.Equal([_theirCalendar], _repository.Connections);
        Assert.Equal(["refresh-1"], _google.Revoked);
    }

    [Fact]
    public async Task DisconnectAsync_WhenGoogleWontRevoke_StillDisconnects()
    {
        _google.RevokeFails = true;

        await Service().DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision, default);

        Assert.DoesNotContain(_calendar, _repository.Connections);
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
        Assert.Empty(_google.Revoked);
    }

    [Fact]
    public async Task DisconnectAsync_WhenRevisionIsStale_ThrowsConflictKeepsTheConnectionAndRevokesNothing()
    {
        ConflictException error = await Assert.ThrowsAsync<ConflictException>(() =>
            Service().DisconnectAsync(Mine, "owner", _calendar.Id, _calendar.Revision - 1, default));

        Assert.Equal(WorkspaceToolsService.ConnectionChanged, error.Message);
        Assert.Contains(_calendar, _repository.Connections);
        Assert.Empty(_google.Revoked);
    }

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

    private WorkspaceToolsService Service() =>
        new(_repository, new FakeToolCredentialProtector(), _google, Options.Create(_settings), new NullAppLogger<WorkspaceToolsService>());
}
