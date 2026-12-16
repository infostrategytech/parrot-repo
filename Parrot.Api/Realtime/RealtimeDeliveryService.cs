using System.Text.Json;
using Microsoft.Extensions.Options;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;
using Parrot.Infrastructure.MessageBus;

namespace Parrot.Api.Realtime;

/// <summary>
/// Reads <c>messages.persisted</c> and hands each event to the router.
///
/// It reads in a consumer group of its own, so it sees every partition
/// rather than splitting them with the worker, and a new group starts at new
/// messages: live delivery must not replay history, which clients fetch
/// themselves.
/// </summary>
/// <remarks>
/// With one API instance this group sees every event. Once there are several,
/// each instance gets a share of the partitions while users connect to any
/// instance, so pushes need a SignalR backplane (Redis or Azure SignalR) before
/// the API scales out.
/// </remarks>
public sealed class RealtimeDeliveryService(
    IMessageBus bus,
    MessagePersistedRouter router,
    IOptions<KafkaSettings> kafka) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        bus.SubscribeAsync<JsonElement>(
            kafka.Value.PersistedTopic,
            RouteAsync,
            new SubscriptionOptions(GroupId: kafka.Value.RealtimeConsumerGroupId, StartFromLatest: true),
            stoppingToken);

    /// <summary>
    /// An owner's test chat message goes no further: it is for the AI service, not the inbox, and read as an inbox
    /// message it would fail every time, so the bus would redeliver it forever and hold up its partition.
    /// </summary>
    public Task RouteAsync(JsonElement message, CancellationToken cancellationToken)
    {
        if (TestMessages.IsTest(message)) return Task.CompletedTask;
        MessagePersisted persisted = message.Deserialize<MessagePersisted>(MessageJson.Options)
            ?? throw new InvalidOperationException("Kafka message deserialized to null.");
        return router.RouteAsync(persisted, cancellationToken);
    }
}
