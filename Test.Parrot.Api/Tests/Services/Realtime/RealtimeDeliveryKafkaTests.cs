using System.Collections.Concurrent;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Api.Realtime;
using Parrot.Application.Agents;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;
using Parrot.Domain.Enums;
using Parrot.Infrastructure.MessageBus;
using Test.Parrot.Api.Tests.Services.Messaging;
using Test.Parrot.Api.Tests.Services.Teams;

namespace Test.Parrot.Api.Tests.Services.Realtime;

/// <summary>
/// Against a real broker (PARROT_TEST_KAFKA=localhost:29092 with docker-compose.local.yml up): a "Test as a customer"
/// message on the persisted topic must not hold up the inbox's messages behind it on the same partition.
/// </summary>
public sealed class RealtimeDeliveryKafkaTests : IAsyncLifetime
{
    private const string Owner = "user-1";
    private const string Key = "demo:ws-1:agent:agt_tobi:session-1";

    private readonly string _servers = Environment.GetEnvironmentVariable("PARROT_TEST_KAFKA") ?? "";
    private readonly string _topic = "test.persisted." + Guid.NewGuid().ToString("N")[..8];
    private readonly ConcurrentQueue<string> _pushed = new();
    private KafkaMessageBus? _bus;

    public async Task InitializeAsync()
    {
        if (_servers.Length == 0) return;
        using IAdminClient admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = _servers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = _topic, NumPartitions = 1, ReplicationFactor = 1 }]);
        _bus = new KafkaMessageBus(Options.Create(Settings()), NullLogger<KafkaMessageBus>.Instance);
    }

    public async Task DisposeAsync()
    {
        if (_servers.Length == 0) return;
        _bus?.Dispose();
        using IAdminClient admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = _servers }).Build();
        await admin.DeleteTopicsAsync([_topic]);
    }

    private KafkaSettings Settings() => new()
    {
        BootstrapServers = _servers,
        PersistedTopic = _topic,
        RealtimeConsumerGroupId = "test-realtime-" + _topic,
    };

    [KafkaKeyedSubscriptionTests.KafkaFact]
    public async Task AnAgentTestMessage_DoesNotHoldUpTheInboxMessagesBehindIt()
    {
        FakeOnlineSessionStore sessions = new();
        await sessions.RegisterAsync(Owner, "laptop");
        using CancellationTokenSource stop = new();
        RealtimeDeliveryService delivery = new(_bus!, Router(sessions), Options.Create(Settings()));
        await delivery.StartAsync(stop.Token);

        // The service reads from the latest offset, so wait until it is reading before the messages that matter.
        int warmups = 0;
        while (_pushed.IsEmpty && warmups < 60)
        {
            await _bus!.PublishAsync(_topic, Key, Inbox($"warmup-{warmups++}"));
            await Task.Delay(500);
        }
        Assert.False(_pushed.IsEmpty, "The realtime service never started reading.");

        await _bus!.PublishAsync(_topic, Key, AgentTest());
        await _bus.PublishAsync(_topic, Key, Inbox("after-the-test"));

        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!_pushed.Contains("after-the-test") && DateTime.UtcNow < deadline) await Task.Delay(100);
        await stop.CancelAsync();
        await delivery.StopAsync(CancellationToken.None);

        Assert.Contains("after-the-test", _pushed);
        Assert.DoesNotContain("demo:agent:7f3c", _pushed);
    }

    private MessagePersistedRouter Router(FakeOnlineSessionStore sessions)
    {
        Mock<IClientProxy> proxy = new();
        proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((_, args, _) => _pushed.Enqueue(((StoredMessage)args[0]!).MessageId))
            .Returns(Task.CompletedTask);
        Mock<IHubClients> clients = new();
        clients.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>())).Returns(proxy.Object);
        Mock<IHubContext<MessagingHub>> hub = new();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);
        return new MessagePersistedRouter(sessions, hub.Object, new PassThroughAudience(), NullLogger<MessagePersistedRouter>.Instance);
    }

    private static MessagePersisted Inbox(string messageId) => new()
    {
        Source = MessagingPlatform.WhatsApp,
        CorrelationId = "4bf9",
        Data = new StoredMessage
        {
            MessageId = messageId,
            ConversationKey = Key,
            Sequence = 1,
            Platform = MessagingPlatform.WhatsApp,
            OwnerUserId = Owner,
            Outgoing = false,
            Sender = "2348012345678",
            Receiver = "2349011112222",
            Type = "text",
            Text = "Hello",
            PersistedAt = DateTime.UtcNow,
        },
    };

    private static AgentTestMessagePersisted AgentTest() => new()
    {
        CorrelationId = "4f0a",
        Data = new AgentTestMessage
        {
            MessageId = "demo:agent:7f3c",
            ConversationKey = Key,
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
}
