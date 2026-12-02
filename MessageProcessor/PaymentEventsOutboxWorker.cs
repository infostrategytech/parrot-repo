using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Parrot.Application.Integrations;
using Parrot.Application.Messaging;
using Parrot.Infrastructure.MessageBus;
using Parrot.Infrastructure.Payments;

namespace MessageProcessor;

/// <summary>
/// Publishes the payment events the API queues with each payment to <c>payment.events</c>, where Omni-AI picks them
/// up to tell the customer. The work is <see cref="PaymentEventRelay"/>; this only keeps it going.
/// </summary>
public sealed class PaymentEventsOutboxWorker(PaymentEventRelay relay, IMessageBus bus, IOptions<KafkaSettings> kafka, ILogger<PaymentEventsOutboxWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string topic = kafka.Value.PaymentEventsTopic;
        logger.LogInformation("PaymentEventsOutboxWorker started. Topic={Topic} BatchSize={BatchSize} PollIntervalMs={PollIntervalMs}",
            topic, PaymentEventRelay.BatchSize, (int)PollInterval.TotalMilliseconds);
        try
        {
            await LogStartupStateAsync(topic, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "payment_events.startup_check_failed Topic={Topic}", topic);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            int published = 0;
            try
            {
                published = await relay.RelayOnceAsync(topic, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "PaymentEventsOutboxWorker pass failed; retrying after the poll interval.");
            }

            if (published < PaymentEventRelay.BatchSize)
            {
                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    // Said once at start, for whoever wonders why Omni heard nothing: topics aren't created automatically.
    private async Task LogStartupStateAsync(string topic, CancellationToken ct)
    {
        if (bus is KafkaMessageBus kafkaBus)
        {
            try
            {
                int? partitions = await kafkaBus.PartitionCountAsync(topic, TimeSpan.FromSeconds(10));
                if (partitions is null)
                {
                    logger.LogError("payment_events.topic_missing Topic={Topic}: no payment event can be sent until it exists. Add it to kafka-topic-init.", topic);
                }
                else
                {
                    logger.LogInformation("payment_events.topic_ok Topic={Topic} Partitions={Partitions}", topic, partitions);
                }
            }
            catch (KafkaException ex)
            {
                logger.LogError(ex, "payment_events.topic_check_failed Topic={Topic} Reason={Reason}", topic, ex.Error.Reason);
            }
        }

        (int pending, int failing, DateTime? oldest) = await relay.BacklogAsync(ct);
        logger.Log(failing > 0 ? LogLevel.Warning : LogLevel.Information,
            "payment_events.outbox_backlog Pending={Pending} Failing={Failing} OldestPendingMinutes={OldestPendingMinutes}",
            pending, failing, oldest is null ? null : Math.Round((DateTime.UtcNow - oldest.Value).TotalMinutes, 1));
    }
}
