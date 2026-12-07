using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Parrot.Api.Mcp;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Test.Parrot.Api.Tests.Services.Tools;

namespace Test.Parrot.Api.Tests.Mcp;

/// <summary>
/// The agent's scheduling tools end to end: a real MCP client calls them over HTTP with the agent's service
/// token, as Omni does. The workspace comes from the token; routes to Google Calendar or Calendly based on
/// what is connected; another workspace's token sees nothing.
/// </summary>
public sealed class SchedulingToolsMcpTests : IAsyncLifetime
{
    private const string Secret = "test-secret-that-is-long-enough-for-hmac-sha256-0123456789";
    private const string Workspace = "8f14e45f-ceea-467f-a0e6-2b9d1c7f3a21";
    private const string Other = "0b8e2c1d-5f3a-4e7b-9c2d-1a2b3c4d5e6f";
    private const string Customer = "2348012345678";
    private const string CalendlyEventTypeUri = "https://api.calendly.com/event_types/et1";

    private readonly FakeToolConnectionRepository _toolConnections = new();
    private readonly FakeCalendarEventRepository _events = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeNoteStore _notes = new();
    private readonly FakeGoogleCalendarClient _calendar = new();
    private readonly FakeCalendlyAccessTokens _calendlyTokens = new();
    private readonly FakeCalendlyClient _calendlyClient = new();
    private readonly FakeGoogleAccessTokens _tokens;
    private Guid _connection;
    private WebApplication _app = null!;
    private Uri _endpoint = null!;

    public SchedulingToolsMcpTests()
    {
        _tokens = new FakeGoogleAccessTokens(new FakeToolCredentialProtector());
    }

