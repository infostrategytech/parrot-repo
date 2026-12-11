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
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Moq;
using Parrot.Api.Mcp;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Application.Models;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Test.Parrot.Api.Tests.Services.Tasks;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Mcp;

/// <summary>
/// The agent's task tools end to end: a real MCP client calls them over HTTP with the agent's service token, as Omni
/// does, and reads only the conversation's customer's tasks for the token's workspace.
/// </summary>
public sealed class TaskToolsMcpTests : IAsyncLifetime
{
    private const string Secret = "test-secret-that-is-long-enough-for-hmac-sha256-0123456789";
    private const string Workspace = "8f14e45f-ceea-467f-a0e6-2b9d1c7f3a21";
    private const string Other = "0b8e2c1d-5f3a-4e7b-9c2d-1a2b3c4d5e6f";
    private const string Customer = "2348012345678";

    private readonly FakeWorkTaskRepository _tasks = new();
    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly FakeConnectionDirectory _connections = new();
    private Guid _connection;
    private TaskService _service = null!;
    private WebApplication _app = null!;
    private Uri _endpoint = null!;

    public async Task InitializeAsync()
    {
        _workspaces.Seed(Workspace, "owner", name: "Ada's Bags");
        _workspaces.Seed(Other, "owner-2", name: "Someone else");
        _connection = _connections.Add(Workspace, MessagingPlatform.WhatsApp);
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        users.Setup(u => u.FindByIdAsync("owner")).ReturnsAsync(new ApplicationUser { Id = "owner", FirstName = "Ada", Email = "ada@example.com" });
        _service = new TaskService(_tasks, new FakeTaskQuestionRepository(_tasks), _workspaces, _team, TeamFixture.Access(_workspaces, _team, _connections), _connections, users.Object, TimeProvider.System);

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
        builder.Services.AddSingleton(_service);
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
    public async Task The_agent_sees_both_task_tools_with_their_arguments()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        IList<McpClientTool> tools = await client.ListToolsAsync();

        McpClientTool read = Assert.Single(tools, t => t.Name == "get_customer_tasks");
        McpClientTool note = Assert.Single(tools, t => t.Name == "add_task_note");
        Assert.Equal(["connection_id", "order_id", "sender"], Arguments(read));
        Assert.Equal(["agent_id", "agent_name", "connection_id", "note", "number", "sender"], Arguments(note));
        Assert.True(read.ProtocolTool.Annotations?.ReadOnlyHint);
    }

    [Fact]
    public async Task The_agent_reads_the_customers_order_with_what_to_say()
    {
        Guid orderId = Guid.NewGuid();
        TaskResponse order = await _service.RaiseAsync(Workspace, new RaiseTaskRequest("agt_kora", "Order", "Paid: 2 x Sand Tote", _connection, Customer,
            Address: "12 Admiralty Way, Lekki", Lines: [new WorkTaskLine("Sand Tote", 2, 18_500m), new WorkTaskLine("Delivery", 1, 2_500m, Charge: true)],
            DueAt: DateTime.UtcNow.AddHours(5), DueHasTime: true, AgentName: "Kora"), default,
            new WorkTaskPayment(WorkTaskPaymentState.Paid, 39_500m, "NGN", DateTime.UtcNow, "prt_abc", "txn_1", orderId));
        await _service.SetStateAsync(Workspace, "owner", null, order.Number, "OnItsWay", default);
        await _service.RaiseAsync(Workspace, new RaiseTaskRequest(null, "Order", "Someone else's", _connection, "2348099999999"), default);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult result = await client.CallToolAsync("get_customer_tasks", new Dictionary<string, object?> { ["connection_id"] = _connection, ["sender"] = Customer });

        Assert.NotEqual(true, result.IsError);
        JsonElement answer = JsonDocument.Parse(Text(result)).RootElement;
        JsonElement task = Assert.Single(answer.GetProperty("tasks").EnumerateArray());
        Assert.Equal(("order", "in_progress", false), (task.GetProperty("type").GetString(), task.GetProperty("phase").GetString(), task.GetProperty("is_late").GetBoolean()));
        Assert.Equal(("OnItsWay", "On its way"), (task.GetProperty("status").GetProperty("code").GetString(), task.GetProperty("status").GetProperty("label").GetString()));
        Assert.Contains("on its way to [address]", task.GetProperty("status").GetProperty("for_the_customer").GetString());
        Assert.Equal("12 Admiralty Way, Lekki", task.GetProperty("address").GetString());
        Assert.Equal(["Sand Tote"], task.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()));
        Assert.Equal(("paid", 39_500m), (task.GetProperty("payment").GetProperty("state").GetString(), task.GetProperty("payment").GetProperty("amount").GetDecimal()));
        Assert.Equal((orderId.ToString(), "prt_abc"), (task.GetProperty("order_id").GetString(), task.GetProperty("reference").GetString()));
        Assert.False(task.GetProperty("payment").TryGetProperty("order_id", out _));
        Assert.Contains("never guess", answer.GetProperty("for_the_agent").GetString());
        Assert.False(task.TryGetProperty("summary", out _));
        Assert.False(task.TryGetProperty("assignee", out _));

