using Microsoft.Extensions.Options;
using Parrot.Application.Audit;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;

namespace Parrot.Api.Realtime;

/// <summary>
/// Reads the catalog service's events and logs each person's action on an item (added, edited, published, deleted)
/// in the business's activity log. In a group of its own from the start of the topic, so nothing done while the API
/// was down is missed; an event delivered twice is logged once (its id is the log entry's).
/// </summary>
public sealed class CatalogActivityConsumer(
    IMessageBus bus,
    IServiceScopeFactory scopes,
    IOptions<KafkaSettings> kafka) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        bus.SubscribeAsync<CatalogEventMessage>(
            kafka.Value.CatalogEventsTopic,
            HandleAsync,
            new SubscriptionOptions(GroupId: kafka.Value.CatalogActivityConsumerGroupId, StartFromLatest: false),
            stoppingToken);

    private async Task HandleAsync(CatalogEventMessage message, CancellationToken ct)
    {
        // Items brought in together are one entry for the lot; anything else is an entry of its own.
        if (CatalogActivity.ToImportedItem(message) is { } item)
        {
            using IServiceScope grouped = scopes.CreateScope();
            await grouped.ServiceProvider.GetRequiredService<AuditTrail>().RecordImportedItemAsync(item.Entry, item.Name, item.Added, ct);
            return;
        }

        if (CatalogActivity.ToImport(message) is not { } import)
        {
            return;
        }

        // The log is written on a database context of its own, as a request's would be.
        using IServiceScope scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuditTrail>().RecordImportedAsync(import, ct);
    }
}
