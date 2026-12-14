using Microsoft.Extensions.Options;
using Parrot.Application.Audit;
using Parrot.Application.Customers;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;

namespace Parrot.Api.Realtime;

/// <summary>
/// Reads Omni-AI's <c>activity.events</c> (what agents do that never reaches Parrot's API: a tool refused by policy,
/// a question for a person, a hand-over, a change made inside Omni-AI) into the business's activity log, as the agent.
/// In a group of its own from the start of the topic, so nothing sent while the API was down is missed; Omni sends at
/// least once, and an event delivered twice is logged once (its id is the log entry's).
/// </summary>
public sealed class AgentActivityConsumer(
    IMessageBus bus,
    IServiceScopeFactory scopes,
    IOptions<KafkaSettings> kafka,
    ILogger<AgentActivityConsumer> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        bus.SubscribeAsync<AgentActivityMessage>(
            kafka.Value.ActivityEventsTopic,
            HandleAsync,
            new SubscriptionOptions(GroupId: kafka.Value.ActivityEventsConsumerGroupId, StartFromLatest: false),
            stoppingToken);

    private async Task HandleAsync(AgentActivityMessage message, CancellationToken ct)
    {
        // The log is written on a database context of its own, as a request's would be.
        using IServiceScope scope = scopes.CreateScope();
        string? customer = await CustomerAsync(scope.ServiceProvider, message, ct);
        if (AgentActivity.ToImport(message, customer) is not { } import)
        {
            logger.LogDebug("agent_activity.skipped Type={Type} EventId={EventId} SchemaVersion={SchemaVersion}",
                message.Type, message.EventId, message.SchemaVersion);
            return;
        }

        await scope.ServiceProvider.GetRequiredService<AuditTrail>().RecordImportedAsync(import, ct);
    }

    // The customer's name when the customer list knows them, else what the channel calls them (a number, a handle).
    private async Task<string?> CustomerAsync(IServiceProvider services, AgentActivityMessage message, CancellationToken ct)
    {
        if (AgentActivity.ConversationOf(message) is not { } chat || string.IsNullOrWhiteSpace(message.WorkspaceId))
        {
            return null;
        }

        try
        {
            if (await services.GetRequiredService<ICustomerRepository>().FindByIdentityAsync(message.WorkspaceId.Trim(), chat.ConnectionId, chat.Sender, ct) is { } found
                && !string.IsNullOrWhiteSpace(found.Primary.Name))
            {
                return found.Primary.Name.Trim();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "agent_activity.customer_lookup_failed EventId={EventId}", message.EventId);
        }

        return chat.Sender;
    }
}
