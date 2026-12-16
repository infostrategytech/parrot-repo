using Test.Parrot.Api.Tests.Services.Teams;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Api.Realtime;
using Parrot.Application.Agents;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;
using Parrot.Domain.Enums;
using StackExchange.Redis;

namespace Test.Parrot.Api.Tests.Services.Realtime;

public class MessagePersistedRouterTests
{
    private const string Owner = "user-1";

    private readonly FakeOnlineSessionStore _sessions = new();
    private readonly Mock<IClientProxy> _proxy = new();
    private readonly Mock<IHubClients> _clients = new();
    private IReadOnlyList<string>? _addressed;

    public MessagePersistedRouterTests()
    {
        _clients.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>()))
            .Callback<IReadOnlyList<string>>(ids => _addressed = ids)
            .Returns(_proxy.Object);
    }

    private MessagePersistedRouter Router()
    {
        Mock<IHubContext<MessagingHub>> hub = new();
        hub.SetupGet(h => h.Clients).Returns(_clients.Object);
        return new MessagePersistedRouter(_sessions, hub.Object, new PassThroughAudience(), NullLogger<MessagePersistedRouter>.Instance);
    }

    private static MessagePersisted Persisted(string? owner = Owner) => new()
    {
        Source = MessagingPlatform.WhatsApp,
        CorrelationId = "4bf92f3577b34da6a3ce929d0e0e4736",
        Data = new StoredMessage
        {
            MessageId = "whatsapp:wamid.1",
            ConversationKey = "whatsapp:2348012345678:2349011112222",
            Sequence = 42,
            Platform = MessagingPlatform.WhatsApp,
            OwnerUserId = owner,
            Outgoing = false,
            Sender = "2348012345678",
            Receiver = "2349011112222",
            Type = "text",
            Text = "Hello",
            PersistedAt = DateTime.UtcNow,
        },
    };

    private void VerifyPushed(Times times) => _proxy.Verify(p => p.SendCoreAsync(
        MessagingHub.MessagePersistedMethod,
        It.Is<object?[]>(args => args.Length == 1 && ((StoredMessage)args[0]!).MessageId == "whatsapp:wamid.1"),
        It.IsAny<CancellationToken>()), times);

    private RealtimeDeliveryService Delivery() => new(new Mock<IMessageBus>().Object, Router(), Options.Create(new KafkaSettings()));

    private static JsonElement OnTheWire<T>(T message) => JsonSerializer.SerializeToElement(message, MessageJson.Options);

    private static AgentTestMessagePersisted AgentTest() => new()
    {
        CorrelationId = "4f0a",
        Data = new AgentTestMessage
        {
            MessageId = "demo:agent:7f3c",
            ConversationKey = "demo:ws-1:agent:agt_tobi:session-1",
            WorkspaceId = "ws-1",
            TenantId = Owner,
            Sender = Owner,
            Receiver = "ws-1",
            Text = "Where is my order?",
            SentAt = DateTime.UtcNow,
            PersistedAt = DateTime.UtcNow,
            TestTarget = new AgentTestTarget("agt_tobi"),
        },
    };

    // Why the reader must tell them apart: read as an inbox message, a test fails every time, and the bus would
    // redeliver it forever, holding up the inbox's messages behind it.
    [Fact]
    public void AnAgentTestMessage_CannotBeReadAsAnInboxMessage()
    {
        Assert.ThrowsAny<JsonException>(() => OnTheWire(AgentTest()).Deserialize<MessagePersisted>(MessageJson.Options));
    }

    [Fact]
    public async Task RealtimeDelivery_AnAgentTestMessage_IsSkippedWithoutFailing()
    {
        await _sessions.RegisterAsync(Owner, "laptop");

        await Delivery().RouteAsync(OnTheWire(AgentTest()), CancellationToken.None);

        _proxy.Verify(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // The business-knowledge test chat travels the same way (as the AI service describes it).
    [Fact]
    public async Task RealtimeDelivery_ABusinessKnowledgeTestMessage_IsSkippedWithoutFailing()
    {
        await _sessions.RegisterAsync(Owner, "laptop");
        JsonElement message = JsonDocument.Parse("""
            {"schemaVersion":2,"source":"web","correlationId":"4f0a","data":{"messageId":"demo:1","conversationKey":"demo:ws-1:session-1",
             "platform":"web","connectionId":null,"workspaceId":"ws-1","tenantId":"user-1","outgoing":false,"sender":"user-1","receiver":"ws-1",
             "type":"text","text":"Do you deliver?","persistedAt":"2026-12-11T09:30:00Z","commsType":"BusinessKnowledgeTest","isDemo":true}}
            """).RootElement;

        await Delivery().RouteAsync(message, CancellationToken.None);

        _proxy.Verify(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RealtimeDelivery_AnInboxMessage_StillReachesTheOwner()
    {
        await _sessions.RegisterAsync(Owner, "laptop");

        await Delivery().RouteAsync(OnTheWire(Persisted()), CancellationToken.None);

        VerifyPushed(Times.Once());
    }

    [Fact]
    public async Task OnlineRecipient_GetsTheMessageOnEveryConnection()
    {
        await _sessions.RegisterAsync(Owner, "laptop");
        await _sessions.RegisterAsync(Owner, "phone");

        await Router().RouteAsync(Persisted(), CancellationToken.None);

        VerifyPushed(Times.Once());
        Assert.Equal(["laptop", "phone"], _addressed);
    }

    [Fact]
    public async Task OfflineRecipient_GetsNothingAndNothingIsWrittenToRedis()
    {
        await Router().RouteAsync(Persisted(), CancellationToken.None);

        VerifyPushed(Times.Never());
        Assert.Equal(0, _sessions.Registrations);
        Assert.Empty(await _sessions.GetConnectionsAsync(Owner));
    }

    [Fact]
    public async Task OnlyTheOwnersConnectionsAreAddressed()
    {
        await _sessions.RegisterAsync(Owner, "owner-tab");
        await _sessions.RegisterAsync("another-business", "their-tab");

        await Router().RouteAsync(Persisted(), CancellationToken.None);

        Assert.Equal(["owner-tab"], _addressed);
    }

    [Fact]
    public async Task AMessageWithNoOwnerIsSkipped()
    {
        await Router().RouteAsync(Persisted(owner: null), CancellationToken.None);

        VerifyPushed(Times.Never());
    }

    // The message is already in MongoDB; Redis being down only costs the live push.
    [Fact]
    public async Task RedisDown_DoesNotThrow()
    {
        _sessions.Failure = new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis is down");

        await Router().RouteAsync(Persisted(), CancellationToken.None);

        VerifyPushed(Times.Never());
    }

    [Fact]
    public async Task SignalRFailure_DoesNotThrow()
    {
        await _sessions.RegisterAsync(Owner, "conn-1");
        _proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("connection reset"));

        await Router().RouteAsync(Persisted(), CancellationToken.None);
    }

    // The event can arrive twice; pushing it twice is fine because the client
    // keeps one copy per messageId.
    [Fact]
    public async Task ARedeliveredEventIsPushedAgain()
    {
        await _sessions.RegisterAsync(Owner, "conn-1");

        await Router().RouteAsync(Persisted(), CancellationToken.None);
        await Router().RouteAsync(Persisted(), CancellationToken.None);

        VerifyPushed(Times.Exactly(2));
    }

    // Shutdown still propagates so the bus can stop cleanly.
    [Fact]
    public async Task Cancellation_IsNotSwallowed()
    {
        await _sessions.RegisterAsync(Owner, "conn-1");
        _proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => Router().RouteAsync(Persisted(), CancellationToken.None));
    }
}
