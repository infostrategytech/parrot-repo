using System.Text.Json;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Application.Agents;
using Parrot.Application.Contracts.AgentTests;
using Parrot.Application.Conversations;
using Parrot.Application.Integrations;
using Parrot.Application.Logging;
using Parrot.Application.Messaging;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Payments;

namespace Test.Parrot.Api.Tests.Services.Agents;

// "Test as a customer" for one agent: the owner's message goes to the AI service on the persisted topic, marked as a
// test, and only for an agent of their own workspace.
public sealed class AgentTestServiceTests
{
    private const string Workspace = "ws-blue-shop";
    private const string Tenant = "acct-ada";
    private const string Me = "user-ada";
    private const string Tobi = "agt_tobi";

    private readonly Mock<IAgentOrchestratorClient> _orchestrator = new();
    private readonly Mock<IMessageBus> _bus = new();
    private readonly TestClock _clock = new();
    private readonly List<(string Topic, string? Key, AgentTestMessagePersisted Message)> _published = [];

    public AgentTestServiceTests()
    {
        _orchestrator.Setup(o => o.ListAgentsAsync(Workspace, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ConversationAgentRef(Tobi, "Tobi"), new ConversationAgentRef("agt_nia", "Nia")]);
        _bus.Setup(b => b.PublishAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<AgentTestMessagePersisted>(), It.IsAny<CancellationToken>()))
            .Callback<string, string?, AgentTestMessagePersisted, CancellationToken>((topic, key, message, _) => _published.Add((topic, key, message)))
            .Returns(Task.CompletedTask);
    }

    private AgentTestService Service() => new(_orchestrator.Object, _bus.Object, Options.Create(new KafkaSettings()), _clock,
        new Mock<IAppLogger<AgentTestService>>().Object);

    [Fact]
    public async Task SendAsync_ForAnAgentOfTheWorkspace_PublishesATestMessageAsTheAiServiceReadsIt()
    {
        AgentTestMessageResponse sent = await Service().SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", "  Where is my order ORD-1041?  "), default);

        (string topic, string? key, AgentTestMessagePersisted message) = Assert.Single(_published);
        Assert.Equal("messages.persisted", topic);
        Assert.Equal("demo:ws-blue-shop:agent:agt_tobi:session-1", key);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(message, MessageJson.Options));
        JsonElement root = json.RootElement;
        Assert.Equal(2, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("web", root.GetProperty("source").GetString());
        JsonElement data = root.GetProperty("data");
        Assert.StartsWith("demo:agent:", data.GetProperty("messageId").GetString());
        Assert.Equal(sent.MessageId, data.GetProperty("messageId").GetString());
        Assert.Equal("demo:ws-blue-shop:agent:agt_tobi:session-1", data.GetProperty("conversationKey").GetString());
        Assert.Equal("web", data.GetProperty("platform").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("connectionId").ValueKind);
        Assert.Equal(Workspace, data.GetProperty("workspaceId").GetString());
        Assert.Equal(Tenant, data.GetProperty("tenantId").GetString());
        Assert.False(data.GetProperty("outgoing").GetBoolean());
        Assert.Equal(Me, data.GetProperty("sender").GetString());
        Assert.Equal(Workspace, data.GetProperty("receiver").GetString());
        Assert.Equal("text", data.GetProperty("type").GetString());
        Assert.Equal("Where is my order ORD-1041?", data.GetProperty("text").GetString());
        Assert.Equal("AgentTest", data.GetProperty("commsType").GetString());
        Assert.True(data.GetProperty("isDemo").GetBoolean());
        Assert.Equal(Tobi, data.GetProperty("testTarget").GetProperty("agentId").GetString());
        Assert.Equal(_clock.Now.UtcDateTime, sent.SentAt);
        Assert.Equal("session-1", sent.SessionId);
    }

    [Fact]
    public async Task SendAsync_EachMessage_HasItsOwnId()
    {
        AgentTestService service = Service();

        AgentTestMessageResponse first = await service.SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", "Hi"), default);
        AgentTestMessageResponse second = await service.SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", "Hi"), default);

        Assert.NotEqual(first.MessageId, second.MessageId);
    }

    // Another workspace's agent and an id that exists nowhere answer alike, so ids can't be probed.
    [Fact]
    public async Task SendAsync_ForAnotherWorkspacesAgent_IsNotFoundAsARandomIdIsAndSendsNothing()
    {
        _orchestrator.Setup(o => o.ListAgentsAsync("ws-other", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ConversationAgentRef("agt_kora", "Kora")]);

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().SendAsync(Workspace, Tenant, Me, "agt_kora", new("session-1", "Hi"), default));
        NotFoundException random = await Assert.ThrowsAsync<NotFoundException>(() =>
            Service().SendAsync(Workspace, Tenant, Me, "agt_nobody", new("session-1", "Hi"), default));

        Assert.Equal(random.Message, foreign.Message);
        Assert.Equal(random.StatusCode, foreign.StatusCode);
        Assert.Equal("Agent not found.", foreign.Message);
        Assert.Empty(_published);
    }

    [Fact]
    public async Task SendAsync_WhenTheAiServiceCannotListTheAgents_SendsNothing()
    {
        _orchestrator.Setup(o => o.ListAgentsAsync(Workspace, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceUnavailableException("The AI service is unavailable.", new HttpRequestException("down")));

        await Assert.ThrowsAsync<ServiceUnavailableException>(() => Service().SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", "Hi"), default));

        Assert.Empty(_published);
    }

    [Theory]
    [InlineData(null, "Start a new test chat and try again.")]
    [InlineData("", "Start a new test chat and try again.")]
    [InlineData("-starts-with-a-dash", "Start a new test chat and try again.")]
    [InlineData("has:a:colon", "Start a new test chat and try again.")]
    [InlineData("has a space", "Start a new test chat and try again.")]
    public async Task SendAsync_WithASessionIdTheAiServiceRefuses_SaysSoAndSendsNothing(string? sessionId, string message)
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().SendAsync(Workspace, Tenant, Me, Tobi, new(sessionId, "Hi"), default));

        Assert.Equal([message], error.Errors);
        Assert.Empty(_published);
        _orchestrator.Verify(o => o.ListAgentsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendAsync_WithASessionIdOfTheLongestAllowed_Sends()
    {
        string sessionId = "a" + new string('b', 127);

        await Service().SendAsync(Workspace, Tenant, Me, Tobi, new(sessionId, "Hi"), default);

        Assert.Single(_published);
    }

    [Theory]
    [InlineData(null, "Type a message to send.")]
    [InlineData("   ", "Type a message to send.")]
    public async Task SendAsync_WithNoText_SaysSoAndSendsNothing(string? text, string message)
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", text), default));

        Assert.Equal([message], error.Errors);
        Assert.Empty(_published);
    }

    [Fact]
    public async Task SendAsync_WithMoreThanTheAiServiceReads_SaysSoAndSendsNothing()
    {
        ValidationException error = await Assert.ThrowsAsync<ValidationException>(() =>
            Service().SendAsync(Workspace, Tenant, Me, Tobi, new("session-1", new string('a', 4001)), default));

        Assert.Equal(["Keep your message to 4,000 characters or fewer."], error.Errors);
        Assert.Empty(_published);
    }
}
