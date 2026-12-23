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
/// token, as Omni does. The workspace comes from the token; routes to the right provider based on what is
/// connected; another workspace's token sees nothing.
/// </summary>
public sealed partial class SchedulingToolsMcpTests : IAsyncLifetime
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
    private readonly FakeAgentBookingToolRepository _bookingTools = new();
    private readonly FakeCalComClient _calCom = new();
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
            _toolConnections, _events, new BookingJournal(_events, _connections, _notes, new NullAppLogger<BookingJournal>()), _tokens, _calendar,
            TimeProvider.System, new NullAppLogger<CalendarEventService>());
        BookingLinkService bookingService = new(
            _toolConnections, _calendlyTokens, _calendlyClient, new NullAppLogger<BookingLinkService>());
        CalComBookingService calComService = new(
            _toolConnections, _events, new BookingJournal(_events, _connections, _notes, new NullAppLogger<BookingJournal>()), new FakeCalComAccessTokens(), _calCom,
            TimeProvider.System, new NullAppLogger<CalComBookingService>());
        WorkspaceSchedulingProvider schedulingProvider = new(
            _toolConnections, _bookingTools, new NullAppLogger<WorkspaceSchedulingProvider>());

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
        builder.Services.AddSingleton(new SchedulingService([calendarService, bookingService, calComService], schedulingProvider, _events));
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
    public async Task The_agent_sees_all_seven_scheduling_tools_with_their_arguments()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        IList<McpClientTool> tools = await client.ListToolsAsync();

        McpClientTool status = Assert.Single(tools, t => t.Name == "get_scheduling_status");
        McpClientTool bookingOptions = Assert.Single(tools, t => t.Name == "get_booking_options");
        McpClientTool schedulingLink = Assert.Single(tools, t => t.Name == "create_scheduling_link");
        McpClientTool availability = Assert.Single(tools, t => t.Name == "check_availability");
        McpClientTool create = Assert.Single(tools, t => t.Name == "create_appointment");
        McpClientTool cancel = Assert.Single(tools, t => t.Name == "cancel_appointment");
        McpClientTool reschedule = Assert.Single(tools, t => t.Name == "reschedule_appointment");
        Assert.True(status.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(bookingOptions.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(availability.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(cancel.ProtocolTool.Annotations?.DestructiveHint);
        Assert.True(cancel.ProtocolTool.Annotations?.IdempotentHint);
        Assert.Equal(["option_uri"], Arguments(schedulingLink));
        Assert.Equal(["duration_minutes", "option_uri", "start_unix"], Arguments(availability));
        Assert.Equal(
            ["agent_name", "connection_id", "customer_email", "customer_name", "customer_phone", "customer_time_zone", "duration_minutes", "notes", "option_uri", "product_id", "request_id", "sender", "start_unix", "title"],
            Arguments(create));
        Assert.Equal(["agent_name", "event_id"], Arguments(cancel));
        Assert.Equal(["agent_name", "duration_minutes", "event_id", "new_start_unix"], Arguments(reschedule));
    }

    [Fact]
    public async Task Get_scheduling_status_returns_not_connected_when_there_is_no_scheduling_tool()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.NotEqual(true, result.IsError);
        Assert.Equal("not_connected", Status(result));
    }

    [Fact]
    public async Task Get_scheduling_status_returns_connected_with_direct_booking_type_for_calendar()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("connected", Status(result));
        Assert.Equal("direct", BookingType(result));
        // Default: overlap guard is on, so allow_overlapping_appointments is false.
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.False(answer.GetProperty("allow_overlapping_appointments").GetBoolean());
    }

    [Fact]
    public async Task Get_scheduling_status_exposes_allow_overlapping_appointments_when_turned_on()
    {
        ToolConnection connection = ConnectCalendar(Workspace);
        connection.SettingsJson = new GoogleCalendarConnectionSettings { AllowDoubleBooking = true }.ToJson();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("connected", Status(result));
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.True(answer.GetProperty("allow_overlapping_appointments").GetBoolean());
    }

    [Fact]
    public async Task Get_scheduling_status_returns_connected_with_link_booking_type_for_link_provider()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("connected", Status(result));
        Assert.Equal("link", BookingType(result));
    }

    [Fact]
    public async Task Get_scheduling_status_returns_needs_attention_when_the_token_was_revoked()
    {
        ToolConnection connection = ConnectCalendar(Workspace);
        connection.Status = ToolConnectionStatus.NeedsAttention;
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("needs_attention", Status(result));
    }

    [Fact]
    public async Task Get_booking_options_returns_the_visible_options()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_booking_options", new Dictionary<string, object?>());

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        JsonElement options = answer.GetProperty("booking_options");
        Assert.Equal(1, options.GetArrayLength()); // only the visible one (et1 is visible, et2 is hidden in ConnectCalendly)
        Assert.Equal(CalendlyEventTypeUri, options[0].GetProperty("uri").GetString());
        Assert.Equal("30 Minute Meeting", options[0].GetProperty("name").GetString());
        Assert.Equal(30, options[0].GetProperty("duration_minutes").GetInt32());
    }

    [Fact]
    public async Task Create_scheduling_link_returns_the_booking_url_for_the_option()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?>
        {
            ["option_uri"] = CalendlyEventTypeUri,
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.Contains("calendly.com/d/link", answer.GetProperty("booking_url").GetString());
        Assert.Equal("30 Minute Meeting", answer.GetProperty("option_name").GetString());
        Assert.True(answer.GetProperty("is_one_time_link").GetBoolean());
        Assert.Single(_calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task Create_scheduling_link_for_an_unknown_option_is_an_error()
    {
        ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?>
        {
            ["option_uri"] = "https://api.calendly.com/event_types/unknown",
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task Get_scheduling_status_returns_direct_booking_with_options_required_for_cal_com()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal(("connected", "direct"), (Status(result), BookingType(result)));
        Assert.True(JsonDocument.Parse(Text(result)).RootElement.GetProperty("booking_options_required").GetBoolean());
    }

    [Fact]
    public async Task Cal_com_books_checks_moves_and_cancels_through_the_same_tools()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        long start = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds() / 3600 * 3600;
        _calCom.FreeStarts.Add(DateTime.UnixEpoch.AddSeconds(start));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult free = await client.CallToolAsync("check_availability", new Dictionary<string, object?> { ["start_unix"] = start, ["option_uri"] = "101" });
        CallToolResult booked = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer, ["title"] = "Consultation with Amaka", ["start_unix"] = start,
            ["option_uri"] = "101", ["customer_name"] = "Amaka Obi", ["customer_phone"] = "+2348012345678",
        });
        string eventId = JsonDocument.Parse(Text(booked)).RootElement.GetProperty("event_id").GetString()!;
        CallToolResult moved = await client.CallToolAsync("reschedule_appointment", new Dictionary<string, object?> { ["event_id"] = eventId, ["new_start_unix"] = start + 86400 });
        CallToolResult cancelled = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = eventId });

        Assert.True(JsonDocument.Parse(Text(free)).RootElement.GetProperty("available").GetBoolean());
        Assert.Equal("https://app.cal.com/booking/uid-1", JsonDocument.Parse(Text(booked)).RootElement.GetProperty("link").GetString());
        Assert.Equal(start + 86400, JsonDocument.Parse(Text(moved)).RootElement.GetProperty("starts_at_unix").GetInt64());
        Assert.NotEqual(true, cancelled.IsError);
        Assert.Equal(["slots", "create", "reschedule", "cancel"], _calCom.Calls);
        Assert.Empty(_calendar.Inserted);
    }

    [Fact]
    public async Task Cal_com_create_appointment_without_an_option_tells_the_agent_to_choose_one()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer, ["title"] = "Visit", ["start_unix"] = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds(),
        });

        Assert.True(result.IsError);
        Assert.Contains(CalComBookingService.ChooseOption, Text(result));
        Assert.Empty(_calCom.Calls);
    }

    [Fact]
    public async Task Cancelling_another_workspaces_cal_com_booking_reads_like_a_random_id()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Other));
        Guid theirs = Guid.NewGuid();
        _events.Events.Add(new CalendarEvent
        {
            Id = theirs, WorkspaceId = Other, ToolId = ToolCatalog.CalCom, ExternalId = "uid-theirs", CustomerSender = Customer, Title = "Visit", TimeZone = "UTC",
        });
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult foreign = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = theirs });
        CallToolResult random = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = Guid.NewGuid() });

        Assert.True(foreign.IsError);
        Assert.Equal(Text(random), Text(foreign));
        Assert.Empty(_calCom.Calls);
        Assert.Null(_events.Events[0].CancelledAt);
    }

    [Fact]
    public async Task Get_scheduling_status_returns_needs_attention_for_a_cal_com_that_stopped_working()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace, ToolConnectionStatus.NeedsAttention));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("needs_attention", Status(result));
    }

    [Fact]
    public async Task Cal_com_booking_options_and_link_come_from_the_services_the_owner_chose()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult options = await client.CallToolAsync("get_booking_options", new Dictionary<string, object?>());
        CallToolResult link = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = "101" });

        JsonElement option = Assert.Single(JsonDocument.Parse(Text(options)).RootElement.GetProperty("booking_options").EnumerateArray());
        Assert.Equal(("101", "Consultation", 30), (option.GetProperty("uri").GetString(), option.GetProperty("name").GetString(), option.GetProperty("duration_minutes").GetInt32()));
        JsonElement answer = JsonDocument.Parse(Text(link)).RootElement;
        Assert.Equal("https://cal.com/ada-shop/consultation", answer.GetProperty("booking_url").GetString());
        Assert.False(answer.GetProperty("is_one_time_link").GetBoolean());
    }

    [Fact]
    public async Task Cal_com_link_for_a_hidden_or_unknown_service_is_an_error()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult hidden = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = "102" });
        CallToolResult unknown = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = "999" });

        Assert.True(hidden.IsError);
        Assert.True(unknown.IsError);
        Assert.Equal(Text(unknown), Text(hidden));
    }

    [Fact]
    public async Task With_calendly_and_cal_com_connected_an_agent_offers_only_its_own_tools_options()
    {
        ConnectCalendly(Workspace);
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        _bookingTools.Tools[(Workspace, "agent-cal")] = ToolCatalog.CalCom;
        await using McpClient client = await ConnectAsync(Workspace, "agent-cal");

        CallToolResult options = await client.CallToolAsync("get_booking_options", new Dictionary<string, object?>());
        CallToolResult calendlyLink = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = CalendlyEventTypeUri });

        Assert.Equal("101", Assert.Single(JsonDocument.Parse(Text(options)).RootElement.GetProperty("booking_options").EnumerateArray()).GetProperty("uri").GetString());
        Assert.True(calendlyLink.IsError);
        Assert.Empty(_calendlyClient.LinksCreated);
    }

    [Theory]
    [InlineData("agent-google")] // its own tool books directly, so it has no booking options
    [InlineData("agent-without-tools")] // no tool of its own while the workspace has several
    [InlineData(null)] // no agent in the token while the workspace has several
    public async Task An_agent_gets_booking_options_and_links_only_from_its_own_booking_tool(string? agentId)
    {
        ConnectCalendar(Workspace);
        ConnectCalendly(Workspace);
        _bookingTools.Tools[(Workspace, "agent-google")] = ToolCatalog.GoogleCalendar;
        await using McpClient client = await ConnectAsync(Workspace, agentId);

        CallToolResult options = await client.CallToolAsync("get_booking_options", new Dictionary<string, object?>());
        CallToolResult link = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = CalendlyEventTypeUri });

        Assert.True(options.IsError);
        Assert.True(link.IsError);
        Assert.Empty(_calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task An_agent_using_calendly_still_gets_its_options_and_links_when_several_tools_are_connected()
    {
        ConnectCalendar(Workspace);
        ConnectCalendly(Workspace);
        _bookingTools.Tools[(Workspace, "agent-calendly")] = ToolCatalog.Calendly;
        await using McpClient client = await ConnectAsync(Workspace, "agent-calendly");

        CallToolResult options = await client.CallToolAsync("get_booking_options", new Dictionary<string, object?>());
        CallToolResult link = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = CalendlyEventTypeUri });

        Assert.NotEqual(true, options.IsError);
        Assert.NotEqual(true, link.IsError);
        Assert.Equal([CalendlyEventTypeUri], _calendlyClient.LinksCreated);
    }

    [Fact]
    public async Task With_several_booking_tools_and_none_of_its_own_an_agent_is_not_connected()
    {
        ConnectCalendar(Workspace);
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Workspace, "agent-without-tools");

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("not_connected", Status(result));
    }

    [Fact]
    public async Task Another_workspaces_token_sees_no_cal_com_options()
    {
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult status = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());
        CallToolResult link = await client.CallToolAsync("create_scheduling_link", new Dictionary<string, object?> { ["option_uri"] = "101" });

        Assert.Equal("not_connected", Status(status));
        Assert.True(link.IsError);
    }

    [Fact]
    public async Task Create_appointment_adds_the_event_and_returns_a_link()
    {
        ConnectCalendar(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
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
    public async Task Create_appointment_with_the_same_request_id_does_not_duplicate_the_event()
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

        CallToolResult first = await client.CallToolAsync("create_appointment", args);
        CallToolResult second = await client.CallToolAsync("create_appointment", args);

        Assert.NotEqual(true, first.IsError);
        Assert.NotEqual(true, second.IsError);
        Assert.Single(_events.Events);
        Assert.Single(_calendar.Inserted);
    }

    [Fact]
    public async Task Create_appointment_for_a_conversation_not_in_the_workspace_is_an_error()
    {
        ConnectCalendar(Workspace);
        Guid foreignConnection = Guid.NewGuid();
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
        {
            ["connection_id"] = foreignConnection, ["sender"] = Customer,
            ["title"] = "Appointment", ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task Create_appointment_when_not_connected_is_an_error()
    {
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer,
            ["title"] = "Appointment", ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Empty(_events.Events);
    }

    [Fact]
    public async Task Another_workspaces_token_sees_not_connected_even_when_the_workspace_has_a_scheduling_tool()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult result = await client.CallToolAsync("get_scheduling_status", new Dictionary<string, object?>());

        Assert.Equal("not_connected", Status(result));
    }

    [Fact]
    public async Task Cancel_appointment_removes_it_and_returns_cancelled_true()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?>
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
    public async Task Cancel_appointment_called_twice_on_the_same_event_is_a_no_op_the_second_time()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);
        await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = eventId });

        CallToolResult second = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = eventId });

        Assert.NotEqual(true, second.IsError);
        Assert.Single(_calendar.Deleted); // calendar service called only once
    }

    [Fact]
    public async Task Cancel_appointment_for_an_unknown_id_is_an_error()
    {
        ConnectCalendar(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?>
        {
            ["event_id"] = Guid.NewGuid(),
        });

        Assert.True(result.IsError);
        Assert.Contains("not found", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_calendar.Deleted);
    }

    [Fact]
    public async Task Reschedule_appointment_updates_the_calendar_and_returns_the_new_times()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        long newStartUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(4)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("reschedule_appointment", new Dictionary<string, object?>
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
    public async Task Reschedule_appointment_after_cancellation_is_an_error()
    {
        ConnectCalendar(Workspace);
        Guid eventId = await BookEvent();
        await using McpClient client = await ConnectAsync(Workspace);
        await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = eventId });
        long newStartUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(4)).ToUnixTimeSeconds();

        CallToolResult result = await client.CallToolAsync("reschedule_appointment", new Dictionary<string, object?>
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

        CallToolResult cancelResult = await client.CallToolAsync("cancel_appointment", new Dictionary<string, object?> { ["event_id"] = eventId });
        CallToolResult rescheduleResult = await client.CallToolAsync("reschedule_appointment", new Dictionary<string, object?>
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

    [Fact]
    public async Task Check_availability_returns_available_true_when_the_slot_is_free()
    {
        ConnectCalendar(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("check_availability", new Dictionary<string, object?>
        {
            ["start_unix"] = startUnix,
            ["duration_minutes"] = 60,
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.True(answer.GetProperty("available").GetBoolean());
        Assert.Equal(0, answer.GetProperty("conflicts").GetArrayLength());
        Assert.Equal(1, _calendar.BusyCalls);
    }

    [Fact]
    public async Task Check_availability_returns_available_false_with_conflicts_when_the_slot_is_busy()
    {
        ConnectCalendar(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        DateTime fromUtc = DateTime.UnixEpoch.AddSeconds(startUnix);
        _calendar.BusyPeriods.Add((fromUtc, fromUtc.AddMinutes(60)));
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("check_availability", new Dictionary<string, object?>
        {
            ["start_unix"] = startUnix,
            ["duration_minutes"] = 60,
        });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        Assert.False(answer.GetProperty("available").GetBoolean());
        JsonElement conflicts = answer.GetProperty("conflicts");
        Assert.Equal(1, conflicts.GetArrayLength());
        Assert.Equal(startUnix, conflicts[0].GetProperty("starts_at_unix").GetInt64());
    }

    [Fact]
    public async Task Check_availability_when_provider_is_link_based_is_an_error()
    {
        ConnectCalendly(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("check_availability", new Dictionary<string, object?>
        {
            ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Contains("direct", Text(result), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    [Fact]
    public async Task Check_availability_when_no_scheduling_tool_connected_is_an_error()
    {
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("check_availability", new Dictionary<string, object?>
        {
            ["start_unix"] = startUnix,
        });

        Assert.True(result.IsError);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    [Fact]
    public async Task Another_workspaces_token_cannot_check_this_workspaces_availability()
    {
        ConnectCalendar(Workspace);
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult result = await client.CallToolAsync("check_availability", new Dictionary<string, object?>
        {
            ["start_unix"] = startUnix,
        });

        // Other workspace has no calendar connected, so it gets "not connected", not the workspace's data.
        Assert.True(result.IsError);
        Assert.Equal(0, _calendar.BusyCalls);
    }

    // Books an appointment and returns its id. Requires the calendar to be connected first.
    private async Task<Guid> BookEvent()
    {
        long startUnix = new DateTimeOffset(DateTime.UtcNow.AddHours(2)).ToUnixTimeSeconds();
        McpClient client = await ConnectAsync(Workspace);
        await using (client)
        {
            CallToolResult result = await client.CallToolAsync("create_appointment", new Dictionary<string, object?>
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
                    Hidden = true, // hidden: should be excluded from get_booking_options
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

    private static string BookingType(CallToolResult result) =>
        JsonDocument.Parse(Text(result)).RootElement.GetProperty("booking_type").GetString()!;

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private async Task<McpClient> ConnectAsync(string workspace, string? agentId = null)
    {
        SigningCredentials credentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256);
        List<Claim> claims =
        [
            new Claim("sub", workspace),
            new Claim(ServiceScopes.TenantClaim, workspace),
            new Claim(ServiceScopes.ScopeClaim, ServiceScopes.AgentService),
            new Claim(ServiceScopes.ServiceClaim, "omni"),
        ];
        if (agentId is not null) claims.Add(new Claim(ServiceScopes.AgentIdClaim, agentId));
        string token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials));
        HttpClientTransportOptions options = new() { Endpoint = _endpoint, AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" } };
        return await McpClient.CreateAsync(new HttpClientTransport(options));
    }
}
