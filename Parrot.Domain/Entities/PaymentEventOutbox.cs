namespace Parrot.Domain.Entities;

/// <summary>
/// A payment event waiting to go to the <c>payment.events</c> Kafka topic. The row is written in the same
/// transaction that records the payment, so an event exists exactly when the payment does; the worker then
/// publishes it outside any transaction, holding the row by <see cref="LockedUntil"/> while it does.
/// </summary>
public class PaymentEventOutbox
{
    /// <summary>Also the <c>event_id</c> on the topic: made from the order and the event type, so it never changes on a retry.</summary>
    public Guid Id { get; set; }

    public required string WorkspaceId { get; set; }

    /// <summary>The order the event is about.</summary>
    public Guid OrderId { get; set; }

    /// <summary>The event type, such as <c>payment.confirmed</c>.</summary>
    public required string Type { get; set; }

    /// <summary>The Kafka key: the conversation key, else the order id, so one customer's events stay in order.</summary>
    public required string Key { get; set; }

    /// <summary>The whole message as it goes on the topic (JSON, snake_case).</summary>
    public required string Payload { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? PublishedAt { get; set; }

    /// <summary>Set by the worker while it publishes; a crashed worker's row is taken again once this passes.</summary>
    public DateTime? LockedUntil { get; set; }

    public int AttemptCount { get; set; }

    /// <summary>When a failed row may be tried again. Null is now.</summary>
    public DateTime? NextAttemptAt { get; set; }

    public string? LastError { get; set; }
}
