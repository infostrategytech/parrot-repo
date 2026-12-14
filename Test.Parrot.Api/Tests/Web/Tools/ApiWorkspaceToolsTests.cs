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
    public async Task SetAccessAsync_PutsTheAgentActionsAndReturnsTheAccess()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { });
        handler.Status = System.Net.HttpStatusCode.OK;

        Assert.True(store.SupportsAgentAccess);
        ToolAgentAccess access = new("agt_1", ConnectionId, ["create-events"], ToolActionMode.AskFirst, 0);
        ToolAgentAccess result = await store.SetAccessAsync(access);

        Assert.Equal((HttpMethod.Put, $"/api/tools/agents/agt_1/{ConnectionId}"), (handler.Method, handler.Path));
        Assert.Contains("\"actions\":[\"create-events\"]", handler.Body);
        Assert.Contains("\"mode\":\"AskFirst\"", handler.Body);
        Assert.Equal(access, result);
    }

    [Fact]
    public async Task BeginAsync_PostsTheToolAndReadsGooglesSignInAddress()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(Setup(authorizationUrl: "https://accounts.google.com/o/oauth2/v2/auth?state=s", authorized: false));

        ToolSetup setup = await store.BeginAsync("google-calendar", ConnectionId, signInAgain: true);

        Assert.Equal((HttpMethod.Post, "/api/tools/setups"), (handler.Method, handler.Path));
        Assert.Contains("\"toolId\":\"google-calendar\"", handler.Body);
        Assert.Contains("\"signInAgain\":true", handler.Body);
        Assert.Equal(("https://accounts.google.com/o/oauth2/v2/auth?state=s", false), (setup.AuthorizationUrl, setup.Authorized));
    }

    [Fact]
    public async Task FinishSignInAsync_PassesOnGooglesAnswerWithTheSessionAndReadsTheResult()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { setupId = ConnectionId, result = "allowed" });

        ToolSignInResult result = await store.FinishSignInAsync("code-1", "sealed-state", null);

        Assert.Equal((HttpMethod.Post, "/api/tools/setups/complete", "controlled-test-token"), (handler.Method, handler.Path, handler.Token));
        Assert.Contains("\"code\":\"code-1\"", handler.Body);
        Assert.Contains("\"state\":\"sealed-state\"", handler.Body);
        Assert.Equal((ConnectionId, "allowed"), (result.SetupId, result.Result));
    }

    [Fact]
    public async Task CheckAuthorizationAsync_ReadsTheAccountAndTheMainCalendar()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(Setup(authorizationUrl: null, authorized: true));

        ToolSetup setup = await store.CheckAuthorizationAsync(ConnectionId);

        Assert.Equal((HttpMethod.Get, $"/api/tools/setups/{ConnectionId}"), (handler.Method, handler.Path));
        Assert.Equal(("owner@business.test", true, 4), (setup.AccountName, setup.Authorized, setup.ConnectionRevision));
        Assert.True(Assert.Single(setup.Resources).Main);
    }

    [Fact]
    public async Task ConfigureAsync_ForGoogleCalendar_SendsOnlyTheRevisionAndReadsTheConnection()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new
        {
            id = ConnectionId, toolId = "google-calendar", accountName = "owner@business.test", granted = new[] { "create-events" },
            status = "Connected", connectedAt = "2026-11-30T10:00:00Z", revision = 5,
        });

        ToolConnection connection = await store.ConfigureAsync(ConnectionId, new ConfigureToolRequest(null, 4));

        Assert.Equal((HttpMethod.Post, $"/api/tools/setups/{ConnectionId}/configure"), (handler.Method, handler.Path));
        Assert.Equal("{\"expectedRevision\":4}", handler.Body);
        Assert.Equal((ToolConnectionStatus.Connected, 5), (connection.Status, connection.Revision));
    }

    [Fact]
    public async Task ConfigureAsync_ForCalendly_SendsRevisionAndSelectedServiceUris()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new
        {
            id = ConnectionId, toolId = "calendly", accountName = "owner@business.test", granted = new[] { "check-availability", "create-bookings" },
            status = "Connected", connectedAt = "2026-11-30T10:00:00Z", revision = 5, booksInChat = true,
        });

        ToolSettings settings = new(Services: [new ToolResource("https://api.calendly.com/event_types/et1", "30 Minute Meeting")]);
        ToolConnection connection = await store.ConfigureAsync(ConnectionId, new ConfigureToolRequest(settings, 4));

        Assert.Contains("\"expectedRevision\":4", handler.Body);
        Assert.Contains("\"selectedServiceUris\":[\"https://api.calendly.com/event_types/et1\"]", handler.Body);
        Assert.Equal(ToolConnectionStatus.Connected, connection.Status);
    }

    [Fact]
    public async Task ReadAsync_ForCalendlyConnection_ParsesSettingsJsonIntoServices()
    {
        string settingsJson = """{"eventTypes":[{"uri":"https://api.calendly.com/event_types/et1","name":"30 Minute Meeting","durationMinutes":30,"hidden":false,"paid":false}],"booksInChat":true,"pending":false}""";
        (ApiWorkspaceTools store, _) = Store(new
        {
            connections = new[]
            {
                new { id = ConnectionId, toolId = "calendly", accountName = "owner@business.test", granted = new[] { "check-availability", "create-bookings" },
                      status = "Connected", connectedAt = "2026-11-20T10:00:00Z", revision = 2, booksInChat = true, settingsJson },
            },
            canManage = true,
            connectable = new[] { "calendly" },
        });

        WorkspaceToolsSnapshot snapshot = await store.ReadAsync();

        ToolConnection connection = Assert.Single(snapshot.Connections);
        Assert.Equal("calendly", connection.ToolId);
        Assert.True(connection.BooksInChat);
        ToolResource service = Assert.Single(connection.Settings!.Services!);
        Assert.Equal(("30 Minute Meeting", "30 min"), (service.Name, service.Detail));
    }

    [Fact]
    public async Task ReadAsync_ForCalComConnection_ParsesItsSavedServicesByCalComId()
    {
        // As the API stores it (CalComConnectionSettings), using Cal.com's id for each service.
        string settingsJson = """{"username":"ada-shop","timeZone":"Africa/Lagos","eventTypes":[{"id":"101","slug":"consultation","name":"Consultation","bookingUrl":"https://cal.com/ada-shop/consultation","durationMinutes":30,"hidden":false}],"pending":false}""";
        (ApiWorkspaceTools store, _) = Store(new
        {
            connections = new[]
            {
                new { id = ConnectionId, toolId = "cal-com", accountName = "owner@business.test", granted = new[] { "check-availability", "create-bookings" },
                      status = "Connected", connectedAt = "2026-12-14T10:00:00Z", revision = 2, booksInChat = false, settingsJson },
            },
            canManage = true,
            connectable = new[] { "cal-com" },
        });

        WorkspaceToolsSnapshot snapshot = await store.ReadAsync();

        ToolConnection connection = Assert.Single(snapshot.Connections);
        ToolResource service = Assert.Single(connection.Settings!.Services!);
        Assert.Equal(("101", "Consultation", "30 min"), (service.Id, service.Name, service.Detail));
        Assert.True(snapshot.CanConnect("cal-com"));
    }

    [Fact]
    public async Task ReadSheetAsync_ForAToolNotBuiltYet_FailsWithWordsTheWindowShowsAndSendsNothing()
    {
        (ApiWorkspaceTools store, ControlledHandler handler) = Store(new { });

        HttpRequestException error = await Assert.ThrowsAnyAsync<HttpRequestException>(() => store.ReadSheetAsync(Guid.NewGuid(), "sheet-1"));

        // Under 500, so the connect window shows these words rather than "check your connection".
        Assert.True((int)error.StatusCode! < 500);
        Assert.Equal(ApiWorkspaceTools.NotYet, error.Message);
        Assert.Null(handler.Path);
    }

    private static object Setup(string? authorizationUrl, bool authorized) => new
    {
        id = ConnectionId, connectionId = ConnectionId, toolId = "google-calendar", authorizationUrl, accountName = "owner@business.test", authorized,
        granted = new[] { "create-events" }, resources = new[] { new { id = "primary", name = "Main calendar", main = true } },
        expiresAt = "2026-11-30T10:15:00Z", connectionRevision = 4,
    };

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
