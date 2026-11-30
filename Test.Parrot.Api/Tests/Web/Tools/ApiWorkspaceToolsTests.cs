using System.Net;
using System.Net.Http.Json;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.Tools;
using Parrot.Web.Services;

namespace Test.Parrot.Api.Tests.Web.Tools;

// Controlled contract responses only: what the Tools page sends to api/tools and how it reads the answers.
public sealed class ApiWorkspaceToolsTests
{
    private static readonly Guid ConnectionId = Guid.Parse("4b0c58a5-5f0e-4a43-9a4f-2f1c1f4f0c11");

    private static readonly object Snapshot = new
    {
        connections = new[]
        {
            new { id = ConnectionId, toolId = "google-calendar", accountName = "calendar@example.test", granted = new[] { "create-events" },
                  status = "NeedsAttention", connectedAt = "2026-11-20T10:00:00Z", revision = 3 },
        },
        canManage = true,
        connectable = new[] { "google-calendar" },
    };

    [Fact]
    public async Task ReadAsync_SendsTheSessionTokenAndReadsStatusesAndConnectable()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(Snapshot);

        WorkspaceToolsSnapshot snapshot = await store.ReadAsync();

        Assert.Equal(("/api/tools", "controlled-test-token"), (handler.Path, handler.Token));
        ToolConnection connection = Assert.Single(snapshot.Connections);
        Assert.Equal((ToolConnectionStatus.NeedsAttention, 3, "calendar@example.test"), (connection.Status, connection.Revision, connection.AccountName));
        Assert.Empty(snapshot.AgentAccess);
        Assert.True(snapshot.CanConnect("google-calendar"));
        Assert.False(snapshot.CanConnect("calendly"));
    }

    [Fact]
    public async Task DisconnectAsync_DeletesWithTheRevisionRead()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { });
        handler.Status = HttpStatusCode.NoContent;

        await store.DisconnectAsync(ConnectionId, 3);

        Assert.Equal((HttpMethod.Delete, $"/api/tools/connections/{ConnectionId}?expectedRevision=3"), (handler.Method, handler.Path));
    }

    [Fact]
    public async Task DisconnectAsync_WhenTheApiRefuses_CarriesItsMessageForTheWindow()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { errorCode = "CONFLICT", message = "This tool changed since you opened it. Close this window and try again." });
        handler.Status = HttpStatusCode.Conflict;

        ApiException error = await Assert.ThrowsAsync<ApiException>(() => store.DisconnectAsync(ConnectionId, 1));

        Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
        Assert.Equal("This tool changed since you opened it. Close this window and try again.", error.Message);
    }

    [Fact]
    public async Task SetAccessAsync_WhileToolsArePeopleOnly_FailsAndSendsNothing()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { });

        Assert.False(store.SupportsAgentAccess);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            store.SetAccessAsync(new ToolAgentAccess("agt_1", ConnectionId, ["create-events"], ToolActionMode.Automatic, 0)));
        Assert.Null(handler.Path);
    }

    [Fact]
    public async Task BeginAsync_BeforeSignInIsBuilt_FailsWithWordsTheWindowShowsAndSendsNothing()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { });

        HttpRequestException error = await Assert.ThrowsAnyAsync<HttpRequestException>(() => store.BeginAsync("google-calendar"));

        // Under 500, so the connect window shows these words rather than "check your connection".
        Assert.True((int)error.StatusCode! < 500);
        Assert.Equal(ApiWorkspaceTools.NotYet, error.Message);
        Assert.Null(handler.Path);
    }

    [Fact]
    public void CanConnect_WhenTheStoreListsNothing_OffersNoTool()
    {
        WorkspaceToolsSnapshot snapshot = new([], [], true);

        Assert.All(ToolCatalog.All, tool => Assert.False(snapshot.CanConnect(tool.Id)));
    }

    private static (ApiWorkspaceTools Store, ControlledHandler Handler) Store(object reply)
    {
        AuthState auth = new();
        auth.SetUser(new AuthResponse { Token = "controlled-test-token", UserId = "test-owner", WorkspaceId = "test-workspace", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        ControlledHandler handler = new(reply);
        return (new ApiWorkspaceTools(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") }, auth), handler);
    }

    private sealed class ControlledHandler(object reply) : HttpMessageHandler
    {
        public string? Path { get; private set; }

        public string? Body { get; private set; }

        public string? Token { get; private set; }

        public HttpMethod? Method { get; private set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.PathAndQuery;
            Method = request.Method;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Token = request.Headers.Authorization?.Parameter;
            return new HttpResponseMessage(Status) { Content = JsonContent.Create(reply) };
        }
    }
}