    public async Task InitializeAsync()
    {
        _connection = Guid.NewGuid();
        _connections.Channels[Workspace] = [_connection];

        CalendarEventService calendarService = new(
            _toolConnections, _events, _connections, _notes, _tokens, _calendar,
            TimeProvider.System, new NullAppLogger<CalendarEventService>());
        BookingLinkService bookingService = new(
            _toolConnections, _calendlyTokens, _calendlyClient, new NullAppLogger<BookingLinkService>());
        WorkspaceSchedulingProvider schedulingProvider = new(
            _toolConnections, new FakeAgentOrchestratorClient(), new NullAppLogger<WorkspaceSchedulingProvider>());

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
            };
        });
        builder.Services.AddServiceScopePolicy();
        builder.Services.AddSingleton(calendarService);
        builder.Services.AddSingleton(bookingService);
        builder.Services.AddSingleton<IAgentSchedulingProvider>(schedulingProvider);
        builder.Services.AddAgentTools();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapAgentTools();
        await _app.StartAsync();

        string address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _endpoint = new Uri(address + McpEndpoint.Path);
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task The_agent_sees_all_six_scheduling_tools_with_their_arguments()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        IList<McpClientTool> tools = await client.ListToolsAsync();

        McpClientTool status = Assert.Single(tools, t => t.Name == "get_calendar_status");
        McpClientTool eventTypes = Assert.Single(tools, t => t.Name == "get_calendly_event_types");
        McpClientTool bookingLink = Assert.Single(tools, t => t.Name == "create_booking_link");
        McpClientTool create = Assert.Single(tools, t => t.Name == "create_calendar_event");
        McpClientTool cancel = Assert.Single(tools, t => t.Name == "cancel_calendar_event");
        McpClientTool reschedule = Assert.Single(tools, t => t.Name == "reschedule_calendar_event");
        Assert.True(status.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(eventTypes.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(cancel.ProtocolTool.Annotations?.DestructiveHint);
        Assert.True(cancel.ProtocolTool.Annotations?.IdempotentHint);
        Assert.Equal(["event_type_uri"], Arguments(bookingLink));
        Assert.Equal(["agent_name", "connection_id", "duration_minutes", "notes", "request_id", "sender", "start_unix", "title"], Arguments(create));
        Assert.Equal(["agent_name", "event_id"], Arguments(cancel));
        Assert.Equal(["agent_name", "duration_minutes", "event_id", "new_start_unix"], Arguments(reschedule));
    }

    [Fact]
    public async Task Get_calendar_status_returns_not_connected_when_there_is_no_scheduling_tool()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_calendar_status", new Dictionary<string, object?>());

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("not_connected", Status(result));
    }

    [Fact]
    public async Task Get_calendar_status_returns_connected_with_google_calendar_provider()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_calendar_status", new Dictionary<string, object?>());

        Assert.Equal("connected", Status(result));
        Assert.Equal("google_calendar", Provider(result));
    }

    [Fact]
    public async Task Get_calendar_status_returns_connected_with_calendly_provider()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_calendar_status", new Dictionary<string, object?>());

        Assert.Equal("connected", Status(result));
        Assert.Equal("calendly", Provider(result));
    }

    [Fact]
    public async Task Get_calendar_status_returns_needs_attention_when_the_google_token_was_revoked()
    {
        ToolConnection connection = ConnectCalendar(Workspace);
        connection.Status = ToolConnectionStatus.NeedsAttention;
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_calendar_status", new Dictionary<string, object?>());

        Assert.Equal("needs_attention", Status(result));
    }

    [Fact]
    public async Task Get_calendly_event_types_returns_the_visible_event_types()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_calendly_event_types", new Dictionary<string, object?>());

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        JsonElement types = answer.GetProperty("event_types");
        Assert.Equal(1, types.GetArrayLength()); // only the visible one (et1 is visible, et2 is hidden in ConnectCalendly)
        Assert.Equal(CalendlyEventTypeUri, types[0].GetProperty("uri").GetString());
        Assert.Equal("30 Minute Meeting", types[0].GetProperty("name").GetString());
        Assert.Equal(30, types[0].GetProperty("duration_minutes").GetInt32());
    }

    [Fact]
    public async Task Create_booking_link_returns_the_booking_url_for_the_event_type()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_booking_link", new Dictionary<string, object?>
        {
            ["event_type_uri"] = CalendlyEventTypeUri,
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.Contains("calendly.com/d/link", answer.GetProperty("booking_url").GetString());
        Assert.Equal("30 Minute Meeting", answer.GetProperty("event_type_name").GetString());
        Assert.True(answer.GetProperty("is_one_time_link").GetBoolean());
        Assert.Single(_calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task Create_booking_link_for_an_unknown_event_type_is_an_error()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_booking_link", new Dictionary<string, object?>
        {
            ["event_type_uri"] = "https://api.calendly.com/event_types/unknown",
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task Create_calendar_event_adds_the_event_and_returns_a_link()
    {
        ConnectCalendar(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_calendar_event", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection,
            ["sender"] = Customer,
            ["title"] = "Appointment with Amaka",
            ["start_unix"] = startUnix,
            ["duration_minutes"] = 30,
            ["agent_name"] = "Kora",
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.Equal("Appointment with Amaka", answer.GetProperty("title").GetString());
        Assert.Equal(startUnix, answer.GetProperty("starts_at_unix").GetInt64());
        Assert.Contains("google.com/calendar", answer.GetProperty("link").GetString());
        Assert.Single(_events.Events);
        (string Owner, Guid Connection, string Sender, string Text, string AuthorName) note = Assert.Single(_notes.Added);
        Assert.Contains("Appointment with Amaka", note.Text);
        Assert.Equal("Kora", note.AuthorName);
    }

    [Fact]
    public async Task Create_calendar_event_with_the_same_request_id_does_not_duplicate_the_event()
    {
        ConnectCalendar(Workspace);
        string requestId = Guid.NewGuid().ToString();
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);
        Dictionary<string, object?> args = new()
        {
            ["connection_id"] = _connection, ["sender"] = Customer,
            ["title"] = "Appointment", ["start_unix"] = startUnix, ["request_id"] = requestId,
        };

        CallToolResult first = await client.CallToolAsync("create_calendar_event", args);
        CallToolResult second = await client.CallToolAsync("create_calendar_event", args);

        Assert.NotEqual(true, first.IsError);
        Assert.NotEqual(true, second.IsError);
        Assert.Single(_events.Events);
        Assert.Single(_calendar.Inserted);
    }

    [Fact]
    public async Task Create_calendar_event_for_a_conversation_not_in_the_workspace_is_an_error()
    {
        ConnectCalendar(Workspace);
        Guid foreignConnection = Guid.NewGuid();
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_calendar_event", new Dictionary<string, object?>
        {
            ["connection_id"] = foreignConnection, ["sender"] = Customer,
            ["title"] = "Appointment", ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task Create_calendar_event_when_not_connected_is_an_error()
    {
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_calendar_event", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer,
            ["title"] = "Appointment", ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Contains("Google Calendar", Text(result));
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task Another_workspaces_token_sees_not_connected_even_when_the_workspace_has_a_calendar()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult result = await client.CallToolAsync("get_calendar_status", new Dictionary<string, object?>());

        Assert.Equal("not_connected", Status(result));
    }

    [Fact]
    public async Task Cancel_calendar_event_removes_it_from_google_and_returns_cancelled_true()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["agent_name"] = "Kora",
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.True(answer.GetProperty("cancelled").GetBoolean());
        Assert.Single(_calendar.Deleted);
        Assert.NotNull(_events.Events.Single().CancelledAt);
        Assert.Equal(2, _notes.Added.Count); // create note + cancel note
    }

    [Fact]
    public async Task Cancel_calendar_event_called_twice_on_the_same_event_is_a_no_op_the_second_time()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);
        await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?> { ["event_id"] = eventId });

        CallToolResult second = await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?> { ["event_id"] = eventId });

        Assert.NotEqual(true, second.IsError);
        Assert.Single(_calendar.Deleted); // Google called only once
    }

    [Fact]
    public async Task Cancel_calendar_event_for_an_unknown_id_is_an_error()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?>
        {
            ["event_id"] = Guid.NewGuid(),
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendar.Deleted);
    }

    [Fact]
    public async Task Reschedule_calendar_event_updates_google_and_returns_the_new_times()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        long newStartUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(4)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("reschedule_calendar_event", new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["new_start_unix"] = newStartUnix,
            ["duration_minutes"] = 45,
            ["agent_name"] = "Kora",
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.Equal(eventId, answer.GetProperty("event_id").GetGuid());
        Assert.Equal(newStartUnix, answer.GetProperty("starts_at_unix").GetInt64());
        Assert.Single(_calendar.Updated);
        Assert.Equal(2, _notes.Added.Count); // create note + reschedule note
    }

    [Fact]
    public async Task Reschedule_calendar_event_after_cancellation_is_an_error()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);
        await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?> { ["event_id"] = eventId });
        long newStartUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(4)).ToUnixTimeSeconds();

        CallToolResult result = await client.CallToolAsync("reschedule_calendar_event", new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["new_start_unix"] = newStartUnix,
        });

        Assert.True(result.IsError);
        Assert.Contains("cancelled", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task Another_workspaces_token_cannot_cancel_or_reschedule_this_workspaces_events()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        long newStartUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(4)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult cancelResult = await client.CallToolAsync("cancel_calendar_event", new Dictionary<string, object?> { ["event_id"] = eventId });
        CallToolResult rescheduleResult = await client.CallToolAsync("reschedule_calendar_event", new Dictionary<string, object?>
        {
            ["event_id"] = eventId, ["new_start_unix"] = newStartUnix,
        });

        Assert.True(cancelResult.IsError);
        Assert.True(rescheduleResult.IsError);
        Assert.Contains("not found", Text(cancelResult), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not found", Text(rescheduleResult), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendar.Deleted);
        Assert.Empty(_calendar.Updated);
    }

    [Fact]
    public async Task Without_the_agents_service_token_the_tools_are_closed()
    {
        using HttpClient http = new();
        HttpResponseMessage response = await http.PostAsync(_endpoint, new StringContent(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Books a Google Calendar event and returns its id. Requires the calendar to be connected first.
    private async Task<Guid> BookEvent()
    {
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        McpClient client = await ConnectAsync(Workspace);
        await using (client)
        {
            CallToolResult result = await client.CallToolAsync("create_calendar_event", new Dictionary<string, object?>
            {
                ["connection_id"] = _connection,
                ["sender"] = Customer,
                ["title"] = "Appointment with Amaka",
                ["start_unix"] = startUnix,
            });
            return JsonDocument.Parse(Text(result)).RootElement.GetProperty("event_id").GetGuid();
        }
    }

    private ToolConnection ConnectCalendar(string workspaceId)
    {
        ToolConnection connection = new()
        {
            WorkspaceId = workspaceId,
            ToolId = ToolCatalog.GoogleCalendar,
            Status = ToolConnectionStatus.Connected,
            AccountName = "calendar@example.test",
            GrantedActions = ["create-events"],
            RefreshTokenEncrypted = "enc:refresh-token",
            ConnectedAt = DateTime.UtcNow,
            Revision = 1,
        };
        _toolConnections.Connections.Add(connection);
        return connection;
    }

    private ToolConnection ConnectCalendly(string workspaceId)
    {
        CalendlyConnectionSettings settings = new()
        {
            UserUri = "https://api.calendly.com/users/test",
            Pending = false,
            BooksInChat = false,
            EventTypes =
            [
                new CalendlyStoredEventType
                {
                    Uri = CalendlyEventTypeUri,
                    Name = "30 Minute Meeting",
                    SchedulingUrl = "https://calendly.com/owner/30min",
                    DurationMinutes = 30,
                    Active = true,
                    Hidden = false,
                    Paid = false,
                },
                new CalendlyStoredEventType
                {
                    Uri = "https://api.calendly.com/event_types/et2",
                    Name = "60 Minute Meeting",
                    SchedulingUrl = "https://calendly.com/owner/60min",
                    DurationMinutes = 60,
                    Active = true,
                    Hidden = true, // hidden: should be excluded from get_calendly_event_types
                    Paid = false,
                },
            ],
        };
        ToolConnection connection = new()
        {
            WorkspaceId = workspaceId,
            ToolId = ToolCatalog.Calendly,
            Status = ToolConnectionStatus.Connected,
            AccountName = "calendly@example.test",
            GrantedActions = ["check-availability", "create-bookings"],
            RefreshTokenEncrypted = "enc:calendly-refresh",
            SettingsJson = settings.ToJson(),
            ConnectedAt = DateTime.UtcNow,
            Revision = 1,
        };
        _toolConnections.Connections.Add(connection);
        return connection;
    }

    private static string[] Arguments(McpClientTool tool) =>
        [.. tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()];

    private static string Status(CallToolResult result) =>
        JsonDocument.Parse(Text(result)).RootElement.GetProperty("status").GetString()!;

    private static string Provider(CallToolResult result) =>
        JsonDocument.Parse(Text(result)).RootElement.GetProperty("provider").GetString()!;

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private async Task<McpClient> ConnectAsync(string workspace)
    {
        SigningCredentials credentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256);
        string token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims:
            [
                new Claim("sub", workspace),
                new Claim(ServiceScopes.TenantClaim, workspace),
                new Claim(ServiceScopes.ScopeClaim, ServiceScopes.AgentService),
                new Claim(ServiceScopes.ServiceClaim, "omni"),
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials));
        HttpClientTransportOptions options = new() { Endpoint = _endpoint, AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" } };
        return await McpClient.CreateAsync(new HttpClientTransport(options));
    }
}