        CallToolResult byOrder = await client.CallToolAsync("get_customer_tasks", new Dictionary<string, object?> { ["connection_id"] = _connection, ["sender"] = Customer, ["order_id"] = "prt_abc" });
        Assert.Equal(order.Number, Assert.Single(JsonDocument.Parse(Text(byOrder)).RootElement.GetProperty("tasks").EnumerateArray()).GetProperty("number").GetInt32());

        CallToolResult unpaid = await client.CallToolAsync("get_customer_tasks", new Dictionary<string, object?> { ["connection_id"] = _connection, ["sender"] = Customer, ["order_id"] = Guid.NewGuid().ToString() });
        JsonElement none = JsonDocument.Parse(Text(unpaid)).RootElement;
        Assert.Empty(none.GetProperty("tasks").EnumerateArray());
        Assert.Contains("get_payment_status", none.GetProperty("for_the_agent").GetString());

        CallToolResult garbled = await client.CallToolAsync("get_customer_tasks", new Dictionary<string, object?> { ["connection_id"] = _connection, ["sender"] = Customer, ["order_id"] = "order 12" });
        Assert.True(garbled.IsError);
        Assert.Contains("isn't an order id", Text(garbled));
    }

    [Fact]
    public async Task The_agent_leaves_a_note_on_the_customers_own_task_only()
    {
        TaskResponse theirs = await _service.RaiseAsync(Workspace, new RaiseTaskRequest(null, "CallBack", "Call Kemi", _connection, Customer), default);
        TaskResponse someoneElses = await _service.RaiseAsync(Workspace, new RaiseTaskRequest(null, "CallBack", "Call Tunde", _connection, "2348099999999"), default);
        await using McpClient client = await ConnectAsync(Workspace);

        CallToolResult noted = await client.CallToolAsync("add_task_note", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer, ["number"] = theirs.Number, ["note"] = "Call after 3pm.", ["agent_name"] = "Kora",
        });
        CallToolResult refused = await client.CallToolAsync("add_task_note", new Dictionary<string, object?>
        {
            ["connection_id"] = _connection, ["sender"] = Customer, ["number"] = someoneElses.Number, ["note"] = "Hello",
        });

        Assert.NotEqual(true, noted.IsError);
        Assert.True(JsonDocument.Parse(Text(noted)).RootElement.GetProperty("noted").GetBoolean());
        WorkTaskEvent entry = _tasks.Rows.Single(t => t.Number == theirs.Number).History.Last();
        Assert.Equal((WorkTaskActions.Note, "Kora", "Call after 3pm."), (entry.Action, entry.Who, entry.Note));
        Assert.True(refused.IsError);
        Assert.Contains("isn't one of this customer's tasks", Text(refused));
        Assert.DoesNotContain(_tasks.Rows.Single(t => t.Number == someoneElses.Number).History, e => e.Action == WorkTaskActions.Note);
    }

    [Fact]
    public async Task Another_workspaces_token_sees_none_of_these_tasks()
    {
        await _service.RaiseAsync(Workspace, new RaiseTaskRequest(null, "Order", "Totes", _connection, Customer), default);
        await using McpClient client = await ConnectAsync(Other);

        CallToolResult result = await client.CallToolAsync("get_customer_tasks", new Dictionary<string, object?> { ["connection_id"] = _connection, ["sender"] = Customer });

        Assert.Empty(JsonDocument.Parse(Text(result)).RootElement.GetProperty("tasks").EnumerateArray());
    }

    [Fact]
    public async Task Without_the_agents_service_token_the_tools_are_closed()
    {
        using HttpClient http = new();
        HttpResponseMessage response = await http.PostAsync(_endpoint, new StringContent(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string[] Arguments(McpClientTool tool) =>
        [.. tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()];

    private async Task<McpClient> ConnectAsync(string workspace)
    {
        SigningCredentials credentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256);
        string token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new Claim("sub", workspace), new Claim(ServiceScopes.TenantClaim, workspace), new Claim(ServiceScopes.ScopeClaim, ServiceScopes.AgentService), new Claim(ServiceScopes.ServiceClaim, "omni")],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials));
        HttpClientTransportOptions options = new() { Endpoint = _endpoint, AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" } };
        return await McpClient.CreateAsync(new HttpClientTransport(options));
    }

    private static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
